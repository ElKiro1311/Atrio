using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;

namespace Playnite.Common
{
    /// <summary>
    /// Reads files that travel inside the zips of Resources\ (the texts of the add-ons that come with Atrio and the
    /// emulator sheets) with what .NET brings. A missing zip is simply ignored; a broken one is reported once and the
    /// program goes on with whatever loose files there are.
    /// </summary>
    public static class ArchivedFiles
    {
        public const string ExtensionTextsFileName = "ExtensionTexts.zip";
        public const string EmulatorSheetsFileName = "EmulatorSheets.zip";

        private static readonly ILogger logger = LogManager.GetLogger();
        private static readonly object sync = new object();
        private static readonly Dictionary<string, ZipArchive> opened = new Dictionary<string, ZipArchive>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static string ArchivePath(string programPath, string fileName)
        {
            return Path.Combine(programPath, "Resources", fileName);
        }

        private static ZipArchive Open(string archivePath)
        {
            if (string.IsNullOrEmpty(archivePath) || failed.Contains(archivePath))
            {
                return null;
            }

            if (opened.TryGetValue(archivePath, out var archive))
            {
                return archive;
            }

            if (!File.Exists(archivePath))
            {
                return null;
            }

            try
            {
                var stream = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                archive = new ZipArchive(stream, ZipArchiveMode.Read);
                opened[archivePath] = archive;
                return archive;
            }
            catch (Exception e)
            {
                failed.Add(archivePath);
                logger.Error(e, $"Failed to read {Path.GetFileName(archivePath)}: {e.Message}");
                return null;
            }
        }

        private static ZipArchiveEntry Find(ZipArchive archive, string entryName)
        {
            var wanted = entryName.Replace('\\', '/');
            return archive.Entries.FirstOrDefault(a => string.Equals(a.FullName.Replace('\\', '/'), wanted, StringComparison.OrdinalIgnoreCase));
        }

        public static bool TryReadText(string archivePath, string entryName, out string text)
        {
            text = null;
            if (string.IsNullOrEmpty(entryName))
            {
                return false;
            }

            lock (sync)
            {
                var archive = Open(archivePath);
                if (archive == null)
                {
                    return false;
                }

                var entry = Find(archive, entryName);
                if (entry == null)
                {
                    return false;
                }

                try
                {
                    using (var stream = entry.Open())
                    using (var reader = new StreamReader(stream, Encoding.UTF8, true))
                    {
                        text = reader.ReadToEnd();
                    }

                    return true;
                }
                catch (Exception e) when (e is IOException || e is InvalidDataException)
                {
                    logger.Error(e, $"Failed to read {entryName} from {Path.GetFileName(archivePath)}: {e.Message}");
                    return false;
                }
            }
        }

        public static IList<string> EntryNames(string archivePath)
        {
            lock (sync)
            {
                var archive = Open(archivePath);
                if (archive == null)
                {
                    return new List<string>();
                }

                return archive.Entries.Where(a => !string.IsNullOrEmpty(a.Name)).Select(a => a.FullName.Replace('\\', '/')).ToList();
            }
        }
    }
}
