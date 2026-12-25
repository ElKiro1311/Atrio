using NUnit.Framework;
using Playnite;
using Playnite.Atrio;
using Playnite.Common;
using Playnite.Database;
using Playnite.Settings;
using SqlNado;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Playnite.Tests
{
    [TestFixture]
    public class ThumbnailCacheTests
    {
        private string root;
        private string cachePath;

        [SetUp]
        public void SetUp()
        {
            root = Path.Combine(Path.GetTempPath(), "atrio thumbnails áéíñ " + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(root);
            cachePath = Path.Combine(root, "data", "cache", "library-images.db");
            ThumbnailCache.Reset();
            ThumbnailCache.TestPath = null;
            ThumbnailCache.LimitBytes = ThumbnailCache.DefaultLimitBytes;
        }

        [TearDown]
        public void TearDown()
        {
            ThumbnailCache.Reset();
            ThumbnailCache.TestPath = null;
            ThumbnailCache.LimitBytes = ThumbnailCache.DefaultLimitBytes;
            try
            {
                if (Directory.Exists(root))
                {
                    Directory.Delete(root, true);
                }
            }
            catch
            {
            }
        }

        private static BitmapSource Noise(int width, int height, int seed, byte alpha = 255)
        {
            var random = new Random(seed);
            var stride = width * 4;
            var pixels = new byte[stride * height];
            random.NextBytes(pixels);
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i + 3] = alpha;
            }

            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
            image.Freeze();
            return image;
        }

        private static BitmapSource OpaqueNoise(int width, int height, int seed)
        {
            var random = new Random(seed);
            var stride = width * 4;
            var pixels = new byte[stride * height];
            random.NextBytes(pixels);
            var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
            image.Freeze();
            return image;
        }

        private static void SavePng(BitmapSource image, string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var stream = File.Create(path))
            {
                encoder.Save(stream);
            }
        }

        private static byte[] PngBytes(BitmapSource image)
        {
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using (var stream = new MemoryStream())
            {
                encoder.Save(stream);
                return stream.ToArray();
            }
        }

        private static byte[] BgraPixels(BitmapSource image)
        {
            var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
            var stride = converted.PixelWidth * 4;
            var pixels = new byte[stride * converted.PixelHeight];
            converted.CopyPixels(pixels, stride, 0);
            return pixels;
        }

        private static void AssertSamePixels(BitmapSource expected, BitmapSource actual)
        {
            Assert.IsNotNull(actual);
            Assert.AreEqual(expected.PixelWidth, actual.PixelWidth);
            Assert.AreEqual(expected.PixelHeight, actual.PixelHeight);
            CollectionAssert.AreEqual(BgraPixels(expected), BgraPixels(actual));
        }

        private static string Base64Text(string base64)
        {
            return System.Text.Encoding.ASCII.GetString(Convert.FromBase64String(base64));
        }

        private static bool WaitFor(Func<bool> condition, TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (condition())
                {
                    return true;
                }

                Thread.Sleep(25);
            }

            return condition();
        }

        [Test]
        public void CopyIsKeyedByFileDateLengthSizeAndScalingTest()
        {
            var properties = new BitmapLoadProperties(64, 0, new DpiScale(1, 1), ImageLoadScaling.BitmapDotNet);
            var when = new DateTime(2027, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            var original = ThumbnailCache.MakeKey(@"D:\juegos\uno.png", when, 1234, properties);

            Assert.AreNotEqual(original, ThumbnailCache.MakeKey(@"D:\juegos\dos.png", when, 1234, properties));
            Assert.AreNotEqual(original, ThumbnailCache.MakeKey(@"D:\juegos\uno.png", when.AddSeconds(1), 1234, properties));
            Assert.AreNotEqual(original, ThumbnailCache.MakeKey(@"D:\juegos\uno.png", when, 1235, properties));
            Assert.AreNotEqual(original, ThumbnailCache.MakeKey(@"D:\juegos\uno.png", when, 1234,
                new BitmapLoadProperties(32, 0, new DpiScale(1, 1), ImageLoadScaling.BitmapDotNet)));
            Assert.AreNotEqual(original, ThumbnailCache.MakeKey(@"D:\juegos\uno.png", when, 1234,
                new BitmapLoadProperties(64, 0, new DpiScale(1, 1), ImageLoadScaling.Custom)));
            Assert.AreNotEqual(original, ThumbnailCache.MakeKey(@"D:\juegos\uno.png", when, 1234,
                new BitmapLoadProperties(64, 0, new DpiScale(1.5, 1.5), ImageLoadScaling.BitmapDotNet)));
            Assert.AreEqual(original, ThumbnailCache.MakeKey(@"D:\juegos\uno.png", when, 1234,
                new BitmapLoadProperties(64, 0, new DpiScale(1, 1), ImageLoadScaling.BitmapDotNet)));
        }

        [Test]
        public void CoverChangeIsSeenAtOnceTest()
        {
            var firstFile = Path.Combine(root, "first.png");
            var secondFile = Path.Combine(root, "second.png");
            var firstImage = Noise(200, 120, 1);
            var secondImage = Noise(200, 120, 2);
            SavePng(firstImage, firstFile);
            SavePng(secondImage, secondFile);

            ThumbnailCache.TestPath = cachePath;
            var properties = new BitmapLoadProperties(64, 0, new DpiScale(1, 1), ImageLoadScaling.BitmapDotNet);
            using (var temp = TempDirectory.Create())
            using (var db = new GameDatabase(temp.TempPath))
            {
                db.OpenDatabase();
                var dbPath = db.AddFile(firstFile, Guid.NewGuid(), true, CancellationToken.None);
                ImageSourceManager.SetDatabase(db);

                ImageSourceManager.Cache.Clear();
                var first = ImageSourceManager.GetImage(dbPath, true, properties);
                Assert.AreEqual(64, first.PixelWidth);
                Assert.IsTrue(ThumbnailCache.WaitIdle(TimeSpan.FromSeconds(10)), "The small copy wasn't written.");
                Assert.IsTrue(File.Exists(cachePath), "No store file was made.");

                // Another run: the memory is empty and the copy comes from the file. It has to be put there
                // without asking for it again: remove the original and the saved copy is still shown.
                ThumbnailCache.Reset();
                ImageSourceManager.Cache.Clear();
                var fromDisk = ImageSourceManager.GetImage(dbPath, true, properties);
                AssertSamePixels(first, fromDisk);

                // A new picture under the same name: the date and length change, and it is shown at once.
                var fullPath = db.GetFullFilePath(dbPath);
                File.Copy(secondFile, fullPath, true);
                File.SetLastWriteTimeUtc(fullPath, DateTime.UtcNow.AddMinutes(5));
                ImageSourceManager.Cache.Clear();
                var changed = ImageSourceManager.GetImage(dbPath, true, properties);
                Assert.AreEqual(64, changed.PixelWidth);
                Assert.IsFalse(BgraPixels(first).SequenceEqual(BgraPixels(changed)), "The old cover was still shown.");
                var expected = BitmapExtensions.BitmapFromFile(fullPath, properties);
                AssertSamePixels(expected, changed);
                ThumbnailCache.WaitIdle(TimeSpan.FromSeconds(10));
            }
        }

        [Test]
        public void SizeAndScalingHaveTheirOwnCopiesTest()
        {
            var file = Path.Combine(root, "cover.png");
            SavePng(Noise(200, 120, 3, 128), file);

            ThumbnailCache.TestPath = cachePath;
            var wide = new BitmapLoadProperties(64, 0, new DpiScale(1, 1), ImageLoadScaling.BitmapDotNet);
            var narrow = new BitmapLoadProperties(32, 0, new DpiScale(1, 1), ImageLoadScaling.BitmapDotNet);
            using (var temp = TempDirectory.Create())
            using (var db = new GameDatabase(temp.TempPath))
            {
                db.OpenDatabase();
                var dbPath = db.AddFile(file, Guid.NewGuid(), true, CancellationToken.None);
                ImageSourceManager.SetDatabase(db);

                ImageSourceManager.Cache.Clear();
                Assert.AreEqual(64, ImageSourceManager.GetImage(dbPath, true, wide).PixelWidth);
                Assert.AreEqual(32, ImageSourceManager.GetImage(dbPath, true, narrow).PixelWidth);
                Assert.IsTrue(ThumbnailCache.WaitIdle(TimeSpan.FromSeconds(10)));

                ThumbnailCache.Reset();
                ImageSourceManager.Cache.Clear();
                Assert.AreEqual(64, ImageSourceManager.GetImage(dbPath, true, wide).PixelWidth);
                ImageSourceManager.Cache.Clear();
                Assert.AreEqual(32, ImageSourceManager.GetImage(dbPath, true, narrow).PixelWidth);
            }
        }

        [Test]
        public void OnlyLibraryImagesAskedForASizeAreKeptTest()
        {
            var file = Path.Combine(root, "cover.png");
            SavePng(Noise(200, 120, 4), file);

            ThumbnailCache.TestPath = cachePath;
            var sized = new BitmapLoadProperties(64, 0, new DpiScale(1, 1), ImageLoadScaling.BitmapDotNet);
            using (var temp = TempDirectory.Create())
            using (var db = new GameDatabase(temp.TempPath))
            {
                db.OpenDatabase();
                var dbPath = db.AddFile(file, Guid.NewGuid(), true, CancellationToken.None);
                ImageSourceManager.SetDatabase(db);

                // Backgrounds and everything that doesn't ask for a size (cached false here) is read as before.
                ImageSourceManager.Cache.Clear();
                Assert.IsNotNull(ImageSourceManager.GetImage(dbPath, false, sized));
                ThumbnailCache.WaitIdle(TimeSpan.FromSeconds(2));
                Assert.IsFalse(File.Exists(cachePath), "A background or a program resource went into the store.");

                ImageSourceManager.Cache.Clear();
                Assert.IsNotNull(ImageSourceManager.GetImage(dbPath, true));
                ThumbnailCache.WaitIdle(TimeSpan.FromSeconds(2));
                Assert.IsFalse(File.Exists(cachePath), "A picture with no size asked for went into the store.");

                // A cover asked for at the grid size does.
                ImageSourceManager.Cache.Clear();
                Assert.IsNotNull(ImageSourceManager.GetImage(dbPath, true, sized));
                Assert.IsTrue(ThumbnailCache.WaitIdle(TimeSpan.FromSeconds(10)));
                Assert.IsTrue(File.Exists(cachePath));
            }
        }

        [Test]
        public void SpaceCapRemovesLeastRecentlyUsedTest()
        {
            var image = Noise(96, 96, 5);
            var size = 96 * 96 * 4;
            var limit = (long)(size * 3.3);
            var now = new DateTime(2027, 3, 1, 12, 0, 0, DateTimeKind.Utc);
            var path = Path.Combine(root, "cap", "library-images.db");

            using (var store = new ThumbnailCacheStore(path, limit, () => now))
            {
                store.Put("A", image);
                Assert.IsTrue(store.WaitIdle(TimeSpan.FromSeconds(10)));
                now = now.AddMinutes(1);
                store.Put("B", image);
                Assert.IsTrue(store.WaitIdle(TimeSpan.FromSeconds(10)));
                now = now.AddMinutes(1);
                store.Put("C", image);
                Assert.IsTrue(store.WaitIdle(TimeSpan.FromSeconds(10)));
                Assert.IsTrue(store.IsAvailable);

                // A is used now: B and C are older even though D comes after.
                now = now.AddMinutes(1);
                Assert.IsTrue(store.TryGet("A", out var touched));
                AssertSamePixels(image, touched);
                Assert.IsTrue(store.WaitIdle(TimeSpan.FromSeconds(10)));

                now = now.AddMinutes(1);
                store.Put("D", image);
                Assert.IsTrue(store.WaitIdle(TimeSpan.FromSeconds(10)));
                Assert.IsTrue(store.IsAvailable);
                Assert.LessOrEqual(store.TotalBytes, limit);

                Assert.IsTrue(store.TryGet("A", out _), "The recently used copy was thrown away.");
                Assert.IsTrue(store.TryGet("D", out _), "The newest copy was thrown away.");
                Assert.IsFalse(store.TryGet("B", out _), "The oldest copy stayed after the cap.");
                Assert.IsFalse(store.TryGet("C", out _), "The second oldest copy stayed after the cap.");
                Assert.IsTrue(store.WaitIdle(TimeSpan.FromSeconds(10)));
                var fileSize = new FileInfo(path).Length;
                Assert.LessOrEqual(fileSize, limit + 64 * 1024, "The store file grew past the cap.");
            }
        }

        [Test]
        public void BrokenStoreFallsBackAndIsRebuiltTest()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(cachePath));
            File.WriteAllBytes(cachePath, new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11, 12, 13, 14, 15, 16 });
            var image = Noise(64, 48, 6);

            using (var store = new ThumbnailCacheStore(cachePath, 1024 * 1024))
            {
                Assert.IsFalse(store.TryGet("k", out _));
                store.Put("k", image);

                Assert.IsTrue(WaitFor(() => store.IsAvailable, TimeSpan.FromSeconds(5)), "The broken store wasn't replaced.");
                store.Put("k", image);
                Assert.IsTrue(store.WaitIdle(TimeSpan.FromSeconds(10)));
                Assert.IsTrue(store.TryGet("k", out var got));
                AssertSamePixels(image, got);
            }
        }

        [Test]
        public void TwoStoresOnTheSameFileTest()
        {
            var image = Noise(64, 48, 7);
            using (var one = new ThumbnailCacheStore(cachePath, 4 * 1024 * 1024))
            using (var two = new ThumbnailCacheStore(cachePath, 4 * 1024 * 1024))
            {
                one.Put("one-key", image);
                Assert.IsTrue(one.WaitIdle(TimeSpan.FromSeconds(10)));
                Assert.IsTrue(two.TryGet("one-key", out var seen), "The other program didn't see the copy.");

                var errors = new List<Exception>();
                var tasks = new[]
                {
                    Task.Run(() =>
                    {
                        try
                        {
                            for (var i = 0; i < 20; i++)
                            {
                                one.Put("one-" + i, image);
                            }

                            one.WaitIdle(TimeSpan.FromSeconds(20));
                        }
                        catch (Exception e)
                        {
                            lock (errors) { errors.Add(e); }
                        }
                    }),
                    Task.Run(() =>
                    {
                        try
                        {
                            for (var i = 0; i < 20; i++)
                            {
                                two.Put("two-" + i, image);
                            }

                            two.WaitIdle(TimeSpan.FromSeconds(20));
                        }
                        catch (Exception e)
                        {
                            lock (errors) { errors.Add(e); }
                        }
                    })
                };
                Task.WaitAll(tasks);
                Assert.IsEmpty(errors);
                Assert.IsTrue(one.IsAvailable);
                Assert.IsTrue(two.IsAvailable);
                Assert.Greater(one.TotalBytes, 0);
                Assert.IsTrue(one.WaitIdle(TimeSpan.FromSeconds(10)));
                Assert.IsTrue(two.WaitIdle(TimeSpan.FromSeconds(10)));

                two.Put("last-two", image);
                Assert.IsTrue(two.WaitIdle(TimeSpan.FromSeconds(10)));
                Assert.IsTrue(one.TryGet("last-two", out _), "The first program didn't see what the second wrote.");
                one.Put("last-one", image);
                Assert.IsTrue(one.WaitIdle(TimeSpan.FromSeconds(10)));
                Assert.IsTrue(two.TryGet("last-one", out _), "The second program didn't see what the first wrote.");
            }
        }

        [Test]
        public void UnwritableFolderKeepsWorkingTest()
        {
            var blocked = Path.Combine(root, "blocked");
            File.WriteAllText(blocked, "not a folder");
            var blockedPath = Path.Combine(blocked, "library-images.db");
            using (var store = new ThumbnailCacheStore(blockedPath, 1024 * 1024))
            {
                Assert.IsFalse(store.IsAvailable);
                Assert.IsFalse(store.TryGet("k", out _));
                store.Put("k", Noise(64, 48, 8));
                Thread.Sleep(400);
                Assert.IsFalse(store.IsAvailable);
            }
        }

        [Test]
        public void WebPAndAvifAreShrunkTest()
        {
            var webp = Convert.FromBase64String(
                "UklGRlwAAABXRUJQVlA4TFAAAAAvX8ARALkyRPQ/dhHR/4CiRpKUXpCw/tXu8xgJBCFD4YIBDLVt2zBum5EpPiKeoBIZqswDDCFA6VSKh9F8OM0Ppf0x/DVj/P/u+7/bx9NuAw==");
            var avif = Convert.FromBase64String(
                "AAAAIGZ0eXBhdmlmAAAAAGF2aWZtaWYxbWlhZk1BMUIAAADrbWV0YQAAAAAAAAAhaGRscgAAAAAAAAAAcGljdAAAAAAAAAAAAAAAAAAAAAAOcGl0bQAAAAAAAQAAAB5pbG9jAAAAAEQAAAEAAQAAAAEAAAETAAAASAAAAChpaW5mAAAAAAABAAAAGmluZmUCAAAAAAEAAGF2MDFDb2xvcgAAAABqaXBycAAAAEtpcGNvAAAAFGlzcGUAAAAAAAAAMAAAACQAAAAQcGl4aQAAAAADCAgIAAAADGF2MUOBAAwAAAAAE2NvbHJuY2x4AAEADQAGgAAAABdpcG1hAAAAAAAAAAEAAQQBAoMEAAAAUG1kYXQSAAoJGBVvjaICGg0IMjkcR4eF3dNNNMLFQQDPyMlDhuyJFj+9VTL6boV4c2/wUM0zHSTkgRMmrf1/UhzRIOe7NLXnchDd36g=");

            var webpSize = new BitmapLoadProperties(32, 0, null, ImageLoadScaling.BitmapDotNet);
            using (var stream = new MemoryStream(webp))
            {
                var image = BitmapExtensions.BitmapFromStream(stream, webpSize);
                Assert.IsNotNull(image);
                Assert.AreEqual(32, image.PixelWidth);
                Assert.Less(image.PixelHeight, 72);
            }

            var avifSize = new BitmapLoadProperties(0, 18, null, ImageLoadScaling.BitmapDotNet);
            using (var stream = new MemoryStream(avif))
            {
                var image = BitmapExtensions.BitmapFromStream(stream, avifSize);
                Assert.IsNotNull(image);
                Assert.AreEqual(18, image.PixelHeight);
                Assert.Less(image.PixelWidth, 48);
            }

            // And the small copy of a WebP of the library is kept too.
            var file = Path.Combine(root, "cover.webp");
            File.WriteAllBytes(file, webp);
            ThumbnailCache.TestPath = Path.Combine(root, "lib", "library-images.db");
            using (var temp = TempDirectory.Create())
            using (var db = new GameDatabase(temp.TempPath))
            {
                db.OpenDatabase();
                var dbPath = db.AddFile(file, Guid.NewGuid(), true, CancellationToken.None);
                ImageSourceManager.SetDatabase(db);
                ImageSourceManager.Cache.Clear();
                var first = ImageSourceManager.GetImage(dbPath, true, webpSize);
                Assert.AreEqual(32, first.PixelWidth);
                Assert.IsTrue(ThumbnailCache.WaitIdle(TimeSpan.FromSeconds(10)));
                Assert.IsTrue(File.Exists(ThumbnailCache.TestPath));
                ThumbnailCache.Reset();
                ImageSourceManager.Cache.Clear();
                var second = ImageSourceManager.GetImage(dbPath, true, webpSize);
                AssertSamePixels(first, second);
            }
        }

        [Test]
        public void SavedPicturesKeepPaintFormatsTest()
        {
            var path = Path.Combine(root, "formats", "library-images.db");
            using (var store = new ThumbnailCacheStore(path, 4 * 1024 * 1024))
            {
                store.Put("transparent", Noise(64, 48, 11, 128));
                store.Put("opaque", OpaqueNoise(64, 48, 12));
                Assert.IsTrue(store.WaitIdle(TimeSpan.FromSeconds(10)));
                Assert.IsTrue(store.TryGet("transparent", out var transparent));
                Assert.AreEqual(PixelFormats.Pbgra32, transparent.Format);
                Assert.IsTrue(store.TryGet("opaque", out var opaque));
                Assert.AreEqual(PixelFormats.Bgr32, opaque.Format);
            }

            using (var db = new SQLiteDatabase(path, SQLiteOpenOptions.SQLITE_OPEN_READONLY))
            {
                var min = db.ExecuteScalar<long>("SELECT MIN(Format) FROM CoverInfo");
                var max = db.ExecuteScalar<long>("SELECT MAX(Format) FROM CoverInfo");
                Assert.AreEqual(1, min, "An opaque picture wasn't kept as Bgr32.");
                Assert.AreEqual(3, max, "A picture with transparency wasn't kept as Pbgra32.");
            }
        }

        [Test]
        public void EachReadHandsItsPixelsToTheCollectorTest()
        {
            // Reading into a kept buffer saves allocations, but then full collections hardly run and the pictures already
            // dropped keep their native pixels: some 250 MB more after going through a large library.
            var path = Path.Combine(root, "collector", "library-images.db");
            const int pixelBytes = 512 * 512 * 4;
            using (var store = new ThumbnailCacheStore(path, 16 * 1024 * 1024))
            {
                store.Put("big", Noise(512, 512, 31));
                Assert.IsTrue(store.WaitIdle(TimeSpan.FromSeconds(10)));
                AppDomain.MonitoringIsEnabled = true;
                var before = AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize;
                for (var i = 0; i < 20; i++)
                {
                    Assert.IsTrue(store.TryGet("big", out _));
                }

                Assert.GreaterOrEqual(AppDomain.CurrentDomain.MonitoringTotalAllocatedMemorySize - before, 20L * pixelBytes);
            }
        }

        [Test]
        public void DroppedPicturesAreCollectedOnceLoadingStopsTest()
        {
            // A window at rest allocates too little to start a collection by itself, so the pictures dropped while going
            // through a library kept their native pixels: some 100 MB more after the first pass.
            const int count = 80; // 512x512 each, so 80 MB of pixels.
            ThumbnailCache.TestPath = cachePath;
            var file = Path.Combine(root, "carátula grande.png");
            SavePng(BitmapSource.Create(512, 512, 96, 96, PixelFormats.Bgr32, null, new byte[512 * 512 * 4], 512 * 4), file);
            var size = new BitmapLoadProperties(512, 0, new DpiScale(1, 1), ImageLoadScaling.BitmapDotNet);
            using (var temp = TempDirectory.Create())
            using (var db = new GameDatabase(temp.TempPath))
            {
                db.OpenDatabase();
                var paths = Enumerable.Range(0, count).Select(a => db.AddFile(file, Guid.NewGuid(), true, CancellationToken.None)).ToList();
                // The copies are written first, so that nothing is left running once the pictures are loaded below.
                foreach (var dbPath in paths)
                {
                    Assert.IsNotNull(ThumbnailCache.GetLibraryImage(db, dbPath, true, size));
                    Assert.IsTrue(ThumbnailCache.WaitIdle(TimeSpan.FromSeconds(10)));
                }

                ImageSourceManager.SetDatabase(db);
                ImageSourceManager.Cache.Clear();
                var dropped = LoadAndWatchFirst(paths, size);
                Assert.IsTrue(ImageSourceManager.Cache.TryRemove(paths[0]));

                // Only waiting, without allocating anything that would start a collection here.
                var waited = Stopwatch.StartNew();
                while (dropped.IsAlive && waited.Elapsed < TimeSpan.FromSeconds(10))
                {
                    Thread.Sleep(100);
                }

                Assert.IsFalse(dropped.IsAlive);
                ImageSourceManager.Cache.Clear();
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static WeakReference LoadAndWatchFirst(List<string> paths, BitmapLoadProperties size)
        {
            var first = new WeakReference(ImageSourceManager.GetImage(paths[0], true, size));
            // It grows old, as a picture that has been on screen for a while.
            GC.Collect();
            GC.Collect();
            foreach (var dbPath in paths.Skip(1))
            {
                Assert.IsNotNull(ImageSourceManager.GetImage(dbPath, true, size));
            }

            Assert.IsTrue(first.IsAlive);
            return first;
        }

        [Test]
        public void ReadingKeepsEarlierPicturesTest()
        {
            var path = Path.Combine(root, "reuse", "library-images.db");
            var first = Noise(64, 48, 21);
            var second = Noise(64, 48, 22);
            var smaller = Noise(32, 24, 23);
            using (var store = new ThumbnailCacheStore(path, 4 * 1024 * 1024))
            {
                store.Put("first", first);
                store.Put("second", second);
                store.Put("smaller", smaller);
                Assert.IsTrue(store.WaitIdle(TimeSpan.FromSeconds(10)));
                Assert.IsTrue(store.TryGet("first", out var gotFirst));
                // Reading others afterwards must not change the first picture.
                Assert.IsTrue(store.TryGet("second", out var gotSecond));
                AssertSamePixels(second, gotSecond);
                AssertSamePixels(first, gotFirst);
                Assert.IsTrue(store.TryGet("smaller", out var gotSmaller));
                AssertSamePixels(smaller, gotSmaller);
            }
        }

        [Test]
        public void ClosingLeavesNoJournalFilesTest()
        {
            var path = Path.Combine(root, "closing", "library-images.db");
            var image = Noise(64, 48, 13);
            using (var store = new ThumbnailCacheStore(path, 4 * 1024 * 1024))
            {
                store.Put("k", image);
                Assert.IsTrue(store.WaitIdle(TimeSpan.FromSeconds(10)));
            }

            Assert.IsFalse(File.Exists(path + "-wal"), "The WAL file stayed after closing.");
            Assert.IsFalse(File.Exists(path + "-shm"), "The SHM file stayed after closing.");

            using (var reopened = new ThumbnailCacheStore(path, 4 * 1024 * 1024))
            {
                Assert.IsTrue(reopened.TryGet("k", out var got));
                AssertSamePixels(image, got);
            }
        }

        [Test]
        public void FileDoesNotPassTheCapByMoreThanTenPercentTest()
        {
            var image = Noise(96, 96, 14);
            var entryBytes = 96 * 96 * 4;
            var limit = (long)entryBytes * 60;
            var path = Path.Combine(root, "capped", "library-images.db");
            using (var store = new ThumbnailCacheStore(path, limit))
            {
                for (var i = 0; i < 90; i++)
                {
                    store.Put("key-" + i, image);
                    if (i % 10 == 9)
                    {
                        Assert.IsTrue(store.WaitIdle(TimeSpan.FromSeconds(20)));
                    }
                }

                Assert.IsTrue(store.WaitIdle(TimeSpan.FromSeconds(20)));
                Assert.IsTrue(store.IsAvailable);
                Assert.LessOrEqual(store.TotalBytes, limit);
            }

            var fileSize = new FileInfo(path).Length;
            Assert.LessOrEqual(fileSize, (long)(limit * 1.10), "The store file grew past the cap by more than 10 %.");
        }

        [Test]
        public void StoreThatBreaksWhileReadingIsRebuiltTest()
        {
            var image = Noise(64, 48, 15);
            using (var store = new ThumbnailCacheStore(cachePath, 4 * 1024 * 1024))
            {
                store.Put("k", image);
                Assert.IsTrue(store.WaitIdle(TimeSpan.FromSeconds(10)));
            }

            // Break the page where the pixels start and nothing else: the file still opens fine.
            long page;
            long pageSize;
            using (var db = new SQLiteDatabase(cachePath, SQLiteOpenOptions.SQLITE_OPEN_READONLY))
            {
                page = db.ExecuteScalar<long>("SELECT rootpage FROM sqlite_master WHERE type = 'table' AND name = 'CoverData'");
                pageSize = db.ExecuteScalar<long>("PRAGMA page_size");
            }

            using (var stream = new FileStream(cachePath, FileMode.Open, FileAccess.Write))
            {
                stream.Seek((page - 1) * pageSize, SeekOrigin.Begin);
                stream.Write(Enumerable.Repeat((byte)0xA5, (int)pageSize).ToArray(), 0, (int)pageSize);
            }

            using (var store = new ThumbnailCacheStore(cachePath, 4 * 1024 * 1024))
            {
                Assert.IsTrue(store.IsAvailable);
                Assert.IsFalse(store.TryGet("k", out _));
                Assert.IsTrue(WaitFor(() => store.IsAvailable, TimeSpan.FromSeconds(5)), "The broken store wasn't replaced.");
                store.Put("k", image);
                Assert.IsTrue(store.WaitIdle(TimeSpan.FromSeconds(10)));
                Assert.IsTrue(store.TryGet("k", out var got));
                AssertSamePixels(image, got);
            }
        }

        [Test]
        public void LockedStoreIsKeptAndUsedLaterTest()
        {
            var image = Noise(64, 48, 16);
            using (var store = new ThumbnailCacheStore(cachePath, 4 * 1024 * 1024))
            {
                store.Put("k", image);
                Assert.IsTrue(store.WaitIdle(TimeSpan.FromSeconds(10)));
            }

            ThumbnailCacheStore locked;
            // Another program has it open and doesn't share it for reading or writing. It does let it be deleted,
            // so a store that took this for a broken file would throw it away.
            using (new FileStream(cachePath, FileMode.Open, FileAccess.ReadWrite, FileShare.Delete))
            {
                locked = new ThumbnailCacheStore(cachePath, 4 * 1024 * 1024);
                Assert.IsFalse(locked.IsAvailable);
                Assert.IsFalse(locked.TryGet("k", out _));
                // It looks again while the file is still taken.
                Thread.Sleep(700);
            }

            using (locked)
            {
                Assert.IsTrue(WaitFor(() => locked.IsAvailable, TimeSpan.FromSeconds(10)), "The store wasn't taken up again.");
                Assert.IsTrue(locked.TryGet("k", out var got), "A file that was only locked was thrown away.");
                AssertSamePixels(image, got);
            }
        }

        [Test]
        public void NothingOpensTheStoreAgainAfterClosingTest()
        {
            var image = Noise(64, 48, 17);
            ThumbnailCache.TestPath = cachePath;
            ThumbnailCache.Remember("k", image);
            Assert.IsTrue(ThumbnailCache.WaitIdle(TimeSpan.FromSeconds(10)));

            var clock = Stopwatch.StartNew();
            ThumbnailCache.Shutdown();
            Assert.Less(clock.ElapsedMilliseconds, 1000);

            // The window may still paint a cover while the program is leaving.
            Assert.IsFalse(ThumbnailCache.TryGet("k", out _));
            ThumbnailCache.Remember("late", image);
            Assert.IsFalse(File.Exists(cachePath + "-wal"), "The WAL file came back after closing.");
            Assert.IsFalse(File.Exists(cachePath + "-shm"), "The SHM file came back after closing.");

            ThumbnailCache.Reset();
            Assert.IsTrue(ThumbnailCache.TryGet("k", out var got));
            AssertSamePixels(image, got);
        }
    }
}
