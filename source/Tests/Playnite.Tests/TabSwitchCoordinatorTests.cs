using NUnit.Framework;
using Playnite.Atrio;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;

namespace Playnite.Tests
{
    [TestFixture]
    [Apartment(ApartmentState.STA)]
    public class TabSwitchCoordinatorTests
    {
        // A stand-in for the row of tabs with pages made of names. Opening can return no page ("none") or
        // fail ("broken"). The scheduled work waits in a queue until the test says the screen was painted.
        private sealed class FakeTabs
        {
            private readonly Queue<Action> queue = new Queue<Action>();
            public readonly List<string> Events = new List<string>();
            public readonly TabSwitchCoordinator Tabs;
            public Action<string> DuringOpen;
            public Action<string> DuringClose;

            public FakeTabs()
            {
                Tabs = new TabSwitchCoordinator(
                    id => OpenPage((string)id),
                    id =>
                    {
                        Events.Add("close:" + id);
                        DuringClose?.Invoke((string)id);
                    },
                    (id, view) => Events.Add("placed:" + id),
                    action => queue.Enqueue(action));
                Tabs.SelectedChanged += id => Events.Add("marked:" + id);
                Tabs.Placed += (id, view) => Events.Add("fade:" + id);
                Tabs.SwitchNow("A");
                Events.Clear();
            }

            private object OpenPage(string id)
            {
                Events.Add("open:" + id);
                DuringOpen?.Invoke(id);
                if (id == "none")
                {
                    return null;
                }

                if (id == "broken")
                {
                    throw new InvalidOperationException("boom");
                }

                return "page " + id;
            }

            public void Painted()
            {
                while (queue.Count > 0)
                {
                    queue.Dequeue()();
                }
            }

            public int Count(string entry)
            {
                return Events.Count(e => e == entry);
            }

            public int CountOf(string kind)
            {
                return Events.Count(e => e.StartsWith(kind + ":"));
            }
        }

        // An element that says when it is laid out: the paint of the new mark, seen from a real dispatcher.
        private sealed class Mark : FrameworkElement
        {
            public Action Painted;

            protected override Size MeasureOverride(Size availableSize)
            {
                Painted?.Invoke();
                return new Size(10, 10);
            }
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

        [Test]
        public void TheTabIsMarkedAndPaintedBeforeASlowPageStartsTest()
        {
            var events = new List<string>();
            var mark = new Mark();
            mark.Measure(new Size(100, 100));
            mark.Arrange(new Rect(0, 0, 100, 100));
            var tabs = new TabSwitchCoordinator(
                id =>
                {
                    events.Add("starts");
                    Thread.Sleep(500);
                    events.Add("opened");
                    return "page";
                },
                id => { },
                (id, view) => events.Add("placed"),
                action => TabSwitchCoordinator.AfterPaint(Dispatcher.CurrentDispatcher, action));
            tabs.SelectedChanged += _ =>
            {
                events.Add("marked");
                mark.InvalidateMeasure();
            };
            mark.Painted = () => events.Add("painted");

            tabs.Request("B");

            CollectionAssert.AreEqual(new[] { "marked" }, events, "the click only marks the tab");
            Assert.IsTrue(PumpUntil(() => events.Contains("placed")));
            CollectionAssert.AreEqual(new[] { "marked", "painted", "starts", "opened", "placed" }, events);
        }

        [Test]
        public void WhatAPageLeavesPendingDoesNotWaitBehindTheDrawingTest()
        {
            // A page that awaits while opening goes on at the priority of whatever opened it. Behind the
            // drawing, a page that animates while it loads would not get its data until the drawing stops.
            var dispatcher = Dispatcher.CurrentDispatcher;
            var order = new List<string>();
            var tabs = new TabSwitchCoordinator(
                id =>
                {
                    SynchronizationContext.Current.Post(_ => order.Add("page"), null);
                    dispatcher.BeginInvoke(DispatcherPriority.Render, new Action(() => order.Add("drawing")));
                    return "page";
                },
                id => { },
                (id, view) => { },
                action => TabSwitchCoordinator.AfterPaint(dispatcher, action));

            tabs.Request("B");

            Assert.IsTrue(PumpUntil(() => order.Count == 2));
            CollectionAssert.AreEqual(new[] { "page", "drawing" }, order);
        }

        [Test]
        public void TheSwitchHappensWithNothingToPaintTest()
        {
            // A minimized or hidden window paints nothing; the switch is made all the same.
            var opened = false;
            var tabs = new TabSwitchCoordinator(
                id => "page",
                id => { },
                (id, view) => opened = true,
                action => TabSwitchCoordinator.AfterPaint(Dispatcher.CurrentDispatcher, action));

            tabs.Request("B");

            Assert.IsTrue(PumpUntil(() => opened));
            Assert.AreEqual("B", tabs.OpenId);
        }

        [Test]
        public void ThePageIsAskedToFadeOnlyOncePlacedTest()
        {
            var fake = new FakeTabs();

            fake.Tabs.Request("B");
            fake.Painted();

            CollectionAssert.AreEqual(new[] { "marked:B", "open:B", "close:A", "placed:B", "fade:B" }, fake.Events,
                "Opened of the new page goes before Closed of the previous one, and the fade after it is placed");
        }

        [Test]
        public void ThreeClicksInARowShowTheLastOneTest()
        {
            var fake = new FakeTabs();

            fake.Tabs.Request("B");
            fake.Tabs.Request("C");
            fake.Tabs.Request("D");

            Assert.AreEqual("D", fake.Tabs.SelectedId);
            fake.Painted();

            Assert.AreEqual("D", fake.Tabs.OpenId);
            CollectionAssert.AreEqual(new[] { "marked:B", "marked:C", "marked:D", "open:D", "close:A", "placed:D", "fade:D" },
                fake.Events, "the pages in between never start");
        }

        [Test]
        public void ClickingTheTabOnScreenCancelsWhatWasWaitingTest()
        {
            var fake = new FakeTabs();

            fake.Tabs.Request("B");
            fake.Tabs.Request("A");

            Assert.AreEqual("A", fake.Tabs.SelectedId);
            Assert.IsNull(fake.Tabs.PendingId);
            fake.Painted();

            CollectionAssert.AreEqual(new[] { "marked:B", "marked:A" }, fake.Events, "nothing opens or closes");
        }

        [Test]
        public void ClickingTheTabOnScreenAgainDoesNothingTest()
        {
            var fake = new FakeTabs();

            fake.Tabs.Request("A");
            fake.Painted();

            Assert.IsTrue(fake.Tabs.SwitchNow("A"));
            CollectionAssert.IsEmpty(fake.Events);
        }

        [Test]
        public void APageThatReturnsNothingLeavesThePreviousTabMarkedTest()
        {
            var fake = new FakeTabs();

            fake.Tabs.Request("none");
            fake.Painted();

            Assert.AreEqual("A", fake.Tabs.SelectedId);
            Assert.AreEqual("A", fake.Tabs.OpenId);
            CollectionAssert.AreEqual(new[] { "marked:none", "open:none", "marked:A" }, fake.Events, "no Closed, nothing placed");
            Assert.IsFalse(fake.Tabs.SwitchNow("none"), "from code it says nothing was placed");
            Assert.AreEqual("A", fake.Tabs.SelectedId);
        }

        [Test]
        public void APageThatFailsLeavesThePreviousTabMarkedAndTheErrorComesOutTest()
        {
            var fake = new FakeTabs();

            fake.Tabs.Request("broken");
            var error = Assert.Throws<InvalidOperationException>(() => fake.Painted());

            Assert.AreEqual("boom", error.Message);
            Assert.AreEqual("A", fake.Tabs.SelectedId);
            Assert.AreEqual("A", fake.Tabs.OpenId);
            Assert.AreEqual(0, fake.CountOf("close"));
            Assert.Throws<InvalidOperationException>(() => fake.Tabs.SwitchNow("broken"));
            Assert.AreEqual("A", fake.Tabs.SelectedId);

            fake.Tabs.Request("B");
            fake.Painted();
            Assert.AreEqual("B", fake.Tabs.OpenId, "the row keeps working");
        }

        [Test]
        public void AClosedThatFailsLeavesThePreviousTabMarkedTest()
        {
            var fake = new FakeTabs();
            fake.DuringClose = _ => throw new InvalidOperationException("boom");

            fake.Tabs.Request("B");
            Assert.Throws<InvalidOperationException>(() => fake.Painted());

            Assert.AreEqual("A", fake.Tabs.SelectedId);
            Assert.AreEqual("A", fake.Tabs.OpenId);
            Assert.AreEqual(0, fake.CountOf("placed"));
        }

        [Test]
        public void OneClosedForEachOpenedTest()
        {
            var fake = new FakeTabs();

            fake.Tabs.SwitchNow("B");
            fake.Tabs.Request("C");
            fake.Painted();
            fake.Tabs.Request("A");
            fake.Painted();
            fake.Tabs.Request("none");
            fake.Painted();
            fake.Tabs.SwitchNow("B");

            CollectionAssert.AreEqual(new[]
            {
                "open:B", "close:A",
                "open:C", "close:B",
                "open:A", "close:C",
                "open:none",
                "open:B", "close:A"
            }, fake.Events.Where(e => e.StartsWith("open:") || e.StartsWith("close:")));
        }

        [Test]
        public void AClickWhileAPageIsOpeningWaitsForItAndForThePaintTest()
        {
            var fake = new FakeTabs();
            var openedInside = 0;
            fake.DuringOpen = id =>
            {
                if (id == "B")
                {
                    // A page with a dialog in its Opened pumps messages: a click and the scheduled work run inside it.
                    fake.Tabs.Request("C");
                    fake.Painted();
                    openedInside = fake.Count("open:C");
                }
            };

            fake.Tabs.Request("B");
            fake.Painted();

            Assert.AreEqual(0, openedInside, "not in the middle of the opening");
            Assert.AreEqual("C", fake.Tabs.OpenId, "the last click wins");
            Assert.AreEqual("C", fake.Tabs.SelectedId);
            CollectionAssert.AreEqual(new[] { "open:B", "close:A", "open:C", "close:B" },
                fake.Events.Where(e => e.StartsWith("open:") || e.StartsWith("close:")));
        }

        [Test]
        public void TheSwitchFromCodeIsDoneInTheNextLineTest()
        {
            var fake = new FakeTabs();
            fake.Tabs.Request("B");

            Assert.IsTrue(fake.Tabs.SwitchNow("C"));

            Assert.AreEqual("C", fake.Tabs.OpenId, "placed already, without waiting for the screen");
            Assert.AreEqual("C", fake.Tabs.SelectedId);
            fake.Painted();
            Assert.AreEqual(0, fake.Count("open:B"), "the click that was waiting is cancelled");
            Assert.AreEqual(1, fake.Count("close:A"));
        }

        [Test]
        public void ASwitchFromCodeInsideAnOpeningIsAlsoImmediateTest()
        {
            var fake = new FakeTabs();
            object onTheNextLine = null;
            fake.DuringOpen = id =>
            {
                if (id == "B")
                {
                    fake.Tabs.SwitchNow("C");
                    onTheNextLine = fake.Tabs.OpenId;
                    Assert.IsFalse(fake.Tabs.SwitchNow("B"), "a page asking for itself doesn't open twice");
                }
            };

            fake.Tabs.Request("B");
            fake.Painted();

            // As it always did: the opening under way ends with the screen, and every opening gets its closing.
            Assert.AreEqual("C", onTheNextLine);
            Assert.AreEqual("B", fake.Tabs.OpenId);
            Assert.AreEqual("B", fake.Tabs.SelectedId);
            CollectionAssert.AreEqual(new[] { "open:B", "open:C", "close:A", "close:C" },
                fake.Events.Where(e => e.StartsWith("open:") || e.StartsWith("close:")));
        }
    }
}
