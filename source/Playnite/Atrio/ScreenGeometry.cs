using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;

namespace Playnite.Atrio
{
    /// <summary>Where windows and screens are, in pixels of the screen (not in the units of WPF).</summary>
    public static class ScreenGeometry
    {
        /// <summary>How many of the screens the drawn part of a window is on. Touching one only at the edge doesn't count.</summary>
        public static int ScreensUnder(Rect drawn, IEnumerable<Rect> screens)
        {
            var count = 0;
            foreach (var screen in screens)
            {
                if (Overlaps(drawn, screen))
                {
                    count++;
                }
            }

            return count;
        }

        /// <summary>
        /// The part of a maximized window to draw: where it meets the part of its screen that is seen (its work area,
        /// which is all of the screen with the taskbar hidden). Null when the window doesn't stick out of its screen:
        /// then all of it is drawn, as always.
        /// </summary>
        public static Rect? DrawnPart(Rect window, Rect screen, Rect seen)
        {
            if (window.Left >= screen.Left && window.Top >= screen.Top && window.Right <= screen.Right && window.Bottom <= screen.Bottom)
            {
                return null;
            }

            if (!Overlaps(window, seen))
            {
                return null;
            }

            return Rect.Intersect(window, seen);
        }

        private static bool Overlaps(Rect a, Rect b)
        {
            var common = Rect.Intersect(a, b);
            return !common.IsEmpty && common.Width > 0 && common.Height > 0;
        }

        /// <summary>The part of the window that is drawn (its client area), on the screen. Null if Windows can't tell.</summary>
        public static Rect? ClientOnScreen(IntPtr hwnd)
        {
            if (!GetClientRect(hwnd, out var client))
            {
                return null;
            }

            // Both corners at once: a window laid out from right to left (Arabic, Hebrew, Persian) counts its client area
            // from the right, and with two points Windows takes them as a rectangle and gives them back left to right.
            MapWindowPoints(hwnd, IntPtr.Zero, ref client, 2);
            return Between(client.Left, client.Top, client.Right, client.Bottom);
        }

        /// <summary>The rectangle between two corners, whichever way round they come.</summary>
        public static Rect Between(double x1, double y1, double x2, double y2)
        {
            return new Rect(new Point(x1, y1), new Point(x2, y2));
        }

        /// <summary>All of the window, also what sticks out of its screen. Null if Windows can't tell.</summary>
        public static Rect? WindowOnScreen(IntPtr hwnd)
        {
            return GetWindowRect(hwnd, out var rect) ? rect.ToRect() : (Rect?)null;
        }

        /// <summary>The screens there are now.</summary>
        public static List<Rect> Screens()
        {
            var screens = new List<Rect>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, (IntPtr monitor, IntPtr hdc, ref NativeRect rect, IntPtr data) =>
            {
                screens.Add(rect.ToRect());
                return true;
            }, IntPtr.Zero);
            return screens;
        }

        /// <summary>The screen nearest to this part of the screen: all of it, and its work area (without the taskbar).</summary>
        internal static bool ScreenOf(Rect near, out Rect screen, out Rect work)
        {
            screen = Rect.Empty;
            work = Rect.Empty;
            var rect = NativeRect.From(near);
            var monitor = MonitorFromRect(ref rect, MonitorDefaultToNearest);
            var info = new MonitorInfo { Size = Marshal.SizeOf(typeof(MonitorInfo)) };
            if (monitor == IntPtr.Zero || !GetMonitorInfo(monitor, ref info))
            {
                return false;
            }

            screen = info.Monitor.ToRect();
            work = info.Work.ToRect();
            return true;
        }

        [StructLayout(LayoutKind.Sequential)]
        internal struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;

            public Rect ToRect()
            {
                return new Rect(Left, Top, Right - Left, Bottom - Top);
            }

            public static NativeRect From(Rect rect)
            {
                return new NativeRect
                {
                    Left = (int)Math.Round(rect.Left),
                    Top = (int)Math.Round(rect.Top),
                    Right = (int)Math.Round(rect.Right),
                    Bottom = (int)Math.Round(rect.Bottom)
                };
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            public int Size;
            public NativeRect Monitor;
            public NativeRect Work;
            public int Flags;
        }

        private const int MonitorDefaultToNearest = 2;

        private delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, ref NativeRect rect, IntPtr data);

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hwnd, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern int MapWindowPoints(IntPtr from, IntPtr to, ref NativeRect points, int count);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromRect(ref NativeRect rect, int flags);

        [DllImport("user32.dll")]
        private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

        [DllImport("user32.dll")]
        internal static extern bool IsZoomed(IntPtr hwnd);

        [DllImport("user32.dll")]
        internal static extern bool IsIconic(IntPtr hwnd);

        [DllImport("user32.dll")]
        internal static extern bool IsWindowVisible(IntPtr hwnd);

        [DllImport("user32.dll")]
        internal static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
    }
}
