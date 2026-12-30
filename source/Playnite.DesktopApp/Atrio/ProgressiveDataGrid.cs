using System;
using System.Collections;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;

namespace Playnite.DesktopApp.Atrio
{
    /// <summary>
    /// Feeds a WPF DataGrid in small background batches so that large refreshes paint the first rows
    /// right away and the rest appear from top to bottom without freezing the window thread.
    /// When the user has scrolled down, updates are applied in place without clearing the list so the
    /// viewport does not jump back to the top.
    /// </summary>
    internal static class ProgressiveDataGrid
    {
        public const int DefaultFirstBatch = 3;
        public const int DefaultBatchSize = 3;
        public const int OffscreenChunkSize = 64;

        private static readonly ConditionalWeakTable<DataGrid, Attachment> attachments =
            new ConditionalWeakTable<DataGrid, Attachment>();

        private static readonly DependencyProperty SourceBridgeProperty =
            DependencyProperty.RegisterAttached(
                "SourceBridge",
                typeof(IEnumerable),
                typeof(ProgressiveDataGrid),
                new PropertyMetadata(null, OnSourceBridgeChanged));

        private static readonly DependencyProperty SelectedBridgeProperty =
            DependencyProperty.RegisterAttached(
                "SelectedBridge",
                typeof(object),
                typeof(ProgressiveDataGrid),
                new PropertyMetadata(null, OnSelectedBridgeChanged));

        private static readonly DependencyPropertyDescriptor itemsSourceDescriptor =
            DependencyPropertyDescriptor.FromProperty(ItemsControl.ItemsSourceProperty, typeof(DataGrid));

        public static void Attach(DataGrid grid, double rowHeight = 48,
            int firstBatch = DefaultFirstBatch, int batchSize = DefaultBatchSize,
            DispatcherPriority batchPriority = DispatcherPriority.Background)
        {
            if (grid == null)
            {
                return;
            }

            if (attachments.TryGetValue(grid, out _))
            {
                return;
            }

            var attachment = new Attachment(grid, rowHeight,
                Math.Max(1, firstBatch), Math.Max(1, batchSize), batchPriority);
            attachments.Add(grid, attachment);
            attachment.Install();
        }

        public static bool IsAttached(DataGrid grid)
        {
            return grid != null && attachments.TryGetValue(grid, out _);
        }

        public static bool IsLoading(DataGrid grid)
        {
            return grid != null && attachments.TryGetValue(grid, out var attachment) && attachment.IsLoading;
        }

        /// <summary>Returns the full backing source when a grid is proxied, or <see cref="ItemsControl.ItemsSource"/> otherwise.</summary>
        public static IEnumerable GetSource(DataGrid grid)
        {
            if (grid == null)
            {
                return null;
            }

            return attachments.TryGetValue(grid, out var attachment) ? attachment.CurrentSource : grid.ItemsSource;
        }

        /// <summary>Event raised on the UI thread when all queued rows have finished loading into a grid.</summary>
        public static void SetCompletedCallback(DataGrid grid, Action callback)
        {
            if (grid != null && attachments.TryGetValue(grid, out var attachment))
            {
                attachment.CompletedCallback = callback;
            }
        }

        private static void OnSourceBridgeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is DataGrid grid && attachments.TryGetValue(grid, out var attachment))
            {
                attachment.SetSource(e.NewValue as IEnumerable);
            }
        }

        private static void OnSelectedBridgeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is DataGrid grid && attachments.TryGetValue(grid, out var attachment))
            {
                attachment.SetDesiredSelectedItem(e.NewValue);
            }
        }

        private static Binding CreateOneWayCopy(BindingBase source)
        {
            if (!(source is Binding b))
            {
                return null;
            }

            var copy = new Binding
            {
                Mode = BindingMode.OneWay,
                Converter = b.Converter,
                ConverterParameter = b.ConverterParameter,
                ConverterCulture = b.ConverterCulture,
                Path = b.Path
            };

            if (b.Source != null)
            {
                copy.Source = b.Source;
            }
            else if (b.RelativeSource != null)
            {
                copy.RelativeSource = b.RelativeSource;
            }
            else if (!string.IsNullOrEmpty(b.ElementName))
            {
                copy.ElementName = b.ElementName;
            }

            return copy;
        }

        private sealed class Attachment
        {
            private readonly WeakReference<DataGrid> gridRef;
            private readonly double rowHeight;
            private readonly int firstBatch;
            private readonly int batchSize;
            private readonly DispatcherPriority batchPriority;
            private readonly ObservableCollection<object> proxy = new ObservableCollection<object>();

            private IEnumerable currentSource;
            private INotifyCollectionChanged subscribedSource;
            private List<object> targetItems = new List<object>();
            private int nextIndex;
            private int generation;
            private DispatcherOperation pendingOp;
            private bool applyingProxy;
            private bool usingBridge;
            private bool usingSelectedBridge;
            private bool restoringSelection;
            private bool inPlaceMode;
            private double savedOffset;
            private object desiredSelectedItem;

            public Attachment(DataGrid grid, double rowHeight, int firstBatch, int batchSize, DispatcherPriority batchPriority)
            {
                this.gridRef = new WeakReference<DataGrid>(grid);
                this.rowHeight = rowHeight > 0 ? rowHeight : 48;
                this.firstBatch = firstBatch;
                this.batchSize = batchSize;
                this.batchPriority = batchPriority;
            }

            public IEnumerable CurrentSource => currentSource;
            public bool IsLoading { get; private set; }
            public Action CompletedCallback { get; set; }

            public void Install()
            {
                if (!gridRef.TryGetTarget(out var grid))
                {
                    return;
                }

                grid.Loaded += OnGridLoaded;
                grid.Unloaded += OnGridUnloaded;
                grid.SelectionChanged += OnSelectionChanged;

                var existingSelectedBinding = BindingOperations.GetBindingBase(grid, Selector.SelectedItemProperty);
                var selectedCopy = CreateOneWayCopy(existingSelectedBinding);
                if (selectedCopy != null)
                {
                    usingSelectedBridge = true;
                    BindingOperations.SetBinding(grid, SelectedBridgeProperty, selectedCopy);
                }

                var existingBinding = BindingOperations.GetBindingBase(grid, ItemsControl.ItemsSourceProperty);
                if (existingBinding != null)
                {
                    usingBridge = true;
                    SetProxyOnGrid(grid);
                    BindingOperations.SetBinding(grid, SourceBridgeProperty, existingBinding);
                }
                else
                {
                    var initial = grid.ItemsSource;
                    itemsSourceDescriptor.AddValueChanged(grid, OnDirectItemsSourceChanged);
                    SetProxyOnGrid(grid);
                    if (initial != null && !ReferenceEquals(initial, proxy))
                    {
                        SetSource(initial);
                    }
                }
            }

            private void SetProxyOnGrid(DataGrid grid)
            {
                if (ReferenceEquals(grid.ItemsSource, proxy))
                {
                    return;
                }

                applyingProxy = true;
                try
                {
                    grid.ItemsSource = proxy;
                }
                finally
                {
                    applyingProxy = false;
                }
            }

            private void OnDirectItemsSourceChanged(object sender, EventArgs e)
            {
                if (applyingProxy || usingBridge || !(sender is DataGrid grid))
                {
                    return;
                }

                var value = grid.ItemsSource;
                if (ReferenceEquals(value, proxy))
                {
                    return;
                }

                SetProxyOnGrid(grid);
                SetSource(value);
            }

            private void OnGridLoaded(object sender, RoutedEventArgs e)
            {
                if (IsLoading && pendingOp == null)
                {
                    ScheduleNextBatch();
                }
            }

            private void OnGridUnloaded(object sender, RoutedEventArgs e)
            {
                CancelPendingOperation();
            }

            public void SetDesiredSelectedItem(object item)
            {
                if (item == null && (applyingProxy || restoringSelection ||
                    (IsLoading && desiredSelectedItem != null && !proxy.Contains(desiredSelectedItem))))
                {
                    return;
                }

                desiredSelectedItem = item;
                if (gridRef.TryGetTarget(out var grid))
                {
                    TryRestoreSelection(grid);
                }
            }

            private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
            {
                if (restoringSelection || !(sender is DataGrid grid))
                {
                    return;
                }

                if (grid.SelectedItem != null)
                {
                    desiredSelectedItem = grid.SelectedItem;
                }
                else if (!IsLoading && !usingSelectedBridge)
                {
                    desiredSelectedItem = null;
                }
            }

            private void TryRestoreSelection(DataGrid grid)
            {
                if (grid == null || desiredSelectedItem == null)
                {
                    return;
                }

                if (ReferenceEquals(grid.SelectedItem, desiredSelectedItem))
                {
                    return;
                }

                if (proxy.Contains(desiredSelectedItem))
                {
                    restoringSelection = true;
                    try
                    {
                        grid.SelectedItem = desiredSelectedItem;
                    }
                    finally
                    {
                        restoringSelection = false;
                    }
                }
            }

            private void CaptureCurrentSelection()
            {
                if (gridRef.TryGetTarget(out var grid) && grid.SelectedItem != null)
                {
                    desiredSelectedItem = grid.SelectedItem;
                }
            }

            public void SetSource(IEnumerable newSource)
            {
                if (ReferenceEquals(newSource, proxy))
                {
                    return;
                }

                if (ReferenceEquals(currentSource, newSource))
                {
                    return;
                }

                UnsubscribeSource();
                currentSource = newSource;

                if (newSource is INotifyCollectionChanged notify)
                {
                    subscribedSource = notify;
                    notify.CollectionChanged += OnSourceCollectionChanged;
                }

                var items = Snapshot(newSource);
                ApplyFullList(items);
            }

            private void UnsubscribeSource()
            {
                if (subscribedSource != null)
                {
                    subscribedSource.CollectionChanged -= OnSourceCollectionChanged;
                    subscribedSource = null;
                }
            }

            private void OnSourceCollectionChanged(object sender, NotifyCollectionChangedEventArgs e)
            {
                if (e == null)
                {
                    return;
                }

                switch (e.Action)
                {
                    case NotifyCollectionChangedAction.Reset:
                        ApplyFullList(Snapshot(currentSource));
                        break;

                    case NotifyCollectionChangedAction.Add:
                        HandleAdd(e);
                        break;

                    case NotifyCollectionChangedAction.Remove:
                        HandleRemove(e);
                        break;

                    case NotifyCollectionChangedAction.Replace:
                        HandleReplace(e);
                        break;

                    case NotifyCollectionChangedAction.Move:
                        HandleMove(e);
                        break;
                }
            }

            private void HandleAdd(NotifyCollectionChangedEventArgs e)
            {
                if (e.NewItems == null || e.NewItems.Count == 0)
                {
                    return;
                }

                var insertAt = e.NewStartingIndex >= 0 && e.NewStartingIndex <= targetItems.Count
                    ? e.NewStartingIndex
                    : targetItems.Count;

                for (var i = 0; i < e.NewItems.Count; i++)
                {
                    targetItems.Insert(insertAt + i, e.NewItems[i]);
                }

                if (IsLoading)
                {
                    if (insertAt < nextIndex)
                    {
                        for (var i = 0; i < e.NewItems.Count; i++)
                        {
                            var idx = Math.Min(insertAt + i, proxy.Count);
                            proxy.Insert(idx, e.NewItems[i]);
                        }

                        nextIndex += e.NewItems.Count;
                    }

                    return;
                }

                var offset = GetVerticalOffset();
                if (e.NewItems.Count > firstBatch && offset <= 1.0 && insertAt == proxy.Count)
                {
                    // Large append at the top: show the first chunk now and stream the rest in background.
                    var immediate = Math.Min(firstBatch, e.NewItems.Count);
                    for (var i = 0; i < immediate; i++)
                    {
                        proxy.Add(e.NewItems[i]);
                    }

                    nextIndex = proxy.Count;
                    inPlaceMode = false;
                    IsLoading = nextIndex < targetItems.Count;
                    if (IsLoading)
                    {
                        ScheduleNextBatch();
                    }
                    return;
                }

                for (var i = 0; i < e.NewItems.Count; i++)
                {
                    var idx = Math.Min(insertAt + i, proxy.Count);
                    proxy.Insert(idx, e.NewItems[i]);
                }

                nextIndex = proxy.Count;
            }

            private void HandleRemove(NotifyCollectionChangedEventArgs e)
            {
                if (e.OldItems == null || e.OldItems.Count == 0)
                {
                    return;
                }

                if (e.OldStartingIndex < 0)
                {
                    ApplyFullList(Snapshot(currentSource));
                    return;
                }

                for (var i = e.OldItems.Count - 1; i >= 0; i--)
                {
                    var idx = e.OldStartingIndex + i;
                    if (idx >= 0 && idx < targetItems.Count)
                    {
                        targetItems.RemoveAt(idx);
                    }

                    if (idx >= 0 && idx < proxy.Count)
                    {
                        proxy.RemoveAt(idx);
                        if (idx < nextIndex)
                        {
                            nextIndex--;
                        }
                    }
                }
            }

            private void HandleReplace(NotifyCollectionChangedEventArgs e)
            {
                if (e.NewItems == null || e.NewStartingIndex < 0)
                {
                    ApplyFullList(Snapshot(currentSource));
                    return;
                }

                for (var i = 0; i < e.NewItems.Count; i++)
                {
                    var idx = e.NewStartingIndex + i;
                    if (idx >= 0 && idx < targetItems.Count)
                    {
                        targetItems[idx] = e.NewItems[i];
                    }

                    if (idx >= 0 && idx < proxy.Count)
                    {
                        proxy[idx] = e.NewItems[i];
                    }
                }
            }

            private void HandleMove(NotifyCollectionChangedEventArgs e)
            {
                if (e.OldStartingIndex < 0 || e.NewStartingIndex < 0 || e.OldItems == null || e.OldItems.Count != 1)
                {
                    ApplyFullList(Snapshot(currentSource));
                    return;
                }

                if (e.OldStartingIndex < targetItems.Count && e.NewStartingIndex < targetItems.Count)
                {
                    var item = targetItems[e.OldStartingIndex];
                    targetItems.RemoveAt(e.OldStartingIndex);
                    targetItems.Insert(e.NewStartingIndex, item);
                }

                if (e.OldStartingIndex < proxy.Count && e.NewStartingIndex < proxy.Count)
                {
                    proxy.Move(e.OldStartingIndex, e.NewStartingIndex);
                }
                else
                {
                    ApplyFullList(Snapshot(currentSource));
                }
            }

            private void ApplyFullList(List<object> items)
            {
                CancelPendingOperation();
                generation++;
                CaptureCurrentSelection();
                targetItems = items ?? new List<object>();

                if (targetItems.Count == 0)
                {
                    inPlaceMode = false;
                    nextIndex = 0;
                    IsLoading = false;
                    if (proxy.Count > 0)
                    {
                        restoringSelection = true;
                        try
                        {
                            proxy.Clear();
                        }
                        finally
                        {
                            restoringSelection = false;
                        }
                    }

                    CompletedCallback?.Invoke();
                    return;
                }

                var offset = GetVerticalOffset();
                if (proxy.Count > 0)
                {
                    // Update existing rows in place in small batches (both at the top and when scrolled down)
                    // so the list never flashes down to a few rows or jumps back to the top.
                    inPlaceMode = true;
                    savedOffset = offset;
                    nextIndex = 0;
                    IsLoading = true;
                    RunBatch();
                    return;
                }

                // Initial fill when the grid had no rows yet: show the first few rows immediately and stream the rest.
                inPlaceMode = false;
                var immediate = Math.Min(firstBatch, targetItems.Count);
                restoringSelection = true;
                try
                {
                    for (var i = 0; i < immediate; i++)
                    {
                        proxy.Add(targetItems[i]);
                    }
                }
                finally
                {
                    restoringSelection = false;
                }

                if (gridRef.TryGetTarget(out var grid))
                {
                    TryRestoreSelection(grid);
                }

                nextIndex = immediate;
                IsLoading = nextIndex < targetItems.Count;
                if (IsLoading)
                {
                    ScheduleNextBatch();
                }
                else
                {
                    CompletedCallback?.Invoke();
                }
            }

            private void ScheduleNextBatch()
            {
                if (!gridRef.TryGetTarget(out var grid))
                {
                    CancelPendingOperation();
                    IsLoading = false;
                    return;
                }

                var dispatcher = grid.Dispatcher;
                if (dispatcher == null || dispatcher.HasShutdownStarted)
                {
                    IsLoading = false;
                    return;
                }

                var currentGen = generation;
                pendingOp = dispatcher.BeginInvoke(new Action(() =>
                {
                    if (currentGen != generation)
                    {
                        return;
                    }

                    pendingOp = null;
                    RunBatch();
                }), batchPriority);
            }

            private void RunBatch()
            {
                if (inPlaceMode)
                {
                    RunInPlaceBatch();
                    return;
                }

                var visibleCap = EstimateVisibleCount();
                var chunk = nextIndex < visibleCap ? batchSize : (IsVirtualizing() ? OffscreenChunkSize : batchSize);
                var end = Math.Min(targetItems.Count, nextIndex + chunk);
                restoringSelection = true;
                try
                {
                    for (var i = nextIndex; i < end; i++)
                    {
                        proxy.Add(targetItems[i]);
                    }
                }
                finally
                {
                    restoringSelection = false;
                }

                if (gridRef.TryGetTarget(out var grid))
                {
                    TryRestoreSelection(grid);
                }

                nextIndex = end;
                if (nextIndex < targetItems.Count)
                {
                    ScheduleNextBatch();
                }
                else
                {
                    IsLoading = false;
                    CompletedCallback?.Invoke();
                }
            }

            private void RunInPlaceBatch()
            {
                var updated = 0;
                var scanned = 0;
                var maxScan = Math.Max(batchSize, OffscreenChunkSize);
                restoringSelection = true;
                try
                {
                    while (nextIndex < targetItems.Count && updated < batchSize && scanned < maxScan)
                    {
                        var idx = nextIndex;
                        if (idx < proxy.Count)
                        {
                            if (!ReferenceEquals(proxy[idx], targetItems[idx]))
                            {
                                proxy[idx] = targetItems[idx];
                                updated++;
                            }
                        }
                        else
                        {
                            proxy.Add(targetItems[idx]);
                            updated++;
                        }

                        nextIndex++;
                        scanned++;
                    }

                    if (nextIndex >= targetItems.Count)
                    {
                        while (proxy.Count > targetItems.Count)
                        {
                            proxy.RemoveAt(proxy.Count - 1);
                        }
                    }
                }
                finally
                {
                    restoringSelection = false;
                }

                if (gridRef.TryGetTarget(out var grid))
                {
                    TryRestoreSelection(grid);
                }

                if (nextIndex >= targetItems.Count)
                {
                    if (savedOffset > 1.0)
                    {
                        RestoreVerticalOffset(savedOffset);
                    }

                    inPlaceMode = false;
                    IsLoading = false;
                    CompletedCallback?.Invoke();
                    return;
                }

                if (savedOffset > 1.0)
                {
                    RestoreVerticalOffset(savedOffset);
                }

                ScheduleNextBatch();
            }

            private void CancelPendingOperation()
            {
                if (pendingOp != null)
                {
                    pendingOp.Abort();
                    pendingOp = null;
                }
            }

            private int EstimateVisibleCount()
            {
                if (!gridRef.TryGetTarget(out var grid) || grid.ActualHeight <= 0)
                {
                    return 24;
                }

                var rows = (int)Math.Ceiling(grid.ActualHeight / rowHeight) + 2;
                return Math.Max(12, Math.Min(48, rows));
            }

            private bool IsVirtualizing()
            {
                if (!gridRef.TryGetTarget(out var grid))
                {
                    return false;
                }

                return VirtualizingPanel.GetIsVirtualizing(grid) && grid.EnableRowVirtualization;
            }

            private double GetVerticalOffset()
            {
                if (!gridRef.TryGetTarget(out var grid))
                {
                    return 0;
                }

                return FindScrollViewer(grid)?.VerticalOffset ?? 0;
            }

            private void RestoreVerticalOffset(double offset)
            {
                if (offset <= 0 || !gridRef.TryGetTarget(out var grid))
                {
                    return;
                }

                var viewer = FindScrollViewer(grid);
                if (viewer != null && Math.Abs(viewer.VerticalOffset - offset) > 1.0)
                {
                    viewer.ScrollToVerticalOffset(offset);
                }
            }

            private static ScrollViewer FindScrollViewer(DependencyObject root)
            {
                if (root == null)
                {
                    return null;
                }

                var count = VisualTreeHelper.GetChildrenCount(root);
                for (var i = 0; i < count; i++)
                {
                    var child = VisualTreeHelper.GetChild(root, i);
                    if (child is ScrollViewer viewer)
                    {
                        return viewer;
                    }

                    var found = FindScrollViewer(child);
                    if (found != null)
                    {
                        return found;
                    }
                }

                return null;
            }

            private static List<object> Snapshot(IEnumerable source)
            {
                if (source == null)
                {
                    return new List<object>();
                }

                if (source is ICollection collection)
                {
                    var list = new List<object>(collection.Count);
                    foreach (var item in collection)
                    {
                        list.Add(item);
                    }

                    return list;
                }

                var result = new List<object>();
                foreach (var item in source)
                {
                    result.Add(item);
                }

                return result;
            }
        }
    }
}
