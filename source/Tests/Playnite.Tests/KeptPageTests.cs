using NUnit.Framework;
using Playnite.Atrio;
using System;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace Playnite.Tests
{
    [TestFixture]
    [Apartment(ApartmentState.STA)]
    public class KeptPageTests
    {
        private DateTime time;
        private int built;

        [SetUp]
        public void SetUp()
        {
            time = new DateTime(2026, 12, 25, 12, 0, 0);
            built = 0;
        }

        private KeptPage Create(Action duringBuild = null)
        {
            return new KeptPage(() =>
            {
                built++;
                duringBuild?.Invoke();
                return new ContentControl();
            }, TimeSpan.FromMinutes(10), () => time);
        }

        private static bool PumpUntil(Func<bool> done, int milliseconds = 10000)
        {
            var frame = new DispatcherFrame();
            var until = DateTime.Now.AddMilliseconds(milliseconds);
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(5), DispatcherPriority.Background,
                (_, __) => frame.Continue = !done() && DateTime.Now < until, Dispatcher.CurrentDispatcher);
            timer.Start();
            Dispatcher.PushFrame(frame);
            timer.Stop();
            return done();
        }

        [Test]
        public void TheSamePageComesBackWhileNothingChangedTest()
        {
            var kept = Create();

            var page = kept.Get();
            time = time.AddMinutes(9);

            Assert.AreSame(page, kept.Get());
            Assert.AreEqual(1, built);
            Assert.IsTrue(PageKeeper.GetKeep(page));
        }

        [Test]
        public void AChangeBuildsThePageAnewTest()
        {
            var kept = Create();
            var page = kept.Get();

            kept.Invalidate();
            kept.Invalidate();
            var next = kept.Get();

            Assert.AreNotSame(page, next);
            Assert.AreEqual(2, built);
            Assert.IsFalse(PageKeeper.GetKeep(page));
            Assert.IsTrue(PageKeeper.GetKeep(next));
            // What was waiting to let go of the old one must not touch the new one.
            PumpUntil(() => false, 100);
            Assert.AreSame(next, kept.Get());
            Assert.IsTrue(PageKeeper.GetKeep(next));
        }

        [Test]
        public void AChangeLetsGoOfTheHiddenPageWithoutWaitingForTheNextVisitTest()
        {
            var kept = Create();
            var keeper = new PageKeeper();
            var page = kept.Get();
            keeper.Page = page;
            keeper.Page = new ContentControl();

            // Notices of the library and of the files come from any thread.
            var other = new Thread(kept.Invalidate);
            other.Start();
            other.Join();

            Assert.IsTrue(PumpUntil(() => page.Parent == null));
            Assert.AreEqual(1, built, "nothing is built for a page nobody looks at");
        }

        [Test]
        public void AnotherDayAndAnOldPageBuildItAnewTest()
        {
            var kept = Create();
            var page = kept.Get();

            time = time.AddMinutes(10);
            var later = kept.Get();
            Assert.AreNotSame(page, later);

            time = new DateTime(2026, 12, 25, 23, 59, 0);
            later = kept.Get();
            time = new DateTime(2026, 12, 26, 0, 1, 0);
            Assert.AreNotSame(later, kept.Get());
        }

        [Test]
        public void AnotherColorBuildsThePageAnewTest()
        {
            object color = "blue";
            var kept = Create();
            kept.BuiltWith = () => color;
            var page = kept.Get();
            Assert.AreSame(page, kept.Get());

            color = "orange";
            var next = kept.Get();

            Assert.AreNotSame(page, next);
            Assert.AreSame(next, kept.Get());
        }

        [Test]
        public void AChangeWhileBuildingIsNotForgottenTest()
        {
            KeptPage kept = null;
            var change = true;
            kept = Create(() =>
            {
                if (change)
                {
                    change = false;
                    kept.Invalidate();
                }
            });

            var page = kept.Get();

            Assert.AreNotSame(page, kept.Get());
        }

        [Test]
        public void AChangeInTheFolderOfTheAddOnBuildsThePageAnewTest()
        {
            var folder = Path.Combine(TestContext.CurrentContext.TestDirectory, "kept-page-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(folder, "icons"));
            var kept = Create();
            try
            {
                kept.Watch(folder);
                var page = kept.Get();

                // Only reading writes these.
                File.WriteAllText(Path.Combine(folder, "addon.log"), "x");
                File.WriteAllText(Path.Combine(folder, "addon.log.bak"), "x");
                File.WriteAllText(Path.Combine(folder, "cache.db-shm"), "x");
                PumpUntil(() => false, 700);
                Assert.AreSame(page, kept.Get(), "logs and shared memory change nothing");

                File.WriteAllText(Path.Combine(folder, "icons", "new.png"), "x");
                Assert.IsTrue(PumpUntil(() => !PageKeeper.GetKeep(page)));
                var next = kept.Get();
                Assert.AreNotSame(page, next);

                PumpUntil(() => false, 700);
                next = kept.Get();
                File.WriteAllText(Path.Combine(folder, "cache.db-wal"), "x");
                Assert.IsTrue(PumpUntil(() => !PageKeeper.GetKeep(next)), "what the database has not yet written in itself");
            }
            finally
            {
                kept.Dispose();
                Directory.Delete(folder, true);
            }
        }

        [Test]
        public void AFolderTheAddOnMakesLaterIsWatchedTooTest()
        {
            var folder = Path.Combine(TestContext.CurrentContext.TestDirectory, "kept-page-" + Guid.NewGuid().ToString("N"));
            var kept = Create(() => Directory.CreateDirectory(folder));
            try
            {
                kept.Watch(folder);
                var page = kept.Get();

                File.WriteAllText(Path.Combine(folder, "config.json"), "{}");

                Assert.IsTrue(PumpUntil(() => !PageKeeper.GetKeep(page)));
            }
            finally
            {
                kept.Dispose();
                Directory.Delete(folder, true);
            }
        }
    }
}
