using Playnite.Atrio;
using Playnite.Commands;
using Playnite.Common;
using Playnite.Converters;
using Playnite.SDK;
using Playnite.SDK.Models;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;

namespace Playnite.DesktopApp.ViewModels
{
    public class HomeCard
    {
        public GamesCollectionViewEntry Game { get; set; }

        /// <summary>Shown above the first card of each period, like the shelves of a library.</summary>
        public string GroupLabel { get; set; }
        public bool IsWide { get; set; }
        public bool IsNew { get; set; }
        public string Caption { get; set; }
        public string RecentText { get; set; }
        public string TotalText { get; set; }

        /// <summary>A short note at the foot of the cover, like how many achievements are left.</summary>
        public string BadgeText { get; set; }
    }

    public class HomeNewsCard
    {
        public string GroupLabel { get; set; }
        public string Title { get; set; }
        public string GameName { get; set; }
        public string ImageUrl { get; set; }
        public string Url { get; set; }
    }

    /// <summary>One day of the week in the summary: a column as tall as the time played.</summary>
    public class WeekDayBar
    {
        public string Label { get; set; }
        public double BarHeight { get; set; }
        public bool IsToday { get; set; }
        public bool IsFuture { get; set; }
        public string ToolTip { get; set; }
    }

    /// <summary>One of the games played most this week, with a bar as long as its share.</summary>
    public class WeekGameBar
    {
        public GamesCollectionViewEntry Game { get; set; }
        public string TimeText { get; set; }
        public GridLength BarLength { get; set; }
        public GridLength RestLength { get; set; }
    }

    /// <summary>The week in numbers at the top of the start page.</summary>
    public class WeekCard : ObservableObject
    {
        public const double PlotHeight = 96;
        public const int MaxGames = 5;

        public DateTime WeekStart { get; set; }
        public string RangeText { get; set; }
        public string TotalText { get; set; }
        public string CompareText { get; set; }
        public string GamesValue { get; set; }
        public string GamesLabel { get; set; }
        public List<WeekDayBar> Days { get; set; }
        public List<WeekGameBar> Games { get; set; }

        /// <summary>Every game that counts this week, all its copies, to look for its achievements.</summary>
        public List<Guid> GameIds { get; set; } = new List<Guid>();

        private string achievementsValue;
        public string AchievementsValue
        {
            get => achievementsValue;
            set => SetValue(ref achievementsValue, value);
        }

        private string achievementsLabel;
        public string AchievementsLabel
        {
            get => achievementsLabel;
            set => SetValue(ref achievementsLabel, value);
        }
    }

    public class HomeShelf : ObservableObject
    {
        // The setters only notify what differs: a shelf that stays is brought up to date without being remade.
        private string title;
        public string Title
        {
            get => title;
            set
            {
                if (title != value)
                {
                    title = value;
                    OnPropertyChanged();
                }
            }
        }

        private string subtitle;
        public string Subtitle
        {
            get => subtitle;
            set
            {
                if (subtitle != value)
                {
                    subtitle = value;
                    OnPropertyChanged();
                }
            }
        }

        public ObservableCollection<HomeCard> Cards { get; set; }

        /// <summary>Null for the shelves that aren't a collection.</summary>
        public GameCollection Collection { get; set; }
        public bool HasCollection => Collection != null;

        /// <summary>The shelf of the almost finished games, which comes and changes apart from the others.</summary>
        public bool IsAlmostDone { get; set; }
    }

    public partial class HomeViewModel : ObservableObject
    {
        private const int ShelfSize = 24;
        private const int AllGamesPreview = 42;
        private const int NewsGames = 8;
        private const int NewsSize = 10;
        private static readonly TimeSpan newGameAge = TimeSpan.FromDays(14);
        private static readonly PlayTimeToStringConverter playtimeConverter = new PlayTimeToStringConverter();

        private readonly DesktopAppViewModel main;
        private readonly DispatcherTimer refreshTimer;
        private readonly PageRefreshGate gate = new PageRefreshGate();
        private CancellationTokenSource newsToken;
        private bool librarySubscribed;

        // What the page was last built from; the other two come from it and are made again only when it changes.
        private List<GamesCollectionViewEntry> entries = new List<GamesCollectionViewEntry>();
        private List<GamesCollectionViewEntry> played = new List<GamesCollectionViewEntry>();
        private bool loaded;
        private string ambientSource;

        private bool isEmpty;
        public bool IsEmpty
        {
            get => isEmpty;
            set => SetValue(ref isEmpty, value);
        }

        /// <summary>The game that gives its colors to the window while this page is showing.</summary>
        public GamesCollectionViewEntry AmbientGame { get; private set; }

        private readonly ObservableCollection<HomeNewsCard> news = new ObservableCollection<HomeNewsCard>();
        public IList<HomeNewsCard> News => news;

        private readonly ObservableCollection<HomeShelf> shelves = new ObservableCollection<HomeShelf>();
        public IList<HomeShelf> Shelves => shelves;

        /// <summary>Null while nothing was played this week.</summary>
        private WeekCard week;
        public WeekCard Week
        {
            get => week;
            set => SetValue(ref week, value);
        }

        private readonly ObservableCollection<GamesCollectionViewEntry> allGames = new ObservableCollection<GamesCollectionViewEntry>();
        public IList<GamesCollectionViewEntry> AllGames => allGames;

        private string allGamesTitle;
        public string AllGamesTitle
        {
            get => allGamesTitle;
            set => SetValue(ref allGamesTitle, value);
        }

        private int allGamesSort;
        public int AllGamesSort
        {
            get => allGamesSort;
            set
            {
                SetValue(ref allGamesSort, value);
                UpdateAllGames();
            }
        }

        public RelayCommand<GamesCollectionViewEntry> OpenGameCommand { get; }
        public RelayCommand<GamesCollectionViewEntry> StartGameCommand { get; }
        public RelayCommand<HomeNewsCard> OpenNewsCommand { get; }
        public RelayCommand<object> OpenStoresCommand { get; }
        public RelayCommand<HomeShelf> OpenShelfCommand { get; }

        public HomeViewModel(DesktopAppViewModel main)
        {
            this.main = main;
            OpenGameCommand = new RelayCommand<GamesCollectionViewEntry>(OpenGame);
            StartGameCommand = new RelayCommand<GamesCollectionViewEntry>(a =>
            {
                if (a != null)
                {
                    main.StartGame(a.Game, true);
                }
            });
            OpenNewsCommand = new RelayCommand<HomeNewsCard>(a =>
            {
                if (a?.Url.IsNullOrEmpty() == false)
                {
                    GlobalCommands.NavigateUrl(a.Url);
                }
            });
            OpenStoresCommand = new RelayCommand<object>(_ => main.SwitchToStoresView());
            OpenShelfCommand = new RelayCommand<HomeShelf>(a => main.CollectionsModel.Open(a?.Collection));

            // A sync adds games one by one: the page waits for them to stop arriving.
            refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            refreshTimer.Tick += (_, __) =>
            {
                refreshTimer.Stop();
                if (!main.IsDisposing)
                {
                    Refresh();
                }
            };
            gate.Outdated += (_, __) => RefreshSoon();

            SubscribeLibrary();
        }

        private void RefreshSoon()
        {
            refreshTimer.Dispatcher.BeginInvoke(new Action(() =>
            {
                refreshTimer.Stop();
                refreshTimer.Start();
            }));
        }

        /// <summary>Looks for the achievements of the page again once the add-on has started, without building the page.</summary>
        public void RefreshAfterAddonStarted()
        {
            // While the page is hidden or being built for the first time, the refresh of the visit does this.
            if (!loaded || !gate.IsShown)
            {
                return;
            }

            LoadRareAchievements();
            RefreshAlmostDoneShelf();
            RefreshWeekAchievements();
        }

        // Always noted, only worked on while on screen: a sync that touches a thousand games is one rebuild,
        // and what comes out equal replaces nothing, so nothing blinks.
        private void OnLibraryChanged()
        {
            gate.Invalidate();
        }

        private void Games_ItemCollectionChanged(object sender, ItemCollectionChangedEventArgs<Game> e)
        {
            OnLibraryChanged();
        }

        private void Games_ItemUpdated(object sender, ItemUpdatedEventArgs<Game> e)
        {
            OnLibraryChanged();
        }

        private void PlayHistory_Changed(object sender, EventArgs e)
        {
            OnLibraryChanged();
        }

        private void SubscribeLibrary()
        {
            if (librarySubscribed || main.Database?.Games == null)
            {
                return;
            }

            librarySubscribed = true;
            main.Database.Games.ItemCollectionChanged += Games_ItemCollectionChanged;
            main.Database.Games.ItemUpdated += Games_ItemUpdated;
            main.Database.Categories.ItemCollectionChanged += (_, __) => OnLibraryChanged();
            main.Database.Categories.ItemUpdated += (_, __) => OnLibraryChanged();
            main.Database.FilterPresets.ItemCollectionChanged += (_, __) => OnLibraryChanged();
            main.Database.FilterPresets.ItemUpdated += (_, __) => OnLibraryChanged();
            PlayHistory.Changed += PlayHistory_Changed;
        }

        /// <summary>The day the page was made: past midnight "today" and the week move on, even with nothing played.</summary>
        private DateTime refreshedDay = DateTime.Today;
        private DispatcherTimer dayTimer;

        private void WatchTheDay()
        {
            if (dayTimer == null)
            {
                dayTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(1) };
                dayTimer.Tick += (_, __) =>
                {
                    if (DateTime.Today != refreshedDay && !main.IsDisposing)
                    {
                        gate.Invalidate();
                    }
                };
            }

            dayTimer.Start();
        }

        public void StartWatching()
        {
            SubscribeLibrary();
            gate.Show();
            WatchTheDay();
        }

        public void StopWatching()
        {
            gate.Hide();
            refreshTimer.Stop();
            dayTimer?.Stop();
            newsToken?.Cancel();
        }

        public void OpenGame(GamesCollectionViewEntry entry)
        {
            if (entry != null)
            {
                main.OpenGame(entry.Id);
            }
        }

        private static string GetPlaytime(ulong seconds)
        {
            return playtimeConverter.Convert(seconds, typeof(string), null, null)?.ToString();
        }

        /// <summary>When something happened, in the words of a shelf: today, this week, October, 2024...</summary>
        public static string GetPeriodLabel(DateTime date, DateTime today)
        {
            var days = (today.Date - date.Date).TotalDays;
            if (days <= 0)
            {
                return ResourceProvider.GetString("LOCAtrioPeriodToday");
            }

            if (days == 1)
            {
                return ResourceProvider.GetString("LOCAtrioPeriodYesterday");
            }

            if (days < 7)
            {
                return ResourceProvider.GetString("LOCAtrioPeriodWeek");
            }

            if (date.Year != today.Year)
            {
                return date.Year.ToString(CultureInfo.InvariantCulture);
            }

            if (date.Month == today.Month)
            {
                return ResourceProvider.GetString("LOCAtrioPeriodMonth");
            }

            var culture = Localization.ApplicationLanguageCultureInfo;
            var month = date.ToString("MMMM", culture);
            return culture.TextInfo.ToTitleCase(month);
        }

        private HomeCard CreateRecentCard(GamesCollectionViewEntry entry, string label, bool wide)
        {
            var copies = entry.Copies.Select(a => a.Game).ToList();
            var appId = SteamContent.GetAppId(copies);
            var minutes = appId == null ? null : SteamContent.GetRecentMinutes(appId);
            var total = GameUnifier.Current?.GetGroup(entry.Id)?.TotalPlaytime ?? entry.Playtime;
            return new HomeCard
            {
                Game = entry,
                GroupLabel = label,
                IsWide = wide,
                RecentText = minutes > 0 ?
                    string.Format(ResourceProvider.GetString("LOCAtrioPlaytimeRecent"), GetPlaytime((ulong)minutes.Value * 60)) :
                    null,
                TotalText = total > 0 ?
                    string.Format(ResourceProvider.GetString("LOCAtrioPlaytimeTotal"), GetPlaytime(total)) :
                    null
            };
        }

        private HomeShelf CreateRecentShelf(List<GamesCollectionViewEntry> played)
        {
            var today = DateTime.Today;
            var cards = new List<HomeCard>();
            string lastLabel = null;
            foreach (var entry in played.Take(ShelfSize))
            {
                var label = GetPeriodLabel(entry.LastActivity.Value, today);
                cards.Add(CreateRecentCard(entry, label == lastLabel ? " " : label, cards.Count == 0));
                lastLabel = label;
            }

            return cards.Count == 0 ? null : new HomeShelf
            {
                Title = ResourceProvider.GetString("LOCAtrioHomeRecent"),
                Cards = new ObservableCollection<HomeCard>(cards)
            };
        }

        private HomeShelf CreatePlayNextShelf(List<GamesCollectionViewEntry> source)
        {
            var unplayed = source.Where(a => a.Playtime == 0 && a.LastActivity == null).
                OrderByDescending(a => a.IsInstalled).
                ThenByDescending(a => a.CommunityScore ?? 0).
                ThenByDescending(a => a.Added ?? DateTime.MinValue).
                Take(ShelfSize).
                ToList();
            if (unplayed.Count == 0)
            {
                return null;
            }

            return new HomeShelf
            {
                Title = ResourceProvider.GetString("LOCAtrioHomePlayNext"),
                Subtitle = ResourceProvider.GetString("LOCAtrioHomePlayNextHint"),
                Cards = new ObservableCollection<HomeCard>(unplayed.Select((a, index) => new HomeCard
                {
                    Game = a,
                    GroupLabel = " ",
                    IsWide = index == 0,
                    Caption = index == 0 ? ResourceProvider.GetString(a.IsInstalled ? "LOCAtrioHomeReadyToPlay" : "LOCAtrioHomeInYourLibrary") : null
                }))
            };
        }

        private HomeShelf CreateAddedShelf(List<GamesCollectionViewEntry> source)
        {
            var limit = DateTime.Now - newGameAge;
            var added = source.Where(a => a.Added != null).OrderByDescending(a => a.Added).Take(ShelfSize).ToList();
            if (added.Count == 0)
            {
                return null;
            }

            return new HomeShelf
            {
                Title = ResourceProvider.GetString("LOCAtrioHomeAdded"),
                Cards = new ObservableCollection<HomeCard>(added.Select(a => new HomeCard { Game = a, GroupLabel = " ", IsNew = a.Added > limit }))
            };
        }

        /// <summary>
        /// The games with most of their achievements unlocked, the closest to 100 % first. Each copy of a game
        /// counts for the game the page shows, and the one with more progress wins.
        /// </summary>
        internal static HomeShelf CreateAlmostDoneShelf(List<GamesCollectionViewEntry> entries, IEnumerable<AchievementProgress.Entry> progress)
        {
            return CreateAlmostDoneShelf(AlmostDoneShelf.Choose(entries, progress, ShelfSize));
        }

        private static HomeShelf CreateAlmostDoneShelf(List<AlmostDoneShelf.Pick> games)
        {
            if (games.Count == 0)
            {
                return null;
            }

            return new HomeShelf
            {
                IsAlmostDone = true,
                Title = ResourceProvider.GetString("LOCAtrioHomeAlmostDone"),
                Subtitle = ResourceProvider.GetString("LOCAtrioHomeAlmostDoneHint"),
                Cards = new ObservableCollection<HomeCard>(games.Select((a, index) => new HomeCard
                {
                    Game = a.Entry,
                    GroupLabel = " ",
                    IsWide = index == 0,
                    Caption = index == 0 ? a.Text : null,
                    BadgeText = index == 0 ? null : a.Text
                }))
            };
        }

        /// <summary>After the recent games and the shelves the player pinned, before the suggestions.</summary>
        private static int GetAlmostDonePlace(IList<HomeShelf> list)
        {
            var recent = ResourceProvider.GetString("LOCAtrioHomeRecent");
            var place = 0;
            for (var i = 0; i < list.Count; i++)
            {
                if (list[i].HasCollection || list[i].Title == recent)
                {
                    place = i + 1;
                }
            }

            return place;
        }

        /// <summary>
        /// The almost finished games come once the add-on of the achievements has its numbers ready; until it
        /// answers again, a rebuilt page keeps the ones it was showing, so the shelf doesn't come and go.
        /// </summary>
        private void KeepAlmostDoneShelf(List<HomeShelf> built, List<GamesCollectionViewEntry> source)
        {
            var current = shelves.FirstOrDefault(a => a.IsAlmostDone);
            if (current == null)
            {
                return;
            }

            var byId = source.ToDictionary(a => a.Id);
            var cards = current.Cards.
                Where(a => byId.ContainsKey(a.Game.Id)).
                Select(a => ReferenceEquals(byId[a.Game.Id], a.Game) ? a : new HomeCard
                {
                    Game = byId[a.Game.Id],
                    GroupLabel = a.GroupLabel,
                    IsWide = a.IsWide,
                    Caption = a.Caption,
                    BadgeText = a.BadgeText
                }).
                ToList();
            if (cards.Count > 0)
            {
                built.Insert(GetAlmostDonePlace(built), new HomeShelf
                {
                    IsAlmostDone = true,
                    Title = current.Title,
                    Subtitle = current.Subtitle,
                    Cards = new ObservableCollection<HomeCard>(cards)
                });
            }
        }

        private async void RefreshAlmostDoneShelf()
        {
            var progress = await AchievementProgress.GetAsync(main.Extensions);
            if (main.IsDisposing || !gate.IsShown)
            {
                return;
            }

            // Choosing the games walks the whole library, so it is done off the interface. A page rebuilt meanwhile asks again.
            var source = entries;
            var games = await Task.Run(() => AlmostDoneShelf.Choose(source, progress, ShelfSize));
            if (main.IsDisposing || !gate.IsShown || source != entries)
            {
                return;
            }

            var built = CreateAlmostDoneShelf(games);
            var current = shelves.FirstOrDefault(a => a.IsAlmostDone);
            if (built == null)
            {
                cardsGoingIn = null;
                if (current != null)
                {
                    shelves.Remove(current);
                }
            }
            else if (current == null)
            {
                InsertAlmostDoneShelf(built);
            }
            else if (cardsGoingIn == null || cardsGoingIn.Count != built.Cards.Count || !cardsGoingIn.Zip(built.Cards, SameCard).All(a => a))
            {
                cardsGoingIn = null;
                UpdateShelf(current, built);
            }
        }

        private const int CardsPerStep = 3;

        /// <summary>Every card of the almost finished games while they are still going in, a few at a time.</summary>
        private List<HomeCard> cardsGoingIn;

        /// <summary>
        /// The shelf goes in with its first cards and the rest follow a few at a time, letting input through in between,
        /// which keeps each turn of the interface thread short.
        /// </summary>
        private void InsertAlmostDoneShelf(HomeShelf shelf)
        {
            var all = shelf.Cards.ToList();
            var shown = new ObservableCollection<HomeCard>(all.Take(CardsPerStep));
            shelf.Cards = shown;
            shelves.Insert(GetAlmostDonePlace(shelves), shelf);
            cardsGoingIn = all;

            var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
            timer.Tick += (_, __) =>
            {
                // Once anything else has touched the shelf, the next look at the achievements fills it.
                if (main.IsDisposing || cardsGoingIn != all || !shelves.Contains(shelf) ||
                    shown.Count >= all.Count || !shown.SequenceEqual(all.Take(shown.Count)))
                {
                    timer.Stop();
                    if (cardsGoingIn == all)
                    {
                        cardsGoingIn = null;
                    }

                    return;
                }

                foreach (var card in all.Skip(shown.Count).Take(CardsPerStep).ToList())
                {
                    shown.Add(card);
                }
            };
            timer.Start();
        }

        /// <summary>"2–8 de noviembre": the days of the week, in the words of the language.</summary>
        public static string GetWeekRange(DateTime start, CultureInfo culture)
        {
            var end = start.AddDays(6);
            if (start.Month == end.Month)
            {
                return string.Format(
                    ResourceProvider.GetString("LOCAtrioWeekRangeSameMonth"),
                    start.Day,
                    end.Day,
                    start.ToString("MMMM", culture));
            }

            return string.Format(
                ResourceProvider.GetString("LOCAtrioWeekRangeTwoMonths"),
                start.Day,
                start.ToString("MMMM", culture),
                end.Day,
                end.ToString("MMMM", culture));
        }

        /// <summary>Compared with the week before, or null when the history doesn't reach it.</summary>
        public static string GetWeekComparison(double seconds, double? previousSeconds)
        {
            if (previousSeconds == null)
            {
                return null;
            }

            var difference = seconds - previousSeconds.Value;
            if (Math.Abs(difference) < 60)
            {
                return ResourceProvider.GetString("LOCAtrioWeekSame");
            }

            return string.Format(
                ResourceProvider.GetString(difference > 0 ? "LOCAtrioWeekMore" : "LOCAtrioWeekLess"),
                GetPlaytime((ulong)Math.Round(Math.Abs(difference))));
        }

        internal static WeekCard CreateWeekCard(WeekSummaryData summary, Func<Guid, GamesCollectionViewEntry> findEntry, CultureInfo culture)
        {
            if (summary == null || summary.TotalSeconds < 60)
            {
                return null;
            }

            var busiest = Math.Max(1, summary.Days.Max(a => a.Seconds));
            var days = summary.Days.Select(a =>
            {
                var name = culture.DateTimeFormat.GetAbbreviatedDayName(a.Date.DayOfWeek).TrimEnd('.');
                var longName = culture.DateTimeFormat.GetDayName(a.Date.DayOfWeek);
                var height = a.Seconds < 1 ? 0 : Math.Max(3, Math.Round(WeekCard.PlotHeight * a.Seconds / busiest));
                return new WeekDayBar
                {
                    Label = name,
                    BarHeight = height,
                    IsToday = a.IsToday,
                    IsFuture = a.IsFuture,
                    ToolTip = a.IsFuture ? null : string.Format(
                        ResourceProvider.GetString("LOCAtrioWeekDayTip"),
                        longName,
                        a.Date.Day,
                        a.Seconds < 1 ? ResourceProvider.GetString("LOCAtrioWeekNothing") : GetPlaytime((ulong)Math.Max(1, Math.Round(a.Seconds))))
                };
            }).ToList();

            var games = summary.Games.
                Select(a => new { a.Seconds, Entry = findEntry(a.GameId) }).
                Where(a => a.Entry != null).
                ToList();
            var most = Math.Max(1, games.Select(a => a.Seconds).DefaultIfEmpty(1).Max());
            var count = games.Count;
            return new WeekCard
            {
                WeekStart = summary.WeekStart,
                RangeText = GetWeekRange(summary.WeekStart, culture),
                TotalText = GetPlaytime((ulong)Math.Round(summary.TotalSeconds)),
                CompareText = GetWeekComparison(summary.TotalSeconds, summary.PreviousWeekSeconds),
                GamesValue = count.ToString(culture),
                GamesLabel = ResourceProvider.GetString(count == 1 ? "LOCAtrioWeekGame" : "LOCAtrioWeekGames"),
                Days = days,
                Games = games.Take(WeekCard.MaxGames).Select(a =>
                {
                    var share = Math.Min(1, a.Seconds / most);
                    return new WeekGameBar
                    {
                        Game = a.Entry,
                        TimeText = GetPlaytime((ulong)Math.Max(1, Math.Round(a.Seconds))),
                        BarLength = new GridLength(share, GridUnitType.Star),
                        RestLength = new GridLength(1 - share, GridUnitType.Star)
                    };
                }).ToList()
            };
        }

        private WeekCard CreateWeek(List<GamesCollectionViewEntry> source)
        {
            try
            {
                var culture = Localization.ApplicationLanguageCultureInfo;
                var now = DateTime.Now;
                var start = WeekSummary.GetWeekStart(now, culture.DateTimeFormat.FirstDayOfWeek);
                var unifier = GameUnifier.Current;
                Guid groupOf(Guid id) => unifier?.GetGroup(id)?.Primary?.Id ?? id;
                var byId = source.ToDictionary(a => a.Id);

                // Only the games the page shows: a hidden one doesn't add hours that the list doesn't explain.
                var sessions = PlayHistory.GetSessions(start.AddDays(-7).ToUniversalTime(), DateTime.UtcNow).
                    Where(a => byId.ContainsKey(groupOf(a.GameId))).
                    ToList();
                var summary = WeekSummary.Build(sessions, now, culture.DateTimeFormat.FirstDayOfWeek, PlayHistory.Since, groupOf);
                var card = CreateWeekCard(summary, a => byId.TryGetValue(a, out var entry) ? entry : null, culture);
                if (card != null)
                {
                    card.GameIds = summary.Games.
                        SelectMany(a => unifier?.GetGroup(a.GameId)?.Copies?.Select(b => b.Id) ?? new[] { a.GameId }).
                        Distinct().
                        ToList();
                }

                return card;
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                LogManager.GetLogger().Error(e, "Failed to put together the summary of the week.");
                return null;
            }
        }

        /// <summary>The achievements of the week come once the add-on of the achievements has its numbers ready.</summary>
        private async void RefreshWeekAchievements()
        {
            var card = Week;
            if (card == null)
            {
                return;
            }

            var count = await AchievementProgress.CountUnlockedSinceAsync(main.Extensions, card.WeekStart.ToUniversalTime());
            if (count == null || main.IsDisposing || !gate.IsShown || Week != card)
            {
                return;
            }

            card.AchievementsValue = count == 0 ? null : count.Value.ToString(Localization.ApplicationLanguageCultureInfo);
            card.AchievementsLabel = count == 0 ? null : ResourceProvider.GetString(count == 1 ? "LOCAtrioWeekAchievement" : "LOCAtrioWeekAchievements");
        }

        private HomeShelf CreateCollectionShelf(GameCollection collection, List<GamesCollectionViewEntry> games)
        {
            if (games.Count == 0)
            {
                return null;
            }

            return new HomeShelf
            {
                Title = collection.Name,
                Subtitle = CollectionsViewModel.GetCountText(games.Count),
                Collection = collection,
                Cards = new ObservableCollection<HomeCard>(games.Take(ShelfSize).Select(a => new HomeCard { Game = a, GroupLabel = " " }))
            };
        }

        private void UpdateAllGames()
        {
            PageRefreshGate.Merge(allGames, BuildAllGames(entries, allGamesSort, out var title), ReferenceEquals);
            AllGamesTitle = title;
        }

        private static List<GamesCollectionViewEntry> BuildAllGames(List<GamesCollectionViewEntry> source, int sort, out string title)
        {
            IEnumerable<GamesCollectionViewEntry> sorted;
            switch (sort)
            {
                case 1:
                    sorted = source.OrderByDescending(a => a.Playtime).ThenBy(a => a.Name);
                    break;
                case 2:
                    sorted = source.OrderByDescending(a => a.LastActivity ?? DateTime.MinValue).ThenBy(a => a.Name);
                    break;
                case 3:
                    sorted = source.OrderByDescending(a => a.Added ?? DateTime.MinValue).ThenBy(a => a.Name);
                    break;
                default:
                    sorted = source.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase);
                    break;
            }

            title = string.Format(
                ResourceProvider.GetString("LOCAtrioHomeAllGames"),
                source.Count.ToString("N0", Localization.ApplicationLanguageCultureInfo));
            return sorted.Take(AllGamesPreview).ToList();
        }

        /// <summary>A list that empties or fills shows or hides its section.</summary>
        private void Show<T>(ObservableCollection<T> list, List<T> built, Func<T, T, bool> same, string name) where T : class
        {
            var empty = list.Count == 0;
            PageRefreshGate.Merge(list, built, same);
            if (empty != (list.Count == 0))
            {
                OnPropertyChanged(name);
            }
        }

        private async void LoadNews()
        {
            newsToken?.Cancel();
            var source = new CancellationTokenSource();
            newsToken = source;
            var games = played.
                Select(a => new { a.Name, AppId = SteamContent.GetAppId(a.Copies.Select(b => b.Game)) }).
                Where(a => a.AppId != null).
                Take(NewsGames).
                ToList();

            var found = new List<Tuple<string, string, SteamNewsItem>>();
            await Task.WhenAll(games.Select(async game =>
            {
                try
                {
                    var items = await SteamContent.GetNewsAsync(game.AppId, 2, source.Token).ConfigureAwait(false);
                    lock (found)
                    {
                        found.AddRange(items.Select(a => Tuple.Create(game.Name, game.AppId, a)));
                    }
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    // Without internet or with the service down the page simply has no news.
                    LogManager.GetLogger().Debug(e, $"Failed to read the news of {game.Name}.");
                }
            }));

            if (source.IsCancellationRequested)
            {
                return;
            }

            var today = DateTime.Today;
            var cards = new List<HomeNewsCard>();
            string lastLabel = null;
            foreach (var item in found.OrderByDescending(a => a.Item3.Date).Take(NewsSize))
            {
                var label = GetPeriodLabel(item.Item3.Date, today);
                cards.Add(new HomeNewsCard
                {
                    GroupLabel = label == lastLabel ? " " : label,
                    Title = item.Item3.Title,
                    GameName = item.Item1,
                    Url = item.Item3.Url,
                    ImageUrl = item.Item3.ImageUrl ?? SteamContent.GetArtUrl(item.Item2, SteamContent.HeaderFile)
                });
                lastLabel = label;
            }

            Show(news, cards, (a, b) => a.Title == b.Title && a.Url == b.Url && a.GroupLabel == b.GroupLabel &&
                a.GameName == b.GameName && a.ImageUrl == b.ImageUrl, nameof(News));
        }

        /// <summary>What a build produces off the interface thread.</summary>
        private class HomeData
        {
            public List<GamesCollectionViewEntry> Entries { get; set; }
            public List<GamesCollectionViewEntry> Played { get; set; }
            public List<HomeShelf> Shelves { get; set; }
            public WeekCard Week { get; set; }
            public int AllGamesSort { get; set; }
            public List<GamesCollectionViewEntry> AllGames { get; set; }
            public string AllGamesTitle { get; set; }
            public GamesCollectionViewEntry AmbientGame { get; set; }
        }

        /// <summary>
        /// What the page depends on that no event reports: the day, the language, the theme, the settings of the union
        /// and of the pinned collections, the entries of the list and the recent playtime the Steam client writes.
        /// </summary>
        private string GetState()
        {
            var settings = GameUnifier.Current?.Settings;
            var items = main.GamesView.Items;
            return string.Join("|",
                DateTime.Today.ToString("yyyy-MM-dd"),
                Localization.ApplicationLanguageCultureInfo?.Name,
                main.AppSettings?.Theme,
                settings == null ? "" : string.Join(",", settings.HomeCollections ?? new List<Guid>()),
                settings?.UnifyDuplicates,
                settings == null ? "" : string.Join(",", settings.StorePriority ?? new List<Guid>()),
                // The list makes new entries when it is grouped another way.
                RuntimeHelpers.GetHashCode(items.FirstOrDefault()),
                items.Count,
                SteamContent.GetRecentStamp());
        }

        private static bool SameCard(HomeCard a, HomeCard b)
        {
            return ReferenceEquals(a.Game, b.Game) &&
                a.GroupLabel == b.GroupLabel &&
                a.IsWide == b.IsWide &&
                a.IsNew == b.IsNew &&
                a.Caption == b.Caption &&
                a.RecentText == b.RecentText &&
                a.TotalText == b.TotalText &&
                a.BadgeText == b.BadgeText;
        }

        private static bool SameShelf(HomeShelf a, HomeShelf b)
        {
            if (a.IsAlmostDone || b.IsAlmostDone)
            {
                return a.IsAlmostDone == b.IsAlmostDone;
            }

            return a.HasCollection || b.HasCollection ? a.Collection?.Id == b.Collection?.Id : a.Title == b.Title;
        }

        private static void UpdateShelf(HomeShelf current, HomeShelf built)
        {
            current.Title = built.Title;
            current.Subtitle = built.Subtitle;
            current.Collection = built.Collection;
            PageRefreshGate.Merge(current.Cards, built.Cards, SameCard);
        }

        private static bool SameWeek(WeekCard current, WeekCard built)
        {
            if (current == null || built == null)
            {
                return current == built;
            }

            return current.RangeText == built.RangeText &&
                current.TotalText == built.TotalText &&
                current.CompareText == built.CompareText &&
                current.GamesValue == built.GamesValue &&
                current.GamesLabel == built.GamesLabel &&
                current.Days.Count == built.Days.Count &&
                current.Games.Count == built.Games.Count &&
                current.Days.Zip(built.Days, (a, b) =>
                    a.Label == b.Label && a.BarHeight == b.BarHeight && a.IsToday == b.IsToday && a.IsFuture == b.IsFuture && a.ToolTip == b.ToolTip).All(a => a) &&
                current.Games.Zip(built.Games, (a, b) =>
                    ReferenceEquals(a.Game, b.Game) && a.TimeText == b.TimeText && a.BarLength == b.BarLength).All(a => a);
        }

        private void ShowWeek(WeekCard built)
        {
            if (SameWeek(Week, built))
            {
                if (built != null)
                {
                    Week.GameIds = built.GameIds;
                }

                return;
            }

            // The achievements of the same week stay while they are counted again.
            if (built != null && Week?.WeekStart == built.WeekStart)
            {
                built.AchievementsValue = Week.AchievementsValue;
                built.AchievementsLabel = Week.AchievementsLabel;
            }

            Week = built;
        }

        private Task<HomeData> Build()
        {
            // The snapshot is taken here, where the library view lives; everything else runs on another
            // thread, with what was on screen still showing.
            var unifier = GameUnifier.Current;
            var seen = new HashSet<Guid>();
            var snapshot = main.GamesView.Items.
                Where(a => !a.Hidden && unifier?.IsSecondaryCopy(a.Id) != true && seen.Add(a.Id)).
                ToList();
            var homeCollections = main.CollectionsModel.GetHomeCollections();
            var sort = allGamesSort;
            return Task.Run(() => CreateData(snapshot, homeCollections, unifier, sort));
        }

        private HomeData CreateData(List<GamesCollectionViewEntry> snapshot, List<GameCollection> homeCollections, GameUnifier unifier, int sort)
        {
            var recent = snapshot.Where(a => a.LastActivity != null).OrderByDescending(a => a.LastActivity).ToList();
            var list = new List<HomeShelf>();
            void add(HomeShelf shelf)
            {
                if (shelf != null)
                {
                    list.Add(shelf);
                }
            }

            add(CreateRecentShelf(recent));
            foreach (var collection in homeCollections)
            {
                add(CreateCollectionShelf(collection, CollectionsViewModel.GetMembers(collection, snapshot, unifier)));
            }

            add(CreatePlayNextShelf(snapshot));
            add(CreateAddedShelf(snapshot));
            return new HomeData
            {
                Entries = snapshot,
                Played = recent,
                Shelves = list,
                Week = CreateWeek(snapshot),
                AllGamesSort = sort,
                AllGames = BuildAllGames(snapshot, sort, out var title),
                AllGamesTitle = title,
                AmbientGame = recent.FirstOrDefault(a => !a.BackgroundImage.IsNullOrEmpty()) ?? recent.FirstOrDefault()
            };
        }

        private void Apply(HomeData data)
        {
            refreshedDay = DateTime.Today;
            entries = data.Entries;
            played = data.Played;
            loaded = true;
            ForgetOwned();

            KeepAlmostDoneShelf(data.Shelves, data.Entries);
            PageRefreshGate.Merge(shelves, data.Shelves, SameShelf, UpdateShelf);
            ShowWeek(data.Week);
            if (data.AllGamesSort == allGamesSort)
            {
                PageRefreshGate.Merge(allGames, data.AllGames, ReferenceEquals);
                if (AllGamesTitle != data.AllGamesTitle)
                {
                    AllGamesTitle = data.AllGamesTitle;
                }
            }
            else
            {
                // Another order was chosen while building.
                UpdateAllGames();
            }

            if (IsEmpty != (data.Entries.Count == 0))
            {
                IsEmpty = data.Entries.Count == 0;
            }

            // A new image object for the window each time: asked for only when the image is another one.
            var source = data.AmbientGame?.BackgroundImage ?? data.AmbientGame?.CoverImage;
            if (!ReferenceEquals(AmbientGame, data.AmbientGame) || ambientSource != source)
            {
                AmbientGame = data.AmbientGame;
                ambientSource = source;
                main.UpdateAmbient();
            }
        }

        public void Refresh()
        {
            _ = RefreshAsync();
        }

        private async Task RefreshAsync()
        {
            if (main.GamesView?.Items == null || !gate.IsShown)
            {
                return;
            }

            try
            {
                await gate.RefreshAsync(GetState, Build, Apply);
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                LogManager.GetLogger().Error(e, "Failed to refresh the start page.");
            }

            // What comes from outside the library looks again on each visit, on its own cadence. With a build
            // still under way, the call that started it does this when it ends.
            if (loaded && gate.IsShown && !gate.IsBusy && !main.IsDisposing)
            {
                LoadNews();
                LoadFreeGames();
                LoadRareAchievements();
                RefreshAlmostDoneShelf();
                RefreshWeekAchievements();
            }
        }
    }
}
