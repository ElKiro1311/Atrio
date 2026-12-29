using Microsoft.Web.WebView2.Core;
using Playnite.SDK;
using System;
using System.Runtime.CompilerServices;
using System.Windows.Media;
using Playnite.Windows;

namespace Playnite.WebView
{
    public class WebViewFactory : IWebViewFactory
    {
        private static readonly ILogger logger = LogManager.GetLogger();

        private WindowsBrowserEnvironment windowsEnvironment;

        public WebViewFactory(PlayniteSettings settings)
        {
            WindowsCreator = (viewSettings, offscreen) => new WindowsWebView(WindowsEnvironment(), viewSettings, offscreen);
        }

        /// <summary>How a store view is made with the browser that Windows brings. Replaced in tests.</summary>
        internal Func<WebViewSettings, bool, IWebView> WindowsCreator { get; set; }

        /// <summary>Whether the browser of Windows is there. Replaced in tests; null means the real check.</summary>
        internal Func<bool> WindowsAvailability { get; set; }

        /// <summary>Whether this attempt at a store view goes to the browser that Windows brings. There is no other.</summary>
        internal bool UseWindowsBrowser => IsAvailable();

        /// <summary>Whether the browser that Windows brings (WebView2) is on this computer.</summary>
        public static bool IsWindowsBrowserAvailable() => CheckWindowsBrowserAvailable();

        // The only part that names the browser of Windows: kept apart and never inlined.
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
                logger.Error(WebViewUnavailable.MissingMessage);
                return new WebViewUnavailable(settings, offscreen);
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
                // Atrio does not close over this: the view that comes up says what is missing and how to install it.
                logger.Error(e, WebViewUnavailable.MissingMessage);
                windowsEnvironment?.DiscardEnvironment();
                windowsEnvironment = null;
                return new WebViewUnavailable(settings, offscreen);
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
