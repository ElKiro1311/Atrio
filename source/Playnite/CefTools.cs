using CefSharp;
using CefSharp.Wpf;
using Playnite.Atrio;
using Playnite.Common;
using Playnite.SDK;
using Playnite.Settings;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Playnite
{
    public class CefTools
    {
        private static ILogger logger = LogManager.GetLogger();
        public static bool IsInitialized { get; private set; }

        public static void ConfigureCef(bool traceLogsEnabled)
        {
            FileSystem.CreateDirectory(PlaynitePaths.BrowserCachePath);
            Atrio.BrowserCaches.Clean(Path.Combine(PlaynitePaths.BrowserCachePath, "Default"), DateTime.UtcNow, pagesToo: true);
            var settings = new CefSettings();
            settings.WindowlessRenderingEnabled = true;

            if (settings.CefCommandLineArgs.ContainsKey("disable-gpu"))
            {
                settings.CefCommandLineArgs.Remove("disable-gpu");
            }

            if (settings.CefCommandLineArgs.ContainsKey("disable-gpu-compositing"))
            {
                settings.CefCommandLineArgs.Remove("disable-gpu-compositing");
            }

            settings.CefCommandLineArgs.Add("disable-gpu", "1");
            settings.CefCommandLineArgs.Add("disable-gpu-compositing", "1");

            // This is needed since Chromium 138 and up automatically de-elevates elevated instances.
            // This however breaks webviews in case Playnite is started as admin.
            // This in unsafe, but we already warn users to not run Playnite as admin with explicit dialog on startup...
            settings.CefCommandLineArgs.Add("do-not-de-elevate");

            // Test builds with ATRIO_SIN_RED=1: keep this browser off the network too (loopback still works).
            foreach (var argument in AtrioInfo.OfflineChromiumArguments())
            {
                settings.CefCommandLineArgs[argument.Key] = argument.Value;
            }

            settings.CachePath = PlaynitePaths.BrowserCachePath;
            settings.PersistSessionCookies = true;
            settings.LogFile = Path.Combine(PlaynitePaths.ConfigRootPath, "cef.log");
            settings.LogSeverity =  traceLogsEnabled ? LogSeverity.Verbose : LogSeverity.Info;
            settings.BrowserSubprocessPath = PlaynitePaths.BrowserProcessExecutablePath;

            IsInitialized = Cef.Initialize(settings, performDependencyCheck: false);
            if (!IsInitialized)
                logger.Error($"CEF failed to initialize: {Cef.GetExitCode()}");
        }

        public static void Shutdown()
        {
            Cef.Shutdown();
            IsInitialized = false;
        }
    }
}
