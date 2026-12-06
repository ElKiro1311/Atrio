using NUnit.Framework;
using Playnite.Atrio;
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Playnite.Tests
{
    [TestFixture]
    public class OptiScalerTransactionsTests
    {
        private string root;
        private string folder;

        [SetUp]
        public void SetUp()
        {
            root = Path.Combine(Path.GetTempPath(), $"atrio-transactions-{Guid.NewGuid():N}");
            folder = Path.Combine(root, "install-transactions");
            Directory.CreateDirectory(folder);
            OptiScalerTransactions.TestFolder = folder;
            OptiScalerClient.TestRoot = Path.Combine(root, "client");
            OptiScalerClient.ForgetState();
        }

        [TearDown]
        public void TearDown()
        {
            OptiScalerTransactions.TestFolder = null;
            OptiScalerClient.TestRoot = null;
            OptiScalerClient.ForgetState();
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal);
            }

            Directory.Delete(root, true);
        }

        /// <summary>A folder like the ones of the client: the copy of a game's file, read-only like its original.</summary>
        private string MakeTransaction(DateTime madeUtc)
        {
            var name = Guid.NewGuid().ToString("N");
            var path = Path.Combine(folder, name);
            var inner = Path.Combine(path, "Engine", "Binaries");
            Directory.CreateDirectory(inner);
            var file = Path.Combine(inner, "libxess.dll");
            File.WriteAllBytes(file, new byte[4096]);
            File.SetAttributes(file, FileAttributes.ReadOnly);
            SetTimes(path, madeUtc);
            return name;
        }

        private static void SetTimes(string path, DateTime utc)
        {
            Directory.SetCreationTimeUtc(path, utc);
            Directory.SetLastWriteTimeUtc(path, utc);
        }

        [Test]
        public void IsDueTest()
        {
            var now = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
            Assert.IsTrue(OptiScalerTransactions.IsDue(null, now));
            Assert.IsFalse(OptiScalerTransactions.IsDue(now.AddHours(-23), now));
            Assert.IsTrue(OptiScalerTransactions.IsDue(now.AddHours(-24), now));
            Assert.IsTrue(OptiScalerTransactions.IsDue(now.AddHours(2), now), "The clock went back.");
        }

        [Test]
        public void CleanTest()
        {
            var now = DateTime.UtcNow;
            var old = MakeTransaction(now.AddDays(-3));
            var recent = MakeTransaction(now.AddHours(-1));
            var notTheClients = Path.Combine(folder, "keep-me");
            Directory.CreateDirectory(notTheClients);
            SetTimes(notTheClients, now.AddDays(-30));

            var result = OptiScalerTransactions.Clean(now, OptiScalerTransactions.MinimumAge);
            Assert.AreEqual(1, result.Deleted);
            Assert.AreEqual(4096, result.Bytes);
            Assert.AreEqual(1, result.Recent);
            Assert.AreEqual(0, result.Failed);
            Assert.IsFalse(Directory.Exists(Path.Combine(folder, old)), "Its read-only copy doesn't stop it.");
            Assert.IsTrue(Directory.Exists(Path.Combine(folder, recent)), "It may belong to an install going on.");
            Assert.IsTrue(Directory.Exists(notTheClients), "Only the folders of the client.");
        }

        [Test]
        public void LinksAreNotFollowedTest()
        {
            var outside = Path.Combine(root, "game");
            Directory.CreateDirectory(outside);
            var precious = Path.Combine(outside, "game.dll");
            File.WriteAllBytes(precious, new byte[100]);
            File.SetAttributes(precious, FileAttributes.ReadOnly);
            var made = DateTime.UtcNow.AddDays(-2);
            var name = MakeTransaction(made);
            if (!MakeJunction(Path.Combine(folder, name, "link"), outside))
            {
                Assert.Ignore("No junction could be made here.");
            }

            SetTimes(Path.Combine(folder, name), made);
            var result = OptiScalerTransactions.Clean(DateTime.UtcNow, OptiScalerTransactions.MinimumAge);
            Assert.AreEqual(1, result.Deleted);
            Assert.AreEqual(4096, result.Bytes, "What is behind the link isn't counted.");
            Assert.IsFalse(Directory.Exists(Path.Combine(folder, name)));
            Assert.IsTrue(File.Exists(precious), "What the link points to stays.");
            Assert.IsTrue(File.GetAttributes(precious).HasFlag(FileAttributes.ReadOnly), "Untouched, also its read-only mark.");

            // A link right in there, named like a folder of the client: only the link goes.
            var topLink = Guid.NewGuid().ToString("N");
            Assert.IsTrue(MakeJunction(Path.Combine(folder, topLink), outside));
            var direct = OptiScalerTransactions.Delete(new[] { topLink });
            Assert.AreEqual(1, direct.Deleted);
            Assert.AreEqual(0, direct.Bytes);
            Assert.IsFalse(Directory.Exists(Path.Combine(folder, topLink)));
            Assert.IsTrue(File.Exists(precious));
        }

        private static bool MakeJunction(string link, string target)
        {
            using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{target}\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            }))
            {
                mklink.WaitForExit();
            }

            return Directory.Exists(link);
        }

        [Test]
        public void AfterAnInstallTest()
        {
            var earlier = MakeTransaction(DateTime.UtcNow);
            var before = OptiScalerTransactions.List();
            var leftByInstall = MakeTransaction(DateTime.UtcNow);
            var left = OptiScalerTransactions.List();
            left.ExceptWith(before);
            CollectionAssert.AreEquivalent(new[] { leftByInstall }, left);

            // Whatever its age; never a name that isn't the client's (this one leads out, to a folder that exists), nor one
            // that isn't there.
            var outside = Path.Combine(root, "game");
            Directory.CreateDirectory(outside);
            var precious = Path.Combine(outside, "game.dll");
            File.WriteAllBytes(precious, new byte[100]);
            var result = OptiScalerTransactions.Delete(left.Concat(new[] { @"..\game", Guid.NewGuid().ToString("N") }));
            Assert.AreEqual(1, result.Deleted);
            Assert.AreEqual(0, result.Failed);
            Assert.IsFalse(Directory.Exists(Path.Combine(folder, leftByInstall)));
            Assert.IsTrue(Directory.Exists(Path.Combine(folder, earlier)), "It was there before: it may be another install's.");
            Assert.IsTrue(File.Exists(precious), "A name that leads out of the folder is never followed.");
        }

        [Test]
        public void OnceADayTest()
        {
            var now = DateTime.UtcNow;
            var old = MakeTransaction(now.AddDays(-2));
            Assert.IsNull(OptiScalerTransactions.CleanIfDue(now, () => true), "A client is running: nothing is touched.");
            Assert.IsTrue(Directory.Exists(Path.Combine(folder, old)));
            Assert.IsNull(OptiScalerClient.GetTransactionsCleaned(), "Nor is the day written down: it looks again in an hour.");

            Assert.AreEqual(1, OptiScalerTransactions.CleanIfDue(now, () => false).Deleted);
            OptiScalerClient.ForgetState();
            Assert.AreEqual(now, OptiScalerClient.GetTransactionsCleaned(), "The day is kept in Atrio's data.");

            var again = MakeTransaction(now.AddDays(-2));
            Assert.IsNull(OptiScalerTransactions.CleanIfDue(now.AddHours(5), () => false), "Once a day.");
            Assert.IsTrue(Directory.Exists(Path.Combine(folder, again)));
            Assert.AreEqual(1, OptiScalerTransactions.CleanIfDue(now.AddHours(24), () => false).Deleted);

            Directory.Delete(folder);
            Assert.IsNull(OptiScalerTransactions.CleanIfDue(now.AddDays(3), () => false), "Without the folder there's nothing to do.");
        }
    }
}
