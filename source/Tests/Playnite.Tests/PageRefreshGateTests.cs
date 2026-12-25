using NUnit.Framework;
using Playnite.Atrio;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;

namespace Playnite.Tests
{
    [TestFixture]
    public class PageRefreshGateTests
    {
        /// <summary>A page as the program has one: what it reads, the gate and what ends on screen.</summary>
        private class Page
        {
            // No waiting after a stale build, so that everything here runs in the calling thread.
            public readonly PageRefreshGate Gate = new PageRefreshGate(TimeSpan.Zero);
            public string Source = "v1";
            public string State = "today";
            public int Builds;
            public int States;
            public int Applies;
            public string OnScreen;

            /// <summary>When set, the builds wait here until the test completes them.</summary>
            public TaskCompletionSource<bool> Held;

            public Task<bool> Refresh()
            {
                return Gate.RefreshAsync(() =>
                {
                    States++;
                    return State;
                }, async () =>
                {
                    Builds++;
                    var read = Source + "|" + State;
                    var held = Held;
                    if (held != null)
                    {
                        await held.Task;
                    }

                    return read;
                }, result =>
                {
                    Applies++;
                    OnScreen = result;
                });
            }

            public bool Open()
            {
                Gate.Show();
                return Refresh().Result;
            }

            public void Change(string source)
            {
                Source = source;
                Gate.Invalidate();
            }

            public void Release()
            {
                var held = Held;
                Held = null;
                held.SetResult(true);
            }
        }

        [Test]
        public void NothingChangedComputesAndReplacesNothingTest()
        {
            var page = new Page();
            Assert.IsTrue(page.Open());
            page.Gate.Hide();

            Assert.IsFalse(page.Open(), "with nothing changed it must not build or apply again");
            Assert.AreEqual(1, page.Builds);
            Assert.AreEqual(1, page.Applies);
        }

        [Test]
        public void HiddenPageDoesNotWorkTest()
        {
            var page = new Page();
            var outdated = 0;
            page.Gate.Outdated += (_, __) => outdated++;

            Assert.IsFalse(page.Refresh().Result, "a page that was never shown computes nothing");
            page.Open();
            page.Gate.Hide();
            var states = page.States;
            for (var i = 0; i < 1000; i++)
            {
                page.Change("v" + i);
            }

            Assert.IsFalse(page.Refresh().Result);
            Assert.AreEqual(1, page.Builds);
            Assert.AreEqual(states, page.States, "not even the state is read while hidden");
            Assert.AreEqual(0, outdated, "a hidden page is not woken");

            Assert.IsTrue(page.Open());
            Assert.AreEqual(2, page.Builds, "a thousand changes while hidden are a single build when the page opens");
            Assert.AreEqual("v999|today", page.OnScreen);
        }

        [Test]
        public void GameCollectionSettingAndDayChangedWhileHiddenShowOnReturnTest()
        {
            var game = "Old name";
            var collection = "Old collection";
            var setting = false;
            var day = new DateTime(2026, 12, 24);
            var gate = new PageRefreshGate(TimeSpan.Zero);
            string onScreen = null;
            Func<bool> open = () =>
            {
                gate.Show();
                var done = gate.RefreshAsync(
                    () => day.ToString("yyyy-MM-dd") + "|" + setting,
                    () => Task.FromResult($"{game}|{collection}|{setting}|{day:dd}"),
                    a => onScreen = a).Result;
                gate.Hide();
                return done;
            };

            Assert.IsTrue(open());
            Assert.AreEqual("Old name|Old collection|False|24", onScreen);

            // A game and a collection raise events; a setting and the day are only seen in the state.
            game = "New name";
            gate.Invalidate();
            Assert.IsTrue(open());
            Assert.AreEqual("New name|Old collection|False|24", onScreen);

            collection = "New collection";
            gate.Invalidate();
            Assert.IsTrue(open());
            Assert.AreEqual("New name|New collection|False|24", onScreen);

            setting = true;
            Assert.IsTrue(open());
            Assert.AreEqual("New name|New collection|True|24", onScreen);

            day = day.AddDays(1);
            Assert.IsTrue(open());
            Assert.AreEqual("New name|New collection|True|25", onScreen);

            Assert.IsFalse(open(), "and with nothing else changed, nothing again");
        }

        [Test]
        public void ShownPageIsToldItIsOutdatedTest()
        {
            var page = new Page();
            var outdated = 0;
            page.Gate.Outdated += (_, __) => outdated++;
            page.Open();

            page.Change("v2");

            Assert.AreEqual(1, outdated);
            Assert.IsTrue(page.Refresh().Result);
            Assert.AreEqual("v2|today", page.OnScreen);
        }

        [Test]
        public void ChangeWhileBuildingDropsTheStaleResultTest()
        {
            var page = new Page();
            page.Open();
            page.Change("v2");
            page.Held = new TaskCompletionSource<bool>();
            var running = page.Refresh();
            Assert.IsTrue(page.Gate.IsBusy);

            page.Change("v3");
            Assert.IsFalse(page.Refresh().Result, "a second call leaves it to the one that is running");
            Assert.AreEqual("v1|today", page.OnScreen, "what was there stays while building");
            page.Release();

            Assert.IsTrue(running.Result);
            Assert.AreEqual("v3|today", page.OnScreen);
            Assert.AreEqual(2, page.Applies, "the result of v2 is never shown");
            Assert.AreEqual(3, page.Builds);
            Assert.IsFalse(page.Gate.IsBusy);
        }

        [Test]
        public void ChoiceMadeWhileBuildingIsNotLostTest()
        {
            var page = new Page();
            page.Open();
            page.State = "filter A";
            page.Held = new TaskCompletionSource<bool>();
            var running = page.Refresh();

            // Chosen again while the first choice is counted: no event, only the state differs.
            page.State = "filter B";
            Assert.IsFalse(page.Refresh().Result);
            page.Release();

            Assert.IsTrue(running.Result);
            Assert.AreEqual("v1|filter B", page.OnScreen);
            Assert.AreEqual(2, page.Applies, "the numbers of the first choice are never shown");
        }

        [Test]
        public void FirstBuildIsShownEvenIfStaleAndThenBuiltAgainTest()
        {
            var page = new Page();
            var seen = new List<string>();
            page.Held = new TaskCompletionSource<bool>();
            page.Gate.Show();
            var running = page.Gate.RefreshAsync(() => "", async () =>
            {
                var read = page.Source;
                var held = page.Held;
                if (held != null)
                {
                    await held.Task;
                }

                return read;
            }, seen.Add);

            page.Change("v2");
            page.Release();

            Assert.IsTrue(running.Result);
            CollectionAssert.AreEqual(new[] { "v1", "v2" }, seen, "an empty page takes what there is first");
        }

        [Test]
        public void HiddenWhileBuildingAppliesNothingTest()
        {
            var page = new Page();
            page.Open();
            page.Change("v2");
            page.Held = new TaskCompletionSource<bool>();
            var running = page.Refresh();

            page.Gate.Hide();
            page.Release();

            Assert.IsFalse(running.Result);
            Assert.AreEqual("v1|today", page.OnScreen);
            Assert.IsTrue(page.Open());
            Assert.AreEqual("v2|today", page.OnScreen);
        }

        [Test]
        public async Task ChangesThatKeepArrivingAreBuiltOnceTheyStopTest()
        {
            var gate = new PageRefreshGate(TimeSpan.FromSeconds(1));
            gate.Show();
            var builds = 0;
            var held = new TaskCompletionSource<bool>();
            Func<Task<int>> build = async () =>
            {
                var number = ++builds;
                if (number == 2)
                {
                    await held.Task;
                }

                return number;
            };
            var applied = new List<int>();
            await gate.RefreshAsync(() => "", build, applied.Add);
            gate.Invalidate();
            var running = gate.RefreshAsync(() => "", build, applied.Add);

            gate.Invalidate();
            held.SetResult(true);
            for (var i = 0; i < 3; i++)
            {
                await Task.Delay(100);
                gate.Invalidate();
            }

            Assert.AreEqual(2, builds, "nothing is built while changes keep arriving");
            Assert.IsTrue(await running);
            CollectionAssert.AreEqual(new[] { 1, 3 }, applied);
        }

        [Test]
        public void FailureDoesNotWedgeTheGateTest()
        {
            var page = new Page();
            page.Gate.Show();
            Assert.Throws<AggregateException>(() => page.Gate.RefreshAsync<int>(
                () => "today", () => throw new InvalidOperationException("build"), _ => { }).Wait());
            Assert.IsFalse(page.Gate.IsBusy);
            Assert.Throws<AggregateException>(() => page.Gate.RefreshAsync(
                () => "today", () => Task.FromResult(1), _ => throw new InvalidOperationException("apply")).Wait());
            Assert.IsFalse(page.Gate.IsBusy);

            Assert.IsTrue(page.Refresh().Result, "a failed build or apply leaves the page to be built");
            Assert.AreEqual("v1|today", page.OnScreen);
        }

        [Test]
        public void UnifierChangeInvalidatesTest()
        {
            var previous = GameUnifier.Current;
            try
            {
                var unifier = new GameUnifier(new AtrioSettings());
                GameUnifier.Current = unifier;
                var page = new Page();
                page.Open();
                Assert.IsFalse(page.Refresh().Result);

                unifier.RebuildAndNotify();

                Assert.IsTrue(page.Refresh().Result, "a change in the union of copies must invalidate the page");
            }
            finally
            {
                GameUnifier.Current = previous;
            }
        }

        private class Card
        {
            public string Id;
            public string Text;

            public Card(string id, string text = "")
            {
                Id = id;
                Text = text;
            }
        }

        private static List<NotifyCollectionChangedAction> Watch<T>(ObservableCollection<T> list)
        {
            var actions = new List<NotifyCollectionChangedAction>();
            list.CollectionChanged += (_, e) => actions.Add(e.Action);
            return actions;
        }

        [Test]
        public void MergeOfAnEqualListTouchesNothingTest()
        {
            var shown = new ObservableCollection<Card> { new Card("a"), new Card("b"), new Card("c") };
            var before = shown.ToList();
            var actions = Watch(shown);

            var changed = PageRefreshGate.Merge(shown, new[] { new Card("a"), new Card("b"), new Card("c") }, (a, b) => a.Id == b.Id);

            Assert.IsFalse(changed);
            Assert.IsEmpty(actions);
            CollectionAssert.AreEqual(before, shown, "the same instances stay");
        }

        [Test]
        public void MergeOnlyRemakesWhatDiffersTest()
        {
            var a = new Card("a", "old");
            var b = new Card("b");
            var c = new Card("c");
            var shown = new ObservableCollection<Card> { a, b, c };
            var actions = Watch(shown);
            var added = new Card("d");

            // c moves to the front, b goes, a stays with another text and d comes.
            var changed = PageRefreshGate.Merge(shown, new[] { new Card("c"), new Card("a", "new"), added }, (x, y) => x.Id == y.Id, (x, y) => x.Text = y.Text);

            Assert.IsTrue(changed);
            CollectionAssert.AreEqual(new[] { c, a, added }, shown);
            Assert.AreEqual("new", a.Text);
            CollectionAssert.DoesNotContain(actions, NotifyCollectionChangedAction.Reset);
            Assert.AreEqual(1, actions.Count(x => x == NotifyCollectionChangedAction.Add));
            Assert.AreEqual(1, actions.Count(x => x == NotifyCollectionChangedAction.Remove));
        }

        [Test]
        public void MergeHandlesEmptyAndRepeatedItemsTest()
        {
            var shown = new ObservableCollection<Card>();
            Func<Card, Card, bool> same = (x, y) => x.Id == y.Id;

            Assert.IsFalse(PageRefreshGate.Merge(shown, new Card[0], same));
            Assert.IsTrue(PageRefreshGate.Merge(shown, new[] { new Card("a"), new Card("a") }, same));
            var first = shown[0];
            var second = shown[1];
            Assert.IsFalse(PageRefreshGate.Merge(shown, new[] { new Card("a"), new Card("a") }, same));
            Assert.AreSame(first, shown[0]);
            Assert.AreSame(second, shown[1]);
            Assert.IsTrue(PageRefreshGate.Merge(shown, new[] { new Card("a") }, same));
            Assert.AreEqual(1, shown.Count);
            Assert.IsTrue(PageRefreshGate.Merge(shown, new Card[0], same));
            Assert.IsEmpty(shown);
        }
    }
}
