using NUnit.Framework;
using Playnite.Atrio;
using System;
using System.Collections.Generic;
using System.Configuration;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace Playnite.Tests
{
    /// <summary>
    /// With ATRIO_SIN_RED=1 a test build must not go out to the network for the program's versions,
    /// the add-on database, the add-on installer manifests or the blocklist. Addresses on this computer
    /// still answer, which is how the tests serve what they need.
    /// </summary>
    [TestFixture]
    public class AtrioOfflineTests
    {
        /// <summary>A proxy on loopback that records every request and refuses it.</summary>
        private class TrapProxy : IDisposable
        {
            private readonly TcpListener listener;
            private readonly Thread thread;
            private readonly List<string> seen = new List<string>();
            private readonly object sync = new object();
            private volatile bool stop;

            public TrapProxy()
            {
                listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                thread = new Thread(Loop) { IsBackground = true };
                thread.Start();
            }

            public int Port { get; }

            public string[] Seen
            {
                get { lock (sync) { return seen.ToArray(); } }
            }

            private void Loop()
            {
                while (!stop)
                {
                    TcpClient client;
                    try { client = listener.AcceptTcpClient(); }
                    catch (SocketException) { break; }
                    catch (ObjectDisposedException) { break; }
                    catch (InvalidOperationException) { break; }
                    using (client)
                    {
                        client.ReceiveTimeout = 1000;
                        try
                        {
                            var stream = client.GetStream();
                            var buffer = new byte[4096];
                            var read = stream.Read(buffer, 0, buffer.Length);
                            if (read > 0)
                            {
                                lock (sync) { seen.Add(Encoding.ASCII.GetString(buffer, 0, read)); }
                            }
                            var reply = Encoding.ASCII.GetBytes("HTTP/1.1 502 Bad Gateway\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
                            stream.Write(reply, 0, reply.Length);
                        }
                        catch (IOException)
                        {
                        }
                    }
                }
            }

            public void Dispose()
            {
                stop = true;
                listener.Stop();
                thread.Join(1000);
            }
        }

        /// <summary>A server on loopback that answers one fixed text.</summary>
        private class LoopbackServer : IDisposable
        {
            private readonly TcpListener listener;
            private readonly Thread thread;
            private readonly byte[] reply;
            private volatile bool stop;

            public LoopbackServer(string body)
            {
                var content = Encoding.UTF8.GetBytes(body);
                var head = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: " + content.Length + "\r\nConnection: close\r\n\r\n");
                reply = new byte[head.Length + content.Length];
                Buffer.BlockCopy(head, 0, reply, 0, head.Length);
                Buffer.BlockCopy(content, 0, reply, head.Length, content.Length);
                listener = new TcpListener(IPAddress.Loopback, 0);
                listener.Start();
                Port = ((IPEndPoint)listener.LocalEndpoint).Port;
                thread = new Thread(Loop) { IsBackground = true };
                thread.Start();
            }

            public int Port { get; }

            private void Loop()
            {
                while (!stop)
                {
                    try
                    {
                        using (var client = listener.AcceptTcpClient())
                        {
                            client.ReceiveTimeout = 1000;
                            var stream = client.GetStream();
                            var buffer = new byte[4096];
                            try { stream.Read(buffer, 0, buffer.Length); } catch (IOException) { }
                            try { stream.Write(reply, 0, reply.Length); } catch (IOException) { }
                        }
                    }
                    catch (SocketException) { break; }
                    catch (ObjectDisposedException) { break; }
                    catch (InvalidOperationException) { break; }
                }
            }

            public void Dispose()
            {
                stop = true;
                listener.Stop();
                thread.Join(1000);
            }
        }

        private static void SetConfig(string key, string value, Dictionary<string, string> saved)
        {
            saved[key] = ConfigurationManager.AppSettings[key];
            ConfigurationManager.AppSettings.Set(key, value);
        }

        private static void RestoreConfig(Dictionary<string, string> saved)
        {
            foreach (var pair in saved)
            {
                ConfigurationManager.AppSettings.Set(pair.Key, pair.Value);
            }
        }

        [Test]
        public void SinRedNoSaleALaRedTest()
        {
            var oldSinRed = Environment.GetEnvironmentVariable("ATRIO_SIN_RED");
            var oldReleases = Environment.GetEnvironmentVariable("ATRIO_RELEASES_URL");
            var oldProxy = WebRequest.DefaultWebProxy;
            var oldRoot = PlaynitePaths.ConfigRootPath;
            var cacheRoot = Path.Combine(Path.GetTempPath(), "atrio-offline-" + Guid.NewGuid().ToString("N"));
            var saved = new Dictionary<string, string>();
            try
            {
                Environment.SetEnvironmentVariable("ATRIO_SIN_RED", "1");
                if (AtrioInfo.GetTestSetting("ATRIO_SIN_RED") == null)
                {
                    Assert.Ignore("needs a bench build (-Bench)");
                }

                Directory.CreateDirectory(Path.Combine(cacheRoot, "cache"));
                var database = Path.Combine(cacheRoot, "cache", "addon-database.zip");
                using (var zip = ZipFile.Open(database, ZipArchiveMode.Create))
                {
                    var entry = zip.CreateEntry("database/addons/OfflineProbe.yaml");
                    using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false)))
                    {
                        writer.Write("AddonId: OfflineProbe\nName: Offline probe\nType: Generic\n" +
                                     "InstallerManifestUrl: http://manifests.invalid/OfflineProbe.yaml\n");
                    }
                }
                // Stale: without the setting the catalog would refresh it from the database address.
                File.SetLastWriteTimeUtc(database, DateTime.UtcNow.AddDays(-2));
                PlaynitePaths.UpdateUserDataDir(cacheRoot);
                SetConfig("AddonDatabaseUrl", "http://database.invalid/database.zip", saved);
                SetConfig("AddonBlocklistUrl", "http://blocklist.invalid/blocked.txt", saved);
                Environment.SetEnvironmentVariable("ATRIO_RELEASES_URL", "http://releases.invalid/releases.json");

                using (var trap = new TrapProxy())
                {
                    WebRequest.DefaultWebProxy = new WebProxy("http://127.0.0.1:" + trap.Port);

                    var releases = AtrioUpdates.GetReleases();
                    Assert.AreEqual(0, releases.Count, "ATRIO_SIN_RED must not ask GitHub for versions");

                    var catalog = new AddonCatalog();
                    Assert.AreEqual(0, catalog.GetBlocklist().Length, "ATRIO_SIN_RED must not download the blocklist");

                    var installer = catalog.GetInstaller("OfflineProbe");
                    Assert.IsNotNull(installer, "ATRIO_SIN_RED must not download an add-on installer manifest");

                    Assert.AreEqual(0, trap.Seen.Length,
                        "ATRIO_SIN_RED went out to the network: " + string.Join(" | ", trap.Seen).Replace("\r", " ").Replace("\n", " "));
                }
            }
            finally
            {
                WebRequest.DefaultWebProxy = oldProxy;
                Environment.SetEnvironmentVariable("ATRIO_SIN_RED", oldSinRed);
                Environment.SetEnvironmentVariable("ATRIO_RELEASES_URL", oldReleases);
                RestoreConfig(saved);
                PlaynitePaths.UpdateUserDataDir(oldRoot);
                try { Directory.Delete(cacheRoot, true); } catch { }
            }
        }

        [Test]
        public void SinRedBloqueaTambienLosNavegadoresTest()
        {
            var oldSinRed = Environment.GetEnvironmentVariable("ATRIO_SIN_RED");
            try
            {
                Environment.SetEnvironmentVariable("ATRIO_SIN_RED", "1");
                if (AtrioInfo.GetTestSetting("ATRIO_SIN_RED") == null)
                {
                    Assert.Ignore("needs a bench build (-Bench)");
                }

                var arguments = AtrioInfo.OfflineChromiumArguments();
                Assert.AreEqual("http://127.0.0.1:9", arguments.ContainsKey("proxy-server") ? arguments["proxy-server"] : null,
                    "ATRIO_SIN_RED must send the Chromium engines to a closed local proxy");
                Assert.AreEqual("127.0.0.1;localhost;[::1]", arguments.ContainsKey("proxy-bypass-list") ? arguments["proxy-bypass-list"] : null,
                    "loopback pages must still be served directly, by IPv4, by name and by IPv6");
                // The names under .localhost go first: the first rule that matches wins, and the fake stores of
                // the tests answer on them.
                Assert.AreEqual("MAP *.localhost 127.0.0.1, MAP * ~NOTFOUND, EXCLUDE 127.0.0.1, EXCLUDE localhost, EXCLUDE ::1",
                    arguments.ContainsKey("host-resolver-rules") ? arguments["host-resolver-rules"] : null,
                    "ATRIO_SIN_RED must stop the Chromium engines resolving outside names, and only those");
                Assert.IsTrue(arguments.ContainsKey("disable-background-networking"),
                    "ATRIO_SIN_RED must turn off the background requests of the Chromium engines");

                var webView2 = AtrioInfo.OfflineBrowserArguments();
                Assert.IsTrue(webView2.Contains("--proxy-server=http://127.0.0.1:9"), "the WebView2 arguments lack the proxy: " + webView2);
                Assert.IsTrue(webView2.Contains("--host-resolver-rules=\"MAP *.localhost 127.0.0.1, MAP * ~NOTFOUND, EXCLUDE 127.0.0.1, EXCLUDE localhost, EXCLUDE ::1\""),
                    "the WebView2 arguments lack the resolver rules: " + webView2);
            }
            finally
            {
                Environment.SetEnvironmentVariable("ATRIO_SIN_RED", oldSinRed);
            }
        }

        [Test]
        public void SinSinRedLosNavegadoresNoCambianTest()
        {
            var oldSinRed = Environment.GetEnvironmentVariable("ATRIO_SIN_RED");
            try
            {
                Environment.SetEnvironmentVariable("ATRIO_SIN_RED", null);
                Assert.AreEqual(0, AtrioInfo.OfflineChromiumArguments().Count,
                    "without ATRIO_SIN_RED the Chromium engines keep their normal arguments");
                Assert.AreEqual(string.Empty, AtrioInfo.OfflineBrowserArguments(),
                    "without ATRIO_SIN_RED WebView2 keeps its normal arguments");
            }
            finally
            {
                Environment.SetEnvironmentVariable("ATRIO_SIN_RED", oldSinRed);
            }
        }

        [Test]
        public void SinRedDejaPedirLoLocalTest()
        {
            var oldSinRed = Environment.GetEnvironmentVariable("ATRIO_SIN_RED");
            var oldReleases = Environment.GetEnvironmentVariable("ATRIO_RELEASES_URL");
            try
            {
                Environment.SetEnvironmentVariable("ATRIO_SIN_RED", "1");
                if (AtrioInfo.GetTestSetting("ATRIO_SIN_RED") == null)
                {
                    Assert.Ignore("needs a bench build (-Bench)");
                }

                const string body = "[{\"tag_name\":\"1.2.3-beta\",\"draft\":false,\"prerelease\":false," +
                                    "\"assets\":[{\"name\":\"Atrio-1.2.3-beta.zip\",\"url\":\"http://127.0.0.1/a.zip\",\"size\":1}]}]";
                using (var server = new LoopbackServer(body))
                {
                    Environment.SetEnvironmentVariable("ATRIO_RELEASES_URL", "http://127.0.0.1:" + server.Port + "/releases.json");
                    var releases = AtrioUpdates.GetReleases();
                    Assert.AreEqual(1, releases.Count, "a loopback address must still answer with ATRIO_SIN_RED");
                    Assert.AreEqual("1.2.3", releases[0].Version.ToString());
                }

                foreach (var local in new[] { "http://127.0.0.1/a", "http://localhost/a", "http://[::1]/a" })
                {
                    Assert.IsFalse(AtrioInfo.NetworkIsBlocked(local), local + " is on this computer");
                }

                Assert.IsTrue(AtrioInfo.NetworkIsBlocked("http://[2001:db8::1]/a"), "an outside IPv6 address must stay blocked");
            }
            finally
            {
                Environment.SetEnvironmentVariable("ATRIO_SIN_RED", oldSinRed);
                Environment.SetEnvironmentVariable("ATRIO_RELEASES_URL", oldReleases);
            }
        }
    }
}
