using NUnit.Framework;
using Playnite.Atrio;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Media;

namespace Playnite.Tests
{
    [TestFixture]
    [Apartment(ApartmentState.STA)]
    public class PageKeeperTests
    {
        // A part of a page that counts the work done on it.
        private sealed class Part : FrameworkElement
        {
            public int Measures;
            public int Renders;
            public double Width_;

            protected override Size MeasureOverride(Size availableSize)
            {
                Measures++;
                Width_ = availableSize.Width;
                return new Size(10, 10);
            }

            protected override void OnRender(DrawingContext drawingContext)
            {
                Renders++;
            }
        }

        private sealed class Page : Grid
        {
            public readonly Part Part = new Part();
            public int Moves;
            public int Returns;

            public Page(bool keep)
            {
                Children.Add(Part);
                PageKeeper.SetKeep(this, keep);
                AddHandler(PageKeeper.ReturnedEvent, new RoutedEventHandler((_, __) => Returns++));
            }

            protected override void OnVisualParentChanged(DependencyObject oldParent)
            {
                base.OnVisualParentChanged(oldParent);
                Moves++;
            }
        }

        // The keeper laid out without any window.
        private static void Lay(PageKeeper keeper, double width = 800)
        {
            keeper.Measure(new Size(width, 600));
            keeper.Arrange(new Rect(0, 0, width, 600));
            keeper.UpdateLayout();
        }

        private static void Show(PageKeeper keeper, FrameworkElement page, double width = 800)
        {
            keeper.Page = page;
            Lay(keeper, width);
        }

        [Test]
        public void ThisWindowsCanKeepPagesTest()
        {
            // It rests on two internals of WPF: without them no page would be kept, silently.
            Assert.IsTrue(PageKeeper.CanKeep);
        }

        [Test]
        public void AKeptPageIsNotMountedOrPlacedAgainWhenShownAgainTest()
        {
            var keeper = new PageKeeper();
            var first = new Page(true);
            Show(keeper, first);
            var measures = first.Part.Measures;
            var renders = first.Part.Renders;

            Show(keeper, new Page(true));
            Show(keeper, first);

            Assert.AreEqual(1, first.Moves, "it was put in the window once");
            Assert.AreEqual(measures, first.Part.Measures);
            Assert.AreEqual(renders, first.Part.Renders);
            Assert.AreEqual(Visibility.Visible, ((UIElement)first.Parent).Visibility);
        }

        [Test]
        public void APageAwayDoesNoWorkAndShowsWhatChangedOnReturnTest()
        {
            var keeper = new PageKeeper();
            var first = new Page(true);
            Show(keeper, first);
            Show(keeper, new Page(true));
            var measures = first.Part.Measures;
            var renders = first.Part.Renders;

            // What a binding does to a page that isn't looked at: something changes and something new appears.
            first.Part.InvalidateMeasure();
            first.Part.InvalidateVisual();
            var added = new Part();
            first.Children.Add(added);
            Lay(keeper);

            Assert.AreEqual(Visibility.Collapsed, ((UIElement)first.Parent).Visibility);
            Assert.AreEqual(measures, first.Part.Measures, "nothing is measured while away");
            Assert.AreEqual(renders, first.Part.Renders, "nothing is drawn while away");
            Assert.AreEqual(0, added.Measures);

            Show(keeper, first);

            Assert.Greater(first.Part.Measures, measures);
            Assert.Greater(first.Part.Renders, renders);
            Assert.AreEqual(1, added.Measures);
        }

        [Test]
        public void AChangeAskedForRightBeforeLeavingWaitsForTheReturnTest()
        {
            var keeper = new PageKeeper();
            var first = new Page(true);
            Show(keeper, first);
            var measures = first.Part.Measures;

            first.Part.InvalidateMeasure();
            Show(keeper, new Page(true));

            Assert.AreEqual(measures, first.Part.Measures);
            Show(keeper, first);
            Assert.AreEqual(measures + 1, first.Part.Measures);
        }

        [Test]
        public void AWindowResizedMeanwhileIsNoticedOnReturnTest()
        {
            var keeper = new PageKeeper();
            var first = new Page(true);
            var second = new Page(true);
            Show(keeper, first);
            Show(keeper, second);

            Lay(keeper, 500);
            Assert.AreEqual(800, first.Part.Width_, "not measured while away");

            Show(keeper, first, 500);
            Assert.AreEqual(500, first.Part.Width_);
        }

        [Test]
        public void APageThatIsNotKeptIsTakenOffWhenLeftTest()
        {
            var keeper = new PageKeeper();
            var browser = new Page(false);
            Show(keeper, browser);

            Show(keeper, new Page(true));

            Assert.IsNull(browser.Parent);
            Assert.AreEqual(1, keeper.Children.Count);
            Show(keeper, browser);
            Assert.AreEqual(0, browser.Returns, "it was mounted anew: it gets its Loaded");
        }

        [Test]
        public void APageNotKeptAnyMoreIsTakenOffAtOnceIfAwayTest()
        {
            var keeper = new PageKeeper();
            var first = new Page(true);
            var second = new Page(true);
            Show(keeper, first);
            Show(keeper, second);

            PageKeeper.SetKeep(first, false);
            Assert.IsNull(first.Parent);
            Assert.AreEqual(1, keeper.Children.Count);

            // The page on screen stays until the user leaves it.
            PageKeeper.SetKeep(second, false);
            Assert.IsNotNull(second.Parent);
            Show(keeper, first);
            Assert.IsNull(second.Parent);
        }

        [Test]
        public void APageTakenOffWhileAwayWorksAgainElsewhereTest()
        {
            var keeper = new PageKeeper();
            var first = new Page(true);
            Show(keeper, first);
            Show(keeper, new Page(true));
            PageKeeper.SetKeep(first, false);
            var measures = first.Part.Measures;

            first.Part.InvalidateMeasure();
            Show(keeper, first);

            Assert.Greater(first.Part.Measures, measures, "its layout is not left suspended");
        }

        [Test]
        public void ReturnedIsToldOnlyWhenAKeptPageComesBackTest()
        {
            var keeper = new PageKeeper();
            var first = new Page(true);
            var second = new Page(true);

            Show(keeper, first);
            Show(keeper, first);
            Assert.AreEqual(0, first.Returns);

            Show(keeper, second);
            Show(keeper, first);
            Show(keeper, second);

            Assert.AreEqual(1, first.Returns);
            Assert.AreEqual(1, second.Returns);
        }

        [Test]
        public void LeavingIsToldWhileTheKeptPageIsStillOnScreenTest()
        {
            var keeper = new PageKeeper();
            var kept = new Page(true);
            var other = new Page(false);
            var told = new System.Collections.Generic.List<bool>();
            RoutedEventHandler note = (sender, __) => told.Add(
                !PageKeeper.IsAway((Page)sender) && ((FrameworkElement)((Page)sender).Parent).Visibility == Visibility.Visible);
            kept.AddHandler(PageKeeper.LeavingEvent, note);
            other.AddHandler(PageKeeper.LeavingEvent, note);

            Show(keeper, kept);
            CollectionAssert.IsEmpty(told);
            Show(keeper, other);
            Show(keeper, kept);
            Show(keeper, other);

            CollectionAssert.AreEqual(new[] { true, true }, told);
        }

        [Test]
        public void WhatIsInAPageAwayKnowsItTest()
        {
            var keeper = new PageKeeper();
            var first = new Page(true);
            Show(keeper, first);
            Assert.IsFalse(PageKeeper.IsAway(first.Part));

            Show(keeper, new Page(true));
            Assert.IsTrue(PageKeeper.IsAway(first.Part));

            Show(keeper, first);
            Assert.IsFalse(PageKeeper.IsAway(first.Part));
            Assert.IsFalse(PageKeeper.IsAway(new Part()));
        }

        [Test]
        public void PreparingAPageThatWasHiddenBringsItBackUnseenTest()
        {
            var keeper = new PageKeeper();
            var first = new Page(true);
            var second = new Page(true);
            Show(keeper, first);
            Assert.IsFalse(keeper.Prepare(first), "it is on screen");
            Show(keeper, second);
            var measures = first.Part.Measures;

            first.Part.InvalidateMeasure();
            Assert.IsTrue(keeper.Prepare(first));
            Lay(keeper);

            Assert.IsTrue(keeper.IsPreparing(first));
            Assert.IsFalse(PageKeeper.IsAway(first.Part));
            Assert.Greater(first.Part.Measures, measures, "it is laid out again");
            Assert.AreEqual(1, first.Returns, "what stopped when it was hidden starts again");
            Assert.AreEqual(1, first.Moves, "it is not mounted again");
            var slot = (UIElement)first.Parent;
            Assert.AreEqual(Visibility.Visible, slot.Visibility);
            Assert.AreEqual(0, slot.Opacity);
            Assert.IsFalse(slot.IsHitTestVisible);
            Assert.Less(Panel.GetZIndex(slot), Panel.GetZIndex((UIElement)second.Parent), "under the page on screen");
            Assert.IsFalse(keeper.Prepare(first), "it is being prepared already");
            Assert.AreSame(second, keeper.Page);

            keeper.Stow(first);
            Assert.IsTrue(PageKeeper.IsAway(first.Part));
        }

        [Test]
        public void APopupOfTheLeftPageIsClosedTest()
        {
            var keeper = new PageKeeper();
            var first = new Page(true);
            var toggle = new ToggleButton { IsChecked = true };
            var popup = new Popup();
            BindingOperations.SetBinding(popup, Popup.IsOpenProperty,
                new Binding(nameof(ToggleButton.IsChecked)) { Source = toggle, Mode = BindingMode.TwoWay });
            var menu = new Grid();
            menu.Children.Add(popup);
            first.Children.Add(menu);
            // Without a window nothing opens: the popup only waits to be loaded.
            Show(keeper, first);

            Show(keeper, new Page(true));

            Assert.IsFalse(popup.IsOpen);
            Assert.AreEqual(false, toggle.IsChecked, "whatever opened it knows");
        }

        [Test]
        public void NoPageHidesTheOnesKeptTest()
        {
            var keeper = new PageKeeper();
            var first = new Page(true);
            Show(keeper, first);

            Show(keeper, null);

            Assert.AreEqual(Visibility.Collapsed, ((UIElement)first.Parent).Visibility);
        }
    }
}
