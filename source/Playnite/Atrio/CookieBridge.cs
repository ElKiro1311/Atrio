using CefSharp;
using Microsoft.Web.WebView2.Core;
using Playnite.SDK;
using Playnite.WebView;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Playnite.Atrio
{
    /// <summary>
    /// The sessions of the browser of Edge and of the other one, which the friends of Steam, the installs without
    /// the store and the add-ons read. The other side is the browser of Atrio, or, while the Windows browser serves
    /// the stores, the encrypted file where Atrio now keeps those sessions: a sign in here reaches the stores
    /// either way. Each side gets what changed on the other since the last time: new cookies, changed ones and the
    /// ones that went away, so signing out also counts. Each side is compared with its own picture, kept on disk as
    /// fingerprints, so a restart doesn't make an old session of one side overwrite a newer one of the other, and a
    /// cookie one engine refuses is never taken as gone.
    /// </summary>
    public class CookieBridge
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private static readonly CefCookieJar cefJar = new CefCookieJar();
        private readonly SemaphoreSlim busy = new SemaphoreSlim(1, 1);
        private readonly string picturePath;
        private readonly Func<bool> useFileMode;
        private Dictionary<string, string> lastCef;
        private Dictionary<string, string> lastEdge;
        private bool firstFromEdge = true;
        private bool remembered;
        private string savedText;

        /// <summary>The file of Atrio that keeps the sessions; tests put theirs in its place.</summary>
        private static ProtectedCookieJar FileJar => StoreSessions.CurrentFileJar;

        public CookieBridge(string picturePath) : this(picturePath, null)
        {
        }

        public CookieBridge(string picturePath, Func<bool> useFileMode)
        {
            this.picturePath = picturePath;
            this.useFileMode = useFileMode;
        }

        /// <summary>
        /// Whether the durable side is the file of Atrio. The Browser tab never writes into the file before
        /// the sessions have been passed to it: with the setting on but the file not yet the guardian, the
        /// passing is tried first, off the window thread. If Chromium doesn't answer, this time goes on with
        /// Chromium, as today.
        /// </summary>
        private async Task<bool> FileModeAsync()
        {
            if (useFileMode == null || !useFileMode())
            {
                return false;
            }

            if (StoreSessions.IsFileMode)
            {
                return true;
            }

            await Task.Run(() => StoreSessions.EnsureFileMode());
            return StoreSessions.IsFileMode;
        }

        private ICookieJar DurableJar(bool fileMode) => fileMode ? (ICookieJar)FileJar : cefJar;

        private Task<List<BridgeCookie>> ReadDurableAsync(bool fileMode) => DurableJar(fileMode).ReadAsync();

        private async Task<bool> WriteDurableAsync(BridgeCookie cookie, bool fileMode)
        {
            if (fileMode)
            {
                await FileJar.WriteAsync(cookie);
                return true;
            }

            return await CefCookieJar.SetAsync(Cef.GetGlobalCookieManager(), cookie);
        }

        private async Task DeleteDurableAsync(BridgeCookie gone, bool fileMode)
        {
            if (fileMode)
            {
                await FileJar.DeleteAsync(gone);
                return;
            }

            // Only that cookie: an expired copy with its domain and path replaces it. Deleting by name would also
            // take the ones of the same name in the host, the domain or other paths. HttpOnly, because only a cookie
            // with it can replace one that has it.
            gone.Value = string.Empty;
            gone.HttpOnly = true;
            gone.Expires = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            await Cef.GetGlobalCookieManager().SetCookieAsync(CookieSync.GetUrl(gone), CefCookieJar.ToCef(gone));
        }

        private Task SaveDurableAsync(bool fileMode) =>
            fileMode ? FileJar.SaveAsync() : cefJar.SaveAsync();

        /// <summary>Both ways: first what changed in Edge, which is where the person signs in, then the rest.</summary>
        public async Task SyncAsync(CoreWebView2CookieManager edge)
        {
            await busy.WaitAsync();
            try
            {
                LoadPictures();
                if (!remembered)
                {
                    await FirstMergeAsync(edge);
                    return;
                }
            }
            finally
            {
                busy.Release();
            }

            await FromEdgeAsync(edge);
            await ToEdgeAsync(edge);
        }

        /// <summary>
        /// Without a picture of either side (the first time, or if it got lost), neither side is taken as the newer
        /// one: each gets what it lacks, and the cookie that lasts longer wins where both differ.
        /// </summary>
        private async Task FirstMergeAsync(CoreWebView2CookieManager edge)
        {
            try
            {
                var fileMode = await FileModeAsync();
                var cef = await ReadDurableAsync(fileMode);
                if (cef == null)
                {
                    return;
                }

                var edgeCookies = (await edge.GetCookiesAsync(null)).Select(WindowsCookieJar.FromCore).ToList();
                var merge = CookieSync.FirstMerge(edgeCookies, cef);
                foreach (var cookie in merge.Item1)
                {
                    try
                    {
                        edge.AddOrUpdateCookie(WindowsCookieJar.ToCore(edge, cookie));
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException))
                    {
                        logger.Debug(e, $"Failed to pass the cookie {cookie.Name} of {cookie.Domain} to Edge.");
                    }
                }

                foreach (var cookie in merge.Item2)
                {
                    await WriteDurableAsync(cookie, fileMode);
                }

                await SaveDurableAsync(fileMode);
                lastEdge = CookieSync.Picture((await edge.GetCookiesAsync(null)).Select(WindowsCookieJar.FromCore));
                lastCef = CookieSync.Picture(await ReadDurableAsync(fileMode) ?? new List<BridgeCookie>());
                remembered = true;
                firstFromEdge = false;
                SavePictures();
                logger.Info($"Sessions joined for the first time: {merge.Item1.Count} cookies to Edge, {merge.Item2.Count} from Edge.");
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Warn(e, "Failed to join the sessions of both browsers.");
            }
        }

        /// <summary>From the other browser to Edge.</summary>
        public async Task ToEdgeAsync(CoreWebView2CookieManager edge)
        {
            await busy.WaitAsync();
            try
            {
                LoadPictures();
                if (!remembered)
                {
                    await FirstMergeAsync(edge);
                    return;
                }

                var fileMode = await FileModeAsync();
                var cef = await ReadDurableAsync(fileMode);
                if (cef == null)
                {
                    return;
                }

                var edgeBefore = (await edge.GetCookiesAsync(null)).Select(WindowsCookieJar.FromCore).ToList();

                // The durable side came back empty with sessions remembered: it lost its data (the passing
                // hasn't happened yet, the file was put aside, or it vanished), it did not sign out everywhere.
                // Like the first time: each side gets what it lacks and nothing is deleted on either.
                if (CookieSync.NeedsFirstMerge(cef, lastCef, lastEdge))
                {
                    await FirstMergeAsync(edge);
                    return;
                }

                var changes = CookieSync.Changes(cef, lastCef);
                changes = Tuple.Create(changes.Item1, CookieSync.SafeDeletes(changes.Item2, edgeBefore, lastEdge));
                lastCef = CookieSync.Picture(cef);
                if (changes.Item1.Count == 0 && changes.Item2.Count == 0)
                {
                    SavePictures();
                    return;
                }

                // The ones that went away first: a cookie can move from its host to its domain, with the same name.
                foreach (var key in changes.Item2)
                {
                    var gone = CookieSync.FromKey(key);
                    try
                    {
                        if (gone != null)
                        {
                            edge.DeleteCookiesWithDomainAndPath(gone.Name, gone.Domain, gone.Path);
                        }
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException))
                    {
                        logger.Debug(e, $"Failed to delete the cookie {gone?.Name} of {gone?.Domain} in Edge.");
                    }
                }

                foreach (var cookie in changes.Item1)
                {
                    try
                    {
                        edge.AddOrUpdateCookie(WindowsCookieJar.ToCore(edge, cookie));
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException))
                    {
                        logger.Debug(e, $"Failed to pass the cookie {cookie.Name} of {cookie.Domain} to Edge.");
                    }
                }

                var edgeNow = (await edge.GetCookiesAsync(null)).Select(WindowsCookieJar.FromCore).ToList();
                CookieSync.Update(lastEdge, changes.Item1, changes.Item2, edgeNow);
                SavePictures();
                logger.Info($"Sessions to Edge: {changes.Item1.Count} cookies, {changes.Item2.Count} gone.");
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Warn(e, "Failed to pass the sessions to the browser of Edge.");
            }
            finally
            {
                busy.Release();
            }
        }

        /// <summary>From Edge to the other browser.</summary>
        public async Task FromEdgeAsync(CoreWebView2CookieManager edge)
        {
            await busy.WaitAsync();
            try
            {
                var fileMode = await FileModeAsync();
                if (!fileMode && !Cef.IsInitialized.GetValueOrDefault())
                {
                    return;
                }

                LoadPictures();
                if (!remembered)
                {
                    await FirstMergeAsync(edge);
                    return;
                }

                // The durable side cannot be asked (its file is busy elsewhere): nothing is passed or
                // taken away, and the pictures stay as they are for the next sync.
                var durableNow = await ReadDurableAsync(fileMode);
                if (durableNow == null)
                {
                    return;
                }

                // The durable side came back empty with sessions remembered: it lost its data, it did not
                // sign out everywhere. Like the first time: each side gets what it lacks, nothing deleted.
                if (CookieSync.NeedsFirstMerge(durableNow, lastCef, lastEdge))
                {
                    await FirstMergeAsync(edge);
                    return;
                }

                var current = (await edge.GetCookiesAsync(null)).Select(WindowsCookieJar.FromCore).ToList();
                var changes = CookieSync.Changes(current, lastEdge);
                if (firstFromEdge)
                {
                    // Edge starts again without the cookies of its last session: that isn't signing out.
                    firstFromEdge = false;
                    changes = Tuple.Create(changes.Item1, CookieSync.WithoutClosedSession(changes.Item2, lastEdge));
                }

                lastEdge = CookieSync.Picture(current);
                if (changes.Item1.Count == 0 && changes.Item2.Count == 0)
                {
                    SavePictures();
                    return;
                }

                // B: a cookie the other browser renewed meanwhile isn't taken away.
                changes = Tuple.Create(changes.Item1, CookieSync.SafeDeletes(changes.Item2, await ReadDurableAsync(fileMode) ?? new List<BridgeCookie>(), lastCef));
                var refused = 0;
                foreach (var key in changes.Item2)
                {
                    var gone = CookieSync.FromKey(key);
                    try
                    {
                        if (gone != null)
                        {
                            await DeleteDurableAsync(gone, fileMode);
                        }
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException))
                    {
                        logger.Debug(e, $"Failed to delete the cookie {gone?.Name} of {gone?.Domain} from Edge.");
                    }
                }

                foreach (var cookie in changes.Item1)
                {
                    if (!await WriteDurableAsync(cookie, fileMode))
                    {
                        refused++;
                    }
                }

                await SaveDurableAsync(fileMode);
                CookieSync.Update(lastCef, changes.Item1, changes.Item2, await ReadDurableAsync(fileMode) ?? new List<BridgeCookie>());
                SavePictures();
                logger.Info($"Sessions from Edge: {changes.Item1.Count} cookies ({refused} refused), {changes.Item2.Count} gone.");
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Warn(e, "Failed to pass the sessions of the browser of Edge.");
            }
            finally
            {
                busy.Release();
            }
        }

        private void LoadPictures()
        {
            if (lastCef != null && lastEdge != null)
            {
                return;
            }

            lastCef = new Dictionary<string, string>();
            lastEdge = new Dictionary<string, string>();
            try
            {
                if (picturePath != null && File.Exists(picturePath))
                {
                    foreach (var line in File.ReadAllLines(picturePath))
                    {
                        var parts = line.Split(new[] { '\t' }, 3);
                        if (parts.Length == 3)
                        {
                            (parts[0] == "E" ? lastEdge : lastCef)[parts[1]] = parts[2];
                            remembered = true;
                        }
                    }
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Debug(e, "Failed to read the picture of the sessions.");
            }
        }

        private void SavePictures()
        {
            if (picturePath == null)
            {
                return;
            }

            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(picturePath));
                var lines = lastCef.Where(a => !a.Key.Contains("\t") && !a.Key.Contains("\n")).Select(a => "C\t" + a.Key + "\t" + a.Value).
                    Concat(lastEdge.Where(a => !a.Key.Contains("\t") && !a.Key.Contains("\n")).Select(a => "E\t" + a.Key + "\t" + a.Value));
                var text = string.Join("\n", lines);
                if (text == savedText)
                {
                    return;
                }

                var temp = picturePath + ".tmp";
                File.WriteAllText(temp, text);
                if (File.Exists(picturePath))
                {
                    File.Replace(temp, picturePath, null);
                }
                else
                {
                    File.Move(temp, picturePath);
                }

                savedText = text;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Debug(e, "Failed to save the picture of the sessions.");
            }
        }

        internal static Task<List<BridgeCookie>> ReadCefAsync() => CefCookieJar.ReadAllAsync();
    }
}
