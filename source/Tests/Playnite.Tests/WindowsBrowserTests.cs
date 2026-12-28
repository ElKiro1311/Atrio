using Microsoft.Web.WebView2.Core;
using NUnit.Framework;
using Playnite.SDK;
using Playnite.WebView;
using System;
using System.IO;

namespace Playnite.Tests
{
    /// <summary>
    /// The choice of the store browser, without any browser: which creator the factory calls for each
    /// combination of the experimental switch and the presence of the browser that Windows brings, and
    /// where each browser keeps its data. The creators are replaced by ones that only say who was called.
    /// </summary>
    [TestFixture]
    public class WindowsBrowserTests
    {
        private PlayniteSettings settings;
        private WebViewFactory factory;
        private string createdBy;
        private int availabilityChecks;

        [SetUp]
        public void SetUp()
        {
            settings = new PlayniteSettings();
            factory = new WebViewFactory(settings);
            createdBy = null;
            availabilityChecks = 0;
            factory.WindowsCreator = (viewSettings, offscreen) => { createdBy = "windows"; return null; };
            factory.CefCreator = (viewSettings, offscreen) => { createdBy = "cef"; return null; };
        }

        private void Available(bool available)
        {
            factory.WindowsAvailability = () => { availabilityChecks++; return available; };
        }

        [Test]
        public void OnlyATestBuildKeepsTheBrowserMutedTest()
        {
            const string setting = "ATRIO_BROWSER_MUTED";
            var before = Environment.GetEnvironmentVariable(setting);
            try
            {
                Environment.SetEnvironmentVariable(setting, null);
                Assert.IsFalse(Playnite.Atrio.AtrioInfo.BrowserMuted(false));
                Assert.IsTrue(Playnite.Atrio.AtrioInfo.BrowserMuted(true));

                // A published build ignores the environment: there, the sound stays as the program wants it.
                Environment.SetEnvironmentVariable(setting, "1");
                var testBuild = Playnite.Atrio.AtrioInfo.GetTestSetting(setting) != null;
                TestContext.Progress.WriteLine($"Test build: {testBuild}");
                Assert.AreEqual(testBuild, Playnite.Atrio.AtrioInfo.BrowserMuted(false));
                Assert.IsTrue(Playnite.Atrio.AtrioInfo.BrowserMuted(true));
            }
            finally
            {
                Environment.SetEnvironmentVariable(setting, before);
            }
        }

        [Test]
        public void SwitchOffAlwaysCefTest()
        {
            Assert.IsTrue(settings.StoreWebViewsUseWindowsBrowser, "The switch is on by default.");
            settings.StoreWebViewsUseWindowsBrowser = false;

            Available(true);
            factory.CreateOffscreenView();
            Assert.AreEqual("cef", createdBy);

            factory.CreateView(new WebViewSettings());
            Assert.AreEqual("cef", createdBy);

            Available(false);
            factory.CreateOffscreenView();
            Assert.AreEqual("cef", createdBy);
        }

        [Test]
        public void SwitchOffDoesNotEvenAskTest()
        {
            settings.StoreWebViewsUseWindowsBrowser = false;
            Available(true);

            factory.CreateOffscreenView();

            Assert.AreEqual(0, availabilityChecks,
                "With the switch off the factory must not ask for the Windows browser, let alone create it.");
        }

        [Test]
        public void SwitchOnAndBrowserThereWindowsTest()
        {
            settings.StoreWebViewsUseWindowsBrowser = true;
            Available(true);

            factory.CreateOffscreenView();
            Assert.AreEqual("windows", createdBy);

            factory.CreateView(new WebViewSettings());
            Assert.AreEqual("windows", createdBy);

            factory.CreateOffscreenView(new WebViewSettings());
            Assert.AreEqual("windows", createdBy);

            factory.CreateView(10, 10);
            Assert.AreEqual("windows", createdBy);

            factory.CreateView(10, 10, System.Windows.Media.Colors.Transparent);
            Assert.AreEqual("windows", createdBy);
        }

        [Test]
        public void SwitchOnAndBrowserGoneCefTest()
        {
            settings.StoreWebViewsUseWindowsBrowser = true;
            Available(false);

            factory.CreateOffscreenView();
            Assert.AreEqual("cef", createdBy, "Without WebView2 the stores go back to Chromium by themselves.");

            factory.CreateView(new WebViewSettings());
            Assert.AreEqual("cef", createdBy);
        }

        [Test]
        public void BrowserGoneWhileCreatingFallsBackTest()
        {
            settings.StoreWebViewsUseWindowsBrowser = true;
            Available(true);
            factory.WindowsCreator = (viewSettings, offscreen) => throw new WebView2RuntimeNotFoundException("gone");

            factory.CreateOffscreenView();

            Assert.AreEqual("cef", createdBy);
        }

        [Test]
        public void AnyCreationFailureFallsBackTest()
        {
            settings.StoreWebViewsUseWindowsBrowser = true;
            Available(true);
            var attempts = 0;
            // Not a missing runtime: a folder without permission, a full disk, an old WebView2 missing an
            // interface. Whatever creation throws, the store must come up in Chromium -- after one retry with a
            // new environment, so exactly two attempts.
            factory.WindowsCreator = (viewSettings, offscreen) => { attempts++; throw new InvalidOperationException("cannot create"); };

            factory.CreateOffscreenView();

            Assert.AreEqual("cef", createdBy);
            Assert.AreEqual(2, attempts, "One attempt with the saved environment and one with a new one.");
        }

        [Test]
        public void CreationFailureThenRetrySucceedsTest()
        {
            settings.StoreWebViewsUseWindowsBrowser = true;
            Available(true);
            var attempts = 0;
            factory.WindowsCreator = (viewSettings, offscreen) =>
            {
                attempts++;
                if (attempts == 1)
                {
                    throw new IOException("no room");
                }

                createdBy = "windows";
                return null;
            };

            factory.CreateOffscreenView();

            Assert.AreEqual("windows", createdBy);
            Assert.AreEqual(2, attempts);
        }

        [Test]
        public void EachBrowserKeepsItsOwnFolderTest()
        {
            var root = PlaynitePaths.ConfigRootPath;

            // The stores in the browser of Windows: browser\stores, apart from the browser\edge of the links
            // (Playnite.DesktopApp.Atrio.EdgeBrowser.DataFolder) and from the browsercache of Chromium.
            Assert.AreEqual(Path.Combine(root, "browser", "stores"), PlaynitePaths.StoreBrowserPath);
            Assert.AreNotEqual(Path.Combine(root, "browser", "edge"), PlaynitePaths.StoreBrowserPath);
            Assert.AreNotEqual(PlaynitePaths.BrowserCachePath, PlaynitePaths.StoreBrowserPath);
        }

        [Test]
        public void EnvironmentCreatesNoFolderTest()
        {
            var folder = Path.Combine(Path.GetTempPath(), "atrio stores " + Guid.NewGuid().ToString("N"));

            var environment = new WindowsBrowserEnvironment(folder);

            Assert.AreEqual(folder, environment.DataFolder);
            Assert.IsFalse(Directory.Exists(folder), "Making the environment object creates nothing on disk.");
        }

        private sealed class TestDispatcherHost : IDisposable
        {
            private readonly System.Threading.Thread thread;
            public System.Windows.Threading.Dispatcher Dispatcher { get; }

            public TestDispatcherHost()
            {
                System.Windows.Threading.Dispatcher dispatcher = null;
                var ready = new System.Threading.ManualResetEventSlim();
                thread = new System.Threading.Thread(() =>
                {
                    dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
                    ready.Set();
                    System.Windows.Threading.Dispatcher.Run();
                });
                thread.SetApartmentState(System.Threading.ApartmentState.STA);
                thread.IsBackground = true;
                thread.Name = "Atrio test UI";
                thread.Start();
                if (!ready.Wait(TimeSpan.FromSeconds(10)))
                {
                    throw new TimeoutException("Test UI dispatcher did not start within 10 seconds.");
                }

                Dispatcher = dispatcher;
            }

            public void InvokeWithTimeout(Action action, TimeSpan timeout)
            {
                Exception failure = null;
                var op = Dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        action();
                    }
                    catch (Exception ex)
                    {
                        failure = ex;
                    }
                }));

                var status = op.Wait(timeout);
                if (status != System.Windows.Threading.DispatcherOperationStatus.Completed)
                {
                    throw new TimeoutException($"Dispatcher action did not finish within {timeout.TotalSeconds:0.#} seconds (status: {status}).");
                }

                if (failure != null)
                {
                    System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                }
            }

            public void Dispose()
            {
                try
                {
                    if (!Dispatcher.HasShutdownStarted)
                    {
                        Dispatcher.InvokeShutdown();
                    }
                }
                catch
                {
                }

                thread.Join(TimeSpan.FromSeconds(10));
            }
        }

        private static (bool init, bool attempted) GetCefState()
        {
            var type = typeof(CefTools);
            var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            return ((bool)type.GetField("isInitialized", flags).GetValue(null),
                    (bool)type.GetField("attempted", flags).GetValue(null));
        }

        private static void SetCefState(bool init, bool attempted)
        {
            var type = typeof(CefTools);
            var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            type.GetField("isInitialized", flags).SetValue(null, init);
            type.GetField("attempted", flags).SetValue(null, attempted);
        }

        private static (bool windowsOn, char activeSide, System.Threading.Tasks.Task transfer) GetStoreSessionsState()
        {
            var type = typeof(StoreSessions);
            var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            return ((bool)type.GetField("windowsOn", flags).GetValue(null),
                    (char)type.GetField("activeSide", flags).GetValue(null),
                    (System.Threading.Tasks.Task)type.GetField("transfer", flags).GetValue(null));
        }

        private static void SetStoreSessionsState(bool windowsOn, char activeSide, System.Threading.Tasks.Task transfer)
        {
            var type = typeof(StoreSessions);
            var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            type.GetField("windowsOn", flags).SetValue(null, windowsOn);
            type.GetField("activeSide", flags).SetValue(null, activeSide);
            type.GetField("transfer", flags).SetValue(null, transfer);
        }

        private class MemoryCookieJar : Playnite.Atrio.ICookieJar
        {
            private readonly System.Collections.Generic.Dictionary<string, Playnite.Atrio.BridgeCookie> cookies =
                new System.Collections.Generic.Dictionary<string, Playnite.Atrio.BridgeCookie>();

            public System.Threading.Tasks.Task<System.Collections.Generic.List<Playnite.Atrio.BridgeCookie>> ReadAsync()
            {
                lock (cookies)
                {
                    return System.Threading.Tasks.Task.FromResult(
                        new System.Collections.Generic.List<Playnite.Atrio.BridgeCookie>(cookies.Values));
                }
            }

            public System.Threading.Tasks.Task WriteAsync(Playnite.Atrio.BridgeCookie cookie)
            {
                lock (cookies)
                {
                    cookies[cookie.Key] = cookie;
                }

                return System.Threading.Tasks.Task.CompletedTask;
            }

            public System.Threading.Tasks.Task DeleteAsync(Playnite.Atrio.BridgeCookie cookie)
            {
                lock (cookies)
                {
                    cookies.Remove(cookie.Key);
                }

                return System.Threading.Tasks.Task.CompletedTask;
            }

            public System.Threading.Tasks.Task SaveAsync() => System.Threading.Tasks.Task.CompletedTask;
        }

        [Test]
        public void SwitchOffAndCreateViewOnUiThreadDoesNotDeadlockTest()
        {
            var savedCef = GetCefState();
            var savedSessions = GetStoreSessionsState();
            var savedInitAction = CefTools.InitializeActionForTest;
            var savedDispatcher = CefTools.DispatcherForTest;
            var savedCefJar = StoreSessions.CefJarOverride;
            var savedFileJar = StoreSessions.FileJarOverride;
            var savedPassedPath = StoreSessions.PassedPathOverride;
            var savedTransfer = StoreSessions.TransferOverride;
            var savedAvailability = StoreSessions.WindowsAvailabilityOverride;
            var savedMirror = StoreSessions.MirrorOverride;
            var tempDir = Path.Combine(Path.GetTempPath(), "atrio-switchoff-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            using (var uiHost = new TestDispatcherHost())
            {
                var dispatcher = uiHost.Dispatcher;
                CefTools.DispatcherForTest = dispatcher;
                try
                {
                    // Prepare a real session cookie on the durable file side ('F') and an empty Chromium jar.
                    var fileJar = new ProtectedCookieJar(Path.Combine(tempDir, "atrio-sesiones.dat"));
                    fileJar.WriteAsync(new Playnite.Atrio.BridgeCookie
                    {
                        Name = "test_session",
                        Value = "alive",
                        Domain = "store.example.test",
                        Path = "/",
                        HttpOnly = true,
                        Secure = true
                    }).GetAwaiter().GetResult();
                    fileJar.SaveAsync().GetAwaiter().GetResult();
                    var passedPath = Path.Combine(tempDir, "atrio-sesiones-pasadas.txt");
                    File.WriteAllText(passedPath, "1\n");

                    var cefJar = new MemoryCookieJar();
                    StoreSessions.FileJarOverride = fileJar;
                    StoreSessions.CefJarOverride = cefJar;
                    StoreSessions.PassedPathOverride = passedPath;
                    StoreSessions.MirrorOverride = new Playnite.Atrio.SessionMirror(cefJar, Path.Combine(tempDir, "atrio-sesiones.txt"));
                    StoreSessions.TransferOverride = _ => { };
                    StoreSessions.WindowsAvailabilityOverride = () => true;

                    // Simulate Chromium not initialized yet: EnsureInitialized must run on the UI thread before
                    // queueing the transfer, never from inside the background transfer task while Wait() blocks UI.
                    SetCefState(false, false);
                    var initOnUiThread = false;
                    CefTools.InitializeActionForTest = _ =>
                    {
                        initOnUiThread = dispatcher.CheckAccess();
                        SetCefState(true, true);
                    };

                    var testSettings = new PlayniteSettings { StoreWebViewsUseWindowsBrowser = true };
                    var sessionCookiesAtViewCreation = 0;
                    var sessionValueAtViewCreation = string.Empty;
                    var testFactory = new WebViewFactory(testSettings)
                    {
                        WindowsAvailability = () => true,
                        WindowsCreator = (_, __) => { createdBy = "windows"; return null; },
                        CefCreator = (_, __) =>
                        {
                            createdBy = "cef";
                            var current = cefJar.ReadAsync().GetAwaiter().GetResult();
                            sessionCookiesAtViewCreation = current.Count;
                            var found = current.Find(c => c.Name == "test_session" && c.Domain == "store.example.test");
                            sessionValueAtViewCreation = found?.Value;
                            return null;
                        }
                    };

                    SetStoreSessionsState(true, 'F', System.Threading.Tasks.Task.CompletedTask);
                    StoreSessions.Watch(testSettings);

                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    uiHost.InvokeWithTimeout(() =>
                    {
                        testSettings.StoreWebViewsUseWindowsBrowser = false;
                        testFactory.CreateOffscreenView();
                    }, TimeSpan.FromSeconds(10));
                    watch.Stop();

                    Assert.Less(watch.Elapsed.TotalSeconds, 5.0,
                        "Switching off the Windows browser and creating a view on the same UI turn must not deadlock.");
                    Assert.IsTrue(initOnUiThread, "Chromium must be initialized on the UI thread before the transfer runs.");
                    Assert.IsTrue(CefTools.IsInitialized, "Chromium should be initialized after switching off the Windows browser.");
                    Assert.AreEqual("cef", createdBy);
                    Assert.IsFalse(StoreSessions.IsFileMode, "The active session side must switch back to Chromium ('C').");
                    Assert.AreEqual(1, sessionCookiesAtViewCreation, "The store view must open with the session already replayed into Chromium.");
                    Assert.AreEqual("alive", sessionValueAtViewCreation, "The session cookie value must be preserved when switching back to Chromium.");
                }
                finally
                {
                    SetCefState(savedCef.init, savedCef.attempted);
                    CefTools.InitializeActionForTest = savedInitAction;
                    CefTools.DispatcherForTest = savedDispatcher;
                    StoreSessions.CefJarOverride = savedCefJar;
                    StoreSessions.FileJarOverride = savedFileJar;
                    StoreSessions.PassedPathOverride = savedPassedPath;
                    StoreSessions.TransferOverride = savedTransfer;
                    StoreSessions.WindowsAvailabilityOverride = savedAvailability;
                    StoreSessions.MirrorOverride = savedMirror;
                    SetStoreSessionsState(savedSessions.windowsOn, savedSessions.activeSide, savedSessions.transfer);
                    try { Directory.Delete(tempDir, true); } catch { }
                }
            }
        }

        [Test]
        public void FailedChromiumWithPendingPassingDoesNotHangTest()
        {
            var savedCef = GetCefState();
            var savedSessions = GetStoreSessionsState();
            var savedDispatcher = CefTools.DispatcherForTest;
            var savedPassedPath = StoreSessions.PassedPathOverride;
            var savedFileJar = StoreSessions.FileJarOverride;
            var savedTransfer = StoreSessions.TransferOverride;
            var tempDir = Path.Combine(Path.GetTempPath(), "atrio-pending-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            using (var uiHost = new TestDispatcherHost())
            {
                CefTools.DispatcherForTest = uiHost.Dispatcher;
                try
                {
                    // Simulate Chromium startup failure with session passing still pending (no passed mark,
                    // windowsOn = true, activeSide = 'C').
                    SetCefState(false, true);
                    StoreSessions.PassedPathOverride = Path.Combine(tempDir, "atrio-sesiones-pasadas.txt");
                    StoreSessions.FileJarOverride = new ProtectedCookieJar(Path.Combine(tempDir, "atrio-sesiones.dat"));
                    StoreSessions.TransferOverride = _ => { };
                    SetStoreSessionsState(true, 'C', System.Threading.Tasks.Task.CompletedTask);

                    var testSettings = new PlayniteSettings { StoreWebViewsUseWindowsBrowser = true };
                    var testFactory = new WebViewFactory(testSettings)
                    {
                        WindowsAvailability = () => true,
                        WindowsCreator = (_, __) => { createdBy = "windows"; return null; },
                        CefCreator = (_, __) => { createdBy = "cef"; return null; }
                    };

                    StoreSessions.Watch(testSettings);

                    var watch = System.Diagnostics.Stopwatch.StartNew();
                    bool bgFileMode = true;
                    bool bgCompleted = false;
                    uiHost.InvokeWithTimeout(() =>
                    {
                        // Start a background EnsureFileMode() that takes gate while the UI thread is busy,
                        // then wait on StoreSessions.Wait() via CreateOffscreenView() on the UI thread.
                        // With the old code, EnsureFileMode() held gate while calling EnsureInitialized() ->
                        // dispatcher.Invoke(), deadlocking forever with Wait() waiting for gate.
                        var bgTask = System.Threading.Tasks.Task.Run(() => StoreSessions.EnsureFileMode());
                        System.Threading.Thread.Sleep(50);
                        testFactory.CreateOffscreenView();
                        bgCompleted = bgTask.Wait(TimeSpan.FromSeconds(5));
                        if (bgCompleted)
                        {
                            bgFileMode = bgTask.Result;
                        }
                    }, TimeSpan.FromSeconds(10));
                    watch.Stop();

                    Assert.IsTrue(bgCompleted, "Background EnsureFileMode must not deadlock waiting on the UI thread.");
                    Assert.IsFalse(bgFileMode, "EnsureFileMode must return false without hanging when Chromium is not running.");
                    Assert.Less(watch.Elapsed.TotalSeconds, 5.0,
                        "Opening a view after Chromium failed with passing pending must not hang.");
                    Assert.AreEqual("windows", createdBy);
                }
                finally
                {
                    SetCefState(savedCef.init, savedCef.attempted);
                    CefTools.DispatcherForTest = savedDispatcher;
                    StoreSessions.PassedPathOverride = savedPassedPath;
                    StoreSessions.FileJarOverride = savedFileJar;
                    StoreSessions.TransferOverride = savedTransfer;
                    SetStoreSessionsState(savedSessions.windowsOn, savedSessions.activeSide, savedSessions.transfer);
                    try { Directory.Delete(tempDir, true); } catch { }
                }
            }
        }

        [Test]
        public void BrowserLifeStartsNewLifeWhenLastViewClosesWhileKeepAliveIsCreatingTest()
        {
            var tracker = new BrowserLifeTracker();

            // Open A: first view starts life 1.
            Assert.IsTrue(tracker.OnViewOpening(), "Opening view A with no keep-alive starts a new life.");
            var lifeA = tracker.Life;

            // Close A while the keep-alive controller is still being created.
            tracker.OnViewClosed();

            // Keep-alive finishes creating after A already closed.
            tracker.OnKeepAliveCreated();

            // Open B: must start a new life because the browser had zero pages in between.
            Assert.IsTrue(tracker.OnViewOpening(), "Opening view B after A closed with keep-alive pending must start a new life.");
            Assert.AreEqual(lifeA + 1, tracker.Life, "Life counter must increment after zero-page gap.");
        }

        [Test]
        public void BrowserLifeStaysSameWhenViewOpenOrKeepAliveAlreadyAliveTest()
        {
            var tracker = new BrowserLifeTracker();

            // Open A -> life 1.
            Assert.IsTrue(tracker.OnViewOpening());
            var lifeA = tracker.Life;

            // Open B while A is still open -> same life.
            Assert.IsFalse(tracker.OnViewOpening(), "Opening view B while A is open stays on the same life.");
            Assert.AreEqual(lifeA, tracker.Life);

            // Keep-alive finishes creating before the views close.
            tracker.OnKeepAliveCreated();
            tracker.OnViewClosed();
            tracker.OnViewClosed();

            // Open C while keep-alive was already alive before A closed -> same life.
            Assert.IsFalse(tracker.OnViewOpening(), "Opening view C with keep-alive alive since before closing A stays on the same life.");
            Assert.AreEqual(lifeA, tracker.Life);

            // Close C, then close keep-alive with zero open views -> next view starts a new life.
            tracker.OnViewClosed();
            tracker.OnKeepAliveClosed();
            Assert.IsTrue(tracker.OnViewOpening(), "Opening view D after keep-alive closed with no open views must start a new life.");
            Assert.AreEqual(lifeA + 1, tracker.Life);
        }

        [Test]
        public void GoogleImageDownloaderUnavailableReturnsEmptyWithoutCrashTest()
        {
            var savedAvailability = GoogleImageDownloader.WindowsAvailability;
            try
            {
                GoogleImageDownloader.WindowsAvailability = () => false;
                using (var downloader = new GoogleImageDownloader())
                {
                    Assert.IsFalse(downloader.HasBrowser);
                    var google = downloader.GetImages("test", SafeSearchSettings.Off).GetAwaiter().GetResult();
                    var ddg = downloader.GetDdgImages("test");
                    Assert.IsEmpty(google);
                    Assert.IsEmpty(ddg);
                }
            }
            finally
            {
                GoogleImageDownloader.WindowsAvailability = savedAvailability;
            }
        }

        [Test]
        public void GoogleImageDownloaderParsesRgMetaAndJsonImagesTest()
        {
            var savedAvailability = GoogleImageDownloader.WindowsAvailability;
            var savedCreator = GoogleImageDownloader.ViewCreator;
            var savedUrl = GoogleImageDownloader.GoogleSearchUrl;
            var savedDdgUrl = GoogleImageDownloader.DdgSearchUrl;
            var savedMarker = GoogleImageDownloader.DdgImageResultsMarker;
            try
            {
                var fake = new FakeView();
                GoogleImageDownloader.WindowsAvailability = () => true;
                GoogleImageDownloader.GoogleSearchUrl = "http://127.0.0.1/search";
                GoogleImageDownloader.DdgSearchUrl = "http://127.0.0.1/ddg";
                GoogleImageDownloader.DdgImageResultsMarker = "127.0.0.1/i.js";
                GoogleImageDownloader.ViewCreator = settings =>
                {
                    fake.Settings = settings;
                    return fake;
                };

                using (var downloader = new GoogleImageDownloader())
                {
                    Assert.IsTrue(downloader.HasBrowser);

                    // 1. Embedded Google image JSON format.
                    fake.Source = "<html><body><script>var d=[[\"https://encrypted-tbn0.gstatic.com/images?q=1\",120,160],[\"http://127.0.0.1/img/one.png\",600,800]];</script></body></html>";
                    var embedded = downloader.GetImages("game", SafeSearchSettings.Off).GetAwaiter().GetResult();
                    Assert.AreEqual(1, embedded.Count);
                    Assert.AreEqual("http://127.0.0.1/img/one.png", embedded[0].ImageUrl);
                    Assert.AreEqual("https://encrypted-tbn0.gstatic.com/images?q=1", embedded[0].ThumbUrl);
                    Assert.AreEqual(800u, embedded[0].Width);
                    Assert.AreEqual(600u, embedded[0].Height);

                    // 2. Classic .rg_meta format (GoogleImageDownloader checks literal ".rg_meta" in page source).
                    fake.Source = "<html><head><style>.rg_meta{display:none}</style></head><body><div class=\"rg_meta\">{\"ow\":1024,\"oh\":768,\"ou\":\"http://127.0.0.1/img/two.jpg\",\"tu\":\"http://127.0.0.1/thumb/two.jpg\"}</div></body></html>";
                    var rgMeta = downloader.GetImages("game", SafeSearchSettings.Off).GetAwaiter().GetResult();
                    Assert.AreEqual(1, rgMeta.Count);
                    Assert.AreEqual("http://127.0.0.1/img/two.jpg", rgMeta[0].ImageUrl);
                    Assert.AreEqual(1024u, rgMeta[0].Width);
                    Assert.AreEqual(768u, rgMeta[0].Height);

                    // 3. DuckDuckGo i.js callback stream.
                    var ddgJson = "{\"results\":[{\"width\":640,\"height\":480,\"thumbnail\":\"http://127.0.0.1/t.png\",\"image\":\"http://127.0.0.1/i.png\"}]}";
                    fake.OnNavigate = _ =>
                    {
                        var bytes = System.Text.Encoding.UTF8.GetBytes(ddgJson);
                        var stream = new System.IO.MemoryStream(bytes);
                        stream.Position = bytes.Length; // same position contract as CEF/WindowsWebView
                        fake.Settings.ResourceLoadedCallback(new WebViewResourceLoadedCallback(
                            new Playnite.SDK.WebViewModels.Request { Url = "http://127.0.0.1/i.js?q=game" },
                            new Playnite.SDK.WebViewModels.Response { StatusCode = 200 },
                            Playnite.SDK.WebViewModels.UrlRequestStatus.Success,
                            bytes.Length)
                        {
                            ResponseContent = stream
                        });
                    };

                    var ddg = downloader.GetDdgImages("game");
                    Assert.AreEqual(1, ddg.Count);
                    Assert.AreEqual("http://127.0.0.1/i.png", ddg[0].ImageUrl);
                    Assert.AreEqual(640u, ddg[0].Width);
                    Assert.AreEqual(480u, ddg[0].Height);
                }
            }
            finally
            {
                GoogleImageDownloader.WindowsAvailability = savedAvailability;
                GoogleImageDownloader.ViewCreator = savedCreator;
                GoogleImageDownloader.GoogleSearchUrl = savedUrl;
                GoogleImageDownloader.DdgSearchUrl = savedDdgUrl;
                GoogleImageDownloader.DdgImageResultsMarker = savedMarker;
            }
        }

        [Test]
        public void GoogleImageDownloaderRealWindowsWebViewLocalServerTest()
        {
            if (!WebViewFactory.IsWindowsBrowserAvailable())
            {
                Assert.Ignore("WebView2 is not installed on this machine.");
            }

            var savedAvailability = GoogleImageDownloader.WindowsAvailability;
            var savedCreator = GoogleImageDownloader.ViewCreator;
            var savedUrl = GoogleImageDownloader.GoogleSearchUrl;
            var savedDdgUrl = GoogleImageDownloader.DdgSearchUrl;
            var savedMarker = GoogleImageDownloader.DdgImageResultsMarker;

            var tempFolder = Path.Combine(Path.GetTempPath(), "atrio-wv2-img-test-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempFolder);

            int port;
            var probe = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            probe.Start();
            try
            {
                port = ((System.Net.IPEndPoint)probe.LocalEndpoint).Port;
            }
            finally
            {
                probe.Stop();
            }

            var prefix = $"http://127.0.0.1:{port}/";
            var listener = new System.Net.HttpListener();
            listener.Prefixes.Add(prefix);
            listener.Start();

            var browserExited = new System.Threading.ManualResetEventSlim();
            var cts = new System.Threading.CancellationTokenSource();
            var serverTask = System.Threading.Tasks.Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested)
                {
                    System.Net.HttpListenerContext ctx;
                    try
                    {
                        ctx = await listener.GetContextAsync();
                    }
                    catch (Exception) when (cts.IsCancellationRequested)
                    {
                        break;
                    }
                    catch (ObjectDisposedException)
                    {
                        break;
                    }

                    try
                    {
                        var path = ctx.Request.Url.AbsolutePath;
                        string body;
                        string contentType;
                        if (path.Equals("/search", StringComparison.OrdinalIgnoreCase))
                        {
                            contentType = "text/html; charset=utf-8";
                            body = "<!doctype html><html><head><title>Images</title></head><body>" +
                                   "<script>var d=[[\"https://encrypted-tbn0.gstatic.com/images?q=1\",120,160]," +
                                   $"[\"http://127.0.0.1:{port}/img/real-one.png\",600,800]];</script>" +
                                   "</body></html>";
                        }
                        else if (path.Equals("/ddg", StringComparison.OrdinalIgnoreCase))
                        {
                            contentType = "text/html; charset=utf-8";
                            body = "<!doctype html><html><head><title>DDG</title></head><body>" +
                                   "<script>fetch('/i.js?q=game').then(r=>r.text()).then(t=>{document.body.dataset.done='1';});</script>" +
                                   "</body></html>";
                        }
                        else if (path.Equals("/i.js", StringComparison.OrdinalIgnoreCase))
                        {
                            contentType = "application/json; charset=utf-8";
                            body = $"{{\"results\":[{{\"width\":640,\"height\":480,\"thumbnail\":\"http://127.0.0.1:{port}/t.png\",\"image\":\"http://127.0.0.1:{port}/i.png\"}}]}}";
                        }
                        else
                        {
                            ctx.Response.StatusCode = 404;
                            ctx.Response.Close();
                            continue;
                        }

                        var bytes = System.Text.Encoding.UTF8.GetBytes(body);
                        ctx.Response.ContentType = contentType;
                        ctx.Response.ContentLength64 = bytes.Length;
                        await ctx.Response.OutputStream.WriteAsync(bytes, 0, bytes.Length);
                        ctx.Response.Close();
                    }
                    catch
                    {
                        try { ctx.Response.Close(); } catch { }
                    }
                }
            });

            try
            {
                GoogleImageDownloader.WindowsAvailability = () => true;
                GoogleImageDownloader.GoogleSearchUrl = prefix + "search";
                GoogleImageDownloader.DdgSearchUrl = prefix + "ddg";
                GoogleImageDownloader.DdgImageResultsMarker = $"127.0.0.1:{port}/i.js";
                var env = new WindowsBrowserEnvironment(tempFolder);
                GoogleImageDownloader.ViewCreator = viewSettings => new WindowsWebView(env, viewSettings, true);
                // The browser holds the folder of its profile until its process is gone.
                BrowserThread.Run(() => env.GetEnvironment()).GetAwaiter().GetResult();
                BrowserThread.Call(() => env.GetEnvironment().Result.BrowserProcessExited += (_, __) => browserExited.Set());

                using (var downloader = new GoogleImageDownloader())
                {
                    Assert.IsTrue(downloader.HasBrowser);

                    var google = downloader.GetImages("game", SafeSearchSettings.Off).GetAwaiter().GetResult();
                    Assert.AreEqual(1, google.Count, "Real WindowsWebView should return the parsed image from the local Google-shaped page.");
                    Assert.AreEqual($"http://127.0.0.1:{port}/img/real-one.png", google[0].ImageUrl);
                    Assert.AreEqual("https://encrypted-tbn0.gstatic.com/images?q=1", google[0].ThumbUrl);
                    Assert.AreEqual(800u, google[0].Width);
                    Assert.AreEqual(600u, google[0].Height);

                    var ddg = downloader.GetDdgImages("game");
                    Assert.AreEqual(1, ddg.Count, "Real WindowsWebView should deliver i.js response body via Fetch.getResponseBody.");
                    Assert.AreEqual($"http://127.0.0.1:{port}/i.png", ddg[0].ImageUrl);
                    Assert.AreEqual(640u, ddg[0].Width);
                    Assert.AreEqual(480u, ddg[0].Height);
                }
            }
            finally
            {
                GoogleImageDownloader.WindowsAvailability = savedAvailability;
                GoogleImageDownloader.ViewCreator = savedCreator;
                GoogleImageDownloader.GoogleSearchUrl = savedUrl;
                GoogleImageDownloader.DdgSearchUrl = savedDdgUrl;
                GoogleImageDownloader.DdgImageResultsMarker = savedMarker;
                cts.Cancel();
                try { listener.Stop(); } catch { }
                try { listener.Close(); } catch { }
                try { serverTask.Wait(TimeSpan.FromSeconds(2)); } catch { }
                cts.Dispose();

                // The hidden view kept for the next search would keep the browser, and the folder, alive.
                WindowsWebView.ReleaseKeepAlive();
                typeof(WindowsWebView).GetField("shuttingDown", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic).SetValue(null, false);
                browserExited.Wait(TimeSpan.FromSeconds(15));
                for (var attempt = 0; attempt < 50 && Directory.Exists(tempFolder); attempt++)
                {
                    try
                    {
                        Directory.Delete(tempFolder, true);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        System.Threading.Thread.Sleep(100);
                    }
                }
            }

            Assert.IsFalse(Directory.Exists(tempFolder), "The folder of the browser of the test could not be removed.");
        }

        private class FakeView : IWebView
        {
            public WebViewSettings Settings { get; set; }
            public string Source { get; set; } = string.Empty;
            public string Address { get; set; } = "http://127.0.0.1/search";
            public Action<string> OnNavigate { get; set; }
            public bool CanExecuteJavascriptInMainFrame => true;
            public System.Windows.Window WindowHost => null;
            public event EventHandler NavigationChanged { add { } remove { } }
            public event EventHandler<Playnite.SDK.Events.WebViewLoadingChangedEventArgs> LoadingChanged { add { } remove { } }
            public void Close() { }
            public void DeleteCookies(string url, string name) { }
            public void DeleteDomainCookies(string domain) { }
            public void DeleteDomainCookiesRegex(string domainRegex) { }
            public void Dispose() { }
            public System.Threading.Tasks.Task<JavaScriptEvaluationResult> EvaluateScriptAsync(string script) =>
                System.Threading.Tasks.Task.FromResult(new JavaScriptEvaluationResult { Success = true });
            public System.Collections.Generic.List<HttpCookie> GetCookies() => new System.Collections.Generic.List<HttpCookie>();
            public string GetCurrentAddress() => Address;
            public string GetPageSource() => Source;
            public System.Threading.Tasks.Task<string> GetPageSourceAsync() => System.Threading.Tasks.Task.FromResult(Source);
            public string GetPageText() => Source;
            public System.Threading.Tasks.Task<string> GetPageTextAsync() => System.Threading.Tasks.Task.FromResult(Source);
            public void Navigate(string url) { Address = url; OnNavigate?.Invoke(url); }
            public void NavigateAndWait(string url) { Address = url; OnNavigate?.Invoke(url); }
            public void Open() { }
            public bool? OpenDialog() => null;
            public void SetCookies(string url, string domain, string name, string value, string path, DateTime expires) { }
            public void SetCookies(string url, HttpCookie cookie) { }
        }
    }
}
