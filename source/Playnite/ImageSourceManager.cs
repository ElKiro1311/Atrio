using Playnite.Common;
using Playnite.Database;
using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Playnite
{
    public class ImageSourceManager
    {
        private static ILogger logger = LogManager.GetLogger();
        private static GameDatabase database;
        public static MemoryCache Cache = new MemoryCache(Units.MegaBytesToBytes(100));
        private const string btmpPropsFld = "bitmappros";

        // Views drop pictures while going through a library, but a window at rest allocates too little to start a
        // collection, so their native pixels stayed. One is asked for once loading has stopped.
        private const long CollectAfterBytes = 64L * 1024 * 1024;
        private const int QuietBeforeCollectingMs = 2000;
        private static long loadedSinceCollection;
        private static readonly System.Threading.Timer quietTimer = new System.Threading.Timer(_ => CollectWhenIdle(), null, Timeout.Infinite, Timeout.Infinite);

        public static void SetDatabase(GameDatabase db)
        {
            if (database != null)
            {
                database.DatabaseFileChanged -= Database_DatabaseFileChanged;
            }

            database = db;
            database.DatabaseFileChanged += Database_DatabaseFileChanged;
        }

        private static void Database_DatabaseFileChanged(object sender, DatabaseFileEventArgs args)
        {
            if (args.EventType == FileEvent.Removed)
            {
                Cache.TryRemove(args.FileId, out var file);
            }
        }

        private static void CountLoaded(long bytes)
        {
            if (Interlocked.Add(ref loadedSinceCollection, bytes) >= CollectAfterBytes)
            {
                // Every further picture starts the wait again.
                quietTimer.Change(QuietBeforeCollectingMs, Timeout.Infinite);
            }
        }

        private static void CollectWhenIdle()
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher == null)
            {
                Collect();
            }
            else
            {
                // Pictures loaded in the background reach their views at ContextIdle priority, and each one is held
                // until then. Going below it lets those be delivered first.
                dispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(Collect));
            }
        }

        private static void Collect()
        {
            if (database?.Games?.Any(a => a.IsLaunching) == true)
            {
                // A game is starting: its first seconds must not stop for a collection. Try again once it has started.
                quietTimer.Change(QuietBeforeCollectingMs, Timeout.Infinite);
                return;
            }

            Interlocked.Exchange(ref loadedSinceCollection, 0);
            // In the background, so that nothing on screen waits for it.
            GC.Collect(2, GCCollectionMode.Forced, false);
        }

        public static string GetImagePath(string source)
        {
            if (source.IsNullOrEmpty())
            {
                return null;
            }

            if (source.StartsWith("resources:") || source.StartsWith("pack://"))
            {
                try
                {
                    var imagePath = source;
                    if (source.StartsWith("resources:"))
                    {
                        imagePath = source.Replace("resources:", "pack://application:,,,");
                    }

                    return imagePath;
                }
                catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    logger.Error(e, "Failed to create bitmap from resources " + source);
                    return null;
                }
            }

            if (StringExtensions.IsHttpUrl(source))
            {
                try
                {
                    var cachedFile = HttpFileCache.GetWebFile(source);
                    if (string.IsNullOrEmpty(cachedFile))
                    {
                        logger.Warn("Web file not found: " + source);
                        return null;
                    }

                    return cachedFile;
                }
                catch (Exception exc) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    logger.Error(exc, $"Failed to create bitmap from {source} file.");
                    return null;
                }
            }

            if (File.Exists(source))
            {
                return source;
            }

            if (database == null)
            {
                logger.Error("Cannot load database image, database not found.");
                return null;
            }

            try
            {
                return database.GetFullFilePath(source);
            }
            catch (Exception exc) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Error(exc, $"Failed to get bitmap from {source} database file.");
                return null;
            }
        }

        public static BitmapSource GetResourceImage(string resourceKey, bool cached, BitmapLoadProperties loadProperties = null)
        {
            if (cached && Cache.TryGet(resourceKey, out var image))
            {
                BitmapLoadProperties existingMetadata = null;
                if (image.Metadata.TryGetValue(btmpPropsFld, out object metaValue))
                {
                    existingMetadata = (BitmapLoadProperties)metaValue;
                }

                if (existingMetadata?.MaxDecodePixelWidth == loadProperties?.MaxDecodePixelWidth)
                {
                    return image.CacheObject as BitmapSource;
                }
                else
                {
                    Cache.TryRemove(resourceKey);
                }
            }

            var resource = ResourceProvider.GetResource(resourceKey) as BitmapSource;
            if (loadProperties?.MaxDecodePixelWidth > 0 && resource?.PixelWidth > loadProperties?.MaxDecodePixelWidth)
            {
                resource = resource.GetClone(loadProperties);
            }

            if (cached && resource != null)
            {
                long imageSize = 0;
                try
                {
                    imageSize = resource.GetSizeInMemory();
                }
                catch (Exception e)
                {
                    logger.Error(e, $"Failed to get image memory size: {resourceKey}");
                }

                if (imageSize > 0)
                {
                    Cache.TryAdd(resourceKey, resource, imageSize, new Dictionary<string, object>
                    {
                        { btmpPropsFld, loadProperties }
                    });
                }
            }

            return resource;
        }

        public static BitmapSource GetImage(string source, bool cached, BitmapLoadProperties loadProperties = null)
        {
            if (DesignerTools.IsInDesignMode)
            {
                cached = false;
            }

            if (source.IsNullOrEmpty())
            {
                return null;
            }

            if (cached && Cache.TryGet(source, out var image))
            {
                BitmapLoadProperties existingMetadata = null;
                if (image.Metadata.TryGetValue(btmpPropsFld, out object metaValue))
                {
                    existingMetadata = (BitmapLoadProperties)metaValue;
                }

                if (existingMetadata == loadProperties)
                {
                    return image.CacheObject as BitmapSource;
                }
                else
                {
                    Cache.TryRemove(source);
                }
            }

            if (source.StartsWith("resources:") || source.StartsWith("pack://"))
            {
                try
                {
                    var imagePath = source;
                    if (source.StartsWith("resources:"))
                    {
                        imagePath = source.Replace("resources:", "pack://application:,,,");
                    }

                    var streamInfo = Application.GetResourceStream(new Uri(imagePath));
                    using (var stream = streamInfo.Stream)
                    {
                        var imageData = BitmapExtensions.BitmapFromStream(stream, loadProperties);
                        if (imageData != null)
                        {
                            if (cached)
                            {
                                Cache.TryAdd(source, imageData, imageData.GetSizeInMemory(),
                                    new Dictionary<string, object>
                                    {
                                    { btmpPropsFld, loadProperties }
                                    });
                            }

                            return imageData;
                        }
                    }
                }
                catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    logger.Error(e, "Failed to create bitmap from resources " + source);
                    return null;
                }
            }

            if (StringExtensions.IsHttpUrl(source))
            {
                try
                {
                    var cachedFile = HttpFileCache.GetWebFile(source);
                    if (string.IsNullOrEmpty(cachedFile))
                    {
                        logger.Warn("Web file not found: " + source);
                        return null;
                    }

                    return BitmapExtensions.BitmapFromFile(cachedFile, loadProperties);
                }
                catch (Exception exc) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    logger.Error(exc, $"Failed to create bitmap from {source} file.");
                    return null;
                }
            }

            if (File.Exists(source))
            {
                try
                {
                    var imageData = BitmapExtensions.BitmapFromFile(source, loadProperties);
                    if (imageData != null)
                    {
                        if (cached)
                        {
                            var size = imageData.GetSizeInMemory();
                            Cache.TryAdd(source, imageData, size,
                                new Dictionary<string, object>
                                {
                                    { btmpPropsFld, loadProperties }
                                });
                            CountLoaded(size);
                        }

                        return imageData;
                    }
                }
                catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    logger.Error(e, "Failed to create bitmap from " + source);
                    return null;
                }
            }

            try
            {
                if (database == null)
                {
                    logger.Error("Cannot load database image, database not found.");
                    return null;
                }

                try
                {
                    var imageData = Playnite.Atrio.ThumbnailCache.GetLibraryImage(database, source, cached, loadProperties);
                    if (imageData == null)
                    {
                        logger.Warn("Image not found in database: " + source);
                        return null;
                    }
                    else
                    {
                        if (cached)
                        {
                            var size = imageData.GetSizeInMemory();
                            Cache.TryAdd(source, imageData, size,
                                new Dictionary<string, object>
                                {
                                    { btmpPropsFld, loadProperties }
                                });
                            CountLoaded(size);
                        }

                        return imageData;
                    }
                }
                catch (Exception exc) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    logger.Error(exc, $"Failed to get bitmap from {source} database file.");
                    return null;
                }
            }
            catch (Exception exc) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Error(exc, "Failed to load image from database.");
                return null;
            }
        }
    }
}
