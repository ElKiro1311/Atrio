using Playnite.SDK;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Windows.Media;

namespace Playnite.Atrio
{
    /// <summary>What is known of the program of a store.</summary>
    public enum StoreClientState
    {
        /// <summary>Not looked at yet: it says nothing.</summary>
        Unknown,
        /// <summary>The store has no program.</summary>
        None,
        Installed,
        Missing
    }

    public class StoreCard
    {
        public string Name { get; set; }
        public object Icon { get; set; }
        public string IconPath { get; set; }
        public LibraryPlugin Plugin { get; set; }
        public string AddonId { get; set; }
        public string Description { get; set; }
        public string StatsText { get; set; }
        public string ClientText { get; set; }
        public bool ClientInstalled { get; set; }
        public StoreClientState Client { get; set; }
        public bool HasSettings { get; set; }
        public string GamesText { get; set; }
        public string InstalledText { get; set; }
        public int GamesCount { get; set; }
        public bool NeedsDownload { get; set; }
        public string ActionText { get; set; }
        public Brush CardBrush { get; set; }
        public Brush ColorBrush { get; set; }

        /// <summary>Whether the card would look and do the same: then the one on screen stays.</summary>
        public bool SameAs(StoreCard other)
        {
            // The brushes come from the name.
            return ReferenceEquals(Plugin, other.Plugin) && Name == other.Name && AddonId == other.AddonId && IconPath == other.IconPath &&
                Description == other.Description && StatsText == other.StatsText && ClientText == other.ClientText &&
                ClientInstalled == other.ClientInstalled && GamesText == other.GamesText && InstalledText == other.InstalledText &&
                GamesCount == other.GamesCount && NeedsDownload == other.NeedsDownload && ActionText == other.ActionText;
        }
    }

    public class EmulatorCard
    {
        public Emulator Emulator { get; set; }
        public string Name { get; set; }
        public object Icon { get; set; }
        public string GamesText { get; set; }
        public string FolderText { get; set; }
        public Brush CardBrush { get; set; }

        public bool SameAs(EmulatorCard other)
        {
            return Emulator?.Id == other.Emulator?.Id && Name == other.Name && GamesText == other.GamesText && FolderText == other.FolderText;
        }
    }

    public class StorePriorityItem
    {
        public Guid PluginId { get; set; }
        public string Name { get; set; }
        public object Icon { get; set; }
        public string IconPath { get; set; }

        public bool SameAs(StorePriorityItem other)
        {
            return PluginId == other.PluginId && Name == other.Name && IconPath == other.IconPath;
        }
    }

    /// <summary>
    /// What the page of the stores shows, put together apart from the window. Every add-on is asked on its own:
    /// one that fails leaves the others as they are.
    /// </summary>
    public static class StoresPage
    {
        private static readonly ILogger logger = LogManager.GetLogger();

        /// <summary>Games and installed games of each store.</summary>
        public static void CountGames(IEnumerable<Game> games, Dictionary<Guid, int> counts, Dictionary<Guid, int> installedCounts)
        {
            foreach (var game in games)
            {
                counts.TryGetValue(game.PluginId, out var count);
                counts[game.PluginId] = count + 1;
                if (game.IsInstalled)
                {
                    installedCounts.TryGetValue(game.PluginId, out var installed);
                    installedCounts[game.PluginId] = installed + 1;
                }
            }
        }

        /// <summary>Games of each emulator, the hidden ones apart.</summary>
        public static Dictionary<Guid, int> CountEmulated(IEnumerable<Game> games)
        {
            var counts = new Dictionary<Guid, int>();
            foreach (var game in games)
            {
                var id = game.Hidden ? Guid.Empty : EmulatorStores.GetEmulatorId(game);
                if (id != Guid.Empty)
                {
                    counts.TryGetValue(id, out var count);
                    counts[id] = count + 1;
                }
            }

            return counts;
        }

        /// <summary>Looks at the program of a store; it can take long or fail, it is the add-on's code.</summary>
        public static StoreClientState AskClient(LibraryPlugin plugin)
        {
            var client = plugin.Client;
            return client == null ? StoreClientState.None : client.IsInstalled ? StoreClientState.Installed : StoreClientState.Missing;
        }

        private static T Ask<T>(Func<T> ask, T failed)
        {
            try
            {
                return ask();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Warn(e, "An add-on of a store failed.");
                return failed;
            }
        }

        private static object LoadIcon(string path)
        {
            return path.IsNullOrEmpty() ? null : Ask<object>(() => ImageSourceManager.GetImage(path, true), null);
        }

        private static string Format(int number)
        {
            return number.ToString("N0", Localization.ApplicationLanguageCultureInfo);
        }

        /// <summary>A card for each store, in the order given.</summary>
        public static List<StoreCard> BuildCards(IEnumerable<LibraryPlugin> plugins, Dictionary<Guid, int> counts,
            Dictionary<Guid, int> installedCounts, Func<LibraryPlugin, StoreClientState> client)
        {
            var cards = new List<StoreCard>();
            foreach (var plugin in plugins)
            {
                counts.TryGetValue(plugin.Id, out var games);
                installedCounts.TryGetValue(plugin.Id, out var installed);
                var name = Ask(() => plugin.Name, null) ?? plugin.GetType().Name;
                var icon = Ask(() => plugin.LibraryIcon, null);
                var card = new StoreCard
                {
                    Name = name,
                    Plugin = plugin,
                    GamesCount = games,
                    GamesText = Format(games),
                    InstalledText = string.Format(ResourceProvider.GetString("LOCAtrioInstalledCount"), Format(installed)),
                    CardBrush = StoreBranding.GetCardBrush(name),
                    ColorBrush = StoreBranding.GetBrush(name),
                    IconPath = icon,
                    Icon = LoadIcon(icon),
                    StatsText = string.Format(ResourceProvider.GetString("LOCAtrioStoreStats"), Format(games), Format(installed)),
                    HasSettings = true
                };

                SetClient(card, client(plugin));
                cards.Add(card);
            }

            return cards;
        }

        private static void SetClient(StoreCard card, StoreClientState state)
        {
            card.Client = state;
            card.ClientInstalled = state == StoreClientState.Installed;
            card.ClientText = state == StoreClientState.Unknown ? string.Empty : ResourceProvider.GetString(
                state == StoreClientState.None ? "LOCAtrioClientNone" :
                state == StoreClientState.Installed ? "LOCAtrioClientInstalled" : "LOCAtrioClientMissing");
        }

        /// <summary>The same card with what is now known of the program of its store.</summary>
        public static StoreCard WithClient(StoreCard card, StoreClientState state)
        {
            var copy = new StoreCard
            {
                Name = card.Name,
                Icon = card.Icon,
                IconPath = card.IconPath,
                Plugin = card.Plugin,
                StatsText = card.StatsText,
                HasSettings = card.HasSettings,
                GamesText = card.GamesText,
                InstalledText = card.InstalledText,
                GamesCount = card.GamesCount,
                CardBrush = card.CardBrush,
                ColorBrush = card.ColorBrush
            };
            SetClient(copy, state);
            return copy;
        }

        /// <summary>The stores turned off, and the ones that aren't downloaded yet.</summary>
        public static List<StoreCard> BuildDisabled(IEnumerable<ExtensionManifest> installed, ICollection<string> disabled)
        {
            var manifests = installed.ToList();
            var result = new List<StoreCard>();
            foreach (var addon in manifests)
            {
                if (addon.Type == ExtensionType.GameLibrary && disabled?.Contains(addon.Id) == true)
                {
                    var icon = addon.Icon.IsNullOrEmpty() ? null : Path.Combine(addon.DirectoryPath, addon.Icon);
                    result.Add(new StoreCard
                    {
                        Name = Regex.Replace(addon.Name ?? addon.Id, @"\s*(library|importer|integration|plugin)", string.Empty, RegexOptions.IgnoreCase).Trim(),
                        AddonId = addon.Id,
                        IconPath = icon,
                        Icon = LoadIcon(icon),
                        Description = addon.Author,
                        ActionText = ResourceProvider.GetString("LOCAtrioEnable")
                    });
                }
            }

            result.AddRange(AtrioInfo.OnlineStores.Where(a => !manifests.Any(b => b.Id == a.AddonId)).Select(a => new StoreCard
            {
                Name = a.Name,
                AddonId = a.AddonId,
                NeedsDownload = true,
                ActionText = ResourceProvider.GetString("LOCAtrioStoreDownload")
            }));

            return result.OrderBy(a => a.Name).ToList();
        }

        public static List<EmulatorCard> BuildEmulators(IEnumerable<Emulator> emulators, Dictionary<Guid, int> counts)
        {
            return emulators.OrderBy(a => a.Name).Select(a =>
            {
                counts.TryGetValue(a.Id, out var games);
                return new EmulatorCard
                {
                    Emulator = a,
                    Name = a.Name,
                    Icon = EmulatorStores.GetIcon(a.Name),
                    GamesText = Format(games),
                    FolderText = a.InstallDir,
                    CardBrush = EmulatorStores.GetCardBrush(a.Name)
                };
            }).ToList();
        }

        public static List<StorePriorityItem> BuildPriority(IEnumerable<LibraryPlugin> ordered)
        {
            return ordered.Select(a =>
            {
                var icon = Ask(() => a.LibraryIcon, null);
                return new StorePriorityItem
                {
                    PluginId = a.Id,
                    Name = Ask(() => a.Name, null) ?? a.GetType().Name,
                    IconPath = icon,
                    Icon = LoadIcon(icon)
                };
            }).ToList();
        }
    }
}
