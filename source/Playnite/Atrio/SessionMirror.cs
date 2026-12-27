using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Playnite.Atrio
{
    /// <summary>The cookies of one browser, as the mirror of the sessions sees them.</summary>
    public interface ICookieJar
    {
        /// <summary>Every cookie, or null when the browser can't be asked.</summary>
        Task<List<BridgeCookie>> ReadAsync();

        Task WriteAsync(BridgeCookie cookie);

        Task DeleteAsync(BridgeCookie cookie);

        /// <summary>Puts on disk what was written, if the browser doesn't do it by itself right away.</summary>
        Task SaveAsync();
    }

    /// <summary>
    /// Keeps the sessions of the stores the same in the browser of Atrio and in the browser of Windows, so turning the
    /// Windows browser on or off signs nobody out.
    ///
    /// The side of Atrio is the one that lasts: the browser of Atrio while the Windows browser is off, and the
    /// encrypted file of Atrio while it is on, because the browser of Windows drops the cookies of the session each
    /// time its last page closes. Whatever it lacks is handed to it again before it loads anything, and what it got
    /// new is brought back before it closes. Each side is compared with its own picture, kept on disk as
    /// fingerprints (C for the browser of Atrio, F for its file, W for the browser of Windows), so a sign out
    /// counts, and a browser that has just started or comes back empty never takes anything away from the other.
    /// </summary>
    public class SessionMirror
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private ICookieJar bundled;
        private char bundledSide = 'C';
        private readonly string picturePath;
        private readonly SemaphoreSlim busy = new SemaphoreSlim(1, 1);
        private long lastBrowser = -1;
        private volatile bool bundledWins;

        public SessionMirror(ICookieJar bundled, string picturePath)
        {
            this.bundled = bundled;
            this.picturePath = picturePath;
        }

        /// <summary>
        /// From now on the side of Atrio is <paramref name="jar"/>, remembered in the picture under
        /// <paramref name="side"/> ('C' or 'F'): the other side's picture is kept, so nothing is taken as gone
        /// just because the durable side changed.
        /// </summary>
        public void SwitchBundled(ICookieJar jar, char side)
        {
            bundled = jar;
            bundledSide = side;
            bundledWins = false;
        }

        /// <summary>The picture kept on disk for one side ('C', 'F' or 'W'), fingerprints only.</summary>
        public Dictionary<string, string> LoadSidePicture(char side)
        {
            var all = LoadAllPictures(picturePath);
            return all.TryGetValue(side, out var picture)
                ? new Dictionary<string, string>(picture)
                : new Dictionary<string, string>();
        }

        /// <summary>Replaces one side's picture on disk, keeping the others as they are.</summary>
        public void SaveSidePicture(char side, Dictionary<string, string> picture)
        {
            try
            {
                var all = LoadAllPictures(picturePath);
                all[side] = picture;
                WriteAllPictures(all);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Debug(e, "Failed to save a picture of the sessions of the stores.");
            }
        }

        /// <summary>
        /// The Windows browser has just been turned on: where both have the same cookie with different values, the one
        /// of the browser of Atrio is the good one, because it was the one in use. Otherwise it's the other way round.
        /// </summary>
        public void Activate()
        {
            bundledWins = true;
        }

        /// <summary>
        /// Brings both browsers up to date. <paramref name="browser"/> tells one life of the Windows browser from the
        /// next: it ends with its process or with its last page, and takes the cookies of the session with it, which
        /// isn't signing out.
        /// </summary>
        public async Task SyncAsync(ICookieJar windows, long browser)
        {
            // No ConfigureAwait(false): the Windows browser only answers on its own thread.
            await busy.WaitAsync();
            try
            {
                var inBundled = await bundled.ReadAsync();
                if (inBundled == null)
                {
                    return;
                }

                var inWindows = await windows.ReadAsync();
                if (inWindows == null)
                {
                    return;
                }

                var started = browser != lastBrowser;
                var wins = bundledWins;
                LoadPictures(out var bundledBefore, out var windowsBefore);
                var haveBundled = CookieSync.Index(inBundled);
                var haveWindows = CookieSync.Index(inWindows);

                var toBundled = new Dictionary<string, BridgeCookie>();
                var toWindows = new Dictionary<string, BridgeCookie>();
                var goneFromBundled = new List<string>();
                var goneFromWindows = new List<string>();

                // The first time nothing is known, and an empty browser with sessions remembered has lost its data:
                // in both cases each side gets what it lacks and nothing is deleted.
                var first = CookieSync.NeedsFirstMerge(inBundled, bundledBefore, windowsBefore);
                if (first)
                {
                    foreach (var cookie in haveWindows.Values)
                    {
                        if (!haveBundled.TryGetValue(cookie.Key, out var there) ||
                            (!wins && CookieSync.Fingerprint(there) != CookieSync.Fingerprint(cookie)))
                        {
                            toBundled[cookie.Key] = cookie;
                        }
                    }
                }
                else
                {
                    var bundledChanges = CookieSync.Changes(haveBundled.Values, bundledBefore);
                    var windowsChanges = CookieSync.Changes(haveWindows.Values, windowsBefore);
                    var bundledWrites = bundledChanges.Item1;
                    var windowsWrites = windowsChanges.Item1;
                    var bundledGone = CookieSync.SafeDeletes(bundledChanges.Item2, haveWindows.Values, windowsBefore);
                    var windowsGone = started ? new List<string>() : CookieSync.SafeDeletes(windowsChanges.Item2, haveBundled.Values, bundledBefore);

                    // The same cookie changed on both sides: one of them wins.
                    if (wins)
                    {
                        var theirs = new HashSet<string>(bundledWrites.Select(a => a.Key).Concat(bundledChanges.Item2));
                        windowsWrites = windowsWrites.Where(a => !theirs.Contains(a.Key)).ToList();
                        windowsGone = windowsGone.Where(a => !theirs.Contains(a)).ToList();
                    }
                    else
                    {
                        var theirs = new HashSet<string>(windowsWrites.Select(a => a.Key).Concat(windowsGone));
                        bundledWrites = bundledWrites.Where(a => !theirs.Contains(a.Key)).ToList();
                        bundledGone = bundledGone.Where(a => !theirs.Contains(a)).ToList();
                    }

                    windowsWrites.ForEach(a => toBundled[a.Key] = a);
                    bundledWrites.ForEach(a => toWindows[a.Key] = a);
                    goneFromBundled = windowsGone;
                    goneFromWindows = bundledGone;
                }

                // Whatever the browser of Atrio has and the other one doesn't goes to it: the cookies of the session
                // dropped when it closed, above all.
                foreach (var cookie in haveBundled.Values)
                {
                    if (!toWindows.ContainsKey(cookie.Key) && !goneFromBundled.Contains(cookie.Key) &&
                        (!haveWindows.TryGetValue(cookie.Key, out var there) ||
                         (first && wins && CookieSync.Fingerprint(there) != CookieSync.Fingerprint(cookie))))
                    {
                        toWindows[cookie.Key] = cookie;
                    }
                }

                // The ones that went away first: a cookie can move from its host to its domain, with the same name.
                await ApplyAsync(bundled, goneFromBundled, toBundled.Values);
                await ApplyAsync(windows, goneFromWindows, toWindows.Values);
                if (toBundled.Count > 0 || goneFromBundled.Count > 0)
                {
                    await bundled.SaveAsync();
                }

                var bundledPicture = CookieSync.Picture(haveBundled.Values);
                var windowsPicture = CookieSync.Picture(haveWindows.Values);
                CookieSync.Update(bundledPicture, toBundled.Values, goneFromBundled, await bundled.ReadAsync() ?? inBundled);
                CookieSync.Update(windowsPicture, toWindows.Values, goneFromWindows, await windows.ReadAsync() ?? inWindows);
                SavePictures(bundledPicture, windowsPicture);
                lastBrowser = browser;
                bundledWins = false;

                if (toBundled.Count + toWindows.Count + goneFromBundled.Count + goneFromWindows.Count > 0)
                {
                    logger.Info($"Sessions of the stores: {toWindows.Count} cookies to the Windows browser ({goneFromWindows.Count} gone), " +
                                $"{toBundled.Count} from it ({goneFromBundled.Count} gone).");
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Warn(e, "Failed to pass the sessions of the stores.");
            }
            finally
            {
                busy.Release();
            }
        }

        private static async Task ApplyAsync(ICookieJar jar, IEnumerable<string> gone, IEnumerable<BridgeCookie> written)
        {
            foreach (var key in gone)
            {
                var cookie = CookieSync.FromKey(key);
                if (cookie == null)
                {
                    continue;
                }

                try
                {
                    await jar.DeleteAsync(cookie);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    logger.Debug(e, $"Failed to delete the cookie {cookie.Name} of {cookie.Domain}.");
                }
            }

            foreach (var cookie in written)
            {
                try
                {
                    await jar.WriteAsync(cookie);
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    logger.Debug(e, $"Failed to pass the cookie {cookie.Name} of {cookie.Domain}.");
                }
            }
        }

        // Read from disk every time: "clear web cache" deletes the file along with the data of the browser.
        private void LoadPictures(out Dictionary<string, string> bundledPicture, out Dictionary<string, string> windowsPicture)
        {
            var all = LoadAllPictures(picturePath);
            bundledPicture = all.TryGetValue(bundledSide, out var bundled) ? bundled : new Dictionary<string, string>();
            windowsPicture = all.TryGetValue('W', out var windows) ? windows : new Dictionary<string, string>();
        }

        private static Dictionary<char, Dictionary<string, string>> LoadAllPictures(string path)
        {
            var all = new Dictionary<char, Dictionary<string, string>>();
            try
            {
                if (File.Exists(path))
                {
                    foreach (var line in File.ReadAllLines(path))
                    {
                        var parts = line.Split(new[] { '\t' }, 3);
                        if (parts.Length == 3 && parts[0].Length == 1 && "CFW".IndexOf(parts[0][0]) >= 0)
                        {
                            if (!all.TryGetValue(parts[0][0], out var picture))
                            {
                                picture = all[parts[0][0]] = new Dictionary<string, string>();
                            }

                            picture[parts[1]] = parts[2];
                        }
                    }
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Debug(e, "Failed to read the picture of the sessions of the stores.");
            }

            return all;
        }

        private void SavePictures(Dictionary<string, string> bundledPicture, Dictionary<string, string> windowsPicture)
        {
            try
            {
                var all = LoadAllPictures(picturePath);
                all[bundledSide] = bundledPicture;
                all['W'] = windowsPicture;
                WriteAllPictures(all);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Debug(e, "Failed to save the picture of the sessions of the stores.");
            }
        }

        private void WriteAllPictures(Dictionary<char, Dictionary<string, string>> all)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(picturePath));
            IEnumerable<string> lines(char side, Dictionary<string, string> picture) =>
                picture.Where(a => !a.Key.Contains("\t") && !a.Key.Contains("\n")).Select(a => side + "\t" + a.Key + "\t" + a.Value);
            var temp = picturePath + ".tmp";
            File.WriteAllLines(temp, all.SelectMany(a => lines(a.Key, a.Value)));
            if (File.Exists(picturePath))
            {
                File.Replace(temp, picturePath, null);
            }
            else
            {
                File.Move(temp, picturePath);
            }
        }
    }
}
