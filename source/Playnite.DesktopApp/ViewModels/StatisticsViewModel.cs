using Playnite.Atrio;
using Playnite.Database;
using Playnite.Plugins;
using Playnite.SDK;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Playnite.DesktopApp.ViewModels
{
    public class StatisticsViewModel : ObservableObject
    {
        private static StatisticsViewModel designIntance;
        public static StatisticsViewModel DesignIntance
        {
            get
            {
                if (designIntance == null)
                {
                    designIntance = new StatisticsViewModel
                    {
                        GlobalStats = new GameStats
                        {
                            TotalCount = 33,
                            Favorite = new BaseStatInfo("", 1, 33),
                            Hidden = new BaseStatInfo("", 5, 33),
                            Installed = new BaseStatInfo("", 6, 33),
                            NotInstalled = new BaseStatInfo("", 20, 33),
                            TopPlayed = new List<BaseStatInfo>
                            {
                                new BaseStatInfo("Unreal Tournament", 2665165),
                            }
                        }
                    };
                }

                return designIntance;
            }
        }

        public class FilterSection
        {
            public GameField Field { get; }
            public string Name { get; }

            public FilterSection(GameField field, string name)
            {
                Field = field;
                Name = ResourceProvider.GetString(name);
            }

            public override string ToString()
            {
                return Name;
            }
        }

        public class FilterObject : ObservableObject
        {
            public string DisplayName { get; }
            public object Value { get; }

            public string Name
            {
                get => DisplayName.IsNullOrEmpty() ? Value.ToString() : DisplayName;
            }

            public FilterObject(object value, string displayName)
            {
                Value = value;
                DisplayName = displayName;
            }

            public FilterObject(object value)
            {
                Value = value;
            }
        }

        public class BaseStatInfo
        {
            public string Name { get; set; }
            public ulong Value { get; set; }
            public int Percentage { get; set; }
            public Game Game { get; set; }

            public BaseStatInfo(string name, ulong value)
            {
                Name = name;
                Value = value;
            }

            public BaseStatInfo(string name, ulong value, ulong total) : this(name, value)
            {
                if (total > 0 && value <= total)
                {
                    Percentage = Convert.ToInt32(((double)value / (double)total) * 100);
                }
            }
        }

        public List<FilterSection> Filters { get; } = new List<FilterSection>
        {
            new FilterSection(GameField.None, LOC.None),
            new FilterSection(GameField.PluginId, LOC.GameProviderTitle),
            new FilterSection(GameField.Genres, LOC.GenresLabel),
            new FilterSection(GameField.Features, LOC.FeaturesLabel),
            new FilterSection(GameField.Tags, LOC.TagsLabel),
            new FilterSection(GameField.Platforms, LOC.PlatformsTitle),
            new FilterSection(GameField.Developers, LOC.DevelopersLabel),
            new FilterSection(GameField.Publishers, LOC.PublishersLabel),
            new FilterSection(GameField.Categories, LOC.CategoriesLabel),
            new FilterSection(GameField.ReleaseYear, LOC.GameReleaseYearTitle),
            new FilterSection(GameField.Series, LOC.SeriesLabel),
            new FilterSection(GameField.AgeRatings, LOC.AgeRatingsLabel),
            new FilterSection(GameField.Regions, LOC.RegionsLabel),
            new FilterSection(GameField.Source, LOC.SourcesLabel),
            new FilterSection(GameField.CompletionStatus, LOC.CompletionStatus),
            new FilterSection(GameField.InstallationStatus, LOC.GameInstallationStatus),
        };

        private FilterSection selectedFilter;
        public FilterSection SelectedFilter
        {
            get => selectedFilter;
            set
            {
                selectedFilter = value;
                selectedFilterObject = null;
                LoadFilterObjects();
                OnPropertyChanged();
                ReloadFilteredData();
            }
        }

        private List<FilterObject> filterObjects;
        public List<FilterObject> FilterObjects
        {
            get => filterObjects;
            set
            {
                filterObjects = value;
                OnPropertyChanged();
            }
        }
        private FilterObject selectedFilterObject;
        public FilterObject SelectedFilterObject
        {
            get => selectedFilterObject;
            set
            {
                selectedFilterObject = value;
                OnPropertyChanged();
                ReloadFilteredData();
            }
        }

        public class GameStats
        {
            public List<BaseStatInfo> TopPlayed { get; set; }
            public List<BaseStatInfo> CompletionStates { get; set; }
            public List<BaseStatInfo> GameProvider { get; set; }

            public ulong TotalCount { get; set; }
            public BaseStatInfo Installed { get; set; }
            public BaseStatInfo NotInstalled { get; set; }
            public BaseStatInfo Hidden { get; set; }
            public BaseStatInfo Favorite { get; set; }
            public ulong TotalPlayTime { get; set; }
            public ulong AvaragePlayTime { get; set; }
            public ulong TotalInstallSize { get; set; }
        }

        private IGameDatabaseMain database;
        private ExtensionFactory extensions;
        private PlayniteSettings settings;
        private readonly PageRefreshGate gate = new PageRefreshGate();
        private DispatcherTimer refreshTimer;

        private GameStats globalStats;
        public GameStats GlobalStats
        {
            get => globalStats;
            set
            {
                globalStats = value;
                OnPropertyChanged();
            }
        }

        private GameStats filteredStats;
        public GameStats FilteredStats
        {
            get => filteredStats;
            set
            {
                filteredStats = value;
                OnPropertyChanged();
            }
        }

        private bool includeHidden;
        public bool IncludeHidden
        {
            get => includeHidden;
            set
            {
                includeHidden = value;
                OnPropertyChanged();
                Calculate();
            }
        }

        public RelayCommand<Game> NavigateToGameCommand { get; }

        public RelayCommand<object> NavigateBackCommand { get; }

        public StatisticsViewModel()
        {
        }

        public StatisticsViewModel(
            IGameDatabaseMain database,
            ExtensionFactory extensions,
            PlayniteSettings settings,
            Action switchToLibraryViewAction,
            Action<Game> gameSelectionAction)
        {
            this.database = database;
            this.extensions = extensions;
            this.settings = settings;
            SelectedFilter = Filters[0];

            // A sync adds games one by one: a page on screen waits for them to stop arriving.
            refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            refreshTimer.Tick += (_, __) =>
            {
                refreshTimer.Stop();
                Calculate();
            };
            gate.Outdated += (_, __) => refreshTimer.Dispatcher.BeginInvoke(new Action(() =>
            {
                refreshTimer.Stop();
                refreshTimer.Start();
            }));

            NavigateBackCommand = new RelayCommand<object>((a) =>
            {
                switchToLibraryViewAction();
            });

            NavigateToGameCommand = new RelayCommand<Game>((a) =>
            {
                gameSelectionAction(a);
            });

            // Hidden, the page only notes what changes: the work happens when it opens again.
            if (database?.Games != null)
            {
                database.Games.ItemCollectionChanged += (_, __) => gate.Invalidate();
                database.Games.ItemUpdated += (_, __) => gate.Invalidate();
            }

            if (database?.CompletionStatuses != null)
            {
                database.CompletionStatuses.ItemCollectionChanged += (_, __) => gate.Invalidate();
                database.CompletionStatuses.ItemUpdated += (_, __) => gate.Invalidate();
            }
        }

        /// <summary>The page is on screen.</summary>
        public void Show()
        {
            gate.Show();
            Calculate();
        }

        public void Hide()
        {
            gate.Hide();
            refreshTimer?.Stop();
        }

        /// <summary>What the numbers depend on that no event reports: the day, the language, the theme and the choices of the page.</summary>
        private string GetState()
        {
            var filter = SelectedFilterObject?.Value;
            var filterId = filter is DatabaseObject databaseObject ? databaseObject.Id.ToString() :
                filter is LibraryPlugin plugin ? plugin.Id.ToString() :
                filter?.ToString();
            return string.Join("|", IncludeHidden, SelectedFilter?.Field, filterId,
                DateTime.Today.ToString("yyyy-MM-dd"),
                Localization.ApplicationLanguageCultureInfo?.Name,
                settings?.Theme);
        }

        public void Calculate()
        {
            _ = CalculateAsync();
        }

        private static bool SameStat(BaseStatInfo a, BaseStatInfo b)
        {
            return a?.Value == b?.Value && a?.Percentage == b?.Percentage && a?.Name == b?.Name && a?.Game?.Id == b?.Game?.Id;
        }

        private static bool SameList(List<BaseStatInfo> current, List<BaseStatInfo> built)
        {
            return current != null && built != null && current.Count == built.Count &&
                current.Zip(built, SameStat).All(a => a);
        }

        /// <summary>
        /// The numbers to show: the ones on screen if nothing differs, or else the new ones, with the lists
        /// that stayed equal carried over so that the page doesn't make their rows again.
        /// </summary>
        private static GameStats Keep(GameStats current, GameStats built)
        {
            if (current == null)
            {
                return built;
            }

            var topPlayed = SameList(current.TopPlayed, built.TopPlayed);
            var completion = SameList(current.CompletionStates, built.CompletionStates);
            var providers = SameList(current.GameProvider, built.GameProvider);
            if (topPlayed && completion && providers &&
                current.TotalCount == built.TotalCount &&
                current.TotalPlayTime == built.TotalPlayTime &&
                current.AvaragePlayTime == built.AvaragePlayTime &&
                current.TotalInstallSize == built.TotalInstallSize &&
                SameStat(current.Installed, built.Installed) &&
                SameStat(current.NotInstalled, built.NotInstalled) &&
                SameStat(current.Hidden, built.Hidden) &&
                SameStat(current.Favorite, built.Favorite))
            {
                return current;
            }

            built.TopPlayed = topPlayed ? current.TopPlayed : built.TopPlayed;
            built.CompletionStates = completion ? current.CompletionStates : built.CompletionStates;
            built.GameProvider = providers ? current.GameProvider : built.GameProvider;
            return built;
        }

        private async Task CalculateAsync()
        {
            if (database == null || !database.IsOpen)
            {
                return;
            }

            // The library is read inside the build, on this thread, so a rebuild after a change that
            // landed while counting reads it again; the counting runs on another thread, with the old
            // numbers still on screen.
            try
            {
                await gate.RefreshAsync(GetState, () =>
                {
                    var games = database.Games.ToList();
                    var pluginNames = new Dictionary<Guid, string>();
                    foreach (var plugin in extensions.LibraryPlugins.ToList())
                    {
                        pluginNames[plugin.Id] = plugin.Name;
                    }

                    var fake = new FakePlayniteLibraryPlugin();
                    pluginNames[fake.Id] = fake.Name;
                    var completionNames = new Dictionary<Guid, string>();
                    foreach (var status in database.CompletionStatuses)
                    {
                        completionNames[status.Id] = status.Name;
                    }

                    var hidden = IncludeHidden;
                    var filterField = SelectedFilter?.Field ?? GameField.None;
                    var filterValue = SelectedFilterObject?.Value;
                    return Task.Run(() => Tuple.Create(
                        FillData(games, false, hidden, filterField, filterValue, pluginNames, completionNames),
                        FillData(games, true, hidden, filterField, filterValue, pluginNames, completionNames)));
                }, result =>
                {
                    var totals = Keep(GlobalStats, result.Item1);
                    if (totals != GlobalStats)
                    {
                        GlobalStats = totals;
                    }

                    var filtered = Keep(FilteredStats, result.Item2);
                    if (filtered != FilteredStats)
                    {
                        FilteredStats = filtered;
                    }
                });
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                LogManager.GetLogger().Error(e, "Failed to put together the statistics.");
            }
        }

        private void LoadFilterObjects()
        {
            switch (SelectedFilter.Field)
            {
                case GameField.None:
                    FilterObjects = new List<FilterObject>();
                    break;
                case GameField.PluginId:
                    var libs = extensions.LibraryPlugins.ToList();
                    libs.Add(new FakePlayniteLibraryPlugin());
                    FilterObjects = new List<FilterObject>(libs.Select(a => new FilterObject(a, a.Name)));
                    break;
                case GameField.Genres:
                    FilterObjects = new List<FilterObject>(database.UsedGenres.Select(a => database.Genres[a]).OrderBy(a => a.Name).Select(a => new FilterObject(a)));
                    break;
                case GameField.Features:
                    FilterObjects = new List<FilterObject>(database.UsedFeastures.Select(a => database.Features[a]).OrderBy(a => a.Name).Select(a => new FilterObject(a)));
                    break;
                case GameField.Tags:
                    FilterObjects = new List<FilterObject>(database.UsedTags.Select(a => database.Tags[a]).OrderBy(a => a.Name).Select(a => new FilterObject(a)));
                    break;
                case GameField.Platforms:
                    FilterObjects = new List<FilterObject>(database.UsedPlatforms.Select(a => database.Platforms[a]).OrderBy(a => a.Name).Select(a => new FilterObject(a)));
                    break;
                case GameField.Developers:
                    FilterObjects = new List<FilterObject>(database.UsedDevelopers.Select(a => database.Companies[a]).OrderBy(a => a.Name).Select(a => new FilterObject(a)));
                    break;
                case GameField.Publishers:
                    FilterObjects = new List<FilterObject>(database.UsedPublishers.Select(a => database.Companies[a]).OrderBy(a => a.Name).Select(a => new FilterObject(a)));
                    break;
                case GameField.Categories:
                    FilterObjects = new List<FilterObject>(database.UsedCategories.Select(a => database.Categories[a]).OrderBy(a => a.Name).Select(a => new FilterObject(a)));
                    break;
                case GameField.ReleaseYear:
                    var years = database.Games.Where(a => a.ReleaseYear != null).Select(a => a.ReleaseYear).Distinct().OrderBy(a => a.Value);
                    FilterObjects = new List<FilterObject>(years.Select(a => new FilterObject(a)));
                    break;
                case GameField.Series:
                    FilterObjects = new List<FilterObject>(database.UsedSeries.Select(a => database.Series[a]).OrderBy(a => a.Name).Select(a => new FilterObject(a)));
                    break;
                case GameField.AgeRatings:
                    FilterObjects = new List<FilterObject>(database.UsedAgeRatings.Select(a => database.AgeRatings[a]).OrderBy(a => a.Name).Select(a => new FilterObject(a)));
                    break;
                case GameField.Regions:
                    FilterObjects = new List<FilterObject>(database.UsedRegions.Select(a => database.Regions[a]).OrderBy(a => a.Name).Select(a => new FilterObject(a)));
                    break;
                case GameField.Source:
                    FilterObjects = new List<FilterObject>(database.UsedSources.Select(a => database.Sources[a]).OrderBy(a => a.Name).Select(a => new FilterObject(a)));
                    break;
                case GameField.CompletionStatus:
                    FilterObjects = new List<FilterObject>(database.UsedCompletionStatuses.Select(a => database.CompletionStatuses[a]).OrderBy(a => a.Name).Select(a => new FilterObject(a)));
                    break;
                case GameField.InstallationStatus:
                    FilterObjects = new List<FilterObject>
                    {
                        new FilterObject(true, LOC.GameIsGameInstalledTitle.GetLocalized()),
                        new FilterObject(false, LOC.GameIsUnInstalledTitle.GetLocalized()),
                    };
                    break;
                default:
                    if (PlayniteEnvironment.ThrowAllErrors)
                    {
                        throw new NotImplementedException($"LoadFilterObjects {SelectedFilter.Field}");
                    }
                    break;
            }
        }

        private GameStats FillData(List<Game> games, bool filtered, bool includeHidden, GameField filterField, object filterValue,
            Dictionary<Guid, string> pluginNames, Dictionary<Guid, string> completionNames)
        {
            ulong totalGames = 0;
            ulong totalGamesWithPlayTime = 0;
            ulong installed = 0;
            ulong notinstalled = 0;
            ulong hidden = 0;
            ulong favorite = 0;
            ulong totalPlaytime = 0;
            ulong totalInstallSize = 0;

            var gameProviderStats = new Dictionary<Guid, ulong>();
            foreach (var id in pluginNames.Keys)
            {
                gameProviderStats.Add(id, 0);
            }

            var compStats = new Dictionary<Guid, ulong>();
            foreach (var game in games)
            {
                if (game.Hidden && !includeHidden)
                {
                    continue;
                }

                if (filtered && !PassesFilter(game, filterField, filterValue))
                {
                    continue;
                }

                totalGames++;
                if (game.Playtime > 0)
                {
                    totalGamesWithPlayTime++;
                    totalPlaytime += game.Playtime;
                }

                if (game.IsInstalled && game?.InstallSize > 0)
                {
                    totalInstallSize += game.InstallSize.Value;
                }

                if (game.IsInstalled)
                {
                    installed++;
                }

                if (!game.IsInstalled)
                {
                    notinstalled++;
                }

                if (game.Hidden)
                {
                    hidden++;
                }

                if (game.Favorite)
                {
                    favorite++;
                }

                if (gameProviderStats.ContainsKey(game.PluginId))
                {
                    gameProviderStats[game.PluginId] += 1;
                }

                if (completionNames.ContainsKey(game.CompletionStatusId))
                {
                    if (compStats.TryGetValue(game.CompletionStatusId, out var currentCount))
                    {
                        compStats[game.CompletionStatusId] = currentCount + 1;
                    }
                    else
                    {
                        compStats.Add(game.CompletionStatusId, 1);
                    }
                }
            }

            return new GameStats
            {
                CompletionStates = compStats.
                    OrderByDescending(a => a.Value).
                    Select(a => new BaseStatInfo(completionNames[a.Key], a.Value, totalGames)).
                    ToList(),
                GameProvider = gameProviderStats.
                OrderByDescending(a => a.Value).
                    Select(a => new BaseStatInfo(pluginNames[a.Key], a.Value, totalGames)).
                    ToList(),
                Favorite = new BaseStatInfo("", favorite, totalGames),
                Hidden = new BaseStatInfo("", hidden, totalGames),
                Installed = new BaseStatInfo("", installed, totalGames),
                NotInstalled = new BaseStatInfo("", notinstalled, totalGames),
                TotalCount = totalGames,
                TotalPlayTime = totalPlaytime,
                AvaragePlayTime = totalGamesWithPlayTime > 0 ? totalPlaytime / totalGamesWithPlayTime : 0,
                TopPlayed = games.
                    Where(a => !filtered || PassesFilter(a, filterField, filterValue)).
                    Where(a => !a.Hidden || (a.Hidden && includeHidden)).
                    OrderByDescending(a => a.Playtime).
                    Take(50).
                    Select(a => new BaseStatInfo(a.Name, a.Playtime, totalPlaytime) { Game = a }).ToList(),
                TotalInstallSize = totalInstallSize
            };
        }

        private bool PassesFilter(Game game, GameField filterField, object filterValue)
        {
            if (filterValue == null)
            {
                return true;
            }

            switch (filterField)
            {
                case GameField.None:
                    break;
                case GameField.PluginId:
                    return game.PluginId == ((LibraryPlugin)filterValue).Id;
                case GameField.Genres:
                    return game.GenreIds?.Contains(((DatabaseObject)filterValue).Id) == true;
                case GameField.Features:
                    return game.FeatureIds?.Contains(((DatabaseObject)filterValue).Id) == true;
                case GameField.Tags:
                    return game.TagIds?.Contains(((DatabaseObject)filterValue).Id) == true;
                case GameField.Platforms:
                    return game.PlatformIds?.Contains(((DatabaseObject)filterValue).Id) == true;
                case GameField.Developers:
                    return game.DeveloperIds?.Contains(((DatabaseObject)filterValue).Id) == true;
                case GameField.Publishers:
                    return game.PublisherIds?.Contains(((DatabaseObject)filterValue).Id) == true;
                case GameField.Categories:
                    return game.CategoryIds?.Contains(((DatabaseObject)filterValue).Id) == true;
                case GameField.ReleaseYear:
                    return game.ReleaseDate?.Year == (int?)filterValue;
                case GameField.Series:
                    return game.SeriesIds?.Contains(((DatabaseObject)filterValue).Id) == true;
                case GameField.AgeRatings:
                    return game.AgeRatingIds?.Contains(((DatabaseObject)filterValue).Id) == true;
                case GameField.Regions:
                    return game.RegionIds?.Contains(((DatabaseObject)filterValue).Id) == true;
                case GameField.Source:
                    return game.SourceId == ((DatabaseObject)filterValue).Id;
                case GameField.CompletionStatus:
                    return game.CompletionStatusId == ((DatabaseObject)filterValue).Id;
                case GameField.InstallationStatus:
                    return filterValue is true && game.IsInstalled ||
                        filterValue is false && !game.IsInstalled;
                default:
                    if (PlayniteEnvironment.ThrowAllErrors)
                    {
                        throw new NotImplementedException($"PassesFilter {filterField}");
                    }
                    break;
            }

            return true;
        }

        private void ReloadFilteredData()
        {
            _ = CalculateAsync();
        }
    }
}
