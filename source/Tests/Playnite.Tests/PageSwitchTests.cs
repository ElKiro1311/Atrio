using NUnit.Framework;
using Playnite.Atrio;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;

namespace Playnite.Tests
{
    // What is seen when one page takes the place of another: PageKeeper and PageFade together, as the program uses them.
    [TestFixture]
    [Apartment(ApartmentState.STA)]
    public class PageSwitchTests
    {
        // A page that may take a while to be placed the first time.
        private sealed class Page : FrameworkElement
        {
            private int milliseconds;
            public int Leavings;
            public int Returns;

            public Page(bool keep = true, int milliseconds = 0)
            {
                this.milliseconds = milliseconds;
                PageKeeper.SetKeep(this, keep);
                AddHandler(PageKeeper.LeavingEvent, new RoutedEventHandler((_, __) => Leavings++));
                AddHandler(PageKeeper.ReturnedEvent, new RoutedEventHandler((_, __) => Returns++));
            }

            protected override Size MeasureOverride(Size availableSize)
            {
                Thread.Sleep(milliseconds);
                milliseconds = 0;
                return new Size(100, 100);
            }
        }

        private Func<bool> animations;

        [SetUp]
        public void SetUp()
        {
            animations = PageFade.Animates;
            PageFade.Animates = () => true;
        }

        [TearDown]
        public void TearDown()
        {
            PageFade.Animates = animations;
        }

        // The keeper laid out without any window, with a first page on it.
        private static PageKeeper Keeper(Page first)
        {
            var keeper = new PageKeeper { Page = first };
            keeper.Measure(new Size(800, 600));
            keeper.Arrange(new Rect(0, 0, 800, 600));
            keeper.UpdateLayout();
            return keeper;
        }

        // What the program does on a click, once the tab is marked.
        private static void Switch(PageKeeper keeper, FrameworkElement page)
        {
            PageFade.Prepare(page);
            keeper.Page = page;
            PageFade.Play(page);
        }

        private static IEnumerable<Border> OnScreen(PageKeeper keeper)
        {
            return keeper.Children.Cast<Border>().Where(a => a.Visibility == Visibility.Visible);
        }

        // How much of a whole page is in sight: 0 is an empty frame.
        private static double InSight(PageKeeper keeper)
        {
            return 1 - OnScreen(keeper).Aggregate(1d, (rest, slot) => rest * (1 - slot.Opacity * slot.Child.Opacity));
        }

        private static bool Settled(PageKeeper keeper, FrameworkElement page)
        {
            var slots = OnScreen(keeper).ToList();
            return slots.Count == 1 && slots[0].Child == page && page.Opacity == 1 && !page.HasAnimatedProperties;
        }

        private static bool PumpUntil(Func<bool> done)
        {
            var frame = new DispatcherFrame();
            var until = DateTime.Now.AddSeconds(10);
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(5), DispatcherPriority.Background,
                (_, __) => frame.Continue = !done() && DateTime.Now < until, Dispatcher.CurrentDispatcher);
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
            return done();
        }

        // What is in sight in every frame, from the switch until only the new page is left.
        private static List<double> Frames(PageKeeper keeper, FrameworkElement page)
        {
            var frames = new List<double>();
            EventHandler onFrame = (_, __) => frames.Add(InSight(keeper));
            CompositionTarget.Rendering += onFrame;
            try
            {
                Switch(keeper, page);
                frames.Add(InSight(keeper));
                Assert.IsTrue(PumpUntil(() => Settled(keeper, page)), "the change has to end with only the new page");
                frames.Add(InSight(keeper));
            }
            finally
            {
                CompositionTarget.Rendering -= onFrame;
            }

            return frames;
        }

        [Test]
        public void NoFrameIsLeftWithoutAPageTest()
        {
            var first = new Page();
            var slow = new Page(milliseconds: 300);
            var keeper = Keeper(first);

            // A first visit to a page slow to build, the way back and the return.
            foreach (var page in new[] { slow, first, slow })
            {
                var frames = Frames(keeper, page);
                Assert.Greater(frames.Min(), 0.7, "seen in each frame: " + string.Join(" ", frames.Select(a => a.ToString("0.00"))));
            }
        }

        [Test]
        public void ThePageLeftStaysUntilTheNewOneCoversItTest()
        {
            var first = new Page();
            var second = new Page();
            var keeper = Keeper(first);

            Switch(keeper, second);

            var left = (Border)first.Parent;
            Assert.AreEqual(Visibility.Visible, left.Visibility);
            Assert.IsFalse(left.IsHitTestVisible, "it can't be clicked anymore");
            Assert.AreEqual(0, first.Leavings);
            Assert.Greater(Panel.GetZIndex((Border)second.Parent), Panel.GetZIndex(left), "the new one goes on top");
            Assert.IsTrue(PumpUntil(() => Settled(keeper, second)));
            Assert.AreEqual(Visibility.Collapsed, left.Visibility);
            Assert.IsTrue(left.IsHitTestVisible);
            Assert.AreEqual(1, left.Opacity);
            Assert.IsFalse(left.HasAnimatedProperties);
            Assert.IsTrue(PageKeeper.IsAway(first));
            Assert.AreEqual(1, first.Leavings);
        }

        [Test]
        public void AChangeInTheMiddleOfAnotherKeepsOnePageInSightTest()
        {
            var first = new Page();
            var second = new Page();
            var third = new Page();
            var keeper = Keeper(first);
            Switch(keeper, second);
            Assert.IsTrue(PumpUntil(() => second.HasAnimatedProperties), "the second one is coming in");

            Switch(keeper, third);

            Assert.AreEqual(1, InSight(keeper), "the second one, whole, while the third one isn't ready");
            Assert.AreEqual(2, OnScreen(keeper).Count());
            Assert.IsTrue(PumpUntil(() => Settled(keeper, third)));
            Assert.AreEqual(1, first.Leavings);
            Assert.AreEqual(1, second.Leavings);
        }

        [Test]
        public void APageAskedForBeforeSeeingItDoesNotTakeThePlaceOfTheOneOnScreenTest()
        {
            var first = new Page();
            var second = new Page();
            var third = new Page();
            var keeper = Keeper(first);

            // Not even laid out yet.
            Switch(keeper, second);
            Switch(keeper, third);

            Assert.AreEqual(1, InSight(keeper));
            CollectionAssert.AreEquivalent(new[] { first, third }, OnScreen(keeper).Select(a => a.Child));
            Assert.IsTrue(PumpUntil(() => Settled(keeper, third)));
            Assert.AreEqual(Visibility.Collapsed, ((Border)first.Parent).Visibility);
            Assert.AreEqual(Visibility.Collapsed, ((Border)second.Parent).Visibility);
            Assert.AreEqual(1, second.Opacity, "it's left whole for its next time");
        }

        [Test]
        public void GoingBackBeforeSeeingTheNewPageLeavesThingsAsTheyWereTest()
        {
            var first = new Page();
            var second = new Page();
            var keeper = Keeper(first);

            Switch(keeper, second);
            Switch(keeper, first);

            Assert.IsTrue(Settled(keeper, first), "at once");
            Assert.AreEqual(0, first.Leavings);
            Assert.AreEqual(0, first.Returns);
            Assert.IsTrue(((Border)first.Parent).IsHitTestVisible);
            var later = DateTime.Now.AddMilliseconds(400);
            Assert.IsTrue(PumpUntil(() => DateTime.Now > later));
            Assert.IsTrue(Settled(keeper, first), "nothing that was on its way changes it");
        }

        [Test]
        public void GoingBackInTheMiddleOfTheFadeEndsOnThePageAskedForTest()
        {
            var first = new Page();
            var second = new Page();
            var keeper = Keeper(first);
            Switch(keeper, second);
            Assert.IsTrue(PumpUntil(() => second.HasAnimatedProperties));

            var frames = Frames(keeper, first);

            Assert.Greater(frames.Min(), 0.7);
            Assert.AreEqual(1, first.Returns);
            Assert.AreEqual(1, second.Leavings);
        }

        // The page of the browser isn't kept: it is a window of its own, which would stay on top of the new one.
        [Test]
        public void AfterAPageThatIsNotKeptTheNewOneShowsAtOnceTest()
        {
            var browser = new Page(keep: false);
            var second = new Page();
            var keeper = Keeper(browser);

            Switch(keeper, second);

            Assert.IsNull(browser.Parent);
            Assert.IsTrue(Settled(keeper, second));
        }

        [Test]
        public void WithoutAnimationsInWindowsThePageChangesAtOnceTest()
        {
            PageFade.Animates = () => false;
            var first = new Page();
            var second = new Page();
            var keeper = Keeper(first);

            Switch(keeper, second);

            Assert.IsTrue(Settled(keeper, second));
            Assert.AreEqual(Transform.Identity, second.RenderTransform);
            Assert.AreEqual(Visibility.Collapsed, ((Border)first.Parent).Visibility);
        }
    }
}
