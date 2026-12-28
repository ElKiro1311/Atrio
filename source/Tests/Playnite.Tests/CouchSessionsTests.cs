using Microsoft.Web.WebView2.Core;
using NUnit.Framework;
using Playnite.Atrio;
using Playnite.WebView;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Threading;

namespace Playnite.Tests
{
    /// <summary>
    /// The browser of the mode for the couch uses the folder of the Browser tab, not the one of the store views, and
    /// each folder has its own picture of the sessions. Three things went wrong when the couch passed its cookies with
    /// the picture of the stores; here they happen with two real profiles of WebView2 and invented cookies.
    /// </summary>
    [TestFixture]
    public class CouchSessionsTests
    {
        private const string Domain = "store.example.test";

        /// <summary>The couch keeps the fingerprints of its sessions apart, like the Browser tab.</summary>
        private static Task CouchSyncAsync(TwoBrowsers browsers) => browsers.Couch.SyncAsync(browsers.Edge);

        private static Task CouchPagesAsync(TwoBrowsers browsers) => browsers.Couch.FromEdgeAsync(browsers.Edge);

        [Test]
        public void OldCookieOfTheCouchDoesNotReplaceANewerSignInTest()
        {
            RunWithTwoBrowsers(async browsers =>
            {
                // An earlier visit from the couch left "old" in its folder and in the file of Atrio.
                browsers.Set(browsers.Edge, "old");
                await CouchSyncAsync(browsers);
                Assert.AreEqual("old", await browsers.FileValueAsync());

                // Later the person signs in again in a store.
                await browsers.OpenStoreViewAsync();
                browsers.Set(browsers.Stores, "new");
                await browsers.OpenStoreViewAsync();
                Assert.AreEqual("new", await browsers.FileValueAsync());

                // The couch opens again: its folder still has the old cookie.
                browsers.OpenCouch();
                await CouchSyncAsync(browsers);
                Assert.AreEqual("new", await browsers.FileValueAsync(), "The old cookie of the couch replaced the new one.");
                Assert.AreEqual("new", await browsers.ValueAsync(browsers.Edge));
            });
        }

        [Test]
        public void SignInOnTheCouchStaysAfterTheNextStoreViewTest()
        {
            RunWithTwoBrowsers(async browsers =>
            {
                browsers.Set(browsers.Stores, "before");
                await browsers.OpenStoreViewAsync();

                browsers.OpenCouch();
                await CouchSyncAsync(browsers);
                browsers.Set(browsers.Edge, "couch");
                await CouchPagesAsync(browsers);
                Assert.AreEqual("couch", await browsers.FileValueAsync());

                await browsers.OpenStoreViewAsync();
                Assert.AreEqual("couch", await browsers.FileValueAsync(), "The store view put the session of before back.");
                Assert.AreEqual("couch", await browsers.ValueAsync(browsers.Stores));
            });
        }

        [Test]
        public void SignOutOnTheCouchStaysAfterTheNextStoreViewTest()
        {
            RunWithTwoBrowsers(async browsers =>
            {
                browsers.Set(browsers.Stores, "signed-in");
                // The session of another store stays: a file of Atrio left with no cookie at all counts as lost,
                // not as signed out everywhere.
                browsers.Set(browsers.Stores, "stays", "other.example.test");
                await browsers.OpenStoreViewAsync();

                browsers.OpenCouch();
                await CouchSyncAsync(browsers);
                Assert.AreEqual("signed-in", await browsers.ValueAsync(browsers.Edge));
                browsers.Edge.DeleteCookiesWithDomainAndPath("session", Domain, "/");
                Assert.IsNull(await browsers.ValueWhenGoneAsync(browsers.Edge));
                await CouchPagesAsync(browsers);
                Assert.IsNull(await browsers.FileValueAsync());

                await browsers.OpenStoreViewAsync();
                Assert.IsNull(await browsers.FileValueAsync(), "The store view brought the session back.");
                Assert.IsNull(await browsers.ValueWhenGoneAsync(browsers.Stores));
            });
        }

        /// <summary>The folder of the couch, the one of the store views and the file of Atrio, all in one folder.</summary>
        private sealed class TwoBrowsers
        {
            private long storeLife;
            private readonly string folder;

            public CoreWebView2CookieManager Edge { get; set; }
            public CoreWebView2CookieManager Stores { get; set; }
            public ProtectedCookieJar File { get; }
            public SessionMirror StoreViews { get; }
            public CookieBridge Couch { get; private set; }

            public TwoBrowsers(string folder)
            {
                this.folder = folder;
                File = new ProtectedCookieJar(Path.Combine(folder, "sessions.dat"));
                StoreViews = new SessionMirror(File, Path.Combine(folder, "stores", "atrio-sesiones.txt"));
                OpenCouch();
            }

            /// <summary>Each time the window of the couch opens, its bridge starts again.</summary>
            public void OpenCouch() => Couch = new CookieBridge(Path.Combine(folder, "edge", "atrio-sesiones.txt"), () => true);

            public async Task OpenStoreViewAsync() => await StoreViews.SyncAsync(new WindowsCookieJar(Stores), ++storeLife);

            public void Set(CoreWebView2CookieManager manager, string value, string domain = Domain)
            {
                var cookie = manager.CreateCookie("session", value, domain, "/");
                cookie.Expires = DateTime.UtcNow.AddDays(30);
                manager.AddOrUpdateCookie(cookie);
            }

            public async Task<string> ValueAsync(CoreWebView2CookieManager manager) =>
                (await manager.GetCookiesAsync(null)).FirstOrDefault(a => a.Name == "session" && a.Domain == Domain)?.Value;

            /// <summary>The browser applies a deletion a moment after it is asked: null once it has.</summary>
            public async Task<string> ValueWhenGoneAsync(CoreWebView2CookieManager manager)
            {
                var waited = System.Diagnostics.Stopwatch.StartNew();
                while (await ValueAsync(manager) != null && waited.Elapsed.TotalSeconds < 5)
                {
                    await Task.Delay(20);
                }

                return await ValueAsync(manager);
            }

            public async Task<string> FileValueAsync() =>
                (await File.ReadAsync()).FirstOrDefault(a => a.Name == "session" && a.Domain == Domain)?.Value;
        }

        private static void RunWithTwoBrowsers(Func<TwoBrowsers, Task> test)
        {
            if (!WebViewFactory.IsWindowsBrowserAvailable())
            {
                Assert.Ignore("WebView2 is not installed on this machine.");
            }

            var folder = Path.Combine(Path.GetTempPath(), "atrio-couch-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            var type = typeof(StoreSessions);
            var side = type.GetField("activeSide", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic);
            var savedSide = side.GetValue(null);
            var savedFileJar = StoreSessions.FileJarOverride;

            Dispatcher dispatcher = null;
            var ready = new ManualResetEventSlim();
            var thread = new Thread(() =>
            {
                dispatcher = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.IsBackground = true;
            thread.Start();
            ready.Wait();
            try
            {
                var browsers = new TwoBrowsers(folder);
                // The file of Atrio already keeps the sessions, as after the one-time passing.
                StoreSessions.FileJarOverride = browsers.File;
                side.SetValue(null, 'F');

                var run = dispatcher.InvokeAsync(async () =>
                {
                    var edge = await OpenProfileAsync(Path.Combine(folder, "edge"));
                    var stores = await OpenProfileAsync(Path.Combine(folder, "stores"));
                    browsers.Edge = edge.Item1.CoreWebView2.CookieManager;
                    browsers.Stores = stores.Item1.CoreWebView2.CookieManager;
                    try
                    {
                        await test(browsers);
                    }
                    finally
                    {
                        await CloseProfileAsync(edge);
                        await CloseProfileAsync(stores);
                    }
                }).Task.Unwrap();
                Assert.IsTrue(run.Wait(TimeSpan.FromSeconds(90)), "The browsers of the test did not finish in time.");
            }
            catch (AggregateException e)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e.GetBaseException()).Throw();
            }
            finally
            {
                side.SetValue(null, savedSide);
                StoreSessions.FileJarOverride = savedFileJar;
                dispatcher.InvokeShutdown();
                for (var attempt = 0; attempt < 50 && Directory.Exists(folder); attempt++)
                {
                    try
                    {
                        Directory.Delete(folder, true);
                    }
                    catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                    {
                        Thread.Sleep(100);
                    }
                }
            }

            Assert.IsFalse(Directory.Exists(folder), "The folder of the test could not be removed: " + folder);
        }

        private static async Task<Tuple<CoreWebView2Controller, CoreWebView2Environment>> OpenProfileAsync(string folder)
        {
            var environment = await CoreWebView2Environment.CreateAsync(null, folder);
            // A window of messages: nothing is seen.
            var controller = await environment.CreateCoreWebView2ControllerAsync(new IntPtr(-3));
            return Tuple.Create(controller, environment);
        }

        /// <summary>Closes the browser and waits for its process to go: it holds the folder until then.</summary>
        private static async Task CloseProfileAsync(Tuple<CoreWebView2Controller, CoreWebView2Environment> profile)
        {
            var exited = new TaskCompletionSource<bool>();
            profile.Item2.BrowserProcessExited += (_, __) => exited.TrySetResult(true);
            profile.Item1.Close();
            await Task.WhenAny(exited.Task, Task.Delay(TimeSpan.FromSeconds(15)));
        }
    }
}
