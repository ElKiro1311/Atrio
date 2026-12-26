using Playnite.Atrio;
using Playnite.SDK;
using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Playnite.WebView
{
    /// <summary>
    /// The sessions of the stores when the browser that serves them changes. There is one for the whole program,
    /// while each add-on has a factory of views of its own.
    /// </summary>
    internal static class StoreSessions
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private static readonly Lazy<SessionMirror> mirror = new Lazy<SessionMirror>(
            () => new SessionMirror(new CefCookieJar(), Path.Combine(PlaynitePaths.StoreBrowserPath, "atrio-sesiones.txt")));
        private static Task transfer = Task.CompletedTask;

        public static SessionMirror Mirror => mirror.Value;

        /// <summary>From now on, turning the Windows browser on or off takes the sessions along.</summary>
        public static void Watch(PlayniteSettings settings)
        {
            settings.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PlayniteSettings.StoreWebViewsUseWindowsBrowser))
                {
                    Switched(settings.StoreWebViewsUseWindowsBrowser);
                }
            };
        }

        private static void Switched(bool toWindows)
        {
            if (!WebViewFactory.IsWindowsBrowserAvailable())
            {
                return;
            }

            if (toWindows)
            {
                Mirror.Activate();
            }

            transfer = transfer.ContinueWith(_ => Transfer(toWindows), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        /// <summary>
        /// A view of the Windows browser brings both up to date when it is created and when it closes. The storage of
        /// the pages that sign in with it goes from the browser that was in use to the other one.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Transfer(bool toWindows)
        {
            try
            {
                var environment = new WindowsBrowserEnvironment(PlaynitePaths.StoreBrowserPath) { Sessions = Mirror };
                using (var view = new WindowsWebView(environment, new WebViewSettings(), true))
                {
                    foreach (var origin in PageStorage.Origins)
                    {
                        CopyPageStorage(view, origin, toWindows);
                    }
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Error(e, "Failed to take the sessions of the stores to the other browser.");
            }
        }

        private static void CopyPageStorage(WindowsWebView view, string origin, bool toWindows)
        {
            try
            {
                var items = toWindows
                    ? PageStorage.RunInCefAsync(origin, PageStorage.ReadScript).GetAwaiter().GetResult() as string
                    : view.RunOnBlankPage(origin, PageStorage.ReadScript) as string;
                if (!PageStorage.HasItems(items))
                {
                    return;
                }

                if (toWindows)
                {
                    view.RunOnBlankPage(origin, PageStorage.WriteScript(items));
                }
                else
                {
                    PageStorage.RunInCefAsync(origin, PageStorage.WriteScript(items)).GetAwaiter().GetResult();
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Warn(e, $"Failed to copy the page storage of {origin}.");
            }
        }

        /// <summary>Before a view is made: a change of browser under way finishes first.</summary>
        public static void Wait()
        {
            if (!transfer.IsCompleted && !transfer.Wait(TimeSpan.FromSeconds(30)))
            {
                logger.Warn("The sessions of the stores are still on their way.");
            }
        }

        /// <summary>Before the browser of Atrio closes: what an open page of the Windows browser got new comes back.</summary>
        public static void Flush()
        {
            Wait();
            if (mirror.IsValueCreated)
            {
                SyncOpenViews();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SyncOpenViews()
        {
            try
            {
                WindowsWebView.SyncOpenViews();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Error(e, "Failed to bring back the sessions of the stores.");
            }
        }
    }
}
