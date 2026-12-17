using Playnite.Atrio;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Playnite.Converters
{
    /// <summary>
    /// Loads the icons of the achievements add-on for the pages of Atrio. Its paths carry two markers
    /// that a plain image can't read: "token|path" to refresh a changed file, and "gray:" for locked ones.
    /// </summary>
    public class AchievementIconConverter : IValueConverter
    {
        private const int IconSize = 96;
        private const string GrayPrefix = "gray:";
        private const int KnownLimit = 600;

        // By the whole text: its token changes when the file does.
        private static readonly Dictionary<string, ImageSource> known = new Dictionary<string, ImageSource>();

        public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        {
            var source = value as string;
            if (string.IsNullOrEmpty(source))
            {
                return null;
            }

            var key = source;
            lock (known)
            {
                if (known.TryGetValue(key, out var ready))
                {
                    return ready;
                }
            }

            var separator = source.LastIndexOf('|');
            if (separator >= 0)
            {
                source = source.Substring(separator + 1);
            }

            var gray = source.StartsWith(GrayPrefix, StringComparison.OrdinalIgnoreCase);
            if (gray)
            {
                source = source.Substring(GrayPrefix.Length);
            }

            if (!source.Contains("://") && !Path.IsPathRooted(source))
            {
                source = Path.Combine(PlaynitePaths.ExtensionsDataPath, AtrioInfo.AchievementsPluginId.ToString(), source);
            }

            try
            {
                var image = new BitmapImage();
                image.BeginInit();
                var isLocal = !source.Contains("://");
                if (isLocal)
                {
                    // With an address, Windows looks up the security zone of each file, which takes longer than reading it.
                    image.StreamSource = new MemoryStream(File.ReadAllBytes(source));
                }
                else
                {
                    image.UriSource = new Uri(source);
                }

                image.DecodePixelWidth = IconSize;
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
                image.EndInit();
                if (image.IsDownloading)
                {
                    return image;
                }

                ImageSource result = image;
                if (gray)
                {
                    result = new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0);
                }

                if (result.CanFreeze)
                {
                    result.Freeze();
                }

                if (isLocal && result.IsFrozen)
                {
                    lock (known)
                    {
                        if (known.Count >= KnownLimit)
                        {
                            known.Clear();
                        }

                        known[key] = result;
                    }
                }

                return result;
            }
            catch (Exception e) when (e is IOException || e is UriFormatException || e is NotSupportedException || e is UnauthorizedAccessException)
            {
                return null;
            }
        }

        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture)
        {
            throw new NotSupportedException();
        }
    }
}
