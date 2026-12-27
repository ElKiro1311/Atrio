using Microsoft.Web.WebView2.Core;
using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using Playnite.Windows;
using System.Windows.Media;

namespace Playnite.WebView
{
    public class WebViewFactory : IWebViewFactory
    {
        private static readonly ILogger logger = LogManager.GetLogger();

        private PlayniteSettings appSettings;
        private WindowsBrowserEnvironment windowsEnvironment;

        public WebViewFactory(PlayniteSettings settings)
        {
            appSettings = settings;
            WindowsCreator = (viewSettings, offscreen) => new WindowsWebView(WindowsEnvironment(), viewSettings, offscreen);
            CefCreator = (viewSettings, offscreen) =>
            {
                CefTools.EnsureInitialized();
                return offscreen
                    ? (IWebView)new OffscreenWebView(viewSettings)
                    : new WebView(viewSettings, appSettings.UseCompositionWebViewRenderer);
            };
        }

        /// <summary>How a store view is made when the browser of Windows serves the stores. Replaced in tests.</summary>
        internal Func<WebViewSettings, bool, IWebView> WindowsCreator { get; set; }

        /// <summary>How a store view is made otherwise (the same as always). Replaced in tests.</summary>
        internal Func<WebViewSettings, bool, IWebView> CefCreator { get; set; }

        /// <summary>Whether the browser of Windows is there. Replaced in tests; null means the real check.</summary>
        internal Func<bool> WindowsAvailability { get; set; }

        /// <summary>
        /// Whether this attempt at a store view goes to the browser that Windows brings: only when it is turned on
        /// in the settings and that browser is there. With the switch off not even the check is made, so nothing
        /// changes and nothing is created; and if the browser goes away, the stores go back to Chromium by
        /// themselves on the next view.
        /// </summary>
        internal bool UseWindowsBrowser =>
            appSettings.StoreWebViewsUseWindowsBrowser && IsAvailable();

        /// <summary>Whether the browser that Windows brings (WebView2) is on this computer.</summary>
        public static bool IsWindowsBrowserAvailable() => CheckWindowsBrowserAvailable();

        // The only part that names the browser of Windows: kept apart and never inlined, so that with the switch
        // off nothing over there is even loaded (naming its exceptions in Create did load it).
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool CheckWindowsBrowserAvailable()
        {
            try
            {
                return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString());
            }
            catch (Exception e) when (e is WebView2RuntimeNotFoundException || e is DllNotFoundException || e is BadImageFormatException)
            {
                return false;
            }
        }

        private bool IsAvailable() => WindowsAvailability?.Invoke() ?? IsWindowsBrowserAvailable();

        private WindowsBrowserEnvironment WindowsEnvironment()
        {
            if (windowsEnvironment == null)
            {
                windowsEnvironment = new WindowsBrowserEnvironment(PlaynitePaths.StoreBrowserPath)
                {
                    OwnerProvider = () => WindowManager.CurrentWindow,
                    Sessions = StoreSessions.Mirror
                };
            }

            return windowsEnvironment;
        }

        private IWebView Create(WebViewSettings settings, bool offscreen)
        {
            StoreSessions.Wait();
            if (!UseWindowsBrowser)
            {
                return CefCreator(settings, offscreen);
            }

            try
            {
                return WindowsCreator(settings, offscreen);
            }
            catch (Exception e)
            {
                // Whatever went wrong (the browser process died, the data folder cannot be created, the runtime
                // on this computer lacks an interface): throw the saved environment away and try once with a new
                // one, so that the next store is not stuck with a dead browser.
                logger.Error(e, "The Windows browser view could not be created; trying again with a new environment.");
                windowsEnvironment?.DiscardEnvironment();
                windowsEnvironment = null;
            }

            try
            {
                return WindowsCreator(settings, offscreen);
            }
            catch (Exception e)
            {
                // The window such a view made is closed by the view itself as it fails. The reason goes to the
                // log, and the store comes up in Chromium.
                logger.Error(e, "The Windows browser view could not be created; the store will use Chromium.");
                windowsEnvironment?.DiscardEnvironment();
                windowsEnvironment = null;
                return CefCreator(settings, offscreen);
            }
        }

        public IWebView CreateOffscreenView()
        {
            return Create(new WebViewSettings(), true);
        }

        public IWebView CreateOffscreenView(WebViewSettings settings)
        {
            return Create(settings, true);
        }

        public IWebView CreateView(int width, int height)
        {
            return Create(
                new WebViewSettings() { WindowWidth = width, WindowHeight = height },
                false);
        }

        public IWebView CreateView(int width, int height, Color background)
        {
            return Create(
                new WebViewSettings() { WindowWidth = width, WindowHeight = height, WindowBackground = background },
                false);
        }

        public IWebView CreateView(WebViewSettings settings)
        {
            return Create(settings, false);
        }
    }
}
