using NUnit.Framework;
using Playnite.Atrio;
using Playnite.Controllers;
using Playnite.Database;
using Playnite.Plugins;
using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;

namespace Playnite.Tests
{
    [TestFixture]
    public class DeferredPluginsTests
    {
        private class RecordingPlugin : GenericPlugin
        {
            public static readonly List<string> Events = new List<string>();
            public static readonly Guid PluginId = Guid.Parse("11111111-2222-3333-4444-555555555555");

            public RecordingPlugin(IPlayniteAPI api) : base(api)
            {
                Events.Add("Created");
            }

            public override Guid Id => PluginId;
            public override void OnApplicationStarted(OnApplicationStartedEventArgs args) => Events.Add("OnApplicationStarted");
            public override void OnApplicationStopped(OnApplicationStoppedEventArgs args) => Events.Add("OnApplicationStopped");
            public override void OnGameSelected(OnGameSelectedEventArgs args) => Events.Add("OnGameSelected");
            public override void OnGameStarting(OnGameStartingEventArgs args) => Events.Add("OnGameStarting");
            public override void OnGameStarted(OnGameStartedEventArgs args) => Events.Add("OnGameStarted");
            public override void OnGameStopped(OnGameStoppedEventArgs args) => Events.Add("OnGameStopped");
            public override void OnGameInstalled(OnGameInstalledEventArgs args) => Events.Add("OnGameInstalled");
            public override void OnGameUninstalled(OnGameUninstalledEventArgs args) => Events.Add("OnGameUninstalled");
            public override void OnLibraryUpdated(OnLibraryUpdatedEventArgs args) => Events.Add("OnLibraryUpdated");
            public override void Dispose() => Events.Add("Disposed");
        }

        private class RecordingPlayController : PlayController
        {
            public RecordingPlayController(Game game) : base(game)
            {
            }

            public override void Play(PlayActionArgs args)
            {
            }
        }

        private static ExtensionFactory CreateFactory(InMemoryGameDatabase database, RecordingPlugin plugin, out Guid id)
        {
            var factory = new ExtensionFactory(database, new GameControllerFactory(), a => null, deferAddons: true);
            var manifest = new ExtensionManifest { Id = "Recording", Name = "Recording", Version = "1.0", Type = ExtensionType.GenericPlugin };
            var loaded = new LoadedPlugin(plugin, manifest);
            typeof(ExtensionFactory).GetMethod("RegisterDeferredPlugin", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(factory, new object[] { loaded });
            id = plugin.Id;
            return factory;
        }

        private static void InvokePrivate(object target, string method, params object[] arguments)
        {
            target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.NonPublic).Invoke(target, arguments);
        }

        private static void SetHidden(object target, string property, object value)
        {
            target.GetType().GetProperty(property, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);
        }

        [SetUp]
        public void SetUp()
        {
            RecordingPlugin.Events.Clear();
        }

        [Test]
        public void NoticesWaitAndArriveInOrderWhenTheUserNeedsTheAddonTest()
        {
            var database = new InMemoryGameDatabase();
            var plugin = new RecordingPlugin(null);
            RecordingPlugin.Events.Clear();
            var factory = CreateFactory(database, plugin, out var id);
            try
            {
                var game = new Game("A game") { Id = Guid.NewGuid() };
                database.Games.Add(game);

                Assert.IsTrue(factory.IsDeferredPluginPending(id));

                factory.InvokeOnGameSelected(null, new List<Game> { game });
                factory.NotifiyOnApplicationStarted();
                InvokePrivate(factory, "Controllers_Starting", null, new OnGameStartingEventArgs());
                var started = new GameStartedEventArgs { StartedProcessId = 42 };
                SetHidden(started, "Source", new RecordingPlayController(game));
                InvokePrivate(factory, "Controllers_Started", null, started);
                factory.InvokeOnGameStopped(game, 120, true);
                factory.NotifiyOnLibraryUpdated();

                CollectionAssert.IsEmpty(RecordingPlugin.Events, "Notices must wait while the add-on is deferred.");

                Assert.IsTrue(factory.EnsureDeferredPluginStarted(id));
                CollectionAssert.AreEqual(
                    new[]
                    {
                        "OnGameSelected", "OnApplicationStarted", "OnGameStarting",
                        "OnGameStarted", "OnGameStopped", "OnLibraryUpdated"
                    },
                    RecordingPlugin.Events);

                factory.InvokeOnGameStopped(game, 60, true);
                Assert.AreEqual("OnGameStopped", RecordingPlugin.Events[RecordingPlugin.Events.Count - 1]);
                Assert.AreEqual(7, RecordingPlugin.Events.Count);
                Assert.IsFalse(factory.IsDeferredPluginPending(id));
            }
            finally
            {
                factory.Dispose();
            }
        }

        /// <summary>
        /// What the add-on of the achievements offers, seen from outside: the public load, which does the work on the
        /// calling thread (the real one, on the interface thread), and the private parts of its own refresh.
        /// </summary>
        private class FakeThemeService
        {
            private bool _hasLoadedLibraryState;
            public readonly List<string> Calls = new List<string>();

            // The add-on only writes down what goes wrong in a load: it never gets to mark the lists as ready.
            public bool LoadFails;

            public void EnsureAllGamesThemeDataLoaded(bool includeHeavyAchievementLists, bool forceRefresh)
            {
                Note(_hasLoadedLibraryState ? "ensure, already loaded" : "ensure, loads where it is asked");
                _hasLoadedLibraryState = !LoadFails;
            }

            private void RequestLibraryRefresh(bool includeHeavyAchievementLists, bool requireFullscreen)
            {
                Note("own refresh");
                Task.Delay(150).ContinueWith(_ => _hasLoadedLibraryState = !LoadFails);
            }

            private void Note(string call)
            {
                lock (Calls)
                {
                    Calls.Add(call);
                }
            }
        }

        private static void LoadLibrary(bool deferAddons, object service)
        {
            var factory = new ExtensionFactory(new InMemoryGameDatabase(), new GameControllerFactory(), a => null, deferAddons: deferAddons);
            try
            {
                typeof(AchievementProgress).GetMethod("LoadLibrary", BindingFlags.Static | BindingFlags.NonPublic).Invoke(null, new[] { factory, service });
            }
            finally
            {
                factory.Dispose();
            }
        }

        [Test]
        public void TheListsAreLoadedByTheRefreshOfTheAddonBeforeAskingForThemTest()
        {
            var service = new FakeThemeService();
            Task.WaitAll(Task.Run(() => LoadLibrary(true, service)), Task.Run(() => LoadLibrary(true, service)));
            CollectionAssert.AreEqual(new[] { "own refresh", "ensure, already loaded", "ensure, already loaded" }, service.Calls);
        }

        [Test]
        public void TheRefreshIsAskedForOnceEvenWhenTheWaitRunsOutTest()
        {
            var wait = typeof(AchievementProgress).GetField("libraryWait", BindingFlags.Static | BindingFlags.NonPublic);
            var usual = wait.GetValue(null);
            wait.SetValue(null, TimeSpan.FromMilliseconds(400));
            try
            {
                var service = new FakeThemeService { LoadFails = true };
                Task.WaitAll(Task.Run(() => LoadLibrary(true, service)), Task.Run(() => LoadLibrary(true, service)));
                CollectionAssert.AreEqual(
                    new[] { "own refresh", "ensure, loads where it is asked", "ensure, loads where it is asked" },
                    service.Calls);
            }
            finally
            {
                wait.SetValue(null, usual);
            }
        }

        [Test]
        public void AFirstReadThatTakesLongIsWaitedForTest()
        {
            // With tens of thousands of files it took the add-on more than 15 s, and giving up then made the lists
            // on the thread of the window, which stopped it for as long.
            var wait = (TimeSpan)typeof(AchievementProgress).GetField("libraryWait", BindingFlags.Static | BindingFlags.NonPublic).GetValue(null);
            Assert.GreaterOrEqual(wait, TimeSpan.FromMinutes(1));
        }

        [Test]
        public void TheSwitchedOffSettingAsksForTheListsAsBeforeTest()
        {
            var service = new FakeThemeService();
            LoadLibrary(false, service);
            CollectionAssert.AreEqual(new[] { "ensure, loads where it is asked" }, service.Calls);
        }

        [Test]
        public void ClosingBeforeTheAddonStartsLeavesNothingHalfDoneTest()
        {
            var database = new InMemoryGameDatabase();
            var plugin = new RecordingPlugin(null);
            RecordingPlugin.Events.Clear();
            var factory = CreateFactory(database, plugin, out var id);
            try
            {
                factory.NotifiyOnApplicationStarted();
                Assert.IsTrue(factory.IsDeferredPluginPending(id));

                Assert.DoesNotThrow(() => factory.NotifiyOnApplicationStopped());
                Assert.DoesNotThrow(() => factory.Dispose());

                CollectionAssert.DoesNotContain(RecordingPlugin.Events, "OnApplicationStarted");
                CollectionAssert.DoesNotContain(RecordingPlugin.Events, "OnApplicationStopped");
                Assert.IsFalse(factory.IsDeferredPluginPending(id));
            }
            finally
            {
                factory.Dispose();
            }
        }

        [Test]
        public void ABusyProgramBeforeTheDeadlineKeepsTheAddonWaitingTest()
        {
            Assert.IsFalse(ExtensionFactory.IsTimeToStartDeferredPlugins(TimeSpan.Zero, TimeSpan.Zero));
            Assert.IsFalse(ExtensionFactory.IsTimeToStartDeferredPlugins(TimeSpan.FromSeconds(119.75), TimeSpan.Zero));
        }

        [Test]
        public void ABusyProgramPastTheDeadlineStartsTheAddonAnywayTest()
        {
            Assert.IsTrue(ExtensionFactory.IsTimeToStartDeferredPlugins(TimeSpan.FromSeconds(120), TimeSpan.Zero));
            Assert.IsTrue(ExtensionFactory.IsTimeToStartDeferredPlugins(TimeSpan.FromHours(2), TimeSpan.Zero));
        }

        [Test]
        public void AQuietProgramStartsTheAddonTest()
        {
            Assert.IsFalse(ExtensionFactory.IsTimeToStartDeferredPlugins(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1)));
            Assert.IsTrue(ExtensionFactory.IsTimeToStartDeferredPlugins(TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(1.2)));
        }

        /// <summary>One tick of the waiting timer that finds the program busy: the previous tick was long ago.</summary>
        private static void BusyTick(ExtensionFactory factory)
        {
            SetField(factory, "deferredLastTickUtc", DateTime.UtcNow.AddSeconds(-5));
            InvokePrivate(factory, "DeferredTimerTick", null, EventArgs.Empty);
        }

        private static void SetField(object target, string field, object value)
        {
            target.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic).SetValue(target, value);
        }

        [Test]
        public void TheWaitingTimerStartsTheAddonAtTheDeadlineWhileBusyTest()
        {
            var database = new InMemoryGameDatabase();
            var plugin = new RecordingPlugin(null);
            RecordingPlugin.Events.Clear();
            var factory = CreateFactory(database, plugin, out var id);
            try
            {
                factory.NotifiyOnApplicationStarted();
                BusyTick(factory);
                Assert.IsTrue(factory.IsDeferredPluginPending(id), "The wait has only just begun.");

                SetField(factory, "deferredWaitStarted", Stopwatch.GetTimestamp() - 121 * Stopwatch.Frequency);
                BusyTick(factory);

                Assert.IsTrue(SpinWait.SpinUntil(() => !factory.IsDeferredPluginPending(id), 5000));
                CollectionAssert.AreEqual(new[] { "OnApplicationStarted" }, RecordingPlugin.Events);
            }
            finally
            {
                factory.Dispose();
            }
        }
    }
}
