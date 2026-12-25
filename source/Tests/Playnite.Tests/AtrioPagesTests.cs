using NUnit.Framework;
using Playnite.Atrio;
using Playnite.SDK;
using Playnite.SDK.Models;
using Playnite.SDK.Plugins;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace Playnite.Tests
{
    /// <summary>The pages of the stores, the downloads, the wishes and the themes, which aren't remade when opened.</summary>
    [TestFixture]
    public class AtrioPagesTests
    {
        private const long Gb = 1L << 30;

        #region The downloads

        /// <summary>A storage page: its games, its disks and what ends on screen.</summary>
        private class Disks
        {
            public readonly List<Game> Games = new List<Game>();
            public readonly ObservableCollection<StorageDiskCard> Shown = new ObservableCollection<StorageDiskCard>();
            public long Free = 300 * Gb;
            public readonly List<string> Events = new List<string>();

            public Game Add(string name, long size)
            {
                var game = new Game(name) { IsInstalled = true, InstallDirectory = @"X:\Games\" + name, InstallSize = (ulong)size };
                Games.Add(game);
                return game;
            }

            public void Open()
            {
                var reading = StoragePage.Read(
                    Games,
                    () => new List<StorageDiskInfo> { new StorageDiskInfo { Root = @"X:\", Label = "Games", Total = 1000 * Gb, Free = Free } },
                    a => "None",
                    () => new List<WindowsUninstallEntry>());
                StoragePage.Apply(Shown, reading, new StorageLook
                {
                    Now = new DateTime(2026, 12, 25),
                    Language = "en_US",
                    LastPlayedText = (a, b) => a == null ? "never" : a.Value.ToString("yyyy-MM-dd"),
                    Include = a => true
                });
            }

            /// <summary>Notes from now on everything that the page on screen is told.</summary>
            public void Watch()
            {
                Events.Clear();
                Shown.CollectionChanged += (_, e) => Events.Add("disks " + e.Action);
                foreach (var card in Shown)
                {
                    card.PropertyChanged += (_, e) => Events.Add("disk " + e.PropertyName);
                    card.Shown.CollectionChanged += (_, e) => Events.Add("rows " + e.Action);
                    foreach (var row in card.Shown)
                    {
                        row.PropertyChanged += (_, e) => Events.Add(row.Name + " " + e.PropertyName);
                    }
                }
            }

            public StorageRow Row(string name) => Shown.SelectMany(a => a.Shown).Single(a => a.Name == name);
        }

        [Test]
        public void StorageWithoutChangesReplacesNothingTest()
        {
            var page = new Disks();
            page.Add("Big", 50 * Gb);
            page.Add("Small", 2 * Gb);
            page.Open();
            var rows = page.Shown[0].Rows;
            page.Watch();

            page.Open();

            CollectionAssert.IsEmpty(page.Events);
            CollectionAssert.AreEqual(rows, page.Shown[0].Rows);
        }

        [Test]
        public void DiskChangedOutsideIsSeenOnReturnTest()
        {
            var page = new Disks();
            page.Add("Big", 50 * Gb);
            page.Open();
            var card = page.Shown[0];
            var row = page.Row("Big");
            var free = card.GamesLength.Value;
            page.Watch();

            page.Free = 100 * Gb;
            page.Open();

            Assert.AreSame(card, page.Shown[0]);
            Assert.AreSame(row, page.Row("Big"));
            Assert.AreEqual(free, card.GamesLength.Value, "The games take the same share of the disk.");
            Assert.Greater(card.OtherLength.Value, 0.8);
            CollectionAssert.Contains(page.Events, "disk OtherLength");
            Assert.IsFalse(page.Events.Any(a => a.StartsWith("rows ") || a.StartsWith("disks ") || a.StartsWith("Big ")), string.Join(", ", page.Events));
        }

        [Test]
        public void MarkedGamesStayMarkedTest()
        {
            var page = new Disks();
            var big = page.Add("Big", 50 * Gb);
            var middle = page.Add("Middle", 20 * Gb);
            page.Add("Small", 2 * Gb);
            page.Open();
            var bigRow = page.Row("Big");
            var middleRow = page.Row("Middle");
            var smallRow = page.Row("Small");
            bigRow.IsSelected = true;
            middleRow.IsSelected = true;

            // A new size moves a game and keeps its row; another folder makes a new row, still marked.
            middle.InstallSize = (ulong)(80 * Gb);
            big.InstallDirectory = @"X:\Other\Big";
            page.Open();

            CollectionAssert.AreEqual(new[] { "Middle", "Big", "Small" }, page.Shown[0].Shown.Select(a => a.Name).ToArray());
            Assert.AreSame(middleRow, page.Row("Middle"));
            Assert.AreSame(smallRow, page.Row("Small"));
            Assert.AreNotSame(bigRow, page.Row("Big"));
            Assert.AreEqual(@"X:\Other\Big", page.Row("Big").Folder);
            Assert.IsTrue(page.Row("Big").IsSelected);
            Assert.IsTrue(page.Row("Middle").IsSelected);
            Assert.IsFalse(page.Row("Small").IsSelected);
        }

        [Test]
        public void GameThatGoesAwayTakesOnlyItsRowTest()
        {
            var page = new Disks();
            page.Add("Big", 50 * Gb);
            var small = page.Add("Small", 2 * Gb);
            page.Open();
            var row = page.Row("Big");

            small.IsInstalled = false;
            page.Open();

            Assert.AreSame(row, page.Shown[0].Shown.Single());

            row.Game.IsInstalled = false;
            page.Open();

            Assert.IsFalse(page.Shown[0].HasRows);
        }

        #endregion

        #region The stores

        private class Client : LibraryClient
        {
            private readonly Func<bool> installed;

            public Client(Func<bool> installed)
            {
                this.installed = installed;
            }

            public override bool IsInstalled => installed();

            public override void Open()
            {
            }
        }

        private class Store : LibraryPlugin
        {
            private readonly string name;
            private readonly LibraryClient client;

            public Store(string name, Func<bool> installed) : base(null)
            {
                this.name = name;
                Id = Guid.NewGuid();
                client = new Client(installed);
            }

            public override Guid Id { get; }
            public override string Name => name ?? throw new InvalidOperationException("No name");
            public override LibraryClient Client => client;
        }

        [Test]
        public void StoreThatFailsLeavesTheOthersTest()
        {
            var broken = new Store("Broken", () => throw new InvalidOperationException("No registry"));
            var good = new Store("Good", () => true);
            var nameless = new Store(null, () => true);
            var checks = new OutsideChecks<Guid, StoreClientState>(StoreClientState.Missing);
            Task.WaitAll(new[] { broken, good, nameless }.Select(a => checks.Ask(a.Id, () => StoresPage.AskClient(a))).ToArray());

            var cards = StoresPage.BuildCards(
                new LibraryPlugin[] { broken, good, nameless },
                new Dictionary<Guid, int> { { good.Id, 3 } },
                new Dictionary<Guid, int>(),
                a => checks.TryGet(a.Id, out var state) ? state : StoreClientState.Unknown);

            // An add-on that can't even say its name still gets its card, and the others theirs.
            CollectionAssert.AreEqual(new[] { "Broken", "Good", nameof(Store) }, cards.Select(a => a.Name).ToArray());
            Assert.IsFalse(cards[0].ClientInstalled);
            Assert.IsTrue(cards[1].ClientInstalled);
            Assert.AreEqual(3, cards[1].GamesCount);
        }

        [Test]
        public void ProgramThatChangedOutsideIsSeenTest()
        {
            var installed = false;
            var told = 0;
            var store = new Store("Store", () => installed);
            var checks = new OutsideChecks<Guid, StoreClientState>(StoreClientState.Missing);
            void ask() => checks.Ask(store.Id, () => StoresPage.AskClient(store), () => told++).Wait();

            ask();
            var card = StoresPage.BuildCards(new[] { store }, new Dictionary<Guid, int>(), new Dictionary<Guid, int>(),
                a => checks.TryGet(a.Id, out var state) ? state : StoreClientState.Unknown)[0];
            ask();
            Assert.AreEqual(1, told, "The same answer again tells nothing.");

            installed = true;
            ask();

            Assert.AreEqual(2, told);
            Assert.IsTrue(checks.TryGet(store.Id, out var now));
            var changed = StoresPage.WithClient(card, now);
            Assert.IsTrue(changed.ClientInstalled);
            Assert.IsFalse(changed.SameAs(card));
            Assert.IsTrue(changed.SameAs(StoresPage.WithClient(changed, now)));
        }

        [Test]
        public void LateAnswerDoesNotReplaceANewerOneTest()
        {
            using (var release = new ManualResetEventSlim())
            {
                var told = new List<string>();

                // No patience: the second question runs beside the first one, which hasn't answered yet.
                var checks = new OutsideChecks<int, string>("failed", TimeSpan.Zero);
                var first = checks.Ask(1, () =>
                {
                    release.Wait(TimeSpan.FromSeconds(10));
                    return "old";
                }, () => told.Add("old"));
                Thread.Sleep(20);
                var second = checks.Ask(1, () => "new", () => told.Add("new"));
                Assert.IsTrue(second.Wait(TimeSpan.FromSeconds(10)), "A question that waits holds back no other.");

                release.Set();
                Assert.IsTrue(first.Wait(TimeSpan.FromSeconds(10)));

                Assert.IsTrue(checks.TryGet(1, out var value));
                Assert.AreEqual("new", value);
                CollectionAssert.AreEqual(new[] { "new" }, told);
            }
        }

        [Test]
        public void EmulatorCountsLeaveHiddenGamesOutTest()
        {
            var emulator = Guid.NewGuid();
            Game emulated(bool hidden) => new Game("Emulated")
            {
                Hidden = hidden,
                GameActions = new ObservableCollection<GameAction> { new GameAction { Type = GameActionType.Emulator, EmulatorId = emulator } }
            };

            var counts = StoresPage.CountEmulated(new[] { emulated(false), emulated(false), emulated(true), new Game("Other") });

            Assert.AreEqual(2, counts[emulator]);
            Assert.AreEqual(1, counts.Count);
        }

        #endregion

        #region The list of wishes

        private static WishlistItem Wish(string id, long price)
        {
            return new WishlistItem { Store = WishlistItem.Steam, StoreId = id, Title = "Game " + id, Price = price, PriceText = price + " €" };
        }

        [Test]
        public void WishlistReplacesOnlyWhatChangedTest()
        {
            var shown = new ObservableCollection<WishlistRow>();
            WishlistPage.Apply(shown, new[] { Wish("1", 10), Wish("2", 20) }, a => string.Empty);
            var rows = shown.ToList();
            var events = new List<NotifyCollectionChangedAction>();
            shown.CollectionChanged += (_, e) => events.Add(e.Action);

            WishlistPage.Apply(shown, new[] { Wish("1", 10), Wish("2", 20) }, a => string.Empty);

            CollectionAssert.IsEmpty(events);
            CollectionAssert.AreEqual(rows, shown);

            WishlistPage.Apply(shown, new[] { Wish("1", 10), Wish("2", 15) }, a => string.Empty);

            Assert.AreSame(rows[0], shown[0]);
            Assert.AreNotSame(rows[1], shown[1]);
            Assert.AreEqual(2, shown.Count);
        }

        #endregion

        #region The themes

        /// <summary>A folder of themes of its own, as someone would fill it by hand.</summary>
        private class ThemeFolder : IDisposable
        {
            private readonly string root = Path.Combine(Path.GetTempPath(), "atrio-themes-" + Guid.NewGuid().ToString("N"));
            public int Reads;

            public void Copy(string id, string name)
            {
                var folder = Path.Combine(root, id);
                Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, "theme.yaml"), $"Id: {id}\nName: {name}\nAuthor: someone\nMode: Desktop\n");
            }

            public List<ThemeCard> Read()
            {
                Reads++;
                var themes = Directory.GetDirectories(root).OrderBy(a => a).Select(a => new ThemeManifest(Path.Combine(a, "theme.yaml")));
                return ThemeShelf.Read(themes, "first", "en_US");
            }

            public void Dispose()
            {
                Directory.Delete(root, true);
            }
        }

        private static void Open(ThemeShelf shelf, PageRefreshGate gate)
        {
            // The sidebar and the page both tell that it opens.
            Assert.IsTrue(shelf.OpenAsync(() => "state", gate).Wait(TimeSpan.FromSeconds(10)));
            Assert.IsTrue(shelf.OpenAsync(() => "state", gate).Wait(TimeSpan.FromSeconds(10)));
        }

        [Test]
        public void ThemesAreReadOncePerOpeningTest()
        {
            using (var folder = new ThemeFolder())
            {
                folder.Copy("first", "First");
                var shelf = new ThemeShelf(folder.Read);
                var gate = new PageRefreshGate(TimeSpan.Zero);

                Open(shelf, gate);
                Assert.AreEqual(1, folder.Reads);
                Assert.AreEqual("First", shelf.Families.Single().Themes.Single().Name);

                gate.Hide();
                Open(shelf, gate);
                Assert.AreEqual(2, folder.Reads);
            }
        }

        [Test]
        public void ThemeCopiedByHandIsSeenOnReturnTest()
        {
            using (var folder = new ThemeFolder())
            {
                folder.Copy("first", "First");
                var shelf = new ThemeShelf(folder.Read);
                var gate = new PageRefreshGate(TimeSpan.Zero);
                Open(shelf, gate);
                var family = shelf.Families.Single();
                var card = family.Themes.Single();
                Assert.IsTrue(card.IsCurrent);
                var events = 0;
                shelf.Families.CollectionChanged += (_, __) => events++;
                family.Themes.CollectionChanged += (_, __) => events++;

                gate.Hide();
                Open(shelf, gate);
                Assert.AreEqual(0, events, "Nothing changed: nothing is replaced.");

                gate.Hide();
                folder.Copy("second", "Second");
                Open(shelf, gate);

                Assert.AreSame(family, shelf.Families.Single());
                Assert.AreSame(card, family.Themes[0]);
                Assert.AreEqual("Second", family.Themes[1].Name);
                Assert.AreEqual(1, events);
            }
        }

        #endregion

        [Test]
        public void OpeningTwiceLooksOnceTest()
        {
            var gate = new PageRefreshGate(TimeSpan.Zero);
            var builds = 0;
            bool refresh() => gate.RefreshAsync(() => "state", () => Task.FromResult(++builds), a => { }).Result;

            Assert.IsTrue(gate.Open());
            refresh();
            Assert.IsFalse(gate.Open());
            refresh();
            Assert.AreEqual(1, builds);

            gate.Hide();
            Assert.IsTrue(gate.Open());
            refresh();
            Assert.AreEqual(2, builds, "What doesn't tell when it changes is looked at on every opening.");
        }
    }
}
