using Playnite.Atrio;
using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;

namespace Playnite.WebView
{
    /// <summary>
    /// The sessions of the stores when the browser that serves them changes. There is one for the whole program,
    /// while each add-on has a factory of views of its own.
    ///
    /// With the Windows browser off, the browser of Atrio (Chromium) keeps the sessions, as always. With it on,
    /// Atrio itself keeps them, in an encrypted file: the Windows browser drops the cookies of the session when
    /// its last page closes. Turning it on passes Chromium's sessions once to that file (nothing is deleted
    /// there); turning it off passes what is new in the file back to Chromium, sign-outs included.
    /// </summary>
    internal static class StoreSessions
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private static readonly CefCookieJar cefJar = new CefCookieJar();
        private static readonly Lazy<SessionMirror> mirror = new Lazy<SessionMirror>(
            () => new SessionMirror(cefJar, Path.Combine(PlaynitePaths.StoreBrowserPath, "atrio-sesiones.txt")));
        private static readonly object gate = new object();
        private static Task transfer = Task.CompletedTask;
        private static volatile bool windowsOn;
        private static volatile char activeSide = 'C';

        internal static ICookieJar CefJarOverride { get; set; }
        internal static ProtectedCookieJar FileJarOverride { get; set; }
        internal static string PassedPathOverride { get; set; }
        internal static Action<bool> TransferOverride { get; set; }
        internal static Func<bool> WindowsAvailabilityOverride { get; set; }
        internal static SessionMirror MirrorOverride { get; set; }

        private static ICookieJar CurrentCefJar => CefJarOverride ?? cefJar;
        internal static ProtectedCookieJar CurrentFileJar => FileJarOverride ?? DurableSessions.File;
        private static string CurrentPassedPath => PassedPathOverride ?? DurableSessions.PassedPath;
        private static SessionMirror CurrentMirror => MirrorOverride ?? mirror.Value;

        public static SessionMirror Mirror => CurrentMirror;

        /// <summary>Whether the one-time passing of store sessions from Chromium to Atrio's file has already succeeded.</summary>
        internal static bool HasPassed => File.Exists(CurrentPassedPath);

        /// <summary>From now on, turning the Windows browser on or off takes the sessions along.</summary>
        public static void Watch(PlayniteSettings settings)
        {
            windowsOn = settings.StoreWebViewsUseWindowsBrowser;
            settings.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName == nameof(PlayniteSettings.StoreWebViewsUseWindowsBrowser))
                {
                    windowsOn = settings.StoreWebViewsUseWindowsBrowser;
                    Switched(settings.StoreWebViewsUseWindowsBrowser);
                }
            };

            if (windowsOn)
            {
                // It was already on when the program closed: the file was the side in use, so there is nothing
                // of Chromium's to replay (its cookies may even have been deleted since, on purpose).
                transfer = transfer.ContinueWith(_ => TurnOn(false), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
        }

        private static void Switched(bool toWindows)
        {
            if (!(WindowsAvailabilityOverride?.Invoke() ?? WebViewFactory.IsWindowsBrowserAvailable()))
            {
                return;
            }

            if (toWindows)
            {
                if (activeSide == 'C' && !HasPassed)
                {
                    CefTools.EnsureInitialized();
                }

                transfer = transfer.ContinueWith(_ =>
                {
                    TurnOn(true);
                    Transfer(true);
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
            else
            {
                // Chromium must be initialized on the window thread before queueing the background transfer,
                // never from inside the transfer task where Wait() could be blocking the window thread.
                CefTools.EnsureInitialized();
                transfer = transfer.ContinueWith(_ =>
                {
                    // While the file still serves, the view brings what the Windows browser got new into it.
                    var wasFile = activeSide == 'F';
                    Transfer(false);
                    if (wasFile && CefTools.IsInitialized)
                    {
                        Replay(CurrentFileJar, CurrentCefJar, 'C', true);
                        SwitchToCef();
                    }
                    else if (wasFile)
                    {
                        logger.Warn("Chromium could not be initialized when switching the stores back to it.");
                    }
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
            }
        }

        private static void TurnOn(bool replayCef)
        {
            if (EnsureFileMode())
            {
                // Just turned on: Chromium was in use until now, so what changed there and the sign-outs
                // there go into the file before the Windows browser is handed anything.
                if (replayCef)
                {
                    // The file's picture is not moved here: the mirror still has to see these as the file's
                    // changes and pass them on to the Windows browser (overwriting what it kept from before).
                    Replay(CurrentCefJar, CurrentFileJar, 'F', false);
                }

                Mirror.Activate();
            }
        }

        /// <summary>Whether the encrypted file is already the side that keeps the sessions.</summary>
        internal static bool IsFileMode => activeSide == 'F';

        /// <summary>
        /// The durable side becomes Atrio's own file. The first time, it is filled once with what Chromium has,
        /// asked through its own interface; the mark of "passed" is only written after saving and reading back
        /// well. Nothing is deleted in Chromium. False when Chromium cannot be asked yet: then the browsers go
        /// on as today and the passing is tried again before the next view.
        /// </summary>
        internal static bool EnsureFileMode()
        {
            lock (gate)
            {
                if (activeSide == 'F')
                {
                    return true;
                }

                if (!windowsOn)
                {
                    return false;
                }

                try
                {
                    if (File.Exists(CurrentPassedPath))
                    {
                        SwitchToFile();
                        return true;
                    }

                    if (!CefTools.IsInitialized)
                    {
                        logger.Warn("The sessions of the stores could not be passed yet: the browser of Atrio is not running.");
                        return false;
                    }

                    var fromCef = CefCookieJar.ReadAllAsync().GetAwaiter().GetResult();
                    if (fromCef == null)
                    {
                        logger.Warn("The sessions of the stores could not be passed yet: the browser of Atrio is not answering.");
                        return false;
                    }

                    if (!FillFile(CurrentFileJar, fromCef, WritePassedMark))
                    {
                        return false;
                    }

                    SwitchToFile();
                    return true;
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    logger.Warn(e, "Failed to pass the sessions of the stores to the keeping of Atrio.");
                    return false;
                }
            }
        }

        /// <summary>
        /// Puts into the file what it lacks of <paramref name="fromCef"/>, without overwriting what it already
        /// has (written by the Browser tab before the passing, or by an earlier save whose mark was lost):
        /// then it saves, reads it back, checks that both sets are there, and only then calls
        /// <paramref name="writeMark"/>. False when Chromium hasn't answered (<paramref name="fromCef"/> null),
        /// when the file cannot be read at all, or when the reading back doesn't match: no mark either way,
        /// and the passing is tried again.
        /// </summary>
        internal static bool FillFile(ProtectedCookieJar jar, List<BridgeCookie> fromCef, Action writeMark)
        {
            if (fromCef == null)
            {
                logger.Warn("The sessions of the stores could not be passed yet: the browser of Atrio is not answering.");
                return false;
            }

            var existing = jar.ReadAsync().GetAwaiter().GetResult();
            if (existing == null)
            {
                logger.Warn("The sessions of the stores could not be passed yet: the file of Atrio cannot be read.");
                return false;
            }

            var have = CookieSync.Index(existing);
            var missing = fromCef.Where(a => !have.ContainsKey(a.Key)).ToList();
            foreach (var cookie in missing)
            {
                jar.WriteAsync(cookie).GetAwaiter().GetResult();
            }

            jar.SaveAsync().GetAwaiter().GetResult();
            var reread = new ProtectedCookieJar(jar.FilePath).ReadAsync().GetAwaiter().GetResult();
            var expected = existing.Concat(missing).ToList();
            if (!SameCookies(expected, reread))
            {
                logger.Warn("The sessions of the stores did not verify after being passed; it will be tried again.");
                return false;
            }

            writeMark();
            logger.Info($"Sessions of the stores passed to the keeping of Atrio: {reread.Count} cookies.");
            return true;
        }

        private static bool SameCookies(List<BridgeCookie> a, List<BridgeCookie> b)
        {
            if (a == null || b == null)
            {
                return false;
            }

            var now = DateTime.UtcNow;
            var inA = CookieSync.Index(a.Where(c => c.Expires == null || c.Expires.Value.ToUniversalTime() > now));
            var inB = CookieSync.Index(b.Where(c => c.Expires == null || c.Expires.Value.ToUniversalTime() > now));
            return inA.Count == inB.Count &&
                   inA.All(c => inB.TryGetValue(c.Key, out var other) && CookieSync.Fingerprint(other) == CookieSync.Fingerprint(c.Value));
        }

        private static void WritePassedMark()
        {
            var passedPath = CurrentPassedPath;
            var folder = Path.GetDirectoryName(passedPath);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            var temp = passedPath + ".tmp";
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                var text = System.Text.Encoding.UTF8.GetBytes("1\n");
                file.Write(text, 0, text.Length);
                file.Flush(true);
            }

            if (File.Exists(passedPath))
            {
                File.Replace(temp, passedPath, null);
            }
            else
            {
                File.Move(temp, passedPath);
            }
        }

        private static void SwitchToFile()
        {
            Mirror.SwitchBundled(CurrentFileJar, 'F');
            activeSide = 'F';
        }

        private static void SwitchToCef()
        {
            Mirror.SwitchBundled(CurrentCefJar, 'C');
            activeSide = 'C';
        }

        /// <summary>
        /// Passes to <paramref name="to"/> what changed in <paramref name="from"/> since <paramref name="to"/>
        /// was last in step with it (its picture under <paramref name="toSide"/>): new and changed cookies go,
        /// and the ones that went away are deleted there when it still has them as they were. What only
        /// <paramref name="to"/> has is left alone. With <paramref name="updatePicture"/>, <paramref name="to"/>'s
        /// picture is moved to what it has now; without it, the next mirror sync sees the changes itself.
        /// </summary>
        private static void Replay(ICookieJar from, ICookieJar to, char toSide, bool updatePicture)
        {
            try
            {
                var fromList = from.ReadAsync().GetAwaiter().GetResult();
                if (fromList == null)
                {
                    return;
                }

                var toList = to.ReadAsync().GetAwaiter().GetResult();
                if (toList == null)
                {
                    return;
                }

                // The picture is read after both sides: reading the file may have put it aside and removed
                // this picture, and what is missing then is not a sign out.
                var baseline = Mirror.LoadSidePicture(toSide);

                var fromNow = CookieSync.Index(fromList);
                var toNow = CookieSync.Index(toList);
                var writes = fromNow.Values.Where(c => !baseline.TryGetValue(c.Key, out var fingerprint) || fingerprint != CookieSync.Fingerprint(c)).ToList();
                var deletes = baseline.Keys.Where(k => !fromNow.ContainsKey(k) &&
                    toNow.TryGetValue(k, out var there) && CookieSync.Fingerprint(there) == baseline[k]).ToList();

                foreach (var key in deletes)
                {
                    var gone = CookieSync.FromKey(key);
                    if (gone == null)
                    {
                        continue;
                    }

                    try
                    {
                        to.DeleteAsync(gone).GetAwaiter().GetResult();
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException))
                    {
                        logger.Debug(e, $"Failed to delete the cookie {gone.Name} of {gone.Domain}.");
                    }
                }

                foreach (var cookie in writes)
                {
                    try
                    {
                        to.WriteAsync(cookie).GetAwaiter().GetResult();
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException))
                    {
                        logger.Debug(e, $"Failed to pass the cookie {cookie.Name} of {cookie.Domain}.");
                    }
                }

                to.SaveAsync().GetAwaiter().GetResult();
                if (updatePicture)
                {
                    var after = to.ReadAsync().GetAwaiter().GetResult() ?? toList;
                    Mirror.SaveSidePicture(toSide, CookieSync.Picture(after));
                }
                if (writes.Count + deletes.Count > 0)
                {
                    logger.Info($"Sessions of the stores: {writes.Count} cookies passed ({deletes.Count} gone).");
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Warn(e, "Failed to pass the sessions of the stores to the other side.");
            }
        }

        /// <summary>
        /// A view of the Windows browser brings both up to date when it is created and when it closes. The storage of
        /// the pages that sign in with it goes from the browser that was in use to the other one.
        /// </summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Transfer(bool toWindows)
        {
            if (TransferOverride != null)
            {
                TransferOverride(toWindows);
                return;
            }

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

            if (windowsOn && activeSide == 'C')
            {
                try
                {
                    if (EnsureFileMode())
                    {
                        Mirror.Activate();
                    }
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    logger.Warn(e, "Failed to pass the sessions of the stores to the keeping of Atrio.");
                }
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

            if (activeSide == 'F')
            {
                try
                {
                    CurrentFileJar.SaveAsync().GetAwaiter().GetResult();
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    logger.Warn(e, "Failed to save the sessions of the stores.");
                }
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SyncOpenViews()
        {
            try
            {
                WindowsWebView.SyncOpenViews();
                WindowsWebView.ReleaseKeepAlive();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Error(e, "Failed to bring back the sessions of the stores.");
            }
        }
    }
}
