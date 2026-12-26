using NUnit.Framework;
using Playnite.Atrio;
using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;

// What the add-on puts in its page, by the names Atrio looks it up with.
namespace LiveCharts.Wpf.Charts.Base
{
    public class Chart : FrameworkElement
    {
        public class Core
        {
            public class Beat
            {
                public DispatcherTimer Timer { get; } = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(10) };
            }

            public Beat Updater { get; } = new Beat();
        }

        public Core Model { get; } = new Core();
    }
}

namespace PlayniteAchievements.Views.Helpers
{
    public class Medal : FrameworkElement
    {
    }

    public static class RarityGlowPulse
    {
        private static readonly DependencyProperty EffectClockProperty =
            DependencyProperty.RegisterAttached("EffectClock", typeof(AnimationClock), typeof(RarityGlowPulse));

        private static readonly DependencyProperty ElementPulseProperty =
            DependencyProperty.RegisterAttached("ElementPulse", typeof(ElementPulse), typeof(RarityGlowPulse));

        private sealed class ElementPulse
        {
            internal AnimationClock Clock;
        }

        private static AnimationClock _sharedElementClock;

        public static AnimationClock Shared
        {
            get => _sharedElementClock;
            set => _sharedElementClock = value;
        }

        public static void SetEffectClock(DependencyObject element, AnimationClock clock) => element.SetValue(EffectClockProperty, clock);

        public static void SetPulse(DependencyObject element, AnimationClock clock) => element.SetValue(ElementPulseProperty, new ElementPulse { Clock = clock });
    }
}

namespace Playnite.Tests
{
    using LiveCharts.Wpf.Charts.Base;
    using PlayniteAchievements.Views.Helpers;

    [TestFixture]
    [Apartment(ApartmentState.STA)]
    public class PageQuietTests
    {
        private PageKeeper keeper;
        private Grid page;
        private Chart spinning;
        private Chart still;
        private ProgressBar endless;
        private Medal medal;

        // With nothing on screen the animations of the tests only go on while somebody asks to be told of each frame.
        private static void Draw(object sender, EventArgs args)
        {
        }

        [SetUp]
        public void SetUp()
        {
            CompositionTarget.Rendering += Draw;
            keeper = new PageKeeper();
            page = new Grid();
            spinning = new Chart();
            still = new Chart();
            endless = new ProgressBar { IsIndeterminate = true };
            spinning.Model.Updater.Timer.Start();
            page.Children.Add(spinning);
            page.Children.Add(still);
            page.Children.Add(endless);
            medal = new Medal();
            page.Children.Add(medal);
            PageKeeper.SetKeep(page, true);
            PageQuiet.Keep(page);
            keeper.Page = page;
        }

        [TearDown]
        public void TearDown()
        {
            spinning.Model.Updater.Timer.Stop();
            still.Model.Updater.Timer.Stop();
            RarityGlowPulse.Shared = null;
            CompositionTarget.Rendering -= Draw;
        }

        private static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        private static AnimationClock Endless()
        {
            return new DoubleAnimation(0, 1, TimeSpan.FromSeconds(1)) { RepeatBehavior = RepeatBehavior.Forever }.CreateClock();
        }

        // A clock changes its state on the next beat of the animations.
        private static bool Becomes(Func<bool> done)
        {
            var until = DateTime.Now.AddSeconds(10);
            while (!done() && DateTime.Now < until)
            {
                Pump();
                Thread.Sleep(20);
            }

            return done();
        }

        [Test]
        public void WhatGoesOnInAHiddenPageStopsAndStartsAgainWhenShownTest()
        {
            var shared = Endless();
            var own = Endless();
            RarityGlowPulse.Shared = shared;
            RarityGlowPulse.SetEffectClock(medal, own);
            Assert.IsTrue(Becomes(() => shared.CurrentState == ClockState.Active && own.CurrentState == ClockState.Active));

            keeper.Page = new ContentControl();
            Pump();

            Assert.IsFalse(spinning.Model.Updater.Timer.IsEnabled);
            Assert.IsFalse(endless.IsIndeterminate);
            Assert.IsNull(RarityGlowPulse.Shared, "whoever asks next gets one that runs");
            Assert.IsTrue(Becomes(() => shared.CurrentState == ClockState.Stopped && own.CurrentState == ClockState.Stopped));

            keeper.Page = page;

            Assert.IsTrue(spinning.Model.Updater.Timer.IsEnabled);
            Assert.IsFalse(still.Model.Updater.Timer.IsEnabled, "it was not running");
            Assert.IsTrue(endless.IsIndeterminate);
            Assert.IsTrue(Becomes(() => shared.CurrentState == ClockState.Active && own.CurrentState == ClockState.Active));
            shared.Controller.Stop();
            own.Controller.Stop();
        }

        [Test]
        public void ThePulsesStopEveryTimeThePageIsLeftTest()
        {
            var shared = Endless();
            var own = Endless();
            var other = new Medal();
            page.Children.Add(other);
            RarityGlowPulse.Shared = shared;
            RarityGlowPulse.SetPulse(medal, shared);
            RarityGlowPulse.SetPulse(other, own);
            Assert.IsTrue(Becomes(() => shared.CurrentState == ClockState.Active && own.CurrentState == ClockState.Active));

            for (var visit = 1; visit <= 3; visit++)
            {
                keeper.Page = new ContentControl();
                Pump();
                Assert.IsTrue(Becomes(() => shared.CurrentState == ClockState.Stopped && own.CurrentState == ClockState.Stopped), $"left {visit}");

                keeper.Page = page;
                Assert.IsTrue(Becomes(() => shared.CurrentState == ClockState.Active && own.CurrentState == ClockState.Active), $"back {visit}");
                Assert.AreSame(shared, RarityGlowPulse.Shared, "the add-on goes on giving out the same one");
            }

            shared.Controller.Stop();
            own.Controller.Stop();
        }

        [Test]
        public void APulseMadeWhileThePageWasAwayIsNotReplacedTest()
        {
            var old = Endless();
            var newer = Endless();
            RarityGlowPulse.Shared = old;
            keeper.Page = new ContentControl();
            Pump();
            Assert.IsTrue(Becomes(() => old.CurrentState == ClockState.Stopped));

            RarityGlowPulse.Shared = newer;
            keeper.Page = page;
            for (var beat = 0; beat < 10; beat++)
            {
                Pump();
                Thread.Sleep(20);
            }

            Assert.AreSame(newer, RarityGlowPulse.Shared);
            // Nothing holds the old one: begun again, nobody could stop it.
            Assert.AreEqual(ClockState.Stopped, old.CurrentState);
            newer.Controller.Stop();
        }

        [Test]
        public void ABoundBarGoesBackToWhatItIsBoundToTest()
        {
            var source = new CheckBox { IsChecked = true };
            endless.SetBinding(ProgressBar.IsIndeterminateProperty, new Binding(nameof(CheckBox.IsChecked)) { Source = source });
            Assert.IsTrue(endless.IsIndeterminate);

            keeper.Page = new ContentControl();
            Pump();
            Assert.IsFalse(endless.IsIndeterminate);
            keeper.Page = page;

            Assert.IsTrue(endless.IsIndeterminate);
            source.IsChecked = false;
            Assert.IsFalse(endless.IsIndeterminate, "still bound");
        }

        [Test]
        public void APageThatComesStraightBackIsLeftAloneTest()
        {
            keeper.Page = new ContentControl();
            keeper.Page = page;
            Pump();

            Assert.IsTrue(spinning.Model.Updater.Timer.IsEnabled);
            Assert.IsTrue(endless.IsIndeterminate);
        }

        [Test]
        public void APageMountedAheadOfTimeIsQuietedWhenStowedTest()
        {
            keeper = new PageKeeper();
            var ahead = new Grid();
            var chart = new Chart();
            chart.Model.Updater.Timer.Start();
            ahead.Children.Add(chart);
            PageKeeper.SetKeep(ahead, true);
            PageQuiet.Keep(ahead);
            Assert.IsTrue(keeper.Prepare(ahead));
            Pump();
            Assert.IsTrue(chart.Model.Updater.Timer.IsEnabled, "it is still filling");

            keeper.Stow(ahead);
            Pump();

            Assert.IsFalse(chart.Model.Updater.Timer.IsEnabled);
        }
    }
}
