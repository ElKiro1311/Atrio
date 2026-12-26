using NUnit.Framework;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Playnite.Tests
{
    // PageQuiet looks up by name what goes on working in the page of the achievements add-on, and does nothing about
    // what it doesn't find: a new version of the add-on has to be read again when this fails.
    [TestFixture]
    public class AchievementsAddonTests
    {
        private const BindingFlags hidden = BindingFlags.NonPublic | BindingFlags.Static;

        private static Assembly Load(string name)
        {
            var app = typeof(AchievementsAddonTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().Single(a => a.Key == "AtrioApp").Value;
            return Assembly.LoadFrom(Path.Combine(app, "Extensions", "PlayniteAchievements", name));
        }

        [Test]
        public void TheGlowsAreStillKeptWhereAQuietPageLooksForThemTest()
        {
            var glows = Load("PlayniteAchievements.dll").GetType("PlayniteAchievements.Views.Helpers.RarityGlowPulse", true);

            Assert.AreEqual(typeof(AnimationClock), glows.GetField("_sharedElementClock", hidden)?.FieldType);
            Assert.AreEqual(typeof(DependencyProperty), glows.GetField("EffectClockProperty", hidden)?.FieldType);
            Assert.AreEqual(typeof(DependencyProperty), glows.GetField("ElementPulseProperty", hidden)?.FieldType);
            var pulse = glows.GetNestedType("ElementPulse", BindingFlags.NonPublic);
            Assert.AreEqual(typeof(AnimationClock), pulse?.GetField("Clock", BindingFlags.NonPublic | BindingFlags.Instance)?.FieldType);
        }

        [Test]
        public void TheTimerOfTheChartsIsStillWhereAQuietPageLooksForItTest()
        {
            var charts = Load("LiveCharts.Wpf.dll");

            var model = charts.GetType("LiveCharts.Wpf.Charts.Base.Chart", true).GetProperty("Model");
            Assert.IsNotNull(model?.PropertyType.GetProperty("Updater"));
            var updater = charts.GetType("LiveCharts.Wpf.Components.ChartUpdater", true);
            Assert.AreEqual(typeof(DispatcherTimer), updater.GetProperty("Timer")?.PropertyType);
        }

        [Test]
        public void TheOverviewCanStillBeStoppedAndStartedWhileHiddenTest()
        {
            var assembly = Load("PlayniteAchievements.dll");
            var overview = assembly.GetType("PlayniteAchievements.Views.OverviewControl", true);
            var instance = BindingFlags.NonPublic | BindingFlags.Instance;

            foreach (var name in new[] { "Activate", "Deactivate" })
            {
                var method = overview.GetMethod(name, BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null);
                Assert.IsNotNull(method, name);
                Assert.AreEqual(typeof(void), method.ReturnType, name);
            }

            Assert.AreEqual(typeof(bool), overview.GetField("_isActive", instance)?.FieldType);
            var viewModel = overview.GetField("_viewModel", instance)?.FieldType;
            Assert.IsNotNull(viewModel, "_viewModel");
            Assert.AreEqual(typeof(bool), viewModel.GetField("_isActive", instance)?.FieldType);
            Assert.IsNotNull(viewModel.GetField("_latestSnapshot", instance), "_latestSnapshot");
            Assert.IsNotNull(viewModel.GetMethod("AttachSharedSnapshotPublisher", instance, null, Type.EmptyTypes, null));
            var tracker = viewModel.GetField("_progressTracker", instance)?.FieldType;
            Assert.IsNotNull(tracker?.GetMethod("SyncToCurrentState", BindingFlags.Public | BindingFlags.Instance, null, Type.EmptyTypes, null));
            Assert.IsNotNull(overview.GetMethod("FocusInitialFullscreenControllerTarget", instance, null, Type.EmptyTypes, null));
        }

        [Test]
        public void TheChangesThatWakeThePageAreStillInTheAddonServicesTest()
        {
            var viewModel = Load("PlayniteAchievements.dll")
                .GetType("PlayniteAchievements.ViewModels.OverviewViewModel", true);
            var instance = BindingFlags.NonPublic | BindingFlags.Instance;
            var serviceEvents = new[]
            {
                Tuple.Create("_refreshService", "CacheInvalidated"),
                Tuple.Create("_refreshService", "CacheDeltaUpdated"),
                Tuple.Create("_gameCustomDataStore", "CustomDataChanged"),
                Tuple.Create("_achievementDataService", "TalliesChanged"),
                Tuple.Create("_captureLibrary", "CapturesChanged")
            };
            foreach (var pair in serviceEvents)
            {
                var service = viewModel.GetField(pair.Item1, instance)?.FieldType;
                Assert.IsNotNull(service, pair.Item1);
                Assert.IsNotNull(
                    service.GetEvent(pair.Item2, BindingFlags.Public | BindingFlags.Instance),
                    pair.Item1 + "." + pair.Item2);
            }

            // A refresh the hidden page discards when its settings are saved leaves nothing in the services:
            // PageQuiet watches the settings themselves, and what a refresh pending at hiding looks like.
            var settings = viewModel.GetField("_settings", instance)?.FieldType;
            Assert.IsNotNull(settings, "_settings");
            Assert.IsNotNull(
                settings.GetEvent("PropertyChanged", BindingFlags.Public | BindingFlags.Instance),
                "_settings.PropertyChanged");
            Assert.AreEqual(typeof(int), viewModel.GetField("_refreshVersion", instance)?.FieldType, "_refreshVersion");
            Assert.AreEqual(
                typeof(System.Windows.Threading.DispatcherTimer),
                viewModel.GetField("_refreshDebounceTimer", instance)?.FieldType,
                "_refreshDebounceTimer");
            Assert.AreEqual(
                typeof(System.Windows.Threading.DispatcherTimer),
                viewModel.GetField("_deltaBatchTimer", instance)?.FieldType,
                "_deltaBatchTimer");
            Assert.IsNotNull(viewModel.GetField("_pendingDeltaKeys", instance), "_pendingDeltaKeys");
            Assert.AreEqual(
                typeof(bool),
                viewModel.GetField("_pendingFullResetFromDelta", instance)?.FieldType,
                "_pendingFullResetFromDelta");
            Assert.AreEqual(
                typeof(bool),
                viewModel.GetField("_selectedGameLoadInProgress", instance)?.FieldType,
                "_selectedGameLoadInProgress");
            Assert.AreEqual(
                typeof(System.Threading.SemaphoreSlim),
                viewModel.GetField("_refreshLock", instance)?.FieldType,
                "_refreshLock");
        }

        [Test]
        public void TheHostStillPutsItsPageInThePresenterQuietLooksAtTest()
        {
            var host = Load("PlayniteAchievements.dll").GetType("PlayniteAchievements.Views.OverviewHostControl", true);
            var presenter = host.GetField("PART_Content", BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.AreEqual(typeof(System.Windows.Controls.ContentPresenter), presenter?.FieldType);
        }
    }
}
