using Playnite.SDK;
using System;
using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;

namespace Playnite.Atrio
{
    /// <summary>
    /// A maximized window sticks out of its screen at each side: Windows hides there the frame it would have (8 pixels
    /// at 100 %). With WindowChrome, which every window of Atrio has, all of the window is drawn, also those pixels. Next
    /// to another screen, WPF drew Atrio maximized once for each screen it touched and kept both on the graphics card
    /// (37 MB more at 3440x1440, measured). And when Atrio let go of the card while a game was open, Windows kept an
    /// image the size of the window on it until Atrio closed (18.5 MB each time, measured; see <see cref="LightWhilePlaying"/>).
    /// Here only the part of a maximized window that is seen is drawn (its client area becomes the work area of its
    /// screen), as Chromium and Windows Terminal do. The window still sticks out, but nothing is drawn there. The
    /// template moves back by the same pixels, so everything stays where it was, also with the themes that make room
    /// for the frame when the window is maximized (a Padding of 8).
    /// WindowChrome finds what is under the mouse counting from the corner of the window, not of the drawn part: while
    /// they differ, Atrio answers that itself, the same way. Without it, the last 8 pixels of the button that closes the
    /// window moved the window instead (measured).
    /// </summary>
    public static class MaximizedOnOneScreen
    {
        private const int WM_WINDOWPOSCHANGED = 0x0047;
        private const int WM_NCCALCSIZE = 0x0083;
        private const int WM_NCHITTEST = 0x0084;
        private const int HTNOWHERE = 0;
        private const int HTCLIENT = 1;
        private const int HTCAPTION = 2;

        /// <summary>WVR_REDRAW: all of the drawn part is drawn again. What WindowChrome answers too.</summary>
        private const int Redraw = 0x0300;

        /// <summary>SWP_FRAMECHANGED, without moving, sizing, reordering or activating anything.</summary>
        private const uint FrameChanged = 0x0020 | 0x0001 | 0x0002 | 0x0004 | 0x0200 | 0x0010;

        private static readonly ILogger logger = LogManager.GetLogger();

        // HwndSource keeps its hooks only weakly: the delegate is kept here. A window of another thread (an add-on's) is
        // asked on its own thread.
        private static readonly HwndSourceHook hook = Hook;
        private static readonly ConcurrentDictionary<IntPtr, Window> windows = new ConcurrentDictionary<IntPtr, Window>();
        private static bool failed;

        /// <summary>On the root of a template moved back: the margin it had before (a <see cref="SavedMargin"/>).</summary>
        private static readonly DependencyProperty MarginBeforeProperty = DependencyProperty.RegisterAttached(
            "MarginBefore", typeof(object), typeof(MaximizedOnOneScreen), new PropertyMetadata(null));

        /// <summary>
        /// The margin of a root before it was moved back: what it was, and the value set on the root itself, if there was
        /// one. WindowChrome sets it there (0), over the one of the template: that is what has to come back.
        /// </summary>
        private sealed class SavedMargin
        {
            public Thickness Value;
            public object Own;

            /// <summary>The margin Atrio set: if the root has another one, someone else set it since, and that one stays.</summary>
            public Thickness Set;
        }

        /// <summary>
        /// Watches the window from now on. It has to be called once WindowChrome hooked the window (it does it as
        /// SourceInitialized is raised): the hook added last is asked first, and WindowChrome answers these messages.
        /// </summary>
        public static void Attach(Window window)
        {
            try
            {
                // By its handle: a window made before it's shown (EnsureHandle) has no root visual yet.
                var handle = new WindowInteropHelper(window).Handle;
                var source = handle == IntPtr.Zero ? null : HwndSource.FromHwnd(handle);
                if (failed || source == null || source.IsDisposed || windows.ContainsKey(source.Handle))
                {
                    return;
                }

                var hwnd = source.Handle;
                windows[hwnd] = window;
                source.AddHook(hook);
                window.Closed += (_, __) => windows.TryRemove(hwnd, out var _);
                if (Applies(window) && ScreenGeometry.IsZoomed(hwnd))
                {
                    // Already maximized: Windows works out the drawn part again, now with the hook.
                    ScreenGeometry.SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, FrameChanged);
                }

                MoveTemplate(hwnd, window);
                MoveTemplateSoon(window);
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to keep a maximized window on its screen.");
            }
        }

        /// <summary>The window has a new template: its root is moved back too, if it has to be.</summary>
        public static void TemplateApplied(Window window)
        {
            try
            {
                var handle = new WindowInteropHelper(window).Handle;
                if (handle != IntPtr.Zero && windows.ContainsKey(handle) && HwndSource.FromHwnd(handle) is HwndSource source && !source.IsDisposed)
                {
                    MoveTemplate(handle, window);
                    MoveTemplateSoon(window);
                }
            }
            catch (Exception e)
            {
                logger.Error(e, "Failed to move the template of a maximized window.");
            }
        }

        /// <summary>
        /// Once more in a moment: WindowChrome fixes a new template up a bit later when its root isn't there yet (the
        /// window was made before it was shown, or it got another template), and it sets the margin of the root then.
        /// </summary>
        private static void MoveTemplateSoon(Window window)
        {
            window.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
            {
                try
                {
                    var handle = new WindowInteropHelper(window).Handle;
                    if (handle != IntPtr.Zero && windows.ContainsKey(handle))
                    {
                        MoveTemplate(handle, window);
                    }
                }
                catch (Exception e)
                {
                    logger.Error(e, "Failed to move the template of a maximized window.");
                }
            }));
        }

        /// <summary>
        /// Only for WindowChrome that draws all of the window, as Atrio's do. These stay as before: a window from right
        /// to left (it counts its pixels from the other side), one with the buttons of Windows on glass (Windows answers
        /// where they are) and a transparent one (drawn in another way).
        /// </summary>
        private static bool Applies(Window window)
        {
            return WindowChrome.GetWindowChrome(window) is WindowChrome chrome &&
                chrome.NonClientFrameEdges == NonClientFrameEdges.None &&
                !(chrome.UseAeroCaptionButtons && chrome.GlassFrameThickness != default(Thickness)) &&
                !window.AllowsTransparency &&
                window.FlowDirection == FlowDirection.LeftToRight;
        }

        private static IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg != WM_NCCALCSIZE && msg != WM_NCHITTEST && msg != WM_WINDOWPOSCHANGED)
            {
                return IntPtr.Zero;
            }

            try
            {
                if (!windows.TryGetValue(hwnd, out var window))
                {
                    return IntPtr.Zero;
                }

                switch (msg)
                {
                    case WM_NCCALCSIZE:
                        return failed ? IntPtr.Zero : CalcSize(hwnd, window, wParam, lParam, ref handled);
                    case WM_NCHITTEST:
                        return failed ? IntPtr.Zero : HitTest(hwnd, window, lParam, ref handled);
                    default:
                        // Also after a failure: once all of the window is drawn again, its template gets its margin back.
                        MoveTemplate(hwnd, window);
                        return IntPtr.Zero;
                }
            }
            catch (Exception e)
            {
                handled = false;
                if (!failed)
                {
                    // Once: this is asked each time the mouse moves. From then on WindowChrome does all, as before, and
                    // each window maximized now is drawn whole again (each on its own thread).
                    failed = true;
                    logger.Error(e, "Failed to keep a maximized window on its screen; it's drawn as before from now on.");
                    foreach (var open in windows)
                    {
                        var handle = open.Key;
                        open.Value.Dispatcher.BeginInvoke(new Action(() =>
                        {
                            if (ScreenGeometry.IsZoomed(handle))
                            {
                                ScreenGeometry.SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, FrameChanged);
                            }
                        }));
                    }
                }

                return IntPtr.Zero;
            }
        }

        /// <summary>Maximized, what is drawn is the part of the window on its screen that is seen.</summary>
        private static IntPtr CalcSize(IntPtr hwnd, Window window, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (!Applies(window) || !ScreenGeometry.IsZoomed(hwnd))
            {
                return IntPtr.Zero;
            }

            // With wParam or without it, the first thing in lParam is the window as it's going to be.
            var proposed = (ScreenGeometry.NativeRect)Marshal.PtrToStructure(lParam, typeof(ScreenGeometry.NativeRect));
            var asked = proposed.ToRect();
            if (!ScreenGeometry.ScreenOf(asked, out var screen, out var work))
            {
                return IntPtr.Zero;
            }

            // What WindowChrome leaves seen of a maximized window (its region): the work area of its screen.
            var drawn = ScreenGeometry.DrawnPart(asked, screen, work);
            if (drawn == null)
            {
                return IntPtr.Zero;
            }

            Marshal.StructureToPtr(ScreenGeometry.NativeRect.From(drawn.Value), lParam, false);
            handled = true;
            return wParam != IntPtr.Zero ? new IntPtr(Redraw) : IntPtr.Zero;
        }

        /// <summary>
        /// What is under the mouse, as WindowChrome tells Windows, but counting from the drawn part: a button of the bar
        /// (IsHitTestVisibleInChrome) is the window, a grip resizes, the caption moves the window, the rest is the window.
        /// </summary>
        private static IntPtr HitTest(IntPtr hwnd, Window window, IntPtr lParam, ref bool handled)
        {
            if (!Applies(window) || !ScreenGeometry.IsZoomed(hwnd) || !(HwndSource.FromHwnd(hwnd)?.CompositionTarget is HwndTarget target))
            {
                return IntPtr.Zero;
            }

            var outer = ScreenGeometry.WindowOnScreen(hwnd);
            var inner = ScreenGeometry.ClientOnScreen(hwnd);
            if (outer == null || inner == null || (inner.Value.Left == outer.Value.Left && inner.Value.Top == outer.Value.Top))
            {
                // All of the window is drawn: WindowChrome counts right.
                return IntPtr.Zero;
            }

            var x = (short)(lParam.ToInt64() & 0xFFFF);
            var y = (short)((lParam.ToInt64() >> 16) & 0xFFFF);
            var fromDevice = target.TransformFromDevice;
            handled = true;
            var element = window.InputHitTest(fromDevice.Transform(new Point(x - inner.Value.Left, y - inner.Value.Top)));
            if (element != null)
            {
                if (WindowChrome.GetIsHitTestVisibleInChrome(element))
                {
                    return new IntPtr(HTCLIENT);
                }

                var direction = WindowChrome.GetResizeGripDirection(element);
                if (direction != ResizeGripDirection.None)
                {
                    return new IntPtr(FromGrip(direction));
                }
            }

            // The caption, as WindowChrome counts it: from the top of the window, its resize border and the caption.
            var fromTop = fromDevice.Transform(new Point(0, y - outer.Value.Top)).Y;
            var chrome = WindowChrome.GetWindowChrome(window);
            return new IntPtr(fromTop < chrome.ResizeBorderThickness.Top + chrome.CaptionHeight ? HTCAPTION : HTCLIENT);
        }

        /// <summary>The answer of WindowChrome for each grip, from left to right.</summary>
        private static int FromGrip(ResizeGripDirection direction)
        {
            switch (direction)
            {
                case ResizeGripDirection.Left: return 10;
                case ResizeGripDirection.Right: return 11;
                case ResizeGripDirection.Top: return 12;
                case ResizeGripDirection.TopLeft: return 13;
                case ResizeGripDirection.TopRight: return 14;
                case ResizeGripDirection.Bottom: return 15;
                case ResizeGripDirection.BottomLeft: return 16;
                case ResizeGripDirection.BottomRight: return 17;
                default: return HTNOWHERE;
            }
        }

        /// <summary>
        /// The root of the template goes back by what the drawn part moved in, so it's where it was on the screen:
        /// with the window maximized it starts 8 pixels before the drawn part, as it started at the corner of the window.
        /// </summary>
        private static void MoveTemplate(IntPtr hwnd, Window window)
        {
            if (ScreenGeometry.IsIconic(hwnd))
            {
                // Minimized it stays as it was: it comes back the same way, without laying out everything twice.
                return;
            }

            var offsets = new Thickness();
            if (Applies(window) && ScreenGeometry.IsZoomed(hwnd) && HwndSource.FromHwnd(hwnd)?.CompositionTarget is HwndTarget target)
            {
                var outer = ScreenGeometry.WindowOnScreen(hwnd);
                var inner = ScreenGeometry.ClientOnScreen(hwnd);
                if (outer != null && inner != null)
                {
                    var scale = target.TransformFromDevice;
                    offsets = new Thickness(
                        (inner.Value.Left - outer.Value.Left) * scale.M11,
                        (inner.Value.Top - outer.Value.Top) * scale.M22,
                        (outer.Value.Right - inner.Value.Right) * scale.M11,
                        (outer.Value.Bottom - inner.Value.Bottom) * scale.M22);
                }
            }

            var root = VisualTreeHelper.GetChildrenCount(window) > 0 ? VisualTreeHelper.GetChild(window, 0) as FrameworkElement : null;
            if (root == null)
            {
                return;
            }

            var before = root.GetValue(MarginBeforeProperty) as SavedMargin;
            if (before != null && !(root.ReadLocalValue(FrameworkElement.MarginProperty) is Thickness current && current == before.Set))
            {
                // Someone else set the margin since Atrio moved the root (WindowChrome fixing the template up later):
                // that one is the margin from now on.
                before = null;
                root.ClearValue(MarginBeforeProperty);
            }

            if (offsets == new Thickness())
            {
                if (before != null)
                {
                    // Back as it was: the value set on the root (WindowChrome's), or the one of its template.
                    root.ClearValue(MarginBeforeProperty);
                    if (before.Own == DependencyProperty.UnsetValue)
                    {
                        root.ClearValue(FrameworkElement.MarginProperty);
                    }
                    else
                    {
                        root.Margin = before.Own is Thickness own ? own : before.Value;
                    }
                }

                return;
            }

            if (before == null)
            {
                before = new SavedMargin { Value = root.Margin, Own = root.ReadLocalValue(FrameworkElement.MarginProperty) };
                root.SetValue(MarginBeforeProperty, before);
            }

            var margin = new Thickness(
                before.Value.Left - offsets.Left,
                before.Value.Top - offsets.Top,
                before.Value.Right - offsets.Right,
                before.Value.Bottom - offsets.Bottom);
            before.Set = margin;
            if (root.Margin != margin)
            {
                root.Margin = margin;
            }
        }
    }
}
