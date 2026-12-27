using CefSharp;
using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.SDK.Plugins;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace SessionsTest
{
    /// <summary>
    /// Does what a store add-on does (sign in, ask who is signed in, sign out) against the fake store of
    /// test_sessions.py, switching the browser of the stores in between. One stage per run of the program.
    /// </summary>
    public class SessionsTestPlugin : GenericPlugin
    {
        public override Guid Id { get; } = Guid.Parse("7c0f3f3e-52a1-4a51-9d55-0f6f0c1a9d70");

        private readonly IPlayniteAPI api;
        private string store;
        private string resultFile;

        public SessionsTestPlugin(IPlayniteAPI api) : base(api)
        {
            this.api = api;
        }

        public override void OnApplicationStarted(OnApplicationStartedEventArgs args)
        {
            var stage = Environment.GetEnvironmentVariable("ATRIO_SESSIONS_STAGE");
            store = Environment.GetEnvironmentVariable("ATRIO_SESSIONS_STORE");
            resultFile = Environment.GetEnvironmentVariable("ATRIO_SESSIONS_RESULT");
            if (string.IsNullOrEmpty(stage))
            {
                return;
            }

            Task.Run(() =>
            {
                try
                {
                    Run(stage);
                    Write("END " + stage);
                }
                catch (Exception e)
                {
                    Write("FAIL stage " + stage + " threw: " + e);
                }
                finally
                {
                    api.MainView.UIDispatcher.BeginInvoke(new Action(Quit));
                }
            });
        }

        private void Run(string stage)
        {
            switch (stage)
            {
                case "1":
                    // Signed in with the browser of today.
                    Browser("off: the views are the ones of today", "OffscreenWebView");
                    Visit("/login?user=ana");
                    Expect("signed in with the browser of Atrio", "ana", "ana");
                    var expiry = Expiry("remember");

                    Switch(true);
                    Browser("on: the views are of the Windows browser", "WindowsWebView");
                    Expect("turning it on keeps the session (HttpOnly, of the session and lasting)", "ana", "ana");
                    Same("the lasting cookie keeps its date", expiry, Expiry("remember"));
                    Check("the browser of Atrio keeps its own cookies", BundledValue("session") == "ana", BundledValue("session"));

                    Pause();
                    Expect("still in after the Windows browser closed and started again", "ana", "ana");

                    // A sign in done in a window, which is where the person signs in.
                    SignInInWindow("berta");
                    Pause();
                    Expect("a sign in in a window of the Windows browser stays", "berta", "berta");

                    Switch(false);
                    Browser("off again", "OffscreenWebView");
                    Expect("turning it off brings the new session back", "berta", "berta");

                    Switch(true);
                    Expect("on again", "berta", "berta");
                    Visit("/logout");
                    Expect("signed out in the Windows browser", "none", null);
                    Switch(false);
                    Expect("the sign out counts in the browser of Atrio", "none", null);

                    Visit("/login?user=carla");
                    Expect("signed in again with the browser of Atrio", "carla", "carla");
                    Switch(true);
                    Expect("turning it on takes the newest session", "carla", "carla");
                    break;

                case "2":
                    // The program has been closed and opened again with the option on.
                    Browser("restart: still on", "WindowsWebView");
                    Expect("after closing the program the session is still there", "carla", "carla");
                    SignInInTab("eva");
                    Visit("/login?user=dani");
                    Expect("signed in with the Windows browser", "dani", "dani");
                    break;

                case "3":
                    Browser("restart: still on", "WindowsWebView");
                    Expect("after closing again, what was signed in on the Windows browser", "dani", "dani");
                    Switch(false);
                    Expect("and turning it off keeps it", "dani", "dani");
                    break;

                case "4":
                    Browser("restart: off", "OffscreenWebView");
                    Expect("after closing the program with it off", "dani", "dani");
                    break;

                case "5":
                    // What a page can do, first with the browser of Atrio and then with the one of Windows.
                    var popupBefore = BundledValue("popupclick");
                    Probes("off");
                    Switch(true);
                    Browser("probes: on", "WindowsWebView");
                    Probes("on");
                    Switch(false);
                    Check("a sign in done in a pop-up reaches the browser of Atrio when turning it off",
                        WaitBundledChanged("popupclick", popupBefore), BundledValue("popupclick") ?? "none");
                    break;

                case "6":
                    // Signed in with the browser of today, turned on (the sessions pass to the keeping of Atrio),
                    // and then every cookie of the browser of Atrio is deleted through its own interface.
                    Browser("file keeping: off at first", "OffscreenWebView");
                    Visit("/login?user=fran");
                    Expect("signed in with the browser of Atrio (file case)", "fran", "fran");
                    Switch(true);
                    Browser("file keeping: on", "WindowsWebView");
                    // Only the cookies are judged here: the keeping of them is what this case is about.
                    Expect("turning it on passes the session to the keeping of Atrio", "fran", null);
                    DeleteBundledCookies();
                    Check("the browser of Atrio no longer has the session cookie",
                        BundledValue("session") == null, BundledValue("session") ?? "none");
                    Pause();
                    break;

                case "7":
                    // The program has been closed and opened again, with the option on and Chromium emptied.
                    RapidOpenReadClose("fran");
                    Browser("file keeping: restart still on", "WindowsWebView");
                    Expect("still in after the browser of Atrio lost its cookies", "fran", null);
                    break;
            }
        }

        // The "Browser" tab of the program is a third browser: a sign in there has to reach the stores too.
        private void SignInInTab(string user)
        {
            api.MainView.UIDispatcher.Invoke(new Action(() => Program("Playnite.Commands.GlobalCommands").
                GetMethod("NavigateUrlInside").Invoke(null, new object[] { store + "/login?user=" + user })));
            var page = string.Empty;
            for (var i = 0; i < 40 && !page.Contains("session=" + user); i++)
            {
                Thread.Sleep(1000);
                page = Visit("/account");
            }

            Check("a sign in in the Browser tab reaches the stores", Regex.IsMatch(page,
                SignedIn(user)), page.Replace('\n', ' '));
        }

        private void Probes(string option)
        {
            Probe(option, "dialog", () => Offscreen("/probe/dialog"));
            Probe(option, "password", () => Offscreen("/probe/password"));
            Probe(option, "download", () =>
            {
                using (var view = api.WebViews.CreateOffscreenView())
                {
                    view.NavigateAndWait(store + "/probe/before");
                    view.NavigateAndWait(store + "/probe/file");
                    // Closing the view would cancel a download still on its way.
                    var folder = Environment.GetEnvironmentVariable("ATRIO_SESSIONS_DOWNLOADS_" + option);
                    var waited = 0;
                    for (; waited < 30 && !Directory.GetFiles(folder, "*.bin").Any(); waited++)
                    {
                        Thread.Sleep(1000);
                    }

                    Write("download " + option + " waited " + waited + " s");
                    return view.GetPageText();
                }
            });
            Probe(option, "permission", () => InWindow("/probe/permission", a => a.Contains("notification=") && !a.Contains("pending"), 9));
            Probe(option, "popup", () => InWindow("/probe/popup", a => a.Contains("message="), 10));
            Probe(option, "identity", () => InWindow("/probe/identity", a => a.Contains("script="), 8));

            Probe(option, "popup-click", () => InWindow("/probe/popup-click", a => a.Contains("message="), 10, Click));

            Probe(option, "download-window", () => DownloadInWindow(option));
        }

        private string DownloadInWindow(string option)
        {
            var folder = Environment.GetEnvironmentVariable("ATRIO_SESSIONS_DOWNLOADS_" + option);
            var before = Directory.GetFiles(folder, "*.bin").Length;
            var saved = false;
            InWindow("/probe/before", a => a.Contains("before the download"), 8, view =>
            {
                view.Navigate(store + "/probe/file");
                for (var i = 0; i < 60 && !saved; i++)
                {
                    Thread.Sleep(250);
                    saved = Directory.GetFiles(folder, "*.bin").Length > before;
                }
            });
            return saved ? "saved" : "not saved";
        }

        // A real click, which is what lets a page open a window. No add-on can give one: taken by reflection.
        private void Click(IWebView view)
        {
            const BindingFlags hidden = BindingFlags.Instance | BindingFlags.NonPublic;
            var core = view.GetType().GetField("core", hidden)?.GetValue(view);
            if (core != null)
            {
                var thread = (System.Windows.Threading.Dispatcher)Program("Playnite.WebView.BrowserThread").GetProperty("Dispatcher").GetValue(null);
                foreach (var type in new[] { "mousePressed", "mouseReleased" })
                {
                    var mouse = "{\"type\":\"" + type + "\",\"x\":100,\"y\":100,\"button\":\"left\",\"clickCount\":1}";
                    var sent = (Task)thread.Invoke(new Func<object>(() => core.GetType().GetMethod("CallDevToolsProtocolMethodAsync").
                        Invoke(core, new object[] { "Input.dispatchMouseEvent", mouse })));
                    sent.Wait(5000);
                }

                return;
            }

            object browser = null;
            api.MainView.UIDispatcher.Invoke(new Action(() => browser = view.WindowHost.FindName("Browser")));
            var host = ((IWebBrowser)browser).GetBrowser().GetHost();
            foreach (var up in new[] { false, true })
            {
                host.SendMouseClickEvent(new MouseEvent(100, 100, CefEventFlags.None), MouseButtonType.Left, up, 1);
            }
        }

        private void Probe(string option, string name, Func<string> probe)
        {
            string result;
            try
            {
                var running = Task.Run(probe);
                result = running.Wait(45000) ? running.Result : "no answer";
            }
            catch (Exception e)
            {
                result = "threw " + e.GetBaseException().GetType().Name;
            }

            Write($"PROBE {option} {name}: {(result ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim()}");
        }

        private string Offscreen(string path)
        {
            using (var view = api.WebViews.CreateOffscreenView())
            {
                return Read(view, path);
            }
        }

        /// <summary>The text of a page shown in a window, once it says what is expected or the time is over.</summary>
        private string InWindow(string path, Func<string, bool> done, int seconds, Action<IWebView> once = null)
        {
            IWebView view = null;
            api.MainView.UIDispatcher.Invoke(new Action(() =>
            {
                view = api.WebViews.CreateView(800, 600);
                view.Navigate(store + path);
                view.Open();
            }));

            try
            {
                var page = string.Empty;
                if (once != null)
                {
                    // Once the page is there.
                    for (var i = 0; i < 40 && string.IsNullOrWhiteSpace(page); i++)
                    {
                        Thread.Sleep(200);
                        page = view.GetPageText() ?? string.Empty;
                    }

                    Thread.Sleep(500);
                    once(view);
                }

                for (var i = 0; i < seconds * 5 && !done(page); i++)
                {
                    Thread.Sleep(200);
                    page = view.GetPageText() ?? string.Empty;
                }

                return page;
            }
            finally
            {
                api.MainView.UIDispatcher.Invoke(new Action(() =>
                {
                    view.Close();
                    view.Dispose();
                }));
            }
        }

        // The program itself, by reflection: an add-on cannot reference Playnite.dll, and the test needs to turn the
        // option of the settings on and off and to close the program.
        private static Type Program(string name) =>
            AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "Playnite").GetType(name, true);

        private static object Application() => Program("Playnite.PlayniteApplication").GetProperty("Current").GetValue(null);

        private void Switch(bool on)
        {
            api.MainView.UIDispatcher.Invoke(new Action(() =>
            {
                var application = Application();
                var settings = application.GetType().GetProperty("AppSettings").GetValue(application);
                settings.GetType().GetProperty("StoreWebViewsUseWindowsBrowser").SetValue(settings, on);
            }));
        }

        private static void Quit()
        {
            var application = Application();
            application.GetType().GetMethod("Quit", new[] { typeof(bool) }).Invoke(application, new object[] { true });
        }

        // The browser of Windows closes its process shortly after its last view: give it time to.
        private static void Pause() => Thread.Sleep(5000);

        private string Read(IWebView view, string path)
        {
            view.NavigateAndWait(store + path);
            return view.GetPageText();
        }

        private string Visit(string path)
        {
            using (var view = api.WebViews.CreateOffscreenView())
            {
                return Read(view, path);
            }
        }

        private void Browser(string what, string expected)
        {
            using (var view = api.WebViews.CreateOffscreenView())
            {
                Check(what, view.GetType().Name == expected, view.GetType().Name);
            }
        }

        // What the store says of the cookies it was sent.
        private static string SignedIn(string user) =>
            $@"session={user}\s+remember={user}\s+plain={user}\s+cross={user}\s+shared={user}\s+odd={user}\b";

        private string Host => new Uri(store).Host;

        /// <summary>Who the store says is signed in, by its cookies and by the storage of its page.</summary>
        private void Expect(string what, string cookies, string storage)
        {
            var page = Visit("/account");
            var good = Regex.IsMatch(page, SignedIn(cookies)) &&
                       (storage == null || Regex.IsMatch(page, $@"storage={storage}\b"));
            Check(what, good, page.Replace('\n', ' ').Replace('\r', ' '));
        }

        private DateTime? Expiry(string name)
        {
            using (var view = api.WebViews.CreateOffscreenView())
            {
                Read(view, "/account");
                return view.GetCookies().FirstOrDefault(a => a.Name == name && a.Domain == Host)?.Expires?.ToUniversalTime();
            }
        }

        /// <summary>A cookie of the encrypted file Atrio keeps itself.</summary>
        private string FileValue(string name)
        {
            var file = Program("Playnite.WebView.DurableSessions").GetProperty("File").GetValue(null);
            var task = (Task)file.GetType().GetMethod("ReadAsync").Invoke(file, null);
            task.GetAwaiter().GetResult();
            var list = (System.Collections.IEnumerable)task.GetType().GetProperty("Result").GetValue(task);
            foreach (var item in list)
            {
                var type = item.GetType();
                var cookieName = (string)type.GetProperty("Name").GetValue(item);
                var domain = (string)type.GetProperty("Domain").GetValue(item);
                if (cookieName == name && domain == Host)
                {
                    return (string)type.GetProperty("Value").GetValue(item);
                }
            }

            return null;
        }

        private void RapidOpenReadClose(string user)
        {
            var failed = 0;
            var firstDetail = string.Empty;
            for (var i = 1; i <= 20; i++)
            {
                string viewValue;
                using (var view = api.WebViews.CreateOffscreenView())
                {
                    viewValue = view.GetCookies().FirstOrDefault(a => a.Name == "session" && a.Domain == Host)?.Value;
                }

                var fileValue = FileValue("session");
                if (viewValue != user || fileValue != user)
                {
                    failed++;
                    if (string.IsNullOrEmpty(firstDetail))
                    {
                        firstDetail = $"run {i}: view={viewValue ?? "none"}, file={fileValue ?? "none"}";
                    }
                }
            }

            Write($"INFO rapid open/read/close: {failed}/20 failed" + (failed > 0 ? $" ({firstDetail})" : string.Empty));
            Check("20 rapid open/read/close views keep the session cookie in view and file", failed == 0,
                $"{failed}/20 failed ({firstDetail})");
            Expect("after 20 rapid views, the store still says who is signed in", user, null);
            var finalFile = FileValue("session");
            Check("after 20 rapid views, the session cookie is still in the encrypted file",
                finalFile == user, finalFile ?? "none");
        }

        /// <summary>A cookie of the browser of Atrio, asked to it directly: with the option on there are no views of it.</summary>
        private string BundledValue(string name) =>
            Cef.GetGlobalCookieManager().VisitAllCookiesAsync().GetAwaiter().GetResult().
                FirstOrDefault(a => a.Name == name && a.Domain == Host)?.Value;

        private bool WaitBundledChanged(string name, string before)
        {
            for (var i = 0; i < 50; i++)
            {
                var now = BundledValue(name);
                if (now != null && now != before)
                {
                    return true;
                }

                Thread.Sleep(200);
            }

            return false;
        }

        /// <summary>Deletes every cookie of the browser of Atrio, through its own interface.</summary>
        private void DeleteBundledCookies()
        {
            var manager = Cef.GetGlobalCookieManager();
            var cookies = manager.VisitAllCookiesAsync().GetAwaiter().GetResult();
            foreach (var cookie in cookies)
            {
                manager.DeleteCookiesAsync(cookie.Domain, cookie.Name).GetAwaiter().GetResult();
            }

            manager.FlushStoreAsync().GetAwaiter().GetResult();
        }

        private void SignInInWindow(string user)
        {
            IWebView view = null;
            api.MainView.UIDispatcher.Invoke(new Action(() =>
            {
                view = api.WebViews.CreateView(800, 600);
                view.Navigate(store + "/login?user=" + user);
                view.Open();
            }));

            var page = string.Empty;
            for (var i = 0; i < 100 && !page.Contains("welcome " + user); i++)
            {
                Thread.Sleep(200);
                page = view.GetPageText() ?? string.Empty;
            }

            Check("the window loaded the sign in", page.Contains("welcome " + user), page);
            api.MainView.UIDispatcher.Invoke(new Action(() =>
            {
                view.Close();
                view.Dispose();
            }));
        }

        private void Same(string what, DateTime? before, DateTime? after)
        {
            Check(what, before != null && after != null && Math.Abs((before.Value - after.Value).TotalSeconds) < 5, $"{before:o} / {after:o}");
        }

        private void Check(string what, bool good, string detail)
        {
            Write((good ? "PASS " : "FAIL ") + what + (good ? string.Empty : ": " + detail));
        }

        private void Write(string line) => File.AppendAllText(resultFile, line + Environment.NewLine);
    }
}
