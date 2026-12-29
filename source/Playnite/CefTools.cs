using Playnite.SDK;
using System;

namespace Playnite
{
    /// <summary>
    /// The browser of Atrio (Chromium) is gone: the browser that Windows brings (WebView2) is the only one.
    /// This class stays as a stub so the public face of Playnite.dll does not change for add-ons and themes
    /// that might still name it; nothing here starts a browser any more.
    /// </summary>
    public class CefTools
    {
        private static readonly ILogger logger = LogManager.GetLogger();

        /// <summary>Always false: there is no Chromium to initialize.</summary>
        public static bool IsInitialized => false;

        /// <summary>Kept for callers that used to announce the trace setting. Does nothing now.</summary>
        public static void Prepare(bool traceLogsEnabled)
        {
        }

        /// <summary>Kept for compatibility. There is no bundled Chromium, so this never initializes anything.</summary>
        public static bool EnsureInitialized()
        {
            logger.Debug("The bundled Chromium browser no longer exists; the browser of Windows is used instead.");
            return false;
        }

        /// <summary>Kept for compatibility. Does nothing now.</summary>
        public static void ConfigureCef(bool traceLogsEnabled)
        {
        }

        /// <summary>Kept for compatibility. Does nothing now.</summary>
        public static void Shutdown()
        {
        }
    }
}
