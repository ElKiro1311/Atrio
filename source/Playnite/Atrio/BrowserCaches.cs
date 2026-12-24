using Playnite.SDK;
using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;

namespace Playnite.Atrio
{
    /// <summary>
    /// What the two browsers of Atrio pile up without end: the programs of the web pages they compiled, tens of
    /// thousands of small files that are made again from the pages when they're missing, and in the Chromium of Atrio
    /// also the cache of pages. Now and then those folders are set aside by renaming them, which takes an instant, and
    /// a thread of low priority deletes them. Nothing of the sessions lives there: cookies, Local Storage, IndexedDB
    /// and permissions are never touched.
    /// </summary>
    public static class BrowserCaches
    {
        /// <summary>
        /// The cap of the cache of pages of the browser of Edge: room for the stores to show their pictures again
        /// without downloading them, and about half of what it had grown to without one. The engine trims to it with
        /// some slack. The other browser ignores the switch of the cap and doesn't trim by itself, so there the cache of
        /// pages is thrown away along with the compiled ones.
        /// </summary>
        public const int EdgePageCacheBytes = 256 * 1024 * 1024;

        /// <summary>Often enough that the folder stays small, seldom enough that the pages rarely pay for it.</summary>
        public static readonly TimeSpan CleanEvery = TimeSpan.FromDays(7);

        private const string CompiledFolder = "Code Cache";
        private const string PagesFolder = "Cache";
        private const string AsideMark = ".atrio-old-";

        /// <summary>
        /// The deletion starts when Atrio and its browser are already open: even at low priority, deleting tens of
        /// thousands of files while they open makes them take twice as long.
        /// </summary>
        private static readonly TimeSpan OpeningTime = TimeSpan.FromSeconds(30);

        /// <summary>
        /// The deletion also takes its time: at full speed, pages take several times longer to load while it runs.
        /// </summary>
        private const int FilesBetweenPauses = 100;
        private const int PauseMilliseconds = 100;

        /// <summary>The date of the last cleaning, next to what it cleans.</summary>
        private const string StampFile = "atrio-limpieza.txt";

        private const int ThreadModeBackgroundBegin = 0x00010000;

        private static readonly ILogger logger = LogManager.GetLogger();

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentThread();

        [DllImport("kernel32.dll")]
        private static extern bool SetThreadPriority(IntPtr thread, int priority);

        /// <summary>
        /// For before the browser of that profile starts. Here it only reads a date and renames folders; the deletion
        /// goes on by itself, and what's left of one that didn't finish is deleted the next time. A folder in use or
        /// that fails stays as it was: this never stops a browser from opening.
        /// </summary>
        /// <param name="pagesToo">For a browser that doesn't limit its cache of pages.</param>
        /// <param name="wait">How long the deletion waits before starting: only the tests change it.</param>
        /// <returns>The thread that deletes, or null when there is nothing to delete.</returns>
        public static Thread Clean(string profileFolder, DateTime now, bool pagesToo = false, TimeSpan? wait = null)
        {
            try
            {
                var folders = (pagesToo ? new[] { CompiledFolder, PagesFolder } : new[] { CompiledFolder }).
                    Select(a => Path.Combine(profileFolder, a)).Where(Directory.Exists).ToList();
                var stamp = Path.Combine(profileFolder, StampFile);
                if (folders.Count > 0 && IsDue(stamp, now))
                {
                    // Renaming fails with any file inside open: then the date isn't written and it's tried again.
                    foreach (var folder in folders)
                    {
                        Directory.Move(folder, folder + AsideMark + now.Ticks);
                    }

                    File.WriteAllText(stamp, now.ToString("o", CultureInfo.InvariantCulture));
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Debug(e, $"The caches of {profileFolder} weren't set aside, maybe the next time.");
            }

            try
            {
                if (!Directory.Exists(profileFolder))
                {
                    return null;
                }

                var aside = new DirectoryInfo(profileFolder).GetDirectories("*" + AsideMark + "*");
                if (aside.Length == 0)
                {
                    return null;
                }

                var thread = new Thread(() =>
                {
                    Thread.Sleep(wait ?? OpeningTime);

                    // Low priority for the processor and also for the disk, so nothing else waits for this.
                    SetThreadPriority(GetCurrentThread(), ThreadModeBackgroundBegin);
                    var deleted = 0;
                    foreach (var folder in aside)
                    {
                        Delete(folder, ref deleted);
                    }
                })
                {
                    // Closing Atrio doesn't wait for it: each file goes on its own, so nothing is left broken.
                    IsBackground = true,
                    Priority = ThreadPriority.Lowest,
                    Name = "Atrio browser cleaning"
                };

                thread.Start();
                return thread;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Debug(e, $"Failed to delete the old caches of {profileFolder}.");
                return null;
            }
        }

        private static bool IsDue(string stamp, DateTime now)
        {
            if (!File.Exists(stamp) ||
                !DateTime.TryParse(File.ReadAllText(stamp), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var last))
            {
                return true;
            }

            // A date ahead of the clock was written with the clock wrong: it can't postpone the cleaning for years.
            var age = now - last;
            return age >= CleanEvery || age < TimeSpan.FromDays(-1);
        }

        /// <summary>A link to another folder goes away by itself: what it points to isn't Atrio's to delete.</summary>
        private static void Delete(DirectoryInfo folder, ref int deleted)
        {
            try
            {
                if ((folder.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    foreach (var entry in folder.EnumerateFileSystemInfos())
                    {
                        if (entry is DirectoryInfo inside)
                        {
                            Delete(inside, ref deleted);
                            continue;
                        }

                        try
                        {
                            entry.Delete();
                            if (++deleted % FilesBetweenPauses == 0)
                            {
                                Thread.Sleep(PauseMilliseconds);
                            }
                        }
                        catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                        {
                            // One in use doesn't keep the others: its folder stays for the next time.
                        }
                    }
                }

                folder.Delete();
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Debug(e, $"Failed to delete {folder.FullName}.");
            }
        }
    }
}
