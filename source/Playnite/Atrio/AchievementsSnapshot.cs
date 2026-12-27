using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Playnite.Atrio
{
    /// <summary>
    /// What a saved picture of the achievements page must agree with to be shown in its place: how big the page
    /// area is (in pixels and in screen scale), the theme and color, the language and the add-on version. The
    /// version of Atrio itself is not in it, so a picture taken before an update of the program still counts.
    /// </summary>
    public sealed class SnapshotKey
    {
        public int WidthPx { get; set; }
        public int HeightPx { get; set; }
        public double ScaleX { get; set; }
        public double ScaleY { get; set; }
        public string Theme { get; set; }
        public string Color { get; set; }
        public string Language { get; set; }
        public string PluginVersion { get; set; }

        public bool Matches(SnapshotKey other)
        {
            return other != null && WidthPx == other.WidthPx && HeightPx == other.HeightPx &&
                Math.Abs(ScaleX - other.ScaleX) < 0.01 && Math.Abs(ScaleY - other.ScaleY) < 0.01 &&
                string.Equals(Theme, other.Theme, StringComparison.Ordinal) &&
                string.Equals(Color, other.Color, StringComparison.Ordinal) &&
                string.Equals(Language, other.Language, StringComparison.Ordinal) &&
                string.Equals(PluginVersion, other.PluginVersion, StringComparison.Ordinal);
        }

        public string ToJson()
        {
            return Newtonsoft.Json.JsonConvert.SerializeObject(this);
        }

        public static SnapshotKey FromJson(string json)
        {
            try
            {
                return string.IsNullOrEmpty(json) ? null :
                    Newtonsoft.Json.JsonConvert.DeserializeObject<SnapshotKey>(json);
            }
            catch (Exception)
            {
                return null;
            }
        }
    }

    /// <summary>
    /// Where the page is inside its window, in device pixels, taken on the thread of the window so that the
    /// picture itself can be taken of the window without stopping it (<see cref="AchievementsSnapshot.CaptureViaPrintWindow"/>).
    /// </summary>
    public sealed class PrintCaptureRequest
    {
        public IntPtr WindowHandle { get; set; }
        public int WindowWidthPx { get; set; }
        public int WindowHeightPx { get; set; }
        public int OffsetX { get; set; }
        public int OffsetY { get; set; }
        public int WidthPx { get; set; }
        public int HeightPx { get; set; }
    }

    /// <summary>Pixels taken from a page: printed from its window, or rendered in the test bench.</summary>
    public sealed class CapturedSnapshot : IDisposable
    {
        // Frozen, safe to encode on another thread.
        public BitmapSource Source { get; set; }
        // Printed from the window, off its thread: the PNG encoding is done from it on another thread, by
        // SaveCaptured. Dispose it once saved.
        public System.Drawing.Bitmap Drawing { get; set; }
        public TimeSpan CaptureMs { get; set; }
        public string How { get; set; }

        public void Dispose()
        {
            Drawing?.Dispose();
            Drawing = null;
        }
    }

    /// <summary>
    /// The last picture of the achievements page, in one file in the folder of caches
    /// (<see cref="PlaynitePaths.DataCachePath"/>, like the other caches: not in the package, not in a backup
    /// and not in the passage between computers). The picture goes with what it must agree with, in the text of
    /// the PNG itself. Reading and writing happen off the thread of the window, and so does printing the
    /// window for the picture; only taking its handle and the page rectangle is on that thread.
    /// </summary>
    public static class AchievementsSnapshot
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private const string MetaQuery = "/Text/EntryComment";

        public static string FilePath => Path.Combine(PlaynitePaths.DataCachePath, "logros.png");

        /// <summary>Deletes the saved picture, as the button that empties the caches does with the rest.</summary>
        public static void Delete()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    File.Delete(FilePath);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                logger.Error(e, "Failed to delete the saved picture of the achievements page.");
            }
        }

        /// <summary>
        /// The picture and its key, decoded: the frame itself, frozen, with nothing encoded again between
        /// disk and screen. Meant for another thread; null when there is none or it is unreadable.
        /// </summary>
        public static (BitmapSource Image, SnapshotKey Key) Load(string path = null)
        {
            path = path ?? FilePath;
            try
            {
                if (!File.Exists(path))
                {
                    return (null, null);
                }

                using (var stream = File.OpenRead(path))
                {
                    var key = ReadKeyFromPngText(stream);
                    stream.Position = 0;
                    var frame = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    // Prefer our UTF-8 tEXt chunk over Windows metadata, which decodes tEXt as Latin-1.
                    key = key ?? ReadKey(frame);
                    frame.Freeze();
                    return (frame, key);
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException)
            {
                logger.Error(e, "Failed to read the saved picture of the achievements page.");
                return (null, null);
            }
        }

        /// <summary>Saves the picture with its key in one file, written at once. Meant for another thread.</summary>
        public static bool Save(BitmapSource source, SnapshotKey key, string path = null)
        {
            path = path ?? FilePath;
            try
            {
                var meta = new BitmapMetadata("png");
                meta.SetQuery(MetaQuery, key?.ToJson() ?? string.Empty);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(source, null, meta, null));
                using (var stream = new MemoryStream())
                {
                    encoder.Save(stream);
                    return WriteAll(path, stream.ToArray());
                }
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException)
            {
                logger.Error(e, "Failed to save the saved picture of the achievements page.");
                return false;
            }
        }

        /// <summary>
        /// Saves PNG pixels with their key as they are: the key goes into the PNG as a text chunk and nothing
        /// is decoded or encoded again. Meant for another thread.
        /// </summary>
        public static bool SaveRawPng(byte[] pngBytes, SnapshotKey key, string path = null)
        {
            path = path ?? FilePath;
            try
            {
                var withKey = pngBytes == null ? null : WithTextChunks(pngBytes, key?.ToJson());
                return withKey != null && WriteAll(path, withKey);
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is NotSupportedException || e is ArgumentException)
            {
                logger.Error(e, "Failed to save the saved picture of the achievements page.");
                return false;
            }
        }

        /// <summary>Encodes and saves what was captured, off the thread of the window. Disposes it when done.</summary>
        public static Task SaveCaptured(CapturedSnapshot captured, SnapshotKey key)
        {
            return Task.Run(() =>
            {
                try
                {
                    if (captured?.Drawing != null)
                    {
                        // Pixels to PNG once; the key is a text chunk on those bytes, not a second encoding.
                        if (!IsBlankOrSingleColour(captured.Drawing))
                        {
                            using (var stream = new MemoryStream())
                            {
                                captured.Drawing.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
                                SaveRawPng(stream.ToArray(), key);
                            }
                        }
                        else
                        {
                            logger.Debug("Achievements picture came out all one colour; nothing saved.");
                        }
                    }
                    else if (captured?.Source != null && !IsBlankOrSingleColour(captured.Source))
                    {
                        Save(captured.Source, key);
                    }
                }
                finally
                {
                    captured?.Dispose();
                }
            });
        }

        // PW_RENDERFULLCONTENT: the window's own drawing, with the colours the window drew, even covered.
        private const uint RenderFullContent = 2;

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr window, IntPtr context, uint flags);

        /// <summary>Whether the window of the element is really on a screen, where <see cref="CaptureViaPrintWindow"/> applies.</summary>
        public static bool WindowOnScreen(FrameworkElement element)
        {
            var window = element == null ? null : Window.GetWindow(element);
            return window != null && window.WindowState != WindowState.Minimized && window.IsVisible && OnSomeScreen(element);
        }

        /// <summary>
        /// What printing the window needs, taken on the thread of the window: its handle and where the page
        /// sits inside it, in device pixels. Null when there is no window to print.
        /// </summary>
        public static PrintCaptureRequest BeginPrintCapture(FrameworkElement element)
        {
            if (element == null || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            {
                return null;
            }

            var window = Window.GetWindow(element);
            if (window == null || window.WindowState == WindowState.Minimized || !window.IsVisible)
            {
                return null;
            }

            var handle = new WindowInteropHelper(window).Handle;
            if (handle == IntPtr.Zero || !GetWindowRect(handle, out var rect) ||
                rect.Right <= rect.Left || rect.Bottom <= rect.Top)
            {
                return null;
            }

            var source = PresentationSource.FromVisual(element);
            var toDevice = source?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
            var widthPx = (int)Math.Round(element.ActualWidth * Math.Abs(toDevice.M11));
            var heightPx = (int)Math.Round(element.ActualHeight * Math.Abs(toDevice.M22));
            if (widthPx <= 0 || heightPx <= 0)
            {
                return null;
            }

            var topLeft = element.PointToScreen(new Point(0, 0));
            var offsetX = (int)Math.Round(topLeft.X) - rect.Left;
            var offsetY = (int)Math.Round(topLeft.Y) - rect.Top;
            var windowWidth = rect.Right - rect.Left;
            var windowHeight = rect.Bottom - rect.Top;
            // Only the part of the page that is inside its own window can be printed.
            if (offsetX < 0 || offsetY < 0)
            {
                widthPx += Math.Min(offsetX, 0);
                heightPx += Math.Min(offsetY, 0);
                offsetX = Math.Max(0, offsetX);
                offsetY = Math.Max(0, offsetY);
            }

            widthPx = Math.Min(widthPx, windowWidth - offsetX);
            heightPx = Math.Min(heightPx, windowHeight - offsetY);
            if (widthPx <= 0 || heightPx <= 0)
            {
                return null;
            }

            return new PrintCaptureRequest
            {
                WindowHandle = handle,
                WindowWidthPx = windowWidth,
                WindowHeightPx = windowHeight,
                OffsetX = offsetX,
                OffsetY = offsetY,
                WidthPx = widthPx,
                HeightPx = heightPx
            };
        }

        /// <summary>
        /// Prints the window and crops the page out of it. Meant for another thread than the window: nothing
        /// of the screen is copied, so nothing over the window can get into the picture, covered or not, and
        /// the colours are the window's own. Null when the print fails or comes out all one colour.
        /// </summary>
        public static CapturedSnapshot CaptureViaPrintWindow(PrintCaptureRequest request)
        {
            if (request == null || request.WindowHandle == IntPtr.Zero ||
                request.WindowWidthPx <= 0 || request.WindowHeightPx <= 0 ||
                request.WidthPx <= 0 || request.HeightPx <= 0)
            {
                return null;
            }

            var watch = System.Diagnostics.Stopwatch.StartNew();
            System.Drawing.Bitmap printed = null;
            try
            {
                printed = new System.Drawing.Bitmap(request.WindowWidthPx, request.WindowHeightPx);
                using (var graphics = System.Drawing.Graphics.FromImage(printed))
                {
                    var context = graphics.GetHdc();
                    var printedOk = PrintWindow(request.WindowHandle, context, RenderFullContent);
                    graphics.ReleaseHdc(context);
                    if (!printedOk)
                    {
                        logger.Debug("Printing the window for the achievements picture failed.");
                        printed.Dispose();
                        return null;
                    }
                }

                var crop = new System.Drawing.Rectangle(request.OffsetX, request.OffsetY, request.WidthPx, request.HeightPx);
                var page = printed.Clone(crop, printed.PixelFormat);
                printed.Dispose();
                if (IsBlankOrSingleColour(page))
                {
                    logger.Debug("Achievements picture printed all one colour; nothing kept.");
                    page.Dispose();
                    return null;
                }

                watch.Stop();
                logger.Debug($"Achievements picture printed from its window in {watch.ElapsedMilliseconds} ms ({request.WidthPx}x{request.HeightPx}).");
                return new CapturedSnapshot { Drawing = page, CaptureMs = watch.Elapsed, How = "printwindow" };
            }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception || e is ArgumentException || e is InvalidOperationException || e is OutOfMemoryException)
            {
                logger.Error(e, "Failed to print the window for the achievements picture.");
                printed?.Dispose();
                return null;
            }
        }

        /// <summary>
        /// Renders a page that is on no screen (off screen, as in the test bench), where there is no window
        /// drawing to print. On a real screen this does nothing: the caller prints the window off its thread
        /// (<see cref="CaptureViaPrintWindow"/>), and copying the screen is never done.
        /// </summary>
        public static CapturedSnapshot Capture(FrameworkElement element)
        {
            if (element == null || element.ActualWidth <= 0 || element.ActualHeight <= 0)
            {
                return null;
            }

            var source = PresentationSource.FromVisual(element);
            var toDevice = source?.CompositionTarget?.TransformToDevice ?? Matrix.Identity;
            var widthPx = (int)Math.Round(element.ActualWidth * Math.Abs(toDevice.M11));
            var heightPx = (int)Math.Round(element.ActualHeight * Math.Abs(toDevice.M22));
            if (widthPx <= 0 || heightPx <= 0)
            {
                return null;
            }

            if (WindowOnScreen(element))
            {
                return null;
            }

            var watch = System.Diagnostics.Stopwatch.StartNew();
            var rendered = new RenderTargetBitmap(widthPx, heightPx,
                96 * Math.Abs(toDevice.M11), 96 * Math.Abs(toDevice.M22), PixelFormats.Pbgra32);
            rendered.Render(element);
            rendered.Freeze();
            watch.Stop();
            logger.Debug($"Achievements picture rendered in {watch.ElapsedMilliseconds} ms ({widthPx}x{heightPx}).");
            return new CapturedSnapshot { Source = rendered, CaptureMs = watch.Elapsed, How = "rendered" };
        }

        /// <summary>Whether sampled pixels are all the same colour, as a failed print or an empty page would be.</summary>
        public static bool IsBlankOrSingleColour(System.Drawing.Bitmap bitmap)
        {
            if (bitmap == null || bitmap.Width <= 0 || bitmap.Height <= 0)
            {
                return true;
            }

            var rect = new System.Drawing.Rectangle(0, 0, bitmap.Width, bitmap.Height);
            var data = bitmap.LockBits(rect, System.Drawing.Imaging.ImageLockMode.ReadOnly, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            try
            {
                var stride = data.Stride;
                var width = bitmap.Width;
                var height = bitmap.Height;
                var stepX = Math.Max(1, width / 128);
                var stepY = Math.Max(1, height / 128);
                var scan = data.Scan0;
                // Sample straight from Scan0 without copying the whole ~20 MB bitmap.
                var first = Marshal.ReadInt32(scan, 0);
                for (var y = 0; y < height; y += stepY)
                {
                    var rowOffset = y * stride;
                    for (var x = 0; x < width; x += stepX)
                    {
                        if (Marshal.ReadInt32(scan, rowOffset + x * 4) != first)
                        {
                            return false;
                        }
                    }
                }

                return true;
            }
            finally
            {
                bitmap.UnlockBits(data);
            }
        }

        /// <summary>Whether sampled pixels are all the same colour. Pixels are 4 bytes each, rows stride bytes apart.</summary>
        public static bool IsBlankOrSingleColour(BitmapSource source)
        {
            if (source == null || source.PixelWidth <= 0 || source.PixelHeight <= 0)
            {
                return true;
            }

            if (source.Format.BitsPerPixel != 32)
            {
                return false;
            }

            var stride = source.PixelWidth * 4;
            var bytes = new byte[stride * source.PixelHeight];
            source.CopyPixels(bytes, stride, 0);
            return AllSameColour(bytes, stride, source.PixelWidth, source.PixelHeight);
        }

        private static bool AllSameColour(byte[] bytes, int stride, int width, int height)
        {
            // Sampled: one colour everywhere sampled is a blank picture, whatever hides between samples.
            var stepX = Math.Max(1, width / 128);
            var stepY = Math.Max(1, height / 128);
            var red = bytes[2];
            var green = bytes[1];
            var blue = bytes[0];
            var alpha = bytes[3];
            for (var y = 0; y < height; y += stepY)
            {
                for (var x = 0; x < width; x += stepX)
                {
                    var at = y * stride + x * 4;
                    if (at + 3 >= bytes.Length || bytes[at] != blue || bytes[at + 1] != green ||
                        bytes[at + 2] != red || bytes[at + 3] != alpha)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static bool OnSomeScreen(FrameworkElement element)
        {
            try
            {
                var point = element.PointToScreen(new Point(0, 0));
                var screens = System.Windows.Forms.Screen.AllScreens;
                foreach (var screen in screens)
                {
                    var bounds = screen.Bounds;
                    if (point.X >= bounds.Left && point.X < bounds.Right && point.Y >= bounds.Top && point.Y < bounds.Bottom)
                    {
                        return true;
                    }
                }

                return false;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // The key in the PNG: ours, and as a plain comment too. Read back here and through the metadata.
        private const string KeyKeyword = "AtrioSnapshotKey";
        private const string CommentKeyword = "Comment";
        private static readonly byte[] PngSignature = { 137, 80, 78, 71, 13, 10, 26, 10 };

        private static byte[] WithTextChunks(byte[] png, string text)
        {
            var iend = FindChunk(png, "IEND");
            if (iend < 0 || text == null)
            {
                return null;
            }

            var chunks = new List<byte[]>();
            foreach (var keyword in new[] { KeyKeyword, CommentKeyword })
            {
                chunks.Add(TextChunk(keyword, text));
            }

            var result = new byte[png.Length + chunks.Sum(a => a.Length)];
            Buffer.BlockCopy(png, 0, result, 0, iend);
            var at = iend;
            foreach (var chunk in chunks)
            {
                Buffer.BlockCopy(chunk, 0, result, at, chunk.Length);
                at += chunk.Length;
            }

            Buffer.BlockCopy(png, iend, result, at, png.Length - iend);
            return result;
        }

        private static int FindChunk(byte[] png, string want)
        {
            if (png == null || png.Length < PngSignature.Length)
            {
                return -1;
            }

            for (var i = 0; i < PngSignature.Length; i++)
            {
                if (png[i] != PngSignature[i])
                {
                    return -1;
                }
            }

            var at = PngSignature.Length;
            while (at + 8 <= png.Length)
            {
                var length = (png[at] << 24) | (png[at + 1] << 16) | (png[at + 2] << 8) | png[at + 3];
                if (length < 0 || at + 12 + length > png.Length)
                {
                    return -1;
                }

                if (Encoding.ASCII.GetString(png, at + 4, 4) == want)
                {
                    return at;
                }

                at += 12 + length;
            }

            return -1;
        }

        private static byte[] TextChunk(string keyword, string text)
        {
            var keyBytes = Encoding.ASCII.GetBytes(keyword);
            var textBytes = Encoding.UTF8.GetBytes(text);
            var dataLength = keyBytes.Length + 1 + textBytes.Length;
            var chunk = new byte[dataLength + 12];
            chunk[0] = (byte)(dataLength >> 24);
            chunk[1] = (byte)(dataLength >> 16);
            chunk[2] = (byte)(dataLength >> 8);
            chunk[3] = (byte)dataLength;
            Encoding.ASCII.GetBytes("tEXt", 0, 4, chunk, 4);
            Buffer.BlockCopy(keyBytes, 0, chunk, 8, keyBytes.Length);
            Buffer.BlockCopy(textBytes, 0, chunk, 9 + keyBytes.Length, textBytes.Length);
            var crc = Crc32(chunk, 4, 4 + dataLength);
            chunk[8 + dataLength] = (byte)(crc >> 24);
            chunk[9 + dataLength] = (byte)(crc >> 16);
            chunk[10 + dataLength] = (byte)(crc >> 8);
            chunk[11 + dataLength] = (byte)crc;
            return chunk;
        }

        private static uint[] crcTable;

        private static uint Crc32(byte[] bytes, int offset, int count)
        {
            // PNG CRC-32. The table is built once; this runs off the thread of the window.
            if (crcTable == null)
            {
                crcTable = new uint[256];
                for (uint n = 0; n < 256; n++)
                {
                    var c = n;
                    for (var k = 0; k < 8; k++)
                    {
                        c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
                    }

                    crcTable[n] = c;
                }
            }

            var crc = 0xFFFFFFFFu;
            for (var i = offset; i < offset + count; i++)
            {
                crc = crcTable[(crc ^ bytes[i]) & 0xFF] ^ (crc >> 8);
            }

            return crc ^ 0xFFFFFFFFu;
        }

        private static SnapshotKey ReadKeyFromPngText(Stream stream)
        {
            try
            {
                if (!stream.CanSeek || !Matches(stream, PngSignature, 0))
                {
                    return null;
                }

                stream.Position = PngSignature.Length;
                string ours = null, comment = null;
                var header = new byte[8];
                while (stream.Read(header, 0, header.Length) == header.Length)
                {
                    var length = (header[0] << 24) | (header[1] << 16) | (header[2] << 8) | header[3];
                    var type = Encoding.ASCII.GetString(header, 4, 4);
                    if (length < 0 || length > 64 * 1024 * 1024)
                    {
                        return null;
                    }

                    if (type == "tEXt")
                    {
                        var data = new byte[length];
                        if (stream.Read(data, 0, data.Length) != data.Length)
                        {
                            return null;
                        }

                        var split = Array.IndexOf(data, (byte)0);
                        if (split > 0)
                        {
                            var keyword = Encoding.ASCII.GetString(data, 0, split);
                            var text = Encoding.UTF8.GetString(data, split + 1, data.Length - split - 1);
                            if (keyword == KeyKeyword)
                            {
                                ours = text;
                            }
                            else if (keyword == CommentKeyword && comment == null)
                            {
                                comment = text;
                            }
                        }
                    }
                    else
                    {
                        if (!stream.CanSeek)
                        {
                            return null;
                        }

                        stream.Position += length;
                    }

                    stream.Position += 4;
                    if (type == "IEND")
                    {
                        break;
                    }
                }

                return SnapshotKey.FromJson(ours) ?? SnapshotKey.FromJson(comment);
            }
            catch (Exception e) when (e is IOException || e is NotSupportedException)
            {
                return null;
            }
        }

        private static bool Matches(Stream stream, byte[] bytes, long at)
        {
            stream.Position = at;
            var read = new byte[bytes.Length];
            if (stream.Read(read, 0, read.Length) != read.Length)
            {
                return false;
            }

            for (var i = 0; i < bytes.Length; i++)
            {
                if (read[i] != bytes[i])
                {
                    return false;
                }
            }

            return true;
        }

        private static SnapshotKey ReadKey(BitmapFrame frame)
        {
            try
            {
                var meta = frame.Metadata as BitmapMetadata;
                if (meta != null && meta.GetQuery(MetaQuery) is string text)
                {
                    return SnapshotKey.FromJson(text);
                }
            }
            catch (Exception)
            {
                // No key, no picture: it will not be shown.
            }

            return null;
        }

        private static bool WriteAll(string path, byte[] bytes)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temp = path + ".tmp";
            File.WriteAllBytes(temp, bytes);
            if (File.Exists(path))
            {
                File.Delete(path);
            }

            File.Move(temp, path);
            return true;
        }
    }

    /// <summary>
    /// Decides whether the achievements picture may be attempted for a mounted page instance:
    /// once per mounted page, never again for that same instance whether the attempt succeeded or not.
    /// </summary>
    public sealed class SnapshotCaptureGate
    {
        private static readonly object Marker = new object();
        private readonly ConditionalWeakTable<object, object> attempted = new ConditionalWeakTable<object, object>();

        public bool HasAttempted(object page)
        {
            return page != null && attempted.TryGetValue(page, out _);
        }

        public bool ShouldStartTimer(object page)
        {
            return page != null && !HasAttempted(page);
        }

        public bool TryBeginAttempt(object page)
        {
            if (page == null || HasAttempted(page))
            {
                return false;
            }

            attempted.Add(page, Marker);
            return true;
        }
    }
}
