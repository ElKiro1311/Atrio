using Newtonsoft.Json;
using Playnite.Common;
using Playnite.SDK;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Playnite.Atrio
{
    /// <summary>
    /// Settings owned by Atrio. They live in their own file so that config.json
    /// stays readable by a regular Playnite installation.
    /// </summary>
    public class AtrioSettings
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        public const string FileName = "atrio.json";

        /// <summary>Shows copies of the same game from several stores as a single entry.</summary>
        public bool UnifyDuplicates { get; set; } = true;

        /// <summary>Asks which store to use when a unified game has more than one valid option.</summary>
        public bool AskStoreOnStart { get; set; } = true;

        /// <summary>Installs the games without making the person go through the window of their store.</summary>
        public bool DirectInstall { get; set; } = true;

        /// <summary>The mode for the couch opens on its start with rows, as it was left the last time.</summary>
        public bool FullscreenStartsAtHome { get; set; } = true;

        /// <summary>Marks the games that are open right now, also the ones opened outside Atrio.</summary>
        public bool DetectOpenGames { get; set; } = true;

        /// <summary>Holding View and Menu for a second switches between the open game and the mode for the couch.</summary>
        public bool GuideComboReturns { get; set; } = true;

        /// <summary>The time in front of games opened outside Atrio goes to the library, like the games started from it.</summary>
        public bool CountOutsidePlaytime { get; set; } = true;

        /// <summary>While a game is open and Atrio isn't on screen, Atrio lets go of the memory it doesn't need.</summary>
        public bool LightWhilePlaying { get; set; } = true;

        /// <summary>
        /// A copy of the saves of each game after playing, with Ludusavi. Off unless the person turns it on: it
        /// downloads a program.
        /// </summary>
        public bool BackupSaves { get; set; }

        /// <summary>
        /// Lets Atrio accept the terms of a game when a store asks for them. It's the person's decision and
        /// it's off unless they turn it on: without it the install stops there and the store shows the terms.
        /// </summary>
        public bool AcceptStoreTerms { get; set; }

        /// <summary>The start shows the games that cost money and are free now: Epic, Steam and GOG give them away.</summary>
        public bool ShowFreeGames { get; set; } = true;

        /// <summary>With them, the games that can be played for nothing for a few days, like the free weekends of Steam.</summary>
        public bool FreeGameTrials { get; set; } = true;

        /// <summary>And the latest headlines of the public feed of free games of GG.deals.</summary>
        public bool FreeGameNews { get; set; } = true;

        /// <summary>
        /// Starts the add-ons that can wait (see <see cref="AtrioInfo.DeferredPlugins"/>) only once the library is
        /// painted and the computer is quiet. It is a hidden switch in atrio.json: false starts them as before.
        /// </summary>
        public bool DeferAddons { get; set; } = true;

        /// <summary>Atrio tells when a game of the list of wishes gets cheaper, becomes free or comes out.</summary>
        public bool WishlistAlerts { get; set; } = true;

        /// <summary>
        /// The tab of the achievements was opened the last time Atrio ran, or has been in this run: only then is its
        /// page built before being asked for, so that whoever doesn't use it pays no memory for it.
        /// </summary>
        public bool AchievementsOpened { get; set; }

        /// <summary>
        /// Runs left, counting this one, in which the page of the achievements may be built before being asked
        /// for: opening it gives five. Whoever opened it in any of the last five runs counts as using it.
        /// </summary>
        public int AchievementsOpenedRuns { get; set; }

        /// <summary>
        /// The extensions of the browser the person turned on, by their identity in the Chrome Web Store. None at first:
        /// each one is downloaded from there.
        /// </summary>
        public List<string> BrowserExtensions { get; set; } = new List<string>();

        /// <summary>The folder shared with the other computers of the person, null while it doesn't synchronize.</summary>
        public string SyncFolder { get; set; }

        /// <summary>The copies of the saves go to the shared folder too, so the other computers can restore them.</summary>
        public bool SyncSaves { get; set; }

        /// <summary>Plugin IDs from most to least preferred. Unknown stores go last.</summary>
        [JsonProperty(ObjectCreationHandling = ObjectCreationHandling.Replace)]
        public List<Guid> StorePriority { get; set; } = GetDefaultStorePriority();

        /// <summary>Copy the user picked for a group, by group key.</summary>
        public Dictionary<string, Guid> PreferredCopies { get; set; } = new Dictionary<string, Guid>();

        /// <summary>Games the user took out of automatic unification.</summary>
        public List<Guid> SplitGames { get; set; } = new List<Guid>();

        /// <summary>Manually joined games: game ID to manual group ID.</summary>
        public Dictionary<Guid, string> ManualGroups { get; set; } = new Dictionary<Guid, string>();

        /// <summary>Filter presets that are dynamic collections. Any other preset stays out of that page.</summary>
        public List<Guid> DynamicCollections { get; set; } = new List<Guid>();

        /// <summary>Collections shown as a shelf of the start page, in that order.</summary>
        public List<Guid> HomeCollections { get; set; } = new List<Guid>();

        /// <summary>Accent color override, for example #FF4F9DFF. Empty keeps the theme's own.</summary>
        public string AccentColor { get; set; }

        public static string FilePath => Path.Combine(PlaynitePaths.ConfigRootPath, FileName);

        public static List<Guid> GetDefaultStorePriority()
        {
            return new List<Guid>
            {
                Guid.Parse("CB91DFC9-B977-43BF-8E70-55F46E410FAB"), // Steam
                Guid.Parse("00000002-DBD1-46C6-B5D0-B1BA559D10E4"), // Epic
                Guid.Parse("AEBE8B7C-6DC3-4A66-AF31-E7375C6B5E9E"), // GOG
                Guid.Parse("7e4fbb5e-2ae3-48d4-8ba0-6b30e7a4e287"), // Xbox
                Guid.Parse("E3C26A3D-D695-4CB7-A769-5FF7612C7EDD"), // Battle.net
                Guid.Parse("85DD7072-2F20-4E76-A007-41035E390724"), // EA app
                Guid.Parse("C2F038E5-8B92-4877-91F1-DA9094155FC5"), // Ubisoft Connect
                Guid.Parse("402674cd-4af6-4886-b6ec-0e695bfa0688"), // Amazon Games
                Guid.Parse("96e8c4bc-ec5c-4c8b-87e7-18ee5a690626"), // Humble
                Guid.Parse("00000001-EBB2-4EEC-ABCB-7C89937A42BB")  // itch.io
            };
        }

        /// <summary>An order with stores repeated, each one where it came last.</summary>
        public static List<Guid> LastOrder(IEnumerable<Guid> stores)
        {
            return stores.Reverse().Distinct().Reverse().ToList();
        }

        public static AtrioSettings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    var settings = Playnite.SDK.Data.Serialization.FromJsonFile<AtrioSettings>(FilePath);
                    if (settings != null)
                    {
                        // Up to 1.17.2 each start put the order of the factory before the saved one: the last one is the person's.
                        settings.StorePriority = settings.StorePriority == null ? GetDefaultStorePriority() :
                            LastOrder(settings.StorePriority);
                        settings.PreferredCopies = settings.PreferredCopies ?? new Dictionary<string, Guid>();
                        settings.SplitGames = settings.SplitGames ?? new List<Guid>();
                        settings.ManualGroups = settings.ManualGroups ?? new Dictionary<Guid, string>();
                        settings.DynamicCollections = settings.DynamicCollections ?? new List<Guid>();
                        settings.HomeCollections = settings.HomeCollections ?? new List<Guid>();
                        settings.BrowserExtensions = settings.BrowserExtensions ?? new List<string>();
                        // Written by versions with only the mark: it counts for this run, as it did then.
                        if (settings.AchievementsOpened && settings.AchievementsOpenedRuns <= 0)
                        {
                            settings.AchievementsOpenedRuns = 1;
                        }

                        return settings;
                    }
                }
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to load Atrio settings, using defaults.");
            }

            return new AtrioSettings();
        }

        public void Save()
        {
            try
            {
                FileSystem.WriteStringToFile(FilePath, Playnite.SDK.Data.Serialization.ToJson(this, true));
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to save Atrio settings.");
            }
        }
    }
}
