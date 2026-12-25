using Playnite.Atrio;
using Playnite.Common;
using Playnite.SDK;
using System.Windows.Controls;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;

namespace Playnite.DesktopApp.ViewModels
{
    public class AccentSwatch
    {
        public string Color { get; set; }
        public Brush Brush { get; set; }
    }

    public class ThemesViewModel : ObservableObject
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private const string AccentResourceKey = "GlyphColor";
        private const string AccentSoftResourceKey = "HighlightGlyphColor";

        private static readonly string[] accentResources = new string[]
        {
            AccentResourceKey, AccentSoftResourceKey, "GlyphBrush", "HighlightGlyphBrush", "HoverBrush",
            "AtrioPlayBrush", "AtrioPlayHoverBrush", "AtrioPlayTextBrush"
        };

        private static readonly string[] accentColors = new string[]
        {
            "#4F9DFF", "#26BBFF", "#66C0F4", "#22C55E", "#A1CD44", "#F59E0B", "#F97316", "#EF4444", "#EC4899", "#A855F7", "#7C6CFF", "#14B8A6"
        };

        private readonly DesktopAppViewModel main;

        private readonly ThemeShelf shelf;
        private readonly PageRefreshGate gate = new PageRefreshGate();

        public ObservableCollection<ThemeFamily> Families => shelf.Families;

        public List<AccentSwatch> Accents { get; }

        public RelayCommand<ThemeCard> ApplyCommand { get; }
        public RelayCommand<AccentSwatch> SelectAccentCommand { get; }
        public RelayCommand<object> ResetAccentCommand { get; }
        public RelayCommand<object> BrowseThemesCommand { get; }

        public ThemesViewModel(DesktopAppViewModel main)
        {
            this.main = main;
            shelf = new ThemeShelf(() => ThemeShelf.Read(
                ThemeManager.GetAvailableThemes(ApplicationMode.Desktop), main.AppSettings.Theme, Localization.CurrentLanguage));
            Accents = accentColors.Select(a => new AccentSwatch
            {
                Color = a,
                Brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(a))
            }).ToList();

            ApplyCommand = new RelayCommand<ThemeCard>(Apply);
            SelectAccentCommand = new RelayCommand<AccentSwatch>(SelectAccent);
            ResetAccentCommand = new RelayCommand<object>(_ => ResetAccent());
            BrowseThemesCommand = new RelayCommand<object>(_ => main.OpenAddonsCommand.Execute(null));
        }

        /// <summary>
        /// The page is being opened. A theme can be copied by hand: each opening reads them again, once.
        /// </summary>
        public void Refresh()
        {
            _ = shelf.OpenAsync(() => $"{main.AppSettings.Theme}|{Localization.CurrentLanguage}", gate);
        }

        public void Close()
        {
            gate.Hide();
        }

        public void Apply(ThemeCard card)
        {
            if (card == null || card.IsCurrent)
            {
                return;
            }

            var settings = main.AppSettings;
            settings.Theme = card.Id;
            ApplyLayout(settings, card.Info);
            settings.SaveSettings();

            // Only the look changes: there is no reason to sync every store again.
            main.App.Restart(new CmdLineOptions { SkipLibUpdate = true, HideSplashScreen = Atrio.AtrioCaptura.IsActive }, true);
        }

        /// <summary>A theme can come with a preferred layout: that is what makes each variant feel different.</summary>
        public static void ApplyLayout(PlayniteSettings settings, AtrioThemeInfo info)
        {
            if (info == null)
            {
                return;
            }

            if (Enum.TryParse<DesktopView>(info.View, out var view))
            {
                settings.ViewSettings.GamesViewType = view;
            }

            if (Enum.TryParse<Dock>(info.Sidebar, out var sidebar))
            {
                settings.SidebarPosition = sidebar;
            }

            if (Enum.TryParse<Dock>(info.FilterPanel, out var filters))
            {
                settings.FilterPanelPosition = filters;
            }

            if (info.CoverWidth != null)
            {
                settings.GridItemWidth = info.CoverWidth.Value;
            }
        }

        private void SelectAccent(AccentSwatch swatch)
        {
            if (swatch == null)
            {
                return;
            }

            var settings = GameUnifier.Current.Settings;
            settings.AccentColor = swatch.Color;
            settings.Save();
            ApplyAccent(swatch.Color);
        }

        private void ResetAccent()
        {
            var settings = GameUnifier.Current.Settings;
            settings.AccentColor = null;
            settings.Save();
            foreach (var key in accentResources)
            {
                Application.Current.Resources.Remove(key);
            }
        }

        private static Color Mix(Color first, Color second, double amount)
        {
            return Color.FromRgb(
                (byte)(first.R + (second.R - first.R) * amount),
                (byte)(first.G + (second.G - first.G) * amount),
                (byte)(first.B + (second.B - first.B) * amount));
        }

        /// <summary>Loads the fonts a theme ships in its Fonts folder. Nothing gets installed in Windows.</summary>
        public static void ApplyFonts()
        {
            try
            {
                var theme = ThemeManager.CurrentTheme;
                var infoPath = theme == null ? null : Path.Combine(theme.DirectoryPath, AtrioThemeInfo.FileName);
                if (infoPath == null || !File.Exists(infoPath))
                {
                    return;
                }

                var info = Playnite.SDK.Data.Serialization.FromYamlFile<AtrioThemeInfo>(infoPath);
                var folder = new Uri(Path.Combine(theme.DirectoryPath, "Fonts") + Path.DirectorySeparatorChar);
                if (!info.TitleFont.IsNullOrEmpty())
                {
                    Application.Current.Resources["AtrioDisplayFont"] = new FontFamily(folder, "./#" + info.TitleFont);
                }

                if (!info.TextFont.IsNullOrEmpty())
                {
                    Application.Current.Resources["FontFamily"] = new FontFamily(folder, "./#" + info.TextFont);
                }
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to load theme fonts.");
            }
        }

        /// <summary>
        /// Every brush that uses the accent references this color as a dynamic resource,
        /// so changing it recolors the app on the spot, with no restart.
        /// </summary>
        public static void ApplyAccent(string color)
        {
            if (color.IsNullOrEmpty())
            {
                return;
            }

            try
            {
                var accent = (Color)ColorConverter.ConvertFromString(color);
                var soft = Color.FromArgb(0x33, accent.R, accent.G, accent.B);
                var luminance = (0.299 * accent.R + 0.587 * accent.G + 0.114 * accent.B) / 255;
                var resources = Application.Current.Resources;
                resources[AccentResourceKey] = accent;
                resources[AccentSoftResourceKey] = soft;
                resources["GlyphBrush"] = new SolidColorBrush(accent);
                resources["HighlightGlyphBrush"] = new SolidColorBrush(soft);
                resources["HoverBrush"] = new SolidColorBrush(soft);
                resources["AtrioPlayBrush"] = new LinearGradientBrush(accent, Mix(accent, Colors.Black, 0.18), 0);
                resources["AtrioPlayHoverBrush"] = new SolidColorBrush(Mix(accent, Colors.White, 0.18));
                resources["AtrioPlayTextBrush"] = new SolidColorBrush(luminance > 0.62 ? Color.FromRgb(0x0B, 0x0D, 0x12) : Colors.White);
            }
            catch (Exception e)
            {
                logger.Error(e, $"Invalid accent color {color}");
            }
        }
    }
}
