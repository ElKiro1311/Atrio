using Playnite.SDK;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Playnite.Atrio
{
    /// <summary>
    /// Asks again for the pictures of the achievements add-on that came out empty. Now and then its loader fails on a
    /// file that is fine, because it touches the bitmap from another thread than the one that made it. A load that
    /// fails so fast that it ends before being noted as going on is never taken off that list: the picture then stays
    /// blank until Atrio is closed.
    /// The add-on is not a reference of this project, so what it has is reached by name.
    /// </summary>
    public sealed class PictureRetry
    {
        /// <summary>How many times one picture is asked for again: a broken file must not be asked for forever.</summary>
        public const int Tries = 3;

        private sealed class Asked
        {
            public string Address;
            public int Times;
        }

        private static readonly ILogger logger = LogManager.GetLogger();

        private static readonly DependencyProperty AskedProperty =
            DependencyProperty.RegisterAttached("Asked", typeof(Asked), typeof(PictureRetry), new PropertyMetadata(null));

        private static bool watching;
        private static PictureRetry current;

        private readonly RoutedEvent ready;
        private readonly DependencyProperty address;
        private readonly DependencyProperty loading;
        private readonly MethodInfo load;
        private readonly Func<object> service;

        private PictureRetry(RoutedEvent ready, DependencyProperty address, DependencyProperty loading, MethodInfo load, Func<object> service)
        {
            this.ready = ready;
            this.address = address;
            this.loading = loading;
            this.load = load;
            this.service = service;
        }

        /// <summary>From now on, the empty pictures of this add-on are asked for again. Only the first call counts.</summary>
        public static void Watch(Assembly addon)
        {
            if (watching)
            {
                return;
            }

            watching = true;
            try
            {
                var instance = addon.GetType("PlayniteAchievements.PlayniteAchievementsPlugin")?.
                    GetProperty("Instance", BindingFlags.Public | BindingFlags.Static);
                var retry = Create(addon.GetType("PlayniteAchievements.Views.Helpers.AsyncImage"), () =>
                {
                    var plugin = instance?.GetValue(null);
                    return plugin?.GetType().GetProperty("ImageService")?.GetValue(plugin);
                });

                if (retry == null)
                {
                    logger.Warn("The pictures of the achievements that come out empty can't be asked for again.");
                    return;
                }

                retry.Register();
                current = retry;
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Error(e, "Failed to watch the pictures of the achievements.");
            }
        }

        /// <param name="loader">What loads the pictures of the add-on into its images.</param>
        /// <param name="service">Gives the cache the loader takes them from.</param>
        /// <returns>Null if the loader is not as expected.</returns>
        internal static PictureRetry Create(Type loader, Func<object> service)
        {
            const BindingFlags any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static;
            var ready = loader?.GetField("SourceReadyEvent", any)?.GetValue(null) as RoutedEvent;
            var address = loader?.GetField("UriProperty", any)?.GetValue(null) as DependencyProperty;
            var loading = loader?.GetField("LoadCtsProperty", any)?.GetValue(null) as DependencyProperty;
            var load = loader?.GetMethod("StartLoadAsync", any, null, new[] { typeof(DependencyObject) }, null);
            return ready == null || address == null || loading == null || load == null ? null :
                new PictureRetry(ready, address, loading, load, service);
        }

        /// <summary>
        /// Whether some picture on view under the element is still on its way: a picture of it now would have a
        /// hole there. False when the add-on has no loader to ask.
        /// </summary>
        public static bool AnyLoading(DependencyObject element)
        {
            return current?.LoadingUnder(element) == true;
        }

        internal bool LoadingUnder(DependencyObject element)
        {
            return ElementTreeHelper.FindVisualChildren<Image>(element).Any(a => a.IsVisible && a.GetValue(loading) != null);
        }

        // The loader says so each time it puts something in an image, and also when that something is nothing.
        internal void Register()
        {
            EventManager.RegisterClassHandler(typeof(Image), ready, new RoutedEventHandler(OnReady));
        }

        /// <summary>
        /// Drops the loads that ended with no picture and are still held as going on: whoever asks for one of them
        /// again would get that same nothing. A load that has not ended stays: it is really going on, and the loader
        /// takes it off the list when it ends.
        /// </summary>
        internal static void ForgetFailedLoads(object cache)
        {
            var field = cache?.GetType().GetField("_inflight", BindingFlags.NonPublic | BindingFlags.Instance);
            if (!(field?.GetValue(cache) is ConcurrentDictionary<string, Task<BitmapSource>> loads))
            {
                return;
            }

            foreach (var pair in loads)
            {
                if (pair.Value.Status == TaskStatus.RanToCompletion && pair.Value.Result == null)
                {
                    // Only if it's still the same load.
                    ((ICollection<KeyValuePair<string, Task<BitmapSource>>>)loads).Remove(pair);
                }
            }
        }

        private void OnReady(object sender, RoutedEventArgs e)
        {
            if (!(sender is Image image))
            {
                return;
            }

            if (image.Source != null)
            {
                if (image.GetValue(AskedProperty) != null)
                {
                    logger.Info("A picture of the achievements that came out empty was loaded when asked for again.");
                    image.ClearValue(AskedProperty);
                }
            }
            else if (GetAddress(image) != null)
            {
                // Later: the load that found nothing has not ended yet, or another one is about to start.
                image.Dispatcher.BeginInvoke(new Action(() => AskAgain(image)), DispatcherPriority.Background);
            }
        }

        private string GetAddress(Image image)
        {
            var text = image.GetValue(address) as string;
            return string.IsNullOrWhiteSpace(text) ? null : text;
        }

        private void AskAgain(Image image)
        {
            try
            {
                var wanted = GetAddress(image);
                // A hidden image is loaded again by the add-on when it's shown.
                if (wanted == null || image.Source != null || !image.IsVisible || image.GetValue(loading) != null)
                {
                    return;
                }

                var asked = image.GetValue(AskedProperty) as Asked;
                if (asked?.Address != wanted)
                {
                    image.SetValue(AskedProperty, asked = new Asked { Address = wanted });
                }

                // Also with no tries left: the add-on asks again when the picture is shown again, and must really load it.
                ForgetFailedLoads(service());
                if (asked.Times >= Tries)
                {
                    return;
                }

                asked.Times++;
                load.Invoke(null, new object[] { image });
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Error(e, "Failed to ask again for a picture of the achievements.");
            }
        }
    }
}
