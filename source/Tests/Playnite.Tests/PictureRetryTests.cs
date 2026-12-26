using NUnit.Framework;
using Playnite.Atrio;
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Playnite.Tests
{
    [TestFixture]
    [Apartment(ApartmentState.STA)]
    public class PictureRetryTests
    {
        private static readonly BitmapSource picture = CreatePicture();

        // The image cache of the achievements add-on: it shares the load of each file and, when one fails at the wrong
        // moment, keeps it as going on.
        private sealed class Cache
        {
            private readonly ConcurrentDictionary<string, Task<BitmapSource>> _inflight =
                new ConcurrentDictionary<string, Task<BitmapSource>>();

            public int Failures;
            public int Loads;

            public Task<BitmapSource> GetAsync(string uri)
            {
                var load = _inflight.GetOrAdd(uri, _ =>
                {
                    Loads++;
                    if (Failures > 0)
                    {
                        Failures--;
                        return Task.FromResult<BitmapSource>(null);
                    }

                    return Task.FromResult(picture);
                });

                if (load.Result != null)
                {
                    _inflight.TryRemove(uri, out _);
                }

                return load;
            }

            public int Held => _inflight.Count;

            public void Hold(string uri, Task<BitmapSource> load)
            {
                _inflight[uri] = load;
            }
        }

        // What puts them in the images, with the names it has in the add-on.
        private static class Loader
        {
            public static readonly RoutedEvent SourceReadyEvent = EventManager.RegisterRoutedEvent(
                "SourceReady", RoutingStrategy.Direct, typeof(RoutedEventHandler), typeof(PictureRetryTests));
            public static readonly DependencyProperty UriProperty = DependencyProperty.RegisterAttached(
                "PictureRetryTestUri", typeof(object), typeof(PictureRetryTests));
            private static readonly DependencyProperty LoadCtsProperty = DependencyProperty.RegisterAttached(
                "PictureRetryTestLoad", typeof(object), typeof(PictureRetryTests));
            public static Cache Cache;

            private static async Task StartLoadAsync(DependencyObject target)
            {
                var image = (Image)target;
                image.Source = await Cache.GetAsync((string)image.GetValue(UriProperty));
                image.RaiseEvent(new RoutedEventArgs(SourceReadyEvent, image));
            }

            public static void Load(Image image)
            {
                _ = StartLoadAsync(image);
            }
        }

        private HwndSource source;
        private Image image;

        [OneTimeSetUp]
        public void Watch()
        {
            var retry = PictureRetry.Create(typeof(Loader), () => Loader.Cache);
            Assert.IsNotNull(retry);
            retry.Register();
        }

        [SetUp]
        public void SetUp()
        {
            Loader.Cache = new Cache();
            image = new Image();
            image.SetValue(Loader.UriProperty, "icon.png");
            // Elements are only visible inside a window. This one is never shown.
            source = new HwndSource(new HwndSourceParameters("PictureRetryTests") { WindowStyle = 0, PositionX = -32000, PositionY = -32000 })
            {
                RootVisual = new Border { Child = image }
            };
        }

        [TearDown]
        public void TearDown()
        {
            source.Dispose();
        }

        private static BitmapSource CreatePicture()
        {
            var bitmap = BitmapSource.Create(1, 1, 96, 96, PixelFormats.Bgra32, null, new byte[] { 0, 0, 255, 255 }, 4);
            bitmap.Freeze();
            return bitmap;
        }

        private static void Pump()
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(new Action(() => frame.Continue = false), DispatcherPriority.ApplicationIdle);
            Dispatcher.PushFrame(frame);
        }

        [Test]
        public void APictureLeftEmptyByAFailedLoadIsAskedForAgainTest()
        {
            Loader.Cache.Failures = 1;

            Loader.Load(image);
            Assert.IsNull(image.Source);
            Assert.AreEqual(1, Loader.Cache.Held, "the failed load stays in the cache");
            Pump();

            Assert.AreSame(picture, image.Source);
            Assert.AreEqual(2, Loader.Cache.Loads);
            Assert.AreEqual(0, Loader.Cache.Held);
        }

        [Test]
        public void AFileThatCannotBeReadIsAskedForOnlyAFewTimesTest()
        {
            Loader.Cache.Failures = int.MaxValue;

            Loader.Load(image);
            Pump();
            Loader.Load(image);
            Pump();

            Assert.IsNull(image.Source);
            // The two loads of the image itself and the retries, which are not made again for the second one.
            Assert.AreEqual(2 + PictureRetry.Tries, Loader.Cache.Loads);
        }

        [Test]
        public void APictureThatFailedEveryTryIsLoadedTheNextTimeItIsAskedForTest()
        {
            Loader.Cache.Failures = 1 + PictureRetry.Tries;

            Loader.Load(image);
            Pump();
            Assert.IsNull(image.Source);
            Assert.AreEqual(0, Loader.Cache.Held, "no failed load is left behind");

            // What the add-on does when its page is shown again.
            Loader.Load(image);
            Pump();

            Assert.AreSame(picture, image.Source);
        }

        [Test]
        public void AnotherFileInTheSameImageIsAskedForAgainTooTest()
        {
            Loader.Cache.Failures = int.MaxValue;
            Loader.Load(image);
            Pump();

            Loader.Cache.Failures = 1;
            image.SetValue(Loader.UriProperty, "other.png");
            Loader.Load(image);
            Pump();

            Assert.AreSame(picture, image.Source);
        }

        [Test]
        public void AHiddenPictureIsLeftToTheAddOnTest()
        {
            Loader.Cache.Failures = 1;
            image.Visibility = Visibility.Collapsed;

            Loader.Load(image);
            Pump();

            Assert.IsNull(image.Source);
            Assert.AreEqual(1, Loader.Cache.Loads);
        }

        [Test]
        public void OnlyTheLoadsThatEndedWithNothingAreForgottenTest()
        {
            var cache = new Cache();
            // Many, as a page full of icons leaves them: they are taken out while the list is being walked.
            for (var i = 0; i < 200; i++)
            {
                cache.Hold("failed " + i, Task.FromResult<BitmapSource>(null));
            }

            cache.Hold("done", Task.FromResult(picture));
            cache.Hold("going on", new TaskCompletionSource<BitmapSource>().Task);

            PictureRetry.ForgetFailedLoads(cache);

            Assert.AreEqual(2, cache.Held);
        }
    }
}
