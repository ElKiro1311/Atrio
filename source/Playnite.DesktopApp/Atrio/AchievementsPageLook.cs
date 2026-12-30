using Playnite.Atrio;
using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Playnite.DesktopApp.Atrio
{
    /// <summary>
    /// The page of the achievements add-on with the look of the rest of Atrio: one line of header,
    /// the games and the achievements as two cards with compact rows, and no lines between the parts.
    /// The add-on is not a reference of this project, so its controls are found by name and type.
    /// Only the page on screen changes: nothing goes into the settings of the add-on, its own windows
    /// keep their look, and so do the themes that don't come from Atrio.
    /// </summary>
    internal static class AchievementsPageLook
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private const string OverviewType = "PlayniteAchievements.Views.OverviewControl";
        private const string CardTag = "AtrioCard";

        /// <summary>Height of a row in the list of games, which shows the icon of each game instead of its cover.</summary>
        public const double GameRowHeight = 48;

        /// <summary>Height of a row in the lists of achievements: icon, name and two lines of description.</summary>
        public const double AchievementRowHeight = 58;

        /// <summary>The narrowest the column with the name and description of each achievement gets.</summary>
        public const double AchievementColumnMinWidth = 300;

        /// <summary>The narrowest the column with the name of each game gets.</summary>
        public const double GameColumnMinWidth = 240;

        /// <summary>
        /// The minimum for the column of the names: what it asks for, but never more than 40 % of the table,
        /// so that a narrow window still has room for the dates and the rarity.
        /// </summary>
        public static double GetNameMinWidth(double tableWidth, double wanted)
        {
            if (double.IsNaN(tableWidth) || tableWidth <= 0)
            {
                return wanted;
            }

            return Math.Max(22, Math.Floor(Math.Min(wanted, tableWidth * 0.4)));
        }

        /// <summary>
        /// The colors of the add-on that make it look like two windows. The value is the brush of the
        /// theme to use instead, or null to let the card under them show.
        /// </summary>
        public static readonly IReadOnlyDictionary<string, string> Brushes = new Dictionary<string, string>
        {
            ["PlayAch.Brush.Window.Background"] = null,
            ["PlayAch.Brush.ControlBorder"] = null,
            ["PlayAch.Brush.Border"] = null,
            ["PlayAch.Brush.Surface"] = "AtrioCardBrush",
            ["PlayAch.Brush.Grid.Background"] = null,
            ["PlayAch.Brush.Grid.HeaderBackground"] = null,
            ["PlayAch.Brush.Grid.RowBackground"] = null,
            ["PlayAch.Brush.Grid.RowHoverBackground"] = "AtrioCardHoverBrush",
            ["PlayAch.Brush.Grid.RowSelectedBackground"] = "HighlightGlyphBrush",
            ["PlayAch.Brush.Progress.Fill"] = "GlyphBrush",
            ["PlayAch.Brush.Progress.Border"] = "GlyphBrush",
            ["PlayAch.Brush.Progress.Track"] = "AtrioCardBrush"
        };

        private sealed class Dressing
        {
            public bool Applied;
            public int Pending;
            public int Passes;
        }

        // What the look still has to do on each page of the add-on, held weakly: once the page is let go of, so is it.
        private static readonly ConditionalWeakTable<FrameworkElement, Dressing> dressings =
            new ConditionalWeakTable<FrameworkElement, Dressing>();

        // The page and its buttons come and go with the kept page, so they are held weakly: the last one shown must
        // not stay in memory once the page is let go of.
        private static WeakReference<Panel> buttonsHome;
        private static WeakReference<FrameworkElement> buttons;
        private static bool registered;

        /// <summary>
        /// From now on, every page of the add-on that opens in the main window gets the look.
        /// The buttons of Atrio go into its header, and back to their place while the add-on shows its first steps.
        /// </summary>
        public static void Register(Panel home, FrameworkElement atrioButtons)
        {
            buttonsHome = home == null ? null : new WeakReference<Panel>(home);
            buttons = atrioButtons == null ? null : new WeakReference<FrameworkElement>(atrioButtons);
            if (!registered)
            {
                EventManager.RegisterClassHandler(typeof(UserControl), FrameworkElement.LoadedEvent, new RoutedEventHandler(OnLoaded));
                registered = true;
            }
        }

        /// <summary>The themes of Atrio say so. The classic one and the ones from other people keep the look of the add-on.</summary>
        public static bool ThemeWantsIt()
        {
            return Application.Current?.TryFindResource("AtrioLibraryPanes") as bool? == true;
        }

        private static void OnLoaded(object sender, RoutedEventArgs e)
        {
            if (sender?.GetType().FullName != OverviewType || !(sender is UserControl overview))
            {
                return;
            }

            // With any theme: it is not about the look.
            PictureRetry.Watch(overview.GetType().Assembly);
            // Hidden before it was created, like a page built ahead of time and stowed: the add-on starts it when
            // it makes it, so it has to be stopped again while nobody sees it.
            PageQuiet.Hold(overview);

            if (!(Window.GetWindow(overview) is Windows.MainWindow) || !ThemeWantsIt())
            {
                return;
            }

            try
            {
                Apply(overview);
            }
            catch (Exception exc) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Error(exc, "Failed to give the achievements page the look of Atrio.");
            }
        }

        /// <summary>
        /// Whether the page already has the whole look and none of its tidying is still on its way: the cards and the
        /// rows as Atrio draws them, without the columns it hides or the dates it writes. False until the page has
        /// been dressed and every pass its tables asked for has finished.
        /// </summary>
        public static bool IsDressed(FrameworkElement page)
        {
            if (!ThemeWantsIt())
            {
                return true;
            }

            if (page == null)
            {
                return false;
            }

            var overviews = page.GetType().FullName == OverviewType ?
                new[] { page } :
                ElementTreeHelper.FindVisualChildren<FrameworkElement>(page).Where(a => a.GetType().FullName == OverviewType).ToArray();
            if (overviews.Length == 0)
            {
                return false;
            }

            foreach (var overview in overviews)
            {
                if (!dressings.TryGetValue(overview, out var dressing) || !dressing.Applied ||
                    dressing.Passes == 0 || dressing.Pending != 0)
                {
                    return false;
                }

                if (!LooksDressed(overview))
                {
                    return false;
                }
            }

            return true;
        }

        // The page itself already as Atrio dresses it: its dates are written in its language and the columns it
        // hides are gone. Every table is looked at, not only the ones that said they were being tidied, so the page
        // is never shown with the look half on even if a pass was missed.
        private static bool LooksDressed(FrameworkElement overview)
        {
            var keyProperty = overview.GetType().Assembly.GetType("PlayniteAchievements.Views.Helpers.ColumnVisibilityHelper")?.
                GetField("ColumnKeyProperty", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as DependencyProperty;
            var needsTidy = false;
            foreach (var name in new[] { "GameSummariesGridControl", "RecentAchievementsDataGrid", "GameAchievementsGrid" })
            {
                if (!(overview.FindName(name) is FrameworkElement list))
                {
                    continue;
                }

                var listNeedsTidy = false;
                foreach (var grid in ElementTreeHelper.FindVisualChildren<DataGrid>(list))
                {
                    if (name == "GameSummariesGridControl" && keyProperty != null && !HasCaptures(ProgressiveDataGrid.GetSource(grid) ?? grid.ItemsSource))
                    {
                        foreach (var column in grid.Columns)
                        {
                            if ((column.GetValue(keyProperty) as string) == "Captures" && column.Visibility != Visibility.Collapsed)
                            {
                                listNeedsTidy = true;
                            }
                        }
                    }

                    foreach (var text in ElementTreeHelper.FindVisualChildren<TextBlock>(grid))
                    {
                        if (HasOriginalDates(text, TextBlock.TextProperty))
                        {
                            listNeedsTidy = true;
                        }
                    }

                    foreach (var cell in ElementTreeHelper.FindVisualChildren<DataGridCell>(grid))
                    {
                        if (HasOriginalDates(cell, FrameworkElement.ToolTipProperty))
                        {
                            listNeedsTidy = true;
                        }
                    }
                }

                if (listNeedsTidy)
                {
                    needsTidy = true;
                    TidyColumns(list, name);
                }
            }

            return !needsTidy;
        }

        private static bool HasOriginalDates(DependencyObject target, DependencyProperty property)
        {
            var binding = BindingOperations.GetMultiBinding(target, property);
            return binding?.Converter != null && binding.Converter.GetType().Name == "DateDisplayModeConverter";
        }

        private static void Apply(UserControl overview)
        {
            var dressing = dressings.GetOrCreateValue(overview);
            dressing.Applied = true;
            foreach (var pair in Brushes)
            {
                overview.Resources[pair.Key] = pair.Value == null ? (Brush)System.Windows.Media.Brushes.Transparent :
                    Application.Current.TryFindResource(pair.Value) as Brush ?? System.Windows.Media.Brushes.Transparent;
            }

            // The add-on leaves room for the caption of a window, which in Atrio is the bar on top.
            if (overview.FindName("HeaderCaptionSpacerRow") is RowDefinition spacer)
            {
                spacer.Height = new GridLength(0);
            }

            if (overview.Content is Border root)
            {
                root.Padding = new Thickness(20, 6, 20, 14);
            }

            MoveButtons(overview);
            if (overview.FindName("OverviewContent") is Grid content)
            {
                MakeCards(content);
            }

            // The column of captures stays only for whoever has captures of their unlocks, which are all in the recent list.
            var recent = overview.FindName("RecentAchievementsDataGrid") as FrameworkElement;
            var noCaptures = !HasCaptures(recent?.GetType().GetProperty("ItemsSource")?.GetValue(recent) as System.Collections.IEnumerable);
            foreach (var name in new[] { "GameSummariesGridControl", "RecentAchievementsDataGrid", "GameAchievementsGrid" })
            {
                if (overview.FindName(name) is FrameworkElement list)
                {
                    var games = name == "GameSummariesGridControl";
                    SetProperty(list, "FixedRowHeight", (double?)(games ? GameRowHeight : AchievementRowHeight));
                    if (games)
                    {
                        // The icon of each game instead of its cover.
                        SetProperty(list, "UseCoverImages", false);
                    }
                    else
                    {
                        if (noCaptures)
                        {
                            SetProperty(list, "HiddenColumnKeys", new List<string> { "Captures" });
                        }

                        if (name == "GameAchievementsGrid")
                        {
                            // Every row is from the game whose name is on top.
                            SetProperty(list, "ShowGameColumn", false);
                        }
                    }

                    list.Margin = new Thickness(8, 0, 8, 10);
                    WatchColumns(list, name, dressing);
                }
            }

            if (overview.FindName("MiniShowcaseStrip") is Border strip)
            {
                strip.BorderThickness = new Thickness(0);
                strip.Margin = new Thickness(0, 12, 0, -14);
            }
        }

        /// <summary>Two cards under the lists, and some room between them instead of the line that splits them.</summary>
        private static void MakeCards(Grid content)
        {
            if (content.ColumnDefinitions.Count != 3)
            {
                return;
            }

            content.ColumnDefinitions[1].Width = new GridLength(14);
            foreach (var splitter in content.Children.OfType<GridSplitter>())
            {
                // Still there to drag, without the line.
                splitter.Opacity = 0;
            }

            foreach (UIElement child in content.Children)
            {
                if (Grid.GetRow(child) != 0)
                {
                    continue;
                }

                // The headers of both lists, inside the cards now.
                if (child is Border header && header.Tag == null && Grid.GetColumn(child) == 0)
                {
                    header.Padding = new Thickness(16, 0, 10, 0);
                }
                else if (child is Grid headers && Grid.GetColumn(child) == 2)
                {
                    foreach (var part in headers.Children.OfType<Border>())
                    {
                        part.Padding = new Thickness(16, 0, 10, 0);
                    }
                }
            }

            if (content.Children.OfType<Border>().Any(a => a.Tag as string == CardTag))
            {
                return;
            }

            foreach (var column in new[] { 0, 2 })
            {
                var card = new Border { Tag = CardTag, IsHitTestVisible = false, SnapsToDevicePixels = true };
                card.SetResourceReference(Border.BackgroundProperty, "AtrioCardBrush");
                card.SetResourceReference(Border.CornerRadiusProperty, "AtrioCardRadius");
                Grid.SetColumn(card, column);
                Grid.SetRowSpan(card, 2);
                Panel.SetZIndex(card, -1);
                content.Children.Insert(0, card);
            }
        }

        /// <summary>
        /// "Update achievements" and "Accounts and settings" take the place of the refresh controls of the add-on,
        /// which do the same with fewer words.
        /// </summary>
        private static void MoveButtons(UserControl overview)
        {
            var refresh = (overview.FindName("RefreshModeSelectionButton") as FrameworkElement)?.Parent as Panel;
            if (!(refresh?.Parent is Panel header) || !TryGetTarget(buttons, out var atrioButtons))
            {
                return;
            }

            refresh.Visibility = Visibility.Collapsed;
            if (atrioButtons.Parent == header)
            {
                return;
            }

            (atrioButtons.Parent as Panel)?.Children.Remove(atrioButtons);
            atrioButtons.HorizontalAlignment = HorizontalAlignment.Left;
            atrioButtons.VerticalAlignment = VerticalAlignment.Center;
            atrioButtons.Margin = new Thickness(12, 0, 0, 0);
            header.Children.Add(atrioButtons);

            overview.Unloaded += (_, __) => overview.Dispatcher.BeginInvoke(new Action(() =>
            {
                // A page that leaves for good, like when the add-on builds it again, gives the buttons back.
                if (!overview.IsLoaded && atrioButtons.Parent == header &&
                    TryGetTarget(buttonsHome, out var home) && home.IsLoaded)
                {
                    header.Children.Remove(atrioButtons);
                    atrioButtons.HorizontalAlignment = HorizontalAlignment.Right;
                    atrioButtons.VerticalAlignment = VerticalAlignment.Top;
                    atrioButtons.Margin = HomeMargin;
                    home.Children.Add(atrioButtons);
                }
            }), DispatcherPriority.Background);
        }

        private static bool TryGetTarget<T>(WeakReference<T> reference, out T target) where T : class
        {
            if (reference != null)
            {
                return reference.TryGetTarget(out target);
            }

            target = null;
            return false;
        }

        /// <summary>
        /// Each time one of its tables is shown, the add-on lays the columns out again from the widths it saved. A
        /// kept page would come back with other columns than it had when left, so its tables don't listen for that
        /// while the page is away.
        /// </summary>
        public static void KeepColumns(FrameworkElement page)
        {
            var quiet = new List<KeyValuePair<DataGrid, DependencyPropertyChangedEventHandler>>();
            page.AddHandler(PageKeeper.LeavingEvent, new RoutedEventHandler((_, __) =>
            {
                try
                {
                    foreach (var grid in ElementTreeHelper.FindVisualChildren<DataGrid>(page))
                    {
                        var handler = GetShownHandler(grid);
                        if (handler != null)
                        {
                            grid.IsVisibleChanged -= handler;
                            quiet.Add(new KeyValuePair<DataGrid, DependencyPropertyChangedEventHandler>(grid, handler));
                        }
                    }
                }
                catch (Exception exc) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    logger.Error(exc, "Failed to keep the columns of the achievements page.");
                }
            }));

            // Raised once the page is on screen again: everything in it has already been told it is visible.
            page.AddHandler(PageKeeper.ReturnedEvent, new RoutedEventHandler((_, __) =>
            {
                quiet.ForEach(a => a.Key.IsVisibleChanged += a.Value);
                quiet.Clear();
            }));
        }

        // What the add-on runs when a table is shown, or null if the table has none attached.
        private static DependencyPropertyChangedEventHandler GetShownHandler(DataGrid grid)
        {
            var service = GetColumnService(grid);
            var type = service?.GetType();
            if (type?.GetField("_isAttached", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(service) as bool? != true)
            {
                return null;
            }

            var method = type.GetMethod("Grid_IsVisibleChanged", BindingFlags.NonPublic | BindingFlags.Instance);
            return method == null ? null :
                Delegate.CreateDelegate(typeof(DependencyPropertyChangedEventHandler), service, method, false) as DependencyPropertyChangedEventHandler;
        }

        /// <summary>What lays out the columns of a table, held by the control of the add-on that owns it.</summary>
        private static object GetColumnService(DataGrid grid)
        {
            for (DependencyObject up = grid; up != null; up = VisualTreeHelper.GetParent(up))
            {
                if (up is UserControl control)
                {
                    var service = control.GetType().GetField("_columnPersistence", BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(control);
                    if (service != null)
                    {
                        return service;
                    }
                }
            }

            return null;
        }

        /// <summary>Where the buttons go while the add-on shows its first steps.</summary>
        public static Thickness HomeMargin { get; set; }

        private static readonly DependencyProperty WatchedProperty =
            DependencyProperty.RegisterAttached("Watched", typeof(bool), typeof(AchievementsPageLook), new PropertyMetadata(false));

        // Incremented each time WatchColumns scans a list for its DataGrid tables; used by tests to verify
        // LayoutUpdated is detached once the table is found.
        private static int attachCalls;

        /// <summary>
        /// The add-on lays out its columns and reads its display settings when a list loads and when it gets
        /// new rows, like after choosing a game, so the columns are tidied after each of those.
        /// </summary>
        private static void WatchColumns(FrameworkElement list, string name, Dressing dressing)
        {
            var pending = false;
            var layoutWatched = false;
            EventHandler onLayoutUpdated = null;

            void Schedule()
            {
                if (pending)
                {
                    return;
                }

                pending = true;
                dressing.Pending++;
                list.Dispatcher.BeginInvoke(new Action(() =>
                {
                    pending = false;
                    try
                    {
                        TidyColumns(list, name);
                    }
                    finally
                    {
                        dressing.Passes++;
                        dressing.Pending--;
                    }
                }), DispatcherPriority.ContextIdle);
            }

            bool Attach()
            {
                attachCalls++;
                var found = false;
                foreach (var grid in ElementTreeHelper.FindVisualChildren<DataGrid>(list))
                {
                    found = true;
                    if (!(bool)grid.GetValue(WatchedProperty))
                    {
                        grid.SetValue(WatchedProperty, true);
                        ProgressiveDataGrid.Attach(grid, name == "GameSummariesGridControl" ? GameRowHeight : AchievementRowHeight);
                        ProgressiveDataGrid.SetCompletedCallback(grid, Schedule);
                        grid.AddHandler(UIElement.PreviewMouseLeftButtonDownEvent, new MouseButtonEventHandler(OnProxiedGridPreviewMouseLeftButtonDown), true);
                        grid.AddHandler(UIElement.MouseLeftButtonUpEvent, new MouseButtonEventHandler(OnProxiedGridMouseLeftButtonUp), true);
                        grid.AddHandler(UIElement.PreviewKeyDownEvent, new KeyEventHandler(OnProxiedGridPreviewKeyDown), true);
                        grid.Sorting += OnProxiedGridSorting;
                        grid.LoadingRow += (_, __) => Schedule();
                        grid.SizeChanged += (_, e) =>
                        {
                            if (e.WidthChanged)
                            {
                                Schedule();
                            }
                        };
                        Schedule();
                    }
                }

                return found;
            }

            void StopWatchingLayout()
            {
                if (layoutWatched)
                {
                    layoutWatched = false;
                    list.LayoutUpdated -= onLayoutUpdated;
                }
            }

            void StartWatchingLayout()
            {
                if (!layoutWatched)
                {
                    layoutWatched = true;
                    list.LayoutUpdated += onLayoutUpdated;
                }
            }

            void OnLayoutUpdated(object sender, EventArgs e)
            {
                if (Attach())
                {
                    StopWatchingLayout();
                }
            }

            onLayoutUpdated = OnLayoutUpdated;

            void Watch()
            {
                var found = Attach();
                if (!(bool)list.GetValue(WatchedProperty))
                {
                    // A list that waits hidden, like the one of the chosen game, builds its table when it shows.
                    list.SetValue(WatchedProperty, true);
                    if (!found)
                    {
                        // The table of the list is made in its template, after the page has loaded: look for it as
                        // it lays out, and stop listening as soon as it is found and watched.
                        StartWatchingLayout();
                    }

                    list.IsVisibleChanged += (_, __) =>
                    {
                        if (list.IsVisible)
                        {
                            list.Dispatcher.BeginInvoke(new Action(() =>
                            {
                                if (Attach())
                                {
                                    StopWatchingLayout();
                                }
                                else
                                {
                                    StartWatchingLayout();
                                }

                                // Re-tidy columns and dates once whenever a list becomes visible again, even if its
                                // tables were already watched.
                                Schedule();
                            }), DispatcherPriority.Loaded);
                        }
                        else
                        {
                            StopWatchingLayout();
                        }
                    };
                }

                Schedule();
            }

            Watch();
        }

        /// <summary>
        /// No column of captures while there are none to show, a narrow column for the icon of each game,
        /// only the bar under the name of a game, and room for the names of the achievements.
        /// </summary>
        private static void TidyColumns(FrameworkElement list, string name)
        {
            try
            {
                var keyProperty = list.GetType().Assembly.GetType("PlayniteAchievements.Views.Helpers.ColumnVisibilityHelper")?.
                    GetField("ColumnKeyProperty", BindingFlags.Public | BindingFlags.Static)?.GetValue(null) as DependencyProperty;
                if (keyProperty == null)
                {
                    return;
                }

                var games = name == "GameSummariesGridControl";
                if (games)
                {
                    // The counts by rarity are on the right as soon as the game is chosen.
                    SetProperty(list, "ShowRarityBadgesBelowProgress", false);
                }

                // A list can have more than one table, like the one by categories of a game.
                foreach (var grid in ElementTreeHelper.FindVisualChildren<DataGrid>(list))
                {
                    TidyColumns(grid, keyProperty, name, games);
                }
            }
            catch (Exception exc) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Error(exc, "Failed to tidy the columns of the achievements page.");
            }
        }

        /// <summary>
        /// The dates of the add-on, in the language of Atrio. The add-on writes them the way Windows does
        /// ("10/10/2026 7:24 PM"), on purpose; only what this page shows changes, not how anything reads a date.
        /// </summary>
        private sealed class LocalDates : IMultiValueConverter
        {
            public readonly IMultiValueConverter Original;

            public LocalDates(IMultiValueConverter original)
            {
                Original = original;
            }

            public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
            {
                var mode = values?.Length > 1 ? values[1]?.ToString() : null;
                if (!(values?.Length > 0 && values[0] is DateTime local) || local == DateTime.MinValue || mode == "Relative")
                {
                    return Original.Convert(values, targetType, parameter, culture);
                }

                if (parameter as string == "Exact")
                {
                    // The tooltip with the whole date, for when the cell shows less.
                    return mode == "DateOnly" ? Playnite.Converters.AchievementDateConverter.Format(local, true) : null;
                }

                return Playnite.Converters.AchievementDateConverter.Format(local, mode != "DateOnly");
            }

            public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
            {
                return Original.ConvertBack(value, targetTypes, parameter, culture);
            }
        }

        // Kept weakly by its original converter: the converters belong to the page, and must go with it.
        private static readonly ConditionalWeakTable<IMultiValueConverter, LocalDates> localDates =
            new ConditionalWeakTable<IMultiValueConverter, LocalDates>();

        /// <summary>The cells of a table that show a date of the add-on take it written by <see cref="LocalDates"/>.</summary>
        private static void LocalizeDates(DataGrid grid)
        {
            foreach (var text in ElementTreeHelper.FindVisualChildren<TextBlock>(grid))
            {
                Rebind(text, TextBlock.TextProperty);
            }

            foreach (var cell in ElementTreeHelper.FindVisualChildren<DataGridCell>(grid))
            {
                Rebind(cell, FrameworkElement.ToolTipProperty);
            }
        }

        private static void Rebind(DependencyObject target, DependencyProperty property)
        {
            var binding = BindingOperations.GetMultiBinding(target, property);
            if (!(binding?.Converter is IMultiValueConverter converter) || converter is LocalDates || converter.GetType().Name != "DateDisplayModeConverter")
            {
                return;
            }

            var local = new MultiBinding
            {
                Converter = localDates.GetValue(converter, original => new LocalDates(original)),
                ConverterParameter = binding.ConverterParameter,
                Mode = BindingMode.OneWay
            };
            foreach (var part in binding.Bindings)
            {
                local.Bindings.Add(part);
            }

            BindingOperations.SetBinding(target, property, local);
        }

        /// <summary>
        /// The add-on keeps the minimum width it found on each column the first time, and puts it back each time
        /// it lays the columns out. The minimum of the names goes there too, so that the add-on itself makes room
        /// for it by narrowing the other columns, instead of the table running past the edge of its card.
        /// </summary>
        private static bool SetConfiguredMinWidth(Assembly addon, DataGridColumn column, double width)
        {
            var helper = addon.GetType("PlayniteAchievements.Views.Helpers.ColumnWidthNormalization");
            var table = helper?.GetField("ConfiguredMinWidths", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
            var storedType = helper?.GetNestedType("ConfiguredColumnMinWidth", BindingFlags.NonPublic);
            var value = storedType?.GetProperty("Value");
            if (table == null || value == null)
            {
                return false;
            }

            var arguments = new object[] { column, null };
            if (!(bool)table.GetType().GetMethod("TryGetValue").Invoke(table, arguments))
            {
                arguments[1] = Activator.CreateInstance(storedType, true);
                table.GetType().GetMethod("Add").Invoke(table, new[] { column, arguments[1] });
            }

            if (value.GetValue(arguments[1]) is double current && Math.Abs(current - width) < 0.5)
            {
                return false;
            }

            value.SetValue(arguments[1], width);
            return true;
        }

        /// <summary>Asks the control that owns the table to lay its columns out again, to the width of its card.</summary>
        private static void LayOutAgain(DataGrid grid)
        {
            var service = GetColumnService(grid);
            service?.GetType().GetMethod("NormalizeToContainer")?.Invoke(service, new object[] { false });
        }

        private static void TidyColumns(DataGrid grid, DependencyProperty keyProperty, string name, bool games)
        {
            LocalizeDates(grid);
            var layOutAgain = false;
            foreach (var column in grid.Columns)
            {
                var key = column.GetValue(keyProperty) as string;
                if (games && key == "Captures" && !HasCaptures(ProgressiveDataGrid.GetSource(grid) ?? grid.ItemsSource))
                {
                    column.Visibility = Visibility.Collapsed;
                }
                else if (key == "Achievement" || key == "GameSummaryName")
                {
                    // The names have room, as long as the table is wide enough for the other columns too.
                    // The list of games fits as it is, and laying it out again would widen the column of the icons.
                    var wanted = GetNameMinWidth(grid.ActualWidth, key == "Achievement" ? AchievementColumnMinWidth : GameColumnMinWidth);
                    if (!games && SetConfiguredMinWidth(keyProperty.OwnerType.Assembly, column, wanted))
                    {
                        layOutAgain = true;
                    }

                    if (column.MinWidth != wanted)
                    {
                        column.MinWidth = wanted;
                    }
                }
                else if (games && key == "Cover" && !(bool)column.GetValue(WatchedProperty) && grid.IsVisible && grid.Items.Count > 0)
                {
                    // Once: from then on the width is the player's, who may drag it.
                    column.Width = new DataGridLength(GameRowHeight + 12);
                    column.SetValue(WatchedProperty, true);
                }
            }

            if (layOutAgain && grid.IsVisible)
            {
                LayOutAgain(grid);
            }
        }

        private static bool HasCaptures(System.Collections.IEnumerable items)
        {
            return items?.Cast<object>().Any(a => a?.GetType().GetProperty("HasCaptures")?.GetValue(a) as bool? == true) == true;
        }

        private static readonly ConditionalWeakTable<DataGrid, SortSnapshot> preClickSortStates =
            new ConditionalWeakTable<DataGrid, SortSnapshot>();

        private sealed class SortSnapshot
        {
            public bool HasSnapshot;
            public string Path;
            public System.ComponentModel.ListSortDirection? Direction;
        }

        private static bool IsInsideColumnHeader(DependencyObject start, DataGrid stopAt)
        {
            for (var current = start; current != null && !ReferenceEquals(current, stopAt); current = VisualTreeHelper.GetParent(current))
            {
                if (current is DataGridColumnHeader)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool TryGetGridSortContext(
            DataGrid grid,
            out UserControl overview,
            out object vm,
            out Type vmType,
            out string pathProp,
            out string dirProp,
            out string sortMethod,
            out string defaultMethod,
            out string resetMethod,
            out string helperTypeName,
            out string surfaceTypeName,
            out string surfaceName,
            out bool passVisibleDirection)
        {
            overview = null;
            vm = null;
            vmType = null;
            pathProp = null;
            dirProp = null;
            sortMethod = null;
            defaultMethod = null;
            resetMethod = null;
            helperTypeName = null;
            surfaceTypeName = null;
            surfaceName = null;
            passVisibleDirection = false;

            overview = FindOverviewAncestor(grid);
            if (overview == null)
            {
                return false;
            }

            var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            vm = overview.GetType().GetField("_viewModel", flags)?.GetValue(overview) ?? overview.DataContext;
            if (vm == null)
            {
                return false;
            }

            vmType = vm.GetType();
            var source = ProgressiveDataGrid.GetSource(grid);
            if (source == null)
            {
                return false;
            }

            if (ReferenceEquals(source, vmType.GetProperty("GameSummaries")?.GetValue(vm)))
            {
                pathProp = "OverviewSortPath";
                dirProp = "OverviewSortDirection";
                sortMethod = "SortGameSummaries";
                defaultMethod = "ApplyDefaultOverviewSort";
                resetMethod = "ResetOverviewSortDirection";
                helperTypeName = "PlayniteAchievements.Services.GameSummariesSortHelper";
                surfaceTypeName = "PlayniteAchievements.Services.GameSummariesSortSurface";
                surfaceName = "Overview";
                passVisibleDirection = false;
                return true;
            }

            if (ReferenceEquals(source, vmType.GetProperty("RecentAchievements")?.GetValue(vm)))
            {
                pathProp = "RecentSortPath";
                dirProp = "RecentSortDirection";
                sortMethod = "SortRecentAchievements";
                defaultMethod = "ApplyDefaultRecentSort";
                resetMethod = "ResetRecentAchievementsSortDirection";
                helperTypeName = "PlayniteAchievements.Services.Achievements.AchievementSortHelper";
                surfaceTypeName = "PlayniteAchievements.Services.Achievements.AchievementSortSurface";
                surfaceName = "OverviewRecentAchievements";
                passVisibleDirection = true;
                return true;
            }

            if (ReferenceEquals(source, vmType.GetProperty("SelectedGameAchievements")?.GetValue(vm)))
            {
                pathProp = "SelectedGameSortPath";
                dirProp = "SelectedGameSortDirection";
                sortMethod = "SortSelectedGameAchievements";
                defaultMethod = "ApplyDefaultSelectedGameSort";
                resetMethod = "ResetAchievementsSortDirection";
                helperTypeName = "PlayniteAchievements.Services.Achievements.AchievementSortHelper";
                surfaceTypeName = "PlayniteAchievements.Services.Achievements.AchievementSortSurface";
                surfaceName = "OverviewSelectedGame";
                passVisibleDirection = true;
                return true;
            }

            return false;
        }

        private static void ClearPreClickSortSnapshot(DataGrid grid)
        {
            if (grid != null && preClickSortStates.TryGetValue(grid, out var snapshot))
            {
                snapshot.HasSnapshot = false;
            }
        }

        private static void OnProxiedGridMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        {
            if (sender is DataGrid grid)
            {
                ClearPreClickSortSnapshot(grid);
            }
        }

        private static void OnProxiedGridPreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (sender is DataGrid grid && (e.Key == Key.Space || e.Key == Key.Enter))
            {
                ClearPreClickSortSnapshot(grid);
            }
        }

        private static void OnProxiedGridPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (!(sender is DataGrid grid) || !ProgressiveDataGrid.IsAttached(grid))
            {
                return;
            }

            if (!IsInsideColumnHeader(e.OriginalSource as DependencyObject, grid))
            {
                ClearPreClickSortSnapshot(grid);
                return;
            }

            try
            {
                if (!TryGetGridSortContext(grid, out _, out var vm, out var vmType, out var pathProp, out var dirProp,
                    out _, out _, out _, out _, out _, out _, out _))
                {
                    return;
                }

                var snapshot = preClickSortStates.GetOrCreateValue(grid);
                snapshot.Path = vmType.GetProperty(pathProp)?.GetValue(vm) as string;
                snapshot.Direction = vmType.GetProperty(dirProp)?.GetValue(vm) as System.ComponentModel.ListSortDirection?;
                snapshot.HasSnapshot = true;
            }
            catch (Exception exc) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Error(exc, "Failed to capture sorting state before click on the achievements page.");
            }
        }

        /// <summary>
        /// The achievements add-on's OverviewViewModel.SortDataGrid compares DataGrid.ItemsSource by reference
        /// against its own ObservableCollections. When ProgressiveDataGrid wraps ItemsSource in a proxy, that
        /// reference check silently skips sorting. This handler runs right after the add-on's handler: if the
        /// add-on already reset to the default sort during this click (changing the view model's sort path/direction
        /// compared to the snapshot taken in PreviewMouseLeftButtonDown), it keeps that result; otherwise it resolves
        /// the next sort action and calls the matching Sort* method directly.
        /// </summary>
        private static void OnProxiedGridSorting(object sender, DataGridSortingEventArgs e)
        {
            if (!(sender is DataGrid grid) || e?.Column == null || string.IsNullOrWhiteSpace(e.Column.SortMemberPath) ||
                !ProgressiveDataGrid.IsAttached(grid))
            {
                return;
            }

            try
            {
                if (!TryGetGridSortContext(grid, out var overview, out var vm, out var vmType,
                    out var pathProp, out var dirProp, out var sortMethod, out var defaultMethod, out var resetMethod,
                    out var helperTypeName, out var surfaceTypeName, out var surfaceName, out var passVisibleDirection))
                {
                    return;
                }

                var flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
                var overviewType = overview.GetType();
                var asm = overviewType.Assembly;

                var currentPath = vmType.GetProperty(pathProp)?.GetValue(vm) as string;
                var currentDir = vmType.GetProperty(dirProp)?.GetValue(vm) as System.ComponentModel.ListSortDirection?;
                var snapshot = preClickSortStates.GetOrCreateValue(grid);
                var hasPreClickSnapshot = snapshot.HasSnapshot;
                var preClickPath = snapshot.Path;
                var preClickDir = snapshot.Direction;
                snapshot.HasSnapshot = false;

                // If the add-on's own Sorting handler already changed the view model sort state (ResetToDefault)
                // during this click, do not override it by resolving a second step on top of the reset state.
                if (hasPreClickSnapshot &&
                    (!string.Equals(preClickPath, currentPath, StringComparison.Ordinal) || preClickDir != currentDir))
                {
                    return;
                }

                var settings = overviewType.GetField("_settings", flags)?.GetValue(overview) ??
                               vmType.GetField("_settings", flags)?.GetValue(vm);
                var persisted = settings?.GetType().GetProperty("Persisted")?.GetValue(settings);
                var helperType = asm.GetType(helperTypeName);
                var surfaceType = asm.GetType(surfaceTypeName);
                var resolve = helperType?.GetMethod("ResolveGridSortAction", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (resolve == null || surfaceType == null)
                {
                    return;
                }

                var surface = Enum.Parse(surfaceType, surfaceName);
                var args = passVisibleDirection
                    ? new object[] { e.Column.SortMemberPath, currentPath, currentDir, persisted, surface, e.Column.SortDirection }
                    : new object[] { e.Column.SortMemberPath, currentPath, currentDir, persisted, surface };

                var action = resolve.Invoke(null, args);
                if (action == null)
                {
                    return;
                }

                var actionType = action.GetType();
                var kind = Convert.ToInt32(actionType.GetProperty("Kind")?.GetValue(action));
                if (kind == 1) // ApplySort
                {
                    var sortPath = actionType.GetProperty("SortMemberPath")?.GetValue(action) as string;
                    var sortDir = actionType.GetProperty("Direction")?.GetValue(action) as System.ComponentModel.ListSortDirection?;
                    if (!string.IsNullOrWhiteSpace(sortPath) && sortDir.HasValue)
                    {
                        vmType.GetMethod(sortMethod, flags)?.Invoke(vm, new object[] { sortPath, sortDir.Value });
                    }
                }
                else if (kind == 2) // ResetToDefault
                {
                    vmType.GetMethod(defaultMethod, flags)?.Invoke(vm, null);
                }

                overviewType.GetMethod(resetMethod, flags)?.Invoke(overview, null);
            }
            catch (Exception exc) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Error(exc, "Failed to apply sorting on the achievements page.");
            }
        }

        private static UserControl FindOverviewAncestor(DependencyObject start)
        {
            for (DependencyObject up = start; up != null; up = VisualTreeHelper.GetParent(up))
            {
                if (up is UserControl control && control.GetType().FullName == OverviewType)
                {
                    return control;
                }
            }

            return null;
        }

        private static void SetProperty(DependencyObject control, string name, object value)
        {
            var field = control.GetType().GetField(name + "Property", BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy);
            if (field?.GetValue(null) is DependencyProperty property)
            {
                control.SetValue(property, value);
            }
            else
            {
                control.GetType().GetProperty(name)?.SetValue(control, value);
            }
        }
    }
}
