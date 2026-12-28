using Newtonsoft.Json;
using NUnit.Framework;
using Playnite.Atrio;
using System;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Playnite.Tests
{
    [TestFixture]
    [Apartment(ApartmentState.STA)]
    public class PagePreloaderTests
    {
        private DateTime time;
        private int built;
        private bool allowed;
        private bool filled;
        private PageKeeper keeper;
        private KeptPage kept;
        private PagePreloader preloader;

        [SetUp]
        public void SetUp()
        {
            time = new DateTime(2026, 12, 25, 12, 0, 0);
            built = 0;
            allowed = true;
            filled = false;
            keeper = new PageKeeper();
            kept = new KeptPage(() =>
            {
                built++;
                return new ContentControl { Content = new Button() };
            }, TimeSpan.FromMinutes(10), () => time);
            preloader = Create();
            preloader.Start();
            // Past the quiet it waits for after starting.
            time = time.Add(PagePreloader.QuietInput);
        }

        [TearDown]
        public void TearDown()
        {
            preloader.Dispose();
        }

        private PagePreloader Create()
        {
            return new PagePreloader(kept, () => keeper, () => allowed, _ => filled, () => time);
        }

        // What a new run of the program finds: the settings as the last one left them on disk, and nothing built.
        private AtrioSettings NewRun(string saved)
        {
            preloader.Dispose();
            keeper = new PageKeeper();
            kept = new KeptPage(() =>
            {
                built++;
                return new ContentControl { Content = new Button() };
            }, TimeSpan.FromMinutes(10), () => time);
            preloader = Create();
            built = 0;
            return JsonConvert.DeserializeObject<AtrioSettings>(saved);
        }

        private void Pass(double seconds)
        {
            time = time.AddSeconds(seconds);
            preloader.Tick(true);
        }

        // What Invalidate leaves to the thread of the window.
        private static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => frame.Continue = false));
            Dispatcher.PushFrame(frame);
        }

        private UIElement Slot(FrameworkElement page)
        {
            return (UIElement)page.Parent;
        }

        private static bool RefusesFocus(FrameworkElement page)
        {
            var args = new KeyboardFocusChangedEventArgs(Keyboard.PrimaryDevice, 0, null, page)
            {
                RoutedEvent = Keyboard.PreviewGotKeyboardFocusEvent
            };
            page.RaiseEvent(args);
            return args.Handled;
        }

        [Test]
        public void WithoutHavingOpenedItTheLastTimeItIsNotMountedTest()
        {
            var saved = JsonConvert.SerializeObject(new AtrioSettings());
            var settings = NewRun(saved);
            var writes = 0;

            preloader.StartWithProgram(settings, () => writes++);
            // As quiet as it gets, for as long as it takes, also after the data change.
            Pass(PagePreloader.QuietInput.TotalSeconds);
            Pass(TimeSpan.FromHours(1).TotalSeconds);
            kept.Invalidate();
            Pump();
            Pass(PagePreloader.QuietData.TotalSeconds);

            Assert.AreEqual(0, built);
            Assert.AreEqual(0, keeper.Children.Count);
            Assert.AreEqual(0, writes, "nothing to write down");
        }

        [Test]
        public void ItIsMountedFromTheStartForWhoOpenedItInAnyOfTheLastFiveRunsTest()
        {
            var saved = JsonConvert.SerializeObject(new AtrioSettings());

            // The first run: the user opens the page.
            var settings = NewRun(saved);
            preloader.StartWithProgram(settings, () => saved = JsonConvert.SerializeObject(settings));
            keeper.Page = kept.Get();
            preloader.Visited(settings, () => saved = JsonConvert.SerializeObject(settings));

            // The next five runs build it without being asked for, opened or not.
            for (var run = 0; run < PagePreloader.RunsKept; run++)
            {
                settings = NewRun(saved);
                preloader.StartWithProgram(settings, () => saved = JsonConvert.SerializeObject(settings));
                Pass(PagePreloader.QuietInput.TotalSeconds);
                Assert.AreEqual(1, built, $"run {run + 2} after the visit");
                Assert.IsTrue(keeper.IsPreparing(kept.Get()));
            }

            // The sixth: the visit no longer counts.
            settings = NewRun(saved);
            preloader.StartWithProgram(settings, () => saved = JsonConvert.SerializeObject(settings));
            Pass(PagePreloader.QuietInput.TotalSeconds);
            Assert.AreEqual(0, built);
        }

        [Test]
        public void WithNoPictureThatCountsTheFirstPreparationWaitsForNoQuietTest()
        {
            var settings = NewRun(JsonConvert.SerializeObject(new AtrioSettings
            {
                AchievementsOpenedRuns = 1
            }));
            preloader.StartWithProgram(settings, () => { });

            // Not calm, and no quiet at all: built all the same, once.
            preloader.Tick(false);
            Assert.AreEqual(1, built);
            Assert.IsTrue(keeper.IsPreparing(kept.Get()));

            Pass(PagePreloader.FillLimit.TotalSeconds);
            preloader.Tick(false);
            Assert.AreEqual(1, built, "only that first one");
        }

        [Test]
        public void WithAPictureThatCountsTheFirstPreparationWaitsForQuietTest()
        {
            var settings = NewRun(JsonConvert.SerializeObject(new AtrioSettings
            {
                AchievementsOpenedRuns = 1
            }));
            preloader.HasValidSnapshot = () => true;
            preloader.StartWithProgram(settings, () => { });

            preloader.Tick(false);
            Assert.AreEqual(0, built);
            Pass(PagePreloader.QuietInput.TotalSeconds);
            Assert.AreEqual(1, built);
        }

        [Test]
        public void FromTheFirstVisitItIsBuiltAgainWhenItsDataChangeTest()
        {
            var settings = NewRun(JsonConvert.SerializeObject(new AtrioSettings()));
            preloader.StartWithProgram(settings, () => { });
            keeper.Page = kept.Get();
            preloader.Visited(settings, () => { });
            keeper.Page = new ContentControl();

            kept.Invalidate();
            Pump();
            Pass(PagePreloader.QuietData.TotalSeconds);

            Assert.AreEqual(2, built);
            Assert.IsTrue(keeper.IsPreparing(kept.Get()));
        }

        [Test]
        public void TheReadyPageIsMountedUnseenAndOutOfReachTest()
        {
            preloader.Tick(true);

            var page = kept.Get();
            Assert.AreEqual(1, built);
            Assert.IsTrue(keeper.IsPreparing(page));
            Assert.AreEqual(Visibility.Visible, Slot(page).Visibility, "it has to be laid out to fill");
            Assert.AreEqual(0, Slot(page).Opacity);
            Assert.IsFalse(Slot(page).IsHitTestVisible);
            Assert.IsTrue(RefusesFocus(page), "the focus stays where the user has it");
        }

        [Test]
        public void ItIsHiddenSoonAfterItShowsItsContentTest()
        {
            preloader.Tick(true);
            var page = kept.Get();
            Pass(10);
            Assert.IsTrue(keeper.IsPreparing(page), "still empty");

            filled = true;
            Pass(0.5);
            Pass(PagePreloader.Settle.TotalSeconds);

            Assert.IsFalse(keeper.IsPreparing(page));
            Assert.IsTrue(PageKeeper.IsAway(page));
        }

        [Test]
        public void APageThatNeverFillsIsHiddenAnywayTest()
        {
            preloader.Tick(true);
            var page = kept.Get();

            Pass(PagePreloader.FillLimit.TotalSeconds);

            Assert.IsTrue(PageKeeper.IsAway(page));
        }

        [Test]
        public void GoingThereShowsThePreparedPageAsItIsTest()
        {
            preloader.Tick(true);
            var page = kept.Get();
            var slot = Slot(page);

            keeper.Page = kept.Get();
            filled = true;
            Pass(1);
            Pass(PagePreloader.FillLimit.TotalSeconds);

            Assert.AreEqual(1, built);
            Assert.AreSame(slot, Slot(page), "it is not mounted again");
            Assert.AreEqual(Visibility.Visible, slot.Visibility);
            Assert.AreEqual(1, slot.Opacity);
            Assert.IsTrue(slot.IsHitTestVisible);
            Assert.IsFalse(PageKeeper.IsAway(page));
            Assert.IsFalse(RefusesFocus(page));
        }

        [Test]
        public void APreparedPageFadesInOverTheOneOnScreenTest()
        {
            var animations = PageFade.Animates;
            PageFade.Animates = () => true;
            try
            {
                var library = new ContentControl();
                PageKeeper.SetKeep(library, true);
                keeper.Page = library;
                Lay();
                preloader.Tick(true);
                var page = kept.Get();
                Lay();

                // What the program does on a click.
                PageFade.Prepare(page);
                keeper.Page = page;
                PageFade.Play(page);

                Assert.AreEqual(Visibility.Visible, Slot(library).Visibility, "no frame without a page");
                Assert.Greater(Panel.GetZIndex(Slot(page)), Panel.GetZIndex(Slot(library)));
                var until = DateTime.Now.AddSeconds(10);
                while (!PageKeeper.IsAway(library) && DateTime.Now < until)
                {
                    Pump();
                    Thread.Sleep(5);
                }

                Assert.IsTrue(PageKeeper.IsAway(library));
                Assert.AreEqual(1, Slot(page).Opacity);
                Assert.AreEqual(1, page.Opacity);
                Assert.IsTrue(Slot(page).IsHitTestVisible);
            }
            finally
            {
                PageFade.Animates = animations;
            }
        }

        private void Lay()
        {
            keeper.Measure(new Size(800, 600));
            keeper.Arrange(new Rect(0, 0, 800, 600));
            keeper.UpdateLayout();
        }

        [Test]
        public void NothingIsBuiltWhileTheProgramOrTheUserIsBusyTest()
        {
            preloader.Tick(false);
            allowed = false;
            preloader.Tick(true);
            allowed = true;
            preloader.NoteInput();
            Pass(PagePreloader.QuietInput.TotalSeconds - 0.5);
            Assert.AreEqual(0, built);

            Pass(0.5);
            Assert.AreEqual(1, built);
        }

        [Test]
        public void ItIsNotBuiltUntilItsDataAnswerTest()
        {
            var ready = false;
            preloader.Ready = () => ready;
            preloader.Tick(true);
            Pass(1);
            Assert.AreEqual(0, built);

            ready = true;
            Pass(1);
            Assert.AreEqual(1, built);

            // Not asked again while it fills.
            ready = false;
            Pass(1);
            Assert.IsTrue(keeper.IsPreparing(kept.Get()));
        }

        [Test]
        public void AGameThatStartsStopsTheFillingAtOnceTest()
        {
            preloader.Tick(true);
            var page = kept.Get();

            allowed = false;
            Pass(0.5);

            Assert.IsTrue(PageKeeper.IsAway(page));
        }

        [Test]
        public void APageAskedForWhileItFillsIsNotHiddenTest()
        {
            var asked = false;
            preloader.Wanted = () => asked;
            preloader.Tick(true);
            var page = kept.Get();

            // The click: the tab is the page's now, so nothing is allowed to be built ahead any more.
            asked = true;
            allowed = false;
            Pass(0.5);
            Pass(PagePreloader.FillLimit.TotalSeconds);
            Assert.IsTrue(keeper.IsPreparing(page), "it is waited for: hidden it would never fill");

            // Left before it was ever shown: it goes on as any other being built ahead.
            asked = false;
            allowed = true;
            filled = true;
            Pass(0.5);
            Pass(PagePreloader.Settle.TotalSeconds);
            Assert.IsTrue(PageKeeper.IsAway(page));
        }

        [Test]
        public void ChangedDataBuildsItAgainOnceTheChangesStopTest()
        {
            preloader.Tick(true);
            Pass(PagePreloader.FillLimit.TotalSeconds);

            kept.Invalidate();
            Pump();
            Assert.AreEqual(0, keeper.Children.Count, "old data is not kept");

            Pass(PagePreloader.QuietData.TotalSeconds - 1);
            kept.Invalidate();
            Pass(PagePreloader.QuietData.TotalSeconds - 1);
            Assert.AreEqual(1, built, "it is still changing");

            Pass(1);
            Assert.AreEqual(2, built);
            Assert.IsTrue(keeper.IsPreparing(kept.Get()));
        }

        [Test]
        public void DataThatChangesWhileItFillsThrowsItAwayTest()
        {
            preloader.Tick(true);
            var page = kept.Get();

            kept.Invalidate();
            Pump();
            Pass(1);

            Assert.AreEqual(0, keeper.Children.Count);
            Assert.IsNull(page.Parent);
            Pass(PagePreloader.BetweenBuilds.TotalSeconds);
            Assert.AreEqual(2, built);
        }

        [Test]
        public void AnExpiredPageIsBuiltAgainTest()
        {
            preloader.Tick(true);
            Pass(PagePreloader.FillLimit.TotalSeconds);
            Assert.IsTrue(kept.IsCurrent);

            Pass(TimeSpan.FromMinutes(10).TotalSeconds);

            Assert.AreEqual(2, built);
            Assert.AreEqual(1, keeper.Children.Count);
        }
    }
}
