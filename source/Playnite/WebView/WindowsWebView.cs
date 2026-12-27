// Playnite.SDK IWebView on top of the browser that Windows brings (WebView2), without any change in the add-ons.
// It is only used when the experimental switch of the settings is on; otherwise the views are the ones of today.
//
// One STA thread of its own owns every WebView2 object. Callers (the screen thread or any other) post the work
// there and wait. Events and resource callbacks are raised from the thread pool, one after another, so a handler
// can call the view back and wait for the answer.
using System;
using System.Collections.Generic;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Web.WebView2.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.Windows;
using SdkModels = Playnite.SDK.WebViewModels;

namespace Playnite.WebView
{
    internal static class BrowserThread
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private static readonly Lazy<Dispatcher> dispatcher = new Lazy<Dispatcher>(Start);

        public static Dispatcher Dispatcher => dispatcher.Value;
        public static bool IsStarted => dispatcher.IsValueCreated;
        public static bool IsCurrent => dispatcher.IsValueCreated && dispatcher.Value.CheckAccess();

        private static Dispatcher Start()
        {
            Dispatcher result = null;
            var ready = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                result = Dispatcher.CurrentDispatcher;
                // The safety net of this thread: whatever escapes the work posted here is noted and the thread
                // goes on. A dead browser process must not take the whole program down with it.
                result.UnhandledException += (s, e) =>
                {
                    logger.Error(e.Exception, "Browser thread work failed.");
                    e.Handled = true;
                };
                SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(result));
                ready.Set();
                Dispatcher.Run();
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Name = "Atrio browser";
            thread.Start();
            ready.Wait();
            return result;
        }

        public static void Post(Action action) => Dispatcher.BeginInvoke(new Action(() =>
        {
            try
            {
                action();
            }
            catch (Exception e)
            {
                logger.Error(e, "Browser thread work failed.");
            }
        }));

        public static Task<T> Run<T>(Func<Task<T>> work)
        {
            // Asynchronous continuations: what the caller does next never runs on the browser thread.
            var source = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
            Dispatcher.BeginInvoke(new Action(async () =>
            {
                try
                {
                    source.TrySetResult(await work());
                }
                catch (Exception e)
                {
                    source.TrySetException(e);
                }
            }));
            return source.Task;
        }

        public static T Wait<T>(Func<Task<T>> work)
        {
            if (IsCurrent)
            {
                throw new InvalidOperationException("Waiting on the browser thread would never end.");
            }

            return Run(work).GetAwaiter().GetResult();
        }

        public static T Call<T>(Func<T> work) => IsCurrent ? work() : Wait(() => Task.FromResult(work()));

        public static void Call(Action work) => Call(() => { work(); return true; });
    }

    /// <summary>
    /// The one environment of the browser that Windows brings for the store pages: its own data folder (apart from
    /// the one of the links browser, so each keeps its own options), the pages in English and without the graphics
    /// card, like the Chromium of today, and the same weekly cleaning and cache cap as the other browser of Windows.
    /// SmartScreen stays as Windows brings it. Nothing is created until the environment is asked for, which only
    /// happens when the experimental switch is on and this browser is there.
    /// </summary>
    public class WindowsBrowserEnvironment
    {
        private Task<CoreWebView2Environment> environment;

        /// <summary>Window the views belong to, asked on the thread that creates them.</summary>
        public Func<Window> OwnerProvider { get; set; }

        public string DataFolder { get; }

        /// <summary>What keeps these sessions the same as the ones of the browser of Atrio, if anything does.</summary>
        internal Playnite.Atrio.SessionMirror Sessions { get; set; }

        public WindowsBrowserEnvironment(string dataFolder)
        {
            DataFolder = dataFolder;
        }

        // Only on the browser thread.
        internal Task<CoreWebView2Environment> GetEnvironment()
        {
            if (environment == null || environment.IsFaulted || environment.IsCanceled)
            {
                CleanCaches();
                environment = CoreWebView2Environment.CreateAsync(null, DataFolder, CreateOptions());
            }

            return environment;
        }

        /// <summary>Forget the saved environment: its browser process may be gone, so the next view starts a new one.</summary>
        internal void DiscardEnvironment() => environment = null;

        private void CleanCaches()
        {
            // Before the browser of this profile starts, like the other two browsers of Atrio.
            Playnite.Atrio.BrowserCaches.Clean(Path.Combine(DataFolder, "EBWebView", "Default"), DateTime.UtcNow);
        }

        private static CoreWebView2EnvironmentOptions CreateOptions()
        {
            var arguments = "--disable-gpu --disable-gpu-compositing --disk-cache-size=" + Playnite.Atrio.BrowserCaches.EdgePageCacheBytes;
            var offlineArguments = Playnite.Atrio.AtrioInfo.OfflineBrowserArguments();
            if (!string.IsNullOrEmpty(offlineArguments))
            {
                arguments += " " + offlineArguments;
            }

            // In test builds (AtrioInfo.GetTestSetting is null otherwise) the bench adds the arguments that keep
            // the browser on the fake store of the tests: they never reach a published build. They go last: of a
            // switch given twice Chromium takes the last one, so what a test asks for wins over the offline ones.
            var testArguments = Playnite.Atrio.AtrioInfo.GetTestSetting("ATRIO_WV2_ARGS");
            if (!string.IsNullOrEmpty(testArguments))
            {
                arguments += " " + testArguments;
            }

            return new CoreWebView2EnvironmentOptions(arguments)
            {
                // The Chromium of today keeps session cookies and speaks English to the pages of the stores.
                Language = "en-US"
            };
        }
    }

    /// <summary>
    /// Tracks whether the Windows browser was left with no open page and no keep-alive view already created,
    /// so the next view starts a new session life instead of treating dropped session cookies as a sign-out.
    /// </summary>
    internal sealed class BrowserLifeTracker
    {
        private int openViews;
        private bool keepAliveAlive;
        private bool lifeEnded;

        public long Life { get; private set; }

        public bool OnViewOpening()
        {
            var started = lifeEnded || (openViews == 0 && !keepAliveAlive);
            if (started)
            {
                Life++;
                lifeEnded = false;
            }

            openViews++;
            return started;
        }

        public void OnViewClosed()
        {
            if (openViews > 0)
            {
                openViews--;
            }

            if (openViews == 0 && !keepAliveAlive)
            {
                lifeEnded = true;
            }
        }

        public void OnKeepAliveCreated()
        {
            keepAliveAlive = true;
        }

        public void OnKeepAliveClosed()
        {
            keepAliveAlive = false;
            if (openViews == 0)
            {
                lifeEnded = true;
            }
        }
    }

    public class WindowsWebView : IWebView
    {
        private const int LoadTimeout = 20000;      // the same as the Chromium view
        private static readonly IntPtr messageOnlyParent = new IntPtr(-3);
        private static readonly ILogger logger = LogManager.GetLogger();

        // Fanatical sends a message the CefSharp way: without this its script would throw.
        private const string CefSharpShim =
            "window.CefSharp=window.CefSharp||{PostMessage:function(m){window.chrome.webview.postMessage(m)}," +
            "BindObjectAsync:function(){return Promise.resolve()}};";

        private class Waiter
        {
            public readonly TaskCompletionSource<bool> Done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            public bool Armed;      // a navigation started after this wait was asked for
        }

        private readonly WindowsBrowserEnvironment factory;
        private readonly WebViewSettings settings;
        private readonly bool offscreen;
        private CoreWebView2Controller controller;
        private CoreWebView2 core;
        private volatile bool disposed;
        private volatile bool canRunScript;
        private bool blankPages;        // browser thread only

        // Browser thread only.
        private readonly List<Waiter> waiters = new List<Waiter>();
        private readonly Dictionary<string, CoreWebView2WebResourceContext> contexts = new Dictionary<string, CoreWebView2WebResourceContext>();
        private ulong navigationId;
        private bool loading;
        private bool pendingNavigate;
        private bool hasNavigated;
        private Task eventTail = Task.CompletedTask;
        private Task resourceTail = Task.CompletedTask;

        // Browser thread only.
        private static readonly List<WindowsWebView> open = new List<WindowsWebView>();
        private static readonly BrowserLifeTracker lifeTracker = new BrowserLifeTracker();
        private const int KeepAliveSeconds = 30;
        private static CoreWebView2Controller keepAliveController;
        private static bool creatingKeepAlive;
        private static DispatcherTimer keepAliveTimer;
        private static bool shuttingDown;

        private WindowsWebViewWindow window;
        private volatile string lastAddress = string.Empty;
        private IntPtr surface;     // browser thread: the window that holds the browser, moved into the screen window

        public event EventHandler NavigationChanged;
        public event EventHandler<WebViewLoadingChangedEventArgs> LoadingChanged;
        public bool CanExecuteJavascriptInMainFrame => canRunScript;
        public Window WindowHost => window;

        internal WindowsWebView(WindowsBrowserEnvironment factory, WebViewSettings settings, bool offscreen)
        {
            this.factory = factory;
            this.settings = settings;
            this.offscreen = offscreen;
            if (!offscreen)
            {
                CreateWindow();
            }

            try
            {
                BrowserThread.Wait(InitializeAsync);
            }
            catch
            {
                // The window was created already: do not leave it standing when the browser cannot start.
                try
                {
                    window?.Close();
                }
                catch (Exception)
                {
                }

                throw;
            }
        }

        private async Task<bool> InitializeAsync()
        {
            var environment = await factory.GetEnvironment();
            // With a window: the browser lives in a window of this thread, which is later moved into the screen window.
            if (!offscreen)
            {
                surface = NativeChildWindow.Create(messageOnlyParent, 1366, 768);
            }

            controller = await environment.CreateCoreWebView2ControllerAsync(offscreen ? messageOnlyParent : surface);
            controller.Bounds = new System.Drawing.Rectangle(0, 0, 1366, 768);      // the size of the Chromium off-screen view
            core = controller.CoreWebView2;
            // With no other page open and no keep-alive controller already alive, the browser may have dropped its
            // session cookies even if a keep-alive view was still being created.
            StopKeepAliveTimer();
            lifeTracker.OnViewOpening();
            open.Add(this);
            EnsureKeepAliveLater(environment);

            var options = core.Settings;
            // The Chromium view only honours this setting off screen.
            options.IsScriptEnabled = !offscreen || settings.JavaScriptEnabled;
            if (!string.IsNullOrWhiteSpace(settings.UserAgent))
            {
                options.UserAgent = settings.UserAgent;
            }

            options.IsPasswordAutosaveEnabled = false;
            options.IsGeneralAutofillEnabled = false;
            options.IsStatusBarEnabled = false;
            // SmartScreen stays as Windows brings it.
            options.AreDefaultScriptDialogsEnabled = !offscreen;

            // Test builds keep what a page downloads in the folder of the test.
            var downloads = Playnite.Atrio.AtrioInfo.GetTestSetting("ATRIO_WV2_DOWNLOADS");
            if (!string.IsNullOrEmpty(downloads))
            {
                core.Profile.DefaultDownloadFolderPath = downloads;
            }

            core.NavigationStarting += OnNavigationStarting;
            core.ContentLoading += (s, e) => canRunScript = true;
            core.NavigationCompleted += OnNavigationCompleted;
            core.SourceChanged += OnSourceChanged;
            core.ProcessFailed += (s, e) =>
            {
                logger.Error("The browser process failed: " + e.ProcessFailedKind);
                CompleteWaiters(all: true);
            };
            core.DocumentTitleChanged += (s, e) =>
            {
                var title = core.DocumentTitle;
                window?.Dispatcher.BeginInvoke(new Action(() => window.Title = string.IsNullOrEmpty(title) ? "Atrio" : string.Format("{0} - {1}", title, "Atrio")));
            };
            // Like the Chromium of today: a page opens a window only for something the person did, and only in a view
            // that has a window of its own.
            core.NewWindowRequested += (s, e) => e.Handled = offscreen || !e.IsUserInitiated;
            RefuseWhatTheChromiumViewRefuses();

            if (settings.ResourceLoadedCallback != null && settings.PassResourceContentStreamToCallback)
            {
                // GetContentAsync loses the body when the page moves on right after reading it (Big Fish gets an empty
                // list). The response is held before the page receives it, and the body copied, as CEF does today.
                core.GetDevToolsProtocolEventReceiver("Fetch.requestPaused").DevToolsProtocolEventReceived += OnPaused;
                await core.CallDevToolsProtocolMethodAsync("Fetch.enable", "{\"patterns\":[{\"requestStage\":\"Response\"}]}");
            }
            else if (settings.ResourceLoadedCallback != null)
            {
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += (s, e) => contexts[e.Request.Uri] = e.ResourceContext;
                core.WebResourceResponseReceived += OnResponse;
            }

            await core.AddScriptToExecuteOnDocumentCreatedAsync(CefSharpShim);
            // Before the first page: what this browser lacks reaches it.
            await SyncSessionsAsync();
            return true;
        }

        // The Chromium view of today answers no to all of this by itself. The browser of Windows would ask in a box that
        // may be in a view nobody sees. Downloads need nothing: both save them in the Downloads folder.
        private void RefuseWhatTheChromiumViewRefuses()
        {
            core.PermissionRequested += (s, e) => e.State = CoreWebView2PermissionState.Deny;
            IfTheBrowserHasIt(() => core.BasicAuthenticationRequested += (s, e) => e.Cancel = true);
            // Opening another program from a page (a "something://" address).
            IfTheBrowserHasIt(() => core.LaunchingExternalUriScheme += (s, e) => e.Cancel = true);
        }

        private static void IfTheBrowserHasIt(Action subscribe)
        {
            try
            {
                subscribe();
            }
            catch (Exception e) when (e is NotImplementedException || e is InvalidCastException)
            {
                logger.Warn("This version of the browser of Windows is too old for part of the store views: " + e.Message);
            }
        }

        // ---------------------------------------------------------------- sessions

        // Browser thread only.
        private async Task SyncSessionsAsync()
        {
            if (factory.Sessions == null || core == null)
            {
                return;
            }

            try
            {
                await factory.Sessions.SyncAsync(new WindowsCookieJar(core.CookieManager), (lifeTracker.Life << 32) | core.BrowserProcessId);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // The browser process may be gone: the view goes on without it.
                logger.Warn(e, "Failed to pass the sessions of the view.");
            }
        }

        /// <summary>Before the program closes: what the pages still open got new goes to the browser of Atrio.</summary>
        internal static void SyncOpenViews()
        {
            if (BrowserThread.IsStarted && !BrowserThread.IsCurrent)
            {
                // One is enough: they all have the same cookies.
                BrowserThread.Wait(async () =>
                {
                    var view = open.LastOrDefault();
                    if (view != null)
                    {
                        await view.SyncSessionsAsync();
                    }

                    return true;
                });
            }
        }

        /// <summary>Closes the hidden keep-alive view immediately so shutdown is never delayed.</summary>
        internal static void ReleaseKeepAlive()
        {
            if (!BrowserThread.IsStarted)
            {
                return;
            }

            BrowserThread.Call(() =>
            {
                shuttingDown = true;
                CloseKeepAlive();
            });
        }

        private static void EnsureKeepAliveLater(CoreWebView2Environment environment)
        {
            if (keepAliveController != null || creatingKeepAlive || shuttingDown)
            {
                return;
            }

            creatingKeepAlive = true;
            BrowserThread.Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(async () =>
            {
                try
                {
                    if (shuttingDown || keepAliveController != null)
                    {
                        return;
                    }

                    var created = await environment.CreateCoreWebView2ControllerAsync(messageOnlyParent);
                    if (shuttingDown || keepAliveController != null)
                    {
                        created.Close();
                    }
                    else
                    {
                        created.IsVisible = false;
                        keepAliveController = created;
                        lifeTracker.OnKeepAliveCreated();
                        if (open.Count == 0)
                        {
                            StartKeepAliveTimer();
                        }
                    }
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    logger.Warn(e, "Could not create the keep-alive view for the Windows browser.");
                }
                finally
                {
                    creatingKeepAlive = false;
                }
            }));
        }

        private static void StopKeepAliveTimer()
        {
            keepAliveTimer?.Stop();
        }

        private static void StartKeepAliveTimer()
        {
            if (shuttingDown || keepAliveController == null)
            {
                return;
            }

            if (keepAliveTimer == null)
            {
                keepAliveTimer = new DispatcherTimer(DispatcherPriority.Background, BrowserThread.Dispatcher)
                {
                    Interval = TimeSpan.FromSeconds(KeepAliveSeconds)
                };
                keepAliveTimer.Tick += (s, e) =>
                {
                    keepAliveTimer.Stop();
                    if (open.Count == 0)
                    {
                        CloseKeepAlive();
                    }
                };
            }

            keepAliveTimer.Stop();
            keepAliveTimer.Start();
        }

        private static void CloseKeepAlive()
        {
            StopKeepAliveTimer();
            var controller = keepAliveController;
            keepAliveController = null;
            lifeTracker.OnKeepAliveClosed();
            try
            {
                controller?.Close();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Warn(e, "Could not close the keep-alive view for the Windows browser.");
            }
        }

        /// <summary>Runs a script on an empty page of that site, without asking the network for it.</summary>
        internal object RunOnBlankPage(string origin, string script)
        {
            BrowserThread.Call(() =>
            {
                if (blankPages)
                {
                    return;
                }

                blankPages = true;
                core.AddWebResourceRequestedFilter("*", CoreWebView2WebResourceContext.All);
                core.WebResourceRequested += (_, e) => e.Response = core.Environment.CreateWebResourceResponse(
                    new MemoryStream(System.Text.Encoding.UTF8.GetBytes(PageStorage.BlankPage)), 200, "OK", "Content-Type: text/html");
            });
            NavigateAndWait(origin + "/");
            var result = EvaluateScriptAsync(script).GetAwaiter().GetResult();
            if (!result.Success)
            {
                throw new InvalidOperationException("The page storage script failed: " + result.Message);
            }

            return result.Result;
        }

        // ---------------------------------------------------------------- navigation

        private void OnNavigationStarting(object sender, CoreWebView2NavigationStartingEventArgs e)
        {
            if (e.IsRedirected)
            {
                return;
            }

            navigationId = e.NavigationId;
            pendingNavigate = false;
            hasNavigated = true;
            canRunScript = false;
            waiters.ForEach(a => a.Armed = true);
            if (!loading)
            {
                loading = true;
                RaiseLoading(true, null);
            }
        }

        private async void OnNavigationCompleted(object sender, CoreWebView2NavigationCompletedEventArgs e)
        {
            try
            {
                // Another navigation took over (a script redirect, or a second Navigate): that one will end.
                if (e.NavigationId != navigationId || (pendingNavigate && e.WebErrorStatus == CoreWebView2WebErrorStatus.OperationCanceled))
                {
                    return;
                }

                // A page that redirects by script while it loads is one single load for the Chromium of today. A round trip
                // to the page lets that second navigation be announced first.
                try
                {
                    await core.ExecuteScriptAsync("0");
                }
                catch (Exception error)
                {
                    // The browser process may have died while loading: note it and still release whoever waits below.
                    if (!disposed)
                    {
                        logger.Error(error, "Could not run a script after navigation.");
                    }
                }

                if (disposed || e.NavigationId != navigationId)
                {
                    return;
                }

                loading = false;
                canRunScript = true;
                var callbacks = resourceTail;
                CompleteWaiters(all: false);
                RaiseLoading(false, callbacks);
                // A sign in reaches the browser of Atrio without waiting for the view to close.
                await SyncSessionsAsync();
            }
            catch (Exception error)
            {
                // An async void handler has nobody to catch it: whatever fails here, the waiter is let go the same.
                if (!disposed)
                {
                    logger.Error(error, "Navigation did not complete cleanly.");
                    if (e.NavigationId == navigationId)
                    {
                        loading = false;
                        CompleteWaiters(all: false);
                    }
                }
            }
        }

        private void OnSourceChanged(object sender, CoreWebView2SourceChangedEventArgs e)
        {
            var address = lastAddress = core.Source;
            window?.Dispatcher.BeginInvoke(new Action(() => window.AddressBox.Text = address));
            if (!e.IsNewDocument)
            {
                // Same page, another fragment or history entry: nothing else will arrive.
                if (pendingNavigate)
                {
                    pendingNavigate = false;
                    CompleteWaiters(all: true);
                }

                if (!loading)
                {
                    RaiseLoading(true, null);
                    RaiseLoading(false, null);
                }
            }
        }

        private void CompleteWaiters(bool all)
        {
            foreach (var waiter in waiters.Where(a => all || a.Armed).ToList())
            {
                waiters.Remove(waiter);
                waiter.Done.TrySetResult(true);
            }
        }

        private void RaiseLoading(bool isLoading, Task after)
        {
            eventTail = eventTail.ContinueWith(_ =>
            {
                after?.Wait(5000);
                if (disposed)
                {
                    return;
                }

                try
                {
                    LoadingChanged?.Invoke(this, new WebViewLoadingChangedEventArgs { IsLoading = isLoading });
                    NavigationChanged?.Invoke(this, new EventArgs());
                }
                catch (Exception e)
                {
                    logger.Error(e, "Web view loading handler failed.");
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        private Waiter StartNavigation(string url)
        {
            var waiter = new Waiter();
            if (disposed)
            {
                waiter.Done.TrySetResult(false);
                return waiter;
            }

            waiters.Add(waiter);
            pendingNavigate = true;
            hasNavigated = true;
            try
            {
                core.Navigate(Uri.TryCreate(url, UriKind.Absolute, out _) ? url : "http://" + url);
            }
            catch (ArgumentException e)
            {
                logger.Error(e, "Bad address.");
                pendingNavigate = false;
                waiters.Remove(waiter);
                waiter.Done.TrySetResult(false);
            }

            return waiter;
        }

        public void Navigate(string url)
        {
            BrowserThread.Call(() => StartNavigation(url));
        }

        public void NavigateAndWait(string url)
        {
            var waiter = BrowserThread.Call(() => StartNavigation(url));
            if (!waiter.Done.Task.Wait(LoadTimeout))
            {
                BrowserThread.Call(() => { waiters.Remove(waiter); });
            }
        }

        public string GetCurrentAddress()
        {
            return BrowserThread.Call(() => disposed ? lastAddress : hasNavigated ? core.Source : string.Empty);
        }

        // ---------------------------------------------------------------- page

        // An add-on can still be asking when the view is gone (GOG, from a late LoadingChanged): today that
        // throws inside an "async void" handler and takes the whole program down. Here the answer is empty.
        private Task<T> OnPage<T>(Func<Task<T>> work, T gone)
        {
            return BrowserThread.Run(async () =>
            {
                if (disposed)
                {
                    return gone;
                }

                try
                {
                    return await work();
                }
                catch (Exception) when (disposed)
                {
                    return gone;
                }
            });
        }

        private Task<string> StringFromPage(string expression) => OnPage(async () =>
            JsonConvert.DeserializeObject<string>(await core.ExecuteScriptAsync(expression)) ?? string.Empty, string.Empty);

        public Task<string> GetPageTextAsync() => StringFromPage("document.body ? document.body.innerText : ''");

        public string GetPageText() => GetPageTextAsync().GetAwaiter().GetResult();

        public Task<string> GetPageSourceAsync() => StringFromPage(
            "(function(){var d=document;return (d.doctype?new XMLSerializer().serializeToString(d.doctype):'')+" +
            "(d.documentElement?d.documentElement.outerHTML:'')})()");

        public string GetPageSource() => GetPageSourceAsync().GetAwaiter().GetResult();

        public Task<JavaScriptEvaluationResult> EvaluateScriptAsync(string script)
        {
            return OnPage(async () =>
            {
                // The DevTools protocol, unlike ExecuteScriptAsync, says whether the script failed.
                // awaitPromise: the view of today hands over the value of a promise, not the promise.
                string json;
                try
                {
                    json = await core.CallDevToolsProtocolMethodAsync("Runtime.evaluate",
                        JsonConvert.SerializeObject(new { expression = script, returnByValue = true, awaitPromise = true }));
                }
                catch (ArgumentException)
                {
                    // A value that cannot be copied out ("window"): today that is a success with nothing in it.
                    return new JavaScriptEvaluationResult { Success = true };
                }
                var answer = JObject.Parse(json);
                var error = answer["exceptionDetails"];
                if (error != null)
                {
                    var text = (string)error["exception"]?["description"] ?? (string)error["text"];
                    return new JavaScriptEvaluationResult
                    {
                        Success = false,
                        Message = text + " @ " + (string)error["url"] + ":" + ((int?)error["lineNumber"] ?? 0)
                    };
                }

                var result = (JObject)answer["result"];
                return new JavaScriptEvaluationResult { Success = true, Result = ToClr(result) };
            }, new JavaScriptEvaluationResult { Success = false, Message = "The view is disposed." });
        }

        // The same .NET types CefSharp hands to the add-ons.
        private static object ToClr(JObject result)
        {
            if ((string)result["unserializableValue"] is string special)
            {
                return special == "NaN" ? double.NaN : special == "Infinity" ? double.PositiveInfinity :
                    special == "-Infinity" ? double.NegativeInfinity : (object)special;
            }

            return result["value"] == null ? null : ToClr(result["value"]);
        }

        private static object ToClr(JToken token)
        {
            switch (token.Type)
            {
                case JTokenType.Integer:
                    var number = (long)token;
                    return number >= int.MinValue && number <= int.MaxValue ? (object)(int)number : (double)number;
                case JTokenType.Float:
                    return (double)token;
                case JTokenType.Boolean:
                    return (bool)token;
                case JTokenType.String:
                    return (string)token;
                case JTokenType.Date:
                    return (DateTime)token;
                case JTokenType.Array:
                    return token.Select(ToClr).ToList();
                case JTokenType.Object:
                    var map = (IDictionary<string, object>)new ExpandoObject();
                    foreach (var property in (JObject)token)
                    {
                        map[property.Key] = ToClr(property.Value);
                    }

                    return map;
                default:
                    return null;
            }
        }

        // ---------------------------------------------------------------- cookies

        private Task<List<CoreWebView2Cookie>> AllCookies() => core.CookieManager.GetCookiesAsync(null);

        public List<HttpCookie> GetCookies()
        {
            return OnPage(async () => (await AllCookies()).Select(a => new HttpCookie
            {
                Name = a.Name,
                Value = a.Value,
                Domain = a.Domain,
                Path = a.Path,
                Expires = a.IsSession ? (DateTime?)null : a.Expires.ToLocalTime(),    // as the view of today
                HttpOnly = a.IsHttpOnly,
                Secure = a.IsSecure,
                SameSite = a.SameSite == CoreWebView2CookieSameSiteKind.Strict ? CookieSameSite.StrictMode :
                    a.SameSite == CoreWebView2CookieSameSiteKind.Lax ? CookieSameSite.LaxMode : CookieSameSite.NoRestriction,
                Priority = CookiePriority.Medium
            }).ToList(), new List<HttpCookie>()).GetAwaiter().GetResult();
        }

        private void DeleteWhere(Func<CoreWebView2Cookie, bool> match)
        {
            OnPage(async () =>
            {
                foreach (var cookie in (await AllCookies()).Where(match))
                {
                    core.CookieManager.DeleteCookie(cookie);
                }

                await AllCookies();     // returns once the deletions are done
                await SyncSessionsAsync();
                return true;
            }, false).GetAwaiter().GetResult();
        }

        public void DeleteDomainCookies(string domain) => DeleteWhere(a => a.Domain == domain);

        public void DeleteDomainCookiesRegex(string domainRegex) =>
            DeleteWhere(a => Regex.IsMatch(a.Domain, domainRegex) || a.Domain == domainRegex);

        public void DeleteCookies(string url, string name)
        {
            if (string.IsNullOrEmpty(url))
            {
                DeleteWhere(a => string.IsNullOrEmpty(name) || a.Name == name);
                return;
            }

            var address = new Uri(url);
            var host = address.Host;
            // With a name, the Chromium of today only deletes what would be sent to that address, path included.
            bool Sent(string path) => address.AbsolutePath == path || address.AbsolutePath.StartsWith(path.TrimEnd('/') + "/");
            DeleteWhere(a => string.IsNullOrEmpty(name)
                ? a.Domain == host                                  // only the host cookies
                : a.Name == name && Sent(a.Path) && (a.Domain == host || a.Domain == "." + host ||
                                     (a.Domain.StartsWith(".") && host.EndsWith(a.Domain))));
        }

        private void Store(string name, string value, string domain, string url, string path, DateTime? expires,
            bool httpOnly, bool secure, CookieSameSite sameSite)
        {
            OnPage(async () =>
            {
                try
                {
                    var host = string.IsNullOrEmpty(url) ? null : new Uri(url).Host;
                    // Chromium makes a domain cookie when a domain is given, and a host cookie when it isn't.
                    var target = string.IsNullOrEmpty(domain) ? host : domain.StartsWith(".") ? domain : "." + domain;
                    // Chromium refuses a cookie for a domain the address does not belong to.
                    var bare = target?.TrimStart('.');
                    if (host != null && bare != null && host != bare && !host.EndsWith("." + bare))
                    {
                        logger.Error("Cookie refused: the address does not belong to " + target);
                        return true;
                    }

                    var cookie = core.CookieManager.CreateCookie(name, value ?? string.Empty, target, string.IsNullOrEmpty(path) ? "/" : path);
                    if (expires != null && expires.Value != default(DateTime))
                    {
                        cookie.Expires = expires.Value;
                    }

                    cookie.IsHttpOnly = httpOnly;
                    cookie.IsSecure = secure;
                    if (sameSite == CookieSameSite.StrictMode)
                    {
                        cookie.SameSite = CoreWebView2CookieSameSiteKind.Strict;
                    }
                    else if (sameSite == CookieSameSite.NoRestriction && secure)
                    {
                        cookie.SameSite = CoreWebView2CookieSameSiteKind.None;
                    }

                    core.CookieManager.AddOrUpdateCookie(cookie);
                    await AllCookies();
                    await SyncSessionsAsync();
                }
                catch (ArgumentException e)
                {
                    logger.Error(e, "Cookie refused.");      // CEF refuses it in silence
                }

                return true;
            }, false).GetAwaiter().GetResult();
        }

        public void SetCookies(string url, string domain, string name, string value, string path, DateTime expires) =>
            Store(name, value, domain, url, path, expires, false, false, CookieSameSite.Unspecified);

        public void SetCookies(string url, HttpCookie cookie) =>
            Store(cookie.Name, cookie.Value, cookie.Domain, url, cookie.Path, cookie.Expires, cookie.HttpOnly, cookie.Secure, cookie.SameSite);

        // ---------------------------------------------------------------- resources

        private static bool IsRedirect(int status) => status == 301 || status == 302 || status == 303 || status == 307 || status == 308;

        private void OnResponse(object sender, CoreWebView2WebResourceResponseReceivedEventArgs e)
        {
            // The view of today only reports where a redirect ends, not each hop.
            if (IsRedirect(e.Response.StatusCode))
            {
                return;
            }

            var request = new SdkModels.Request
            {
                Method = e.Request.Method,
                Url = e.Request.Uri,
                ResourceType = TypeOf(e.Request.Uri),
                Headers = new Dictionary<string, string>()
            };
            foreach (var header in e.Request.Headers)
            {
                request.Headers[header.Key] = header.Value;
            }

            var response = NewResponse(e.Response.StatusCode, e.Response.ReasonPhrase, e.Response.Headers, out var length);
            Deliver(request, response, null, length);
        }

        private async void OnPaused(object sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs e)
        {
            string id = null;
            try
            {
                var data = JObject.Parse(e.ParameterObjectAsJson);
                id = (string)data["requestId"];
                var status = (int?)data["responseStatusCode"] ?? 0;
                if (status == 0 || IsRedirect(status))
                {
                    return;
                }

                var request = new SdkModels.Request
                {
                    Method = (string)data["request"]["method"],
                    Url = (string)data["request"]["url"],
                    ResourceType = TypeOfProtocol((string)data["resourceType"]),
                    Headers = new Dictionary<string, string>()
                };
                foreach (var header in (JObject)data["request"]["headers"])
                {
                    request.Headers[header.Key] = (string)header.Value;
                }

                var headers = (data["responseHeaders"] ?? new JArray())
                    .Select(a => new KeyValuePair<string, string>((string)a["name"], (string)a["value"]));
                var response = NewResponse(status, (string)data["responseStatusText"], headers, out var length);

                MemoryStream body = null;
                if (Wanted(request, response))
                {
                    body = new MemoryStream();      // the position stays at the end, as the CEF filter leaves it
                    try
                    {
                        var answer = JObject.Parse(await core.CallDevToolsProtocolMethodAsync("Fetch.getResponseBody",
                            JsonConvert.SerializeObject(new { requestId = id })));
                        var bytes = (bool)answer["base64Encoded"]
                            ? Convert.FromBase64String((string)answer["body"])
                            : System.Text.Encoding.UTF8.GetBytes((string)answer["body"]);
                        body.Write(bytes, 0, bytes.Length);
                    }
                    catch (Exception error) when (error is COMException || error is ArgumentException)
                    {
                        logger.Warn("No body for " + request.Url + ": " + error.Message);
                    }
                }

                Deliver(request, response, body, body?.Length ?? length);
            }
            catch (Exception error)
            {
                logger.Error(error, "Web view response could not be read.");
            }
            finally
            {
                // The page waits for this answer whatever happened above.
                if (id != null && !disposed)
                {
                    try
                    {
                        await core.CallDevToolsProtocolMethodAsync("Fetch.continueRequest", JsonConvert.SerializeObject(new { requestId = id }));
                    }
                    catch (Exception error)
                    {
                        logger.Warn("Request not continued: " + error.Message);
                    }
                }
            }
        }

        private bool Wanted(SdkModels.Request request, SdkModels.Response response)
        {
            try
            {
                return settings.ShouldPassResourceContentFunc == null ||
                    settings.ShouldPassResourceContentFunc(new ShouldPassResourceContentFuncArgs(request, response));
            }
            catch (Exception error)
            {
                logger.Error(error, "Web view resource filter failed.");
                return false;
            }
        }

        private static SdkModels.Response NewResponse(int status, string text, IEnumerable<KeyValuePair<string, string>> headers, out long length)
        {
            var response = new SdkModels.Response { StatusCode = status, StatusText = text, Headers = new Dictionary<string, string>() };
            length = 0;
            foreach (var header in headers)
            {
                response.Headers[header.Key] = header.Value;
                if (header.Key.Equals("content-type", StringComparison.OrdinalIgnoreCase))
                {
                    var parts = header.Value.Split(';');
                    response.MimeType = parts[0].Trim();
                    var charset = parts.Skip(1).Select(a => a.Trim()).FirstOrDefault(a => a.StartsWith("charset=", StringComparison.OrdinalIgnoreCase));
                    response.Charset = charset?.Substring(8).Trim('"') ?? string.Empty;
                }
                else if (header.Key.Equals("content-length", StringComparison.OrdinalIgnoreCase))
                {
                    long.TryParse(header.Value, out length);
                }
            }

            return response;
        }

        private void Deliver(SdkModels.Request request, SdkModels.Response response, MemoryStream body, long length)
        {
            resourceTail = resourceTail.ContinueWith(_ =>
            {
                var args = new WebViewResourceLoadedCallback(request, response, SdkModels.UrlRequestStatus.Success, length)
                {
                    ResponseContent = body
                };
                try
                {
                    if (!disposed)
                    {
                        settings.ResourceLoadedCallback(args);
                    }
                }
                catch (Exception error)
                {
                    logger.Error(error, "Web view resource callback failed.");
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        private static SdkModels.ResourceType TypeOfProtocol(string type)
        {
            switch (type)
            {
                case "Document": return SdkModels.ResourceType.MainFrame;
                case "Stylesheet": return SdkModels.ResourceType.Stylesheet;
                case "Script": return SdkModels.ResourceType.Script;
                case "Image": return SdkModels.ResourceType.Image;
                case "Font": return SdkModels.ResourceType.FontResource;
                case "Media": return SdkModels.ResourceType.Media;
                case "XHR":
                case "Fetch":
                case "EventSource": return SdkModels.ResourceType.Xhr;
                case "Ping": return SdkModels.ResourceType.Ping;
                case "CSPViolationReport": return SdkModels.ResourceType.CspReport;
                default: return SdkModels.ResourceType.SubResource;
            }
        }

        private SdkModels.ResourceType TypeOf(string uri)
        {
            contexts.TryGetValue(uri, out var context);
            switch (context)
            {
                case CoreWebView2WebResourceContext.Document: return SdkModels.ResourceType.MainFrame;
                case CoreWebView2WebResourceContext.Stylesheet: return SdkModels.ResourceType.Stylesheet;
                case CoreWebView2WebResourceContext.Script: return SdkModels.ResourceType.Script;
                case CoreWebView2WebResourceContext.Image: return SdkModels.ResourceType.Image;
                case CoreWebView2WebResourceContext.Font: return SdkModels.ResourceType.FontResource;
                case CoreWebView2WebResourceContext.Media: return SdkModels.ResourceType.Media;
                case CoreWebView2WebResourceContext.XmlHttpRequest:
                case CoreWebView2WebResourceContext.Fetch:
                case CoreWebView2WebResourceContext.EventSource: return SdkModels.ResourceType.Xhr;
                case CoreWebView2WebResourceContext.Ping: return SdkModels.ResourceType.Ping;
                case CoreWebView2WebResourceContext.CspViolationReport: return SdkModels.ResourceType.CspReport;
                default: return SdkModels.ResourceType.SubResource;
            }
        }

        // ---------------------------------------------------------------- window

        private void CreateWindow()
        {
            window = new WindowsWebViewWindow();
            var owner = factory.OwnerProvider?.Invoke();
            if (owner != null && owner.IsVisible)
            {
                window.Owner = owner;
            }

            if (settings.WindowWidth > 0)
            {
                window.Width = settings.WindowWidth;
            }

            if (settings.WindowHeight > 0)
            {
                window.Height = settings.WindowHeight;
            }

            window.PanelContent.Background = new SolidColorBrush(settings.WindowBackground);
            var host = window.BrowserHost;

            host.Created += handle => BrowserThread.Post(() =>
            {
                if (disposed || controller == null)
                {
                    return;
                }

                // WebView2 refuses a parent window of another thread (0x80070578), so it is Windows that moves ours.
                if (NativeChildWindow.SetParent(surface, handle) == IntPtr.Zero)
                {
                    logger.Error("The browser could not enter the window: " + Marshal.GetLastWin32Error());
                }

                controller.NotifyParentWindowPositionChanged();
                controller.IsVisible = true;
                controller.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
            });
            host.Resized += (width, height) => BrowserThread.Post(() =>
            {
                if (!disposed && controller != null && width > 0 && height > 0)
                {
                    NativeChildWindow.MoveWindow(surface, 0, 0, width, height, false);
                    controller.Bounds = new System.Drawing.Rectangle(0, 0, width, height);
                }
            });
            // The browser leaves the window before the window dies, and stays usable until Dispose.
            window.Closing += (s, e) =>
            {
                if (!disposed)
                {
                    BrowserThread.Wait(async () =>
                    {
                        await SyncSessionsAsync();
                        return true;
                    });
                    BrowserThread.Call(() =>
                    {
                        if (controller != null)
                        {
                            NativeChildWindow.SetParent(surface, messageOnlyParent);
                        }
                    });
                }
            };
            window.KeyUp += (s, e) =>
            {
                if (e.Key == System.Windows.Input.Key.F12)
                {
                    BrowserThread.Post(() => core.OpenDevToolsWindow());
                }
            };
        }

        public void Open()
        {
            if (offscreen)
            {
                throw new NotImplementedException();
            }

            window.Show();
        }

        public bool? OpenDialog()
        {
            if (offscreen)
            {
                throw new NotImplementedException();
            }

            return window.ShowDialog();
        }

        public void Close()
        {
            if (window != null)
            {
                window.Dispatcher.Invoke(window.Close);
            }
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            Close();
            // The browser drops its cookies of the session when its last view closes: they are taken out first.
            if (!BrowserThread.IsCurrent)
            {
                BrowserThread.Wait(async () =>
                {
                    await SyncSessionsAsync();
                    return true;
                });
            }

            disposed = true;
            BrowserThread.Call(() =>
            {
                open.Remove(this);
                lifeTracker.OnViewClosed();
                CompleteWaiters(all: true);
                controller?.Close();
                if (surface != IntPtr.Zero)
                {
                    NativeChildWindow.DestroyWindow(surface);
                }

                if (open.Count == 0)
                {
                    if (shuttingDown)
                    {
                        CloseKeepAlive();
                    }
                    else
                    {
                        StartKeepAliveTimer();
                    }
                }
            });
        }
    }

    /// <summary>The child window the browser of Windows lives in, inside <see cref="WindowsWebViewWindow"/>.</summary>
    public class WindowsBrowserHost : HwndHost
    {
        public IntPtr Child { get; private set; }
        public event Action<IntPtr> Created;
        public event Action<int, int> Resized;

        protected override HandleRef BuildWindowCore(HandleRef parent)
        {
            Child = NativeChildWindow.Create(parent.Handle, 10, 10);
            Created?.Invoke(Child);
            return new HandleRef(this, Child);
        }

        protected override void DestroyWindowCore(HandleRef handle) => NativeChildWindow.DestroyWindow(handle.Handle);

        protected override void OnWindowPositionChanged(Rect box)
        {
            base.OnWindowPositionChanged(box);
            Resized?.Invoke((int)box.Width, (int)box.Height);
        }
    }

    internal static class NativeChildWindow
    {
        private const int WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPCHILDREN = 0x02000000;

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        private static extern IntPtr CreateWindowEx(int exStyle, string className, string name, int style,
            int x, int y, int width, int height, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern IntPtr SetParent(IntPtr child, IntPtr parent);

        [DllImport("user32.dll")]
        public static extern bool DestroyWindow(IntPtr handle);

        [DllImport("user32.dll")]
        public static extern bool MoveWindow(IntPtr handle, int x, int y, int width, int height, bool repaint);

        public static IntPtr Create(IntPtr parent, int width, int height) => CreateWindowEx(0, "static", "",
            WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN, 0, 0, width, height, parent, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
    }
}
