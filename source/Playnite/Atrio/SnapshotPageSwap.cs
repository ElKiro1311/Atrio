using System;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Playnite.Atrio
{
    /// <summary>
    /// Shows a front (the saved picture of a page, or a grey silhouette of it) where the page will go, lets it
    /// be painted, and only then mounts the real page behind it (<see cref="PageKeeper.Prepare"/>). As soon as
    /// the real one shows its content, it takes the front's place in the same pass that draws it: no fade, no
    /// jump and no blank frame. If the real one never comes (it fails, or what it shows is its welcome page,
    /// see <see cref="GiveUp"/>), the front is taken away and the real one, or nothing, is shown as without it.
    /// If the user leaves meanwhile, the mounting behind is stowed and the front is let go. Everything runs on
    /// the thread of the window. What is shown is told to <paramref name="show"/> (the program puts it on
    /// screen through its usual binding), never set on the keeper directly: it has one writer.
    /// </summary>
    public sealed class SnapshotPageSwap : IDisposable
    {
        private static readonly Playnite.SDK.ILogger logger = Playnite.SDK.LogManager.GetLogger();

        private readonly PageKeeper keeper;
        private readonly Action<FrameworkElement> show;
        private readonly Func<FrameworkElement, bool> filled;
        private readonly Func<FrameworkElement, bool> dressed;
        private readonly Func<DateTime> now;
        private DispatcherTimer timer;
        private FrameworkElement real;
        private DateTime since;
        private DateTime? filledSince;

        public SnapshotPageSwap(PageKeeper keeper, Action<FrameworkElement> show,
            Func<FrameworkElement, bool> filled, Func<DateTime> now = null,
            Func<FrameworkElement, bool> dressed = null)
        {
            this.keeper = keeper ?? throw new ArgumentNullException(nameof(keeper));
            this.show = show ?? throw new ArgumentNullException(nameof(show));
            this.filled = filled ?? throw new ArgumentNullException(nameof(filled));
            this.dressed = dressed;
            this.now = now ?? (() => DateTime.Now);
            PollInterval = TimeSpan.FromMilliseconds(100);
            Limit = TimeSpan.FromMinutes(2);
            DressLimit = TimeSpan.FromSeconds(2);
        }

        public TimeSpan PollInterval { get; set; }

        /// <summary>How long the front may stay up while the real page mounts behind it.</summary>
        public TimeSpan Limit { get; set; }

        /// <summary>
        /// How long the front may stay up once the real page is already filled but still reports not dressed:
        /// if the look never finishes (for instance after an add-on update), the page is shown anyway.
        /// </summary>
        public TimeSpan DressLimit { get; set; }

        /// <summary>
        /// Whether waiting is pointless and the real page should be shown as it is: the page of an add-on
        /// without data never fills, and its welcome is the answer.
        /// </summary>
        public Func<bool> GiveUp { get; set; }

        /// <summary>What is on screen in place of the real page, until it is swapped or let go.</summary>
        public FrameworkElement Front { get; private set; }

        /// <summary>Raised when the real page has taken the front's place.</summary>
        public event Action<FrameworkElement> Swapped;

        /// <summary>Raised when the real page could not be mounted: the front is already taken away.</summary>
        public event Action Failed;

        /// <summary>
        /// Puts <paramref name="front"/> on screen at once and, once it has been painted, calls
        /// <paramref name="mountBehind"/>, which mounts the real page unseen and returns it.
        /// </summary>
        public bool Begin(FrameworkElement front, Func<FrameworkElement> mountBehind, Action<Action> afterPaint)
        {
            if (front == null || mountBehind == null || afterPaint == null || Front != null)
            {
                return false;
            }

            Front = front;
            since = now();
            filledSince = null;
            show(front);
            afterPaint(() =>
            {
                if (Front != front)
                {
                    return;
                }

                try
                {
                    real = mountBehind();
                }
                catch (Exception e)
                {
                    logger.Error(e, "Failed to mount the page behind its picture.");
                    Fail();
                    return;
                }

                if (real == null)
                {
                    Fail();
                    return;
                }

                timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = PollInterval };
                timer.Tick += (_, __) => Tick();
                timer.Start();
                Tick();
            });
            return true;
        }

        /// <summary>One look at how the mounting behind is going. Also driven by the timer.</summary>
        public void Tick()
        {
            var front = Front;
            if (front == null)
            {
                return;
            }

            if (!ReferenceEquals(keeper.Page, front))
            {
                // The user went elsewhere: the front is no longer ours to take away.
                Cancel();
                return;
            }

            if (real == null)
            {
                return;
            }

            // It may have been put away while it is waited for, or before (left half mounted on an earlier visit):
            // hidden, it never fills, so it goes on mounting. One let go of because its data changed can't, and is
            // shown as it is.
            var mounting = keeper.IsPreparing(real) || keeper.Prepare(real);
            var isFilled = filled(real);
            var isDressed = false;
            var currentTime = now();
            if (isFilled)
            {
                if (filledSince == null)
                {
                    filledSince = currentTime;
                }

                isDressed = dressed == null || dressed(real);
            }
            else
            {
                filledSince = null;
            }

            var dressTimedOut = isFilled && !isDressed && currentTime - filledSince.Value >= DressLimit;
            if (dressTimedOut)
            {
                logger.Warn($"Page is filled but not dressed after {DressLimit.TotalSeconds:0.##}s; showing it anyway.");
            }

            if (!mounting || (isFilled && isDressed) || dressTimedOut ||
                GiveUp?.Invoke() == true || currentTime - since >= Limit)
            {
                Swap(real);
            }
        }

        public void Dispose()
        {
            Cancel();
        }

        private void Swap(FrameworkElement page)
        {
            Stop();
            Front = null;
            show(page);
            // Not a fade: the picture and the page are the same drawing, and one frame draws the page alone.
            PageFade.Finish(page);
            FocusInto(page);
            Swapped?.Invoke(page);
        }

        private void Fail()
        {
            var front = Front;
            Stop();
            Front = null;
            if (front != null && ReferenceEquals(keeper.Page, front))
            {
                show(null);
            }

            Failed?.Invoke();
        }

        private void Cancel()
        {
            Stop();
            Front = null;
            if (real != null && keeper.IsPreparing(real))
            {
                keeper.Stow(real);
            }

            real = null;
        }

        private void Stop()
        {
            timer?.Stop();
            timer = null;
            filledSince = null;
        }

        private static void FocusInto(FrameworkElement page)
        {
            try
            {
                var focusable = FirstFocusable(page);
                if (focusable != null)
                {
                    Keyboard.Focus(focusable);
                }
            }
            catch (InvalidOperationException)
            {
                // No focus to move: the page is shown all the same.
            }
        }

        private static FrameworkElement FirstFocusable(DependencyObject root)
        {
            var count = VisualTreeHelper.GetChildrenCount(root);
            for (var childIndex = 0; childIndex < count; childIndex++)
            {
                var child = VisualTreeHelper.GetChild(root, childIndex);
                if (child is FrameworkElement element && element.Focusable && element.IsEnabled && element.IsVisible &&
                    element.ActualWidth > 0 && element.ActualHeight > 0)
                {
                    return element;
                }

                var nested = FirstFocusable(child);
                if (nested != null)
                {
                    return nested;
                }
            }

            return null;
        }
    }
}
