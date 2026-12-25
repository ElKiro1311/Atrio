using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace Playnite.Atrio
{
    /// <summary>
    /// Optional atrio-theme.yaml file next to theme.yaml. Regular Playnite themes don't have it.
    /// </summary>
    public class AtrioThemeInfo
    {
        public const string FileName = "atrio-theme.yaml";

        public string Description { get; set; }
        public string Family { get; set; }
        public int Order { get; set; } = 100;
        public string View { get; set; }
        public string Sidebar { get; set; }
        public string FilterPanel { get; set; }
        public double? CoverWidth { get; set; }
        public string TitleFont { get; set; }
        public string TextFont { get; set; }
    }

    public class ThemeCard
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public string Author { get; set; }
        public string Description { get; set; }
        public string Family { get; set; }
        public int Order { get; set; }
        public string PreviewPath { get; set; }
        public bool IsCurrent { get; set; }
        public AtrioThemeInfo Info { get; set; }

        public bool SameAs(ThemeCard other)
        {
            return Id == other.Id && Name == other.Name && Author == other.Author && Description == other.Description && Family == other.Family &&
                Order == other.Order && PreviewPath == other.PreviewPath && IsCurrent == other.IsCurrent &&
                Info?.View == other.Info?.View && Info?.Sidebar == other.Info?.Sidebar && Info?.FilterPanel == other.Info?.FilterPanel &&
                Info?.CoverWidth == other.Info?.CoverWidth;
        }
    }

    public class ThemeFamily
    {
        public string Name { get; set; }
        public ObservableCollection<ThemeCard> Themes { get; } = new ObservableCollection<ThemeCard>();
    }

    /// <summary>
    /// The themes of the page of themes. A theme can be copied by hand, so each opening reads them again: once per
    /// opening, and apart from the window after the first time. Only what reads differently is replaced.
    /// </summary>
    public sealed class ThemeShelf
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private readonly Func<List<ThemeCard>> read;
        private bool filled;

        public ThemeShelf(Func<List<ThemeCard>> read)
        {
            this.read = read;
        }

        public ObservableCollection<ThemeFamily> Families { get; } = new ObservableCollection<ThemeFamily>();

        /// <summary>
        /// The page is being opened; told twice in the same opening it reads once. The first time the themes are on
        /// the page when this returns.
        /// </summary>
        public async Task OpenAsync(Func<string> state, PageRefreshGate gate)
        {
            if (!gate.Open())
            {
                return;
            }

            try
            {
                await gate.RefreshAsync(
                    state,
                    () => filled ? Task.Run(read) : Task.FromResult(read()),
                    cards =>
                    {
                        filled = true;
                        Apply(Families, cards);
                    });
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Warn(e, "Failed to read the themes.");
            }
        }

        /// <summary>A card for each theme that can be read; one that can't is left out, not the others.</summary>
        public static List<ThemeCard> Read(IEnumerable<ThemeManifest> themes, string currentTheme, string language)
        {
            var cards = new List<ThemeCard>();
            foreach (var theme in themes)
            {
                try
                {
                    var infoPath = Path.Combine(theme.DirectoryPath, AtrioThemeInfo.FileName);
                    var info = File.Exists(infoPath) ? Playnite.SDK.Data.Serialization.FromYamlFile<AtrioThemeInfo>(infoPath) : null;
                    var isClassic = theme.Id == ThemeManager.DefaultDesktopThemeId;
                    cards.Add(new ThemeCard
                    {
                        Id = theme.Id,
                        Name = isClassic ? ResourceProvider.GetString("LOCAtrioThemeClassic") : theme.Name,
                        Author = theme.Author,
                        Description = Translate(info?.Description) ?? (isClassic ? ResourceProvider.GetString("LOCAtrioThemeClassicDescription") : ResourceProvider.GetString("LOCAtrioThemeThirdParty")),
                        Family = Translate(info?.Family) ?? ResourceProvider.GetString("LOCAtrioThemeFamilyOther"),
                        Order = info?.Order ?? 1000,
                        PreviewPath = GetPreview(theme.DirectoryPath, language),
                        IsCurrent = theme.Id == currentTheme,
                        Info = info
                    });
                }
                catch (Exception e)
                {
                    logger.Error(e, $"Failed to read theme {theme.Name}");
                }
            }

            return cards;
        }

        /// <summary>Puts the cards on screen in their families, keeping the families and cards that read the same.</summary>
        public static void Apply(ObservableCollection<ThemeFamily> shown, List<ThemeCard> cards)
        {
            var families = new List<ThemeFamily>();
            foreach (var group in cards.OrderBy(a => a.Order).GroupBy(a => a.Family))
            {
                var family = shown.FirstOrDefault(a => a.Name == group.Key) ?? new ThemeFamily { Name = group.Key };
                PageRefreshGate.Merge(family.Themes, group.ToList(), (a, b) => a.SameAs(b));
                families.Add(family);
            }

            PageRefreshGate.Merge(shown, families, ReferenceEquals);
        }

        /// <summary>The themes of Atrio point to a translated text, third party ones may just say it.</summary>
        private static string Translate(string text)
        {
            return text?.StartsWith("LOC", StringComparison.Ordinal) == true ? ResourceProvider.GetString(text) : text;
        }

        private static string GetPreview(string themeDir, string language)
        {
            // Atrio's themes bring their preview in several languages: the plain one is in English.
            foreach (var file in new string[] { $"preview.{language?.Split('_')[0]}.jpg", "preview.jpg", "preview.png" })
            {
                var path = Path.Combine(themeDir, file);
                if (File.Exists(path))
                {
                    return path;
                }
            }

            return null;
        }
    }
}
