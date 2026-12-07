using NUnit.Framework;
using Playnite.Atrio;
using System.Collections.Generic;
using System.Windows;

namespace Playnite.Tests
{
    [TestFixture]
    public class ScreenGeometryTests
    {
        // Two screens side by side, as measured: 3440x1440 with the taskbar at the bottom, and 2560x1440 to its right.
        private static readonly Rect left = new Rect(0, 0, 3440, 1440);
        private static readonly Rect leftWork = new Rect(0, 0, 3440, 1392);
        private static readonly Rect right = new Rect(3440, 0, 2560, 1440);
        private static readonly Rect rightWork = new Rect(3440, 0, 2560, 1392);
        private static readonly List<Rect> screens = new List<Rect> { left, right };

        [Test]
        public void ScreensUnderTest()
        {
            // Maximized on the left one, all of the window drawn: its 8 pixels to the right are on the other screen.
            Assert.AreEqual(2, ScreenGeometry.ScreensUnder(new Rect(-8, -8, 3456, 1408), screens));
            // Only the work area drawn, as Atrio does now.
            Assert.AreEqual(1, ScreenGeometry.ScreensUnder(leftWork, screens));
            // Between both.
            Assert.AreEqual(2, ScreenGeometry.ScreensUnder(new Rect(2940, 100, 1000, 900), screens));
            // Up to the edge of the other screen, without going into it.
            Assert.AreEqual(1, ScreenGeometry.ScreensUnder(new Rect(2440, 100, 1000, 900), screens));
            Assert.AreEqual(1, ScreenGeometry.ScreensUnder(new Rect(3440, 100, 1000, 900), screens));
            // Minimized, where Windows puts it.
            Assert.AreEqual(0, ScreenGeometry.ScreensUnder(new Rect(-32000, -32000, 160, 28), screens));
            Assert.AreEqual(0, ScreenGeometry.ScreensUnder(Rect.Empty, screens));
        }

        [Test]
        public void DrawnPartTest()
        {
            // Maximized, the window sticks out 8 pixels at each side: only its work area is drawn.
            Assert.AreEqual(leftWork, ScreenGeometry.DrawnPart(new Rect(-8, -8, 3456, 1408), left, leftWork));
            Assert.AreEqual(rightWork, ScreenGeometry.DrawnPart(new Rect(3432, -8, 2576, 1408), right, rightWork));

            // The taskbar on the left.
            var work = new Rect(48, 0, 3392, 1440);
            Assert.AreEqual(work, ScreenGeometry.DrawnPart(new Rect(40, -8, 3408, 1456), left, work));

            // With the taskbar hidden, the work area is all of the screen.
            Assert.AreEqual(left, ScreenGeometry.DrawnPart(new Rect(-8, -8, 3456, 1456), left, left));

            // Nothing sticks out: all of it is drawn, as always. A window without frame on all of the screen covers
            // the taskbar too, and keeps doing it.
            Assert.IsNull(ScreenGeometry.DrawnPart(left, left, leftWork));
            Assert.IsNull(ScreenGeometry.DrawnPart(new Rect(100, 100, 1880, 900), left, leftWork));

            // Nothing of it on the part that is seen.
            Assert.IsNull(ScreenGeometry.DrawnPart(new Rect(-4000, -8, 3456, 1408), left, leftWork));
        }

        [Test]
        public void BetweenTest()
        {
            // From left to right, as usual.
            Assert.AreEqual(new Rect(-8, -8, 3456, 1408), ScreenGeometry.Between(-8, -8, 3448, 1400));
            // A window laid out from right to left counts from its right side: the same rectangle, not one to the right.
            Assert.AreEqual(new Rect(-8, -8, 3456, 1408), ScreenGeometry.Between(3448, -8, -8, 1400));
            Assert.AreEqual(1, ScreenGeometry.ScreensUnder(ScreenGeometry.Between(3400, 100, 2600, 900), screens));
        }

        [Test]
        public void LeavesMoreTest()
        {
            const long mb = 1048576;

            // The first time is allowed: something can stay anyway.
            Assert.IsFalse(LightWhilePlaying.LeavesMore(null, 0));
            Assert.IsFalse(LightWhilePlaying.LeavesMore(null, 18 * mb));

            // As a window maximized next to another screen did: 18.5 MB more each time.
            Assert.IsTrue(LightWhilePlaying.LeavesMore(18 * mb + mb / 2, 37 * mb + mb / 8));
            Assert.IsTrue(LightWhilePlaying.LeavesMore(0, 4 * mb));

            // The same as before, or less: nothing is piling up.
            Assert.IsFalse(LightWhilePlaying.LeavesMore(4 * mb, 4 * mb));
            Assert.IsFalse(LightWhilePlaying.LeavesMore(4 * mb, 4 * mb + mb / 2));
            Assert.IsFalse(LightWhilePlaying.LeavesMore(18 * mb, 0));
            Assert.IsFalse(LightWhilePlaying.LeavesMore(0, mb / 2));
        }

        [Test]
        public void KeepsLeavingMoreTest()
        {
            const long mb = 1048576;
            var times = 0;

            // 18.5 MB more each time, as a window maximized next to another screen left: the second time it's more,
            // Atrio keeps the card.
            Assert.IsFalse(LightWhilePlaying.KeepsLeavingMore(null, 18 * mb, false, ref times));
            Assert.IsFalse(LightWhilePlaying.KeepsLeavingMore(18 * mb, 37 * mb, false, ref times), "Once can be anything.");
            Assert.IsTrue(LightWhilePlaying.KeepsLeavingMore(37 * mb, 55 * mb, false, ref times));

            // More once and then not: nothing is piling up.
            times = 0;
            Assert.IsFalse(LightWhilePlaying.KeepsLeavingMore(0, 40 * mb, false, ref times));
            Assert.IsFalse(LightWhilePlaying.KeepsLeavingMore(40 * mb, 0, false, ref times));
            Assert.AreEqual(0, times);
            Assert.IsFalse(LightWhilePlaying.KeepsLeavingMore(0, 40 * mb, false, ref times));
            Assert.AreEqual(1, times);

            // A window that was between two screens explains more: that time neither counts nor clears what counted,
            // whether it left more or not.
            Assert.IsFalse(LightWhilePlaying.KeepsLeavingMore(40 * mb, 60 * mb, true, ref times));
            Assert.AreEqual(1, times);
            Assert.IsFalse(LightWhilePlaying.KeepsLeavingMore(60 * mb, 60 * mb, true, ref times));
            Assert.AreEqual(1, times);
            Assert.IsTrue(LightWhilePlaying.KeepsLeavingMore(60 * mb, 80 * mb, false, ref times));
        }
    }
}
