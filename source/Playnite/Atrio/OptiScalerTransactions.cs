using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;

namespace Playnite.Atrio
{
    /// <summary>
    /// While OptiScaler Client installs, it keeps a copy of each file of the game it's about to replace, to put them back
    /// if something fails: one folder per install in %TEMP%\OptiscalerClient\install-transactions. It deletes the folder
    /// at the end, but not always: a read-only file stops the deletion, and a client that is closed halfway leaves it
    /// behind. In two days of installs that came to 289 folders and 43 GB. Atrio deletes what one of its installs left as
    /// soon as it ends, and once a day every folder that nobody can be using anymore.
    /// </summary>
    public static class OptiScalerTransactions
    {
        /// <summary>How often the whole folder is looked at.</summary>
        public static readonly TimeSpan Every = TimeSpan.FromDays(1);

        /// <summary>An install takes minutes: a folder younger than this may belong to one going on, and it stays.</summary>
        public static readonly TimeSpan MinimumAge = TimeSpan.FromHours(6);

        /// <summary>The client names each folder with a GUID: anything else in there isn't its, and it's never touched.</summary>
        private static readonly Regex nameRegex = new Regex("^[0-9a-f]{32}$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly ILogger logger = LogManager.GetLogger();
        private static Timer timer;
        private static int cleaning;

        /// <summary>For the tests.</summary>
        public static string TestFolder { get; set; }

        public static string Folder => TestFolder ?? Path.Combine(Path.GetTempPath(), "OptiscalerClient", "install-transactions");

        public class Result
        {
            public int Deleted { get; set; }
            public long Bytes { get; set; }

            /// <summary>Too young to know that nobody uses them: they stay for another day.</summary>
            public int Recent { get; set; }

            public int Failed { get; set; }

            public override string ToString()
            {
                var size = Bytes >= 1048576 ? $"{Bytes / 1048576} MB" : $"{(Bytes + 1023) / 1024} KB";
                return $"{Deleted} deleted ({size}), {Recent} too recent to touch, {Failed} that couldn't be deleted";
            }
        }

        /// <summary>A minute or two after Atrio starts, and then every hour, it looks whether a day has gone by.</summary>
        public static void Attach()
        {
            if (timer != null)
            {
                return;
            }

            timer = new Timer(_ => CleanIfDue(), null, TimeSpan.FromMinutes(2), TimeSpan.FromHours(1));
        }

        /// <summary>Whether a day went by since the last time; also when the clock went back, or it never was.</summary>
        public static bool IsDue(DateTime? last, DateTime nowUtc)
        {
            return last == null || nowUtc < last.Value || nowUtc - last.Value >= Every;
        }

        /// <summary>The folders of the client there are now, by name.</summary>
        public static HashSet<string> List()
        {
            var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (Directory.Exists(Folder))
                {
                    foreach (var folder in Directory.EnumerateDirectories(Folder))
                    {
                        var name = Path.GetFileName(folder);
                        if (nameRegex.IsMatch(name))
                        {
                            result.Add(name);
                        }
                    }
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                logger.Debug(e, "Failed to look at the folders OptiScaler Client keeps in Temp.");
            }

            return result;
        }

        /// <summary>Some OptiScaler Client is running, apart from the one given: it could be installing right now.</summary>
        public static bool IsClientRunning(int? except = null)
        {
            var processes = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(OptiScalerClient.ProgramFile));
            try
            {
                return processes.Any(a => a.Id != except);
            }
            finally
            {
                foreach (var process in processes)
                {
                    process.Dispose();
                }
            }
        }

        public static void CleanIfDue()
        {
            CleanIfDue(DateTime.UtcNow, () => IsClientRunning());
        }

        /// <summary>
        /// Once a day, the folders older than <see cref="MinimumAge"/>, unless a client is running. Null when it wasn't
        /// the moment, or there was nothing: the day is written down only when it looked.
        /// </summary>
        public static Result CleanIfDue(DateTime nowUtc, Func<bool> clientRunning)
        {
            if (Interlocked.Exchange(ref cleaning, 1) != 0)
            {
                return null;
            }

            try
            {
                if (!Directory.Exists(Folder) || !IsDue(OptiScalerClient.GetTransactionsCleaned(), nowUtc))
                {
                    return null;
                }

                if (clientRunning())
                {
                    // It's looked at again in an hour.
                    logger.Debug("OptiScaler Client is running: its folders in Temp are left for later.");
                    return null;
                }

                var result = Clean(nowUtc, MinimumAge);
                OptiScalerClient.SetTransactionsCleaned(nowUtc);
                var message = $"Cleaned the folders OptiScaler Client left in Temp: {result}.";
                if (result.Deleted > 0 || result.Failed > 0)
                {
                    logger.Info(message);
                }
                else
                {
                    logger.Debug(message);
                }

                return result;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Error(e, "Failed to clean the folders OptiScaler Client left in Temp.");
                return null;
            }
            finally
            {
                Interlocked.Exchange(ref cleaning, 0);
            }
        }

        /// <summary>Deletes the folders of the client older than the age given.</summary>
        public static Result Clean(DateTime nowUtc, TimeSpan minimumAge)
        {
            var result = new Result();
            foreach (var name in List())
            {
                var folder = new DirectoryInfo(Path.Combine(Folder, name));
                try
                {
                    var newest = folder.CreationTimeUtc > folder.LastWriteTimeUtc ? folder.CreationTimeUtc : folder.LastWriteTimeUtc;
                    if (nowUtc - newest < minimumAge)
                    {
                        result.Recent++;
                        continue;
                    }
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    result.Failed++;
                    continue;
                }

                Delete(folder, result);
            }

            return result;
        }

        /// <summary>Deletes these folders of the client, whatever their age: the ones an install that just ended left.</summary>
        public static Result Delete(IEnumerable<string> names)
        {
            var result = new Result();
            foreach (var name in names.Where(a => nameRegex.IsMatch(a)))
            {
                var folder = new DirectoryInfo(Path.Combine(Folder, name));
                if (folder.Exists)
                {
                    Delete(folder, result);
                }
            }

            return result;
        }

        private static void Delete(DirectoryInfo folder, Result result)
        {
            try
            {
                // A link is never followed: only the link itself goes (Directory.Delete doesn't follow one either).
                if ((folder.Attributes & FileAttributes.ReparsePoint) == 0)
                {
                    result.Bytes += MakeDeletable(folder);
                }

                folder.Delete(true);
                result.Deleted++;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                result.Failed++;
                logger.Debug($"Failed to delete {folder.FullName}: {e.Message}");
            }
        }

        /// <summary>
        /// Takes away the read-only mark, which is what stopped the client deleting its folder (the copies of the game's
        /// files keep the mark of the original), and tells how much there is.
        /// </summary>
        private static long MakeDeletable(DirectoryInfo folder)
        {
            long bytes = 0;
            foreach (var entry in folder.EnumerateFileSystemInfos())
            {
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                {
                    // A link: only the link goes, never what it points to. It goes first and on its own: inside a folder,
                    // Directory.Delete takes a junction for a volume and fails, after removing it, leaving the folder.
                    if (entry is DirectoryInfo link)
                    {
                        link.Delete();
                    }
                    else
                    {
                        entry.Delete();
                    }

                    continue;
                }

                if ((entry.Attributes & FileAttributes.ReadOnly) != 0)
                {
                    entry.Attributes &= ~FileAttributes.ReadOnly;
                }

                if (entry is DirectoryInfo inner)
                {
                    bytes += MakeDeletable(inner);
                }
                else if (entry is FileInfo file)
                {
                    bytes += file.Length;
                }
            }

            return bytes;
        }

        /// <summary>
        /// After an install, an update of its settings or an uninstall that Atrio asked for: the folders that weren't
        /// there before. Unless another client is running, which could be installing and have made one of them.
        /// It's worked out at once, before the next question can begin; the deletion goes on in the background.
        /// </summary>
        public static void CleanAfterChange(HashSet<string> before, int? ownProcess)
        {
            if (before == null)
            {
                return;
            }

            try
            {
                var left = List();
                left.ExceptWith(before);
                if (left.Count == 0)
                {
                    return;
                }

                if (IsClientRunning(ownProcess))
                {
                    logger.Debug("Another OptiScaler Client is running: what the install left in Temp is cleaned another day.");
                    return;
                }

                System.Threading.Tasks.Task.Run(() =>
                {
                    var result = Delete(left);
                    logger.Info($"Cleaned what the install of OptiScaler left in Temp: {result}.");
                });
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Debug(e, "Failed to clean what the install of OptiScaler left in Temp.");
            }
        }
    }
}
