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
    [TestFixture]
    [Apartment(ApartmentState.STA)]
    public class PageFadeTests
    {
        // A page that takes a while to be placed, and notes how it looked while that happened.
        private sealed class SlowPage : FrameworkElement
        {
            private readonly int milliseconds;
            public int Measures;
            public bool SeenWhilePlacing;

            public SlowPage(int milliseconds = 0)
            {
                this.milliseconds = milliseconds;
            }

            protected override Size MeasureOverride(Size availableSize)
            {
                SeenWhilePlacing |= Opacity > 0 || HasAnimatedProperties;
                if (Measures++ == 0)
                {
                    Thread.Sleep(milliseconds);
                }

                return new Size(100, 100);
            }
        }

        private Func<bool> animations;

        // Also on a Windows with its animations off.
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

        // The content control of the window, laid out without any window.
        private static ContentControl Host()
        {
            var host = new ContentControl();
            host.Measure(new Size(800, 600));
            host.Arrange(new Rect(0, 0, 800, 600));
            host.UpdateLayout();
            return host;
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

        private static bool Settled(UIElement page)
        {
            return !page.HasAnimatedProperties && page.RenderTransform == Transform.Identity;
        }

        private static void Show(ContentControl host, FrameworkElement page)
        {
            PageFade.Prepare(page);
            host.Content = page;
            PageFade.Play(page);
        }

        /// <summary>The opacity of the page in every frame in which it is being faded.</summary>
        private static List<double> FadeFrames(ContentControl host, FrameworkElement page)
        {
            var frames = new List<double>();
            EventHandler onFrame = (_, __) =>
            {
                if (page.HasAnimatedProperties)
                {
                    frames.Add(page.Opacity);
                }
            };

            CompositionTarget.Rendering += onFrame;
            try
            {
                Show(host, page);
                Assert.IsTrue(PumpUntil(() => frames.Count > 0 && Settled(page)), "the fade has to run and end");
            }
            finally
            {
                CompositionTarget.Rendering -= onFrame;
            }

            return frames;
        }

        [Test]
        public void ThePageIsInvisibleFromBeforeItIsPutOnScreenTest()
        {
            var page = new SlowPage();

            PageFade.Prepare(page);

            Assert.AreEqual(0, page.Opacity);
        }

        [Test]
        public void TheFadeStartsFromTransparentOnceASlowPageIsPlacedTest()
        {
            var page = new SlowPage(500);

            var frames = FadeFrames(Host(), page);

            Assert.IsFalse(page.SeenWhilePlacing, "neither visible nor fading while it is being placed");
            // Half a second of placing is more than the whole fade: had it started before, it would be over by now.
            Assert.Less(frames[0], 0.2, "the first frame of the fade is still almost transparent");
        }

        [Test]
        public void WhenTheFadeEndsThePageIsLeftAsItWasTest()
        {
            var page = new SlowPage { Opacity = 0.7 };

            FadeFrames(Host(), page);

            Assert.AreEqual(0.7, page.Opacity, 0.001);
            Assert.AreEqual(Transform.Identity, page.RenderTransform);
            Assert.IsFalse(page.HasAnimatedProperties);
        }

        [Test]
        public void APageShownAgainFadesAgainTest()
        {
            var host = Host();
            var page = new SlowPage();
            FadeFrames(host, page);

            // Away and back, and also twice in a row on the same page, which gets no layout of its own.
            host.Content = new SlowPage();
            host.UpdateLayout();
            Assert.Less(FadeFrames(host, page)[0], 0.2);
            Assert.Less(FadeFrames(host, page)[0], 0.2);
            Assert.AreEqual(1, page.Opacity);
        }

        [Test]
        public void TheFadeOfAPageLeftBehindDoesNotTouchItsNextOneTest()
        {
            var host = Host();
            var page = new SlowPage();
            Show(host, page);
            Assert.IsTrue(PumpUntil(() => page.HasAnimatedProperties));

            // Asked for again in the middle of its own fade: it starts over, held invisible.
            PageFade.Prepare(page);
            Assert.AreEqual(0, page.Opacity);
            var later = DateTime.Now.AddMilliseconds(400);
            Assert.IsTrue(PumpUntil(() => DateTime.Now > later));
            Assert.AreEqual(0, page.Opacity, "the end of the older fade doesn't show it");

            PageFade.Play(page);
            Assert.IsTrue(PumpUntil(() => page.Opacity == 1 && Settled(page)));
        }

        [Test]
        public void APageNobodyPlacesIsNotLeftInvisibleTest()
        {
            var page = new SlowPage();

            PageFade.Prepare(page);
            PageFade.Play(page);

            Assert.IsTrue(PumpUntil(() => page.Opacity == 1 && Settled(page)));
        }

        [Test]
        public void NoPageIsNotAnErrorTest()
        {
            Assert.DoesNotThrow(() =>
            {
                PageFade.Prepare(null);
                PageFade.Play(null);
                PageFade.Play(new SlowPage());
            });
        }

        [Test]
        public void PagesUseABitmapCacheDuringTheFadeAndClearItAfterTest()
        {
            var host = Host();
            var page = new SlowPage();
            var under = new Border();

            PageFade.Prepare(page);
            PageFade.Cover(page, under, () => { });
            host.Content = page;
            PageFade.Play(page);

            Assert.IsTrue(PumpUntil(() => page.HasAnimatedProperties), "the fade must start");
            Assert.IsInstanceOf<BitmapCache>(page.CacheMode, "the incoming page should be cached during the fade");
            Assert.IsInstanceOf<BitmapCache>(under.CacheMode, "the outgoing page should be cached during the fade");

            Assert.IsTrue(PumpUntil(() => page.Opacity == 1 && Settled(page)), "the fade must finish");
            Assert.IsNull(page.CacheMode, "the cache of the incoming page must be released afterwards");
            Assert.IsNull(under.CacheMode, "the cache of the outgoing page must be released afterwards");
        }

        [Test]
        public void AnExistingCacheModeIsLeftAloneTest()
        {
            var host = Host();
            var existing = new BitmapCache(2.0);
            var underExisting = new BitmapCache(1.5);
            var page = new SlowPage { CacheMode = existing };
            var under = new Border { CacheMode = underExisting };

            PageFade.Prepare(page);
            PageFade.Cover(page, under, () => { });
            host.Content = page;
            PageFade.Play(page);

            Assert.IsTrue(PumpUntil(() => page.HasAnimatedProperties), "the fade must start");
            Assert.AreSame(existing, page.CacheMode);
            Assert.AreSame(underExisting, under.CacheMode);

            Assert.IsTrue(PumpUntil(() => page.Opacity == 1 && Settled(page)), "the fade must finish");
            Assert.AreSame(existing, page.CacheMode);
            Assert.AreSame(underExisting, under.CacheMode);
        }
    }
}
