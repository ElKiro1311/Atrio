using Playnite.API;
using Playnite.Atrio;
using Playnite.Common;
using Playnite.Database;
using Playnite.Metadata;
using Playnite.Plugins;
using Playnite.SDK;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using Playnite.Settings;
using Playnite.Commands;
using Playnite.Windows;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using Playnite.ViewModels;
using Playnite.DesktopApp.Windows;
using System.Windows.Controls;
using Playnite.SDK.Exceptions;
using Playnite.Common.Media.Icons;
using Playnite.DesktopApp.Markup;
using System.Windows.Media.Imaging;
using System.Windows.Media;
using System.Drawing.Imaging;
using Playnite.DesktopApp.Controls;
using System.Diagnostics;
using Playnite.SDK.Events;
using Playnite.Emulators;

namespace Playnite.DesktopApp.ViewModels
{
    /// <summary>What the library shows next to the list of games.</summary>
    public enum LibraryPane
    {
        Home,
        Game,
        AllGames,
        Collections
    }

    public partial class DesktopAppViewModel : MainViewModelBase, IDisposable, IMainViewModelBase
    {
        private static object gamesLock = new object();
        protected bool ignoreCloseActions = false;
        protected bool ignoreSelectionChanges = false;
        private readonly SynchronizationContext context;
        private Controls.LibraryStatistics statsView;
        private Controls.Views.Library libraryView;
        private SearchViewModel currentGlobalSearch;

        public DesktopGamesEditor GamesEditor { get; }
        public StoreFilterViewModel StoreFilter { get; private set; }
        public HomeViewModel HomeModel { get; private set; }
        public CollectionsViewModel CollectionsModel { get; private set; }

        private GameCollection activeCollection;

        /// <summary>The collection whose games the library shows, on its own page.</summary>
        public GameCollection ActiveCollection
        {
            get => activeCollection;
            private set
            {
                if (activeCollection == value)
                {
                    return;
                }

                activeCollection = value;
                GamesView.Collection = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsAllGamesPane));
                OnPropertyChanged(nameof(IsCollectionSection));
                CollectionsModel.OnActiveCollectionChanged();
                StoreFilter.UpdateCount();
            }
        }

        private const int InstalledArtLimit = 100;
        private object ambientImage;

        /// <summary>Artwork that tints the whole window, it follows the game in focus.</summary>
        public object AmbientImage
        {
            get => ambientImage;
            set
            {
                ambientImage = value;
                OnPropertyChanged();
            }
        }

        private bool ambientPending;

        /// <summary>
        /// The pages of the installed games are the ones that get opened the most: their pictures are
        /// saved a bit after starting, so that opening those pages never has to wait for Steam.
        /// </summary>
        public async void PrepareInstalledArt()
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10));
                var appIds = GamesView.Items.Where(a => a.IsInstalled).
                    Select(a => SteamContent.GetAppId(a.Copies.Select(b => b.Game))).
                    Where(a => a != null).Distinct().Take(InstalledArtLimit).ToList();
                foreach (var appId in appIds)
                {
                    await SteamContent.GetHeroAsync(appId, CancellationToken.None);
                    await SteamContent.GetLogoAsync(appId, CancellationToken.None);
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // Without internet they are asked for when a page is opened.
                Logger.Debug(e, "Failed to save the art of the installed games.");
            }
        }

        public void UpdateAmbient()
        {
            var entry = IsHomePane ? HomeModel?.AmbientGame : SelectedGameDetails?.Game;
            AmbientImage = entry?.AmbientImageObject;
        }

        /// <summary>
        /// The Atrio themes lay the library out as a single page: the list on the left and, next to it, the
        /// start page, every game or the page of a game, under a fixed row of navigation. Any other theme
        /// has the usual views of the library.
        /// </summary>
        public static bool UsesLibraryPanes => Application.Current?.TryFindResource("AtrioLibraryPanes") is bool panes && panes;

        private LibraryPane pane = LibraryPane.Home;
        private LibraryPane paneBeforeGame = LibraryPane.Home;
        public LibraryPane Pane
        {
            get => pane;
            set
            {
                if (!UsesLibraryPanes || (value == LibraryPane.Game && SelectedGameDetails == null))
                {
                    return;
                }

                var changed = pane != value;
                if (changed && value == LibraryPane.Game)
                {
                    paneBeforeGame = pane;
                }
                else if (changed && SelectedGameDetails != null)
                {
                    SelectedGameDetails.ShowAchievements = false;
                }

                pane = value;
                if (value == LibraryPane.Game && SelectedGameDetails != null)
                {
                    // The user is going to a game page: the achievements add-on starts now if it was waiting.
                    Extensions.EnsureDeferredPluginStarted(AtrioInfo.AchievementsPluginId);
                    SelectedGameDetails.RefreshAchievements();
                }

                // These two are about the whole library.
                if (value == LibraryPane.Home || value == LibraryPane.Collections)
                {
                    CollectionsModel?.CancelDraft();
                    ActiveCollection = null;
                }

                // Also when it stays the same: the button that asked for it has just switched itself off.
                OnPropertyChanged();
                OnPropertyChanged(nameof(IsHomePane));
                OnPropertyChanged(nameof(IsGamePane));
                OnPropertyChanged(nameof(IsAllGamesPane));
                OnPropertyChanged(nameof(IsGridPane));
                OnPropertyChanged(nameof(IsCollectionsPane));
                OnPropertyChanged(nameof(IsCollectionSection));
                CollectionsModel?.UpdateBar();
                if (changed)
                {
                    UpdateAmbient();
                }
            }
        }

        public bool IsHomePane => Pane == LibraryPane.Home;
        public bool IsGamePane => Pane == LibraryPane.Game;
        public bool IsAllGamesPane => Pane == LibraryPane.AllGames && ActiveCollection == null;
        public bool IsCollectionsPane => Pane == LibraryPane.Collections;

        /// <summary>The grid of covers, with every game or with the ones of a collection.</summary>
        public bool IsGridPane => Pane == LibraryPane.AllGames;

        /// <summary>The list of collections or one of them.</summary>
        public bool IsCollectionSection => IsCollectionsPane || (IsGridPane && ActiveCollection != null);

        private Control activeView;
        public Control ActiveView
        {
            get => activeView;
            set
            {
                activeView = value;
                OnPropertyChanged();
            }
        }

        private StatisticsViewModel libraryStats;
        public StatisticsViewModel LibraryStats
        {
            get => libraryStats;
            set
            {
                libraryStats = value;
                OnPropertyChanged();
            }
        }

        private GameDetailsViewModel selectedGameDetails;
        public GameDetailsViewModel SelectedGameDetails
        {
            get => selectedGameDetails;
            set
            {
                if (selectedGameDetails != value)
                {
                    selectedGameDetails?.Dispose();
                    selectedGameDetails = value;
                }
            }
        }

        public GamesCollectionViewEntry SelectedGame { get => SelectedGames?.Count > 0 ? SelectedGames[0] : null; }

        private List<GamesCollectionViewEntry> selectedGames;
        public List<GamesCollectionViewEntry> SelectedGames
        {
            get => selectedGames;
            set
            {
                if (ignoreSelectionChanges)
                {
                    return;
                }

                var oldValue = selectedGames;
                selectedGames = value;
                GamesCollectionViewEntry toSelect = null;
                if (selectedGames?.Count > 0)
                {
                    toSelect = selectedGames[0];
                }

                ambientPending = true;
                if (SelectedGameDetails?.Game != toSelect)
                {
                    if (toSelect != null)
                    {
                        if (pane == LibraryPane.Game)
                        {
                            Extensions.EnsureDeferredPluginStarted(AtrioInfo.AchievementsPluginId);
                        }

                        SelectedGameDetails = new GameDetailsViewModel(toSelect, AppSettings, GamesEditor, Dialogs, Resources);
                    }
                    else if (IsGamePane)
                    {
                        ReviewGamePage();
                    }
                    else
                    {
                        SelectedGameDetails = null;
                    }
                }

                OnPropertyChanged(nameof(SelectedGameDetails));
                if (ambientPending)
                {
                    ambientPending = false;
                    UpdateAmbient();
                }
                OnPropertyChanged(nameof(SelectedGame));
                OnPropertyChanged();
                if (!IsDisposing)
                {
                    Extensions.InvokeOnGameSelected(
                        oldValue?.Select(a => a.Game).Distinct().ToList(),
                        SelectedGames?.Select(a => a.Game).Distinct().ToList());
                }

                ignoreSelectionChanges = true;
                SelectedGamesBinder = selectedGames?.Cast<object>().ToList();
                ignoreSelectionChanges = false;

                if (SelectedGames?.Count == 1)
                {
                    AppSettings.LastSelectedGame = SelectedGames[0].Id;
                }
            }
        }

        // SelectedGamesBinder is only used as a glue to bind to ListBox because its
        // SelectedItems is IList which can't bind anything else.
        private IList<object> selectedGamesBinder;
        public IList<object> SelectedGamesBinder
        {
            get => selectedGamesBinder;
            set
            {
                selectedGamesBinder = value;
                if (selectedGamesBinder == null)
                {
                    SelectedGames = null;
                }
                else
                {
                    SelectedGames = selectedGamesBinder.Cast<GamesCollectionViewEntry>().ToList();
                }

                OnPropertyChanged();
            }
        }

        private bool searchOpened = false;
        public bool SearchOpened
        {
            get => searchOpened;
            set
            {
                searchOpened = value;
                OnPropertyChanged();
            }
        }

        private Visibility visibility = Visibility.Visible;
        public Visibility Visibility
        {
            get => visibility;
            set
            {
                visibility = value;
                OnPropertyChanged();
            }
        }

        private WindowState windowState = WindowState.Normal;
        public WindowState WindowState
        {
            get => windowState;
            set
            {
                if (value == WindowState.Minimized && AppSettings.MinimizeToTray && AppSettings.EnableTray)
                {
                    Visibility = Visibility.Hidden;
                    ImageSourceManager.Cache.Clear();
                }

                windowState = value;
                OnPropertyChanged();
            }
        }

        private DatabaseStats gamesStats;
        public DatabaseStats GamesStats
        {
            get => gamesStats;
            set
            {
                gamesStats = value;
                OnPropertyChanged();
            }
        }

        private DatabaseExplorer databaseExplorer;
        public DatabaseExplorer DatabaseExplorer
        {
            get => databaseExplorer;
            set
            {
                databaseExplorer = value;
                OnPropertyChanged();
            }
        }

        /// <summary>
        /// This constructor should be used on from <see cref="DesignMainViewModel"/> for Blend usage!
        /// </summary>
        public DesktopAppViewModel(
            IGameDatabaseMain database,
            PlayniteApplication app,
            IDialogsFactory dialogs,
            IResourceProvider resources,
            ExtensionFactory extensions) : base(database, app, dialogs, resources, extensions, null)
        {
        }

        public DesktopAppViewModel(
            IGameDatabaseMain database,
            IWindowFactory window,
            IDialogsFactory dialogs,
            IResourceProvider resources,
            PlayniteSettings settings,
            DesktopGamesEditor gamesEditor,
            ExtensionFactory extensions,
            PlayniteApplication app) : base(database, app, dialogs, resources, extensions, window)
        {
            context = SynchronizationContext.Current;
            GamesEditor = gamesEditor;
            AppSettings = settings;
            if (UsesLibraryPanes)
            {
                AppSettings.ViewSettings.GamesViewType = DesktopView.Details;
            }

            App.Notifications.ActivationRequested += DesktopAppViewModel_ActivationRequested;
            App.Notifications.CloseRequested += Notifications_CloseRequested;
            if (AppSettings.ClearFiltersOnStartup)
            {
                AppSettings.SelectedFilterPreset = Guid.Empty;
                AppSettings.FilterSettings.ClearFilters();
            }

            AppSettings.FilterSettings.PropertyChanged += FilterSettings_PropertyChanged;
            AppSettings.FilterSettings.FilterChanged += FilterSettings_FilterChanged;
            AppSettings.ViewSettings.PropertyChanged += ViewSettings_PropertyChanged;
            AppSettings.PropertyChanged += AppSettings_PropertyChanged;
            GamesStats = new DatabaseStats(database);
            InitializeCommands();
        }

        private void FilterSettings_FilterChanged(object sender, FilterChangedEventArgs e)
        {
            if (!IgnoreFilterChanges)
            {
                ActiveFilterPreset = null;
            }
        }

        private void DesktopAppViewModel_ActivationRequested(object sender, NotificationsAPI.MessageEventArgs e)
        {
            App.Notifications.Remove(e.Message.Id);
            if (App.Notifications.Messages.Count == 0)
            {
                AppSettings.NotificationPanelVisible = false;
            }
            e.Message.ActivationAction();
        }

        private void Notifications_CloseRequested(object sender, NotificationsAPI.MessageEventArgs e)
        {
            App.Notifications.Remove(e.Message.Id);
            if (App.Notifications.Messages.Count == 0)
            {
                AppSettings.NotificationPanelVisible = false;
            }
        }

        private void ViewSettings_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            if (!IgnoreFilterChanges && ActiveFilterPreset != null)
            {
                if (ActiveFilterPreset.SortingOrder != null)
                {
                    ActiveFilterPreset = null;
                }
            }

            if (e.PropertyName == nameof(ViewSettings.GamesViewType))
            {
                if (UsesLibraryPanes)
                {
                    // These themes have a single layout, and nothing changes for a choice with no effect.
                    if (AppSettings.ViewSettings.GamesViewType != DesktopView.Details)
                    {
                        AppSettings.ViewSettings.GamesViewType = DesktopView.Details;
                    }

                    return;
                }

                // This is done to keep behavior same as in P9 because it could otherwise break some plugins
                // that set behavior of custom UI elements based on active view and they refresh on game seletion change.
                if (SelectedGames != null)
                {
                    SelectedGames = null;
                }
            }
        }

        private void AppSettings_PropertyChanged(object sender, PropertyChangedEventArgs e)
        {
            var oldDetailsListIconProperties = GamesCollectionViewEntry.DetailsListIconProperties;
            var oldGridViewCoverProperties = GamesCollectionViewEntry.GridViewCoverProperties;
            if (e.PropertyName == nameof(PlayniteSettings.GridItemWidth) ||
                e.PropertyName == nameof(PlayniteSettings.CoverAspectRatio) ||
                e.PropertyName == nameof(PlayniteSettings.CoverArtStretch) ||
                e.PropertyName == nameof(PlayniteSettings.ImageScalerMode) ||
                e.PropertyName == nameof(PlayniteSettings.DetailsViewListIconSize))
            {
                GamesCollectionViewEntry.InitItemViewProperties(App, AppSettings);
            }

            var notifyProps = new List<string>();
            if (e.PropertyName == nameof(PlayniteSettings.DetailsViewListIconSize) && oldDetailsListIconProperties != GamesCollectionViewEntry.DetailsListIconProperties)
            {
                notifyProps.Add(nameof(GamesCollectionViewEntry.DetailsListIconObjectCached));
                notifyProps.Add(nameof(GamesCollectionViewEntry.DefaultDetailsListIconObjectCached));
            }

            if ((e.PropertyName == nameof(PlayniteSettings.GridItemWidth) ||
                e.PropertyName == nameof(PlayniteSettings.CoverAspectRatio) ||
                e.PropertyName == nameof(PlayniteSettings.CoverArtStretch)) && oldGridViewCoverProperties != GamesCollectionViewEntry.GridViewCoverProperties)
            {
                notifyProps.Add(nameof(GamesCollectionViewEntry.GridViewCoverObjectCached));
                notifyProps.Add(nameof(GamesCollectionViewEntry.DefaultGridViewCoverObjectCached));
            }

            if (notifyProps.HasItems())
            {
                GamesView.NotifyItemPropertyChanges(notifyProps.ToArray());
            }

            if (e.PropertyName == nameof(PlayniteSettings.SystemSearchHotkey))
            {
                RegisterSystemSearchHotkey();
            }
        }

        private void FilterSettings_PropertyChanged(object sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
        }

        public void RemoveGameSelection()
        {
            SelectedGames = null;
        }

        public void OpenSteamFriends()
        {
            try
            {
                ProcessStarter.StartUrl(@"steam://open/friends");
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                Logger.Error(e, "Failed to open Steam friends.");
            }
        }

        public static void ReportIssue()
        {
            CrashHandlerViewModel.ReportIssue();
        }

        public void ShutdownApp()
        {
            Dispose();
            App.Quit();
        }

        private void Extensions_DeferredPluginStarted(object sender, Guid pluginId)
        {
            if (pluginId != AtrioInfo.AchievementsPluginId || IsDisposing)
            {
                return;
            }

            Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (IsDisposing)
                {
                    return;
                }

                if (IsGamePane)
                {
                    SelectedGameDetails?.RefreshAchievements();
                }

                HomeModel?.RefreshAfterAddonStarted();
            }));
        }

        protected void InitializeView()
        {
            Extensions.DeferredPluginStarted += Extensions_DeferredPluginStarted;
            if (App.GameController != null)
            {
                App.GameController.ButtonChanged += GameControllerInputButtonChanged;
                App.GameController.ControllerConnected += GameControllerOnControllerConnected;
                App.GameController.ControllerDisconnected += GameControllerOnControllerDisconnected;
            }

            GamesCollectionViewEntry.InitItemViewProperties(App, AppSettings);
            LibraryStats = new StatisticsViewModel(Database, Extensions, AppSettings, ShowLibraryList, (g) => OpenGame(g.Id));

            LoadSideBarItems();
            DatabaseFilters = new DatabaseFilter(Database, Extensions, AppSettings, AppSettings.FilterSettings);
            DatabaseExplorer = new DatabaseExplorer(Database, Extensions, AppSettings, this);

            try
            {
                if (!Database.IsOpen)
                {
                    Database.SetDatabasePath(AppSettings.DatabasePath);
                    Database.OpenDatabase();
                }
            }
            catch (Exception e)
            {
                Logger.Error(e, "Failed to open library database.");
                var message = Resources.GetString("LOCDatabaseOpenError") + $"\n{e.Message}";
                Dialogs.ShowErrorMessage(message, "");
                GameAdditionAllowed = false;
                return;
            }

            GamesView = new DesktopCollectionView(Database, AppSettings, Extensions);
            BindingOperations.EnableCollectionSynchronization(GamesView.Items, gamesLock);
            GamesView.UnifiedGroupsRefreshing += (_, __) => selectionBeforeUnification = SelectedGame?.Id;
            GamesView.UnifiedGroupsRefreshed += GamesView_UnifiedGroupsRefreshed;
            if (AppSettings.LastSelectedGame != Guid.Empty)
            {
                if (!TrySelectGame(AppSettings.LastSelectedGame) && GamesView.CollectionView.Count > 0)
                {
                    TrySelectGame((GamesView.CollectionView.GetItemAt(0) as GamesCollectionViewEntry).Id);
                }
            }
            else if (GamesView.CollectionView.Count > 0)
            {
                TrySelectGame((GamesView.CollectionView.GetItemAt(0) as GamesCollectionViewEntry).Id);
            }
            else
            {
                SelectedGames = null;
            }

            try
            {
                GamesEditor.UpdateJumpList();
            }
            catch (Exception exc)
            {
                Logger.Error(exc, "Failed to set update JumpList data: ");
            }

            RunStartupScript();
            Extensions.NotifiyOnApplicationStarted();

            try
            {
                App.Discord = new DiscordManager(false);
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                Logger.Error(e, "Failed to initialize Discord manager.");
            }

            LoadSoftwareToolsSidebarItems();
            OnPropertyChanged(nameof(SortedFilterPresets));
            OnPropertyChanged(nameof(SortedFilterFullscreenPresets));
            if (AppSettings.SelectedFilterPreset != Guid.Empty)
            {
                ActiveFilterPreset = Database.FilterPresets.FirstOrDefault(a => a.Id == AppSettings.SelectedFilterPreset);
            }

            RegisterSystemSearchHotkey();
            if (Database.IsOpen)
            {
                Database.Games.ItemCollectionChanged += Games_ItemCollectionChanged;
                CollectionsModel.WatchDatabase();
                WatchAchievementsData();
            }
        }

        private void Games_ItemCollectionChanged(object sender, ItemCollectionChangedEventArgs<Game> e)
        {
            StoreFilter?.RefreshSoon();
            if (e.RemovedItems.HasItems() && SelectedGameDetails != null)
            {
                if (e.RemovedItems.Any(a => a.Id == SelectedGameDetails.Game.Id))
                {
                    SelectedGameDetails = null;
                    ReviewGamePage();
                    OnPropertyChanged(nameof(SelectedGameDetails));
                    if (ambientPending)
                    {
                        ambientPending = false;
                        UpdateAmbient();
                    }
                }
            }
        }

        public override NotificationMessage GetAddonUpdatesFoundMessage(List<AddonUpdate> updates)
        {
            return new NotificationMessage("AddonUpdateAvailable", Resources.GetString(LOC.AddonUpdatesAvailable), NotificationType.Info, () =>
            {
                new AddonsViewModel(
                     new AddonsWindowFactory(),
                     Dialogs,
                     Resources,
                     App.ServicesClient,
                     Extensions,
                     AppSettings,
                     App,
                     updates).OpenView();
            });
        }

        public async Task DownloadMetadata(MetadataDownloaderSettings settings, List<Game> games)
        {
            GameAdditionAllowed = false;

            try
            {
                if (GlobalTaskHandler.ProgressTask != null && GlobalTaskHandler.ProgressTask.Status == TaskStatus.Running)
                {
                    GlobalTaskHandler.CancelToken.Cancel();
                    await GlobalTaskHandler.ProgressTask;
                }

                DatabaseFilters.IgnoreDatabaseUpdates = true;
                GlobalTaskHandler.CancelToken = new CancellationTokenSource();
                ProgressActive = true;
                ProgressValue = 0;
                ProgressTotal = games.Count;
                ProgressStatus = Resources.GetString("LOCProgressMetadata");

                using (var downloader = new MetadataDownloader(Database, Extensions.MetadataPlugins, Extensions.LibraryPlugins))
                {
                    GlobalTaskHandler.ProgressTask =
                        downloader.DownloadMetadataAsync(games, settings, AppSettings,
                            (g, i, t) =>
                            {
                                ProgressValue = i + 1;
                                ProgressStatus = Resources.GetString("LOCProgressMetadata") + $" [{ProgressValue}/{ProgressTotal}]";
                            },
                            GlobalTaskHandler.CancelToken.Token);
                    await GlobalTaskHandler.ProgressTask;
                }
            }
            finally
            {
                ProgressActive = false;
                GameAdditionAllowed = true;
                DatabaseFilters.IgnoreDatabaseUpdates = false;
            }
        }

        public async Task SetSortingNames(List<Game> games)
        {
            if (!AppSettings.GameSortingNameAutofill)
            {
                return;
            }

            GameAdditionAllowed = false;

            try
            {
                if (GlobalTaskHandler.ProgressTask != null && GlobalTaskHandler.ProgressTask.Status == TaskStatus.Running)
                {
                    Logger.Info("Waiting on other global task to complete before setting Sorting Name for newly added games.");
                    await GlobalTaskHandler.ProgressTask;
                }

                DatabaseFilters.IgnoreDatabaseUpdates = true;
                GlobalTaskHandler.CancelToken = new CancellationTokenSource();
                ProgressActive = true;
                ProgressStatus = Resources.GetString(LOC.SortingNameAutofillProgress);

                var c = new SortableNameConverter(AppSettings.GameSortingNameRemovedArticles, batchOperation: games.Count > 20);
                using (Database.BufferedUpdate())
                {
                    foreach (var game in games)
                    {
                        if (GlobalTaskHandler.CancelToken.Token.IsCancellationRequested)
                        {
                            break;
                        }

                        var dbGame = Database.Games[game.Id];
                        // This can be null in theory if a user deletes the game while overall library update procedure is in progress.
                        if (dbGame == null)
                        {
                            continue;
                        }

                        string sortingName = c.Convert(dbGame.Name);
                        if (sortingName != dbGame.Name)
                        {
                            dbGame.SortingName = sortingName;
                            Database.Games.Update(dbGame);
                        }
                    }
                }
            }
            finally
            {
                ProgressActive = false;
                GameAdditionAllowed = true;
                DatabaseFilters.IgnoreDatabaseUpdates = false;
            }
        }

        public async Task DownloadMetadata(MetadataDownloaderSettings settings)
        {
            List<Game> games = null;
            if (settings.GamesSource == MetadataGamesSource.Selected)
            {
                if (SelectedGames != null && SelectedGames.Count() > 0)
                {
                    games = SelectedGames.Select(a => a.Game).Distinct().ToList();
                }
                else
                {
                    return;
                }
            }
            else if (settings.GamesSource == MetadataGamesSource.AllFromDB)
            {
                games = Database.Games.ToList();
            }
            else if (settings.GamesSource == MetadataGamesSource.Filtered)
            {
                games = GamesView.CollectionView.Cast<GamesCollectionViewEntry>().Select(a => a.Game).Distinct().ToList();
            }

            await DownloadMetadata(settings, games);
        }

        public async void DownloadMetadata(MetadataDownloadViewModel model)
        {
            if (model.OpenView(MetadataDownloadViewModel.ViewMode.Manual, AppSettings.MetadataSettings.GetClone()) != true)
            {
                return;
            }

            await DownloadMetadata(model.Settings);
        }

        public void RestoreWindow()
        {
            Window.RestoreWindow();
        }

        public void AddCustomGame(IWindowFactory window)
        {
            var newGame = new Game()
            {
                Name = "New Game",
                CompletionStatusId = Database.GetCompletionStatusSettings().DefaultStatus
            };

            Database.Games.Add(newGame);
            if (GamesEditor.EditGame(newGame) == true)
            {
                OpenGame(newGame.Id);
            }
            else
            {
                Database.Games.Remove(newGame);
            }
        }

        public async void ImportWindowsStoreGames(InstalledGamesViewModel model)
        {
            if (model.OpenViewOnWindowsApps() == true && model.SelectedGames?.Any() == true)
            {
                var addedGames = InstalledGamesViewModel.AddImportableGamesToDb(model.SelectedGames, Database);
                if (AppSettings.DownloadMetadataOnImport)
                {
                    if (!GlobalTaskHandler.IsActive)
                    {
                        await DownloadMetadata(AppSettings.MetadataSettings, addedGames);
                    }
                    else
                    {
                        Logger.Warn("Skipping metadata download for manually added games, some global task is already in progress.");
                    }
                }

                if (!GlobalTaskHandler.IsActive)
                {
                    GlobalTaskHandler.CancelToken = new CancellationTokenSource();
                    GlobalTaskHandler.ProgressTask = Task.Run(() => UpdateGamesInstallSizes(GlobalTaskHandler.CancelToken.Token, addedGames, LOC.ProgressScanningImportedGamesInstallSize));
                    await GlobalTaskHandler.ProgressTask;
                }

                await SetSortingNames(addedGames);
            }
        }

        public async void ImportInstalledGames(InstalledGamesViewModel model, string path)
        {
            if (model.OpenView(path) == true && model.SelectedGames?.Any() == true)
            {
                var addedGames = InstalledGamesViewModel.AddImportableGamesToDb(model.SelectedGames, Database);
                if (AppSettings.DownloadMetadataOnImport)
                {
                    if (!GlobalTaskHandler.IsActive)
                    {
                        await DownloadMetadata(AppSettings.MetadataSettings, addedGames);
                    }
                    else
                    {
                        Logger.Warn("Skipping metadata download for manually added games, some global task is already in progress.");
                    }
                }

                if (!GlobalTaskHandler.IsActive)
                {
                    GlobalTaskHandler.CancelToken = new CancellationTokenSource();
                    GlobalTaskHandler.ProgressTask = Task.Run(() => UpdateGamesInstallSizes(GlobalTaskHandler.CancelToken.Token, addedGames, LOC.ProgressScanningImportedGamesInstallSize));
                    await GlobalTaskHandler.ProgressTask;
                }

                await SetSortingNames(addedGames);
            }
        }

        public async void ImportEmulatedGames(EmulatedGamesImportViewModel model)
        {
            if (model.OpenView() != true || !model.ImportedGames.HasItems())
            {
                return;
            }

            if (AppSettings.DownloadMetadataOnImport)
            {
                if (!GlobalTaskHandler.IsActive)
                {
                    await DownloadMetadata(AppSettings.MetadataSettings, model.ImportedGames);
                }
                else
                {
                    Logger.Warn("Skipping metadata download for manually added emulated games, some global task is already in progress.");
                }
            }

            if (!GlobalTaskHandler.IsActive)
            {
                GlobalTaskHandler.CancelToken = new CancellationTokenSource();
                GlobalTaskHandler.ProgressTask = Task.Run(() => UpdateGamesInstallSizes(GlobalTaskHandler.CancelToken.Token, model.ImportedGames, LOC.ProgressScanningImportedGamesInstallSize));
                await GlobalTaskHandler.ProgressTask;
            }

            await SetSortingNames(model.ImportedGames);
        }

        public void OpenAboutWindow(AboutViewModel model)
        {
            model.OpenView();
        }

        public void OpenIntegrationSettings(LibraryIntegrationsViewModel model)
        {
            model.OpenView();
        }

        public void ConfigureEmulators(EmulatorsViewModel model)
        {
            model.OpenView();
        }

        private void ConfigureSoftwareTools(ToolsConfigViewModel model)
        {
            model.OpenView();
        }

        public void ConfigureDatabaseFields(DatabaseFieldsManagerViewModel model)
        {
            model.OpenView();
        }

        private bool TrySelectGame(Guid id, bool restoreView = false)
        {
            var viewEntry = GamesView.Items.FirstOrDefault(a => a.Game.Id == id);
            if (viewEntry != null)
            {
                SelectedGames = new List<GamesCollectionViewEntry>(1) { viewEntry };
            }

            if (restoreView && Window?.Window?.IsActive == false)
            {
                Window.RestoreWindow();
            }

            return viewEntry != null;
        }

        public override void SelectGame(Guid id, bool restoreView = false)
        {
            TrySelectGame(id, restoreView);
        }

        public override void OpenGame(Guid id, bool restoreView = false)
        {
            SwitchToLibraryView();
            TrySelectGame(GamesView.Unifier.GetGroup(id)?.Primary.Id ?? id, restoreView);
            Pane = LibraryPane.Game;
        }

        /// <summary>For what ends in a list of games, like a filter set from somewhere else.</summary>
        public void ShowLibraryList()
        {
            SwitchToLibraryView();
            ActiveCollection = null;
            Pane = LibraryPane.AllGames;
        }

        public void ShowCollection(GameCollection collection)
        {
            SwitchToLibraryView();
            CollectionsModel.CancelDraft();
            ActiveCollection = collection;
            Pane = LibraryPane.AllGames;
        }

        /// <summary>Back to the whole library. The page of a game stays open: only the list changes.</summary>
        public void CloseCollection()
        {
            ActiveCollection = null;
        }

        /// <summary>The collection that is open changed its name.</summary>
        public void ReplaceCollection(GameCollection collection)
        {
            if (ActiveCollection?.Id == collection.Id)
            {
                ActiveCollection = collection;
            }
        }

        public void SelectGames(IEnumerable<Guid> gameIds, bool restoreView = false)
        {
            if (!gameIds.HasItems())
            {
                return;
            }

            var entries = GamesView.Items.Where(a => gameIds.Contains(a.Game.Id));
            if (entries.HasItems())
            {
                SelectedGames = entries.ToList();
            }

            if (restoreView && Window?.Window?.IsActive == false)
            {
                Window.RestoreWindow();
            }
        }

        protected virtual void OnClosing(CancelEventArgs args)
        {
            if (ignoreCloseActions)
            {
                return;
            }

            if (AppSettings.CloseToTray && AppSettings.EnableTray)
            {
                Visibility = Visibility.Hidden;
                args.Cancel = true;
                ImageSourceManager.Cache.Clear();
            }
            else
            {
                if (GlobalTaskHandler.IsActive)
                {
                    if (Dialogs.ShowMessage(
                        Resources.GetString("LOCBackgroundProgressCancelAskExit"),
                        Resources.GetString("LOCCrashClosePlaynite"),
                        MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                    {
                        args.Cancel = true;
                        return;
                    }
                }

                ShutdownApp();
            }
        }

        private void OnFileDropped(DragEventArgs args)
        {
            if (args.Data.GetDataPresent(DataFormats.FileDrop))
            {
                var files = (string[])args.Data.GetData(DataFormats.FileDrop);
                if (files.Count() == 1)
                {
                    Window.RestoreWindow();

                    var path = files[0];
                    if (File.Exists(path))
                    {
                        var ext = Path.GetExtension(path).ToLower();
                        if (ext.Equals(PlaynitePaths.PackedThemeFileExtention, StringComparison.OrdinalIgnoreCase))
                        {
                            App.InstallThemeFile(path);
                        }
                        else if (ext.Equals(PlaynitePaths.PackedExtensionFileExtention, StringComparison.OrdinalIgnoreCase))
                        {
                            App.InstallExtensionFile(path);
                        }
                        else
                        {
                            // Other file types to be added in #501
                            if (!(new List<string>() { ".exe", ".lnk", ".url" }).Contains(ext))
                            {
                                return;
                            }

                            Game game = null;
                            try
                            {
                                game = GameExtensions.GetGameFromExecutable(path, AppSettings.LnkImportMode);
                            }
                            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                            {
                                Logger.Error(e, "Failed to get game data from file.");
                                return;
                            }

                            var icoPath = game.Icon;
                            game.Icon = null;
                            if (icoPath.IsNullOrEmpty())
                            {
                                var exePath = game.GetRawExecutablePath();
                                if (!string.IsNullOrEmpty(exePath))
                                {
                                    icoPath = exePath;
                                }
                            }

                            if (!icoPath.IsNullOrEmpty())
                            {
                                game.Icon = Database.AddFile(icoPath, game.Id, true, CancellationToken.None);
                            }

                            Database.Games.Add(game);
                            if (GamesEditor.EditGame(game) == true)
                            {
                                OpenGame(game.Id);
                            }
                            else
                            {
                                Database.Games.Remove(game);
                            }
                        }
                    }
                    else if (Directory.Exists(path))
                    {
                        var instModel = new InstalledGamesViewModel(
                           new InstalledGamesWindowFactory(),
                           Dialogs,
                           Database,
                           AppSettings);
                        ImportInstalledGames(instModel, path);
                    }
                }
            }
        }

        public void ClearMessages()
        {
            App.Notifications.RemoveAll();
            AppSettings.NotificationPanelVisible = false;
        }

        public void CheckForUpdate()
        {
            var updater = new Updater(App);
            var appUpdateAvailable = false;
            var addonUpdates = new List<AddonUpdate>();
            var dialogRes = Dialogs.ActivateGlobalProgress((args) =>
                {
                    appUpdateAvailable = updater.IsUpdateAvailable;
                    args.Text = LOC.AddonLookingForUpdates.GetLocalized();
                    addonUpdates = Addons.CheckAddonUpdates(App.ServicesClient);
                },
                new GlobalProgressOptions(LOC.AppLookingForUpdates) { IsIndeterminate = true });

            if (dialogRes.Result != true)
            {
                Dialogs.ShowErrorMessage(dialogRes.Error?.Message ?? "Update check failed.");
                return;
            }

            if (!appUpdateAvailable && !addonUpdates.HasItems())
            {
                Dialogs.ShowMessage(LOC.UpdateNoNewUpdateMessage.GetLocalized(), string.Empty);
                return;
            }

            if (appUpdateAvailable)
            {
                var model = new UpdateViewModel(updater, new UpdateWindowFactory(), Resources, Dialogs, App.Mode);
                if (model.OpenView() == true)
                    return;
            }

            if (addonUpdates.HasItems())
            {
                var model = new AddonsViewModel(new AddonsWindowFactory(), Dialogs, Resources, App.ServicesClient, Extensions, AppSettings, App, addonUpdates);
                model.OpenView();
            }
        }

        public void SwitchToFullscreenMode()
        {
            Logger.Info("Switching to Fullscreen mode.");
            if (GlobalTaskHandler.IsActive)
            {
                if (Dialogs.ShowMessage(
                    Resources.GetString(LOC.BackgroundProgressCancelAskSwitchMode),
                    Resources.GetString(LOC.MenuOpenFullscreen),
                    MessageBoxButton.YesNo) != MessageBoxResult.Yes)
                {
                    return;
                }

                var dialogRes = Dialogs.ActivateGlobalProgress((_) =>
                    {
                        var waitRes = GlobalTaskHandler.CancelAndWait(30_000);
                        if (waitRes == false)
                        {
                            Logger.Error("Active global task failed to finish in time when switching to fullscreen mode.");
                        }
                    },
                    new GlobalProgressOptions(LOC.OpeningFullscreenModeMessage));
                if (dialogRes.Error != null)
                {
                    Logger.Error(dialogRes.Error, "Cancelling global task when switching to fullscreen mode failed.");
                }
            }

            CloseView();
            App.QuitAndStart(
                PlaynitePaths.FullscreenExecutablePath,
                new CmdLineOptions()
                {
                    SkipLibUpdate = true,
                    StartInFullscreen = true,
                    MasterInstance = true,
                    SafeStartup = App.CmdLine.SafeStartup,
                    UserDataDir = App.CmdLine.UserDataDir
                }.ToString());
        }

        public void PlayRandomGame()
        {
            var model = new RandomGameSelectViewModel(
                Database,
                GamesView,
                new RandomGameSelectWindowFactory(),
                Resources);
            model.OpenView();
            if (model.SelectedAction == RandomGameSelectAction.Play)
            {
                OpenGame(model.SelectedGame.Id);
                GamesEditor.PlayGame(model.SelectedGame, true);
            }
            else if (model.SelectedAction == RandomGameSelectAction.Navigate)
            {
                if (AppSettings.ViewSettings.GamesViewType == DesktopView.List)
                {
                    AppSettings.ViewSettings.GamesViewType = DesktopView.Details;
                }
                else if (AppSettings.ViewSettings.GamesViewType == DesktopView.Grid)
                {
                    if (!AppSettings.GridViewSideBarVisible)
                    {
                        AppSettings.GridViewSideBarVisible = true;
                    }
                }

                OpenGame(model.SelectedGame.Id);
            }
        }

        public void ViewSelectRandomGame()
        {
            var count = GamesView.CollectionView.Count;
            if (count == 1)
            {
                OpenGame((GamesView.CollectionView.GetItemAt(0) as GamesCollectionViewEntry).Id);
            }
            else if (count > 1)
            {
                while (true)
                {
                    var index = GlobalRandom.Next(0, count);
                    var newGame = GamesView.CollectionView.GetItemAt(index) as GamesCollectionViewEntry;
                    if (SelectedGame == null || SelectedGame != newGame)
                    {
                        OpenGame(newGame.Id);
                        break;
                    }
                }
            }
        }

        public void OpenView()
        {
            if (App.CmdLine.StartClosedToTray && AppSettings.EnableTray)
            {
                Visibility = Visibility.Hidden;
            }

            Window.Show(this);
            App.UpdateScreenInformation(Window.Window);
            Window.Window.LocationChanged += Window_LocationChanged;

            if (AppSettings.StartMinimized)
            {
                WindowState = WindowState.Minimized;
            }
            else if (!Atrio.AtrioCaptura.IsActive)
            {
                Window.RestoreWindow();
            }

            InitializeView();
        }

        public override void CloseView()
        {
            ignoreCloseActions = true;
            Window.Close();
            ignoreCloseActions = false;
            Dispose();
        }

        public virtual void ClearFilters()
        {
            AppSettings.FilterSettings.ClearFilters();
            ActiveFilterPreset = null;
        }

        public void Dispose()
        {
            IsDisposing = true;
            Extensions.DeferredPluginStarted -= Extensions_DeferredPluginStarted;
            GamesView?.Dispose();
            GamesStats?.Dispose();
            achievementsPreloader?.Dispose();
            achievementsPage?.Dispose();
            achievementsSwap?.Dispose();
            achievementsCaptureTimer?.Stop();
            AppSettings.FilterSettings.PropertyChanged -= FilterSettings_PropertyChanged;
            Window.Window.LocationChanged -= Window_LocationChanged;
        }

        private Guid? selectionBeforeUnification;

        private void GamesView_UnifiedGroupsRefreshed(object sender, EventArgs e)
        {
            // The copy that represents a game can change (after installing it from another store,
            // for example). The selection has to follow the game instead of getting lost.
            if (selectionBeforeUnification is Guid gameId)
            {
                var target = GamesView.Unifier.GetGroup(gameId)?.Primary.Id ?? gameId;
                if (SelectedGame?.Id != target)
                {
                    TrySelectGame(target);
                }
            }

            selectionBeforeUnification = null;
            StoreFilter.Refresh();
        }

        protected override Game ChooseGameCopy(UnifiedGame group)
        {
            return new StoreChooserViewModel(new StoreChooserWindowFactory(), group).OpenView();
        }

        private void Window_LocationChanged(object sender, EventArgs e)
        {
            App.UpdateScreenInformation(Window.Window);
        }

        public bool OpenPluginSettings(Guid pluginId)
        {
            Extensions.EnsureDeferredPluginStarted(pluginId);
            if (!Extensions.Plugins.ContainsKey(pluginId))
            {
                Logger.Error($"Cannot open plugin settings, plugin is not loaded {pluginId}");
                return false;
            }

            var model = new PluginSettingsViewModel(
                new PluginSettingsWindowFactory(),
                Resources,
                Dialogs,
                Extensions,
                pluginId);
            return model.OpenView() ?? false;
        }

        /// <summary>
        /// The selection also goes away when the list rebuilds the entry of a game, after installing it for
        /// example, or when a filter leaves the game out of the list. None of that closes the page the user
        /// is reading: only a game that left the library does.
        /// </summary>
        private void ReviewGamePage()
        {
            var page = SelectedGameDetails;
            Application.Current?.Dispatcher.BeginInvoke(new Action(() =>
            {
                if (IsDisposing || (SelectedGame != null && SelectedGameDetails != null))
                {
                    return;
                }

                if (IsGamePane && page != null &&
                    TrySelectGame(GamesView.Unifier.GetGroup(page.Game.Id)?.Primary.Id ?? page.Game.Id))
                {
                    return;
                }

                SelectedGameDetails = null;
                SelectedGames = null;
                OnPropertyChanged(nameof(SelectedGameDetails));
                if (IsGamePane)
                {
                    Pane = paneBeforeGame;
                }
            }), System.Windows.Threading.DispatcherPriority.Background);
        }

        /// <summary>The page of a game only counts while the library is the page on screen.</summary>
        private bool IsGamePageOpen =>
            IsGamePane && SidebarItems.Any(a => a.Selected && a.SideItem is MainSidebarViewItem item && item.AppView == ApplicationView.Library);

        private void LeaveGamePage()
        {
            if (SelectedGameDetails?.ShowAchievements == true)
            {
                SelectedGameDetails.ShowAchievements = false;
            }
            else
            {
                Pane = paneBeforeGame;
            }
        }

        public BrowserViewModel BrowserModel { get; private set; }
        private SidebarWrapperItem browserItem;
        private SidebarWrapperItem itemBeforeBrowser;

        private bool OpenLinkInBrowser(string url)
        {
            var opened = false;
            try
            {
                Application.Current?.Dispatcher.Invoke(new Action(() => opened = OpenInBrowser(url)));
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                // The link still has to open: the system takes over.
                Logger.Error(e, "Failed to open a link in the browser of Atrio.");
            }

            return opened;
        }

        /// <summary>Opens an address in the browser of Atrio, whatever is chosen for the links.</summary>
        public bool OpenInBrowser(string url)
        {
            if (browserItem == null)
            {
                return false;
            }

            // A window waiting for an answer has the main one locked: this page wouldn't be reachable.
            if (System.Windows.Interop.ComponentDispatcher.IsThreadModal)
            {
                if (!Playnite.WebView.WebViewFactory.IsWindowsBrowserAvailable())
                {
                    Dialogs.ShowMessage(
                        ResourceProvider.GetString("LOCAtrioBrowserUnavailable"),
                        ResourceProvider.GetString("LOCAtrioBrowser"));
                    return true;
                }

                var view = App.PlayniteApiGlobal.WebViews.CreateView(1280, 800);
                view.WindowHost.Closed += (_, __) => Application.Current?.Dispatcher.BeginInvoke(new Action(view.Dispose));
                view.Navigate(url);
                view.Open();
                return true;
            }

            var current = SidebarItems.FirstOrDefault(a => a.Selected);
            if (current != null && current != browserItem)
            {
                itemBeforeBrowser = current;
            }

            browserItem.SideItem.Visible = true;
            browserItem.ActivateNow();
            BrowserModel.Open(url);
            if (Window?.Window?.WindowState == WindowState.Minimized || Window?.Window?.IsVisible == false)
            {
                RestoreWindow();
            }

            return true;
        }

        /// <summary>Takes the browser off the row and goes back to where the user came from.</summary>
        public void CloseBrowser()
        {
            if (itemBeforeBrowser != null)
            {
                itemBeforeBrowser.ActivateNow();
            }
            else
            {
                SwitchToLibraryView();
            }

            browserItem.SideItem.Visible = false;
        }

        public void SwitchToLibraryView()
        {
            SidebarItems.First(a => a.SideItem is MainSidebarViewItem item && item.AppView == ApplicationView.Library).ActivateNow();
        }

        internal void ProcessUriRequest(PlayniteUriEventArgs args)
        {
            var arguments = args.Arguments;
            if (args.Arguments.Count() == 0)
            {
                return;
            }

            var command = arguments[0];
            switch (command)
            {
                case UriCommands.ShowGame:
                    if (Guid.TryParse(arguments[1], out var gameId))
                    {
                        var game = Database.Games[gameId];
                        if (game == null)
                        {
                            Logger.Error($"Cannot display game, game {arguments[1]} not found.");
                        }
                        else
                        {
                            RestoreWindow();
                            OpenGame(game.Id);
                        }
                    }
                    else
                    {
                        Logger.Error($"Can't display game, failed to parse game id: {arguments[1]}");
                    }

                    break;

                case UriCommands.Restore:
                    Window.Window.RestoreWindow();
                    break;

                default:
                    Logger.Warn($"Uknown URI command {command}");
                    break;
            }
        }

        public override IEnumerable<SearchItem> GetSearchCommands()
        {
            SearchItem createItemG<T>(string root, string name, RelayCommand<T> command, T commandParam = null, object icon = null) where T : class
            {
                return new SearchItem(
                    root.IsNullOrEmpty() ? name.GetLocalized() : $"{root.GetLocalized()} > {name.GetLocalized()}",
                    LOC.Open,
                    () => command.Execute(commandParam),
                    icon);
            }

            SearchItem createItemH(string root, string name, RelayCommand command, object icon = null)
            {
                return new SearchItem(
                    root.IsNullOrEmpty() ? name.GetLocalized() : $"{root.GetLocalized()} > {name.GetLocalized()}",
                    LOC.Open,
                    () => command.Execute(),
                    icon);
            }

            SearchItem createItem<T>(string root, string name, RelayCommand<T> command, T commandParam, object icon = null)
            {
                return new SearchItem(
                    root.IsNullOrEmpty() ? name.GetLocalized() : $"{root.GetLocalized()} > {name.GetLocalized()}",
                    LOC.Open,
                    () => command.Execute(commandParam),
                    icon);
            }

            // Add game
            yield return createItemG(LOC.MenuAddGame, LOC.MenuAddGameManual, AddCustomGameCommand);
            yield return createItemG(LOC.MenuAddGame, LOC.MenuAddGameInstalled, AddInstalledGamesCommand);
            yield return createItemG(LOC.MenuAddGame, LOC.MenuAddGameEmulated, AddEmulatedGamesCommand);
            yield return createItemG(LOC.MenuAddGame, LOC.MenuAddWindowsStore, AddWindowsStoreGamesCommand);

            // Library
            yield return createItemG(LOC.Library, LOC.MenuConfigureIntegrations, OpenLibraryIntegrationsConfigCommand);
            yield return createItemG(LOC.Library, LOC.MenuLibraryManagerTitle, OpenDbFieldsManagerCommand);
            yield return createItemG(LOC.Library, LOC.MenuConfigureEmulatorsMenuTitle, OpenEmulatorsCommand);
            yield return createItemG(LOC.Library, LOC.MenuDownloadMetadata, DownloadMetadataCommand);
            yield return createItemG(LOC.Library, LOC.MenuSoftwareTools, OpenSoftwareToolsCommand);
            yield return createItemH(LOC.Library, LOC.MenuBackupData, BackupDataCommand, "BackupIcon");
            yield return createItemH(LOC.Library, LOC.MenuRestoreBackup, RestoreDataBackupCommand, "RestoreBackupIcon");

            // Library update
            foreach (var plugin in Extensions.LibraryPlugins)
            {
                yield return createItemG(LOC.MenuReloadLibrary, plugin.Name, UpdateLibraryCommand, plugin, plugin.LibraryIcon);
            }

            // Extensions main menu items
            foreach (var item in MenuItems.GetSearchExtensionsMainMenuItem(this))
            {
                yield return item;
            }

            // Extensions global commands
            foreach (var item in MenuItems.GetGlobalPluginCommands(this))
            {
                yield return item;
            }

            // Switch mode
            yield return new SearchItem(LOC.MenuOpenFullscreen, LOC.Activate, () => SwitchToFullscreenMode(), "FullscreenModeIcon");

            // Settings
            yield return new SearchItem(LOC.MenuPlayniteSettingsTitle, LOC.Open, () => OpenSettingsCommand.Execute(null), "SettingsIcon");

            // Plugin settings
            foreach (var plugin in Extensions.Plugins)
            {
                yield return createItem(LOC.ExtensionSettingsMenu, plugin.Value.Description.Name, OpenPluginSettingsCommand, plugin.Key, plugin.Value.PluginIcon);
            }

            // Random game
            yield return new SearchItem(LOC.MenuSelectRandomGame, LOC.Open, () => SelectRandomGameCommand.Execute(null), "DiceIcon");

            // Addons window
            yield return new SearchItem(LOC.MenuAddons, LOC.Open, () => OpenAddonsCommand.Execute(null), "AddonsIcon");

            // Open client
            foreach (var tool in ThirdPartyTools)
            {
                yield return createItem(LOC.MenuOpenClient, tool.Name, ThirdPartyToolOpenCommand, tool, tool.Icon);
            }

            // Check for updates
            yield return new SearchItem(LOC.CheckForUpdates, LOC.Activate, () => CheckForUpdateCommand.Execute(null));

            // Help
            yield return new SearchItem(LOC.MenuAbout, LOC.Open, () => OpenAboutCommand.Execute(null), "AboutPlayniteIcon");
            yield return new SearchItem(LOC.CrashRestartSafe, LOC.Activate, () => RestartInSafeMode.Execute(null));
            yield return createItemG(LOC.MenuHelpTitle, LOC.OpenGameManual, GlobalCommands.NavigateUrlCommand, UrlConstants.UserManual);
            yield return createItemG(LOC.MenuHelpTitle, LOC.MenuIssues, ReportIssueCommand);

            // Restore window
            yield return new SearchItem(LOC.RestoreWindow, LOC.Activate, () => Window.RestoreWindow());

            // Exit
            yield return new SearchItem(LOC.ExitPlaynite, LOC.Activate, () => ShutdownCommand.Execute(null), "ExitIcon");
        }

        public override void OpenSettings(int settingsPageIndex)
        {
            new SettingsViewModel(Database,
                AppSettings,
                new SettingsWindowFactory(),
                Dialogs,
                Resources,
                Extensions,
                App).OpenView((DesktopSettingsPage)settingsPageIndex);
        }

        public void OpenSettings()
        {
            OpenSettings(0);
        }

        public override void EditGame(Game game)
        {
            if (GamesEditor.EditGame(game) == true)
            {
                SelectGame(game.Id);
            }
        }

        public override void AssignCategories(Game game)
        {
            if (GamesEditor.SetGameCategories(game) == true)
            {
                SelectGame(game.Id);
            }
        }

        public void OpenSearch()
        {
            if (AppSettings.ShowTopPanelSearchBox && AppSettings.GlobalSearchOpenWithLegacySearch)
            {
                OpenGlobalSearch();
            }
            else if (AppSettings.ShowTopPanelSearchBox && !AppSettings.GlobalSearchOpenWithLegacySearch)
            {
                FocusSearchBox();
            }
            else
            {
                OpenGlobalSearch();
            }
        }

        public void FocusSearchBox()
        {
            SearchOpened = false;
            SearchOpened = true;
        }

        public void OpenGlobalSearch()
        {
            if (currentGlobalSearch != null)
            {
                if (currentGlobalSearch.Active)
                {
                    currentGlobalSearch.Close();
                }
                else
                {
                    currentGlobalSearch.Focus();
                }
            }
            else
            {
                CreateAndSetGlobalSearchView();
                currentGlobalSearch.OpenSearch();
            }
        }

        public void OpenSearch(string searchTerm)
        {
            currentGlobalSearch?.Close();
            CreateAndSetGlobalSearchView();
            currentGlobalSearch.OpenSearch(searchTerm);
        }

        public void OpenSearch(SearchContext context, string searchTerm)
        {
            currentGlobalSearch?.Close();
            CreateAndSetGlobalSearchView();
            currentGlobalSearch.OpenSearch(context, searchTerm);
        }

        private SearchViewModel CreateAndSetGlobalSearchView()
        {
            currentGlobalSearch = new SearchViewModel(
              new SearchWindowFactory(),
              Database,
              Extensions,
              this);
            currentGlobalSearch.SearchClosed += (_, __) => currentGlobalSearch = null;
            return currentGlobalSearch;
        }

        public void RegisterSystemSearchHotkey()
        {
            UnregisterSystemSearchHotkey();
            if (AppSettings.SystemSearchHotkey == null)
            {
                return;
            }

            try
            {
                Window.Window.RegisterHotKeyHandler(1337, AppSettings.SystemSearchHotkey, () =>
                {
                    OpenGlobalSearch();
                });
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                Logger.Error(e, "Failed to register system search hotkey.");
            }
        }

        public void UnregisterSystemSearchHotkey()
        {
            try
            {
                Window.Window.UnregisterHotKeyHandler(1337);
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                Logger.Error(e, "Failed to unregister system search hotkey.");
            }
        }

        private void GameControllerInputButtonChanged(object sender, OnControllerButtonStateChangedArgs e)
        {
            if (AppSettings.EnableGameControllerSupport &&
                AppSettings.GuideControllerButtonSwitchesFullscreen &&
                e.Button == ControllerInput.Guide &&
                e.State == ControllerInputState.Released)
            {
                SwitchToFullscreenMode();
                return;
            }

            foreach (var plugin in Extensions.Plugins.Values)
            {
                try
                {
                    plugin.Plugin.OnDesktopControllerButtonStateChanged(e);
                }
                catch (Exception exc)
                {
                    Logger.Error(exc, $"Plugin {plugin.Description.Id} failed to process controller input.");
                }
            }
        }

        private void GameControllerOnControllerDisconnected(object sender, OnControllerDisconnectedArgs e)
        {
            foreach (var plugin in Extensions.Plugins.Values)
            {
                try
                {
                    plugin.Plugin.OnControllerDisconnected(e);
                }
                catch (Exception exc)
                {
                    Logger.Error(exc, $"Plugin {plugin.Description.Id} failed to process controller connected event.");
                }
            }
        }

        private void GameControllerOnControllerConnected(object sender, OnControllerConnectedArgs e)
        {
            foreach (var plugin in Extensions.Plugins.Values)
            {
                try
                {
                    plugin.Plugin.OnControllerConnected(e);
                }
                catch (Exception exc)
                {
                    Logger.Error(exc, $"Plugin {plugin.Description.Id} failed to process controller disconnected event.");
                }
            }
        }
    }
}