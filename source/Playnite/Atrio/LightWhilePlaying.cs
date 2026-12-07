using Playnite.Controls;
using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;

namespace Playnite.Atrio
{
    /// <summary>
    /// While a game is open and Atrio isn't on screen, Atrio lets go of what it keeps in memory only to be quick:
    /// the pictures it already decoded and the blurred copies of the backgrounds. Windows gets that memory back for
    /// the game. Everything loads again from the disk when Atrio is shown.
    /// It also lets go of the graphics card: WPF keeps on the card the pictures of every page it drew, also the pages
    /// that are only hidden (Home, every game, collections), and a copy of each background (the BitmapCache of FadeImage).
    /// Once no window of Atrio draws with the card and no copy is left, WPF closes its device and Windows gives all of it
    /// to the game (measured: 228 MB to 0 with the window minimized). Without taking the copies away, a minimized or
    /// hidden window kept nearly all of it: WPF lets them go only when it draws, and such a window isn't drawn.
    /// With the window shown again, Atrio draws with the card again before anything is seen.
    /// A window drawn with the card on more than one screen is the exception: WPF draws a part of it for each screen, and
    /// when its device closes, Windows keeps on the card an image the size of the window until Atrio closes (measured:
    /// 18.5 MB for a window of 3456x1408, 4 MB for one of 1000x900; again each time it's drawn like that). While a window
    /// is like that, Atrio keeps the card and lets go only of the copies on it; one that gets like that once Atrio let go
    /// keeps drawing with the card until it's on one screen. A window that was between two screens and isn't any more
    /// leaves its image once, and nothing after that (measured): Atrio lets go of the card then. A window that opens while
    /// Atrio let go of the card is drawn without it from the start. A maximized window doesn't reach the screen next to
    /// it any more (<see cref="MaximizedOnOneScreen"/>). And if letting go of the card leaves more on it twice in a row
    /// without that reason, Atrio keeps it from then on.
    /// </summary>
    public static class LightWhilePlaying
    {
        /// <summary>Atrio waits a bit, so a quick look at the game and back changes nothing.</summary>
        public static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

        /// <summary>While the game goes on, it lets go again from time to time: some pages keep loading in the background.</summary>
        public static readonly TimeSpan Again = TimeSpan.FromMinutes(10);

        /// <summary>Windows takes the memory back once WPF draws again without the card: a moment after asking.</summary>
        public static readonly TimeSpan CardSettles = TimeSpan.FromSeconds(3);

        /// <summary>If something is still on the card then, it's looked at again this much later, before deciding.</summary>
        public static readonly TimeSpan CardSettlesSlowly = TimeSpan.FromSeconds(10);

        /// <summary>Less than this left on the card once Atrio let go of it is nothing (measured: 0 MB, each time).</summary>
        public const long NothingLeft = 1048576;

        private const int WM_WINDOWPOSCHANGED = 0x0047;

        private static readonly ILogger logger = LogManager.GetLogger();
        private static DispatcherTimer timer;
        private static Func<bool> isEnabled;
        private static Func<bool> isGameOpen;
        private static DateTime? hiddenSince;
        private static DateTime? lastLight;
        private static Window watchedWindow;
        private static bool cardLetGo;
        private static bool lettingGoOfCard;
        private static bool keepingCard;
        private static bool cardLeavesMore;
        private static bool wereOnSeveralScreens;
        private static bool letGoAfterSeveralScreens;
        private static bool screensFailed;
        private static int timesLetGo;
        private static int timesLeftMore;
        private static int windowsSwitched;
        private static long? leftBehind;
        private static readonly Dictionary<HwndSource, RenderMode> windowsWithoutCard = new Dictionary<HwndSource, RenderMode>();
        private static readonly List<Tuple<WeakReference<UIElement>, object>> copiesTakenAway = new List<Tuple<WeakReference<UIElement>, object>>();
        private static readonly HashSet<HwndSource> windowsWatched = new HashSet<HwndSource>();
        private static readonly HashSet<HwndSource> windowsOnSeveralScreens = new HashSet<HwndSource>();

        // HwndSource keeps its hooks only weakly: the delegate is kept here.
        private static readonly HwndSourceHook screensHook = ScreensHook;

        /// <summary>
        /// Atrio let go of what it holds on the graphics card, because a game is open and its window isn't seen: of all of
        /// it, drawing without the card, or only of the copies on it while it keeps the card (<see cref="IsCardKept"/>).
        /// </summary>
        public static bool IsCardLetGo => cardLetGo;

        /// <summary>This time Atrio kept the card and let go only of the copies on it.</summary>
        public static bool IsCardKept => cardLetGo && keepingCard;

        /// <summary>The windows of Atrio on more than one screen, as they were last drawn with the card.</summary>
        public static int WindowsOnSeveralScreens => windowsOnSeveralScreens.Count(a => !a.IsDisposed);

        public static void Attach(Dispatcher dispatcher, Func<bool> enabled, Func<bool> gameOpen)
        {
            if (timer != null || dispatcher == null)
            {
                return;
            }

            isEnabled = enabled;
            isGameOpen = gameOpen;

            // Where each window is drawn, from the moment it's shown; also those already open.
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent, new RoutedEventHandler(Window_Loaded));
            dispatcher.BeginInvoke(new Action(WatchAllScreens), DispatcherPriority.Background);
            timer = new DispatcherTimer(DispatcherPriority.Background, dispatcher) { Interval = TimeSpan.FromSeconds(10) };
            timer.Tick += (_, __) => Check(DateTime.Now);
            timer.Start();
        }

        /// <summary>Minimized, hidden in the tray or covered by nothing: the window isn't on screen.</summary>
        public static bool IsWindowHidden(Window window)
        {
            return window == null || !window.IsVisible || window.WindowState == WindowState.Minimized;
        }

        /// <summary>Whether this check is the moment to let go: the whole decision, apart from the window and the games.</summary>
        public static bool ShouldLighten(bool enabled, bool gameOpen, bool hidden, DateTime now, ref DateTime? hiddenFrom, ref DateTime? last)
        {
            if (!enabled || !gameOpen || !hidden)
            {
                hiddenFrom = null;
                return false;
            }

            if (hiddenFrom == null)
            {
                hiddenFrom = now;
                return false;
            }

            if (now - hiddenFrom.Value < Wait)
            {
                return false;
            }

            if (last != null && last.Value >= hiddenFrom.Value && now - last.Value < Again)
            {
                return false;
            }

            last = now;
            return true;
        }

        /// <summary>
        /// Whether letting go of the card left more on it than the time before (what stayed then, null the first time):
        /// something stays behind each time, and each time would add more. Once is allowed, as something can stay anyway.
        /// </summary>
        public static bool LeavesMore(long? before, long now)
        {
            return before != null && now >= NothingLeft && now - before.Value >= NothingLeft;
        }

        /// <summary>
        /// What one more time letting go of the card says (what stayed on it the time before, null the first time): true
        /// when Atrio should keep the card from now on. More than the time before once can be anything (a window that was
        /// still closing, a counter a bit late); twice in a row, letting go leaves more each time. A window that was
        /// between two screens explains it (it leaves its image once): that time neither counts nor clears what counted.
        /// </summary>
        public static bool KeepsLeavingMore(long? before, long now, bool explained, ref int timesMore)
        {
            if (explained)
            {
                return false;
            }

            if (!LeavesMore(before, now))
            {
                timesMore = 0;
                return false;
            }

            timesMore++;
            return timesMore >= 2;
        }

        private static void Check(DateTime now)
        {
            try
            {
                var window = Application.Current?.MainWindow;
                Watch(window);
                WatchAllScreens();
                var hidden = IsWindowHidden(window);
                if (!hidden)
                {
                    // The window tells when it's shown again; this is in case something showed it in another way.
                    TakeCardBack();
                }
                else if (cardLetGo)
                {
                    // A window opened while the game goes on (a notice, a dialog) lets go of the card too.
                    LetGoOfWindows();
                }

                if (ShouldLighten(isEnabled?.Invoke() == true, isGameOpen?.Invoke() == true, hidden, now, ref hiddenSince, ref lastLight))
                {
                    Lighten();
                    LetGoOfCard();
                }
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to let go of memory while a game is open.");
            }
        }

        /// <summary>The main window is watched so the card comes back before it's drawn: restored, or shown from the tray.</summary>
        private static void Watch(Window window)
        {
            if (window == watchedWindow)
            {
                return;
            }

            if (watchedWindow != null)
            {
                watchedWindow.IsVisibleChanged -= Window_IsVisibleChanged;
                watchedWindow.StateChanged -= Window_StateChanged;
            }

            watchedWindow = window;
            if (window != null)
            {
                window.IsVisibleChanged += Window_IsVisibleChanged;
                window.StateChanged += Window_StateChanged;
            }
        }

        private static void Window_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            WindowChanged(sender as Window);
        }

        private static void Window_StateChanged(object sender, EventArgs e)
        {
            WindowChanged(sender as Window);
        }

        private static void WindowChanged(Window window)
        {
            try
            {
                if (!IsWindowHidden(window))
                {
                    // Seen again, even for a moment (Check looks only every 10 seconds and can miss it): the next time it's
                    // hidden is a new time, with its own wait. Without this, after a quick look at Atrio during a game it
                    // took the card back and kept it until ten minutes after the last time it let go (Again).
                    hiddenSince = null;
                    TakeCardBack();
                }
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to draw with the graphics card again.");
            }
        }

        /// <summary>
        /// A window that opens while Atrio let go of the card draws without it from the start: drawn with the card first,
        /// and between two screens, it would leave its image on it once it changed. Called before the window is shown.
        /// </summary>
        public static void WindowOpened(Window window)
        {
            try
            {
                // Only the windows of the thread that lets go (another one's would refuse to be touched from there).
                if (!cardLetGo || keepingCard || timer == null || !timer.Dispatcher.CheckAccess() ||
                    !(HwndSource.FromHwnd(new WindowInteropHelper(window).Handle) is HwndSource source) || source.IsDisposed ||
                    !(source.CompositionTarget is HwndTarget target) || windowsWithoutCard.ContainsKey(source))
                {
                    return;
                }

                windowsWithoutCard[source] = target.RenderMode;
                if (target.RenderMode != RenderMode.SoftwareOnly)
                {
                    target.RenderMode = RenderMode.SoftwareOnly;
                }
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to draw a new window without the graphics card.");
            }
        }

        private static void Window_Loaded(object sender, RoutedEventArgs e)
        {
            try
            {
                // Only the windows of the thread that lets go: an add-on's window on a thread of its own isn't let go
                // either, and what is noted here is touched only from that thread.
                if (timer != null && timer.Dispatcher.CheckAccess() &&
                    sender is Window window && PresentationSource.FromVisual(window) is HwndSource source)
                {
                    WatchScreens(source);
                }
            }
            catch (Exception ex)
            {
                logger.Error(ex, "Failed to watch where a window is drawn.");
            }
        }

        private static void WatchAllScreens()
        {
            foreach (var source in OwnWindows())
            {
                WatchScreens(source);
            }
        }

        /// <summary>From now on, each time the window moves, Atrio notes whether it's on more than one screen.</summary>
        private static void WatchScreens(HwndSource source)
        {
            if (source.IsDisposed)
            {
                return;
            }

            if (windowsWatched.Add(source))
            {
                source.AddHook(screensHook);
                source.Disposed += Source_Disposed;
            }

            LookAtScreens(source);
        }

        private static void Source_Disposed(object sender, EventArgs e)
        {
            if (sender is HwndSource source)
            {
                source.Disposed -= Source_Disposed;
                windowsWatched.Remove(source);
                windowsOnSeveralScreens.Remove(source);
            }
        }

        private static IntPtr ScreensHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WM_WINDOWPOSCHANGED && !screensFailed && timer != null && timer.Dispatcher.CheckAccess())
            {
                try
                {
                    if (HwndSource.FromHwnd(hwnd) is HwndSource source)
                    {
                        LookAtScreens(source);
                    }
                }
                catch (Exception e)
                {
                    // Once: a window being moved sends this many times a second.
                    screensFailed = true;
                    logger.Error(e, "Failed to look at where a window is drawn.");
                }
            }

            return IntPtr.Zero;
        }

        /// <summary>
        /// Notes whether the window is on more than one screen now, if it's drawn with the card and seen. Minimized or
        /// hidden, it stays as it was last drawn: it comes back the same way.
        /// </summary>
        private static void LookAtScreens(HwndSource source)
        {
            if (source.IsDisposed || !(source.CompositionTarget is HwndTarget target))
            {
                return;
            }

            if (RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly || target.RenderMode == RenderMode.SoftwareOnly)
            {
                // Drawn without the card: nothing of it is there.
                return;
            }

            var hwnd = source.Handle;
            if (!ScreenGeometry.IsWindowVisible(hwnd) || ScreenGeometry.IsIconic(hwnd))
            {
                return;
            }

            var drawn = ScreenGeometry.ClientOnScreen(hwnd);
            if (drawn == null)
            {
                return;
            }

            if (ScreenGeometry.ScreensUnder(drawn.Value, ScreenGeometry.Screens()) > 1)
            {
                windowsOnSeveralScreens.Add(source);
                wereOnSeveralScreens = true;
            }
            else
            {
                windowsOnSeveralScreens.Remove(source);
            }
        }

        /// <summary>Lets go of the card, and tells in the log how much of it Atrio held before and after.</summary>
        private static async void LetGoOfCard()
        {
            if (cardLetGo || lettingGoOfCard)
            {
                return;
            }

            lettingGoOfCard = true;
            var explained = false;
            var decided = false;
            try
            {
                var before = await Task.Run(() => VideoMemory.Read());

                // Back on the thread of the window, which may be on screen again by now. Without a main window (it isn't
                // made yet) nothing would bring the card back when one shows: it waits for the next time.
                var window = Application.Current?.MainWindow;
                if (window == null || !IsWindowHidden(window) || !LetGoOfCardNow())
                {
                    return;
                }

                var thisTime = timesLetGo;
                var kept = keepingCard;
                var why = kept ? WhyKept() : null;

                // A window was between two screens since the last time: it leaves its image this time, once.
                explained = !kept && letGoAfterSeveralScreens;
                var windows = windowsWithoutCard.Count;
                var copies = copiesTakenAway.Count;
                var switched = windowsSwitched;

                // Seen again meanwhile, what is on the card is what Atrio draws again: that isn't measured.
                bool stillLetGo() => cardLetGo && timesLetGo == thisTime;
                await Task.Delay(CardSettles);
                var after = stillLetGo() ? await Task.Run(() => VideoMemory.Read()) : null;
                if (!kept && stillLetGo() && after != null && after.Dedicated >= NothingLeft)
                {
                    // Windows may take a moment longer to take it back: one more look, before deciding anything. Without
                    // it, nothing is decided.
                    await Task.Delay(CardSettlesSlowly);
                    after = stillLetGo() ? await Task.Run(() => VideoMemory.Read()) : null;
                }

                if (!stillLetGo())
                {
                    logger.Info($"{(kept ? "Kept" : "Let go of")} the graphics card while a game is open ({Describe(before)} before), " +
                        "but Atrio was seen again before what was left could be measured.");
                    return;
                }

                if (kept)
                {
                    logger.Info($"Kept the graphics card while a game is open, because {why}: {Describe(before)} -> {Describe(after)} " +
                        $"(cached copies dropped: {copies}).");
                    return;
                }

                logger.Info($"Let go of the graphics card while a game is open: {Describe(before)} -> {Describe(after)} " +
                    $"(windows drawn without it: {windows}; cached copies dropped: {copies}" +
                    $"{(explained ? "; a window was on more than one screen since the last time, and leaves its image once" : "")}).");
                if (after == null)
                {
                    return;
                }

                if (windowsSwitched != switched || OwnWindows().Any(a => a.CompositionTarget != null && !windowsWithoutCard.ContainsKey(a)))
                {
                    // A window drew with the card meanwhile (one that opened, or one between two screens): what is on it
                    // isn't only what stayed.
                    logger.Info("A window of Atrio drew with the graphics card meanwhile: this time isn't compared with the time before.");
                    return;
                }

                decided = true;
                if (KeepsLeavingMore(leftBehind, after.Dedicated, explained, ref timesLeftMore))
                {
                    cardLeavesMore = true;
                    logger.Warn($"Letting go of the graphics card left more on it than the time before, twice in a row ({Describe(leftBehind)} -> " +
                        $"{Describe(after)}): from now on Atrio keeps it while a game is open, and lets go only of the copies on it.");
                }

                leftBehind = after.Dedicated;
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to let go of the graphics card while a game is open.");
            }
            finally
            {
                if (explained && !decided)
                {
                    // Nothing measured: the window that was between two screens may have left its image this time, and
                    // the next time is explained by it too.
                    wereOnSeveralScreens = true;
                }

                lettingGoOfCard = false;
            }
        }

        private static string WhyKept()
        {
            if (cardLeavesMore)
            {
                return "letting go of it left more on it each time";
            }

            var names = windowsOnSeveralScreens.Where(a => !a.IsDisposed).Select(a => a.RootVisual?.GetType().Name ?? "a window").Distinct();
            return $"a window is drawn on more than one screen ({string.Join(", ", names)}), and letting go of the card " +
                "would leave an image of it there until Atrio closes";
        }

        private static string Describe(VideoMemory.Usage usage)
        {
            return usage == null ? "unknown" : Describe(usage.Dedicated);
        }

        private static string Describe(long? bytes)
        {
            return bytes == null ? "unknown" : $"{bytes / 1048576} MB";
        }

        /// <summary>
        /// From now on Atrio lets go of the card, until its window is seen again: drawing without it, or, while a window
        /// is on more than one screen, only taking the copies on it away. False when it already did, or when the person
        /// draws without the card anyway (the setting, or --forcesoftwarerender): there's nothing to give.
        /// </summary>
        public static bool LetGoOfCardNow()
        {
            if (cardLetGo || RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly)
            {
                return false;
            }

            // Where each window is, in case one moved without telling.
            WatchAllScreens();
            cardLetGo = true;
            timesLetGo++;
            keepingCard = cardLeavesMore || WindowsOnSeveralScreens > 0;
            if (!keepingCard)
            {
                letGoAfterSeveralScreens = wereOnSeveralScreens;
                wereOnSeveralScreens = false;
            }

            LetGoOfWindows();
            return true;
        }

        /// <summary>
        /// Every window of Atrio draws without the card, and the copies that elements keep of themselves on the card are
        /// taken away: WPF closes its device once nothing uses it, and that frees everything it held. It has to be each
        /// window: the way of drawing of the whole process (ProcessRenderMode) changed afterwards doesn't reach the
        /// windows already open (measured: 258 MB before and after). Keeping the card, only the copies go. What each
        /// window and element had is kept to give it back. Also for the windows opened since, while the game goes on.
        /// </summary>
        private static void LetGoOfWindows()
        {
            var changed = false;
            foreach (var source in OwnWindows())
            {
                var target = source.CompositionTarget;
                if (target == null || windowsWithoutCard.ContainsKey(source))
                {
                    continue;
                }

                if (!keepingCard && windowsOnSeveralScreens.Contains(source) && target.RenderMode != RenderMode.SoftwareOnly)
                {
                    // Drawn with the card on more than one screen since Atrio let go of it: drawn without it now, it would
                    // leave its image on the card. It keeps drawing with it until it's on one screen; a later look lets go.
                    continue;
                }

                windowsWithoutCard[source] = target.RenderMode;
                if (!keepingCard && target.RenderMode != RenderMode.SoftwareOnly)
                {
                    target.RenderMode = RenderMode.SoftwareOnly;
                    windowsSwitched++;
                }

                if (source.RootVisual != null)
                {
                    TakeCopiesAway(source.RootVisual, copiesTakenAway);
                }

                changed = true;
            }

            if (changed)
            {
                AskForAFrame();
            }
        }

        /// <summary>
        /// Takes away the CacheMode of every element under the root (FadeImage keeps a BitmapCache, a copy of the whole
        /// background on the card), and notes what each one had, to give it back with <see cref="GiveCopiesBack"/>.
        /// </summary>
        public static void TakeCopiesAway(DependencyObject root, List<Tuple<WeakReference<UIElement>, object>> taken)
        {
            var pending = new Stack<DependencyObject>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                var node = pending.Pop();
                if (node is UIElement element && element.CacheMode != null)
                {
                    // Its own value, a binding, or nothing (the value comes from its style or template): each can be
                    // given back. Another expression (a DynamicResource) can't be reused once removed, so it stays.
                    var own = element.ReadLocalValue(UIElement.CacheModeProperty);
                    if (!(own is Expression) || own is System.Windows.Data.BindingExpressionBase)
                    {
                        taken.Add(Tuple.Create(new WeakReference<UIElement>(element), own));
                        element.CacheMode = null;
                    }
                }

                // Only what is drawn: a 3D visual, or anything that isn't a Visual, has no children to look at here.
                if (node is Visual)
                {
                    var count = VisualTreeHelper.GetChildrenCount(node);
                    for (var i = 0; i < count; i++)
                    {
                        pending.Push(VisualTreeHelper.GetChild(node, i));
                    }
                }
            }
        }

        /// <summary>Each element gets back the CacheMode it had: its own value, or the one of its style.</summary>
        public static void GiveCopiesBack(List<Tuple<WeakReference<UIElement>, object>> taken)
        {
            foreach (var copy in taken)
            {
                if (!copy.Item1.TryGetTarget(out var element))
                {
                    continue;
                }

                try
                {
                    if (copy.Item2 == DependencyProperty.UnsetValue)
                    {
                        element.ClearValue(UIElement.CacheModeProperty);
                    }
                    else if (copy.Item2 is System.Windows.Data.BindingExpressionBase expression)
                    {
                        System.Windows.Data.BindingOperations.SetBinding(element, UIElement.CacheModeProperty, expression.ParentBindingBase);
                    }
                    else if (element.CacheMode == null)
                    {
                        // Unless something gave it another one meanwhile.
                        element.SetValue(UIElement.CacheModeProperty, copy.Item2);
                    }
                }
                catch (Exception e)
                {
                    logger.Error(e, $"Failed to give back the cached copy of {element.GetType().Name}.");
                }
            }

            taken.Clear();
        }

        /// <summary>Atrio draws with the graphics card again. It's called as the window shows, before it's drawn.</summary>
        public static void TakeCardBack()
        {
            if (!cardLetGo)
            {
                return;
            }

            var kept = keepingCard;
            cardLetGo = false;
            keepingCard = false;
            GiveCopiesBack(copiesTakenAway);
            foreach (var window in windowsWithoutCard.ToList())
            {
                if (!window.Key.IsDisposed && window.Key.CompositionTarget != null && window.Key.CompositionTarget.RenderMode != window.Value)
                {
                    window.Key.CompositionTarget.RenderMode = window.Value;
                }
            }

            windowsWithoutCard.Clear();
            AskForAFrame();

            // Drawn with the card again: from now on it counts where each window is.
            WatchAllScreens();
            logger.Info(kept ? "Atrio is seen again: the cached copies are back." : "Drawing with the graphics card again.");
        }

        private static List<HwndSource> OwnWindows()
        {
            // Only those of this thread: another one's would refuse to be touched from here.
            return PresentationSource.CurrentSources.OfType<HwndSource>().Where(a => a.CheckAccess() && !a.IsDisposed).ToList();
        }

        /// <summary>WPF sends the changes when it draws the next frame: this makes sure one is asked for, also minimized.</summary>
        private static void AskForAFrame()
        {
            foreach (var source in OwnWindows())
            {
                (source.RootVisual as UIElement)?.InvalidateVisual();
            }
        }

        /// <summary>Lets go now, and tells how much memory Atrio had in use before and after.</summary>
        public static Tuple<long, long> Lighten()
        {
            long before, privateBefore;
            using (var process = Process.GetCurrentProcess())
            {
                before = process.WorkingSet64;
                privateBefore = process.PrivateMemorySize64;
            }

            ImageSourceManager.Cache.Clear();
            WebImage.ForgetMemory();
            StoreActivity.ForgetMemory();
            var copies = FadeImage.ClearBlurredCopies();
            GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();

            // The pages Windows takes back stay in its standby list: if Atrio needs them, they come back quickly.
            using (var process = Process.GetCurrentProcess())
            {
                SetProcessWorkingSetSize(process.Handle, new IntPtr(-1), new IntPtr(-1));
            }

            long after, privateAfter;
            using (var process = Process.GetCurrentProcess())
            {
                after = process.WorkingSet64;
                privateAfter = process.PrivateMemorySize64;
            }

            logger.Info($"Let go of memory while a game is open: in use {before / 1048576} MB -> {after / 1048576} MB, " +
                $"own {privateBefore / 1048576} MB -> {privateAfter / 1048576} MB ({copies} blurred copies).");
            return Tuple.Create(before, after);
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimum, IntPtr maximum);
    }
}
