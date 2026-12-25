using Playnite.Common;
using Playnite.Database;
using Playnite.SDK;
using Playnite.Settings;
using SqlNado;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PixelFormat = System.Windows.Media.PixelFormat;

namespace Playnite.Atrio
{
    /// <summary>
    /// Keeps small copies of library pictures at the size the views ask for, in one file of the data folder.
    /// A copy belongs to one file with its date and length, one size and one scaling mode; anything else is
    /// decoded again. Saving happens on a thread of its own and losing a copy is harmless.
    /// </summary>
    public static class ThumbnailCache
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        // 512 MB, not 300: a 200-pixel cover kept as raw pixels takes 213 KB, so the 2,075 games of the test
        // library need about 442 MB. With 300 MB the walk still had to decode originals for the covers thrown
        // away, and stayed at 35 % less instead of the 40 % asked for.
        public const long DefaultLimitBytes = 512L * 1024 * 1024;

        private static readonly object storeLock = new object();
        private static ThumbnailCacheStore store;
        private static bool closed;

        /// <summary>Tests point the file somewhere else and Reset.</summary>
        public static string TestPath { get; set; }

        /// <summary>The room the copies may take in the file.</summary>
        public static long LimitBytes { get; set; } = DefaultLimitBytes;

        public static string DefaultPath => Path.Combine(PlaynitePaths.DataCachePath, "library-images.db");

        public static void Reset()
        {
            lock (storeLock)
            {
                store?.Dispose();
                store = null;
                closed = false;
            }
        }

        /// <summary>
        /// Stops the background thread and closes the file for good, letting the queued copies go: the window may
        /// still paint after this, and that must not open the file again.
        /// </summary>
        public static void Shutdown()
        {
            ThumbnailCacheStore closing;
            lock (storeLock)
            {
                closed = true;
                closing = store;
                store = null;
            }

            if (closing == null)
            {
                return;
            }

            // A file another program keeps busy gets half a second; SQLite recovers its journal the next time.
            var thread = new Thread(closing.Dispose) { IsBackground = true, Name = "Atrio library pictures closing" };
            thread.Start();
            thread.Join(500);
        }

        /// <summary>Waits until the copies asked for so far are written, for tests.</summary>
        public static bool WaitIdle(TimeSpan timeout)
        {
            var current = store;
            return current == null || current.WaitIdle(timeout);
        }

        private static ThumbnailCacheStore GetStore()
        {
            var current = store;
            if (current != null)
            {
                return current;
            }

            lock (storeLock)
            {
                if (store == null && !closed)
                {
                    var path = TestPath ?? DefaultPath;
                    store = new ThumbnailCacheStore(path, LimitBytes);
                }

                return store;
            }
        }

        /// <summary>
        /// Key of the copy of a library file. It carries the file, its date and length on disk, the size asked
        /// for and how it is scaled, so changing any of them asks for another copy.
        /// </summary>
        public static string MakeKey(string filePath, DateTime modifiedUtc, long length, BitmapLoadProperties properties)
        {
            return string.Format(
                CultureInfo.InvariantCulture,
                "{0}|{1}|{2}|{3}|{4}|{5}|{6}|{7}|{8}",
                filePath,
                modifiedUtc.Ticks,
                length,
                properties.MaxDecodePixelWidth,
                properties.MaxDecodePixelHeight,
                properties.DpiScale?.DpiScaleX ?? 0,
                properties.DpiScale?.DpiScaleY ?? 0,
                (int)properties.Scaling,
                properties.DpiScale == null ? 0 : 1);
        }

        private static bool WantsSmallCopy(bool cached, BitmapLoadProperties properties)
        {
            return cached &&
                properties != null &&
                properties.Scaling != ImageLoadScaling.None &&
                (properties.MaxDecodePixelWidth > 0 || properties.MaxDecodePixelHeight > 0);
        }

        /// <summary>
        /// The picture of a file of the library. Library pictures asked for at a size are kept small in the
        /// store; full backgrounds, resources, web addresses and the rest take the same path as before.
        /// </summary>
        public static BitmapSource GetLibraryImage(GameDatabase database, string dbPath, bool cached, BitmapLoadProperties properties)
        {
            if (database == null)
            {
                return null;
            }

            if (!WantsSmallCopy(cached, properties))
            {
                return database.GetFileAsImage(dbPath, properties);
            }

            string key = null;
            string filePath = null;
            try
            {
                filePath = database.GetFullFilePath(dbPath);
                var info = new FileInfo(filePath);
                if (!info.Exists)
                {
                    return database.GetFileAsImage(dbPath, properties);
                }

                key = MakeKey(filePath, info.LastWriteTimeUtc, info.Length, properties);
                if (TryGet(key, out var copy))
                {
                    return copy;
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Debug(e, "Failed to look for a saved copy of a library picture.");
                key = null;
            }

            var image = database.GetFileAsImage(dbPath, properties);
            if (image != null && key != null)
            {
                try
                {
                    // Only keep it for the file as it was read: one that changed meanwhile gets its own copy.
                    var info = new FileInfo(filePath);
                    if (info.Exists && MakeKey(filePath, info.LastWriteTimeUtc, info.Length, properties) == key)
                    {
                        Remember(key, image);
                    }
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    logger.Debug(e, "Failed to keep a library picture.");
                }
            }

            return image;
        }

        public static bool TryGet(string key, out BitmapSource image)
        {
            image = null;
            if (string.IsNullOrEmpty(key))
            {
                return false;
            }

            try
            {
                var current = GetStore();
                return current != null && current.TryGet(key, out image);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Debug(e, "Failed to read a saved copy of a library picture.");
                image = null;
                return false;
            }
        }

        public static void Remember(string key, BitmapSource image)
        {
            if (string.IsNullOrEmpty(key) || image == null)
            {
                return;
            }

            try
            {
                GetStore()?.Put(key, image);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Debug(e, "Failed to queue a copy of a library picture.");
            }
        }
    }

    /// <summary>
    /// One SQLite file with the small copies: the blob holds the pixels of the picture already decoded at the
    /// size asked for, so it looks the same as decoding the original. Reads use their own connection and never
    /// wait for writes; every failure leaves the program working as if there were no store.
    /// </summary>
    public sealed class ThumbnailCacheStore : IDisposable
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private const int QueueCapacity = 32;
        private const long MaxEntryBytes = 16L * 1024 * 1024;

        public string FilePath { get; }
        public long LimitBytes { get; }

        private readonly Func<DateTime> clock;
        private readonly object readLock = new object();
        private readonly object writeLock = new object();
        private readonly object stateLock = new object();
        private readonly BlockingCollection<PutJob> jobs = new BlockingCollection<PutJob>(new ConcurrentQueue<PutJob>(), QueueCapacity);
        private readonly ConcurrentDictionary<string, byte> pendingKeys = new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, long> pendingTouches = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        private readonly ConcurrentDictionary<string, long> touchedRecently = new ConcurrentDictionary<string, long>(StringComparer.Ordinal);
        private readonly Thread worker;
        private readonly System.Threading.Timer touchTimer;
        private SQLiteDatabase reader;
        private SQLiteDatabase writer;
        private SQLiteStatement getStatement;
        private SQLiteStatement putInfoStatement;
        private SQLiteStatement putDataStatement;
        private SQLiteStatement touchStatement;
        private SQLiteStatement deleteInfoStatement;
        private SQLiteStatement deleteDataStatement;
        private SQLiteStatement bytesStatement;
        private byte[] saveBuffer;
        private volatile bool available;
        private volatile bool corrupted;
        private int busy;
        private int disposed;
        private long retryAtTicks;
        private int retryDelayMs = 250;
        private long totalBytes;
        private long writesSinceCount;

        private sealed class ImageRow
        {
            public byte[] Data { get; set; }
            public int Width { get; set; }
            public int Height { get; set; }
            public double DpiX { get; set; }
            public double DpiY { get; set; }
        }

        private sealed class SizeRow
        {
            public string Key { get; set; }
            public long Bytes { get; set; }
        }

        private sealed class PutJob
        {
            public string Key;
            public BitmapSource Image;
            public int Format;
        }

        public ThumbnailCacheStore(string filePath, long limitBytes = ThumbnailCache.DefaultLimitBytes, Func<DateTime> clock = null)
        {
            if (limitBytes <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(limitBytes));
            }

            FilePath = filePath;
            LimitBytes = limitBytes;
            this.clock = clock ?? (() => DateTime.UtcNow);
            touchTimer = new System.Threading.Timer(state => FlushTouches(), null, Timeout.Infinite, Timeout.Infinite);
            Open();
            worker = new Thread(Work)
            {
                IsBackground = true,
                Name = "Atrio library pictures",
                Priority = ThreadPriority.BelowNormal
            };
            worker.Start();
        }

        /// <summary>Whether the store can be used right now. When false the caller works as before.</summary>
        public bool IsAvailable => available;

        /// <summary>Bytes of copies the store believes are in the file. The cap is applied to this.</summary>
        public long TotalBytes => Interlocked.Read(ref totalBytes);

        private long NowTicks() => clock().Ticks;

        private void Open()
        {
            try
            {
                var folder = Path.GetDirectoryName(FilePath);
                if (!string.IsNullOrEmpty(folder))
                {
                    Directory.CreateDirectory(folder);
                }

                var info = new FileInfo(FilePath);
                var db = new SQLiteDatabase(FilePath, SQLiteOpenOptions.SQLITE_OPEN_READWRITE | SQLiteOpenOptions.SQLITE_OPEN_CREATE);
                try
                {
                    db.BusyTimeout = 500;
                    db.SynchronousMode = SQLiteSynchronousMode.Normal;
                    db.JournalMode = SQLiteJournalMode.Wal;
                    db.ExecuteNonQuery(
                        "CREATE TABLE IF NOT EXISTS CoverInfo (" +
                        "Key TEXT PRIMARY KEY, Bytes INTEGER NOT NULL, Used INTEGER NOT NULL, " +
                        "Width INTEGER NOT NULL, Height INTEGER NOT NULL, DpiX REAL NOT NULL, DpiY REAL NOT NULL, Format INTEGER NOT NULL)");
                    db.ExecuteNonQuery("CREATE TABLE IF NOT EXISTS CoverData (Key TEXT PRIMARY KEY, Data BLOB NOT NULL)");
                    var total = db.ExecuteScalar<long>("SELECT COALESCE(SUM(Bytes), 0) FROM CoverInfo");

                    var read = new SQLiteDatabase(FilePath, SQLiteOpenOptions.SQLITE_OPEN_READWRITE);
                    read.BusyTimeout = 500;
                    read.SynchronousMode = SQLiteSynchronousMode.Normal;
                    read.JournalMode = SQLiteJournalMode.Wal;

                    var get = read.PrepareStatement(
                        "SELECT D.Data, I.Width, I.Height, I.DpiX, I.DpiY, I.Format FROM CoverInfo I " +
                        "JOIN CoverData D ON D.Key = I.Key WHERE I.Key = @key");
                    var putInfo = db.PrepareStatement(
                        "INSERT OR REPLACE INTO CoverInfo (Key, Bytes, Used, Width, Height, DpiX, DpiY, Format) " +
                        "VALUES (@key, @bytes, @used, @width, @height, @dpix, @dpiy, @format)");
                    var putData = db.PrepareStatement(
                        "INSERT OR REPLACE INTO CoverData (Key, Data) VALUES (@key, @data)");
                    var touch = db.PrepareStatement("UPDATE CoverInfo SET Used = @used WHERE Key = @key");
                    var deleteInfo = db.PrepareStatement("DELETE FROM CoverInfo WHERE Key = @key");
                    var deleteData = db.PrepareStatement("DELETE FROM CoverData WHERE Key = @key");
                    var bytes = db.PrepareStatement("SELECT Bytes FROM CoverInfo WHERE Key = @key");

                    lock (stateLock)
                    {
                        writer = db;
                        reader = read;
                        getStatement = get;
                        putInfoStatement = putInfo;
                        putDataStatement = putData;
                        touchStatement = touch;
                        deleteInfoStatement = deleteInfo;
                        deleteDataStatement = deleteData;
                        bytesStatement = bytes;
                        Interlocked.Exchange(ref totalBytes, total);
                        available = true;
                        corrupted = false;
                        retryDelayMs = 250;
                    }
                }
                catch
                {
                    db?.Dispose();
                    throw;
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                available = false;
                corrupted = !IsOutOfReach(e);
                retryAtTicks = DateTime.UtcNow.AddMilliseconds(retryDelayMs).Ticks;
                retryDelayMs = Math.Min(retryDelayMs * 2, 30000);
                logger.Debug(e, "The library picture store couldn't be opened; pictures are read as before.");
            }
        }

        private void CloseDatabases()
        {
            // Called only from the worker thread, with both locks held.
            try { getStatement?.Dispose(); } catch { }
            try { putInfoStatement?.Dispose(); } catch { }
            try { putDataStatement?.Dispose(); } catch { }
            try { touchStatement?.Dispose(); } catch { }
            try { deleteInfoStatement?.Dispose(); } catch { }
            try { deleteDataStatement?.Dispose(); } catch { }
            try { bytesStatement?.Dispose(); } catch { }
            getStatement = null;
            putInfoStatement = null;
            putDataStatement = null;
            touchStatement = null;
            deleteInfoStatement = null;
            deleteDataStatement = null;
            bytesStatement = null;
            try { reader?.Dispose(); } catch { }
            try { writer?.Dispose(); } catch { }
            reader = null;
            writer = null;
        }

        private void Recover()
        {
            lock (readLock)
            {
                lock (writeLock)
                {
                    if (Volatile.Read(ref disposed) != 0)
                    {
                        return;
                    }

                    CloseDatabases();
                    if (corrupted)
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
                            logger.Debug(e, "The broken library picture store couldn't be removed.");
                        }
                    }

                    Open();
                }
            }
        }

        private void Failed(Exception error, bool corrupt)
        {
            if (!available && retryAtTicks > DateTime.UtcNow.Ticks)
            {
                return;
            }

            lock (stateLock)
            {
                if (!available && retryAtTicks > DateTime.UtcNow.Ticks)
                {
                    return;
                }

                available = false;
                corrupted = corrupted || corrupt;
                retryAtTicks = DateTime.UtcNow.AddMilliseconds(retryDelayMs).Ticks;
                retryDelayMs = Math.Min(retryDelayMs * 2, 30000);
                logger.Debug(error, "The library picture store failed; the program goes on as before.");
            }

            // The saving thread sleeps until there is work: an empty job makes it see that it has to look again.
            try
            {
                jobs.TryAdd(new PutJob());
            }
            catch (InvalidOperationException)
            {
                // Closing.
            }
        }

        private static bool IsBusyOrLocked(Exception error)
        {
            if (error is SQLiteException sqlite)
            {
                return sqlite.Code == SQLiteErrorCode.SQLITE_BUSY ||
                    sqlite.Code == SQLiteErrorCode.SQLITE_LOCKED ||
                    sqlite.Code == SQLiteErrorCode.SQLITE_BUSY_RECOVERY ||
                    sqlite.Code == SQLiteErrorCode.SQLITE_BUSY_SNAPSHOT ||
                    sqlite.Code == SQLiteErrorCode.SQLITE_LOCKED_SHAREDCACHE;
            }

            return false;
        }

        /// <summary>Whether the file may be fine and just can't be used now, so deleting it would be wrong.</summary>
        private static bool IsOutOfReach(Exception error)
        {
            if (IsBusyOrLocked(error) || error is UnauthorizedAccessException)
            {
                return true;
            }

            return error is SQLiteException sqlite &&
                (sqlite.Code == SQLiteErrorCode.SQLITE_CANTOPEN ||
                sqlite.Code == SQLiteErrorCode.SQLITE_READONLY ||
                sqlite.Code == SQLiteErrorCode.SQLITE_PERM ||
                sqlite.Code == SQLiteErrorCode.SQLITE_FULL);
        }

        private static bool IsCorrupt(Exception error)
        {
            if (error is SQLiteException sqlite)
            {
                return sqlite.Code == SQLiteErrorCode.SQLITE_CORRUPT ||
                    sqlite.Code == SQLiteErrorCode.SQLITE_NOTADB ||
                    sqlite.Code == SQLiteErrorCode.SQLITE_CORRUPT_VTAB ||
                    sqlite.Code == SQLiteErrorCode.SQLITE_IOERR;
            }

            return true;
        }

        public bool TryGet(string key, out BitmapSource image)
        {
            image = null;
            if (Volatile.Read(ref disposed) != 0 || !available)
            {
                return false;
            }

            BitmapSource decoded = null;
            lock (readLock)
            {
                if (!available || reader == null || getStatement == null)
                {
                    return false;
                }

                try
                {
                    getStatement.Reset();
                    getStatement.ClearBindings();
                    getStatement.BindParameter("@key", key);
                    if (getStatement.StepOne() != 0)
                    {
                        return false;
                    }

                    var width = getStatement.GetColumnInt32(1);
                    var height = getStatement.GetColumnInt32(2);
                    var dpiX = getStatement.GetColumnDouble(3);
                    var dpiY = getStatement.GetColumnDouble(4);
                    var format = getStatement.GetColumnInt32(5);
                    if (width <= 0 || height <= 0)
                    {
                        return false;
                    }

                    try
                    {
                        // A new array on every read, on purpose: with a buffer kept for reads the full collections hardly
                        // ran and the pictures already dropped kept their native pixels.
                        var data = getStatement.GetColumnByteArray(0);
                        if (data != null && data.Length > 0)
                        {
                            decoded = Decode(data, data.Length, width, height, dpiX, dpiY, format);
                        }
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException))
                    {
                        logger.Debug(e, "A saved library picture couldn't be decoded; the original is read instead.");
                        decoded = null;
                    }
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    if (IsBusyOrLocked(e))
                    {
                        logger.Debug(e, "The library picture store is busy; the picture is read as before.");
                    }
                    else
                    {
                        Failed(e, IsCorrupt(e));
                    }

                    return false;
                }
                finally
                {
                    try { getStatement?.Reset(); } catch { }
                }
            }

            if (decoded == null)
            {
                return false;
            }

            image = decoded;
            RememberTouch(key);
            return true;
        }

        private void RememberTouch(string key)
        {
            var now = NowTicks();
            if (touchedRecently.TryGetValue(key, out var last))
            {
                if (now - last < TimeSpan.FromMinutes(5).Ticks)
                {
                    return;
                }

                if (!touchedRecently.TryUpdate(key, now, last))
                {
                    return;
                }
            }
            else if (!touchedRecently.TryAdd(key, now))
            {
                return;
            }

            pendingTouches[key] = now;
            if (pendingTouches.Count == 1)
            {
                try { touchTimer?.Change(60000, 60000); } catch { }
            }
        }

        public void Put(string key, BitmapSource image)
        {
            if (Volatile.Read(ref disposed) != 0 || image == null || !available)
            {
                return;
            }

            if (!pendingKeys.TryAdd(key, 1))
            {
                return;
            }

            var job = new PutJob { Key = key, Image = image };
            if (!jobs.TryAdd(job))
            {
                pendingKeys.TryRemove(key, out _);
            }
        }

        private void Work()
        {
            try
            {
                while (Volatile.Read(ref disposed) == 0)
                {
                    // Nothing to save: sleep until work arrives, there is nothing to poll for. Only a store that
                    // couldn't be opened has a time to look at it again.
                    var timeout = Timeout.Infinite;
                    if (!available)
                    {
                        var wait = (retryAtTicks - DateTime.UtcNow.Ticks) / TimeSpan.TicksPerMillisecond;
                        timeout = (int)Math.Max(0, Math.Min(wait, 30000));
                    }

                    bool taken;
                    PutJob job;
                    try
                    {
                        taken = jobs.TryTake(out job, timeout);
                    }
                    catch (InvalidOperationException)
                    {
                        break;
                    }

                    if (Volatile.Read(ref disposed) != 0)
                    {
                        break;
                    }

                    if (taken && job.Key == null)
                    {
                        continue;
                    }

                    if (taken)
                    {
                        Interlocked.Increment(ref busy);
                        try
                        {
                            ProcessPut(job);
                            FlushTouches();
                        }
                        finally
                        {
                            Interlocked.Decrement(ref busy);
                            pendingKeys.TryRemove(job.Key, out _);
                        }
                    }
                    else if (!available && retryAtTicks <= DateTime.UtcNow.Ticks)
                    {
                        Recover();
                    }
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Debug(e, "The library picture store stopped saving copies.");
                available = false;
            }
        }

        private void ProcessPut(PutJob job)
        {
            if (!available)
            {
                return;
            }

            byte[] pixels;
            try
            {
                pixels = Encode(job.Image, out var format);
                job.Format = format;
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Debug(e, "A library picture couldn't be prepared to be kept.");
                return;
            }

            if (pixels == null || pixels.Length == 0)
            {
                return;
            }

            lock (writeLock)
            {
                if (!available || writer == null)
                {
                    return;
                }

                try
                {
                    var used = NowTicks();
                    long old = 0;
                    try
                    {
                        bytesStatement.Reset();
                        bytesStatement.ClearBindings();
                        bytesStatement.BindParameter("@key", job.Key);
                        if (bytesStatement.StepOne() == 0)
                        {
                            old = bytesStatement.GetColumnInt64(0);
                        }
                    }
                    catch (Exception e) when (!(e is OutOfMemoryException))
                    {
                        old = 0;
                    }
                    finally
                    {
                        try { bytesStatement?.Reset(); } catch { }
                    }

                    putInfoStatement.Reset();
                    putInfoStatement.ClearBindings();
                    putInfoStatement.BindParameter("@key", job.Key);
                    putInfoStatement.BindParameter("@bytes", (long)pixels.Length);
                    putInfoStatement.BindParameter("@used", used);
                    putInfoStatement.BindParameter("@width", job.Image.PixelWidth);
                    putInfoStatement.BindParameter("@height", job.Image.PixelHeight);
                    putInfoStatement.BindParameter("@dpix", job.Image.DpiX);
                    putInfoStatement.BindParameter("@dpiy", job.Image.DpiY);
                    putInfoStatement.BindParameter("@format", job.Format);
                    putDataStatement.Reset();
                    putDataStatement.ClearBindings();
                    putDataStatement.BindParameter("@key", job.Key);
                    putDataStatement.BindParameter("@data", pixels);
                    writer.BeginTransaction(SQLiteTransactionType.Deferred);
                    try
                    {
                        putInfoStatement.StepOne();
                        putInfoStatement.Reset();
                        putDataStatement.StepOne();
                        putDataStatement.Reset();
                        writer.Commit();
                    }
                    catch
                    {
                        try { putInfoStatement.Reset(); } catch { }
                        try { putDataStatement.Reset(); } catch { }
                        try { writer.Rollback(); } catch { }
                        throw;
                    }

                    var total = Interlocked.Add(ref totalBytes, pixels.Length - old);
                    var count = Interlocked.Increment(ref writesSinceCount);
                    if (total > LimitBytes || count >= 32)
                    {
                        Interlocked.Exchange(ref writesSinceCount, 0);
                        long actual = writer.ExecuteScalar<long>("SELECT COALESCE(SUM(Bytes), 0) FROM CoverInfo");
                        Interlocked.Exchange(ref totalBytes, actual);
                        if (actual > LimitBytes)
                        {
                            TrimLocked(actual);
                        }
                    }
                }
                catch (Exception e) when (!(e is OutOfMemoryException))
                {
                    if (IsBusyOrLocked(e))
                    {
                        logger.Debug(e, "The library picture store is busy; a copy is dropped.");
                    }
                    else
                    {
                        Failed(e, IsCorrupt(e));
                    }
                }
            }
        }

        private void TrimLocked(long actual)
        {
            if (!available || writer == null)
            {
                return;
            }

            try
            {
                FlushTouchesLocked();
                var target = Math.Max(0, (long)(LimitBytes * 0.85));
                var rows = writer.Load<SizeRow>("SELECT Key, Bytes FROM CoverInfo ORDER BY Used ASC, rowid ASC").ToList();
                var remove = new List<string>();
                long remaining = actual;
                foreach (var row in rows)
                {
                    if (remaining <= target)
                    {
                        break;
                    }

                    remove.Add(row.Key);
                    remaining -= row.Bytes;
                }

                if (remove.Count == 0)
                {
                    remaining = writer.ExecuteScalar<long>("SELECT COALESCE(SUM(Bytes), 0) FROM CoverInfo");
                    Interlocked.Exchange(ref totalBytes, remaining);
                    return;
                }

                writer.BeginTransaction(SQLiteTransactionType.Immediate);
                try
                {
                    foreach (var key in remove)
                    {
                        deleteInfoStatement.Reset();
                        deleteInfoStatement.ClearBindings();
                        deleteInfoStatement.BindParameter("@key", key);
                        deleteInfoStatement.StepOne();
                        deleteInfoStatement.Reset();
                        deleteDataStatement.Reset();
                        deleteDataStatement.ClearBindings();
                        deleteDataStatement.BindParameter("@key", key);
                        deleteDataStatement.StepOne();
                        deleteDataStatement.Reset();
                    }

                    writer.Commit();
                }
                catch
                {
                    try { writer.Rollback(); } catch { }
                    throw;
                }

                remaining = writer.ExecuteScalar<long>("SELECT COALESCE(SUM(Bytes), 0) FROM CoverInfo");
                Interlocked.Exchange(ref totalBytes, remaining);
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                if (IsBusyOrLocked(e))
                {
                    logger.Debug(e, "The library picture store is busy; trimming waits.");
                }
                else
                {
                    Failed(e, IsCorrupt(e));
                }
            }
        }

        private void FlushTouches()
        {
            if (pendingTouches.IsEmpty || !available)
            {
                return;
            }

            lock (writeLock)
            {
                FlushTouchesLocked();
            }
        }

        private void FlushTouchesLocked()
        {
            if (pendingTouches.IsEmpty || !available || writer == null)
            {
                return;
            }

            try
            {
                var keys = new List<KeyValuePair<string, long>>();
                foreach (var entry in pendingTouches)
                {
                    if (pendingTouches.TryRemove(entry.Key, out var usedAt))
                    {
                        keys.Add(new KeyValuePair<string, long>(entry.Key, usedAt));
                    }
                }

                if (keys.Count == 0)
                {
                    return;
                }

                if (pendingTouches.IsEmpty)
                {
                    try { touchTimer?.Change(Timeout.Infinite, Timeout.Infinite); } catch { }
                }

                writer.BeginTransaction(SQLiteTransactionType.Deferred);
                try
                {
                    foreach (var key in keys)
                    {
                        touchStatement.Reset();
                        touchStatement.ClearBindings();
                        touchStatement.BindParameter("@used", key.Value);
                        touchStatement.BindParameter("@key", key.Key);
                        touchStatement.StepOne();
                        touchStatement.Reset();
                    }

                    writer.Commit();
                }
                catch
                {
                    try { writer.Rollback(); } catch { }
                    throw;
                }
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                if (IsBusyOrLocked(e))
                {
                    logger.Debug(e, "The library picture store is busy; uses of pictures wait.");
                }
                else
                {
                    Failed(e, IsCorrupt(e));
                }
            }
        }

        private static bool HasTransparency(BitmapSource image)
        {
            var format = image.Format;
            if (format == PixelFormats.Bgra32 ||
                format == PixelFormats.Pbgra32 ||
                format == PixelFormats.Rgba64 ||
                format == PixelFormats.Prgba64 ||
                format == PixelFormats.Rgba128Float ||
                format == PixelFormats.Prgba128Float)
            {
                return true;
            }

            if (format == PixelFormats.Indexed1 ||
                format == PixelFormats.Indexed2 ||
                format == PixelFormats.Indexed4 ||
                format == PixelFormats.Indexed8)
            {
                var palette = image.Palette;
                return palette != null && palette.Colors.Any(color => color.A != 255);
            }

            return false;
        }

        // Only for the saving thread: the array it returns is used again by the next call.
        private byte[] Encode(BitmapSource image, out int format)
        {
            // WPF paints Bgr32 and Pbgra32 copies as they come; any other format it converts again on every paint,
            // on the thread that draws. Raw pixels are lossless, so a copy is read back with no decode.
            var transparent = HasTransparency(image);
            var pixelFormat = transparent ? PixelFormats.Pbgra32 : PixelFormats.Bgr32;
            format = transparent ? 3 : 1;

            BitmapSource source = image;
            if (image.Format != pixelFormat)
            {
                source = new FormatConvertedBitmap(image, pixelFormat, null, 0);
            }

            var stride = source.PixelWidth * 4;
            var length = (long)stride * source.PixelHeight;
            if (length > MaxEntryBytes)
            {
                return null;
            }

            // Kept when the size repeats, as it does for most covers: the whole array is what gets saved.
            if (saveBuffer == null || saveBuffer.Length != length)
            {
                saveBuffer = new byte[length];
            }

            source.CopyPixels(saveBuffer, stride, 0);
            return saveBuffer;
        }

        private static BitmapSource Decode(byte[] data, int length, int width, int height, double dpiX, double dpiY, int format)
        {
            var stride = width * 4;
            if (width <= 0 || height <= 0 || data == null || length < (long)stride * height || data.Length < length)
            {
                return null;
            }

            var pixelFormat = StoredFormat(format);
            if (pixelFormat == default(PixelFormat))
            {
                return null;
            }

            var image = BitmapSource.Create(width, height, dpiX, dpiY, pixelFormat, null, data, stride);
            image.Freeze();
            return image;
        }

        private static PixelFormat StoredFormat(int format)
        {
            switch (format)
            {
                case 1:
                    return PixelFormats.Bgr32;
                case 3:
                    return PixelFormats.Pbgra32;
                default:
                    return default(PixelFormat);
            }
        }

        /// <summary>For tests: waits until queued copies are written or the time is up.</summary>
        public bool WaitIdle(TimeSpan timeout)
        {
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                if (jobs.Count == 0 && Volatile.Read(ref busy) == 0 && pendingKeys.IsEmpty)
                {
                    return true;
                }

                Thread.Sleep(10);
            }

            return jobs.Count == 0 && Volatile.Read(ref busy) == 0 && pendingKeys.IsEmpty;
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) != 0)
            {
                return;
            }

            try
            {
                jobs.CompleteAdding();
            }
            catch
            {
            }

            try
            {
                touchTimer?.Dispose();
            }
            catch
            {
            }

            // The uses still waiting are written now, as the program asks to close.
            lock (writeLock)
            {
                FlushTouchesLocked();
            }

            lock (stateLock)
            {
                available = false;
            }

            try
            {
                worker?.Join(TimeSpan.FromMilliseconds(400));
            }
            catch
            {
            }

            lock (readLock)
            {
                lock (writeLock)
                {
                    CloseDatabases();
                }
            }

            try { jobs.Dispose(); } catch { }
        }
    }
}
