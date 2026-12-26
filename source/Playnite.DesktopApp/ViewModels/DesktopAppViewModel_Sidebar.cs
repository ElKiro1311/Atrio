using Playnite.Atrio;
using Playnite.Common;
using Playnite.Database;
using Playnite.Extensions.Markup;
using Playnite.SDK;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Playnite.DesktopApp.ViewModels
{
    public class SidebarWrapperItem : ObservableObject
    {
        public enum SourceType
        {
            Builtin,
            Extension,
            SoftwareTool
        }

        private static ILogger logger = LogManager.GetLogger();
        private DesktopAppViewModel model;
        public RelayCommand<object> Command { get; set; }

        public SidebarItem SideItem { get; }

        public SiderbarItemType Type
        {
            get => SideItem.Type;
        }

        public string Title
        {
            get => SideItem.Title;
        }

        public Thickness IconPadding
        {
            get => SideItem.IconPadding;
            set { }
        }

        public double ProgressValue
        {
            get => SideItem.ProgressValue;
            set { }
        }

        public double ProgressMaximum
        {
            get => SideItem.ProgressMaximum;
            set { }
        }

        public bool Visible
        {
            get => SideItem.Visible;
            set { }
        }

        public object IconObject => SdkHelpers.ResolveUiItemIcon(SideItem.Icon);

        /// <summary>Goes to the lower group of the sidebar in themes that have one.</summary>
        public bool PlaceAtBottom => SideItem is AtrioSidebarItem item && item.PlaceAtBottom;

        private bool selected;
        public bool Selected
        {
            get => selected;
            set
            {
                if (SideItem.Type == SiderbarItemType.Button)
                {
                    return;
                }

                selected = value;
                OnPropertyChanged();
            }
        }

        public SidebarWrapperItem(SidebarItem item, DesktopAppViewModel model)
        {
            this.model = model;
            SideItem = item;
            Command = new RelayCommand<object>(Activation);
            item.PropertyChanged += Item_PropertyChanged;
        }

        private void Item_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            OnPropertyChanged(e.PropertyName);
        }

        private void Activation(object arg)
        {
            if (SideItem.Type == SiderbarItemType.Button)
            {
                try
                {
                    SideItem.Activated();
                }
                catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    logger.Error(e, "Failed to activate sidebar item.");
                }
            }
            else
            {
                // A click: the tab is marked in the act and the page opens once that is painted.
                model.Tabs.Request(this);
            }
        }

        /// <summary>The switch from code: the page is in place when this returns, as the callers count on.</summary>
        internal void ActivateNow()
        {
            model.Tabs.SwitchNow(this);
        }
    }

    public class MainSidebarViewItem : SidebarItem
    {
        private Control view;
        private DesktopAppViewModel model;

        public ApplicationView AppView { get; }

        public MainSidebarViewItem(Control view, DesktopAppViewModel model, ApplicationView appView)
        {
            this.view = view;
            this.AppView = appView;
            this.model = model;
            Type = SiderbarItemType.View;
            PageKeeper.SetKeep(view, true);
            Opened = () =>
            {
                if (AppView == ApplicationView.Statistics)
                {
                    model.LibraryStats.Calculate();
                }

                return view;
            };
        }
    }

    public class AtrioSidebarItem : SidebarItem
    {
        public bool PlaceAtBottom { get; set; }

        public AtrioSidebarItem(Control view, Action opened = null)
        {
            Type = SiderbarItemType.View;
            // The browser is a window of its own inside the page: that one is taken off as before.
            PageKeeper.SetKeep(view, !(view is Controls.Views.BrowserView));
            Opened = () =>
            {
                opened?.Invoke();
                return view;
            };
        }

        public AtrioSidebarItem(Action activated)
        {
            Type = SiderbarItemType.Button;
            Activated = activated;
        }
    }

    public class SoftwareToolSidebarItem : SidebarItem
    {
        private AppSoftware app;
        private DesktopAppViewModel model;

        public SoftwareToolSidebarItem(AppSoftware app, DesktopAppViewModel model)
        {
            this.app = app;
            this.model = model;
            Type = SiderbarItemType.Button;
            Icon = app.Icon;
            Title = app.Name;
            Activated = () => model.StartSoftwareToolCommand.Execute(app);
        }
    }

    public partial class DesktopAppViewModel
    {
        private ObservableCollection<SidebarWrapperItem> sidebarItems = new ObservableCollection<SidebarWrapperItem>();
        public ObservableCollection<SidebarWrapperItem> SidebarItems
        {
            get => sidebarItems;
            set
            {
                sidebarItems = value;
                OnPropertyChanged();
            }
        }

        // What a page without Opened puts on screen: nothing, which is not the same as an Opened that returns no page.
        private static readonly object noView = new object();
        private TabSwitchCoordinator tabs;

        // For what no notice tells in the page of the achievements, like how long ago something was.
        private static readonly TimeSpan achievementsPageLife = TimeSpan.FromMinutes(10);
        private KeptPage achievementsPage;
        private PagePreloader achievementsPreloader;
        private SidebarItem achievementsSideItem;
        private Task<bool> achievementsData;

        /// <summary>What shows the page of the tab. The window sets it.</summary>
        internal PageKeeper Pages { get; set; }

        /// <summary>What is marked on the row of tabs, what opens and when.</summary>
        internal TabSwitchCoordinator Tabs => tabs ?? (tabs = CreateTabs());

        private TabSwitchCoordinator CreateTabs()
        {
            var switches = new TabSwitchCoordinator(
                id =>
                {
                    var item = ((SidebarWrapperItem)id).SideItem;
                    return item.Opened == null ? noView : item.Opened();
                },
                id => ((SidebarWrapperItem)id).SideItem.Closed?.Invoke(),
                (id, view) =>
                {
                    Controls.PageTransition.Prepare(view as Control);
                    ActiveView = view as Control;
                    UpdateAmbient();
                },
                action => TabSwitchCoordinator.AfterPaint(Application.Current.Dispatcher, action));
            switches.SelectedChanged += MarkTab;
            switches.Placed += (id, view) => Controls.PageTransition.Play(view as Control);
            return switches;
        }

        private void MarkTab(object tab)
        {
            SidebarItems.ForEach(a =>
            {
                if (a != tab && a.Selected)
                {
                    a.Selected = false;
                }
            });

            // Apart, because the first page opens before the row has its items.
            if (tab is SidebarWrapperItem marked)
            {
                marked.Selected = true;
            }
        }

        private SidebarWrapperItem storesSidebarItem;
        private SidebarWrapperItem downloadsSidebarItem;
        private SidebarWrapperItem wishlistSidebarItem;

        /// <summary>The page of the installs in progress and the room of the disks.</summary>
        public DownloadsViewModel DownloadsModel { get; private set; }

        /// <summary>The page of the list of wishes.</summary>
        public WishlistViewModel WishlistModel { get; private set; }

        public void SwitchToWishlistView()
        {
            wishlistSidebarItem?.ActivateNow();
        }

        /// <summary>What the list of wishes and the install queue have to tell, as notices of Atrio.</summary>
        private void AttachAtrioNotices()
        {
            Playnite.Atrio.Wishlist.Notify = changes => App.SyncContext.Post(_ =>
            {
                foreach (var change in changes)
                {
                    // A newer notice of the same game takes the place of the old one, if that one is still there.
                    var id = "AtrioWish" + change.Item.Key;
                    App.Notifications.Remove(id);
                    App.Notifications.Add(new NotificationMessage(
                        id,
                        WishlistViewModel.GetNotice(change),
                        NotificationType.Info,
                        () => SwitchToWishlistView()));
                }
            }, null);

            Playnite.Atrio.InstallQueue.Finished = (installed, failed) => App.SyncContext.Post(_ =>
            {
                var text = installed.Count > 0 ?
                    string.Format(Resources.GetString("LOCAtrioQueueFinished"), string.Join(", ", installed)) :
                    Resources.GetString("LOCAtrioQueueFinishedNone");
                if (failed.Count > 0)
                {
                    text += " " + string.Format(Resources.GetString("LOCAtrioQueueFailed"), string.Join(", ", failed));
                }

                App.Notifications.Remove("AtrioQueueFinished");
                App.Notifications.Add(new NotificationMessage("AtrioQueueFinished", text, NotificationType.Info, () => SwitchToDownloadsView()));
            }, null);
        }

        public void SwitchToStoresView()
        {
            storesSidebarItem?.ActivateNow();
        }

        public void SwitchToDownloadsView()
        {
            downloadsSidebarItem?.ActivateNow();
        }

        /// <summary>
        /// The add-on links to its settings only from a first page that goes away as soon as there are
        /// achievements, and its refresh button is an icon without a name. The page keeps both in plain words.
        /// </summary>
        private void AddAchievementsButtons(SidebarItem item)
        {
            var open = item.Opened;
            achievementsSideItem = item;
            // The add-on reads its data when its page is built: the page is kept while nothing it shows may have changed.
            achievementsPage = new KeptPage(() => CreateAchievementsPage(open), achievementsPageLife);
            // The look given to the page copies the accent color.
            achievementsPage.BuiltWith = () => Application.Current?.TryFindResource("GlyphBrush");
            achievementsPage.Watch(Path.Combine(PlaynitePaths.ExtensionsDataPath, Playnite.Atrio.AtrioInfo.AchievementsPluginId.ToString()));
            item.Opened = () =>
            {
                Extensions.EnsureDeferredPluginStarted(Playnite.Atrio.AtrioInfo.AchievementsPluginId);
                var page = (Control)achievementsPage.Get();
                var settings = GameUnifier.Current?.Settings;
                if (settings != null)
                {
                    achievementsPreloader?.Visited(settings, settings.Save);
                }

                return page;
            };
        }

        private Control CreateAchievementsPage(Func<Control> open)
        {
            var page = new Grid();
            page.Children.Add(open());

            var refresh = CreateAchievementsButton("LOCAtrioAchievementsRefresh");
            refresh.Command = new RelayCommand<object>(_ => ShowAchievementsRefreshMenu(refresh, page));
            var settings = CreateAchievementsButton("LOCAtrioAchievementsSettings");
            settings.Command = new RelayCommand<object>(_ => OpenPluginSettings(Playnite.Atrio.AtrioInfo.AchievementsPluginId));

            var buttons = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 10, UsesLibraryPanes ? 16 : 140, 0)
            };
            buttons.Children.Add(refresh);
            buttons.Children.Add(settings);

            page.Children.Add(buttons);

            // With the themes of Atrio the page of the add-on gets their look, and the buttons go into its header.
            Atrio.AchievementsPageLook.HomeMargin = buttons.Margin;
            Atrio.AchievementsPageLook.Register(page, buttons);
            var host = new ContentControl { Content = page, Focusable = false };
            Atrio.AchievementsPageLook.KeepColumns(host);
            // Hidden, it would go on using the processor: built ahead of time, also before the user ever goes there.
            PageQuiet.Keep(host);
            return host;
        }

        /// <summary>What the kept page of the achievements shows of the library changed: it's built again next time.</summary>
        private void WatchAchievementsData()
        {
            if (achievementsPage == null)
            {
                return;
            }

            void Watch<T>(IItemCollection<T> items) where T : DatabaseObject
            {
                items.ItemCollectionChanged += (_, __) => achievementsPage.Invalidate();
                items.ItemUpdated += (_, __) => achievementsPage.Invalidate();
            }

            Watch(Database.Games);
            Watch(Database.Platforms);
            Watch(Database.Sources);
            Watch(Database.Categories);
            Watch(Database.Tags);
            Watch(Database.CompletionStatuses);

            // Built while nothing else goes on, so that going there finds it ready: only for who uses the page.
            achievementsPreloader = new PagePreloader(achievementsPage, () => Pages, CanPrepareAchievements,
                page => ElementTreeHelper.FindVisualChildren<DataGridRow>(page).Any())
            {
                Ready = AchievementsDataAnswers
            };
            var atrio = GameUnifier.Current?.Settings;
            if (atrio != null)
            {
                achievementsPreloader.StartWithProgram(atrio, atrio.Save);
            }
        }

        private bool CanPrepareAchievements()
        {
            bool IsAchievements(object tab) => (tab as SidebarWrapperItem)?.SideItem == achievementsSideItem;

            var id = Playnite.Atrio.AtrioInfo.AchievementsPluginId;
            return !IsDisposing &&
                !Extensions.IsDeferredPluginPending(id) &&
                !IsAchievements(Tabs.OpenId) && !IsAchievements(Tabs.PendingId) &&
                OpenGames.GetOpenGames().Count == 0 &&
                !(PlayniteApplication.Current?.GamesEditor?.RunningGames.Count > 0) &&
                !PagePreloader.AnotherAppHasTheScreen();
        }

        // The add-on answers about its data under the lock it holds while it reads them, so it is asked on another
        // thread. Once it answers, building the page doesn't wait for that lock on the thread of the window.
        private bool AchievementsDataAnswers()
        {
            if (achievementsData?.IsCompleted != true)
            {
                if (achievementsData == null && Extensions.Plugins.TryGetValue(Playnite.Atrio.AtrioInfo.AchievementsPluginId, out var loaded))
                {
                    achievementsData = Task.Run(() => HasAchievementsData(loaded.Plugin));
                }

                return false;
            }

            var has = achievementsData.Status == TaskStatus.RanToCompletion && achievementsData.Result;
            // Asked again before the next one.
            achievementsData = null;
            return has;
        }

        // Without data the page of the add-on is its welcome, which saves settings when shown: that one waits for the user.
        private static bool HasAchievementsData(Plugin plugin)
        {
            object Value(object of, string name) => of?.GetType().GetProperty(name)?.GetValue(of);

            var persisted = Value(Value(plugin, "Settings"), "Persisted");
            var data = Value(plugin, "AchievementDataService");
            return Value(persisted, "FirstTimeSetupCompleted") is true &&
                Value(persisted, "SeenThemeMigration") is true &&
                data?.GetType().GetMethod("HasCachedGameData", Type.EmptyTypes)?.Invoke(data, null) is true;
        }

        private Button CreateAchievementsButton(string textKey)
        {
            var button = new Button
            {
                Content = Resources.GetString(textKey),
                Margin = new Thickness(6, 0, 0, 0),
                Padding = new Thickness(12, 0, 12, 0),
                MinHeight = 30,
                FontSize = 12
            };
            button.SetResourceReference(FrameworkElement.StyleProperty, "AtrioGhostButton");
            return button;
        }

        private void ShowAchievementsRefreshMenu(Button button, Panel page)
        {
            MenuItem CreateItem(string text, Action action)
            {
                var item = new MenuItem { Header = text };
                item.Click += (_, __) => action();
                return item;
            }

            var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
            try
            {
                var header = Atrio.AchievementsRefreshHeader.Find(page);
                if (header == null)
                {
                    menu.Items.Add(new MenuItem { Header = Resources.GetString("LOCAtrioAchievementsFirstRead"), IsEnabled = false });
                }
                else if (header.IsRefreshing)
                {
                    menu.Items.Add(CreateItem(header.CancelText, header.StartOrCancel));
                }
                else
                {
                    foreach (var mode in header.GetModes())
                    {
                        menu.Items.Add(CreateItem(mode.Value, () => header.Start(mode.Key)));
                    }
                }
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                Logger.Error(e, "Failed to read the refresh controls of the achievements add-on.");
                return;
            }

            button.ContextMenu = menu;
            menu.IsOpen = true;
        }

        public void LoadSideBarItems()
        {
            libraryView = new Controls.Views.Library(this);
            statsView = new Controls.LibraryStatistics(LibraryStats);
            StoreFilter = new StoreFilterViewModel(this);
            HomeModel = new HomeViewModel(this);
            CollectionsModel = new CollectionsViewModel(this);
            BrowserModel = new BrowserViewModel(this);
            var storesModel = new StoresViewModel(this);
            var themesModel = new ThemesViewModel(this);

            var libraryItem = new MainSidebarViewItem(libraryView, this, ApplicationView.Library)
            {
                Icon = "SidebarLibraryIcon",
                Title = Resources.GetString(LOC.Library)
            };

            var statsItem = new MainSidebarViewItem(statsView, this, ApplicationView.Statistics)
            {
                Icon = "SidebarStatisticsIcon",
                Title = Resources.GetString(LOC.Statistics)
            };

            var sideItems = new List<SidebarWrapperItem>();
            SidebarWrapperItem achievementsItem = null;
            foreach (var plugin in Extensions.Plugins)
            {
                try
                {
                    var items = plugin.Value.Plugin.GetSidebarItems().ToList();
                    if (items.HasItems())
                    {
                        if (plugin.Key == Playnite.Atrio.AtrioInfo.AchievementsPluginId)
                        {
                            items[0].Title = Resources.GetString("LOCAtrioAchievements");
                            AddAchievementsButtons(items[0]);
                            achievementsItem = new SidebarWrapperItem(items[0], this);
                            continue;
                        }

                        items.ForEach(a => sideItems.Add(new SidebarWrapperItem(a, this)));
                    }
                }
                catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    Logger.Error(e, $"Failed to GetSidebarItems, from {plugin.Value.Description.Name}");
                }
            }

            sideItems = sideItems.OrderByDescending(a => a.SideItem.Type).ThenBy(a => a.SideItem.Title).ToList();
            sideItems.Insert(0, new SidebarWrapperItem(statsItem, this));
            if (achievementsItem != null)
            {
                sideItems.Insert(0, achievementsItem);
            }

            storesSidebarItem = new SidebarWrapperItem(new AtrioSidebarItem(new Controls.Views.StoresView(storesModel))
            {
                Icon = "SidebarStoresIcon",
                Title = Resources.GetString("LOCAtrioStores")
            }, this);
            DownloadsModel = new DownloadsViewModel(this);
            downloadsSidebarItem = new SidebarWrapperItem(new AtrioSidebarItem(new Controls.Views.DownloadsView(DownloadsModel), DownloadsModel.OnShown)
            {
                Icon = "SidebarDownloadsIcon",
                Title = Resources.GetString("LOCAtrioDownloads"),
                Closed = DownloadsModel.OnHidden
            }, this);
            WishlistModel = new WishlistViewModel(this);
            wishlistSidebarItem = new SidebarWrapperItem(new AtrioSidebarItem(new Controls.Views.WishlistView(WishlistModel), WishlistModel.OnShown)
            {
                Icon = "SidebarWishlistIcon",
                Title = Resources.GetString("LOCAtrioWishlist"),
                Closed = WishlistModel.OnHidden
            }, this);
            AttachAtrioNotices();
            sideItems.Insert(0, wishlistSidebarItem);
            sideItems.Insert(0, downloadsSidebarItem);
            sideItems.Insert(0, storesSidebarItem);
            sideItems.Insert(0, new SidebarWrapperItem(libraryItem, this));
            if (!UsesLibraryPanes)
            {
                // Without the panes of the library, these are pages like the others.
                sideItems.Insert(1, new SidebarWrapperItem(new AtrioSidebarItem(new Controls.Views.CollectionsView { DataContext = CollectionsModel }, CollectionsModel.Refresh)
                {
                    Icon = "SidebarCollectionsIcon",
                    Title = Resources.GetString("LOCAtrioCollections")
                }, this));
                sideItems.Insert(0, new SidebarWrapperItem(new AtrioSidebarItem(new Controls.Views.HomeView { DataContext = HomeModel }, HomeModel.Refresh)
                {
                    Icon = "SidebarHomeIcon",
                    Title = Resources.GetString("LOCAtrioHome")
                }, this));
            }

            // Only on the row while it has a page open.
            browserItem = new SidebarWrapperItem(new AtrioSidebarItem(new Controls.Views.BrowserView(BrowserModel), BrowserModel.OnShown)
            {
                Icon = "SidebarBrowserIcon",
                Title = Resources.GetString("LOCAtrioBrowser"),
                Visible = false,
                Closed = BrowserModel.OnHidden
            }, this);
            sideItems.Add(browserItem);
            Playnite.Commands.GlobalCommands.InAppBrowser = OpenLinkInBrowser;

            sideItems.Add(new SidebarWrapperItem(new AtrioSidebarItem(new Controls.Views.ThemesView(themesModel), themesModel.Refresh)
            {
                Icon = "SidebarThemesIcon",
                Title = Resources.GetString("LOCAtrioThemes"),
                PlaceAtBottom = true,
                Closed = themesModel.Close
            }, this));
            sideItems.Add(new SidebarWrapperItem(new AtrioSidebarItem(() => OpenAddonsCommand.Execute(null))
            {
                Icon = "SidebarAddonsIcon",
                Title = Resources.GetString("LOCAtrioAddons"),
                PlaceAtBottom = true
            }, this));
            sideItems.Add(new SidebarWrapperItem(new AtrioSidebarItem(() => OpenSettingsCommand.Execute(null))
            {
                Icon = "SidebarSettingsIcon",
                Title = Resources.GetString("LOCAtrioSettings"),
                PlaceAtBottom = true
            }, this));

            sideItems[0].ActivateNow();
            SidebarItems.AddRange(sideItems);
        }

        public void LoadSoftwareToolsSidebarItems()
        {
            if (!Database.IsOpen)
            {
                return;
            }

            Database.SoftwareApps.ItemUpdated += (_, __) => RefreshSoftwareToolsSidebarItems();
            Database.SoftwareApps.ItemCollectionChanged += (_, __) => RefreshSoftwareToolsSidebarItems();
            foreach (var tool in Database.SoftwareApps.OrderBy(a => a.Name))
            {
                if (tool.ShowOnSidebar)
                {
                    SidebarItems.Add(new SidebarWrapperItem(new SoftwareToolSidebarItem(tool, this), this));
                }
            }
        }

        public void RefreshSoftwareToolsSidebarItems()
        {
            SidebarItems.Where(a => a.SideItem is SoftwareToolSidebarItem).ToList().ForEach(a => SidebarItems.Remove(a));
            foreach (var tool in Database.SoftwareApps.OrderBy(a => a.Name))
            {
                if (tool.ShowOnSidebar)
                {
                    SidebarItems.Add(new SidebarWrapperItem(new SoftwareToolSidebarItem(tool, this), this));
                }
            }
        }
    }
}
