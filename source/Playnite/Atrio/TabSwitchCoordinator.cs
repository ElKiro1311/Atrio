using System;
using System.Collections.Generic;
using System.Windows.Threading;

namespace Playnite.Atrio
{
    /// <summary>
    /// Decides, for the row of tabs, what is marked, what opens, in which order and what happens to the
    /// clicks that arrive in the middle. It knows nothing of the pages: the program gives it the tabs as
    /// objects and the work as delegates, and a scheduler that runs the waiting work after the paint
    /// (<see cref="AfterPaint"/>), so a click marks its tab in the act and the page opens afterwards.
    /// A switch asked for from code goes through <see cref="SwitchNow"/> and is done in the same call,
    /// because whoever asks counts on the page being placed on the next line.
    /// Notices keep their order: first the opening of the new page, then the closing of the previous one,
    /// one closing for each opening. If the opening throws or returns no page, the previous tab is marked
    /// again, its closing never comes, and the error goes out as it did.
    /// </summary>
    public sealed class TabSwitchCoordinator
    {
        private readonly Func<object, object> openPage;
        private readonly Action<object> closePage;
        private readonly Action<object, object> placePage;
        private readonly Action<Action> schedule;

        // The pages opening right now. More than one when the opening of a page asks for another from code.
        private readonly List<object> opening = new List<object>();
        private bool scheduled;

        /// <summary>The marked tab: the last one asked for, even while its page is still waiting.</summary>
        public object SelectedId { get; private set; }

        /// <summary>The tab whose page is on screen: the last one that opened well.</summary>
        public object OpenId { get; private set; }

        /// <summary>The tab waiting to open, if any. Only the last click waits.</summary>
        public object PendingId { get; private set; }

        /// <summary>Raised when the marked tab changes; the program paints the new mark from it.</summary>
        public event Action<object> SelectedChanged;

        /// <summary>Raised once the page is put on screen: the moment its fade may be asked for.</summary>
        public event Action<object, object> Placed;

        /// <param name="openPage">Does the work of opening a page and returns what to place; null means no page came back.</param>
        /// <param name="closePage">Tells a page it has closed.</param>
        /// <param name="placePage">Puts the returned page on screen.</param>
        /// <param name="schedule">Runs an action after the screen has been painted.</param>
        public TabSwitchCoordinator(Func<object, object> openPage, Action<object> closePage,
            Action<object, object> placePage, Action<Action> schedule)
        {
            this.openPage = openPage ?? throw new ArgumentNullException(nameof(openPage));
            this.closePage = closePage ?? throw new ArgumentNullException(nameof(closePage));
            this.placePage = placePage ?? throw new ArgumentNullException(nameof(placePage));
            this.schedule = schedule ?? throw new ArgumentNullException(nameof(schedule));
        }

        /// <summary>
        /// Runs the action once what is waiting to be painted has been: Background goes after layout and render.
        /// It also runs with the window minimized or hidden, when nothing is painted at all.
        /// The action itself runs at Normal priority: what a page leaves pending while opening (an await) goes on
        /// at the priority it started at, and behind the drawing it would wait for as long as anything moves.
        /// </summary>
        public static void AfterPaint(Dispatcher dispatcher, Action action)
        {
            dispatcher.BeginInvoke(DispatcherPriority.Background,
                new Action(() => dispatcher.BeginInvoke(DispatcherPriority.Normal, action)));
        }

        /// <summary>A click: marks the tab now and leaves the page to open after the paint. The last click wins.</summary>
        public void Request(object id)
        {
            if (id == null || Equals(id, PendingId))
            {
                return;
            }

            if (opening.Count == 0 && Equals(id, OpenId))
            {
                // The tab on screen again: whatever was waiting is cancelled and nothing opens.
                PendingId = null;
                SetSelected(id);
                return;
            }

            PendingId = id;
            SetSelected(id);
            Schedule();
        }

        /// <summary>
        /// The switch from code: opens now, in this call, and cancels the click that was waiting.
        /// Returns false when the opening returned no page. An opening that throws comes out as it did.
        /// </summary>
        public bool SwitchNow(object id)
        {
            if (id == null)
            {
                return false;
            }

            if (opening.Contains(id))
            {
                // A page asking for itself while it opens: the opening under way places it.
                return false;
            }

            PendingId = null;
            SetSelected(id);
            return Equals(id, OpenId) || Open(id);
        }

        private void OpenPending()
        {
            scheduled = false;
            if (opening.Count > 0 || PendingId == null)
            {
                // A page is still opening (it pumps messages, with a dialog for instance): it schedules this again when done.
                return;
            }

            var target = PendingId;
            PendingId = null;
            if (!Equals(target, OpenId))
            {
                Open(target);
            }
        }

        private bool Open(object target)
        {
            object view;
            opening.Add(target);
            try
            {
                view = openPage(target);
                if (view != null)
                {
                    // Opened of the new one has just run; now Closed of the previous one, as always.
                    if (OpenId != null && !Equals(OpenId, target))
                    {
                        closePage(OpenId);
                    }

                    OpenId = target;
                    if (PendingId == null)
                    {
                        SetSelected(target);
                    }

                    placePage(target, view);
                }
                else
                {
                    MarkOpenAgain(target);
                }
            }
            catch
            {
                MarkOpenAgain(target);
                throw;
            }
            finally
            {
                opening.RemoveAt(opening.Count - 1);
                if (opening.Count == 0 && PendingId != null)
                {
                    // A click that arrived meanwhile: its mark gets painted before its page starts.
                    Schedule();
                }
            }

            if (view == null)
            {
                return false;
            }

            Placed?.Invoke(target, view);
            return true;
        }

        private void MarkOpenAgain(object failedTarget)
        {
            // A newer click that arrived while the page was failing keeps its mark and its wait.
            if (PendingId != null && !Equals(PendingId, failedTarget))
            {
                return;
            }

            PendingId = null;
            SetSelected(OpenId);
        }

        private void SetSelected(object id)
        {
            if (Equals(SelectedId, id))
            {
                return;
            }

            SelectedId = id;
            SelectedChanged?.Invoke(id);
        }

        private void Schedule()
        {
            if (scheduled)
            {
                return;
            }

            scheduled = true;
            schedule(OpenPending);
        }
    }
}
