using CefSharp;
using Microsoft.Web.WebView2.Core;
using Playnite.Atrio;
using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using CefSameSite = CefSharp.Enums.CookieSameSite;

namespace Playnite.WebView
{
    /// <summary>The cookies of the browser of Atrio (CEF). Its jar is one for every view.</summary>
    public class CefCookieJar : ICookieJar
    {
        private static readonly ILogger logger = LogManager.GetLogger();

        public Task<List<BridgeCookie>> ReadAsync() => ReadAllAsync();

        public Task WriteAsync(BridgeCookie cookie) => SetAsync(Cef.GetGlobalCookieManager(), cookie);

        public Task DeleteAsync(BridgeCookie cookie)
        {
            // Only that cookie: an expired copy with its domain and path replaces it. Deleting by name would also
            // take the ones of the same name in the host, the domain or other paths. HttpOnly, because only a cookie
            // with it can replace one that has it.
            cookie.Value = string.Empty;
            cookie.HttpOnly = true;
            cookie.Expires = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            return Cef.GetGlobalCookieManager().SetCookieAsync(CookieSync.GetUrl(cookie), ToCef(cookie));
        }

        public Task SaveAsync() => Cef.GetGlobalCookieManager().FlushStoreAsync();

        /// <summary>Every cookie, null while the browser of Atrio isn't running or doesn't answer in time.</summary>
        public static async Task<List<BridgeCookie>> ReadAllAsync(int timeoutMs = 15000)
        {
            if (!Cef.IsInitialized.GetValueOrDefault())
            {
                return null;
            }

            var deadline = timeoutMs > 0 ? DateTime.UtcNow.AddMilliseconds(timeoutMs) : DateTime.MaxValue;
            int RemainingMs()
            {
                if (timeoutMs <= 0)
                {
                    return 0;
                }

                var left = (int)(deadline - DateTime.UtcNow).TotalMilliseconds;
                return left > 0 ? left : 0;
            }

            var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            ICookieManager manager;
            using (var callback = new CookieManagerReadyCallback(() => ready.TrySetResult(true)))
            {
                manager = Cef.GetGlobalCookieManager(callback);
                if (manager == null)
                {
                    logger.Warn("The global cookie manager of Atrio is not available yet.");
                    return null;
                }

                if (timeoutMs > 0)
                {
                    var left = RemainingMs();
                    if (left <= 0 || await Task.WhenAny(ready.Task, Task.Delay(left)).ConfigureAwait(false) != ready.Task)
                    {
                        logger.Warn($"The cookie store of Atrio did not become ready within {timeoutMs} ms.");
                        return null;
                    }
                }
                else
                {
                    await ready.Task.ConfigureAwait(false);
                }
            }

            var visitTask = manager.VisitAllCookiesAsync();
            if (timeoutMs > 0)
            {
                var left = RemainingMs();
                if (left <= 0 || await Task.WhenAny(visitTask, Task.Delay(left)).ConfigureAwait(false) != visitTask)
                {
                    logger.Warn($"Reading cookies from the browser of Atrio timed out after {timeoutMs} ms.");
                    return null;
                }
            }

            var cookies = await visitTask.ConfigureAwait(false);
            if (cookies == null)
            {
                return null;
            }

            return cookies.Select(a => new BridgeCookie
            {
                Name = a.Name,
                Value = a.Value,
                Domain = a.Domain,
                Path = a.Path.IsNullOrEmpty() ? "/" : a.Path,
                Expires = a.Expires,
                HttpOnly = a.HttpOnly,
                Secure = a.Secure,
                SameSite = a.SameSite == CefSameSite.NoRestriction ? 1 : a.SameSite == CefSameSite.LaxMode ? 2 : a.SameSite == CefSameSite.StrictMode ? 3 : 0
            }).ToList();
        }

        private sealed class CookieManagerReadyCallback : ICompletionCallback
        {
            private readonly Action onComplete;

            public CookieManagerReadyCallback(Action onComplete)
            {
                this.onComplete = onComplete;
            }

            public bool IsDisposed { get; private set; }

            public void OnComplete()
            {
                onComplete?.Invoke();
            }

            public void Dispose()
            {
                IsDisposed = true;
            }
        }

        /// <summary>A cookie without HttpOnly can't replace one that has it: the second try keeps it.</summary>
        public static async Task<bool> SetAsync(ICookieManager manager, BridgeCookie cookie)
        {
            try
            {
                if (await manager.SetCookieAsync(CookieSync.GetUrl(cookie), ToCef(cookie)) ||
                    (!cookie.HttpOnly && await manager.SetCookieAsync(CookieSync.GetUrl(cookie), ToCef(cookie, true))))
                {
                    return true;
                }

                logger.Info($"The other browser refused the cookie {cookie.Name} of {cookie.Domain}.");
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Debug(e, $"Failed to pass the cookie {cookie.Name} of {cookie.Domain} from Edge.");
            }

            return false;
        }

        public static CefSharp.Cookie ToCef(BridgeCookie a, bool httpOnly = false)
        {
            return new CefSharp.Cookie
            {
                Name = a.Name,
                Value = a.Value,

                // A cookie of only one host goes without a domain: with one it would reach its subdomains.
                Domain = a.Domain.StartsWith(".") ? a.Domain : null,
                Path = a.Path,
                Expires = a.Expires,
                HttpOnly = a.HttpOnly || httpOnly,
                Secure = a.Secure,
                SameSite = a.SameSite == 1 ? CefSameSite.NoRestriction : a.SameSite == 3 ? CefSameSite.StrictMode : a.SameSite == 2 ? CefSameSite.LaxMode : CefSameSite.Unspecified
            };
        }
    }

    /// <summary>The cookies of one profile of the browser of Windows. Only on the thread that owns the browser.</summary>
    public class WindowsCookieJar : ICookieJar
    {
        private readonly CoreWebView2CookieManager manager;

        public WindowsCookieJar(CoreWebView2CookieManager manager)
        {
            this.manager = manager;
        }

        public async Task<List<BridgeCookie>> ReadAsync() => (await manager.GetCookiesAsync(null)).Select(FromCore).ToList();

        public Task WriteAsync(BridgeCookie cookie)
        {
            manager.AddOrUpdateCookie(ToCore(manager, cookie));
            return Task.CompletedTask;
        }

        public async Task DeleteAsync(BridgeCookie cookie)
        {
            foreach (var found in (await manager.GetCookiesAsync(null)).Where(a => FromCore(a).Key == cookie.Key))
            {
                manager.DeleteCookie(found);
            }
        }

        // The browser of Windows writes its cookies by itself.
        public Task SaveAsync() => Task.CompletedTask;

        public static BridgeCookie FromCore(CoreWebView2Cookie a)
        {
            return new BridgeCookie
            {
                Name = a.Name,
                Value = a.Value,
                Domain = a.Domain,
                Path = a.Path.IsNullOrEmpty() ? "/" : a.Path,
                Expires = a.IsSession ? (DateTime?)null : a.Expires,
                HttpOnly = a.IsHttpOnly,
                Secure = a.IsSecure,
                SameSite = a.SameSite == CoreWebView2CookieSameSiteKind.None ? 1 : a.SameSite == CoreWebView2CookieSameSiteKind.Strict ? 3 : 2
            };
        }

        public static CoreWebView2Cookie ToCore(CoreWebView2CookieManager manager, BridgeCookie a)
        {
            var cookie = manager.CreateCookie(a.Name, a.Value, a.Domain, a.Path);
            cookie.IsHttpOnly = a.HttpOnly;
            cookie.IsSecure = a.Secure;
            if (a.Expires.HasValue)
            {
                cookie.Expires = a.Expires.Value;
            }

            if (a.SameSite == 1)
            {
                cookie.SameSite = CoreWebView2CookieSameSiteKind.None;
                cookie.IsSecure = true;
            }
            else if (a.SameSite == 3)
            {
                cookie.SameSite = CoreWebView2CookieSameSiteKind.Strict;
            }
            else
            {
                cookie.SameSite = CoreWebView2CookieSameSiteKind.Lax;
            }

            return cookie;
        }
    }

    /// <summary>
    /// The sessions of the stores kept by Atrio itself, in a file inside the folder of the stores browser,
    /// encrypted by Windows for the current user (DPAPI): the browser of Windows drops the cookies of the session
    /// when its last page closes, so they need a home that lasts. Only the encrypted bytes ever reach the disk:
    /// no value in the file, in the temporary one, in the registry or in a log line. A save writes a new file,
    /// flushes it to disk, reads it back and only then replaces the old one, so a cut in the middle keeps what
    /// was there. A file that cannot be opened here (another user, another computer, damaged) is put aside with
    /// another name and the jar starts empty, with whatever the browser of Windows still has. A file that merely
    /// cannot be read right now (the antivirus, a backup) is not broken: reads are retried for half a second and,
    /// failing that, the jar answers null and writes nothing until the next try.
    /// </summary>
    public class ProtectedCookieJar : ICookieJar
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private static readonly byte[] magic = { (byte)'A', (byte)'T', (byte)'R', (byte)'I', (byte)'O', (byte)'1' };
        private readonly object gate = new object();
        private Dictionary<string, BridgeCookie> cookies;
        private bool dirty;

        public ProtectedCookieJar(string path)
        {
            FilePath = path;
        }

        public string FilePath { get; }

        /// <summary>Test seam: the next save fails its reading-back check, as a cut in the middle would.</summary>
        internal bool SabotageNextVerificationForTest { get; set; }

        public Task<List<BridgeCookie>> ReadAsync()
        {
            lock (gate)
            {
                if (!EnsureLoaded())
                {
                    return Task.FromResult<List<BridgeCookie>>(null);
                }

                PruneExpired();
                return Task.FromResult(cookies.Values.Select(Copy).ToList());
            }
        }

        public Task WriteAsync(BridgeCookie cookie)
        {
            if (cookie == null || string.IsNullOrEmpty(cookie.Name) || string.IsNullOrEmpty(cookie.Domain))
            {
                return Task.CompletedTask;
            }

            lock (gate)
            {
                if (!EnsureLoaded())
                {
                    return Task.CompletedTask;
                }

                cookies[cookie.Key] = Copy(cookie);
                dirty = true;
            }

            return Task.CompletedTask;
        }

        public Task DeleteAsync(BridgeCookie cookie)
        {
            if (cookie == null)
            {
                return Task.CompletedTask;
            }

            lock (gate)
            {
                if (!EnsureLoaded())
                {
                    return Task.CompletedTask;
                }

                if (cookies.Remove(cookie.Key))
                {
                    dirty = true;
                }
            }

            return Task.CompletedTask;
        }

        public Task SaveAsync()
        {
            lock (gate)
            {
                if (!EnsureLoaded())
                {
                    return Task.CompletedTask;
                }

                PruneExpired();
                if (dirty)
                {
                    SaveLocked();
                }
            }

            return Task.CompletedTask;
        }

        private void SaveLocked()
        {
            var expected = cookies.Values.Where(a => !Expired(a)).ToList();
            var encrypted = ProtectedData.Protect(Serialize(expected), null, DataProtectionScope.CurrentUser);
            var folder = Path.GetDirectoryName(FilePath);
            if (!string.IsNullOrEmpty(folder))
            {
                Directory.CreateDirectory(folder);
            }

            var temp = FilePath + ".tmp";
            using (var file = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                file.Write(encrypted, 0, encrypted.Length);
                file.Flush(true);
            }

            // The old file is not lost until the new one has been read back and checked.
            if (SabotageNextVerificationForTest)
            {
                SabotageNextVerificationForTest = false;
                throw new InvalidOperationException("The saved sessions of the stores did not verify.");
            }

            Verify(temp, expected);

            var backup = FilePath + ".bak";
            if (File.Exists(backup))
            {
                File.Delete(backup);
            }

            if (File.Exists(FilePath))
            {
                File.Replace(temp, FilePath, backup);
            }
            else
            {
                File.Move(temp, FilePath);
            }

            try
            {
                Verify(FilePath, expected);
            }
            catch
            {
                // Put the previous file back: it was only displaced, never lost.
                if (File.Exists(backup) && !File.Exists(FilePath))
                {
                    File.Move(backup, FilePath);
                }
                else if (File.Exists(backup) && File.Exists(FilePath))
                {
                    File.Replace(backup, FilePath, null);
                }

                throw;
            }

            if (File.Exists(backup))
            {
                File.Delete(backup);
            }

            dirty = false;
        }

        private void Verify(string path, List<BridgeCookie> expected)
        {
            var read = ReadEncrypted(path);
            var wanted = expected.ToDictionary(a => a.Key, a => CookieSync.Fingerprint(a));
            var found = read.ToDictionary(a => a.Key, a => CookieSync.Fingerprint(a));
            if (wanted.Count != found.Count || wanted.Any(a => !found.TryGetValue(a.Key, out var fingerprint) || fingerprint != a.Value))
            {
                throw new InvalidOperationException("The saved sessions of the stores did not verify.");
            }
        }

        /// <summary>False when the file could not be read at all: nothing is loaded, put aside or written, and the next call tries again.</summary>
        private bool EnsureLoaded()
        {
            if (cookies != null)
            {
                return true;
            }

            if (!File.Exists(FilePath))
            {
                // A save cut in the middle can leave the file gone with its backup beside it: that backup is
                // read back whole here and put in its place. Without either, if the passing mark is there the
                // file was lost: the mark and the pictures of the file and of Chromium go with it, like a
                // file put aside, so nothing is taken as signed out and the passing is done again.
                if (!TryRecoverBackup(out var busy))
                {
                    if (busy)
                    {
                        return false;
                    }
                }

                if (!File.Exists(FilePath))
                {
                    var folder = Path.GetDirectoryName(FilePath);
                    if (!string.IsNullOrEmpty(folder) && File.Exists(Path.Combine(folder, "atrio-sesiones-pasadas.txt")))
                    {
                        ForgetPassedAndPictures();
                    }

                    cookies = new Dictionary<string, BridgeCookie>();
                    dirty = false;
                    return true;
                }
            }

            if (!TryReadBytes(FilePath, out var encrypted, out var broken))
            {
                if (broken)
                {
                    // Read, but not whole: a damaged file, put aside like one that cannot be opened here.
                    PutAside();
                    cookies = new Dictionary<string, BridgeCookie>();
                    dirty = false;
                    return true;
                }

                return false;
            }

            try
            {
                var loaded = Decrypt(encrypted);
                cookies = new Dictionary<string, BridgeCookie>();
                foreach (var cookie in loaded)
                {
                    cookies[cookie.Key] = cookie;
                }

                dirty = false;
                return true;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                // Without values in the log: whatever went wrong, the file goes aside and we start empty.
                PutAside();
                cookies = new Dictionary<string, BridgeCookie>();
                dirty = false;
                return true;
            }
        }

        /// <summary>
        /// The file is gone but its backup is there (a change of file cut in the middle): if the backup reads
        /// back whole and opens here, it goes back to being the file. A backup that cannot be read yet leaves
        /// everything as it is for the next try (<paramref name="busy"/>); one that reads but does not open is
        /// put aside like a broken file, and the jar starts without a file.
        /// </summary>
        private bool TryRecoverBackup(out bool busy)
        {
            busy = false;
            var backup = FilePath + ".bak";
            if (!File.Exists(backup))
            {
                return false;
            }

            if (!TryReadBytes(backup, out var encrypted, out var broken))
            {
                if (broken)
                {
                    PutBackupAside(backup);
                }
                else
                {
                    busy = true;
                }

                return false;
            }

            try
            {
                Decrypt(encrypted);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                PutBackupAside(backup);
                return false;
            }

            try
            {
                File.Move(backup, FilePath);
                logger.Warn("The saved sessions of the stores were recovered from their backup.");
                return true;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Warn($"The backup of the saved sessions of the stores could not be put in its place ({e.GetType().Name}).");
                busy = true;
                return false;
            }
        }

        private void PutBackupAside(string backup)
        {
            try
            {
                var aside = backup + ".roto-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                File.Move(backup, aside);
                logger.Warn("The backup of the saved sessions of the stores could not be read either and was put aside.");
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Warn($"The backup of the saved sessions of the stores could not be put aside either ({e.GetType().Name}).");
            }
        }

        /// <summary>
        /// Reading the bytes apart from opening them: another program may hold the file for a moment (the
        /// antivirus, a backup), and that is retried for half a second in all. Only a file that ends there
        /// (EndOfStreamException, an IOException) is damaged rather than busy.
        /// </summary>
        private bool TryReadBytes(string path, out byte[] bytes, out bool broken)
        {
            bytes = null;
            broken = false;
            var deadline = DateTime.UtcNow.AddMilliseconds(500);
            while (true)
            {
                try
                {
                    bytes = File.ReadAllBytes(path);
                    return true;
                }
                catch (EndOfStreamException)
                {
                    broken = true;
                    return false;
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    if (DateTime.UtcNow >= deadline)
                    {
                        return false;
                    }

                    Thread.Sleep(50);
                }
            }
        }

        private bool PutAside()
        {
            var moved = false;
            try
            {
                var aside = FilePath + ".roto-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                File.Move(FilePath, aside);
                moved = true;
                logger.Warn("The saved sessions of the stores could not be read on this computer and were put aside; starting without them.");
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Warn($"The saved sessions of the stores could not be read ({e.GetType().Name}) and could not be put aside either.");
            }

            // Whether the file moved or not, it counts as lost: the mark and the pictures of the file and of
            // Chromium go, so what is missing is never taken as a sign out and the passing is done again.
            ForgetPassedAndPictures();
            return moved;
        }

        // A file put aside is starting from nothing, so the passing mark and the pictures of the file ('F') and
        // of Chromium ('C') go with it: the next startup fills the file again from Chromium, and what is missing
        // meanwhile counts as nobody signing out. The picture of the Windows browser ('W') stays.
        private void ForgetPassedAndPictures()
        {
            try
            {
                var folder = Path.GetDirectoryName(FilePath);
                if (string.IsNullOrEmpty(folder))
                {
                    return;
                }

                var passed = Path.Combine(folder, "atrio-sesiones-pasadas.txt");
                if (File.Exists(passed))
                {
                    File.Delete(passed);
                }

                var pictures = Path.Combine(folder, "atrio-sesiones.txt");
                if (File.Exists(pictures))
                {
                    var kept = File.ReadAllLines(pictures)
                        .Where(a => !a.StartsWith("C\t") && !a.StartsWith("F\t")).ToList();
                    if (kept.Count == 0)
                    {
                        File.Delete(pictures);
                    }
                    else
                    {
                        var temp = pictures + ".tmp";
                        File.WriteAllLines(temp, kept);
                        File.Replace(temp, pictures, null);
                    }
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Warn($"The mark and pictures of the sessions of the stores could not be removed ({e.GetType().Name}).");
            }
        }

        private void PruneExpired()
        {
            foreach (var key in cookies.Where(a => Expired(a.Value)).Select(a => a.Key).ToList())
            {
                cookies.Remove(key);
                dirty = true;
            }
        }

        private static bool Expired(BridgeCookie cookie) =>
            cookie.Expires.HasValue && cookie.Expires.Value.ToUniversalTime() <= DateTime.UtcNow;

        private static BridgeCookie Copy(BridgeCookie a) => new BridgeCookie
        {
            Name = a.Name,
            Value = a.Value,
            Domain = a.Domain,
            Path = a.Path.IsNullOrEmpty() ? "/" : a.Path,
            Expires = a.Expires,
            HttpOnly = a.HttpOnly,
            Secure = a.Secure,
            SameSite = a.SameSite
        };

        private static byte[] Serialize(IEnumerable<BridgeCookie> source)
        {
            var list = source.ToList();
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write(magic);
                writer.Write(list.Count);
                foreach (var cookie in list)
                {
                    writer.Write(cookie.Name ?? string.Empty);
                    writer.Write(cookie.Value ?? string.Empty);
                    writer.Write(cookie.Domain ?? string.Empty);
                    writer.Write(cookie.Path.IsNullOrEmpty() ? "/" : cookie.Path);
                    writer.Write(cookie.Expires?.ToUniversalTime().Ticks ?? -1L);
                    writer.Write(cookie.HttpOnly);
                    writer.Write(cookie.Secure);
                    writer.Write(cookie.SameSite);
                }

                writer.Flush();
                return stream.ToArray();
            }
        }

        private static List<BridgeCookie> ReadEncrypted(string path) => Decrypt(File.ReadAllBytes(path));

        private static List<BridgeCookie> Decrypt(byte[] encrypted) => Parse(ProtectedData.Unprotect(encrypted, null, DataProtectionScope.CurrentUser));

        private static List<BridgeCookie> Parse(byte[] plain)
        {
            using (var stream = new MemoryStream(plain))
            using (var reader = new BinaryReader(stream))
            {
                if (!reader.ReadBytes(magic.Length).SequenceEqual(magic))
                {
                    throw new InvalidDataException("bad header");
                }

                var count = reader.ReadInt32();
                if (count < 0 || count > 100000)
                {
                    throw new InvalidDataException("bad count");
                }

                var result = new List<BridgeCookie>();
                for (var i = 0; i < count; i++)
                {
                    var name = reader.ReadString();
                    var value = reader.ReadString();
                    var domain = reader.ReadString();
                    var cookiePath = reader.ReadString();
                    var ticks = reader.ReadInt64();
                    result.Add(new BridgeCookie
                    {
                        Name = name,
                        Value = value,
                        Domain = domain,
                        Path = cookiePath,
                        Expires = ticks < 0 ? (DateTime?)null : new DateTime(ticks, DateTimeKind.Utc),
                        HttpOnly = reader.ReadBoolean(),
                        Secure = reader.ReadBoolean(),
                        SameSite = reader.ReadInt32()
                    });
                }

                if (stream.Position != stream.Length)
                {
                    throw new InvalidDataException("trailing data");
                }

                return result;
            }
        }
    }

    /// <summary>The one home and the one jar of the sessions Atrio keeps itself, for every browser of Atrio.</summary>
    public static class DurableSessions
    {
        private static readonly Lazy<ProtectedCookieJar> file = new Lazy<ProtectedCookieJar>(
            () => new ProtectedCookieJar(FilePath));

        public static string FilePath => Path.Combine(PlaynitePaths.StoreBrowserPath, "atrio-sesiones.dat");

        /// <summary>It is only written after the sessions of Chromium have been saved and read back well.</summary>
        public static string PassedPath => Path.Combine(PlaynitePaths.StoreBrowserPath, "atrio-sesiones-pasadas.txt");

        public static ProtectedCookieJar File => file.Value;
    }
}
