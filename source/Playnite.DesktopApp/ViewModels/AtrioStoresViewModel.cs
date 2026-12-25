using Playnite.Atrio;
using Playnite.Common;
using Playnite.Plugins;
using Playnite.SDK;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Playnite.DesktopApp.ViewModels
{
    /// <summary>An extension of the browser on the page of the stores, with its switch.</summary>
    public class BrowserExtensionItem : ObservableObject
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private readonly DesktopAppViewModel main;

        public BrowserExtensionInfo Info { get; }
        public string Name => Info.Name;
        public string Description => ResourceProvider.GetString(Info.DescriptionKey);
        public bool Available => Atrio.EdgeBrowser.IsAvailable();

        private string state;
        public string State
        {
            get => state;
            set
            {
                SetValue(ref state, value);
                OnPropertyChanged(nameof(HasState));
            }
        }

        public bool HasState => !State.IsNullOrEmpty();

        public RelayCommand<object> OpenHomepageCommand { get; }

        public BrowserExtensionItem(DesktopAppViewModel main, BrowserExtensionInfo info)
        {
            this.main = main;
            Info = info;
            OpenHomepageCommand = new RelayCommand<object>(_ => Playnite.Commands.GlobalCommands.NavigateUrl(info.Homepage));
            State = GetState();
        }

        public bool IsOn
        {
            get => GameUnifier.Current?.Settings.BrowserExtensions?.Contains(Info.Id, StringComparer.OrdinalIgnoreCase) == true;
            set
            {
                var settings = GameUnifier.Current?.Settings;
                if (settings == null)
                {
                    return;
                }

                settings.BrowserExtensions.RemoveAll(a => string.Equals(a, Info.Id, StringComparison.OrdinalIgnoreCase));
                if (value)
                {
                    settings.BrowserExtensions.Add(Info.Id);
                }

                settings.Save();
                OnPropertyChanged();
                Apply(value);
            }
        }

        private string GetState()
        {
            if (!Available)
            {
                return ResourceProvider.GetString("LOCAtrioExtensionNoEngine");
            }

            return BrowserExtensions.GetInstalled(Info.Id) != null || !IsOn ? null : ResourceProvider.GetString("LOCAtrioExtensionPending");
        }

        /// <summary>Gets the copy of the store now, so the browser has it when it opens, and loads it if it's open.</summary>
        private async void Apply(bool on)
        {
            try
            {
                if (on && Available)
                {
                    State = ResourceProvider.GetString("LOCAtrioExtensionDownloading");
                    string version = null;
                    try
                    {
                        version = Microsoft.Web.WebView2.Core.CoreWebView2Environment.GetAvailableBrowserVersionString();
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException))
                    {
                        logger.Debug(e, "Failed to read the version of the engine of Edge.");
                    }

                    var folder = await BrowserExtensions.EnsureAsync(Info.Id, version, System.Threading.CancellationToken.None);
                    State = folder == null ? ResourceProvider.GetString("LOCAtrioExtensionFailed") : null;
                }
                else
                {
                    State = GetState();
                }

                if (main.BrowserModel != null)
                {
                    await main.BrowserModel.RefreshExtensionsAsync();
                }
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Error(e, $"Failed to turn the extension {Info.Name} {(on ? "on" : "off")}.");
                State = ResourceProvider.GetString("LOCAtrioExtensionFailed");
            }
        }
    }

    public class StoresViewModel : ObservableObject
    {
        /// <summary>What was read of the library and of the folders of the add-ons, apart from the window.</summary>
        private class Reading
        {
            public Dictionary<Guid, int> Games = new Dictionary<Guid, int>();
            public Dictionary<Guid, int> Installed = new Dictionary<Guid, int>();
            public Dictionary<Guid, int> Emulated;
            public List<Emulator> Emulators;
            public List<ExtensionManifest> Addons;
            public string RetroAchievementsUser;
        }

        private static readonly ILogger logger = LogManager.GetLogger();
        private readonly DesktopAppViewModel main;
        private readonly Dispatcher dispatcher;
        private readonly PageRefreshGate gate = new PageRefreshGate();

        // The program of a store is the business of its add-on, which can take long or fail.
        private readonly OutsideChecks<Guid, StoreClientState> clients = new OutsideChecks<Guid, StoreClientState>(StoreClientState.Missing);
        private Task asked = Task.CompletedTask;

        /// <summary>What the cards on screen were made from: the same again makes nothing.</summary>
        private string made;

        private List<BrowserExtensionItem> browserExtensionItems;
        public List<BrowserExtensionItem> BrowserExtensionItems =>
            browserExtensionItems ?? (browserExtensionItems = BrowserExtensions.Catalog.Select(a => new BrowserExtensionItem(main, a)).ToList());

        // What the page shows changes card by card: the lists themselves are always the same ones.
        public ObservableCollection<StoreCard> Stores { get; } = new ObservableCollection<StoreCard>();

        public ObservableCollection<StoreCard> DisabledStores { get; } = new ObservableCollection<StoreCard>();

        public bool HasDisabledStores => DisabledStores.Count > 0;

        public ObservableCollection<EmulatorCard> Emulators { get; } = new ObservableCollection<EmulatorCard>();

        public bool HasEmulators => Emulators.Count > 0;

        public string EmulatorsIntro => string.Format(ResourceProvider.GetString("LOCAtrioEmulatorsIntro"), Playnite.Emulators.Emulation.Definitions.Count);

        public bool HasAchievements => main.Extensions.Plugins.ContainsKey(AtrioInfo.AchievementsPluginId);

        /// <summary>One choice for stores and emulators: both are the same library to the user.</summary>
        public LibraryUpdateCheckFrequency LibraryCheckFrequency
        {
            get => main.AppSettings.CheckForLibraryUpdates;
            set
            {
                main.AppSettings.CheckForLibraryUpdates = value;
                main.AppSettings.CheckForEmulatedLibraryUpdates = value;
                main.AppSettings.SaveSettings();
                OnPropertyChanged();
            }
        }

        public string LastLibraryCheckText
        {
            get
            {
                var last = main.AppSettings.LastLibraryUpdateCheck;
                return last == default(DateTime) ?
                    ResourceProvider.GetString("LOCAtrioLibraryCheckNever") :
                    string.Format(ResourceProvider.GetString("LOCAtrioLibraryCheckLast"), last.ToString("g", Localization.ApplicationLanguageCultureInfo));
            }
        }

        private string retroAchievementsText;
        public string RetroAchievementsText
        {
            get => retroAchievementsText;
            set => SetValue(ref retroAchievementsText, value);
        }

        public ObservableCollection<StorePriorityItem> Priority { get; } = new ObservableCollection<StorePriorityItem>();

        private string unifySummary;
        public string UnifySummary
        {
            get => unifySummary;
            set => SetValue(ref unifySummary, value);
        }

        public bool UnifyDuplicates
        {
            get => GameUnifier.Current?.Settings.UnifyDuplicates == true;
            set
            {
                var unifier = GameUnifier.Current;
                unifier.Settings.UnifyDuplicates = value;
                unifier.Settings.Save();
                unifier.Rebuild();
                OnPropertyChanged();
                UpdateSummary();
            }
        }

        public bool AskStoreOnStart
        {
            get => GameUnifier.Current?.Settings.AskStoreOnStart == true;
            set
            {
                var unifier = GameUnifier.Current;
                unifier.Settings.AskStoreOnStart = value;
                unifier.Settings.Save();
                OnPropertyChanged();
            }
        }

        public bool DirectInstall
        {
            get => GameUnifier.Current?.Settings.DirectInstall == true;
            set
            {
                var unifier = GameUnifier.Current;
                unifier.Settings.DirectInstall = value;
                unifier.Settings.Save();
                OnPropertyChanged();
            }
        }

        public bool DetectOpenGames
        {
            get => GameUnifier.Current?.Settings.DetectOpenGames == true;
            set
            {
                var unifier = GameUnifier.Current;
                unifier.Settings.DetectOpenGames = value;
                unifier.Settings.Save();
                OpenGames.SetEnabled(value);
                OnPropertyChanged();
            }
        }

        public bool CountOutsidePlaytime
        {
            get => GameUnifier.Current?.Settings.CountOutsidePlaytime == true;
            set
            {
                var unifier = GameUnifier.Current;
                unifier.Settings.CountOutsidePlaytime = value;
                unifier.Settings.Save();
                OnPropertyChanged();
            }
        }

        public bool BackupSaves
        {
            get => GameUnifier.Current?.Settings.BackupSaves == true;
            set
            {
                var unifier = GameUnifier.Current;
                unifier.Settings.BackupSaves = value;
                unifier.Settings.Save();
                OnPropertyChanged();
                if (value)
                {
                    GetLudusavi();
                }
            }
        }

        /// <summary>Ludusavi comes as soon as the copies are turned on, so the first one doesn't wait for it.</summary>
        private async void GetLudusavi()
        {
            try
            {
                if (await Ludusavi.InstallAsync(System.Threading.CancellationToken.None))
                {
                    return;
                }
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                LogManager.GetLogger().Error(e, "Failed to get Ludusavi.");
            }

            main.Dialogs.ShowErrorMessage(ResourceProvider.GetString("LOCAtrioSavesDownloadFailed"), ResourceProvider.GetString("LOCAtrioSavesTitle"));
            BackupSaves = false;
        }

        public bool LightWhilePlaying
        {
            get => GameUnifier.Current?.Settings.LightWhilePlaying == true;
            set
            {
                var unifier = GameUnifier.Current;
                unifier.Settings.LightWhilePlaying = value;
                unifier.Settings.Save();
                OnPropertyChanged();
            }
        }

        public bool AcceptStoreTerms
        {
            get => GameUnifier.Current?.Settings.AcceptStoreTerms == true;
            set
            {
                var unifier = GameUnifier.Current;
                unifier.Settings.AcceptStoreTerms = value;
                unifier.Settings.Save();
                OnPropertyChanged();
            }
        }

        public bool ShowFreeGames
        {
            get => GameUnifier.Current?.Settings.ShowFreeGames == true;
            set
            {
                var unifier = GameUnifier.Current;
                unifier.Settings.ShowFreeGames = value;
                unifier.Settings.Save();
                OnPropertyChanged();
                main.HomeModel?.Refresh();
            }
        }

        public bool FreeGameTrials
        {
            get => GameUnifier.Current?.Settings.FreeGameTrials == true;
            set
            {
                var unifier = GameUnifier.Current;
                unifier.Settings.FreeGameTrials = value;
                unifier.Settings.Save();
                OnPropertyChanged();
                Playnite.Atrio.FreeGames.Forget();
                main.HomeModel?.Refresh();
            }
        }

        public bool FreeGameNews
        {
            get => GameUnifier.Current?.Settings.FreeGameNews == true;
            set
            {
                var unifier = GameUnifier.Current;
                unifier.Settings.FreeGameNews = value;
                unifier.Settings.Save();
                OnPropertyChanged();
                Playnite.Atrio.FreeGames.Forget();
                main.HomeModel?.Refresh();
            }
        }

        public bool WishlistAlerts
        {
            get => GameUnifier.Current?.Settings.WishlistAlerts == true;
            set
            {
                var unifier = GameUnifier.Current;
                unifier.Settings.WishlistAlerts = value;
                unifier.Settings.Save();
                OnPropertyChanged();
            }
        }

        public string SyncFolder => GameUnifier.Current?.Settings.SyncFolder;

        public bool IsSyncing => !SyncFolder.IsNullOrWhiteSpace();

        public bool SyncSaves
        {
            get => GameUnifier.Current?.Settings.SyncSaves == true;
            set
            {
                var unifier = GameUnifier.Current;
                unifier.Settings.SyncSaves = value;
                unifier.Settings.Save();
                OnPropertyChanged();
            }
        }

        /// <summary>"Synchronized 3 min ago with 1 other computer", or what went wrong.</summary>
        public string SyncStatus
        {
            get
            {
                if (!IsSyncing)
                {
                    return ResourceProvider.GetString("LOCAtrioSyncOff");
                }

                if (!PcSync.LastError.IsNullOrEmpty())
                {
                    return PcSync.LastError;
                }

                if (PcSync.LastSync == null)
                {
                    return ResourceProvider.GetString("LOCAtrioSyncSoon");
                }

                var minutes = (int)Math.Max(0, (DateTime.UtcNow - PcSync.LastSync.Value).TotalMinutes);
                var when = minutes < 1 ? ResourceProvider.GetString("LOCAtrioSyncJustNow") : string.Format(ResourceProvider.GetString("LOCAtrioSyncMinutesAgo"), minutes);
                return string.Format(
                    ResourceProvider.GetString(PcSync.OtherComputers == 1 ? "LOCAtrioSyncStatusOne" : "LOCAtrioSyncStatus"),
                    when,
                    PcSync.OtherComputers);
            }
        }

        public RelayCommand<object> ChooseSyncFolderCommand => new RelayCommand<object>(_ =>
        {
            var path = main.Dialogs.SelectFolder();
            if (path.IsNullOrWhiteSpace())
            {
                return;
            }

            // Inside the folder of Atrio it would only synchronize with itself.
            if (Leftovers.Overlaps(path, PlaynitePaths.ConfigRootPath))
            {
                main.Dialogs.ShowMessage(ResourceProvider.GetString("LOCAtrioSyncInsideAtrio"), ResourceProvider.GetString("LOCAtrioSyncTitle"));
                return;
            }

            var unifier = GameUnifier.Current;
            unifier.Settings.SyncFolder = path;
            unifier.Settings.Save();
            NotifySync();
            PcSync.RunSoon();
        });

        public RelayCommand<object> StopSyncCommand => new RelayCommand<object>(_ =>
        {
            var unifier = GameUnifier.Current;
            unifier.Settings.SyncFolder = null;
            unifier.Settings.Save();
            NotifySync();
        });

        public RelayCommand<object> SyncNowCommand => new RelayCommand<object>(_ => PcSync.RunSoon(), _ => IsSyncing);

        private void NotifySync()
        {
            OnPropertyChanged(nameof(SyncFolder));
            OnPropertyChanged(nameof(IsSyncing));
            OnPropertyChanged(nameof(SyncStatus));
        }

        private void PcSync_Changed(object sender, EventArgs e)
        {
            System.Windows.Application.Current?.Dispatcher?.BeginInvoke(new Action(NotifySync));
        }

        public RelayCommand<StoreCard> OpenClientCommand { get; }
        public RelayCommand<StoreCard> ConfigureCommand { get; }
        public RelayCommand<StoreCard> UpdateLibraryCommand { get; }
        public RelayCommand<StoreCard> EnableCommand { get; }
        public RelayCommand<StorePriorityItem> MoveUpCommand { get; }
        public RelayCommand<StorePriorityItem> MoveDownCommand { get; }
        public RelayCommand<object> UpdateAllCommand { get; }
        public RelayCommand<object> OpenAddonsCommand { get; }
        public RelayCommand<object> AddEmulatorsCommand { get; }
        public RelayCommand<object> AddEmulatedGamesCommand { get; }
        public RelayCommand<object> ConfigureEmulatorsCommand { get; }
        public RelayCommand<EmulatorCard> ShowEmulatorGamesCommand { get; }
        public RelayCommand<object> ConnectAchievementsCommand { get; }

        public StoresViewModel(DesktopAppViewModel main)
        {
            this.main = main;
            dispatcher = Dispatcher.CurrentDispatcher;
            PcSync.Changed += PcSync_Changed;
            OpenClientCommand = new RelayCommand<StoreCard>(a => a?.Plugin?.Client?.Open());
            ConfigureCommand = new RelayCommand<StoreCard>(a =>
            {
                // An account that was just connected shouldn't have to wait for the next check.
                if (a?.Plugin != null && main.OpenPluginSettings(a.Plugin.Id))
                {
                    main.UpdateLibraryCommand.Execute(a.Plugin);
                }
            });
            UpdateLibraryCommand = new RelayCommand<StoreCard>(a =>
            {
                if (a?.Plugin != null)
                {
                    main.UpdateLibraryCommand.Execute(a.Plugin);
                }
            });
            EnableCommand = new RelayCommand<StoreCard>(Enable);
            MoveUpCommand = new RelayCommand<StorePriorityItem>(a => Move(a, -1));
            MoveDownCommand = new RelayCommand<StorePriorityItem>(a => Move(a, 1));
            UpdateAllCommand = new RelayCommand<object>(_ => main.UpdateGamesCommand.Execute(null));
            OpenAddonsCommand = new RelayCommand<object>(_ => main.OpenAddonsCommand.Execute(null));
            AddEmulatorsCommand = new RelayCommand<object>(_ => AddEmulators());
            AddEmulatedGamesCommand = new RelayCommand<object>(_ =>
            {
                main.AddEmulatedGamesCommand.Execute(null);
                Refresh();
            });
            ConfigureEmulatorsCommand = new RelayCommand<object>(_ =>
            {
                main.OpenEmulatorsCommand.Execute(null);
                Refresh();
            });
            ShowEmulatorGamesCommand = new RelayCommand<EmulatorCard>(a =>
            {
                main.StoreFilter.ShowEmulator(a?.Emulator?.Id);
                main.ShowLibraryList();
            });
            ConnectAchievementsCommand = new RelayCommand<object>(_ => main.OpenPluginSettings(AtrioInfo.AchievementsPluginId));
            main.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(main.GameAdditionAllowed))
                {
                    OnPropertyChanged(nameof(LastLibraryCheckText));
                }
            };
        }

        private void AddEmulators()
        {
            var model = new Playnite.DesktopApp.ViewModels.EmulatorImportViewModel(
                main.Database,
                new Playnite.DesktopApp.Windows.EmulatorImportWindowFactory(),
                main.Dialogs,
                main.Resources);
            if (model.OpenView() != true || !model.SelectedEmulators.HasItems())
            {
                return;
            }

            foreach (var scanned in model.SelectedEmulators.Where(a => a.Profiles.Any(b => b.Import)))
            {
                var known = main.Database.Emulators.Any(a => a.BuiltInConfigId == scanned.Id && Paths.AreEqual(a.InstallDir, scanned.InstallDir));
                if (!known)
                {
                    main.Database.Emulators.Add(EmulatorStores.CreateEmulator(scanned));
                }
            }

            Refresh();
        }

        private List<EmulatorCard> GetEmulators()
        {
            var counts = StoreFilterViewModel.GetEmulatorCounts(main.Database);
            var culture = Localization.ApplicationLanguageCultureInfo;
            return main.Database.Emulators.OrderBy(a => a.Name).Select(a =>
            {
                counts.TryGetValue(a, out var games);
                return new EmulatorCard
                {
                    Emulator = a,
                    Name = a.Name,
                    Icon = EmulatorStores.GetIcon(a.Name),
                    GamesText = games.ToString("N0", culture),
                    FolderText = a.InstallDir,
                    CardBrush = EmulatorStores.GetCardBrush(a.Name)
                };
            }).ToList();
        }

        private void Enable(StoreCard card)
        {
            if (card?.AddonId == null)
            {
                return;
            }

            if (card.NeedsDownload)
            {
                main.App.InstallOnlineAddon(card.AddonId);
                return;
            }

            main.AppSettings.DisabledPlugins.Remove(card.AddonId);
            main.AppSettings.SaveSettings();
            main.App.Restart(new CmdLineOptions { SkipLibUpdate = true }, true);
        }

        private void Move(StorePriorityItem item, int direction)
        {
            var index = Priority.IndexOf(item);
            var target = index + direction;
            if (index < 0 || target < 0 || target >= Priority.Count)
            {
                return;
            }

            Priority.Move(index, target);
            var unifier = GameUnifier.Current;
            unifier.Settings.StorePriority = Priority.Select(a => a.PluginId).ToList();
            unifier.Settings.Save();
            unifier.RebuildAndNotify();
        }

        private void UpdateSummary()
        {
            var unifier = GameUnifier.Current;
            UnifySummary = string.Format(
                ResourceProvider.GetString("LOCAtrioUnifySummary"),
                unifier.GetAllGroups().Count().ToString("N0", Localization.ApplicationLanguageCultureInfo),
                unifier.CollapsedCopiesCount.ToString("N0", Localization.ApplicationLanguageCultureInfo));
        }

        /// <summary>
        /// The page is on screen: what it had is there at once, and what changed meanwhile, in the library or
        /// outside Atrio, takes its place when it has been read.
        /// </summary>
        public void Open()
        {
            if (main.Database?.Games == null || !gate.Open())
            {
                return;
            }

            Watch(true);
            AskClients();
            NotifySettings();
            Build();
        }

        public void Close()
        {
            gate.Hide();
            Watch(false);
        }

        /// <summary>Something done from the page changed what it shows.</summary>
        public void Refresh()
        {
            gate.Invalidate();
            NotifySettings();
        }

        private void NotifySettings()
        {
            // Changed in the settings, not here: the switches read them again.
            OnPropertyChanged(nameof(UnifyDuplicates));
            OnPropertyChanged(nameof(AskStoreOnStart));
            OnPropertyChanged(nameof(DirectInstall));
            OnPropertyChanged(nameof(DetectOpenGames));
            OnPropertyChanged(nameof(AcceptStoreTerms));
            OnPropertyChanged(nameof(LibraryCheckFrequency));
            OnPropertyChanged(nameof(LastLibraryCheckText));
        }

        private void Watch(bool on)
        {
            gate.Outdated -= Gate_Outdated;
            var database = main.Database;
            if (database?.Games == null)
            {
                return;
            }

            database.Games.ItemCollectionChanged -= Games_Changed;
            database.Games.ItemUpdated -= Games_Updated;
            database.Emulators.ItemCollectionChanged -= Emulators_Changed;
            database.Emulators.ItemUpdated -= Emulators_Updated;
            if (on)
            {
                gate.Outdated += Gate_Outdated;
                database.Games.ItemCollectionChanged += Games_Changed;
                database.Games.ItemUpdated += Games_Updated;
                database.Emulators.ItemCollectionChanged += Emulators_Changed;
                database.Emulators.ItemUpdated += Emulators_Updated;
            }
        }

        private void Games_Changed(object sender, ItemCollectionChangedEventArgs<Game> e) => gate.Invalidate();

        private void Games_Updated(object sender, ItemUpdatedEventArgs<Game> e) => gate.Invalidate();

        private void Emulators_Changed(object sender, ItemCollectionChangedEventArgs<Emulator> e) => gate.Invalidate();

        private void Emulators_Updated(object sender, ItemUpdatedEventArgs<Emulator> e) => gate.Invalidate();

        private void Gate_Outdated(object sender, EventArgs e)
        {
            dispatcher.BeginInvoke(new Action(Build), DispatcherPriority.Background);
        }

        private async void Build()
        {
            try
            {
                await gate.RefreshAsync(() => Localization.CurrentLanguage, Read, Show);
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Error(e, "Failed to read the page of the stores.");
            }
        }

        private void AskClients()
        {
            var plugins = main.Extensions.LibraryPlugins.ToList();
            asked = Task.Run(() => Task.WhenAll(plugins.Select(plugin => clients.Ask(
                plugin.Id,
                () => StoresPage.AskClient(plugin),
                () => dispatcher.BeginInvoke(new Action(ShowClients))))));
        }

        private async Task<Reading> Read()
        {
            var database = main.Database;
            var first = Stores.Count == 0;
            var reading = await Task.Run(() =>
            {
                var games = database.Games.ToList();
                var result = new Reading
                {
                    Emulated = StoresPage.CountEmulated(games),
                    Emulators = database.Emulators.ToList(),
                    Addons = ExtensionFactory.GetInstalledManifests().ToList(),
                    RetroAchievementsUser = AchievementsAccounts.GetRetroAchievementsUser()
                };
                StoresPage.CountGames(games, result.Games, result.Installed);
                return result;
            });

            // The first cards wait a moment for the programs of the stores, never for a slow one.
            if (first)
            {
                await Task.WhenAny(asked, Task.Delay(300));
            }

            return reading;
        }

        private void Show(Reading reading)
        {
            var unifier = GameUnifier.Current;
            var plugins = main.Extensions.LibraryPlugins.OrderBy(a => unifier.GetStoreRank(a.Id, a.Name)).ThenBy(a => a.Name).ToList();
            var disabled = main.AppSettings.DisabledPlugins;
            var games = plugins.Select(a =>
            {
                reading.Games.TryGetValue(a.Id, out var count);
                reading.Installed.TryGetValue(a.Id, out var installed);
                return $"{a.Id} {count} {installed}";
            });
            var addons = reading.Addons.Select(a => $"{a.Id} {a.Name} {a.Version} {disabled?.Contains(a.Id)}");
            var emulators = reading.Emulators.Select(a =>
            {
                reading.Emulated.TryGetValue(a.Id, out var count);
                return $"{a.Id} {a.Name} {a.InstallDir} {count}";
            });
            var from = string.Join("|", games.Concat(addons).Concat(emulators)) + "|" + Localization.CurrentLanguage;
            if (from != made)
            {
                var cards = StoresPage.BuildCards(plugins, reading.Games, reading.Installed,
                    a => clients.TryGet(a.Id, out var state) ? state : StoreClientState.Unknown);
                PageRefreshGate.Merge(Stores, cards, (a, b) => a.SameAs(b));

                var hadDisabled = HasDisabledStores;
                PageRefreshGate.Merge(DisabledStores, StoresPage.BuildDisabled(reading.Addons, disabled), (a, b) => a.SameAs(b));
                if (hadDisabled != HasDisabledStores)
                {
                    OnPropertyChanged(nameof(HasDisabledStores));
                }

                var hadEmulators = HasEmulators;
                PageRefreshGate.Merge(Emulators, StoresPage.BuildEmulators(reading.Emulators, reading.Emulated), (a, b) => a.SameAs(b));
                if (hadEmulators != HasEmulators)
                {
                    OnPropertyChanged(nameof(HasEmulators));
                }

                PageRefreshGate.Merge(Priority, StoresPage.BuildPriority(plugins), (a, b) => a.SameAs(b));
                made = from;
            }

            ShowClients();
            var account = reading.RetroAchievementsUser.IsNullOrEmpty() ?
                ResourceProvider.GetString("LOCAtrioRaNotConnected") :
                string.Format(ResourceProvider.GetString("LOCAtrioRaConnected"), reading.RetroAchievementsUser);
            if (RetroAchievementsText != account)
            {
                RetroAchievementsText = account;
            }

            UpdateSummary();
        }

        /// <summary>Puts on the cards what is now known of the program of each store.</summary>
        private void ShowClients()
        {
            if (!gate.IsShown)
            {
                return;
            }

            for (var i = 0; i < Stores.Count; i++)
            {
                if (clients.TryGet(Stores[i].Plugin.Id, out var state) && Stores[i].Client != state)
                {
                    Stores[i] = StoresPage.WithClient(Stores[i], state);
                }
            }
        }
    }
}
