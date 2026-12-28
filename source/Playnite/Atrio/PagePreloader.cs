using Playnite.Native;
using Playnite.SDK;
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace Playnite.Atrio
{
    /// <summary>
    /// Builds a kept page while the program is quiet, before the user asks for it, and mounts it unseen
    /// (<see cref="PageKeeper.Prepare"/>) until it shows its content, so that going there finds it ready. It does the
    /// same after the page is let go of, once the changes of its data have stopped. It does nothing until it's
    /// started, which is only for who uses the page: see <see cref="StartWithProgram"/>. Everything runs on the thread
    /// of the window.
    /// </summary>
    public sealed class PagePreloader : IDisposable
    {
        // Without a key, a click, the wheel or a move of the mouse for this long.
        internal static readonly TimeSpan QuietInput = TimeSpan.FromSeconds(3);
        internal static readonly TimeSpan QuietData = TimeSpan.FromSeconds(5);
        internal static readonly TimeSpan BetweenBuilds = TimeSpan.FromSeconds(20);
        // Once it shows something, the rest of it gets this long to arrive.
        internal static readonly TimeSpan Settle = TimeSpan.FromSeconds(2);
        // Long, for a loaded computer: its data may still be on the way.
        internal static readonly TimeSpan FillLimit = TimeSpan.FromMinutes(2);
        // Runs, counting the ones after the visit, for which having opened the page counts as using it.
        internal const int RunsKept = 5;

        private static readonly ILogger logger = LogManager.GetLogger();
        private static readonly TimeSpan interval = TimeSpan.FromMilliseconds(500);

        private readonly KeptPage kept;
        private readonly Func<PageKeeper> keeper;
        private readonly Func<bool> allowed;
        private readonly Func<FrameworkElement, bool> filled;
        private readonly Func<DateTime> now;
        private DispatcherTimer timer;
        private FrameworkElement preparing;
        private DateTime preparingSince;
        private DateTime? filledSince;
        private DateTime lastBuild;
        private DateTime lastInput;
        private DateTime lastTick;
        private TimeSpan lastCpu;
        private int calmTicks;
        private bool prepareAtOnce;
        private Point lastMouse;

        /// <param name="kept">The page to have ready.</param>
        /// <param name="keeper">Where it's shown.</param>
        /// <param name="allowed">Whether it may be built or go on filling now: not with a game running, for one.</param>
        /// <param name="filled">Whether the page already shows its content.</param>
        /// <param name="now">The clock, for tests.</param>
        public PagePreloader(KeptPage kept, Func<PageKeeper> keeper, Func<bool> allowed, Func<FrameworkElement, bool> filled,
            Func<DateTime> now = null)
        {
            this.kept = kept ?? throw new ArgumentNullException(nameof(kept));
            this.keeper = keeper ?? throw new ArgumentNullException(nameof(keeper));
            this.allowed = allowed ?? throw new ArgumentNullException(nameof(allowed));
            this.filled = filled ?? throw new ArgumentNullException(nameof(filled));
            this.now = now ?? (() => DateTime.Now);
        }

        /// <summary>
        /// Asked right before building, and never while filling: whether what the page reads is there to be read
        /// without waiting. It is asked again until it says yes.
        /// </summary>
        public Func<bool> Ready { get; set; }

        /// <summary>
        /// Whether a saved picture that counts can be shown instead of the page right away. Asked on the first
        /// ticks of a run that may prepare the page; without one, that first preparation happens as soon as the
        /// window is there, with no quiet waited for. Null counts as no picture.
        /// </summary>
        public Func<bool> HasValidSnapshot { get; set; }

        /// <summary>
        /// Whether the saved picture is still being read. While it is, the first preparation does not rush:
        /// building at once would stop the window for seconds just before a click that the picture, once read,
        /// would have answered at once.
        /// </summary>
        public Func<bool> SnapshotPending { get; set; }

        /// <summary>
        /// Whether the user has asked for the page. Then it is not hidden from here any more: whoever waits for it
        /// needs it mounted until it's shown. Null counts as no.
        /// </summary>
        public Func<bool> Wanted { get; set; }

        /// <summary>
        /// Called as the program starts. The page takes its memory once it's built, so it is built ahead from the
        /// start only for who opened it in any of the last <see cref="RunsKept"/> runs. For the rest, from their
        /// first visit: see <see cref="Visited"/>.
        /// </summary>
        /// <param name="settings">Where the last run left whether the page was opened.</param>
        /// <param name="save">Writes them.</param>
        public void StartWithProgram(AtrioSettings settings, Action save)
        {
            if (settings.AchievementsOpenedRuns <= 0)
            {
                return;
            }

            // This run is one of the counted ones; only a visit in it renews the count.
            settings.AchievementsOpenedRuns--;
            settings.AchievementsOpened = false;
            save();
            // With no picture to show, the first preparation of this run does not wait for quiet.
            prepareAtOnce = true;
            Start();
        }

        /// <summary>The user opened the page: it is kept ready from now on, and from the start for the next runs.</summary>
        public void Visited(AtrioSettings settings, Action save)
        {
            if (!settings.AchievementsOpened || settings.AchievementsOpenedRuns != RunsKept)
            {
                settings.AchievementsOpened = true;
                settings.AchievementsOpenedRuns = RunsKept;
                save();
            }

            Start();
        }

        public void Start()
        {
            if (timer != null)
            {
                return;
            }

            kept.StartWatching();
            lastInput = lastTick = now();
            lastCpu = CpuTime();
            InputManager.Current.PreProcessInput += OnInput;
            timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = interval };
            timer.Tick += OnTimer;
            timer.Start();
        }

        public void Dispose()
        {
            if (timer == null)
            {
                return;
            }

            timer.Stop();
            timer = null;
            InputManager.Current.PreProcessInput -= OnInput;
        }

        /// <summary>The user did something: nothing new is built for a while.</summary>
        public void NoteInput()
        {
            lastInput = now();
        }

        /// <param name="calm">The computer and the thread of the window have had little to do lately.</param>
        public void Tick(bool calm)
        {
            if (timer == null)
            {
                return;
            }

            var time = now();
            if (preparing != null)
            {
                Follow(time);
                return;
            }

            // The first preparation of a run with no picture that counts: as soon as the window is there,
            // with none of the quiet waited for. Only that one: it is over as soon as a page is prepared.
            var atOnce = prepareAtOnce && SnapshotPending?.Invoke() != true && HasValidSnapshot?.Invoke() != true;
            if (!atOnce && (!calm || time - lastInput < QuietInput || time - kept.LastChange < QuietData ||
                time - lastBuild < BetweenBuilds))
            {
                return;
            }

            if (kept.IsCurrent || !allowed() || Ready?.Invoke() == false)
            {
                return;
            }

            var target = keeper();
            if (target == null)
            {
                return;
            }

            lastBuild = time;
            var page = kept.Get();
            if (target.Prepare(page))
            {
                preparing = page;
                preparingSince = time;
                filledSince = null;
                prepareAtOnce = false;
            }
        }

        private void Follow(DateTime time)
        {
            var target = keeper();
            // Shown because the user asked for it, or let go of because its data changed.
            if (target == null || !target.IsPreparing(preparing))
            {
                preparing = null;
                return;
            }

            // Asked for and still filling: not allowed to build ahead by now, but it's no longer ahead of anything.
            if (Wanted?.Invoke() == true)
            {
                return;
            }

            if (filledSince == null && filled(preparing))
            {
                filledSince = time;
            }

            if (!allowed() || time - filledSince >= Settle || time - preparingSince >= FillLimit)
            {
                target.Stow(preparing);
                preparing = null;
            }
        }

        private void OnTimer(object sender, EventArgs e)
        {
            try
            {
                var time = now();
                var cpu = CpuTime();
                // A late tick means the thread of the window was busy.
                var calm = time - lastTick < interval + TimeSpan.FromMilliseconds(300) &&
                    cpu - lastCpu < TimeSpan.FromMilliseconds(150);
                lastTick = time;
                lastCpu = cpu;
                calmTicks = calm ? calmTicks + 1 : 0;
                Tick(calmTicks >= 2);
            }
            catch (Exception exc) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                // It's built when asked for, as without this.
                logger.Error(exc, "Failed to build a page ahead of time.");
                Dispose();
            }
        }

        private void OnInput(object sender, PreProcessInputEventArgs e)
        {
            var input = e.StagingItem.Input;
            if (input is MouseButtonEventArgs || input is MouseWheelEventArgs || input is KeyboardEventArgs ||
                input is TouchEventArgs || input is StylusEventArgs)
            {
                NoteInput();
            }
            else if (input is MouseEventArgs mouse && mouse.RoutedEvent == Mouse.PreviewMouseMoveEvent)
            {
                // Also raised when what is under a still pointer changes.
                var position = mouse.GetPosition(null);
                if (position != lastMouse)
                {
                    lastMouse = position;
                    NoteInput();
                }
            }
        }

        private static TimeSpan CpuTime()
        {
            using (var process = Process.GetCurrentProcess())
            {
                return process.TotalProcessorTime;
            }
        }

        [DllImport("shell32.dll")]
        private static extern int SHQueryUserNotificationState(out int state);

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

        /// <summary>A game or a video has the whole screen, also one that Atrio didn't start.</summary>
        public static bool AnotherAppHasTheScreen()
        {
            var window = User32.GetForegroundWindow();
            GetWindowThreadProcessId(window, out var owner);
            using (var process = Process.GetCurrentProcess())
            {
                // Atrio's own window filling the screen is not another app.
                if (window == IntPtr.Zero || owner == process.Id)
                {
                    return false;
                }
            }

            // Busy, a full screen Direct3D program, a presentation and a full screen app.
            return SHQueryUserNotificationState(out var state) == 0 && (state == 2 || state == 3 || state == 4 || state == 7);
        }
    }
}
