using NUnit.Framework;
using Playnite.Atrio;
using System;
using System.ComponentModel;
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

namespace PlayniteAchievements.Views
{
    public class OverviewViewModel
    {
        public bool _isActive;
        public object _latestSnapshot;
        public Tracker _progressTracker = new Tracker();
        public Service _refreshService = new Service();
        public Settings _settings = new Settings();
        // Like the add-on: a cache change is handled with a debounce timer and a refresh that only runs later,
        // and that refresh does nothing once the view model has been deactivated in between.
        public System.Windows.Threading.DispatcherTimer _refreshDebounceTimer =
            new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        public int Attached;
        public int Refreshes;

        public OverviewViewModel()
        {
            _refreshService.CacheInvalidated += (sender, args) =>
            {
                _refreshDebounceTimer.Start();
                var shown = _latestSnapshot;
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.ContextIdle, new Action(() =>
                    {
                        _refreshDebounceTimer.Stop();
                        // Cancelled by deactivating, and superseded if a newer snapshot was read meanwhile.
                        if (!_isActive || !ReferenceEquals(shown, _latestSnapshot))
                        {
                            return;
                        }

                        Refreshes++;
                        _latestSnapshot = new object();
                    }));
            };
        }

        public class Settings : INotifyPropertyChanged
        {
            // Set without raising PropertyChanged, like a save that writes the values another way.
            public string Theme;
            public int Level { get; set; }

            public event PropertyChangedEventHandler PropertyChanged;

            public void Raise()
            {
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Raise)));
            }
        }

        // Like the add-on: a refresh asked for while inactive is discarded without reading anything.
        public void RefreshRequested()
        {
            if (!_isActive)
            {
                return;
            }

            Refreshes++;
            _latestSnapshot = new object();
        }

        public class Service
        {
            public event EventHandler<EventArgs> CacheInvalidated;

            public void RaiseCacheInvalidated()
            {
                CacheInvalidated?.Invoke(this, EventArgs.Empty);
            }
        }

        public class Tracker
        {
            public int Synced;

            public void SyncToCurrentState()
            {
                Synced++;
            }
        }

        private void AttachSharedSnapshotPublisher()
        {
            Attached++;
        }

        public void SetActive(bool active)
        {
            _isActive = active;
            if (active)
            {
                // Like the add-on: it asks to read everything and does it on the next turn of the dispatcher.
                AttachSharedSnapshotPublisher();
                _progressTracker.SyncToCurrentState();
                System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(
                    System.Windows.Threading.DispatcherPriority.Normal, new Action(() =>
                    {
                        if (!_isActive)
                        {
                            return;
                        }

                        Refreshes++;
                        _latestSnapshot = new object();
                    }));
            }
        }
    }

    public class OverviewControl : System.Windows.Controls.UserControl
    {
        public bool _isActive;
        public OverviewViewModel _viewModel = new OverviewViewModel();
        public int Activations;
        public int Deactivations;

        public bool IsActive => _isActive;
        public bool ViewModelActive => _viewModel._isActive;
        public int Refreshes => _viewModel.Refreshes;
        public int Attached => _viewModel.Attached;
        public int Synced => _viewModel._progressTracker.Synced;

        public void RaiseCacheChanged()
        {
            _viewModel._refreshService.RaiseCacheInvalidated();
        }

        // What the add-on's host does when its settings are saved, even with the page away.
        public void RefreshView()
        {
            _viewModel.RefreshRequested();
        }

        public void RaiseSettingsChanged()
        {
            _viewModel._settings.Raise();
        }

        public void Activate()
        {
            if (_isActive)
            {
                return;
            }

            _isActive = true;
            Activations++;
            _viewModel.SetActive(true);
        }

        public void Deactivate()
        {
            if (!_isActive)
            {
                return;
            }

            _isActive = false;
            Deactivations++;
            _viewModel.SetActive(false);
        }

        private void FocusInitialFullscreenControllerTarget()
        {
        }
    }

    public class OverviewHostControl : System.Windows.Controls.UserControl
    {
        private readonly System.Windows.Controls.ContentPresenter PART_Content =
            new System.Windows.Controls.ContentPresenter();

        public OverviewHostControl()
        {
            Content = PART_Content;
        }

        // What the add-on does after its 150 ms timer: puts the page in and activates it.
        public void CreateOverview(OverviewControl overview)
        {
            PART_Content.Content = overview;
            overview.Activate();
        }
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
    using PlayniteAchievements.Views;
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

        [Test]
        public void TheAchievementsPageIsStoppedWhenAwayAndWokenWhenShownTest()
        {
            var overview = new OverviewControl();
            page.Children.Add(overview);
            overview.Activate();
            Pump();
            Assert.AreEqual(1, overview.Refreshes, "first visit reads the data");

            keeper.Page = new ContentControl();
            Pump();
            Assert.IsFalse(overview.IsActive);
            Assert.IsFalse(overview.ViewModelActive);
            Assert.AreEqual(1, overview.Deactivations);

            keeper.Page = page;
            Assert.IsTrue(overview.IsActive);
            Assert.IsTrue(overview.ViewModelActive);
            Assert.AreEqual(1, overview.Activations, "the add-on's Activate would read everything again");
            Assert.AreEqual(1, overview.Refreshes, "nothing changed while it was away");
            Assert.AreEqual(2, overview.Attached, "the shared snapshot is published again");
            Assert.AreEqual(2, overview.Synced);

            keeper.Page = new ContentControl();
            Pump();
            Assert.IsFalse(overview.IsActive);
            Assert.AreEqual(2, overview.Deactivations);
        }

        [Test]
        public void ReturningWithoutChangesDoesNotReadTheLibraryAgainTest()
        {
            var overview = new OverviewControl();
            page.Children.Add(overview);
            overview.Activate();
            Pump();
            Assert.AreEqual(1, overview.Refreshes);

            for (var visit = 1; visit <= 3; visit++)
            {
                keeper.Page = new ContentControl();
                Pump();
                Assert.IsFalse(overview.IsActive, $"left {visit}");

                keeper.Page = page;
                Pump();
                Assert.IsTrue(overview.IsActive, $"back {visit}");
                Assert.AreEqual(1, overview.Activations, $"the add-on's Activate would read everything again, back {visit}");
                Assert.AreEqual(1, overview.Refreshes, $"nothing changed while it was away, back {visit}");
                Assert.AreEqual(visit + 1, overview.Attached, $"back {visit}");
                Assert.AreEqual(visit + 1, overview.Synced, $"back {visit}");
            }
        }

        [Test]
        public void AHiddenAchievementsPageWhoseHostHasNoVisualParentIsStoppedTest()
        {
            var ownKeeper = new PageKeeper();
            var ownPage = new ContentControl();
            var host = new OverviewHostControl();
            ownPage.Content = new ContentControl { Content = host };
            PageKeeper.SetKeep(ownPage, true);
            PageQuiet.Keep(ownPage);
            // Shown and left before it is laid out or painted, as at once after opening Logros.
            ownKeeper.Page = ownPage;
            ownKeeper.Page = new ContentControl();
            Pump();

            // Hidden and its layout suspended before it was ever laid out.
            Assert.IsNull(VisualTreeHelper.GetParent(host), "the host has no visual parent");
            Assert.IsTrue(PageKeeper.IsAway(ownPage), "its page is still the kept page that is away");

            var overview = new OverviewControl();
            host.CreateOverview(overview);
            Pump();

            Assert.IsFalse(overview.IsActive, "the host activates it after putting it in, hidden");
            Assert.AreEqual(0, overview.Refreshes, "it doesn't read the library while hidden");

            ownKeeper.Page = ownPage;
            Pump();
            Assert.IsTrue(overview.IsActive);
            Assert.AreEqual(1, overview.Refreshes);
            Assert.IsNotNull(overview._viewModel._latestSnapshot);

            ownKeeper.Page = new ContentControl();
            Pump();
            ownKeeper.Page = ownPage;
            Pump();
            // Two: the host starts it once while hidden (stopped at once) and showing it reads once.
            Assert.AreEqual(2, overview.Activations, "back with nothing changed it reads again");
            Assert.AreEqual(1, overview.Refreshes);
        }

        [Test]
        public void AChangeWhileAwayIsReadWhenThePageIsShownTest()
        {
            var overview = new OverviewControl();
            page.Children.Add(overview);
            overview.Activate();
            Pump();
            Assert.AreEqual(1, overview.Refreshes);

            keeper.Page = new ContentControl();
            Pump();
            Assert.IsFalse(overview.IsActive);
            overview.RaiseCacheChanged();

            keeper.Page = page;
            Pump();
            Assert.IsTrue(overview.IsActive);
            Assert.AreEqual(2, overview.Activations, "the add-on's Activate reads the changed data");
            Assert.AreEqual(2, overview.Refreshes);
        }

        [Test]
        public void AnAchievementsPageMadeWhileAwayIsStoppedAfterItsHostStartsItTest()
        {
            keeper.Page = new ContentControl();
            var overview = new OverviewControl();
            page.Children.Add(overview);
            Assert.IsTrue(PageKeeper.IsAway(overview));

            PageQuiet.Hold(overview);
            overview.Activate();
            Pump();

            Assert.IsFalse(overview.IsActive, "the add-on's own Activate doesn't leave it working while hidden");
            Assert.AreEqual(0, overview.Refreshes, "the refresh it asked for never gets to run");
            Assert.IsNull(overview._viewModel._latestSnapshot);

            keeper.Page = page;
            Assert.IsTrue(overview.IsActive, "showing the page starts it again");
            Pump();
            Assert.AreEqual(1, overview.Refreshes, "a page that never read its data reads it when shown");
        }

        [Test]
        public void AnAchievementsPageItsHostPutsInWhileAwayIsStoppedWithoutLoadedTest()
        {
            var ownKeeper = new PageKeeper();
            var ownPage = new Grid();
            var host = new OverviewHostControl();
            ownPage.Children.Add(host);
            PageKeeper.SetKeep(ownPage, true);
            PageQuiet.Keep(ownPage);
            ownKeeper.Page = ownPage;
            ownKeeper.Page = new ContentControl();
            Pump();

            var overview = new OverviewControl();
            host.CreateOverview(overview);
            Pump();

            Assert.IsTrue(PageKeeper.IsAway(host), "the page is away even though the page inside has no visual parent");
            Assert.IsFalse(PageKeeper.IsAway(overview));
            Assert.IsFalse(overview.IsActive, "the host activates it after putting it in, hidden");
            Assert.AreEqual(0, overview.Refreshes, "it doesn't read the library while hidden");

            ownKeeper.Page = ownPage;
            Pump();
            Assert.IsTrue(overview.IsActive);
            Assert.AreEqual(1, overview.Refreshes, "shown, it reads its data");
            Assert.IsNotNull(overview._viewModel._latestSnapshot);
        }

        [Test]
        public void AHostAddedWhileThePageIsAwayIsStoppedTest()
        {
            var ownKeeper = new PageKeeper();
            var ownPage = new Grid();
            PageKeeper.SetKeep(ownPage, true);
            PageQuiet.Keep(ownPage);
            ownKeeper.Page = ownPage;
            // Left before the add-on has put its host in; it arrives while the page is hidden.
            ownKeeper.Page = new ContentControl();
            var host = new OverviewHostControl();
            ownPage.Children.Add(host);
            Pump();
            var overview = new OverviewControl();
            host.CreateOverview(overview);
            Pump();

            Assert.IsTrue(PageKeeper.IsAway(ownPage));
            Assert.IsFalse(overview.IsActive, "the host activates it after putting it in, hidden");
            Assert.AreEqual(0, overview.Refreshes, "it doesn't read the library while hidden");

            ownKeeper.Page = ownPage;
            Pump();
            Assert.IsTrue(overview.IsActive);
            Assert.AreEqual(1, overview.Refreshes, "shown, it reads its data");
            ownKeeper.Page = new ContentControl();
            Pump();
            ownKeeper.Page = ownPage;
            Pump();
            Assert.AreEqual(1, overview.Refreshes, "nothing changed while it was away");
        }

        [Test]
        public void AChangeHandledJustBeforeLeavingIsReadWhenShownTest()
        {
            var overview = new OverviewControl();
            page.Children.Add(overview);
            overview.Activate();
            Pump();
            Assert.AreEqual(1, overview.Refreshes);
            var shown = overview._viewModel._latestSnapshot;

            // The model handles the change while it is still active: its refresh is pending (debounce timer on)
            // when the page is left, and deactivating it cancels that refresh without reading the change.
            overview.RaiseCacheChanged();
            keeper.Page = new ContentControl();
            Pump();

            Assert.IsFalse(overview.IsActive);
            Assert.AreEqual(1, overview.Refreshes, "the pending refresh never got to run");
            Assert.AreSame(shown, overview._viewModel._latestSnapshot, "still showing the snapshot from before the change");

            keeper.Page = page;
            Pump();
            Assert.IsTrue(overview.IsActive);
            Assert.AreEqual(2, overview.Activations, "the cancelled change is read when shown again");
            Assert.AreEqual(2, overview.Refreshes);
            Assert.AreNotSame(shown, overview._viewModel._latestSnapshot);
        }

        [Test]
        public void SettingsSavedWhileAwayAreReadWhenShownTest()
        {
            var overview = new OverviewControl();
            page.Children.Add(overview);
            overview.Activate();
            Pump();
            Assert.AreEqual(1, overview.Refreshes);

            keeper.Page = new ContentControl();
            Pump();
            Assert.IsFalse(overview.IsActive);

            // Saving the add-on's settings asks the hidden page to refresh, which it discards while inactive:
            // nothing in its services changes, only its settings do.
            overview.RefreshView();
            overview.RaiseSettingsChanged();
            Pump();
            Assert.AreEqual(1, overview.Refreshes, "the hidden refresh was discarded");

            keeper.Page = page;
            Pump();
            Assert.IsTrue(overview.IsActive);
            Assert.AreEqual(2, overview.Activations, "the new settings are read when shown again");
            Assert.AreEqual(2, overview.Refreshes);
        }

        [Test]
        public void SettingsChangedSilentlyWhileAwayAreReadWhenShownTest()
        {
            var overview = new OverviewControl();
            page.Children.Add(overview);
            overview.Activate();
            Pump();
            Assert.AreEqual(1, overview.Refreshes);

            keeper.Page = new ContentControl();
            Pump();
            Assert.IsFalse(overview.IsActive);

            // The save asks the hidden page to refresh, which it discards, and no PropertyChanged is raised:
            // only the values in the settings themselves say anything changed.
            overview.RefreshView();
            overview._viewModel._settings.Theme = "dark";
            overview._viewModel._settings.Level = 3;
            Pump();
            Assert.AreEqual(1, overview.Refreshes, "the hidden refresh was discarded");

            keeper.Page = page;
            Pump();
            Assert.IsTrue(overview.IsActive);
            Assert.AreEqual(2, overview.Activations, "the silently changed settings are read when shown again");
            Assert.AreEqual(2, overview.Refreshes);
        }

        [Test]
        public void AChangeWhileAwayIsNotLostWhenThePageIsQuietedAgainTest()
        {
            var overview = new OverviewControl();
            page.Children.Add(overview);
            overview.Activate();
            Pump();
            Assert.AreEqual(1, overview.Refreshes);

            keeper.Page = new ContentControl();
            Pump();
            Assert.IsFalse(overview.IsActive);

            // Quieting runs again later for the same hiding (the host puts the page in, then the next turn):
            // that must not make a change that arrived while away the new starting point.
            overview.RaiseCacheChanged();
            PageQuiet.Hold(overview);
            Pump();

            keeper.Page = page;
            Pump();
            Assert.IsTrue(overview.IsActive);
            Assert.AreEqual(2, overview.Activations, "the change made while away is read when shown again");
            Assert.AreEqual(2, overview.Refreshes);
        }

        [Test]
        public void SettingsSwappedWhileShownAreWatchedWhileAwayTest()
        {
            var overview = new OverviewControl();
            page.Children.Add(overview);
            overview.Activate();
            Pump();
            Assert.AreEqual(1, overview.Refreshes);

            // The add-on replaces its settings object while the page is shown, then the new one changes while
            // the page is away: watching only the first settings object would never count it.
            PageQuiet.Hold(overview);
            overview._viewModel._settings = new OverviewViewModel.Settings();
            keeper.Page = new ContentControl();
            Pump();
            Assert.IsFalse(overview.IsActive);
            overview.RaiseSettingsChanged();

            keeper.Page = page;
            Pump();
            Assert.IsTrue(overview.IsActive);
            Assert.AreEqual(2, overview.Activations, "the swapped-in settings are read when shown again");
            Assert.AreEqual(2, overview.Refreshes);
        }
    }
}
