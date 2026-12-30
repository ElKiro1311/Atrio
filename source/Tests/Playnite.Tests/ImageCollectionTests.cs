using NUnit.Framework;
using Playnite.Database;
using Playnite.SDK.Models;
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;

namespace Playnite.Tests
{
    [TestFixture]
    public class ImageCollectionTests
    {
        private static void Collect()
        {
            var method = typeof(ImageSourceManager).GetMethod("Collect", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(method);
            method.Invoke(null, null);
        }

        private static void CancelCollectionTimer()
        {
            var field = typeof(ImageSourceManager).GetField("quietTimer", BindingFlags.NonPublic | BindingFlags.Static);
            (field?.GetValue(null) as Timer)?.Change(Timeout.Infinite, Timeout.Infinite);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference MakeGarbage()
        {
            return new WeakReference(new byte[1024]);
        }

        [Test]
        public void DroppedPicturesAreNotCollectedWhileAGameIsStartingTest()
        {
            var root = Path.Combine(Path.GetTempPath(), "atrio collect " + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            try
            {
                using (var db = new GameDatabase(root))
                {
                    db.OpenDatabase();
                    var game = new Game("Test game");
                    db.Games.Add(game);
                    game.IsLaunching = true;
                    ImageSourceManager.SetDatabase(db);
                    var dropped = MakeGarbage();
                    Assert.IsTrue(dropped.IsAlive);

                    Collect();

                    // Without the check the forced collection takes it away at once.
                    var waited = Stopwatch.StartNew();
                    while (dropped.IsAlive && waited.Elapsed < TimeSpan.FromSeconds(4))
                    {
                        Thread.Sleep(50);
                    }

                    Assert.IsTrue(dropped.IsAlive, "the pictures wait while a game is starting");

                    game.IsLaunching = false;
                    Collect();
                    waited.Restart();
                    while (dropped.IsAlive && waited.Elapsed < TimeSpan.FromSeconds(4))
                    {
                        Thread.Sleep(50);
                    }

                    Assert.IsFalse(dropped.IsAlive, "once the game has started the pictures are collected");
                }
            }
            finally
            {
                CancelCollectionTimer();
                try
                {
                    Directory.Delete(root, true);
                }
                catch (IOException)
                {
                }
            }
        }

        [Test]
        public void FilePathImageLoadCountsLoadedBytesTest()
        {
            var root = Path.Combine(Path.GetTempPath(), "atrio imgcount " + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            var path = Path.Combine(root, "sample.png");
            var loadedField = typeof(ImageSourceManager).GetField("loadedSinceCollection", BindingFlags.NonPublic | BindingFlags.Static);
            Assert.IsNotNull(loadedField);
            var previousLoaded = (long)loadedField.GetValue(null);
            try
            {
                using (var bitmap = new System.Drawing.Bitmap(16, 16))
                {
                    bitmap.Save(path, System.Drawing.Imaging.ImageFormat.Png);
                }

                loadedField.SetValue(null, 0L);
                var image = ImageSourceManager.GetImage(path, true);
                Assert.IsNotNull(image);

                var counted = (long)loadedField.GetValue(null);
                Assert.Greater(counted, 0L, "File.Exists path in ImageSourceManager.GetImage must call CountLoaded");
            }
            finally
            {
                ImageSourceManager.Cache.TryRemove(path);
                loadedField.SetValue(null, previousLoaded);
                CancelCollectionTimer();
                try
                {
                    Directory.Delete(root, true);
                }
                catch (IOException)
                {
                }
            }
        }
    }
}
