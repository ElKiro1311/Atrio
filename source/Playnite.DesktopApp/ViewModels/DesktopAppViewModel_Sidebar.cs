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
using System.Diagnostics;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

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
        // The saved picture of the page, decoded off the window thread and held until it is shown or let go.
        private SnapshotPageSwap achievementsSwap;
        private BitmapSource achievementsSnapshotImage;
        private SnapshotKey achievementsSnapshotKey;
        private bool achievementsSnapshotLoading;
        // Only for who opened Logros in one of the last runs, or has opened it now: the others get no picture
        // loaded and no capture timer at all.
        private bool achievementsSnapshotWanted;
        private DispatcherTimer achievementsCaptureTimer;
        private FrameworkElement achievementsShownPage;
        private object achievementsReturnTab;
        private readonly SnapshotCaptureGate achievementsCaptureGate = new SnapshotCaptureGate();
        private bool achievementsCapturePending;
        private DateTime achievementsShownAt;
        // When the page was last taken off the screen, to tell whether a print under way was made before that.
        private long achievementsLeftAt;
        // Often while the page has just come up, and seldom once it has stayed a while without giving a picture.
        private static readonly TimeSpan achievementsLookOften = TimeSpan.FromMilliseconds(250);
        private static readonly TimeSpan achievementsLookSeldom = TimeSpan.FromSeconds(2);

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
            var closed = item.Closed;
            item.Closed = () =>
            {
                closed?.Invoke();
                // No picture on the way out: the page may be scrolled, filtered or sorted by then. It was taken
                // as the page came up, and the freshly mounted one starts at the top with nothing on.
                achievementsLeftAt = Stopwatch.GetTimestamp();
                StopAchievementsCaptureTimer();
                // Reading again for the next visit stays: it was let go of on the swap, and the page may be
                // thrown away while away (its minutes, a new day, changed data) with the picture still to show.
                StartAchievementsSnapshotLoad();
            };
            item.Opened = () =>
            {
                var settings = GameUnifier.Current?.Settings;
                if (settings != null)
                {
                    achievementsSnapshotWanted = true;
                    achievementsPreloader?.Visited(settings, settings.Save);
                }

                // There, full and on screen already: nothing to wait for.
                if (achievementsPage.IsCurrent)
                {
                    var current = (Control)achievementsPage.Get();
                    if (AchievementsDressed(current))
                    {
                        achievementsShownPage = current;
                        achievementsShownAt = DateTime.Now;
                        if (achievementsCaptureGate.ShouldStartTimer(current))
                        {
                            StartAchievementsCaptureTimer();
                        }
                        else
                        {
                            StopAchievementsCaptureTimer();
                        }

                        return current;
                    }
                }

                if (Pages == null)
                {
                    Extensions.EnsureDeferredPluginStarted(Playnite.Atrio.AtrioInfo.AchievementsPluginId);
                    var page = (Control)achievementsPage.Get();
                    achievementsShownPage = page;
                    achievementsShownAt = DateTime.Now;
                    if (achievementsCaptureGate.ShouldStartTimer(page))
                    {
                        StartAchievementsCaptureTimer();
                    }
                    else
                    {
                        StopAchievementsCaptureTimer();
                    }

                    return page;
                }

                // The saved picture, or its grey silhouette, goes up at once; the page mounts behind it.
                StartAchievementsSnapshotLoad();
                achievementsReturnTab = Tabs.OpenId;
                var front = MakeAchievementsFront();
                achievementsSwap?.Dispose();
                achievementsSwap = new SnapshotPageSwap(Pages,
                    page => ActiveView = page as Control, AchievementsFilled,
                    dressed: page => Atrio.AchievementsPageLook.IsDressed(page))
                {
                    GiveUp = AchievementsDataKnownEmpty
                };
                achievementsSwap.Swapped += OnAchievementsSwapped;
                achievementsSwap.Failed += OnAchievementsSwapFailed;
                achievementsSwap.Begin(front, MountAchievementsBehind,
                    action => TabSwitchCoordinator.AfterPaint(Application.Current.Dispatcher, action));
                return front;
            };
        }

        private Control MountAchievementsBehind()
        {
            Extensions.EnsureDeferredPluginStarted(Playnite.Atrio.AtrioInfo.AchievementsPluginId);
            var page = (Control)achievementsPage.Get();
            // Behind the picture, unseen: Prepare lays it out where it will be shown without showing it.
            if (Pages != null && !Pages.IsPreparing(page) && page.Parent == null)
            {
                Pages.Prepare(page);
            }

            return page;
        }

        private void OnAchievementsSwapped(FrameworkElement real)
        {
            achievementsShownPage = real;
            achievementsShownAt = DateTime.Now;
            if (achievementsCaptureGate.ShouldStartTimer(real))
            {
                StartAchievementsCaptureTimer();
            }
            else
            {
                StopAchievementsCaptureTimer();
            }

            // Released on the swap: it has been shown, and the page is the drawing now.
            ReleaseAchievementsSnapshot();
        }

        private void OnAchievementsSwapFailed()
        {
            StopAchievementsCaptureTimer();
            ReleaseAchievementsSnapshot();
            var back = achievementsReturnTab;
            achievementsReturnTab = null;
            if (back != null)
            {
                Tabs.SwitchNow(back);
            }
            else
            {
                ActiveView = null;
            }
        }

        private bool AchievementsFilled(FrameworkElement page)
        {
            return page != null && ElementTreeHelper.FindVisualChildren<DataGridRow>(page).Any();
        }

        // Filled and with the whole look of Atrio already on: the picture stays up until then.
        private bool AchievementsDressed(FrameworkElement page)
        {
            return AchievementsFilled(page) && Atrio.AchievementsPageLook.IsDressed(page);
        }

        // Asked again until it answers: false while the answer is still coming, and also when there is no data.
        // Only the second means the welcome page is the answer and the picture must give way to it.
        private bool AchievementsDataKnownEmpty()
        {
            return !AchievementsDataAnswers() && achievementsData == null;
        }

        /// <summary>
        /// What goes up in place of the achievements page until the real one is mounted behind it: the saved
        /// picture when it counts, and its grey silhouette, with the buttons of Atrio above it, when it doesn't.
        /// Nothing in it can be touched, with the mouse, the keys or the controller, and the pointer says so.
        /// </summary>
        private Control MakeAchievementsFront()
        {
            var now = CurrentSnapshotKey();
            BitmapSource picture = null;
            if (achievementsSnapshotImage != null && achievementsSnapshotKey != null && now != null)
            {
                if (achievementsSnapshotKey.Matches(now))
                {
                    picture = achievementsSnapshotImage;
                }
                else
                {
                    ReleaseAchievementsSnapshot();
                }
            }

            FrameworkElement content;
            if (picture != null)
            {
                content = new Image
                {
                    Source = picture,
                    Stretch = Stretch.Fill,
                    IsHitTestVisible = false
                };
            }
            else
            {
                var buttons = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    Margin = new Thickness(0, 10, UsesLibraryPanes ? 16 : 140, 0)
                };
                foreach (var key in new[] { "LOCAtrioAchievementsRefresh", "LOCAtrioAchievementsSettings" })
                {
                    var button = CreateAchievementsButton(key);
                    button.IsEnabled = false;
                    buttons.Children.Add(button);
                }

                var silhouette = new System.Windows.Shapes.Rectangle { Fill = new SolidColorBrush(Color.FromArgb(70, 128, 128, 128)) };
                var grey = new Grid();
                grey.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                grey.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                Grid.SetRow(buttons, 0);
                Grid.SetRow(silhouette, 1);
                grey.Children.Add(buttons);
                grey.Children.Add(silhouette);
                content = grey;
            }

            var front = new ContentControl
            {
                Content = content,
                Focusable = false,
                Cursor = Cursors.Wait,
                Padding = new Thickness(0),
                BorderThickness = new Thickness(0),
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch
            };
            KeyboardNavigation.SetTabNavigation(front, KeyboardNavigationMode.None);
            KeyboardNavigation.SetDirectionalNavigation(front, KeyboardNavigationMode.None);
            KeyboardNavigation.SetControlTabNavigation(front, KeyboardNavigationMode.None);
            void Swallow(object sender, MouseButtonEventArgs e) => e.Handled = true;
            front.PreviewMouseDown += Swallow;
            front.PreviewMouseUp += Swallow;
            front.PreviewMouseWheel += (sender, e) => e.Handled = true;
            front.PreviewKeyDown += (sender, e) => e.Handled = true;
            front.PreviewKeyUp += (sender, e) => e.Handled = true;
            front.PreviewTextInput += (sender, e) => e.Handled = true;
            // Whole at once, no fade: it is already the drawing of the page.
            PageFade.ShowAtOnce(front);
            return front;
        }

        private SnapshotKey CurrentSnapshotKey()
        {
            if (Pages == null || Pages.ActualWidth <= 0 || Pages.ActualHeight <= 0)
            {
                return null;
            }

            var toDevice = PresentationSource.FromVisual(Pages)?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
            var color = GameUnifier.Current?.Settings?.AccentColor;
            if (string.IsNullOrEmpty(color))
            {
                if (Application.Current?.TryFindResource("GlyphBrush") is SolidColorBrush brush)
                {
                    color = brush.Color.ToString();
                }
            }

            string pluginVersion = null;
            if (Extensions?.Plugins != null &&
                Extensions.Plugins.TryGetValue(Playnite.Atrio.AtrioInfo.AchievementsPluginId, out var loaded))
            {
                pluginVersion = loaded.Description?.Version ??
                    loaded.Plugin?.GetType().Assembly.GetName().Version?.ToString();
            }

            return new SnapshotKey
            {
                WidthPx = (int)Math.Round(Pages.ActualWidth * Math.Abs(toDevice.M11)),
                HeightPx = (int)Math.Round(Pages.ActualHeight * Math.Abs(toDevice.M22)),
                ScaleX = Math.Abs(toDevice.M11),
                ScaleY = Math.Abs(toDevice.M22),
                Theme = AppSettings?.Theme,
                Color = color,
                Language = AppSettings?.Language,
                PluginVersion = pluginVersion
            };
        }

        private bool HasValidAchievementsSnapshot()
        {
            var now = CurrentSnapshotKey();
            return now != null && achievementsSnapshotImage != null && achievementsSnapshotKey != null &&
                achievementsSnapshotKey.Matches(now);
        }

        private void StartAchievementsSnapshotLoad()
        {
            if (!achievementsSnapshotWanted || achievementsSnapshotLoading || achievementsSnapshotImage != null)
            {
                return;
            }

            achievementsSnapshotLoading = true;
            _ = AchievementsSnapshot.LoadLatest().ContinueWith(task =>
            {
                App.SyncContext.Post(_ =>
                {
                    achievementsSnapshotLoading = false;
                    if (task.Status == TaskStatus.RanToCompletion && task.Result.Image != null)
                    {
                        achievementsSnapshotImage = task.Result.Image;
                        achievementsSnapshotKey = task.Result.Key;
                    }
                }, null);
            }, TaskScheduler.Default);
        }

        private void ReleaseAchievementsSnapshot()
        {
            achievementsSnapshotImage = null;
            achievementsSnapshotKey = null;
        }

        // Only while the page is on screen: started on entering it, stopped on leaving it.
        private void StartAchievementsCaptureTimer()
        {
            if (achievementsCaptureTimer == null)
            {
                achievementsCaptureTimer = new DispatcherTimer(DispatcherPriority.Background);
                achievementsCaptureTimer.Tick += (_, __) =>
                {
                    try
                    {
                        CaptureAchievementsNow();
                    }
                    catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                    {
                        StopAchievementsCaptureTimer();
                        LogManager.GetLogger().Error(e, "Failed to save the picture of the achievements page.");
                    }
                };
            }

            achievementsCaptureGate.Watch(achievementsShownPage);
            achievementsCaptureTimer.Interval = achievementsLookOften;
            achievementsCaptureTimer.Start();
        }

        private void StopAchievementsCaptureTimer()
        {
            achievementsCaptureTimer?.Stop();
        }

        // The page on screen, as soon as it is filled and drawn and before anybody touches it, so that going
        // elsewhere or scrolling right away doesn't leave the next start without its picture.
        private void CaptureAchievementsNow()
        {
            var page = achievementsShownPage;
            if (!achievementsCaptureGate.ShouldStartTimer(page))
            {
                StopAchievementsCaptureTimer();
                return;
            }

            var shownFor = DateTime.Now - achievementsShownAt;
            if (shownFor > TimeSpan.FromSeconds(10) && achievementsCaptureTimer.Interval != achievementsLookSeldom)
            {
                achievementsCaptureTimer.Interval = achievementsLookSeldom;
            }

            if (achievementsCapturePending || Pages == null || !ReferenceEquals(Pages.Page, page) ||
                PageFade.IsShowing(page) || !AchievementsFilled(page) ||
                System.Windows.Window.GetWindow(page)?.WindowState == WindowState.Minimized)
            {
                return;
            }

            var key = CurrentSnapshotKey();
            if (key == null || !achievementsCaptureGate.TryBeginAttempt(page, shownFor,
                () => PictureRetry.AnyLoading(page), () => AchievementsSnapshot.ScrolledOrFiltered(page)))
            {
                return;
            }

            if (!AchievementsSnapshot.WindowOnScreen(page))
            {
                // No screen to print from, as in the test bench: render it, once.
                var rendered = AchievementsSnapshot.Capture(page);
                if (rendered != null)
                {
                    achievementsCaptureGate.Finish(page);
                    _ = AchievementsSnapshot.SaveCaptured(rendered, key);
                }

                return;
            }

            // Take the handle and the page rectangle here, print the window off this thread, and on the way
            // back check that the print is of the page as it was: not scrolled, touched or gone meanwhile.
            var request = AchievementsSnapshot.BeginPrintCapture(page);
            if (request == null)
            {
                return;
            }

            achievementsCapturePending = true;
            var scrolls = achievementsCaptureGate.Scrolls(page);
            var asked = Stopwatch.GetTimestamp();
            _ = Task.Run(() =>
            {
                var printed = AchievementsSnapshot.CaptureViaPrintWindow(request);
                var printedAt = Stopwatch.GetTimestamp();
                return (Picture: printed, At: printedAt, Look: printed == null ? null : AchievementsSnapshot.LookOf(printed.Drawing));
            }).ContinueWith(task =>
            {
                App.SyncContext.Post(_ =>
                {
                    achievementsCapturePending = false;
                    var captured = task.Status == TaskStatus.RanToCompletion ? task.Result.Picture : null;
                    if (captured == null)
                    {
                        return;
                    }

                    // Leaving the page doesn't spoil a print that was already made by then.
                    var there = achievementsLeftAt > asked ? achievementsLeftAt > task.Result.At :
                        ReferenceEquals(Pages?.Page, page);
                    var nowKey = CurrentSnapshotKey();
                    if (!there || nowKey == null || !key.Matches(nowKey) || achievementsCaptureGate.IsTouched(page) ||
                        achievementsCaptureGate.Scrolls(page) != scrolls || AchievementsSnapshot.ScrolledOrFiltered(page) ||
                        !achievementsCaptureGate.Keep(page, task.Result.Look))
                    {
                        captured.Dispose();
                        return;
                    }

                    _ = AchievementsSnapshot.SaveCaptured(captured, key);
                }, null);
            }, TaskScheduler.Default);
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
                Ready = AchievementsDataAnswers,
                Wanted = AchievementsAskedFor,
                HasValidSnapshot = HasValidAchievementsSnapshot,
                SnapshotPending = () => achievementsSnapshotLoading || Pages == null || Pages.ActualWidth <= 0
            };
            var atrio = GameUnifier.Current?.Settings;
            if (atrio != null)
            {
                // Before StartWithProgram counts this run down: opening Logros in any of the last runs is
                // what earns the picture its reading at startup. Who never opens it gets neither that nor
                // the capture timer, which only runs while the page is on screen.
                achievementsSnapshotWanted = atrio.AchievementsOpenedRuns > 0;
                achievementsPreloader.StartWithProgram(atrio, atrio.Save);
            }

            // The picture of the last time, decoded off the thread of the window and held for the next click.
            StartAchievementsSnapshotLoad();
        }

        // From the click on its tab, and while it is the open one.
        private bool AchievementsAskedFor()
        {
            bool IsAchievements(object tab) => (tab as SidebarWrapperItem)?.SideItem == achievementsSideItem;
            return IsAchievements(Tabs.OpenId) || IsAchievements(Tabs.PendingId);
        }

        private bool CanPrepareAchievements()
        {
            var id = Playnite.Atrio.AtrioInfo.AchievementsPluginId;
            return !IsDisposing &&
                !Extensions.IsDeferredPluginPending(id) &&
                !AchievementsAskedFor() &&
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
