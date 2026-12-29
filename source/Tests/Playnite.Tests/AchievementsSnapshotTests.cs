using NUnit.Framework;
using Playnite.Atrio;
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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

        private static readonly TimeSpan aWhile = TimeSpan.FromSeconds(1);

        private static bool No() => false;

        /// <summary>A page with a list to scroll, a box to filter it and something to click in it.</summary>
        private static (Grid Page, ScrollViewer List, TextBox Box, Border Card) Page()
        {
            var list = new ScrollViewer { Height = 100, Content = new Border { Height = 1000 } };
            var box = new TextBox();
            var card = new Border { Height = 20 };
            var panel = new StackPanel();
            panel.Children.Add(box);
            panel.Children.Add(list);
            panel.Children.Add(card);
            var page = new Grid();
            page.Children.Add(panel);
            Lay(page);
            return (page, list, box, card);
        }

        private static void Lay(FrameworkElement page)
        {
            page.Measure(new Size(400, 300));
            page.Arrange(new Rect(0, 0, 400, 300));
            page.UpdateLayout();
        }

        private static bool Attempt(SnapshotCaptureGate gate, Grid page)
        {
            return gate.TryBeginAttempt(page, aWhile, No, () => AchievementsSnapshot.ScrolledOrFiltered(page));
        }

        // Until every type in the page has been looked up: while a lookup runs, the page counts as not
        // known to be clean. Only for a page that is clean in every other way.
        private static void UntilLookedUp(Grid page)
        {
            var wait = Stopwatch.StartNew();
            while (AchievementsSnapshot.ScrolledOrFiltered(page) && wait.Elapsed < TimeSpan.FromSeconds(10))
            {
                Thread.Sleep(10);
            }
        }

        [Test]
        public void AScrolledPageSpendsNothingAndIsPrintedBackAtTheTopTest()
        {
            var gate = new SnapshotCaptureGate();
            var (page, list, _, _) = Page();
            list.ScrollToVerticalOffset(300);
            Lay(page);
            Assert.IsTrue(AchievementsSnapshot.ScrolledOrFiltered(page));

            for (var i = 0; i < SnapshotCaptureGate.Prints * 2; i++)
            {
                Assert.IsFalse(Attempt(gate, page));
            }

            Assert.IsTrue(gate.ShouldStartTimer(page));
            list.ScrollToVerticalOffset(0);
            Lay(page);
            UntilLookedUp(page);
            Assert.IsTrue(Attempt(gate, page));
        }

        [Test]
        public void AFilteredPageIsNotPrintedUntilTheFilterIsGoneTest()
        {
            var gate = new SnapshotCaptureGate();
            var (page, _, box, _) = Page();
            box.Text = "ñu";
            Assert.IsFalse(Attempt(gate, page));

            box.Text = string.Empty;
            UntilLookedUp(page);
            Assert.IsTrue(Attempt(gate, page));
        }

        /// <summary>An element of its own, as the add-on's are, with a filter kept in a property of its name.</summary>
        private sealed class FilteredPanel : Grid
        {
            public string FilterText { get; set; }
        }

        [Test]
        public void AFilterKeptInAPropertyOfItsOwnElementIsFoundOnceLookedUpTest()
        {
            // The properties of each type are looked up off the thread of the window, once: until the lookup
            // is ready the page is not known to be clean, and once ready the filter in the property is found.
            var panel = new FilteredPanel { FilterText = "ñu" };
            var page = new Grid();
            page.Children.Add(panel);
            Lay(page);

            Assert.IsTrue(AchievementsSnapshot.ScrolledOrFiltered(page));

            panel.FilterText = string.Empty;
            UntilLookedUp(page);
            Assert.IsFalse(AchievementsSnapshot.ScrolledOrFiltered(page));

            panel.FilterText = "ñu";
            Assert.IsTrue(AchievementsSnapshot.ScrolledOrFiltered(page));
        }

        /// <summary>An element of its own that no other test uses, so its lookup starts with this test.</summary>
        private sealed class DeferredPanel : Grid
        {
            public string FilterText { get; set; }
        }

        [Test]
        public void AFilterStillBeingLookedUpSpendsNoPrintTest()
        {
            // While the lookup of a type runs, a page filtered through it must not begin a print, and
            // beginning none spends none: when the filter goes and the lookup is done, every print is
            // still there to spend.
            var panel = new DeferredPanel { FilterText = "ñu" };
            var page = new Grid();
            page.Children.Add(panel);
            Lay(page);
            var gate = new SnapshotCaptureGate();

            for (var i = 0; i < SnapshotCaptureGate.Prints * 2; i++)
            {
                Assert.IsFalse(Attempt(gate, page));
            }

            Assert.IsTrue(gate.ShouldStartTimer(page));

            panel.FilterText = string.Empty;
            UntilLookedUp(page);
            for (var i = 0; i < SnapshotCaptureGate.Prints; i++)
            {
                Assert.IsTrue(Attempt(gate, page));
            }

            Assert.IsFalse(Attempt(gate, page));
            Assert.IsFalse(gate.ShouldStartTimer(page));
        }

        [Test]
        public void APageNotYetPaintedOrWithPicturesOnTheirWaySpendsNothingTest()
        {
            var gate = new SnapshotCaptureGate();
            var (page, _, _, _) = Page();
            for (var i = 0; i < SnapshotCaptureGate.Prints * 2; i++)
            {
                Assert.IsFalse(gate.TryBeginAttempt(page, SnapshotCaptureGate.Painted - TimeSpan.FromMilliseconds(1), No, No));
                Assert.IsFalse(gate.TryBeginAttempt(page, aWhile, () => true, No));
            }

            Assert.IsTrue(gate.TryBeginAttempt(page, SnapshotCaptureGate.Painted, No, No));
        }

        [Test]
        public void APageIsPrintedAgainUntilTwoPrintsLookAlikeTest()
        {
            var gate = new SnapshotCaptureGate();
            var page = new object();

            Assert.IsTrue(gate.TryBeginAttempt(page, aWhile, No, No));
            Assert.IsTrue(gate.Keep(page, Grey(0)));
            // Something was still drawing: the next print is another one and takes the place of the first.
            Assert.IsTrue(gate.TryBeginAttempt(page, aWhile, No, No));
            Assert.IsTrue(gate.Keep(page, Grey(200)));
            // A glow that keeps pulsing is not something still drawing.
            Assert.IsTrue(gate.TryBeginAttempt(page, aWhile, No, No));
            Assert.IsFalse(gate.Keep(page, Grey(210)));

            Assert.IsFalse(gate.ShouldStartTimer(page));
            Assert.IsFalse(gate.TryBeginAttempt(page, aWhile, No, No));
        }

        [Test]
        public void APageThatNeverLooksTheSameIsPrintedABoundedNumberOfTimesTest()
        {
            var gate = new SnapshotCaptureGate();
            var page = new object();
            for (var i = 0; i < SnapshotCaptureGate.Prints; i++)
            {
                Assert.IsTrue(gate.TryBeginAttempt(page, aWhile, No, No));
                Assert.IsTrue(gate.Keep(page, Grey(i % 2 * 200)));
            }

            Assert.IsFalse(gate.ShouldStartTimer(page));
            Assert.IsFalse(gate.TryBeginAttempt(page, aWhile, No, No));
        }

        [Test]
        public void TheMouseAndTheWheelDoNotTouchThePageAndAClickDoesTest()
        {
            var gate = new SnapshotCaptureGate();
            var (page, _, _, card) = Page();
            gate.Watch(page);
            gate.Watch(page);

            card.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.PreviewMouseMoveEvent });
            card.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, -120) { RoutedEvent = UIElement.PreviewMouseWheelEvent });

            Assert.AreEqual(1, gate.Scrolls(page));
            Assert.IsFalse(gate.IsTouched(page));
            UntilLookedUp(page);
            Assert.IsTrue(Attempt(gate, page));

            card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = UIElement.PreviewMouseDownEvent });

            Assert.IsTrue(gate.IsTouched(page));
            Assert.IsFalse(gate.ShouldStartTimer(page));
            Assert.IsFalse(Attempt(gate, page));
        }

        [Test]
        public void ReturningToAPageWithItsPictureDoesNotAskForAnotherAndANewPageDoesTest()
        {
            var gate = new SnapshotCaptureGate();
            var first = new object();
            var preloaded = new object();

            gate.Finish(first);

            Assert.IsFalse(gate.ShouldStartTimer(first));
            Assert.IsTrue(gate.ShouldStartTimer(preloaded));
            Assert.IsFalse(gate.ShouldStartTimer(null));
        }

        [Test]
        public void PrintsLookAlikeWhileNoPixelChangesMuchTest()
        {
            using (var one = new System.Drawing.Bitmap(64, 32))
            using (var other = new System.Drawing.Bitmap(64, 32))
            {
                bool Alike() => AchievementsSnapshot.LooksAlike(AchievementsSnapshot.LookOf(one), AchievementsSnapshot.LookOf(other));

                Assert.IsTrue(Alike());
                other.SetPixel(10, 10, System.Drawing.Color.FromArgb(20, 20, 20));
                Assert.IsTrue(Alike());
                other.SetPixel(10, 10, System.Drawing.Color.White);
                Assert.IsFalse(Alike());
            }

            Assert.IsFalse(AchievementsSnapshot.LooksAlike(null, Grey(0)));
            Assert.IsFalse(AchievementsSnapshot.LooksAlike(new int[2], Grey(0)));
        }

        // The look of a print of one grey pixel.
        private static int[] Grey(int level)
        {
            return new[] { System.Drawing.Color.FromArgb(level, level, level).ToArgb() };
        }
    }
}
