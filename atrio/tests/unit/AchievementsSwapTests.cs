using NUnit.Framework;
using Playnite.Atrio;
using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;

namespace Playnite.Tests
{
    // The picture of the achievements page is taken away only once the real page is filled and dressed:
    // a page with its rows but still waiting for the look has to stay behind the picture.
    [TestFixture]
    [Apartment(ApartmentState.STA)]
    public class AchievementsSwapTests
    {
        private PageKeeper keeper;
        private FrameworkElement real;
        private bool filled;
        private bool dressed;
        private SnapshotPageSwap swap;

        [SetUp]
        public void SetUp()
        {
            keeper = new PageKeeper();
            filled = false;
            dressed = false;
            real = new ContentControl { Content = new Button() };
            PageKeeper.SetKeep(real, true);
            swap = new SnapshotPageSwap(keeper, page => keeper.Page = page, _ => filled, dressed: _ => dressed);
        }

        [TearDown]
        public void TearDown()
        {
            swap.Dispose();
        }

        [Test]
        public void ThePictureStaysUntilTheFilledPageIsDressedTest()
        {
            var front = new ContentControl();
            FrameworkElement swapped = null;
            swap.Swapped += page => swapped = page;

            Assert.IsTrue(swap.Begin(front, () =>
            {
                keeper.Prepare(real);
                return real;
            }, action => action()));
            Assert.AreSame(front, keeper.Page);

            // Its rows are already there, but the look is not: still the picture.
            filled = true;
            swap.Tick();
            Assert.AreSame(front, keeper.Page, "the page is not dressed yet");
            Assert.IsNull(swapped);
            Assert.IsTrue(keeper.IsPreparing(real));

            dressed = true;
            swap.Tick();
            Assert.AreSame(real, swapped);
            Assert.AreSame(real, keeper.Page);
            Assert.IsFalse(keeper.IsPreparing(real));
        }

        [Test]
        public void AFilledPageThatNeverDressesIsShownAfterDressLimitTest()
        {
            var time = new DateTime(2026, 12, 29, 12, 0, 0);
            var localSwap = new SnapshotPageSwap(keeper, page => keeper.Page = page, _ => filled,
                now: () => time, dressed: _ => dressed);
            try
            {
                var front = new ContentControl();
                FrameworkElement swapped = null;
                localSwap.Swapped += page => swapped = page;

                Assert.IsTrue(localSwap.Begin(front, () =>
                {
                    keeper.Prepare(real);
                    return real;
                }, action => action()));

                // While not filled, waiting beyond DressLimit does not trigger the short timeout.
                time = time.AddSeconds(5);
                localSwap.Tick();
                Assert.AreSame(front, keeper.Page, "still empty, DressLimit must not fire yet");
                Assert.IsNull(swapped);

                // Once filled but never dressed, the picture stays just under 2s...
                filled = true;
                localSwap.Tick();
                Assert.AreSame(front, keeper.Page);

                time = time.AddSeconds(1.9);
                localSwap.Tick();
                Assert.AreSame(front, keeper.Page, "under 2s filled, still waiting for dressed");
                Assert.IsNull(swapped);

                // ...and is swapped anyway once DressLimit (2s) is reached, long before Limit (2m).
                time = time.AddSeconds(0.2);
                localSwap.Tick();
                Assert.AreSame(real, swapped);
                Assert.AreSame(real, keeper.Page);
                Assert.IsFalse(keeper.IsPreparing(real));
            }
            finally
            {
                localSwap.Dispose();
            }
        }
    }
}
