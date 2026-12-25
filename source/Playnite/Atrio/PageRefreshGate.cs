using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;

namespace Playnite.Atrio
{
    /// <summary>
    /// The lazy refresh of a page: call <see cref="Show"/> and <see cref="Hide"/> with its visibility, <see cref="Invalidate"/>
    /// from every event that can change what it shows, and <see cref="RefreshAsync{T}"/> (on the interface thread) when it
    /// opens and on <see cref="Outdated"/>, and put the result on screen with <see cref="Merge{T}"/> so what stays equal
    /// isn't remade. Nothing is built while nothing changed or while the page is hidden.
    /// </summary>
    public sealed class PageRefreshGate
    {
        private readonly TimeSpan settle;
        private int version;
        private int builtVersion = -1;
        private string builtState;
        private volatile bool shown;
        private GameUnifier watchedUnifier;

        /// <param name="settle">How long changes must stop arriving before building again one that they made stale.</param>
        public PageRefreshGate(TimeSpan? settle = null)
        {
            this.settle = settle ?? TimeSpan.FromMilliseconds(500);
        }

        /// <summary>Raised by <see cref="Invalidate"/> while the page is shown, on the thread that invalidates.</summary>
        public event EventHandler Outdated;

        public bool IsShown => shown;

        /// <summary>True while a refresh is under way: whoever called it takes care of the rest.</summary>
        public bool IsBusy { get; private set; }

        /// <summary>Notes that something may have changed. Cheap and thread-safe: a hidden page only ever does this.</summary>
        public void Invalidate()
        {
            Interlocked.Increment(ref version);
            if (shown)
            {
                Outdated?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>
        /// The page is being opened and also shows things that don't tell when they change (disks, programs, files
        /// of others): the next refresh looks at everything again. Returns false when it was already open, so an
        /// opening told twice looks only once.
        /// </summary>
        public bool Open()
        {
            if (shown)
            {
                return false;
            }

            Invalidate();
            Show();
            return true;
        }

        /// <summary>The page is on screen. It also starts watching the union of copies.</summary>
        public void Show()
        {
            var unifier = GameUnifier.Current;
            if (!ReferenceEquals(watchedUnifier, unifier))
            {
                if (watchedUnifier != null)
                {
                    watchedUnifier.GroupsChanged -= Unifier_GroupsChanged;
                    Interlocked.Increment(ref version);
                }

                watchedUnifier = unifier;
                if (watchedUnifier != null)
                {
                    watchedUnifier.GroupsChanged += Unifier_GroupsChanged;
                }
            }

            shown = true;
        }

        public void Hide()
        {
            shown = false;
        }

        private void Unifier_GroupsChanged(object sender, EventArgs e)
        {
            Invalidate();
        }

        /// <summary>
        /// Builds and applies the content if something changed since the last time; returns true when it did.
        /// <paramref name="state"/> is a cheap text of what no event reports (day, language, theme, settings).
        /// <paramref name="build"/> starts on the caller's thread, reads its source afresh and does the heavy work elsewhere.
        /// A result made stale by a change that landed meanwhile is dropped and built again with the latest data,
        /// except the very first one, which is better than an empty page.
        /// </summary>
        public async Task<bool> RefreshAsync<T>(Func<string> state, Func<Task<T>> build, Action<T> apply)
        {
            if (IsBusy || !shown)
            {
                return false;
            }

            IsBusy = true;
            var applied = false;
            var wait = false;
            try
            {
                while (shown)
                {
                    if (wait)
                    {
                        int last;
                        do
                        {
                            last = Volatile.Read(ref version);
                            await Task.Delay(settle);
                        }
                        while (shown && Volatile.Read(ref version) != last);

                        wait = false;
                        continue;
                    }

                    var seen = Volatile.Read(ref version);
                    var current = state();
                    if (seen == builtVersion && string.Equals(current, builtState, StringComparison.Ordinal))
                    {
                        break;
                    }

                    var result = await build();
                    if (!shown)
                    {
                        break;
                    }

                    var moved = Volatile.Read(ref version) != seen;
                    wait = moved;
                    if (builtVersion >= 0 && (moved || !string.Equals(state(), current, StringComparison.Ordinal)))
                    {
                        continue;
                    }

                    apply(result);
                    applied = true;
                    builtVersion = seen;
                    builtState = current;
                }
            }
            finally
            {
                IsBusy = false;
            }

            return applied;
        }

        /// <summary>
        /// Makes <paramref name="shown"/> hold what <paramref name="built"/> holds, in its order, keeping the items already
        /// there that are the <paramref name="same"/>, so their controls stay; <paramref name="update"/> brings a kept
        /// item up to date. Returns true when something was added, removed or moved.
        /// </summary>
        public static bool Merge<T>(ObservableCollection<T> shown, IList<T> built, Func<T, T, bool> same, Action<T, T> update = null) where T : class
        {
            var kept = new T[built.Count];
            var used = new bool[shown.Count];
            for (var i = 0; i < built.Count; i++)
            {
                // Mostly nothing moved: the item at the same place is looked at first, so a long list that stays
                // the same costs one comparison per item.
                var found = i < used.Length && !used[i] && same(shown[i], built[i]) ? i : -1;
                for (var j = 0; found < 0 && j < used.Length; j++)
                {
                    if (!used[j] && same(shown[j], built[i]))
                    {
                        found = j;
                    }
                }

                if (found >= 0)
                {
                    used[found] = true;
                    kept[i] = shown[found];
                }
            }

            var changed = false;
            for (var j = used.Length - 1; j >= 0; j--)
            {
                if (!used[j])
                {
                    shown.RemoveAt(j);
                    changed = true;
                }
            }

            for (var i = 0; i < built.Count; i++)
            {
                if (kept[i] == null)
                {
                    shown.Insert(i, built[i]);
                    changed = true;
                    continue;
                }

                var at = i;
                while (!ReferenceEquals(shown[at], kept[i]))
                {
                    at++;
                }

                if (at != i)
                {
                    shown.Move(at, i);
                    changed = true;
                }

                update?.Invoke(kept[i], built[i]);
            }

            return changed;
        }
    }
}
