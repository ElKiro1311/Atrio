using Playnite.Atrio;
using Playnite.Commands;
using Playnite.Common;
using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Playnite.DesktopApp.ViewModels
{
    /// <summary>A game that costs money and is free now, or soon, as the start shows it.</summary>
    public class FreeGameCard
    {
        public string Title { get; set; }
        public string ImageUrl { get; set; }
        public string Url { get; set; }

        /// <summary>"Free until 12 Nov" or "Free from 12 to 19 Nov".</summary>
        public string WhenText { get; set; }
        public bool IsNow { get; set; }

        /// <summary>It's played for nothing for a few days, but it isn't kept.</summary>
        public bool IsTrial { get; set; }

        /// <summary>"To keep", "Free to try" or "Coming".</summary>
        public string KindText { get; set; }

        /// <summary>What it says that kind means, for the tooltip.</summary>
        public string KindHint { get; set; }

        /// <summary>What it costs when it isn't free. A gift shows it crossed out; a game to try, as its price.</summary>
        public string PriceText { get; set; }
        public string StoreName { get; set; }
        public object StoreIcon { get; set; }

        /// <summary>The library already has it: that copy, or a game by that name from any store.</summary>
        public bool InLibrary { get; set; }
    }

    /// <summary>A headline of GG.deals about games given away.</summary>
    public class FreeNewsCard
    {
        public string Title { get; set; }
        public string Url { get; set; }
        public string ImageUrl { get; set; }

        /// <summary>"Today", "Yesterday", "3 days ago".</summary>
        public string WhenText { get; set; }

        /// <summary>"Gift", "Free to try" or "Summary".</summary>
        public string KindText { get; set; }
    }

    /// <summary>One of the rarest achievements of the person.</summary>
    public class RareCard
    {
        public GamesCollectionViewEntry Entry { get; set; }
        public string Name { get; set; }
        public string Description { get; set; }
        public string Icon { get; set; }
        public string GameName { get; set; }
        public string PercentText { get; set; }
    }

    public partial class HomeViewModel
    {
        public const int RareCount = 8;

        private readonly ObservableCollection<FreeGameCard> freeGames = new ObservableCollection<FreeGameCard>();
        public IList<FreeGameCard> FreeGames => freeGames;

        private readonly ObservableCollection<FreeNewsCard> freeNews = new ObservableCollection<FreeNewsCard>();
        public IList<FreeNewsCard> FreeNews => freeNews;

        private readonly ObservableCollection<RareCard> rare = new ObservableCollection<RareCard>();
        public IList<RareCard> Rare => rare;

        public RelayCommand<FreeGameCard> OpenFreeGameCommand => new RelayCommand<FreeGameCard>(a =>
        {
            if (a?.Url.IsNullOrEmpty() == false)
            {
                GlobalCommands.NavigateUrl(a.Url);
            }
        });

        public RelayCommand<FreeNewsCard> OpenFreeNewsCommand => new RelayCommand<FreeNewsCard>(a =>
        {
            if (a?.Url.IsNullOrEmpty() == false)
            {
                GlobalCommands.NavigateUrl(a.Url);
            }
        });

        /// <summary>The pages where the person can check it all: the free promotions of SteamDB, the gifts of GG.deals.</summary>
        public RelayCommand OpenSteamDbFreeCommand => new RelayCommand(() => GlobalCommands.NavigateUrl(Playnite.Atrio.FreeGames.SteamDbPageUrl));

        public RelayCommand OpenGgDealsFreeCommand => new RelayCommand(() => GlobalCommands.NavigateUrl(Playnite.Atrio.FreeGames.NewsPageUrl));

        public RelayCommand<RareCard> OpenRareCommand => new RelayCommand<RareCard>(a => OpenGame(a?.Entry));

        public static string GetFreeWhen(FreeGame game, CultureInfo culture)
        {
            var trial = game.Kind == FreeGameKind.Trial;
            if (game.End == null)
            {
                return ResourceProvider.GetString("LOCAtrioFreeNow");
            }

            var end = game.End.Value.ToLocalTime();
            if (game.IsNow)
            {
                return string.Format(ResourceProvider.GetString(trial ? "LOCAtrioFreePlayUntil" : "LOCAtrioFreeUntil"),
                    end.ToString("d MMM", culture), end.ToString("HH:mm", culture));
            }

            return string.Format(ResourceProvider.GetString(trial ? "LOCAtrioFreePlayFrom" : "LOCAtrioFreeFrom"),
                game.Start.ToLocalTime().ToString("d MMM", culture), end.ToString("d MMM", culture));
        }

        /// <summary>"Today", "Yesterday" or "3 days ago", by the days of the calendar of the computer.</summary>
        public static string GetNewsWhen(DateTime publishedUtc, DateTime nowUtc)
        {
            var days = (nowUtc.ToLocalTime().Date - publishedUtc.ToLocalTime().Date).Days;
            if (days <= 0)
            {
                return ResourceProvider.GetString("LOCToday");
            }

            return days == 1 ? ResourceProvider.GetString("LOCYesterday") : string.Format(ResourceProvider.GetString("LOCAtrioFreeNewsDaysAgo"), days);
        }

        private static readonly Dictionary<string, Tuple<Guid, string>> freeStores = new Dictionary<string, Tuple<Guid, string>>
        {
            { FreeGame.Epic, Tuple.Create(Guid.Parse("00000002-DBD1-46C6-B5D0-B1BA559D10E4"), "Epic Games") },
            { FreeGame.Steam, Tuple.Create(SteamContent.SteamPluginId, "Steam") },
            { FreeGame.Gog, Tuple.Create(PcGamingWiki.GogPluginId, "GOG") }
        };

        private static string PlainName(string name) => GameCaptures.Normalize((name ?? string.Empty).Replace("&", " and ")).Replace(" ", string.Empty);

        // What is in the library, by name and by store: worked out once per build of the page.
        private HashSet<string> ownedNames;
        private HashSet<string> ownedIds;
        private Dictionary<Guid, GamesCollectionViewEntry> copyEntries;

        private void ForgetOwned()
        {
            ownedNames = null;
            ownedIds = null;
            copyEntries = null;
        }

        private List<FreeGameCard> ToCards(List<FreeGame> games)
        {
            var culture = Localization.ApplicationLanguageCultureInfo;
            if (ownedNames == null)
            {
                var copies = entries.SelectMany(a => a.Copies.Select(b => b.Game)).ToList();
                ownedNames = new HashSet<string>(copies.Select(a => PlainName(a.Name)).Where(a => !a.IsNullOrEmpty()));
                ownedIds = new HashSet<string>(copies.Where(a => a.PluginId != Guid.Empty && !a.GameId.IsNullOrEmpty()).Select(a => a.PluginId + ":" + a.GameId));
            }

            var noBrands = AtrioInfo.GetTestSetting("ATRIO_SIN_MARCAS") != null;
            var cards = new List<FreeGameCard>();
            foreach (var game in games)
            {
                var store = freeStores.TryGetValue(game.Store ?? FreeGame.Epic, out var known) ? known : freeStores[FreeGame.Epic];
                var plugin = main.Extensions?.LibraryPlugins?.FirstOrDefault(a => a.Id == store.Item1);
                var trial = game.Kind == FreeGameKind.Trial;
                var card = new FreeGameCard
                {
                    Title = game.Title,
                    ImageUrl = game.ImageUrl,
                    Url = game.Url,
                    IsNow = game.IsNow,
                    IsTrial = trial,
                    WhenText = GetFreeWhen(game, culture),
                    KindText = ResourceProvider.GetString(!game.IsNow ? "LOCAtrioFreeSoon" : trial ? "LOCAtrioFreeTrial" : "LOCAtrioFreeKeep"),
                    KindHint = ResourceProvider.GetString(trial ? "LOCAtrioFreeTrialHint" : "LOCAtrioFreeKeepHint"),
                    PriceText = game.PriceText.IsNullOrWhiteSpace() ? null :
                        trial ? string.Format(ResourceProvider.GetString("LOCAtrioFreeTrialPrice"), game.PriceText) : game.PriceText,
                    StoreName = store.Item2,
                    StoreIcon = noBrands ? EmulatorStores.GetIcon(store.Item2) :
                        plugin?.LibraryIcon == null ? null : ImageSourceManager.GetImage(plugin.LibraryIcon, true),
                    InLibrary = (!game.StoreId.IsNullOrEmpty() && ownedIds.Contains(store.Item1 + ":" + game.StoreId)) || ownedNames.Contains(PlainName(game.Title))
                };

                // To try a game that's already in the library is of no use.
                if (trial && card.InLibrary)
                {
                    continue;
                }

                cards.Add(card);
            }

            // What the person already has goes after the rest of its group.
            return cards.Select((a, index) => new { a, index }).
                OrderByDescending(a => a.a.IsNow).
                ThenBy(a => a.a.IsTrial).
                ThenBy(a => a.a.InLibrary).
                ThenBy(a => a.index).
                Select(a => a.a).
                ToList();
        }

        private List<FreeNewsCard> ToNewsCards(List<FreeGameNews> news)
        {
            var now = DateTime.UtcNow;
            return news.Select(a => new FreeNewsCard
            {
                Title = a.Title,
                Url = a.Url,
                ImageUrl = a.ImageUrl,
                WhenText = GetNewsWhen(a.Published, now) + " · GG.deals",
                KindText = ResourceProvider.GetString(a.Kind == FreeGameKind.Keep ? "LOCAtrioFreeNewsGift" : a.Kind == FreeGameKind.Trial ? "LOCAtrioFreeTrial" : "LOCAtrioFreeNewsSummary")
            }).ToList();
        }

        /// <summary>What the person chose to see, with their list of wishes of Steam for the free weekends.</summary>
        private static FreeGamesOptions GetFreeOptions()
        {
            var settings = GameUnifier.Current?.Settings;
            var options = new FreeGamesOptions
            {
                Trials = settings?.FreeGameTrials != false,
                News = settings?.FreeGameNews != false
            };

            if (options.Trials)
            {
                try
                {
                    options.SteamWishes = Wishlist.GetItems().Where(a => a.Store == WishlistItem.Steam).Select(a => a.StoreId).ToList();
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    LogManager.GetLogger().Debug(e, "Failed to read the list of wishes for the free games.");
                }
            }

            return options;
        }

        private void ShowFree(FreeGamesList list)
        {
            // The cards that say the same stay as they are.
            Show(freeGames, ToCards(list.Games), FreeGameComparer.Instance.Equals, nameof(FreeGames));
            Show(freeNews, ToNewsCards(list.News), FreeNewsComparer.Instance.Equals, nameof(FreeNews));
        }

        private class FreeGameComparer : IEqualityComparer<FreeGameCard>
        {
            public static readonly FreeGameComparer Instance = new FreeGameComparer();

            public bool Equals(FreeGameCard a, FreeGameCard b)
            {
                return a.Title == b.Title && a.Url == b.Url && a.ImageUrl == b.ImageUrl &&
                    a.WhenText == b.WhenText && a.IsNow == b.IsNow && a.IsTrial == b.IsTrial &&
                    a.KindText == b.KindText && a.PriceText == b.PriceText && a.InLibrary == b.InLibrary;
            }

            public int GetHashCode(FreeGameCard a) => a?.Title?.GetHashCode() ?? 0;
        }

        private class FreeNewsComparer : IEqualityComparer<FreeNewsCard>
        {
            public static readonly FreeNewsComparer Instance = new FreeNewsComparer();

            public bool Equals(FreeNewsCard a, FreeNewsCard b)
            {
                return a.Title == b.Title && a.Url == b.Url && a.ImageUrl == b.ImageUrl && a.WhenText == b.WhenText;
            }

            public int GetHashCode(FreeNewsCard a) => a?.Title?.GetHashCode() ?? 0;
        }

        /// <summary>Each load counts: an older one that ends later doesn't put back what the settings took off since.</summary>
        private int freeLoad;

        /// <summary>What was saved shows at once; the stores are asked again after a few hours.</summary>
        private async void LoadFreeGames()
        {
            var load = ++freeLoad;
            if (GameUnifier.Current?.Settings.ShowFreeGames == false || AtrioInfo.GetTestSetting("ATRIO_SIN_RED") != null)
            {
                Show(freeGames, new List<FreeGameCard>(), FreeGameComparer.Instance.Equals, nameof(FreeGames));
                Show(freeNews, new List<FreeNewsCard>(), FreeNewsComparer.Instance.Equals, nameof(FreeNews));
                return;
            }

            var options = GetFreeOptions();
            ShowFree(Playnite.Atrio.FreeGames.GetSaved(DateTime.UtcNow, options));
            try
            {
                var list = await Playnite.Atrio.FreeGames.GetAsync(options, CancellationToken.None);
                if (load == freeLoad && gate.IsShown && GameUnifier.Current?.Settings.ShowFreeGames != false)
                {
                    ShowFree(list);
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                LogManager.GetLogger().Debug(e, "Failed to read the free games.");
            }
        }

        private List<RareAchievement> rareFound;
        private DateTime rareTime;

        /// <summary>Read again at most every ten minutes: it opens the achievements of every game with something unlocked.</summary>
        private async void LoadRareAchievements()
        {
            if (rareFound == null || DateTime.Now - rareTime > TimeSpan.FromMinutes(10))
            {
                if (main.Extensions?.IsDeferredPluginPending(AtrioInfo.AchievementsPluginId) == true)
                {
                    return;
                }

                rareTime = DateTime.Now;
                rareFound = await RareAchievements.GetAsync(main.Extensions, RareCount);
            }

            if (main.IsDisposing || !gate.IsShown)
            {
                return;
            }

            if (copyEntries == null)
            {
                copyEntries = new Dictionary<Guid, GamesCollectionViewEntry>();
                foreach (var entry in entries)
                {
                    foreach (var copy in entry.Copies)
                    {
                        copyEntries[copy.Game.Id] = entry;
                    }
                }
            }

            var byId = copyEntries;
            var culture = Localization.ApplicationLanguageCultureInfo;
            var cards = rareFound.Where(a => byId.ContainsKey(a.GameId)).Select(a => new RareCard
            {
                Entry = byId[a.GameId],
                Name = a.Name,
                Description = a.Description,
                Icon = a.Icon,
                GameName = byId[a.GameId].DisplayName,
                PercentText = string.Format(ResourceProvider.GetString("LOCAtrioRarePercent"), a.Percent.ToString(a.Percent < 1 ? "0.0#" : "0.#", culture))
            }).ToList();

            Show(rare, cards, (a, b) => ReferenceEquals(a.Entry, b.Entry) && a.Name == b.Name && a.Description == b.Description &&
                a.Icon == b.Icon && a.PercentText == b.PercentText && a.GameName == b.GameName, nameof(Rare));
        }
    }
}
