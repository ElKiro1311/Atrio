using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Media;
using System.Windows.Threading;

namespace Playnite.Atrio
{
    /// <summary>
    /// WPF waits for its next frame with timers of Windows, which go every 15.6 ms: on a screen of 144 or 240 Hz what moves
    /// stays at some 64 frames a second. While something moves, this follows the real pace of the screen and wakes WPF up on
    /// time. With nothing moving its thread sleeps and it costs nothing.
    /// </summary>
    public sealed class FramePacer
    {
        [ThreadStatic]
        private static FramePacer current;

        private readonly Dispatcher dispatcher;
        private readonly List<Func<double, bool>> movements = new List<Func<double, bool>>();
        private readonly AutoResetEvent wake = new AutoResetEvent(false);
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private long activeUntil;
        private int pending;
        private double lastTick;
        private bool started;

        [DllImport("dwmapi.dll")]
        private static extern int DwmFlush();

        /// <summary>One for each thread with windows.</summary>
        public static FramePacer Current => current ?? (current = new FramePacer(Dispatcher.CurrentDispatcher));

        private FramePacer(Dispatcher dispatcher)
        {
            this.dispatcher = dispatcher;
        }

        /// <summary>Keeps the pace of the screen for this long: for the animations of WPF, that move by themselves.</summary>
        public void KeepFor(TimeSpan time)
        {
            var until = clock.ElapsedMilliseconds + (long)time.TotalMilliseconds;
            if (until > Interlocked.Read(ref activeUntil))
            {
                Interlocked.Exchange(ref activeUntil, until);
            }

            Start();
        }

        /// <summary>Calls the movement once per frame with the seconds since the last one, until it returns false.</summary>
        public void Add(Func<double, bool> movement)
        {
            if (!movements.Contains(movement))
            {
                if (movements.Count == 0)
                {
                    lastTick = clock.Elapsed.TotalSeconds;
                }

                movements.Add(movement);
            }

            // Also when it was already there: its window may have gone past while the interface
            // was busy (or a tick stopped asking for frames), and only this wakes the pacer again.
            KeepFor(TimeSpan.FromMilliseconds(200));
        }

        private void Start()
        {
            if (!started)
            {
                started = true;
                new Thread(Follow) { IsBackground = true, Name = "Atrio frame pacer", Priority = ThreadPriority.AboveNormal }.Start();
            }

            wake.Set();
        }

        private void Follow()
        {
            while (!dispatcher.HasShutdownStarted)
            {
                if (clock.ElapsedMilliseconds >= Interlocked.Read(ref activeUntil))
                {
                    wake.WaitOne();
                    continue;
                }

                var before = clock.Elapsed.TotalMilliseconds;
                if (DwmFlush() != 0 || clock.Elapsed.TotalMilliseconds - before < 0.5)
                {
                    // Without composition, or with the screen off, it comes back at once.
                    Thread.Sleep(2);
                }

                // One at a time: if the interface is busy the frames are skipped, not piled up.
                if (Interlocked.Exchange(ref pending, 1) == 0)
                {
                    dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(Tick));
                }
            }
        }

        private void Tick()
        {
            Interlocked.Exchange(ref pending, 0);
            var now = clock.Elapsed.TotalSeconds;
            var elapsed = Math.Min(now - lastTick, 0.05);
            lastTick = now;
            foreach (var movement in movements.ToList())
            {
                if (!movement(elapsed))
                {
                    movements.Remove(movement);
                }
            }

            if (movements.Count > 0)
            {
                KeepFor(TimeSpan.FromMilliseconds(200));
            }

            // Asking for this event is the public way of asking WPF for a frame right now instead of when its timer goes.
            // What was moved here has already asked for it.
            if (movements.Count == 0)
            {
                CompositionTarget.Rendering += OnRendering;
                CompositionTarget.Rendering -= OnRendering;
            }
        }

        private static void OnRendering(object sender, EventArgs e)
        {
        }
    }
}
