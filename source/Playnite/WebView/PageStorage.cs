using CefSharp;
using Newtonsoft.Json;
using Playnite.Atrio;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace Playnite.WebView
{
    /// <summary>
    /// The sites that keep a sign in in the storage of the page (localStorage) instead of in cookies. Their storage is
    /// copied when the browser of the stores changes. The sites are not asked for anything to do it: their address
    /// is answered here with an empty page.
    /// </summary>
    internal static class PageStorage
    {
        public const string BlankPage = "<!doctype html><title>Atrio</title>";

        /// <summary>What reads it all, as JSON.</summary>
        public const string ReadScript = "JSON.stringify(localStorage)";

        public static IEnumerable<string> Origins
        {
            get
            {
                // In test builds (null otherwise) the tests name the sites of their fake store.
                var test = AtrioInfo.GetTestSetting("ATRIO_PAGE_STORAGE_ORIGINS");
                if (!string.IsNullOrEmpty(test))
                {
                    return test.Split(';');
                }

                return new[]
                {
                    "https://connect.ubisoft.com",          // Ubisoft, in the achievements add-on
                    "https://www.dataforazeroth.com",       // Battle.net rarity, in the achievements add-on
                    "https://www.fanatical.com"             // Fanatical
                };
            }
        }

        /// <summary>Adds these items, replacing the ones with the same name. Nothing else goes away.</summary>
        public static string WriteScript(string items) =>
            "(function(d){for(var k in d){localStorage.setItem(k,d[k])}return true})(" + items + ")";

        public static bool HasItems(string json) => !string.IsNullOrEmpty(json) && json != "{}";

        /// <summary>Runs a script on an empty page of that site in the browser of Atrio.</summary>
        public static async Task<object> RunInCefAsync(string origin, string script)
        {
            using (var browser = new CefSharp.OffScreen.ChromiumWebBrowser(automaticallyCreateBrowser: false))
            {
                var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                browser.RequestHandler = new BlankRequestHandler();
                browser.BrowserInitialized += (_, __) => ready.TrySetResult(true);
                browser.LoadingStateChanged += (_, e) =>
                {
                    if (!e.IsLoading && browser.Address?.StartsWith(origin, StringComparison.OrdinalIgnoreCase) == true)
                    {
                        loaded.TrySetResult(true);
                    }
                };

                browser.CreateBrowser();
                await Within(ready.Task);
                browser.Load(origin + "/");
                await Within(loaded.Task);
                var result = await browser.EvaluateScriptAsync(script);
                if (!result.Success)
                {
                    throw new InvalidOperationException("The page storage script failed: " + result.Message);
                }

                return result.Result;
            }
        }

        private static async Task Within(Task task)
        {
            if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(15))) != task)
            {
                throw new TimeoutException("The browser of Atrio did not answer.");
            }
        }

        private class BlankRequestHandler : CefSharp.Handler.RequestHandler
        {
            protected override IResourceRequestHandler GetResourceRequestHandler(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IRequest request, bool isNavigation, bool isDownload, string requestInitiator, ref bool disableDefaultHandling)
            {
                return new BlankResourceRequestHandler();
            }
        }

        private class BlankResourceRequestHandler : CefSharp.Handler.ResourceRequestHandler
        {
            protected override IResourceHandler GetResourceHandler(IWebBrowser chromiumWebBrowser, IBrowser browser, IFrame frame, IRequest request)
            {
                return ResourceHandler.FromString(BlankPage, mimeType: "text/html");
            }
        }
    }
}
