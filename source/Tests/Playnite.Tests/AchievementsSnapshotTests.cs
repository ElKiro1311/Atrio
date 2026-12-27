using NUnit.Framework;
using Playnite.Atrio;
using System;
using System.IO;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Playnite.Tests
{
    [TestFixture]
    [Apartment(ApartmentState.STA)]
    public class AchievementsSnapshotTests
    {
        private string folder;
        private string path;

        private static SnapshotKey Key() => new SnapshotKey
        {
            WidthPx = 3440,
            HeightPx = 1440,
            ScaleX = 1.25,
            ScaleY = 1.25,
            Theme = "AtrioDark",
            Color = "#FF4F9DFF",
            Language = "es_ES",
            PluginVersion = "7.1.0"
        };

        private static BitmapSource Picture(int width, int height)
        {
            var pixels = new byte[width * height * 4];
            for (var i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = 200;
                pixels[i + 3] = 255;
            }

            var source = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
            source.Freeze();
            return source;
        }

        [SetUp]
        public void SetUp()
        {
            folder = Path.Combine(Path.GetTempPath(), "AtrioSnapshotTests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(folder);
            path = Path.Combine(folder, "logros.png");
        }

        [TearDown]
        public void TearDown()
        {
            try
            {
                Directory.Delete(folder, true);
            }
            catch (IOException)
            {
            }
        }

        [Test]
        public void ThePictureAgreesWithItselfTest()
        {
            Assert.IsTrue(Key().Matches(Key()));
        }

        [Test]
        public void AnotherSizeDoesNotCountTest()
        {
            var other = Key();
            other.WidthPx -= 1;
            Assert.IsFalse(Key().Matches(other));
        }

        [Test]
        public void AnotherScaleDoesNotCountTest()
        {
            var other = Key();
            other.ScaleX = 1.5;
            Assert.IsFalse(Key().Matches(other));
        }

        [Test]
        public void AnotherThemeDoesNotCountTest()
        {
            var other = Key();
            other.Theme = "Other";
            Assert.IsFalse(Key().Matches(other));
        }

        [Test]
        public void AnotherColorDoesNotCountTest()
        {
            var other = Key();
            other.Color = "#FF000000";
            Assert.IsFalse(Key().Matches(other));
        }

        [Test]
        public void AnotherLanguageDoesNotCountTest()
        {
            var other = Key();
            other.Language = "en_US";
            Assert.IsFalse(Key().Matches(other));
        }

        [Test]
        public void AnotherAddOnVersionDoesNotCountTest()
        {
            var other = Key();
            other.PluginVersion = "7.2.0";
            Assert.IsFalse(Key().Matches(other));
        }

        [Test]
        public void ASavedPictureComesBackWithItsKeyTest()
        {
            Assert.IsTrue(AchievementsSnapshot.Save(Picture(16, 8), Key(), path));

            var (image, key) = AchievementsSnapshot.Load(path);

            Assert.IsNotNull(image);
            Assert.AreEqual(16, image.PixelWidth);
            Assert.AreEqual(8, image.PixelHeight);
            Assert.IsTrue(Key().Matches(key));
        }

        [Test]
        public void WithNoPictureThereIsNothingToShowTest()
        {
            var (image, key) = AchievementsSnapshot.Load(path);
            Assert.IsNull(image);
            Assert.IsNull(key);
        }

        [Test]
        public void RawPngPixelsComeBackWithTheirKeyTest()
        {
            // Pixels to PNG once, key as a text chunk: the reading is the frame of the file, nothing re-encoded.
            var pixels = new System.Drawing.Bitmap(16, 8);
            using (var graphics = System.Drawing.Graphics.FromImage(pixels))
            {
                graphics.Clear(System.Drawing.Color.Red);
                graphics.FillRectangle(System.Drawing.Brushes.Blue, 8, 0, 8, 8);
            }

            byte[] png;
            using (var stream = new MemoryStream())
            {
                pixels.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                png = stream.ToArray();
            }

            pixels.Dispose();
            Assert.IsTrue(AchievementsSnapshot.SaveRawPng(png, Key(), path));

            var (image, key) = AchievementsSnapshot.Load(path);

            Assert.IsInstanceOf<BitmapFrame>(image);
            Assert.AreEqual(16, image.PixelWidth);
            Assert.AreEqual(8, image.PixelHeight);
            Assert.IsTrue(Key().Matches(key));
        }

        [Test]
        public void ASingleColourIsBlankTest()
        {
            var one = new System.Drawing.Bitmap(8, 8);
            using (var graphics = System.Drawing.Graphics.FromImage(one))
            {
                graphics.Clear(System.Drawing.Color.Black);
            }

            Assert.IsTrue(AchievementsSnapshot.IsBlankOrSingleColour(one));
            one.Dispose();

            var two = new System.Drawing.Bitmap(8, 8);
            two.SetPixel(7, 7, System.Drawing.Color.White);
            Assert.IsFalse(AchievementsSnapshot.IsBlankOrSingleColour(two));
            two.Dispose();

            Assert.IsTrue(AchievementsSnapshot.IsBlankOrSingleColour(Picture(16, 8)));
        }

        [Test]
        public void APictureWithoutItsKeyIsNotShownTest()
        {
            // A PNG written without the key, as any other program would write it.
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(Picture(4, 4)));
            using (var stream = File.Create(path))
            {
                encoder.Save(stream);
            }

            var (image, key) = AchievementsSnapshot.Load(path);

            Assert.IsNotNull(image);
            Assert.IsNull(key);
            Assert.IsFalse(key != null && Key().Matches(key));
        }

        [Test]
        public void ThemeWithAccentsAndEnyeRoundTripsTest()
        {
            var expected = Key();
            expected.Theme = "Año Ñ";

            var pixels = new System.Drawing.Bitmap(16, 8);
            using (var graphics = System.Drawing.Graphics.FromImage(pixels))
            {
                graphics.Clear(System.Drawing.Color.Red);
                graphics.FillRectangle(System.Drawing.Brushes.Blue, 8, 0, 8, 8);
            }

            byte[] png;
            using (var stream = new MemoryStream())
            {
                pixels.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                png = stream.ToArray();
            }

            pixels.Dispose();
            Assert.IsTrue(AchievementsSnapshot.SaveRawPng(png, expected, path));

            var (_, loaded) = AchievementsSnapshot.Load(path);

            Assert.IsNotNull(loaded);
            Assert.AreEqual("Año Ñ", loaded.Theme);
            Assert.IsTrue(expected.Matches(loaded));
        }

        [Test]
        public void AfterAFailedAttemptThereIsNoRetryTest()
        {
            var gate = new SnapshotCaptureGate();
            var page = new object();

            Assert.IsTrue(gate.ShouldStartTimer(page));
            Assert.IsTrue(gate.TryBeginAttempt(page));
            // Whether the attempt came out blank, filtered or failed, the same page is never tried again.
            Assert.IsFalse(gate.ShouldStartTimer(page));
            Assert.IsFalse(gate.TryBeginAttempt(page));
        }

        [Test]
        public void ReturningToSamePageDoesNotAskForPictureAndNewPageDoesTest()
        {
            var gate = new SnapshotCaptureGate();
            var first = new object();
            var preloaded = new object();

            Assert.IsTrue(gate.TryBeginAttempt(first));
            Assert.IsFalse(gate.ShouldStartTimer(first));
            Assert.IsTrue(gate.ShouldStartTimer(preloaded));
            Assert.IsTrue(gate.TryBeginAttempt(preloaded));
            Assert.IsFalse(gate.ShouldStartTimer(first));
            Assert.IsFalse(gate.ShouldStartTimer(preloaded));
        }
    }
}
