using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace Playnite.Atrio
{
    /// <summary>
    /// The page of an add-on, which reads its data when it's built. It is built once and kept (see
    /// <see cref="PageKeeper"/>) while nothing it shows may have changed: after <see cref="Invalidate"/>, a new day or
    /// some minutes, the old one is let go of and the next visit builds it again. Old data is never shown for the sake
    /// of going back quickly.
    /// </summary>
    public sealed class KeptPage : IDisposable
    {
        private readonly Func<FrameworkElement> build;
        private readonly Func<DateTime> now;
        private readonly TimeSpan life;
        private readonly Dispatcher dispatcher;
        private FrameworkElement page;
        private DateTime built;
        private object builtWith;
        private int stale;
        private long changed;
        private string folder;
        private FileSystemWatcher watcher;
        private FileSystemWatcher waiting;
        private bool disposed;
        private readonly object watchLock = new object();

        /// <param name="build">Makes a new page.</param>
        /// <param name="life">For what no notice tells, like a text that says how long ago something was.</param>
        /// <param name="now">The clock, for tests.</param>
        public KeptPage(Func<FrameworkElement> build, TimeSpan life, Func<DateTime> now = null)
        {
            this.build = build ?? throw new ArgumentNullException(nameof(build));
            this.life = life;
            this.now = now ?? (() => DateTime.Now);
            dispatcher = Dispatcher.CurrentDispatcher;
        }

        /// <summary>
        /// What the page copies when it's built and then keeps, like a color of the theme. It is asked for on each
        /// visit, and another one builds the page again.
        /// </summary>
        public Func<object> BuiltWith { get; set; }

        /// <summary>The folder the add-on writes its data to: a change in it lets go of the page.</summary>
        public void Watch(string dataFolder)
        {
            folder = dataFolder;
        }

        /// <summary>Whether there is a page that <see cref="Get"/> would hand back as it is.</summary>
        public bool IsCurrent => page != null && !MayBeOld(now(), BuiltWith?.Invoke());

        /// <summary>When something the page shows last changed, to leave a run of changes to finish.</summary>
        public DateTime LastChange => new DateTime(Interlocked.Read(ref changed));

        /// <summary>The kept page, or a new one if there is none or it may be out of date.</summary>
        public FrameworkElement Get()
        {
            var time = now();
            var with = BuiltWith?.Invoke();
            if (page != null && MayBeOld(time, with))
            {
                Drop();
            }

            if (page == null)
            {
                Interlocked.Exchange(ref stale, 0);
                // Before building, so that nothing written meanwhile goes unnoticed.
                StartWatching();
                page = build();
                built = time;
                builtWith = with;
                PageKeeper.SetKeep(page, true);
                // The add-on may have just made its folder.
                StartWatching();
            }

            return page;
        }

        private bool MayBeOld(DateTime time, object with)
        {
            return stale != 0 || time - built >= life || time.Date != built.Date || !Equals(with, builtWith);
        }

        /// <summary>Something the page shows may have changed. Safe to call from any thread and very often.</summary>
        public void Invalidate()
        {
            Interlocked.Exchange(ref changed, now().Ticks);
            if (Interlocked.Exchange(ref stale, 1) != 0)
            {
                return;
            }

            dispatcher.BeginInvoke(new Action(() =>
            {
                // A new page may have been built since.
                if (stale != 0)
                {
                    Drop();
                }
            }));
        }

        public void Dispose()
        {
            lock (watchLock)
            {
                disposed = true;
                folder = null;
                watcher?.Dispose();
                watcher = null;
                waiting?.Dispose();
                waiting = null;
            }
        }

        // A page on screen stays there, and is taken off when the user leaves it.
        private void Drop()
        {
            var old = page;
            page = null;
            if (old != null)
            {
                PageKeeper.SetKeep(old, false);
            }
        }

        // Also before the first page, so that what is being written is known by whoever builds it ahead of time.
        internal void StartWatching()
        {
            lock (watchLock)
            {
                if (disposed || watcher != null || folder == null)
                {
                    return;
                }

                if (!Directory.Exists(folder))
                {
                    WaitForFolder();
                    return;
                }

                var pending = waiting;
                waiting = null;
                pending?.Dispose();

                var created = new FileSystemWatcher(folder)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size
                };
                created.Changed += (_, e) => FileChanged(e.Name);
                created.Created += (_, e) => FileChanged(e.Name);
                created.Deleted += (_, e) => FileChanged(e.Name);
                created.Renamed += (_, e) => FileChanged(e.Name);
                // Too many changes to tell them one by one.
                created.Error += (_, __) => Invalidate();
                created.EnableRaisingEvents = true;
                watcher = created;
                // The folder may have been made and filled before this watch started, or moved into place already full.
                if (pending != null)
                {
                    Invalidate();
                }
            }
        }

        // The add-on may make its folder some time after the page is built: watch where it will appear, and switch
        // to the folder itself as soon as it does.
        private void WaitForFolder()
        {
            if (waiting != null)
            {
                return;
            }

            var parent = Path.GetDirectoryName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            while (!string.IsNullOrEmpty(parent) && !Directory.Exists(parent))
            {
                var up = Path.GetDirectoryName(parent);
                if (string.IsNullOrEmpty(up) || up == parent)
                {
                    parent = null;
                    break;
                }

                parent = up;
            }

            if (string.IsNullOrEmpty(parent))
            {
                return;
            }

            var pending = new FileSystemWatcher(parent)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.DirectoryName | NotifyFilters.FileName
            };
            var appeared = new Action(() =>
            {
                if (Directory.Exists(folder))
                {
                    ThreadPool.QueueUserWorkItem(_ => StartWatching());
                }
            });
            pending.Created += (_, __) => appeared();
            pending.Renamed += (_, __) => appeared();
            pending.EnableRaisingEvents = true;
            waiting = pending;
            // The folder may have been made between the check above and the watch starting.
            appeared();
        }

        // Only reading already writes to these: the logs and the shared memory of a SQLite database.
        private void FileChanged(string name)
        {
            if (name != null &&
                (name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) ||
                 name.IndexOf(".log.", StringComparison.OrdinalIgnoreCase) >= 0 ||
                 name.EndsWith("-shm", StringComparison.OrdinalIgnoreCase)))
            {
                return;
            }

            Invalidate();
        }
    }
}
