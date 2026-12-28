using Microsoft.Web.WebView2.Core;
using Playnite.Atrio;
using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Playnite.DesktopApp.Atrio
{
    /// <summary>
    /// The engine of Edge that Windows brings (WebView2) for the browser of Atrio: it plays the videos of the stores
    /// with their sound and carries extensions of Chrome. It has its own folder, apart from the one of the trailers,
    /// because extensions need their own kind of engine.
    /// </summary>
    public static class EdgeBrowser
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private static Task<CoreWebView2Environment> environment;
        private static readonly SemaphoreSlim applying = new SemaphoreSlim(1, 1);

        public static string DataFolder => Path.Combine(PlaynitePaths.ConfigRootPath, "browser", "edge");

        /// <summary>The bench sets it to keep the browser away from the folder of the person.</summary>
        internal static string DataFolderOverride { get; set; }

        /// <summary>Extensions turned off in the bench, or on an engine too old for them.</summary>
        public static bool ExtensionsAvailable { get; private set; }

        public static bool IsAvailable()
        {
            if (Environment.GetEnvironmentVariable("ATRIO_NAVEGADOR_CEF") == "1")
            {
                return false;
            }

            try
            {
                return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString());
            }
            catch (Exception e) when (e is WebView2RuntimeNotFoundException || e is DllNotFoundException || e is BadImageFormatException)
            {
                return false;
            }
        }

        public static Task<CoreWebView2Environment> GetEnvironmentAsync(string language)
        {
            var current = environment;
            if (current == null || current.IsFaulted || current.IsCanceled)
            {
                current = environment = CreateEnvironmentAsync(language);
            }

            return current;
        }

        /// <summary>After its browser process is gone, the next view asks for a new one.</summary>
        internal static void ForgetEnvironment() => environment = null;

        /// <summary>The picture of the sessions of both browsers, as fingerprints.</summary>
        public static string SessionsPicturePath => Path.Combine(DataFolderOverride ?? DataFolder, "atrio-sesiones.txt");

        private static async Task<CoreWebView2Environment> CreateEnvironmentAsync(string language)
        {
            var folder = DataFolderOverride ?? DataFolder;
            var acceptLanguage = LinkBrowsers.GetAcceptLanguage(language);
            BrowserCaches.Clean(Path.Combine(folder, "EBWebView", "Default"), DateTime.UtcNow);
            CoreWebView2EnvironmentOptions options(bool extensions)
            {
                var browserArguments = "--disk-cache-size=" + BrowserCaches.EdgePageCacheBytes;
                var offlineArguments = AtrioInfo.OfflineBrowserArguments();
                if (!string.IsNullOrEmpty(offlineArguments))
                {
                    browserArguments += " " + offlineArguments;
                }

                var created = new CoreWebView2EnvironmentOptions
                {
                    AreBrowserExtensionsEnabled = extensions,
                    AdditionalBrowserArguments = browserArguments
                };
                if (acceptLanguage != null)
                {
                    created.Language = acceptLanguage.Split(',')[0];
                }

                return created;
            }

            try
            {
                var created = await CoreWebView2Environment.CreateAsync(null, folder, options(true));
                ExtensionsAvailable = true;
                return created;
            }
            catch (Exception e) when (e is ArgumentException || e is NotImplementedException || e is System.Runtime.InteropServices.COMException)
            {
                logger.Warn(e, "The engine of Edge doesn't take extensions, the browser goes without them.");
                ExtensionsAvailable = false;
                return await CoreWebView2Environment.CreateAsync(null, folder, options(false));
            }
        }

        /// <summary>
        /// Leaves in the browser the extensions the person turned on, and only those. A new version of one is
        /// loaded again. True when something was added, so the page can load again with it.
        /// </summary>
        public static async Task<bool> ApplyExtensionsAsync(CoreWebView2 core, Func<IEnumerable<string>> wanted, CancellationToken token)
        {
            if (!ExtensionsAvailable || core == null)
            {
                return false;
            }

            await applying.WaitAsync(token);
            try
            {
                return await ApplyLockedAsync(core, wanted(), token);
            }
            finally
            {
                applying.Release();
            }
        }

        private static async Task<bool> ApplyLockedAsync(CoreWebView2 core, IEnumerable<string> wanted, CancellationToken token)
        {
            var added = false;

            var profile = core.Profile;
            var installed = await profile.GetBrowserExtensionsAsync();
            var wantedIds = new HashSet<string>(wanted ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            var state = LoadState();
            foreach (var extension in installed)
            {
                if (!wantedIds.Contains(extension.Id) && BrowserExtensions.Find(extension.Id) != null)
                {
                    try
                    {
                        await extension.RemoveAsync();
                        state.Remove(extension.Id);
                        logger.Info($"Extension {extension.Name} removed from the browser.");
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException))
                    {
                        logger.Error(e, $"Failed to remove the extension {extension.Name}.");
                    }
                }
            }

            foreach (var id in wantedIds)
            {
                string folder;
                try
                {
                    folder = await BrowserExtensions.EnsureAsync(id, core.Environment.BrowserVersionString, token);
                }
                catch (Exception e) when (!token.IsCancellationRequested && !(e is OutOfMemoryException))
                {
                    logger.Error(e, $"Failed to get the extension {id}.");
                    continue;
                }

                if (folder == null)
                {
                    continue;
                }

                var current = installed.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
                if (current != null && state.TryGetValue(id, out var loaded) && string.Equals(loaded, folder, StringComparison.OrdinalIgnoreCase))
                {
                    if (!current.IsEnabled)
                    {
                        await current.EnableAsync(true);
                    }

                    continue;
                }

                try
                {
                    if (current != null)
                    {
                        await current.RemoveAsync();
                    }

                    var loadedNow = await profile.AddBrowserExtensionAsync(folder);
                    state[id] = folder;
                    added = true;
                    logger.Info($"Extension {loadedNow.Name} ({loadedNow.Id}) loaded from {folder}.");
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    logger.Error(e, $"Failed to load the extension {id}.");
                }
            }

            SaveState(state);
            return added;
        }

        private static string StatePath => Path.Combine(DataFolderOverride ?? DataFolder, "atrio-extensiones.txt");

        private static Dictionary<string, string> LoadState()
        {
            var state = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(StatePath))
                {
                    foreach (var line in File.ReadAllLines(StatePath))
                    {
                        var parts = line.Split(new[] { '\t' }, 2);
                        if (parts.Length == 2)
                        {
                            state[parts[0]] = parts[1];
                        }
                    }
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Debug(e, "Failed to read the extensions of the browser.");
            }

            return state;
        }

        private static void SaveState(Dictionary<string, string> state)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StatePath));
                File.WriteAllLines(StatePath, state.Select(a => a.Key + "\t" + a.Value));
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Debug(e, "Failed to save the extensions of the browser.");
            }
        }
    }
}
