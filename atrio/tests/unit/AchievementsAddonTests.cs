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
    }
}
