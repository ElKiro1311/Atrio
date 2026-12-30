using NUnit.Framework;
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Threading;

namespace Playnite.Tests
{
    [TestFixture]
    [Apartment(ApartmentState.STA)]
    public class ProgressiveDataGridTests
    {
        private static Assembly LoadApp()
        {
            var app = typeof(ProgressiveDataGridTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .Single(a => a.Key == "AtrioApp").Value;
            return Assembly.LoadFrom(Path.Combine(app, "Atrio.exe"));
        }

        private static Type Look()
        {
            return LoadApp().GetType("Playnite.DesktopApp.Atrio.AchievementsPageLook", true);
        }

        private static Type Progressive()
        {
            return LoadApp().GetType("Playnite.DesktopApp.Atrio.ProgressiveDataGrid", true);
        }

        private static void Pump(Dispatcher dispatcher, DispatcherPriority priority)
        {
            var frame = new DispatcherFrame();
            dispatcher.BeginInvoke(priority, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        [Test]
        public void WatchColumnsLoadsLargeBoundListInBackgroundBatchesTest()
        {
            var look = Look();
            var progressive = Progressive();
            var dressingType = look.GetNestedType("Dressing", BindingFlags.NonPublic);
            var dressing = Activator.CreateInstance(dressingType, true);
            var watchColumns = look.GetMethod("WatchColumns", BindingFlags.NonPublic | BindingFlags.Static);

            var items = new ObservableCollection<string>();
            for (var i = 0; i < 30; i++)
            {
                items.Add("Row " + i);
            }

            var grid = new DataGrid();
            BindingOperations.SetBinding(grid, ItemsControl.ItemsSourceProperty, new Binding { Source = items });
            var list = new ContentControl { Content = grid };
            list.Measure(new Size(400, 300));
            list.Arrange(new Rect(0, 0, 400, 300));
            list.UpdateLayout();

            watchColumns.Invoke(null, new object[] { list, "RecentAchievementsDataGrid", dressing });

            // Immediately after attaching, only the first batch is exposed to the DataGrid.
            var isAttached = (bool)progressive.GetMethod("IsAttached").Invoke(null, new object[] { grid });
            Assert.IsTrue(isAttached, "WatchColumns should attach ProgressiveDataGrid to the table.");
            Assert.Less(grid.Items.Count, items.Count, "First render must not expose all 30 items synchronously.");
            Assert.AreEqual(3, grid.Items.Count, "First batch should show the first 3 rows right away.");
            Assert.AreEqual("Row 0", grid.Items[0]);
            Assert.AreEqual("Row 1", grid.Items[1]);
            Assert.AreEqual("Row 2", grid.Items[2]);

            // Drain background batches until all items appear in order.
            var guard = 0;
            while (grid.Items.Count < items.Count && guard++ < 50)
            {
                Pump(grid.Dispatcher, DispatcherPriority.Background);
            }

            Assert.AreEqual(items.Count, grid.Items.Count, "All 30 items must finish loading.");
            for (var i = 0; i < items.Count; i++)
            {
                Assert.AreEqual(items[i], grid.Items[i], "Item order mismatch at index " + i);
            }
        }

        [Test]
        public void DirectItemsSourceSupportsIncrementalResetAndClearTest()
        {
            var progressive = Progressive();
            var attach = progressive.GetMethod("Attach");
            var grid = new DataGrid();
            attach.Invoke(null, new object[] { grid, 48.0, 3, 3, DispatcherPriority.Background });

            var source = new ObservableCollection<string>(Enumerable.Range(0, 20).Select(i => "A" + i));
            grid.ItemsSource = source;

            Assert.AreEqual(3, grid.Items.Count);
            Assert.AreEqual("A0", grid.Items[0]);

            // Wait for full load.
            var guard = 0;
            while (grid.Items.Count < 20 && guard++ < 50)
            {
                Pump(grid.Dispatcher, DispatcherPriority.Background);
            }

            Assert.AreEqual(20, grid.Items.Count);

            // Clearing the source empties the grid immediately.
            source.Clear();
            Assert.AreEqual(0, grid.Items.Count);

            // Refilling streams from the first batch again.
            for (var i = 0; i < 15; i++)
            {
                source.Add("B" + i);
            }

            Assert.LessOrEqual(grid.Items.Count, 15);
            guard = 0;
            while (grid.Items.Count < 15 && guard++ < 50)
            {
                Pump(grid.Dispatcher, DispatcherPriority.Background);
            }

            Assert.AreEqual(15, grid.Items.Count);
            Assert.AreEqual("B0", grid.Items[0]);
            Assert.AreEqual("B14", grid.Items[14]);
        }

        [Test]
        public void InPlaceRefreshYieldsWhenItemsAreUnchangedTest()
        {
            var progressive = Progressive();
            var attach = progressive.GetMethod("Attach");
            var isLoading = progressive.GetMethod("IsLoading");
            var offscreenChunk = (int)progressive.GetField("OffscreenChunkSize").GetRawConstantValue();
            var total = offscreenChunk * 3;

            var grid = new DataGrid { Height = 120, Width = 300 };
            var template = new ControlTemplate(typeof(DataGrid));
            var sv = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ScrollViewer");
            var presenter = new FrameworkElementFactory(typeof(ItemsPresenter));
            sv.AppendChild(presenter);
            template.VisualTree = sv;
            grid.Template = template;

            attach.Invoke(null, new object[] { grid, 48.0, 3, 3, DispatcherPriority.Background });

            var source = new ObservableCollection<string>(Enumerable.Range(0, total).Select(i => "Same" + i));
            grid.ItemsSource = source;

            var guard = 0;
            while ((bool)isLoading.Invoke(null, new object[] { grid }) && guard++ < 200)
            {
                Pump(grid.Dispatcher, DispatcherPriority.Background);
            }

            Assert.AreEqual(total, grid.Items.Count);
            Assert.IsFalse((bool)isLoading.Invoke(null, new object[] { grid }));

            grid.ApplyTemplate();
            grid.Measure(new Size(300, 120));
            grid.Arrange(new Rect(0, 0, 300, 120));
            grid.UpdateLayout();

            var viewer = (ScrollViewer)grid.Template.FindName("PART_ScrollViewer", grid);
            Assert.IsNotNull(viewer, "Test template must provide a ScrollViewer.");
            viewer.ScrollToVerticalOffset(80);
            grid.UpdateLayout();
            Assert.Greater(viewer.VerticalOffset, 1.0, "Grid must be scrolled down before in-place refresh.");

            // Trigger Reset with the exact same item references via the private collection changed handler
            // so RunInPlaceBatch visits identical objects without mutating proxy.
            var itemsField = typeof(ObservableCollection<string>).GetMethod(
                "OnCollectionChanged",
                BindingFlags.Instance | BindingFlags.NonPublic,
                null,
                new[] { typeof(System.Collections.Specialized.NotifyCollectionChangedEventArgs) },
                null);
            Assert.IsNotNull(itemsField);
            itemsField.Invoke(source, new object[]
            {
                new System.Collections.Specialized.NotifyCollectionChangedEventArgs(
                    System.Collections.Specialized.NotifyCollectionChangedAction.Reset)
            });

            // Immediately after Reset, RunInPlaceBatch must have yielded instead of scanning all items in one tick.
            Assert.IsTrue((bool)isLoading.Invoke(null, new object[] { grid }),
                "In-place refresh with unchanged items must yield after one bounded batch.");
            Assert.Greater(viewer.VerticalOffset, 1.0, "Scroll offset must not jump back to the top.");

            guard = 0;
            while ((bool)isLoading.Invoke(null, new object[] { grid }) && guard++ < 50)
            {
                Pump(grid.Dispatcher, DispatcherPriority.Background);
            }

            Assert.IsFalse((bool)isLoading.Invoke(null, new object[] { grid }),
                "Bounded in-place refresh must complete after pumping background ticks.");
            Assert.AreEqual(total, grid.Items.Count);
            Assert.AreEqual("Same0", grid.Items[0]);
            Assert.AreEqual("Same" + (total - 1), grid.Items[total - 1]);
            Assert.Greater(viewer.VerticalOffset, 1.0, "Scroll offset must remain scrolled down after completion.");
        }

        [Test]
        public void FullListAtTopUpdatesInPlaceWithoutClearingTest()
        {
            var progressive = Progressive();
            var attach = progressive.GetMethod("Attach");
            var isLoading = progressive.GetMethod("IsLoading");
            var grid = new DataGrid();
            attach.Invoke(null, new object[] { grid, 48.0, 3, 3, DispatcherPriority.Background });

            var source = new ObservableCollection<string>(Enumerable.Range(0, 12).Select(i => "Old" + i));
            grid.ItemsSource = source;

            var guard = 0;
            while ((bool)isLoading.Invoke(null, new object[] { grid }) && guard++ < 50)
            {
                Pump(grid.Dispatcher, DispatcherPriority.Background);
            }

            Assert.AreEqual(12, grid.Items.Count);

            // Replace items and fire Reset while scrolled at top (VerticalOffset == 0).
            var newSource = new ObservableCollection<string>(Enumerable.Range(0, 15).Select(i => "New" + i));
            grid.ItemsSource = newSource;

            // Must NOT clear down to 3 rows; existing 12 rows stay visible while updating in place.
            Assert.GreaterOrEqual(grid.Items.Count, 12, "Refreshing a filled grid at the top must not flash down to 3 rows.");

            guard = 0;
            while ((bool)isLoading.Invoke(null, new object[] { grid }) && guard++ < 50)
            {
                Pump(grid.Dispatcher, DispatcherPriority.Background);
            }

            Assert.AreEqual(15, grid.Items.Count);
            Assert.AreEqual("New0", grid.Items[0]);
            Assert.AreEqual("New14", grid.Items[14]);
        }

        private sealed class SelectionHolder : System.ComponentModel.INotifyPropertyChanged
        {
            private string selected;
            private ObservableCollection<string> items;
            public event System.ComponentModel.PropertyChangedEventHandler PropertyChanged;
            public string Selected
            {
                get => selected;
                set
                {
                    if (selected != value)
                    {
                        selected = value;
                        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Selected)));
                    }
                }
            }
            public ObservableCollection<string> Items
            {
                get => items;
                set
                {
                    if (!ReferenceEquals(items, value))
                    {
                        items = value;
                        PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs(nameof(Items)));
                    }
                }
            }
        }

        [Test]
        public void SelectionSurvivesRefreshAndPendingBoundSelectionTest()
        {
            var progressive = Progressive();
            var attach = progressive.GetMethod("Attach");
            var isLoading = progressive.GetMethod("IsLoading");
            var source = new ObservableCollection<string>(Enumerable.Range(0, 20).Select(i => "Item" + i));
            var holder = new SelectionHolder { Selected = "Item18", Items = source };

            var grid = new DataGrid();
            BindingOperations.SetBinding(grid, ItemsControl.ItemsSourceProperty, new Binding("Items") { Source = holder });
            BindingOperations.SetBinding(grid, System.Windows.Controls.Primitives.Selector.SelectedItemProperty,
                new Binding("Selected") { Source = holder, Mode = BindingMode.TwoWay });

            attach.Invoke(null, new object[] { grid, 48.0, 3, 3, DispatcherPriority.Background });

            // Immediately after attach, only first 3 rows are loaded, so Item18 is not in proxy yet.
            Assert.AreEqual(3, grid.Items.Count);

            var guard = 0;
            while ((bool)isLoading.Invoke(null, new object[] { grid }) && guard++ < 50)
            {
                Pump(grid.Dispatcher, DispatcherPriority.Background);
            }

            Assert.AreEqual(20, grid.Items.Count);
            Assert.AreEqual("Item18", grid.SelectedItem, "Bound selection requested before row loaded must be applied when row arrives.");

            // Trigger an in-place refresh with a new list that keeps Item18 at a different index.
            holder.Items = new ObservableCollection<string>(new[] { "Top0", "Top1", "Top2", "Item18" }.Concat(Enumerable.Range(0, 16).Select(i => "Other" + i)));

            guard = 0;
            while ((bool)isLoading.Invoke(null, new object[] { grid }) && guard++ < 50)
            {
                Pump(grid.Dispatcher, DispatcherPriority.Background);
            }

            Assert.AreEqual("Item18", grid.SelectedItem, "Selected item must remain selected after data refresh.");
        }

        private sealed class SortRow
        {
            public string Name { get; set; }
            public int Score { get; set; }
        }

        [Test]
        public void SortingMidLoadSortsEntireListTest()
        {
            var progressive = Progressive();
            var attach = progressive.GetMethod("Attach");
            var isLoading = progressive.GetMethod("IsLoading");
            var grid = new DataGrid();
            attach.Invoke(null, new object[] { grid, 48.0, 3, 3, DispatcherPriority.Background });

            var rows = new ObservableCollection<SortRow>(
                Enumerable.Range(0, 20).Select(i => new SortRow { Name = "R" + i, Score = 100 - i }));
            grid.ItemsSource = rows;

            // Mid-load: apply SortDescription ascending on Score (same mechanism as DataGridSortingHelper.ApplyCollectionViewSorting).
            Assert.IsTrue((bool)isLoading.Invoke(null, new object[] { grid }));
            var view = CollectionViewSource.GetDefaultView(grid.ItemsSource);
            view.SortDescriptions.Add(new System.ComponentModel.SortDescription("Score", System.ComponentModel.ListSortDirection.Ascending));
            view.Refresh();

            var guard = 0;
            while ((bool)isLoading.Invoke(null, new object[] { grid }) && guard++ < 50)
            {
                Pump(grid.Dispatcher, DispatcherPriority.Background);
            }

            Assert.AreEqual(20, grid.Items.Count);
            var scores = grid.Items.Cast<SortRow>().Select(r => r.Score).ToList();
            Assert.AreEqual(Enumerable.Range(81, 20).ToList(), scores, "Sorting mid-load must keep the entire list sorted.");
        }

        private sealed class MutableNotifyList : System.Collections.Generic.List<string>, System.Collections.Specialized.INotifyCollectionChanged
        {
            public event System.Collections.Specialized.NotifyCollectionChangedEventHandler CollectionChanged;

            public void RaiseReset()
            {
                CollectionChanged?.Invoke(this, new System.Collections.Specialized.NotifyCollectionChangedEventArgs(
                    System.Collections.Specialized.NotifyCollectionChangedAction.Reset));
            }

            public void InsertAndNotify(int index, string item)
            {
                Insert(index, item);
                CollectionChanged?.Invoke(this, new System.Collections.Specialized.NotifyCollectionChangedEventArgs(
                    System.Collections.Specialized.NotifyCollectionChangedAction.Add, item, index));
            }

            public void AddRangeAndNotify(System.Collections.Generic.IList<string> items)
            {
                foreach (var item in items)
                {
                    InsertAndNotify(Count, item);
                }
            }
        }

        [Test]
        public void AddDuringInPlaceRefreshPreservesAllUpdatesTest()
        {
            var progressive = Progressive();
            var attach = progressive.GetMethod("Attach");
            var isLoading = progressive.GetMethod("IsLoading");
            var grid = new DataGrid();
            attach.Invoke(null, new object[] { grid, 48.0, 3, 3, DispatcherPriority.Background });

            var source = new MutableNotifyList();
            source.AddRange(Enumerable.Range(0, 20).Select(i => "Old" + i));
            grid.ItemsSource = source;

            var guard = 0;
            while ((bool)isLoading.Invoke(null, new object[] { grid }) && guard++ < 50)
            {
                Pump(grid.Dispatcher, DispatcherPriority.Background);
            }

            Assert.AreEqual(20, grid.Items.Count);
            Assert.AreEqual("Old19", grid.Items[19]);

            // Start an in-place refresh with completely new items.
            source.Clear();
            source.AddRange(Enumerable.Range(0, 20).Select(i => "New" + i));
            source.RaiseReset();
            Assert.IsTrue((bool)isLoading.Invoke(null, new object[] { grid }), "In-place refresh should still be loading after first batch.");

            // Insert before the cursor, after the cursor, and append a batch larger than firstBatch.
            source.InsertAndNotify(1, "BeforeCursor");
            source.InsertAndNotify(10, "AfterCursor");
            source.AddRangeAndNotify(Enumerable.Range(0, 5).Select(i => "Tail" + i).ToList());

            guard = 0;
            while ((bool)isLoading.Invoke(null, new object[] { grid }) && guard++ < 100)
            {
                Pump(grid.Dispatcher, DispatcherPriority.Background);
            }

            Assert.IsFalse((bool)isLoading.Invoke(null, new object[] { grid }));
            Assert.AreEqual(source.Count, grid.Items.Count, "Proxy count must match source after adds during in-place refresh.");
            for (var i = 0; i < source.Count; i++)
            {
                Assert.AreEqual(source[i], grid.Items[i], "Stale or out-of-order item at index " + i);
            }
        }

        [Test]
        public void PreClickSortSnapshotIsClearedOnMouseUpAndKeyDownTest()
        {
            var look = Look();
            var snapshotsField = look.GetField("preClickSortStates", BindingFlags.NonPublic | BindingFlags.Static);
            var snapshotType = look.GetNestedType("SortSnapshot", BindingFlags.NonPublic);
            var hasSnapshotField = snapshotType.GetField("HasSnapshot");
            var onMouseUp = look.GetMethod("OnProxiedGridMouseLeftButtonUp", BindingFlags.NonPublic | BindingFlags.Static);
            var onKeyDown = look.GetMethod("OnProxiedGridPreviewKeyDown", BindingFlags.NonPublic | BindingFlags.Static);

            var snapshots = snapshotsField.GetValue(null);
            var getOrCreate = snapshots.GetType().GetMethod("GetOrCreateValue");

            var grid = new DataGrid();
            var snap = getOrCreate.Invoke(snapshots, new object[] { grid });
            hasSnapshotField.SetValue(snap, true);

            onMouseUp.Invoke(null, new object[] { grid, null });
            Assert.IsFalse((bool)hasSnapshotField.GetValue(snap), "MouseLeftButtonUp must clear any unconsumed pre-click sort snapshot.");

            hasSnapshotField.SetValue(snap, true);
            var parameters = new System.Windows.Interop.HwndSourceParameters("KeyTest")
            {
                Width = 10,
                Height = 10,
                ParentWindow = new IntPtr(-3)
            };
            using (var hwndSource = new System.Windows.Interop.HwndSource(parameters))
            {
                var keyArgs = new System.Windows.Input.KeyEventArgs(
                    System.Windows.Input.Keyboard.PrimaryDevice,
                    hwndSource,
                    0,
                    System.Windows.Input.Key.Space);
                onKeyDown.Invoke(null, new object[] { grid, keyArgs });
            }
            Assert.IsFalse((bool)hasSnapshotField.GetValue(snap), "Space key must clear any stale pre-click sort snapshot before keyboard sorting.");
        }
    }
}
