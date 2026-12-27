using NUnit.Framework;
using Playnite.Atrio;
using System;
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
