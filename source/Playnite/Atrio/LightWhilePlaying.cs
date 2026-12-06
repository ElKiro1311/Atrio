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
    /// </summary>
    public static class LightWhilePlaying
    {
        /// <summary>Atrio waits a bit, so a quick look at the game and back changes nothing.</summary>
        public static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);

        /// <summary>While the game goes on, it lets go again from time to time: some pages keep loading in the background.</summary>
        public static readonly TimeSpan Again = TimeSpan.FromMinutes(10);

        /// <summary>Windows takes the memory back once WPF draws again without the card: a moment after asking.</summary>
        public static readonly TimeSpan CardSettles = TimeSpan.FromSeconds(3);

        private static readonly ILogger logger = LogManager.GetLogger();
        private static DispatcherTimer timer;
        private static Func<bool> isEnabled;
        private static Func<bool> isGameOpen;
        private static DateTime? hiddenSince;
        private static DateTime? lastLight;
        private static Window watchedWindow;
        private static bool cardLetGo;
        private static bool lettingGoOfCard;
        private static readonly Dictionary<HwndSource, RenderMode> windowsWithoutCard = new Dictionary<HwndSource, RenderMode>();
        private static readonly List<Tuple<WeakReference<UIElement>, object>> copiesTakenAway = new List<Tuple<WeakReference<UIElement>, object>>();

        /// <summary>Atrio draws without the graphics card now, because a game is open and its window isn't seen.</summary>
        public static bool IsCardLetGo => cardLetGo;

        public static void Attach(Dispatcher dispatcher, Func<bool> enabled, Func<bool> gameOpen)
        {
            if (timer != null || dispatcher == null)
            {
                return;
            }

            isEnabled = enabled;
            isGameOpen = gameOpen;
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

        private static void Check(DateTime now)
        {
            try
            {
                var window = Application.Current?.MainWindow;
                Watch(window);
                var hidden = IsWindowHidden(window);
                if (!hidden)
                {
                    // The window tells when it's shown again; this is in case something showed it in another way.
                    TakeCardBack();
                }
                else if (cardLetGo)
                {
                    // A window opened while the game goes on (a notice, a dialog) draws without the card too.
                    SwitchWindowsToSoftware();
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
                    TakeCardBack();
                }
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to draw with the graphics card again.");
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

                var windows = windowsWithoutCard.Count;
                var copies = copiesTakenAway.Count;
                await Task.Delay(CardSettles);
                var after = await Task.Run(() => VideoMemory.Read());
                logger.Info($"Let go of the graphics card while a game is open: {Describe(before)} -> {Describe(after)} " +
                    $"(windows drawn without it: {windows}; cached copies dropped: {copies}).");
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to let go of the graphics card while a game is open.");
            }
            finally
            {
                lettingGoOfCard = false;
            }
        }

        private static string Describe(VideoMemory.Usage usage)
        {
            return usage == null ? "unknown" : $"{usage.Dedicated / 1048576} MB";
        }

        /// <summary>
        /// From now on Atrio draws without the graphics card, until its window is seen again. False when it already did,
        /// or when the person draws without the card anyway (the setting, or --forcesoftwarerender): there's nothing to give.
        /// </summary>
        public static bool LetGoOfCardNow()
        {
            if (cardLetGo || RenderOptions.ProcessRenderMode == RenderMode.SoftwareOnly)
            {
                return false;
            }

            cardLetGo = true;
            SwitchWindowsToSoftware();
            return true;
        }

        /// <summary>
        /// Every window of Atrio draws without the card, and the copies that elements keep of themselves on the card are
        /// taken away: WPF closes its device once nothing uses it, and that frees everything it held. It has to be each
        /// window: the way of drawing of the whole process (ProcessRenderMode) changed afterwards doesn't reach the
        /// windows already open (measured: 258 MB before and after). What each window and element had is kept to give
        /// it back. Also for the windows opened since, while the game goes on.
        /// </summary>
        private static void SwitchWindowsToSoftware()
        {
            var changed = false;
            foreach (var source in OwnWindows())
            {
                var target = source.CompositionTarget;
                if (target == null || windowsWithoutCard.ContainsKey(source))
                {
                    continue;
                }

                windowsWithoutCard[source] = target.RenderMode;
                if (target.RenderMode != RenderMode.SoftwareOnly)
                {
                    target.RenderMode = RenderMode.SoftwareOnly;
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

            cardLetGo = false;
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
            logger.Info("Drawing with the graphics card again.");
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
