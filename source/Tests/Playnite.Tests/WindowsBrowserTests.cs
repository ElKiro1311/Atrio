using Microsoft.Web.WebView2.Core;
using NUnit.Framework;
using Playnite.SDK;
using Playnite.WebView;
using System;
using System.IO;
using System.Linq;
using System.Reflection;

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
        public void SettingAlwaysReadsWindowsBrowserTest()
        {
            // There is no other browser any more: the setting reads true whatever an older file carried,
            // and the factory asks for the Windows browser either way.
            Assert.IsTrue(settings.StoreWebViewsUseWindowsBrowser, "The Windows browser is the only one.");
            settings.StoreWebViewsUseWindowsBrowser = false;
            Assert.IsTrue(settings.StoreWebViewsUseWindowsBrowser, "Turning it off no longer does anything.");

            Available(true);
            factory.CreateOffscreenView();
            Assert.AreEqual("windows", createdBy);
            Assert.Greater(availabilityChecks, 0, "The factory asks whether the Windows browser is there.");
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

        // The bare test program has no Application resources merged, so GetString answers with a marker there.
        // Load the English texts (LocSource.xaml) the way the apps do, when they can be found, so the words
        // resolve; the file checks below stay strict either way.
        private static string FindLocalizationFile(string fileName)
        {
            var candidates = new System.Collections.Generic.List<string>();
            var app = typeof(WindowsBrowserTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                .FirstOrDefault(a => a.Key == "AtrioApp")?.Value;
            if (!string.IsNullOrEmpty(app))
            {
                candidates.Add(Path.Combine(app, "Localization", fileName));
            }

            candidates.Add(Path.Combine(PlaynitePaths.LocalizationsPath, fileName));
            foreach (var start in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var dir = new DirectoryInfo(start);
                for (var i = 0; i < 12 && dir != null; i++)
                {
                    candidates.Add(Path.Combine(dir.FullName, "source", "Playnite", "Localization", fileName));
                    dir = dir.Parent;
                }
            }

            return candidates.FirstOrDefault(File.Exists);
        }

        private static string LocalizedWords(string fileName, string key)
        {
            var path = FindLocalizationFile(fileName);
            Assert.IsNotNull(path, $"The texts {fileName} could not be found (not in the build under test, not in the source tree).");
            var match = System.Text.RegularExpressions.Regex.Match(File.ReadAllText(path),
                $@"x:Key=""{key}"">(.*?)</sys:String>");
            Assert.IsTrue(match.Success, $"{fileName} carries no text for {key}.");
            return match.Groups[1].Value;
        }

        private static void EnsureEnglishTextsLoaded()
        {
            try
            {
                var current = ResourceProvider.GetString(WebViewUnavailable.MissingMessageKey);
                if (current != null && current.Contains("WebView2"))
                {
                    return;
                }

                var path = FindLocalizationFile(PlaynitePaths.EngLocSourceFileName);
                if (path == null)
                {
                    return;
                }

                var application = System.Windows.Application.Current ?? new System.Windows.Application();
                application.Resources.MergedDictionaries.Add(
                    new System.Windows.ResourceDictionary { Source = new Uri(path, UriKind.Absolute) });
            }
            catch (Exception)
            {
                // No usable Application on this thread: the file checks below still cover the texts.
            }
        }

        [Test]
        public void BrowserGoneReturnsUnavailableViewTest()
        {
            Available(false);
            EnsureEnglishTextsLoaded();

            using (var view = factory.CreateOffscreenView() as WebViewUnavailable)
            {
                Assert.IsNotNull(view, "Without WebView2 the factory still hands back a view, never nothing.");
                Assert.IsNull(createdBy, "No browser view was created.");
                Assert.AreEqual(ResourceProvider.GetString(WebViewUnavailable.MissingMessageKey), view.GetPageText(),
                    "The missing-browser words come from the language texts, not from a fixed string in code.");
                var english = LocalizedWords(PlaynitePaths.EngLocSourceFileName, WebViewUnavailable.MissingMessageKey);
                StringAssert.Contains("WebView2", english);
                StringAssert.Contains("developer.microsoft.com/microsoft-edge/webview2", english);
                // With the texts merged (as in the apps) the view shows them; without any Application in this
                // bare program it shows the provider's marker, which is the same lookup, unresolved.
                Assert.IsTrue(view.GetPageText() == english || view.GetPageText() == $"<!{WebViewUnavailable.MissingMessageKey}!>",
                    $"Unexpected missing-browser words: {view.GetPageText()}");
                Assert.AreEqual(view.GetPageText(), view.EvaluateScriptAsync("1").GetAwaiter().GetResult().Message);
                Assert.IsEmpty(view.GetCookies());
            }
        }

        [Test]
        public void MissingBrowserWordsExistInSpanishTest()
        {
            var key = WebViewUnavailable.MissingMessageKey;
            var spanish = LocalizedWords("es_ES.xaml", key);
            var english = LocalizedWords(PlaynitePaths.EngLocSourceFileName, key);
            StringAssert.Contains("WebView2", spanish);
            StringAssert.Contains("developer.microsoft.com/microsoft-edge/webview2", spanish,
                "The Spanish text keeps the same address to install WebView2.");
            Assert.AreNotEqual(english, spanish, "The Spanish text is a translation, not the English words copied over.");
        }

        [Test]
        public void BrowserGoneWhileCreatingReturnsUnavailableTest()
        {
            Available(true);
            factory.WindowsCreator = (viewSettings, offscreen) => throw new WebView2RuntimeNotFoundException("gone");

            using (var view = factory.CreateOffscreenView())
            {
                Assert.IsInstanceOf<WebViewUnavailable>(view);
            }
        }

        [Test]
        public void AnyCreationFailureReturnsUnavailableTest()
        {
            Available(true);
            var attempts = 0;
            // Not a missing runtime: a folder without permission, a full disk, an old WebView2 missing an
            // interface. Whatever creation throws, the view comes up saying what is missing -- after one
            // retry with a new environment, so exactly two attempts. Atrio does not close over it.
            factory.WindowsCreator = (viewSettings, offscreen) => { attempts++; throw new InvalidOperationException("cannot create"); };

            using (var view = factory.CreateOffscreenView())
            {
                Assert.IsInstanceOf<WebViewUnavailable>(view);
            }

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

        private static (bool activated, char activeSide, System.Threading.Tasks.Task transfer) GetStoreSessionsState()
        {
            var type = typeof(StoreSessions);
            var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            return ((bool)type.GetField("activated", flags).GetValue(null),
                    (char)type.GetField("activeSide", flags).GetValue(null),
                    (System.Threading.Tasks.Task)type.GetField("transfer", flags).GetValue(null));
        }

        private static void SetStoreSessionsState(bool activated, char activeSide, System.Threading.Tasks.Task transfer)
        {
            var type = typeof(StoreSessions);
            var flags = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
            type.GetField("activated", flags).SetValue(null, activated);
            type.GetField("activeSide", flags).SetValue(null, activeSide);
            type.GetField("transfer", flags).SetValue(null, transfer);
        }

        [Test]
        public void SessionsInTheFileSurviveTheChangeTest()
        {
            // Whoever updates from 1.22.0 keeps the sessions that already live in the file of Atrio:
            // with the mark of "passed" there, preparing the keeping leaves the file untouched.
            var savedState = GetStoreSessionsState();
            var savedFileJar = StoreSessions.FileJarOverride;
            var savedPassedPath = StoreSessions.PassedPathOverride;
            var savedMirror = StoreSessions.MirrorOverride;
            var tempDir = Path.Combine(Path.GetTempPath(), "atrio-sessions-file-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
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

                StoreSessions.FileJarOverride = fileJar;
                StoreSessions.PassedPathOverride = passedPath;
                StoreSessions.MirrorOverride = new Playnite.Atrio.SessionMirror(fileJar, Path.Combine(tempDir, "atrio-sesiones.txt"));
                SetStoreSessionsState(false, 'F', System.Threading.Tasks.Task.CompletedTask);

                Assert.IsTrue(StoreSessions.EnsureFileMode());
                Assert.IsTrue(StoreSessions.IsFileMode);
                var kept = fileJar.ReadAsync().GetAwaiter().GetResult();
                Assert.AreEqual(1, kept.Count);
                Assert.AreEqual("alive", kept[0].Value);
            }
            finally
            {
                StoreSessions.FileJarOverride = savedFileJar;
                StoreSessions.PassedPathOverride = savedPassedPath;
                StoreSessions.MirrorOverride = savedMirror;
                SetStoreSessionsState(savedState.activated, savedState.activeSide, savedState.transfer);
                try { Directory.Delete(tempDir, true); } catch { }
            }
        }

        [Test]
        public void SessionsStartEmptyInTheFileWithoutMarkTest()
        {
            // With neither mark nor file, the keeping starts in the file (empty) instead of waiting for a
            // browser that no longer exists: the mark is written and nothing hangs.
            var savedState = GetStoreSessionsState();
            var savedFileJar = StoreSessions.FileJarOverride;
            var savedPassedPath = StoreSessions.PassedPathOverride;
            var savedMirror = StoreSessions.MirrorOverride;
            var tempDir = Path.Combine(Path.GetTempPath(), "atrio-sessions-empty-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tempDir);
            try
            {
                var fileJar = new ProtectedCookieJar(Path.Combine(tempDir, "atrio-sesiones.dat"));
                var passedPath = Path.Combine(tempDir, "atrio-sesiones-pasadas.txt");

                StoreSessions.FileJarOverride = fileJar;
                StoreSessions.PassedPathOverride = passedPath;
                StoreSessions.MirrorOverride = new Playnite.Atrio.SessionMirror(fileJar, Path.Combine(tempDir, "atrio-sesiones.txt"));
                SetStoreSessionsState(false, 'F', System.Threading.Tasks.Task.CompletedTask);

                Assert.IsTrue(StoreSessions.EnsureFileMode());
                Assert.IsTrue(StoreSessions.IsFileMode);
                Assert.IsTrue(File.Exists(passedPath));
                Assert.IsEmpty(fileJar.ReadAsync().GetAwaiter().GetResult());
            }
            finally
            {
                StoreSessions.FileJarOverride = savedFileJar;
                StoreSessions.PassedPathOverride = savedPassedPath;
                StoreSessions.MirrorOverride = savedMirror;
                SetStoreSessionsState(savedState.activated, savedState.activeSide, savedState.transfer);
                try { Directory.Delete(tempDir, true); } catch { }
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
