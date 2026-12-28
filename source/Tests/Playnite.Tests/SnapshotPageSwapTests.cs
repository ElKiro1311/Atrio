using NUnit.Framework;
using Playnite.Atrio;
using System;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Playnite.Tests
{
    [TestFixture]
    [Apartment(ApartmentState.STA)]
    public class SnapshotPageSwapTests
    {
        private PageKeeper keeper;
        private FrameworkElement real;
        private bool filled;
        private SnapshotPageSwap swap;

        [SetUp]
        public void SetUp()
        {
            keeper = new PageKeeper();
            filled = false;
            real = new ContentControl { Content = new Button() };
            PageKeeper.SetKeep(real, true);
            swap = new SnapshotPageSwap(keeper, page => keeper.Page = page, _ => filled);
        }

        [TearDown]
        public void TearDown()
        {
            swap.Dispose();
        }

        private static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        private static void PumpUntil(Func<bool> until)
        {
            var limit = DateTime.Now.AddSeconds(10);
            while (!until() && DateTime.Now < limit)
            {
                Pump();
                Thread.Sleep(5);
            }
        }

        private void Lay()
        {
            keeper.Measure(new Size(800, 600));
            keeper.Arrange(new Rect(0, 0, 800, 600));
            keeper.UpdateLayout();
        }

        [Test]
        public void TheFrontIsShownBeforeAnythingIsBuiltAndTheRealPageTakesItsPlaceWhenFullTest()
        {
            var front = new ContentControl();
            FrameworkElement shownWhenMounting = null;
            var swapped = (FrameworkElement)null;

            swap.Swapped += page => swapped = page;
            Assert.IsTrue(swap.Begin(front, () =>
            {
                shownWhenMounting = keeper.Page;
                keeper.Prepare(real);
                return real;
            }, action => action()));

            // The front is already on screen, and was on screen when the building behind began.
            Assert.AreSame(front, keeper.Page);
            Assert.AreSame(front, shownWhenMounting);
            Assert.IsTrue(keeper.IsPreparing(real));

            filled = true;
            PumpUntil(() => swapped != null);

            Assert.AreSame(real, swapped);
            Assert.AreSame(real, keeper.Page);
            Assert.IsFalse(ReferenceEquals(front, keeper.Page));
            Assert.IsFalse(keeper.IsPreparing(real));
            Assert.IsNull(front.Parent, "the front is let go of");
        }

        [Test]
        public void WhenThePageFailsTheFrontIsTakenAwayTest()
        {
            var front = new ContentControl();
            var failed = false;
            swap.Failed += () => failed = true;

            swap.Begin(front, () => throw new InvalidOperationException("no page"), action => action());
            Pump();

            Assert.IsTrue(failed);
            Assert.IsNull(swap.Front);
            Assert.IsNull(keeper.Page, "nothing is left showing the picture");
        }

        [Test]
        public void WhenWaitingIsPointlessTheRealPageIsShownAsItIsTest()
        {
            var front = new ContentControl();
            var giveUp = false;
            swap.GiveUp = () => giveUp;
            var swapped = (FrameworkElement)null;
            swap.Swapped += page => swapped = page;

            swap.Begin(front, () =>
            {
                keeper.Prepare(real);
                return real;
            }, action => action());
            Pump();
            Assert.AreSame(front, keeper.Page, "still empty, still the front");

            giveUp = true;
            swap.Tick();

            Assert.AreSame(real, swapped);
            Assert.AreSame(real, keeper.Page);
        }

        [Test]
        public void LeavingWhileTheFrontIsUpStowsWhatWasMountingTest()
        {
            var front = new ContentControl();
            var other = new ContentControl();
            swap.Begin(front, () =>
            {
                keeper.Prepare(real);
                return real;
            }, action => action());
            Assert.IsTrue(keeper.IsPreparing(real));

            keeper.Page = other;
            swap.Tick();

            Assert.IsNull(swap.Front);
            Assert.IsFalse(keeper.IsPreparing(real));
            Assert.IsTrue(PageKeeper.IsAway(real));
        }

        // What the program mounts behind the front: a page not mounted yet. The swap sees to the rest.
        private FrameworkElement Mount()
        {
            if (real.Parent == null)
            {
                keeper.Prepare(real);
            }

            return real;
        }

        [Test]
        public void APagePutAwayWhileItIsWaitedForGoesOnMountingTest()
        {
            var front = new ContentControl();
            swap.Begin(front, Mount, action => action());

            // What whoever was building it ahead of time does once its tab is the open one.
            keeper.Stow(real);
            swap.Tick();

            Assert.AreSame(front, keeper.Page, "still empty, still the front");
            Assert.IsTrue(keeper.IsPreparing(real), "hidden it would never fill");

            filled = true;
            swap.Tick();
            Assert.AreSame(real, keeper.Page);
            Assert.IsFalse(PageKeeper.IsAway(real));
        }

        [Test]
        public void ComingBackToAPageLeftHalfMountedMountsItAgainTest()
        {
            swap.Begin(new ContentControl(), Mount, action => action());
            keeper.Page = new ContentControl();
            swap.Tick();
            Assert.IsTrue(PageKeeper.IsAway(real));

            var front = new ContentControl();
            swap.Begin(front, Mount, action => action());

            Assert.AreSame(front, keeper.Page);
            Assert.IsTrue(keeper.IsPreparing(real));
            filled = true;
            swap.Tick();
            Assert.AreSame(real, keeper.Page);
        }

        [Test]
        public void APageLetGoOfWhileItIsWaitedForIsShownAsItIsTest()
        {
            var front = new ContentControl();
            var swapped = (FrameworkElement)null;
            swap.Swapped += page => swapped = page;
            swap.Begin(front, Mount, action => action());

            // Its data changed: it is not kept any more, and is taken off.
            PageKeeper.SetKeep(real, false);
            swap.Tick();

            Assert.AreSame(real, swapped);
            Assert.AreSame(real, keeper.Page);
        }

        // The whole of it as the program has it: a list that only gets its rows while it is laid out, built ahead of
        // time, and asked for before it has them.
        [Test]
        public void AskedForWhileItIsBuiltAheadItGetsItsRowsBehindTheFrontTest()
        {
            var time = new DateTime(2026, 12, 25, 12, 0, 0);
            var asked = false;
            bool Rows(FrameworkElement page) => ElementTreeHelper.FindVisualChildren<DataGridRow>(page).Any();
            var kept = new KeptPage(() => new ContentControl
            {
                Content = new DataGrid { ItemsSource = new[] { "one", "two" } }
            }, TimeSpan.FromMinutes(10), () => time);
            using (var preloader = new PagePreloader(kept, () => keeper, () => !asked, Rows, () => time))
            using (var waiting = new SnapshotPageSwap(keeper, page => keeper.Page = page, Rows, () => time))
            {
                preloader.Start();
                time = time.Add(PagePreloader.QuietInput);
                preloader.Tick(true);
                var page = kept.Get();
                Assert.IsTrue(keeper.IsPreparing(page));

                asked = true;
                var front = new ContentControl();
                waiting.Begin(front, () =>
                {
                    var current = kept.Get();
                    if (current.Parent == null)
                    {
                        keeper.Prepare(current);
                    }

                    return current;
                }, action => action());
                time = time.AddSeconds(0.5);
                preloader.Tick(true);
                waiting.Tick();
                Lay();
                waiting.Tick();

                Assert.IsTrue(Rows(page), "it got its rows");
                Assert.AreSame(page, keeper.Page);
            }
        }

        [Test]
        public void AFrontMarkedToShowAtOnceDoesNotFadeTest()
        {
            var animations = PageFade.Animates;
            PageFade.Animates = () => true;
            try
            {
                var front = new ContentControl { Content = new Image() };
                PageFade.ShowAtOnce(front);
                PageFade.Prepare(front);

                Assert.AreNotEqual(0, front.Opacity, "the picture is already drawn: no fade");
                Assert.IsFalse(PageFade.IsHeld(front));
            }
            finally
            {
                PageFade.Animates = animations;
            }
        }
    }
}
