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
    /// The sessions of the stores. There is one for the whole program, while each add-on has a factory
    /// of views of its own.
    ///
    /// The browser of Windows (WebView2) is the only browser left for the stores, and Atrio itself keeps
    /// their sessions in the encrypted file inside the folder of the stores browser: the Windows browser
    /// drops the cookies of the session when its last page closes. Whoever updates from a version that
    /// already kept the sessions in that file (1.22.0 and later) keeps them untouched. Sessions that only
    /// ever lived in the old Chromium browser cannot be read any more and are not passed; the file then
    /// starts empty and the person signs in again in the stores.
    /// </summary>
    internal static class StoreSessions
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private static readonly Lazy<SessionMirror> mirror = new Lazy<SessionMirror>(() =>
        {
            var jar = DurableSessions.File;
            var created = new SessionMirror(jar, Path.Combine(PlaynitePaths.StoreBrowserPath, "atrio-sesiones.txt"));
            created.SwitchBundled(jar, 'F');
            return created;
        });
        private static readonly object gate = new object();
        private static Task transfer = Task.CompletedTask;
        private static volatile char activeSide = 'F';
        private static bool activated;

        internal static ProtectedCookieJar FileJarOverride { get; set; }
        internal static string PassedPathOverride { get; set; }
        internal static SessionMirror MirrorOverride { get; set; }

        internal static ProtectedCookieJar CurrentFileJar => FileJarOverride ?? DurableSessions.File;
        private static string CurrentPassedPath => PassedPathOverride ?? DurableSessions.PassedPath;
        private static SessionMirror CurrentMirror => MirrorOverride ?? mirror.Value;

        public static SessionMirror Mirror => CurrentMirror;

        /// <summary>Whether the sessions of the stores already live in the file of Atrio.</summary>
        internal static bool HasPassed => File.Exists(CurrentPassedPath);

        /// <summary>From now on the file of Atrio is the side that keeps the sessions of the stores.</summary>
        public static void Watch(PlayniteSettings settings)
        {
            transfer = transfer.ContinueWith(_ =>
            {
                if (EnsureFileMode())
                {
                    Mirror.Activate();
                }
            }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        /// <summary>Whether the encrypted file is already the side that keeps the sessions.</summary>
        internal static bool IsFileMode => activeSide == 'F' && activated;

        /// <summary>
        /// The durable side becomes Atrio's own file. What is already in that file stays untouched: whoever
        /// updates from 1.22.0 keeps those sessions. Only when neither the mark of "passed" nor the file
        /// itself is there did the sessions live solely in the old Chromium browser, which can no longer
        /// be asked: the file then starts empty, the mark is written, and nothing is taken as a sign-out.
        /// </summary>
        internal static bool EnsureFileMode()
        {
            lock (gate)
            {
                if (activated)
                {
                    return true;
                }

                try
                {
                    if (!File.Exists(CurrentPassedPath))
                    {
                        if (File.Exists(CurrentFileJar.FilePath))
                        {
                            WritePassedMarkQuietly();
                        }
                        else
                        {
                            if (Directory.Exists(PlaynitePaths.BrowserCachePath))
                            {
                                logger.Warn("The sessions of the stores from the old browser of Atrio could not be passed: " +
                                            "they only lived there, and that browser no longer exists. The stores will ask to sign in again.");
                            }

                            // Nothing to fill the file with: mark the (empty) file as the keeper, so the
                            // mirror starts clean and an empty browser is never read as a sign-out.
                            WritePassedMarkQuietly();
                        }
                    }

                    SwitchToFile();
                    activated = true;
                    return true;
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    logger.Warn(e, "Failed to prepare the keeping of the sessions of the stores.");
                    return false;
                }
            }
        }

        private static void WritePassedMarkQuietly()
        {
            try
            {
                WritePassedMark();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Warn(e, "The mark of the sessions of the stores could not be written; it will be tried again.");
            }
        }

        /// <summary>
        /// Puts into the file what it lacks of <paramref name="fromCef"/>, without overwriting what it already
        /// has: then it saves, reads it back, checks that both sets are there, and only then calls
        /// <paramref name="writeMark"/>. Kept from when the sessions were passed over from the old browser.
        /// </summary>
        internal static bool FillFile(ProtectedCookieJar jar, List<BridgeCookie> fromCef, Action writeMark)
        {
            if (fromCef == null)
            {
                logger.Warn("The sessions of the stores could not be passed yet: the continuing side is not answering.");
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

        /// <summary>Before a view is made: the preparation of the sessions finishes first.</summary>
        public static void Wait()
        {
            if (!transfer.IsCompleted && !transfer.Wait(TimeSpan.FromSeconds(30)))
            {
                logger.Warn("The sessions of the stores are still on their way.");
            }

            if (!activated)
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
                    logger.Warn(e, "Failed to prepare the keeping of the sessions of the stores.");
                }
            }
        }

        /// <summary>Before the program closes: what an open page of the Windows browser got new comes back.</summary>
        public static void Flush()
        {
            Wait();
            if (mirror.IsValueCreated || MirrorOverride != null)
            {
                SyncOpenViews();
            }

            try
            {
                CurrentFileJar.SaveAsync().GetAwaiter().GetResult();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Warn(e, "Failed to save the sessions of the stores.");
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
