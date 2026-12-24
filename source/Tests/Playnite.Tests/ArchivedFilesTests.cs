using NUnit.Framework;
using Playnite.Common;
using Playnite.Emulators;
using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Windows;

namespace Playnite.Tests
{
    [TestFixture]
    public class ArchivedFilesTests
    {
        private sealed class CapturedLog : ILogger
        {
            public List<string> Errors { get; } = new List<string>();
            public void Debug(string message) { }
            public void Debug(Exception exception, string message) { }
            public void Error(string message) { Errors.Add(message); }
            public void Error(Exception exception, string message) { Errors.Add(message + " " + exception?.Message); }
            public void Info(string message) { }
            public void Info(Exception exception, string message) { }
            public void Warn(string message) { }
            public void Warn(Exception exception, string message) { }
            public void Trace(string message) { }
            public void Trace(Exception exception, string message) { }
        }

        private sealed class CapturedProvider : ILogProvider
        {
            public static readonly CapturedLog Log = new CapturedLog();
            public ILogger GetLogger(string loggerName) => Log;
        }

        [OneTimeSetUp]
        public void CaptureLog()
        {
            LogManager.Init(new CapturedProvider());
        }

        [SetUp]
        public void ClearLog()
        {
            CapturedProvider.Log.Errors.Clear();
        }

        private static string Texts(string key, string value)
        {
            return "<ResourceDictionary xmlns=\"http://schemas.microsoft.com/winfx/2006/xaml/presentation\" " +
                   "xmlns:x=\"http://schemas.microsoft.com/winfx/2006/xaml\" " +
                   "xmlns:sys=\"clr-namespace:System;assembly=mscorlib\">" +
                   $"<sys:String x:Key=\"{key}\">{value}</sys:String></ResourceDictionary>";
        }

        private static void Put(string root, string relative, string text)
        {
            var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text, new UTF8Encoding(false));
        }

        private static void Zip(string root, string relative, IDictionary<string, string> entries)
        {
            var path = Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var archive = ZipFile.Open(path, ZipArchiveMode.Create))
            {
                foreach (var pair in entries)
                {
                    var entry = archive.CreateEntry(pair.Key);
                    using (var stream = entry.Open())
                    using (var writer = new StreamWriter(stream, new UTF8Encoding(false)))
                    {
                        writer.Write(pair.Value);
                    }
                }
            }
        }

        private static string ReadTextsZip(string root, string addonDir, string fileName)
        {
            return ArchivedFiles.TryReadText(ArchivedFiles.ArchivePath(root, ArchivedFiles.ExtensionTextsFileName),
                $"Extensions/{addonDir}/Localization/{fileName}", out var text) ? text : null;
        }

        [Test]
        public void LooseTextWinsOverTheZipTest()
        {
            using (var temp = TempDirectory.Create())
            {
                var root = temp.TempPath;
                var addon = Path.Combine(root, "Extensions", "Test");
                Put(root, "Extensions/Test/Localization/en_US.xaml", Texts("Hello", "Loose"));
                Zip(root, "Resources/ExtensionTexts.zip", new Dictionary<string, string>
                {
                    ["Extensions/Test/Localization/en_US.xaml"] = Texts("Hello", "Zip")
                });

                var dictionary = Localization.ReadAddonLocalization(addon, root, "en_US.xaml");
                Assert.AreEqual("Loose", dictionary["Hello"]);
            }
        }

        [Test]
        public void TextComesFromTheZipWhenThereIsNoLooseOneTest()
        {
            using (var temp = TempDirectory.Create())
            {
                var root = temp.TempPath;
                var addon = Path.Combine(root, "Extensions", "Test");
                Zip(root, "Resources/ExtensionTexts.zip", new Dictionary<string, string>
                {
                    ["Extensions/Test/Localization/en_US.xaml"] = Texts("Hello", "Zip")
                });

                var dictionary = Localization.ReadAddonLocalization(addon, root, "en_US.xaml");
                Assert.AreEqual("Zip", dictionary["Hello"]);
            }
        }

        [Test]
        public void WithoutZipLooseTextsWorkAsBeforeTest()
        {
            using (var temp = TempDirectory.Create())
            {
                var root = temp.TempPath;
                var addon = Path.Combine(root, "Extensions", "Test");
                Put(root, "Extensions/Test/Localization/en_US.xaml", Texts("Hello", "Loose"));

                var dictionary = Localization.ReadAddonLocalization(addon, root, "en_US.xaml");
                Assert.AreEqual("Loose", dictionary["Hello"]);
                Assert.IsNull(Localization.ReadAddonLocalization(addon, root, "es_ES.xaml"));
            }
        }

        [Test]
        public void BrokenZipLeavesAtrioInEnglishAndLogsTheReasonTest()
        {
            using (var temp = TempDirectory.Create())
            {
                var root = temp.TempPath;
                var addon = Path.Combine(root, "Extensions", "Test");
                Put(root, "Resources/ExtensionTexts.zip", "not a zip at all");

                ResourceDictionary dictionary = null;
                Assert.DoesNotThrow(() => dictionary = Localization.ReadAddonLocalization(addon, root, "en_US.xaml"));
                Assert.IsNull(dictionary);
                Assert.AreEqual(Localization.SourceLanguageId, Localization.CurrentLanguage);
                Assert.IsTrue(CapturedProvider.Log.Errors.Any(a => a.Contains("ExtensionTexts.zip")),
                    "The log says why the zip could not be read: " + string.Join(" | ", CapturedProvider.Log.Errors));
            }
        }

        [Test]
        public void EmulatorSheetsFollowTheSameRuleTest()
        {
            using (var temp = TempDirectory.Create())
            {
                var root = temp.TempPath;
                Zip(root, "Resources/EmulatorSheets.zip", new Dictionary<string, string>
                {
                    ["Emulation/Platforms.yaml"] = "- Id: Zip\n  Name: Zip\n",
                    ["Emulation/Regions.yaml"] = "- Id: Zip\n  Name: Zip\n"
                });
                Put(root, "Emulation/Platforms.yaml", "- Id: Loose\n  Name: Loose\n");

                var platforms = Emulation.ReadPlatforms(root);
                Assert.AreEqual(1, platforms.Count);
                Assert.AreEqual("Loose", platforms[0].Id);
                Assert.AreEqual("Zip", Emulation.ReadRegions(root)[0].Id);

                File.Delete(Path.Combine(root, "Emulation", "Platforms.yaml"));
                Assert.AreEqual("Zip", Emulation.ReadPlatforms(root)[0].Id);
            }
        }
    }
}
