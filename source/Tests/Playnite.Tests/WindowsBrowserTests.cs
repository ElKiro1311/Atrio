using Microsoft.Web.WebView2.Core;
using NUnit.Framework;
using Playnite.SDK;
using Playnite.WebView;
using System;
using System.IO;

namespace Playnite.Tests
{
    /// <summary>
    /// The choice of the store browser, without any browser: which creator the factory calls for each
    /// combination of the experimental switch and the presence of the browser that Windows brings, and
    /// where each browser keeps its data. The creators are replaced by ones that only say who was called.
    /// </summary>
    [TestFixture]
    public class WindowsBrowserTests
    {
        private PlayniteSettings settings;
        private WebViewFactory factory;
        private string createdBy;
        private int availabilityChecks;

        [SetUp]
        public void SetUp()
        {
            settings = new PlayniteSettings();
            factory = new WebViewFactory(settings);
            createdBy = null;
            availabilityChecks = 0;
            factory.WindowsCreator = (viewSettings, offscreen) => { createdBy = "windows"; return null; };
            factory.CefCreator = (viewSettings, offscreen) => { createdBy = "cef"; return null; };
        }

        private void Available(bool available)
        {
            factory.WindowsAvailability = () => { availabilityChecks++; return available; };
        }

        [Test]
        public void OnlyATestBuildKeepsTheBrowserMutedTest()
        {
            const string setting = "ATRIO_BROWSER_MUTED";
            var before = Environment.GetEnvironmentVariable(setting);
            try
            {
                Environment.SetEnvironmentVariable(setting, null);
                Assert.IsFalse(Playnite.Atrio.AtrioInfo.BrowserMuted(false));
                Assert.IsTrue(Playnite.Atrio.AtrioInfo.BrowserMuted(true));

                // A published build ignores the environment: there, the sound stays as the program wants it.
                Environment.SetEnvironmentVariable(setting, "1");
                var testBuild = Playnite.Atrio.AtrioInfo.GetTestSetting(setting) != null;
                TestContext.Progress.WriteLine($"Test build: {testBuild}");
                Assert.AreEqual(testBuild, Playnite.Atrio.AtrioInfo.BrowserMuted(false));
                Assert.IsTrue(Playnite.Atrio.AtrioInfo.BrowserMuted(true));
            }
            finally
            {
                Environment.SetEnvironmentVariable(setting, before);
            }
        }

        [Test]
        public void SwitchOffAlwaysCefTest()
        {
            Assert.IsFalse(settings.StoreWebViewsUseWindowsBrowser, "The switch is off by default.");

            Available(true);
            factory.CreateOffscreenView();
            Assert.AreEqual("cef", createdBy);

            factory.CreateView(new WebViewSettings());
            Assert.AreEqual("cef", createdBy);

            Available(false);
            factory.CreateOffscreenView();
            Assert.AreEqual("cef", createdBy);
        }

        [Test]
        public void SwitchOffDoesNotEvenAskTest()
        {
            Available(true);

            factory.CreateOffscreenView();

            Assert.AreEqual(0, availabilityChecks,
                "With the switch off the factory must not ask for the Windows browser, let alone create it.");
        }

        [Test]
        public void SwitchOnAndBrowserThereWindowsTest()
        {
            settings.StoreWebViewsUseWindowsBrowser = true;
            Available(true);

            factory.CreateOffscreenView();
            Assert.AreEqual("windows", createdBy);

            factory.CreateView(new WebViewSettings());
            Assert.AreEqual("windows", createdBy);

            factory.CreateOffscreenView(new WebViewSettings());
            Assert.AreEqual("windows", createdBy);

            factory.CreateView(10, 10);
            Assert.AreEqual("windows", createdBy);

            factory.CreateView(10, 10, System.Windows.Media.Colors.Transparent);
            Assert.AreEqual("windows", createdBy);
        }

        [Test]
        public void SwitchOnAndBrowserGoneCefTest()
        {
            settings.StoreWebViewsUseWindowsBrowser = true;
            Available(false);

            factory.CreateOffscreenView();
            Assert.AreEqual("cef", createdBy, "Without WebView2 the stores go back to Chromium by themselves.");

            factory.CreateView(new WebViewSettings());
            Assert.AreEqual("cef", createdBy);
        }

        [Test]
        public void BrowserGoneWhileCreatingFallsBackTest()
        {
            settings.StoreWebViewsUseWindowsBrowser = true;
            Available(true);
            factory.WindowsCreator = (viewSettings, offscreen) => throw new WebView2RuntimeNotFoundException("gone");

            factory.CreateOffscreenView();

            Assert.AreEqual("cef", createdBy);
        }

        [Test]
        public void AnyCreationFailureFallsBackTest()
        {
            settings.StoreWebViewsUseWindowsBrowser = true;
            Available(true);
            var attempts = 0;
            // Not a missing runtime: a folder without permission, a full disk, an old WebView2 missing an
            // interface. Whatever creation throws, the store must come up in Chromium -- after one retry with a
            // new environment, so exactly two attempts.
            factory.WindowsCreator = (viewSettings, offscreen) => { attempts++; throw new InvalidOperationException("cannot create"); };

            factory.CreateOffscreenView();

            Assert.AreEqual("cef", createdBy);
            Assert.AreEqual(2, attempts, "One attempt with the saved environment and one with a new one.");
        }

        [Test]
        public void CreationFailureThenRetrySucceedsTest()
        {
            settings.StoreWebViewsUseWindowsBrowser = true;
            Available(true);
            var attempts = 0;
            factory.WindowsCreator = (viewSettings, offscreen) =>
            {
                attempts++;
                if (attempts == 1)
                {
                    throw new IOException("no room");
                }

                createdBy = "windows";
                return null;
            };

            factory.CreateOffscreenView();

            Assert.AreEqual("windows", createdBy);
            Assert.AreEqual(2, attempts);
        }

        [Test]
        public void EachBrowserKeepsItsOwnFolderTest()
        {
            var root = PlaynitePaths.ConfigRootPath;

            // The stores in the browser of Windows: browser\stores, apart from the browser\edge of the links
            // (Playnite.DesktopApp.Atrio.EdgeBrowser.DataFolder) and from the browsercache of Chromium.
            Assert.AreEqual(Path.Combine(root, "browser", "stores"), PlaynitePaths.StoreBrowserPath);
            Assert.AreNotEqual(Path.Combine(root, "browser", "edge"), PlaynitePaths.StoreBrowserPath);
            Assert.AreNotEqual(PlaynitePaths.BrowserCachePath, PlaynitePaths.StoreBrowserPath);
        }

        [Test]
        public void EnvironmentCreatesNoFolderTest()
        {
            var folder = Path.Combine(Path.GetTempPath(), "atrio stores " + Guid.NewGuid().ToString("N"));

            var environment = new WindowsBrowserEnvironment(folder);

            Assert.AreEqual(folder, environment.DataFolder);
            Assert.IsFalse(Directory.Exists(folder), "Making the environment object creates nothing on disk.");
        }
    }
}
