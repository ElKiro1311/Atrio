using NUnit.Framework;
using Playnite.Atrio;
using System;
using System.Threading;
using System.Windows.Threading;

namespace Playnite.Tests
{
    [TestFixture]
    [Apartment(ApartmentState.STA)]
    public class FramePacerTests
    {
        private static bool PumpUntil(Func<bool> done, int timeoutMilliseconds = 10000)
        {
            var frame = new DispatcherFrame();
            var until = DateTime.Now.AddMilliseconds(timeoutMilliseconds);
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(5), DispatcherPriority.Background,
                (_, __) => frame.Continue = !done() && DateTime.Now < until, Dispatcher.CurrentDispatcher);
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
            return done();
        }

        private static void PumpFor(int milliseconds)
        {
            var frame = new DispatcherFrame();
            var until = DateTime.Now.AddMilliseconds(milliseconds);
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(5), DispatcherPriority.Background,
                (_, __) => frame.Continue = DateTime.Now < until, Dispatcher.CurrentDispatcher);
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
        }

        // Pumps until the count stops growing (or the deadline passes) and returns it.
        private static int PumpUntilQuiet(Func<int> count)
        {
            var until = DateTime.Now.AddSeconds(10);
            var before = count();
            while (count() == before && DateTime.Now < until)
            {
                before = count();
                PumpFor(300);
            }

            return count();
        }

        [Test]
        public void AMovementIsCalledUntilItEndsAndThenItStopsTest()
        {
            var calls = 0;
            Func<double, bool> movement = _ =>
            {
                calls++;
                return calls < 5;
            };

            FramePacer.Current.Add(movement);

            Assert.IsTrue(PumpUntil(() => calls >= 5), "the movement is called until it ends");
            PumpFor(500);
            Assert.AreEqual(5, calls, "a finished movement is not called again");
        }

        // A tick whose movement throws asks for no new frame (in the app that is the crash
        // window; the test swallows it to look at what is left). Once the pacer's own
        // window has gone past, nothing calls the movement again, and adding it again
        // has to wake the pacer: that is what a wheel notch does to a glide in flight.
        [Test]
        public void AddingAMovementAgainWakesThePacerTest()
        {
            var calls = 0;
            var throwing = true;
            Func<double, bool> movement = _ =>
            {
                calls++;
                if (throwing)
                {
                    throw new InvalidOperationException("boom");
                }

                return false;
            };

            DispatcherUnhandledExceptionEventHandler onError = (_, e) => e.Handled = true;
            Dispatcher.CurrentDispatcher.UnhandledException += onError;
            try
            {
                var pacer = FramePacer.Current;
                pacer.Add(movement);
                Assert.IsTrue(PumpUntil(() => calls > 0), "the movement is called");

                var settled = PumpUntilQuiet(() => calls);

                pacer.Add(movement);
                Assert.IsTrue(PumpUntil(() => calls > settled, 5000),
                    "adding the movement again calls it again");
            }
            finally
            {
                throwing = false;
                FramePacer.Current.Add(movement);
                PumpFor(600);
                Dispatcher.CurrentDispatcher.UnhandledException -= onError;
            }
        }

        [Test]
        public void TheGlideReachesItsTargetTest()
        {
            var content = new System.Windows.Controls.StackPanel { Height = 3000 };
            var scroller = new System.Windows.Controls.ScrollViewer
            {
                Content = content,
                VerticalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Visible,
                HorizontalScrollBarVisibility = System.Windows.Controls.ScrollBarVisibility.Disabled,
                Width = 400,
                Height = 300
            };
            var host = new System.Windows.Controls.ContentControl { Content = scroller };
            host.Measure(new System.Windows.Size(400, 300));
            host.Arrange(new System.Windows.Rect(0, 0, 400, 300));
            host.UpdateLayout();

            var data = new Playnite.Behaviors.ScrollAnimationData(scroller, scroller);
            data.BeginAnimation(600, TimeSpan.FromMilliseconds(250));

            Assert.IsTrue(PumpUntil(() => !data.IsAnimating), "the glide ends");
            Assert.AreEqual(600, scroller.VerticalOffset, 1.0, "the glide lands on its target");
        }
    }
}
