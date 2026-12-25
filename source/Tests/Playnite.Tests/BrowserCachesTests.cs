using NUnit.Framework;
using Playnite.Atrio;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace Playnite.Tests
{
    [TestFixture]
    public class BrowserCachesTests
    {
        /// <summary>Where the sessions, the permissions and the data of the sites live, and what else must stay.</summary>
        private static readonly string[] keptFiles =
        {
            @"Preferences",
            @"Network\Cookies",
            @"Local Storage\leveldb\000003.log",
            @"IndexedDB\https_store.example_0.indexeddb.leveldb\000003.log",
            @"Session Storage\000003.log",
            @"Service Worker\CacheStorage\index.txt",
            @"Service Worker\ScriptCache\index",
            @"Cache\Cache_Data\data_0"
        };

        private static readonly DateTime now = new DateTime(2027, 1, 15, 12, 0, 0, DateTimeKind.Utc);

        private string root;
        private string profile;

        private string Compiled => Path.Combine(profile, "Code Cache");

        private string Stamp => Path.Combine(profile, "atrio-limpieza.txt");

        [SetUp]
        public void SetUp()
        {
            root = Path.Combine(Path.GetTempPath(), "atrio tests áéíñ " + Guid.NewGuid().ToString("N"));
            profile = Path.Combine(root, "Default");
            foreach (var file in keptFiles)
            {
                Write(Path.Combine(profile, file), file);
            }
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }

        private static void Write(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text);
        }

        private void WriteCompiled(string folder = null)
        {
            folder = folder ?? Compiled;
            for (var i = 0; i < 50; i++)
            {
                Write(Path.Combine(folder, "js", i.ToString("x16") + "_0"), "code");
            }

            Write(Path.Combine(folder, "js", "index-dir", "the-real-index"), "index");
            Write(Path.Combine(folder, "wasm", "index"), "index");
        }

        private string[] Aside()
        {
            return Directory.GetDirectories(profile, "*.atrio-old-*");
        }

        /// <summary>Without the wait for Atrio to be open.</summary>
        private static Thread Clean(string folder, DateTime when, bool pagesToo = false)
        {
            return BrowserCaches.Clean(folder, when, pagesToo, TimeSpan.Zero);
        }

        private static void Finish(Thread deletion)
        {
            Assert.IsNotNull(deletion);
            Assert.IsTrue(deletion.Join(TimeSpan.FromMinutes(2)), "The deletion didn't end.");
        }

        private void AssertKept()
        {
            foreach (var file in keptFiles)
            {
                Assert.AreEqual(file, File.ReadAllText(Path.Combine(profile, file)), file);
            }
        }

        [Test]
        public void OnlyTheCompiledPagesGoTest()
        {
            WriteCompiled();

            var deletion = Clean(profile, now);

            Assert.IsFalse(Directory.Exists(Compiled), "It has to be out of the way before the browser starts.");
            Finish(deletion);
            Assert.AreEqual(0, Aside().Length);
            Assert.AreEqual(now, DateTime.Parse(File.ReadAllText(Stamp), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
            AssertKept();
        }

        [Test]
        public void CacheOfPagesGoesWhereItHasNoCapTest()
        {
            WriteCompiled();
            var pages = Path.Combine(profile, "Cache");

            Finish(Clean(profile, now, true));

            Assert.IsFalse(Directory.Exists(pages));
            Assert.IsFalse(Directory.Exists(Compiled));
            Assert.AreEqual(0, Directory.GetDirectories(profile, "*.atrio-old-*").Length);
            foreach (var file in keptFiles.Where(a => !a.StartsWith(@"Cache\", StringComparison.Ordinal)))
            {
                Assert.AreEqual(file, File.ReadAllText(Path.Combine(profile, file)), file);
            }

            // Without compiled pages there's still the cache of pages to throw away, when its time comes.
            Write(Path.Combine(pages, "Cache_Data", "data_0"), "page");
            Assert.IsNull(Clean(profile, now.AddDays(1), true));
            Finish(Clean(profile, now + BrowserCaches.CleanEvery, true));
            Assert.IsFalse(Directory.Exists(pages));
        }

        [Test]
        public void DeletionWaitsForAtrioToBeOpenTest()
        {
            WriteCompiled();

            var deletion = BrowserCaches.Clean(profile, now);

            Assert.IsFalse(Directory.Exists(Compiled), "Setting aside doesn't wait.");
            // Asked while it's sure to be alive, waiting for Atrio to open: of an ended thread .NET doesn't tell.
            Assert.IsTrue(deletion.IsBackground, "Closing can't wait for it.");
            Assert.IsFalse(deletion.Join(TimeSpan.FromSeconds(2)), "The deletion started while things were opening.");
            Assert.AreEqual(52, Directory.GetFiles(Aside().Single(), "*", SearchOption.AllDirectories).Length);

            // As when Atrio closes before: the next start finishes it.
            Finish(Clean(profile, now));
            Assert.AreEqual(0, Aside().Length);
        }

        [Test]
        public void OnlyEveryFewDaysTest()
        {
            WriteCompiled();
            Finish(Clean(profile, now));
            WriteCompiled();

            Assert.IsNull(Clean(profile, now + BrowserCaches.CleanEvery - TimeSpan.FromMinutes(1)));
            Assert.IsTrue(File.Exists(Path.Combine(Compiled, "wasm", "index")));

            Finish(Clean(profile, now + BrowserCaches.CleanEvery));
            Assert.IsFalse(Directory.Exists(Compiled));
            AssertKept();
        }

        [TestCase("")]
        [TestCase("not a date")]
        [TestCase("2030-01-01T00:00:00.0000000Z")]
        public void BrokenOrFutureDateCleansTest(string written)
        {
            WriteCompiled();
            File.WriteAllText(Stamp, written);

            Finish(Clean(profile, now));

            Assert.IsFalse(Directory.Exists(Compiled));
        }

        [Test]
        public void ClockALittleBehindDoesNotCleanTest()
        {
            WriteCompiled();
            File.WriteAllText(Stamp, now.AddHours(3).ToString("o", CultureInfo.InvariantCulture));

            Assert.IsNull(Clean(profile, now));
            Assert.IsTrue(Directory.Exists(Compiled));
        }

        [Test]
        public void WhatStayedHalfwayIsDeletedTheNextTimeTest()
        {
            var half = Path.Combine(profile, "Code Cache.atrio-old-1");
            var other = Path.Combine(profile, "Cache.atrio-old-2");
            WriteCompiled(half);
            WriteCompiled(other);
            WriteCompiled();
            File.WriteAllText(Stamp, now.ToString("o", CultureInfo.InvariantCulture));

            Finish(Clean(profile, now));

            Assert.AreEqual(0, Aside().Length);
            Assert.IsTrue(File.Exists(Path.Combine(Compiled, "wasm", "index")), "It wasn't time for the one in use.");
            AssertKept();
        }

        [Test]
        public void FolderInUseStaysUntilTheNextTimeTest()
        {
            WriteCompiled();

            // As a browser still closing holds them: others may read, write and even delete the file.
            using (new FileStream(Path.Combine(Compiled, "wasm", "index"), FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete))
            {
                Assert.IsNull(Clean(profile, now));
                Assert.AreEqual(52, Directory.GetFiles(Compiled, "*", SearchOption.AllDirectories).Length);
                Assert.IsFalse(File.Exists(Stamp), "It has to try again the next time.");
            }

            Finish(Clean(profile, now));
            Assert.IsFalse(Directory.Exists(Compiled));
        }

        [Test]
        public void FileInUseDoesNotKeepTheOthersTest()
        {
            var half = Path.Combine(profile, "Code Cache.atrio-old-1");
            WriteCompiled(half);
            var held = Path.Combine(half, "js", 7.ToString("x16") + "_0");

            using (new FileStream(held, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                Finish(Clean(profile, now));
                CollectionAssert.AreEqual(new[] { held }, Directory.GetFiles(half, "*", SearchOption.AllDirectories));
            }

            Finish(Clean(profile, now));
            Assert.AreEqual(0, Aside().Length);
        }

        [Test]
        public void TwoAtOnceTest()
        {
            WriteCompiled();
            var first = Clean(profile, now);
            var second = Clean(profile, now);

            Finish(first);
            second?.Join();
            Assert.AreEqual(0, Aside().Length);
            AssertKept();
        }

        [TestCase(@"Code Cache\js\elsewhere")]
        [TestCase(@"Code Cache")]
        public void WhatALinkPointsToStaysTest(string link)
        {
            var outside = Path.Combine(root, "outside");
            Write(Path.Combine(outside, "mine.txt"), "mine");
            var path = Path.Combine(profile, link);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var made = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{path}\" \"{outside}\"")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true
            });
            made.WaitForExit();
            Assert.AreEqual("mine", File.ReadAllText(Path.Combine(path, "mine.txt")), "The link wasn't made.");

            Finish(Clean(profile, now));

            Assert.AreEqual(0, Aside().Length);
            Assert.AreEqual("mine", File.ReadAllText(Path.Combine(outside, "mine.txt")));
        }

        [Test]
        public void NothingToCleanTest()
        {
            Assert.IsNull(Clean(profile, now));
            Assert.IsFalse(File.Exists(Stamp));

            var missing = Path.Combine(root, "missing", "Default");
            Assert.IsNull(Clean(missing, now));
            Assert.IsFalse(Directory.Exists(missing));
            Assert.IsNull(Clean("", now));
            Assert.IsNull(Clean(null, now));
            AssertKept();
        }
    }
}
