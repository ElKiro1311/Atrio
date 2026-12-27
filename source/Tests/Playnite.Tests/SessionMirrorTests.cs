using NUnit.Framework;
using Playnite.Atrio;
using Playnite.WebView;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Playnite.Tests
{
    /// <summary>
    /// The sessions of the stores between the browser of Atrio and the browser of Windows, with two browsers of
    /// pretend: what happens to their cookies when the option goes on and off, when the Windows browser closes and
    /// forgets its cookies of the session, and when one of them loses its data.
    /// </summary>
    [TestFixture]
    public class SessionMirrorTests
    {
        private class Jar : ICookieJar
        {
            private readonly Dictionary<string, BridgeCookie> cookies = new Dictionary<string, BridgeCookie>();
            public readonly HashSet<string> Refused = new HashSet<string>();
            public bool Closed;
            public int Deletes;

            public Task<List<BridgeCookie>> ReadAsync() => Task.FromResult(Closed ? null : cookies.Values.Select(Copy).ToList());

            public Task WriteAsync(BridgeCookie cookie)
            {
                if (!Refused.Contains(cookie.Name))
                {
                    cookies[cookie.Key] = Copy(cookie);
                }

                return Task.CompletedTask;
            }

            public Task DeleteAsync(BridgeCookie cookie)
            {
                Deletes++;
                cookies.Remove(cookie.Key);
                return Task.CompletedTask;
            }

            public Task SaveAsync() => Task.CompletedTask;

            public void Set(string name, string value, DateTime? expires = null, bool httpOnly = true, string domain = "store.test")
            {
                var cookie = new BridgeCookie { Name = name, Value = value, Domain = domain, Path = "/", Expires = expires, HttpOnly = httpOnly };
                cookies[cookie.Key] = cookie;
            }

            public void Remove(string name) => cookies.Remove("store.test|/|" + name);

            public void Clear() => cookies.Clear();

            /// <summary>The browser closes: the cookies without a date go.</summary>
            public void Close()
            {
                foreach (var key in cookies.Where(a => a.Value.Expires == null).Select(a => a.Key).ToList())
                {
                    cookies.Remove(key);
                }
            }

            public string Value(string name, string domain = "store.test") =>
                cookies.TryGetValue(domain + "|/|" + name, out var found) ? found.Value : null;

            public BridgeCookie Get(string name) => cookies["store.test|/|" + name];

            private static BridgeCookie Copy(BridgeCookie a) => new BridgeCookie
            {
                Name = a.Name, Value = a.Value, Domain = a.Domain, Path = a.Path, Expires = a.Expires, HttpOnly = a.HttpOnly,
                Secure = a.Secure, SameSite = a.SameSite
            };
        }

        private static readonly DateTime later = new DateTime(2031, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        private Jar atrio;
        private Jar windows;
        private string folder;
        private SessionMirror mirror;
        private long process;

        [SetUp]
        public void SetUp()
        {
            folder = Path.Combine(Path.GetTempPath(), "atrio sesiones ñ " + Guid.NewGuid().ToString("N"));
            atrio = new Jar();
            windows = new Jar();
            mirror = new SessionMirror(atrio, Path.Combine(folder, "atrio-sesiones.txt"));
            process = 1;
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
            }
        }

        private void Sync() => mirror.SyncAsync(windows, process).GetAwaiter().GetResult();

        /// <summary>The Windows browser closes and starts again.</summary>
        private void Restart()
        {
            windows.Close();
            process++;
        }

        private void SignInWithAtrio()
        {
            atrio.Set("visitor", "v1", later, false);
            atrio.Set("session", "secret-1");           // of the session and HttpOnly
            atrio.Set("remember", "keep-1", later);
            atrio.Set("plain", "p1", null, false);
        }

        [Test]
        public void TurningItOnTakesEverySessionAlongTest()
        {
            SignInWithAtrio();
            mirror.Activate();

            Sync();

            Assert.AreEqual("secret-1", windows.Value("session"));
            Assert.AreEqual("keep-1", windows.Value("remember"));
            Assert.AreEqual("p1", windows.Value("plain"));
            Assert.IsTrue(windows.Get("session").HttpOnly);
            Assert.IsNull(windows.Get("session").Expires, "A cookie of the session stays one.");
            Assert.AreEqual(later, windows.Get("remember").Expires);
            Assert.AreEqual("secret-1", atrio.Value("session"), "The source keeps its own.");
            Assert.AreEqual(0, atrio.Deletes + windows.Deletes);
        }

        [Test]
        public void WhatIsNewInTheWindowsBrowserComesBackTest()
        {
            mirror.Activate();
            Sync();

            windows.Set("session", "secret-2");
            windows.Set("remember", "keep-2", later);
            Sync();

            Assert.AreEqual("secret-2", atrio.Value("session"));
            Assert.AreEqual("keep-2", atrio.Value("remember"));
            Assert.IsNull(atrio.Get("session").Expires);
        }

        [Test]
        public void ClosingTheWindowsBrowserIsNotSigningOutTest()
        {
            SignInWithAtrio();
            Sync();

            Restart();
            Assert.IsNull(windows.Value("session"));
            Sync();

            Assert.AreEqual("secret-1", windows.Value("session"), "It's handed its cookies of the session again.");
            Assert.AreEqual("secret-1", atrio.Value("session"));
            Assert.AreEqual(0, atrio.Deletes + windows.Deletes);
        }

        [Test]
        public void ASessionBornInTheWindowsBrowserOutlivesItTest()
        {
            mirror.Activate();
            Sync();
            windows.Set("session", "born-there");
            Sync();

            Restart();
            Sync();

            Assert.AreEqual("born-there", windows.Value("session"));
            Assert.AreEqual("born-there", atrio.Value("session"));
        }

        [Test]
        public void SigningOutInTheWindowsBrowserCountsTest()
        {
            SignInWithAtrio();
            Sync();

            windows.Remove("session");
            windows.Remove("remember");
            Sync();

            Assert.IsNull(atrio.Value("session"));
            Assert.IsNull(atrio.Value("remember"));
            Assert.AreEqual("v1", atrio.Value("visitor"));

            Restart();
            Sync();
            Assert.IsNull(windows.Value("session"), "It doesn't come back.");
        }

        [Test]
        public void SigningOutInAtrioWhileItIsOffCountsTest()
        {
            SignInWithAtrio();
            Sync();

            Restart();
            atrio.Remove("session");
            atrio.Remove("remember");
            mirror.Activate();
            Sync();

            Assert.IsNull(windows.Value("remember"));
            Assert.IsNull(windows.Value("session"));
            Assert.IsNull(atrio.Value("remember"));
        }

        [Test]
        public void SigningInAgainInAtrioWhileItIsOffWinsTest()
        {
            SignInWithAtrio();
            Sync();

            Restart();
            atrio.Set("session", "secret-new");
            atrio.Set("remember", "keep-new", later.AddDays(-1));
            mirror.Activate();
            Sync();

            Assert.AreEqual("secret-new", windows.Value("session"));
            Assert.AreEqual("keep-new", windows.Value("remember"));
            Assert.AreEqual("secret-new", atrio.Value("session"));
        }

        [Test]
        public void TheFirstTimeTurnedOnTheSessionInUseWinsTest()
        {
            atrio.Set("remember", "in-use", later.AddYears(-1));
            windows.Set("remember", "left-over", later);
            windows.Set("other", "only-there", later);
            mirror.Activate();

            Sync();

            Assert.AreEqual("in-use", atrio.Value("remember"));
            Assert.AreEqual("in-use", windows.Value("remember"));
            Assert.AreEqual("only-there", atrio.Value("other"), "What only the other one has isn't lost.");
            Assert.AreEqual(0, atrio.Deletes + windows.Deletes);
        }

        [Test]
        public void AlreadyOnBeforeThereWasAMirrorTheWindowsSessionWinsTest()
        {
            atrio.Set("remember", "old", later);
            windows.Set("remember", "in-use", later.AddYears(-1));
            windows.Set("session", "live");

            Sync();

            Assert.AreEqual("in-use", atrio.Value("remember"));
            Assert.AreEqual("in-use", windows.Value("remember"));
            Assert.AreEqual("live", atrio.Value("session"));
        }

        [Test]
        public void AWindowsBrowserThatLostItsDataTakesNothingAwayTest()
        {
            SignInWithAtrio();
            Sync();

            windows.Clear();
            process++;
            Sync();

            Assert.AreEqual("keep-1", atrio.Value("remember"));
            Assert.AreEqual("v1", atrio.Value("visitor"));
            Assert.AreEqual("keep-1", windows.Value("remember"));
            Assert.AreEqual(0, atrio.Deletes);
        }

        [Test]
        public void AnAtrioBrowserThatLostItsDataGetsItBackTest()
        {
            SignInWithAtrio();
            Sync();

            atrio.Clear();
            Sync();

            Assert.AreEqual("keep-1", windows.Value("remember"));
            Assert.AreEqual("keep-1", atrio.Value("remember"));
            Assert.AreEqual(0, windows.Deletes);
        }

        [Test]
        public void ABrowserThatCannotBeAskedChangesNothingTest()
        {
            SignInWithAtrio();
            atrio.Closed = true;
            windows.Set("remember", "there", later);
            mirror.Activate();
            Sync();
            Assert.IsFalse(File.Exists(Path.Combine(folder, "atrio-sesiones.txt")));

            // The activation is still pending: once it answers, the browser of Atrio wins.
            atrio.Closed = false;
            Sync();
            Assert.AreEqual("keep-1", windows.Value("remember"));
            Assert.AreEqual("keep-1", atrio.Value("remember"));
        }

        [Test]
        public void ARefusedCookieNeverUndoesTheNewOneTest()
        {
            atrio.Set("remember", "old", later);
            Sync();
            atrio.Refused.Add("remember");

            windows.Set("remember", "new", later);
            Sync();
            Sync();

            Assert.AreEqual("new", windows.Value("remember"));
            Assert.AreEqual("old", atrio.Value("remember"));
        }

        [Test]
        public void HostAndDomainCookiesStayApartTest()
        {
            atrio.Set("id", "host", later);
            atrio.Set("id", "domain", later, domain: ".store.test");
            mirror.Activate();

            Sync();

            Assert.AreEqual("host", windows.Value("id"));
            Assert.AreEqual("domain", windows.Value("id", ".store.test"));
        }

        [Test]
        public void TheFileKeepsNoValueTest()
        {
            SignInWithAtrio();
            Sync();

            var text = File.ReadAllText(Path.Combine(folder, "atrio-sesiones.txt"));
            StringAssert.Contains("store.test|/|session", text);
            StringAssert.DoesNotContain("secret-1", text);
            StringAssert.DoesNotContain("keep-1", text);
        }

        [Test]
        public void BigJarTest()
        {
            for (var i = 0; i < 3000; i++)
            {
                atrio.Set("c" + i, "v" + i, i % 2 == 0 ? later : (DateTime?)null);
            }

            mirror.Activate();
            Sync();
            Restart();
            Sync();

            Assert.AreEqual(3000, windows.ReadAsync().Result.Count);
            Assert.AreEqual(3000, atrio.ReadAsync().Result.Count);
        }

        // ------------------------------------------------------------ the file that keeps the sessions itself

        private static BridgeCookie Cookie(string name, string value, DateTime? expires = null, bool httpOnly = true, int sameSite = 0, bool secure = false) =>
            new BridgeCookie { Name = name, Value = value, Domain = "store.test", Path = "/", Expires = expires, HttpOnly = httpOnly, SameSite = sameSite, Secure = secure };

        private static List<BridgeCookie> Read(ICookieJar jar) => jar.ReadAsync().GetAwaiter().GetResult();

        private static void Write(ICookieJar jar, BridgeCookie cookie) => jar.WriteAsync(cookie).GetAwaiter().GetResult();

        private static void Save(ICookieJar jar) => jar.SaveAsync().GetAwaiter().GetResult();

        private static bool ContainsBytes(byte[] haystack, byte[] needle)
        {
            for (var i = 0; i + needle.Length <= haystack.Length; i++)
            {
                var same = true;
                for (var j = 0; j < needle.Length; j++)
                {
                    if (haystack[i + j] != needle[j])
                    {
                        same = false;
                        break;
                    }
                }

                if (same)
                {
                    return true;
                }
            }

            return false;
        }

        [Test]
        public void TheFileKeepsNoValueInAnyEncodingTest()
        {
            var path = Path.Combine(folder, "atrio-sesiones.dat");
            var jar = new ProtectedCookieJar(path);
            Write(jar, Cookie("session", "secret-value-that-must-not-show"));
            Write(jar, Cookie("remember", "lasting-value-that-must-not-show", later));
            Save(jar);

            var bytes = File.ReadAllBytes(path);
            foreach (var value in new[] { "secret-value-that-must-not-show", "lasting-value-that-must-not-show" })
            {
                Assert.IsFalse(ContainsBytes(bytes, Encoding.UTF8.GetBytes(value)), "In UTF-8: " + value);
                Assert.IsFalse(ContainsBytes(bytes, Encoding.Unicode.GetBytes(value)), "In UTF-16: " + value);
            }

            Assert.IsFalse(File.Exists(path + ".tmp"), "No temporary file is left behind.");
        }

        [Test]
        public void ACutSaveKeepsWhatWasThereTest()
        {
            var path = Path.Combine(folder, "atrio-sesiones.dat");
            var jar = new ProtectedCookieJar(path);
            Write(jar, Cookie("session", "before-the-cut"));
            Save(jar);

            // A save that dies before replacing: the previous file is still the one there.
            Write(jar, Cookie("session", "after-the-cut"));
            jar.SabotageNextVerificationForTest = true;
            Assert.Throws<InvalidOperationException>(() => Save(jar));

            var reopened = new ProtectedCookieJar(path);
            Assert.AreEqual("before-the-cut", Read(reopened).Single().Value);

            // And a half-written temporary file (a cut while writing it) changes nothing either.
            File.WriteAllBytes(path + ".tmp", new byte[] { 9, 9, 9 });
            Assert.AreEqual("before-the-cut", Read(new ProtectedCookieJar(path)).Single().Value);
        }

        [Test]
        public void ABrokenFileIsPutAsideAndStartsEmptyTest()
        {
            var path = Path.Combine(folder, "atrio-sesiones.dat");
            var jar = new ProtectedCookieJar(path);
            Write(jar, Cookie("session", "someone-else-s-file"));
            Save(jar);

            // Another user, another computer, or damaged: it cannot be opened here.
            File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4 });

            var reopened = new ProtectedCookieJar(path);
            Assert.AreEqual(0, Read(reopened).Count);
            Assert.IsFalse(File.Exists(path), "The unreadable file is put aside.");
            Assert.AreEqual(1, Directory.GetFiles(folder, "*.roto-*").Length);
            Assert.AreEqual(0, Read(new ProtectedCookieJar(path)).Count, "It stays empty; the Windows browser supplies the sessions.");
        }

        [Test]
        public void ALockedFileIsNotPutAsideAndReadsBackWhenFreedTest()
        {
            var path = Path.Combine(folder, "atrio-sesiones.dat");
            var jar = new ProtectedCookieJar(path);
            Write(jar, Cookie("session", "secret-1"));
            Write(jar, Cookie("remember", "keep-1", later));
            Save(jar);
            var before = File.ReadAllBytes(path);

            // Another program (the antivirus, a backup) holds the file for a moment: busy is not broken.
            using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
            {
                var reopened = new ProtectedCookieJar(path);
                Assert.IsNull(Read(reopened), "It cannot be asked, so it answers null instead of empty.");
                Write(reopened, Cookie("session", "changed-while-locked"));
                reopened.DeleteAsync(CookieSync.FromKey("store.test|/|remember")).GetAwaiter().GetResult();
                Save(reopened);
                Assert.IsTrue(File.Exists(path), "Nothing is put aside while it cannot be read.");
                Assert.AreEqual(0, Directory.GetFiles(folder, "*.roto-*").Length);
            }

            CollectionAssert.AreEqual(before, File.ReadAllBytes(path), "The file is byte for byte the same.");
            var values = Read(new ProtectedCookieJar(path));
            Assert.AreEqual(2, values.Count, "Once freed, every cookie is read again.");
            Assert.AreEqual("secret-1", values.Single(a => a.Name == "session").Value);
            Assert.AreEqual("keep-1", values.Single(a => a.Name == "remember").Value);
        }

        private SessionMirror BrokenFileWithMark(string path, out string markPath)
        {
            var fileJar = new ProtectedCookieJar(path);
            SignInWithAtrio();
            foreach (var cookie in Read(atrio))
            {
                Write(fileJar, cookie);
            }

            Save(fileJar);
            markPath = Path.Combine(folder, "atrio-sesiones-pasadas.txt");
            File.WriteAllText(markPath, "1\n");
            var sideMirror = new SessionMirror(fileJar, Path.Combine(folder, "atrio-sesiones.txt"));
            var picture = CookieSync.Picture(Read(atrio));
            sideMirror.SaveSidePicture('C', picture);
            sideMirror.SaveSidePicture('F', picture);
            sideMirror.SaveSidePicture('W', picture);
            File.WriteAllBytes(path, new byte[] { 1, 2, 3, 4 });
            return sideMirror;
        }

        [Test]
        public void ABrokenFileDoesNotSignOutChromiumWhenTurnedOffTest()
        {
            var path = Path.Combine(folder, "atrio-sesiones.dat");
            var sideMirror = BrokenFileWithMark(path, out var markPath);

            // Turning the setting off passes the file to Chromium (Replay in StoreSessions): both sides are
            // read, then what Chromium had is compared with its picture, and what is missing in the file
            // and unchanged in Chromium is deleted there.
            var fromList = Read(new ProtectedCookieJar(path));
            var toList = Read(atrio);
            var baseline = sideMirror.LoadSidePicture('C');
            var fromNow = CookieSync.Index(fromList);
            var toNow = CookieSync.Index(toList);
            var deletes = baseline.Keys.Where(k => !fromNow.ContainsKey(k) &&
                toNow.TryGetValue(k, out var there) && CookieSync.Fingerprint(there) == baseline[k]).ToList();
            foreach (var key in deletes)
            {
                atrio.DeleteAsync(CookieSync.FromKey(key)).GetAwaiter().GetResult();
            }

            Assert.AreEqual("secret-1", atrio.Value("session"), "Chromium keeps every session.");
            Assert.AreEqual("keep-1", atrio.Value("remember"));
            Assert.AreEqual("v1", atrio.Value("visitor"));
            Assert.AreEqual("p1", atrio.Value("plain"));
            Assert.AreEqual(0, atrio.Deletes);
            Assert.IsFalse(File.Exists(markPath), "The mark of the passing goes with the file put aside.");
            Assert.AreEqual(0, sideMirror.LoadSidePicture('C').Count, "No picture is left to call anything gone.");
            Assert.AreEqual(0, sideMirror.LoadSidePicture('F').Count);
            Assert.Greater(sideMirror.LoadSidePicture('W').Count, 0, "The picture of the Windows browser is kept.");
        }

        [Test]
        public void ABrokenFileWithMarkIsFilledFromChromiumAgainTest()
        {
            var path = Path.Combine(folder, "atrio-sesiones.dat");
            BrokenFileWithMark(path, out var markPath);

            Assert.AreEqual(0, Read(new ProtectedCookieJar(path)).Count, "The broken file starts empty.");
            Assert.IsFalse(File.Exists(markPath), "The next startup must not take the file as already passed.");
            Assert.IsFalse(File.Exists(path), "The broken file was put aside.");

            // The next startup, with no mark and no file, fills itself once from Chromium.
            var refill = new ProtectedCookieJar(path);
            foreach (var cookie in Read(atrio))
            {
                Write(refill, cookie);
            }

            Save(refill);
            File.WriteAllText(markPath, "1\n");
            var seeded = Read(new ProtectedCookieJar(path));
            var fromChromium = Read(atrio);
            Assert.AreEqual(fromChromium.Count, seeded.Count);
            foreach (var cookie in fromChromium)
            {
                Assert.AreEqual(cookie.Value, seeded.Single(a => a.Key == cookie.Key).Value, cookie.Name);
            }
        }

        [Test]
        public void ExpiredCookiesAreDroppedTest()
        {
            var path = Path.Combine(folder, "atrio-sesiones.dat");
            var jar = new ProtectedCookieJar(path);
            Write(jar, Cookie("gone", "old", DateTime.UtcNow.AddDays(-1)));
            Write(jar, Cookie("session", "still-here"));
            Write(jar, Cookie("kept", "still-here", later));
            Save(jar);

            var names = Read(new ProtectedCookieJar(path)).Select(a => a.Name).OrderBy(a => a).ToList();
            CollectionAssert.AreEquivalent(new[] { "kept", "session" }, names);
        }

        [Test]
        public void ASessionCookieSurvivesBetweenRestartsTest()
        {
            var path = Path.Combine(folder, "atrio-sesiones.dat");
            var jar = new ProtectedCookieJar(path);
            Write(jar, Cookie("session", "born-in-a-session", null, true, 1, true));
            Save(jar);

            var cookie = Read(new ProtectedCookieJar(path)).Single();
            Assert.AreEqual("born-in-a-session", cookie.Value);
            Assert.IsNull(cookie.Expires, "A cookie of the session stays one.");
            Assert.IsTrue(cookie.HttpOnly);
            Assert.IsTrue(cookie.Secure);
            Assert.AreEqual(1, cookie.SameSite);
        }

        [Test]
        public void SeedingFromChromiumKeepsEverythingTest()
        {
            SignInWithAtrio();
            var source = Read(atrio);
            var path = Path.Combine(folder, "atrio-sesiones.dat");
            var jar = new ProtectedCookieJar(path);
            foreach (var cookie in source)
            {
                Write(jar, cookie);
            }

            Save(jar);

            var seeded = Read(new ProtectedCookieJar(path));
            Assert.AreEqual(source.Count, seeded.Count);
            foreach (var cookie in source)
            {
                Assert.AreEqual(cookie.Value, seeded.Single(a => a.Key == cookie.Key).Value, cookie.Name);
            }

            // The passing deletes nothing in Chromium.
            Assert.AreEqual("secret-1", atrio.Value("session"));
            Assert.AreEqual("keep-1", atrio.Value("remember"));
        }

        private SessionMirror FileMirror(out ProtectedCookieJar fileJar)
        {
            fileJar = new ProtectedCookieJar(Path.Combine(folder, "atrio-sesiones.dat"));
            return new SessionMirror(fileJar, Path.Combine(folder, "atrio-sesiones.txt"));
        }

        private void SyncWith(SessionMirror withMirror) => withMirror.SyncAsync(windows, process).GetAwaiter().GetResult();

        [Test]
        public void SigningOutInTheWindowsBrowserCountsInTheFileTest()
        {
            var mirrorWithFile = FileMirror(out var fileJar);
            Write(fileJar, Cookie("session", "secret-1"));
            Write(fileJar, Cookie("remember", "keep-1", later));
            Save(fileJar);
            mirrorWithFile.Activate();
            SyncWith(mirrorWithFile);
            Assert.AreEqual("secret-1", windows.Value("session"));

            windows.Remove("session");
            windows.Remove("remember");
            SyncWith(mirrorWithFile);

            Assert.IsNull(Read(fileJar).FirstOrDefault(a => a.Name == "session")?.Value);
            Assert.IsNull(Read(fileJar).FirstOrDefault(a => a.Name == "remember")?.Value);
            Restart();
            SyncWith(mirrorWithFile);
            Assert.IsNull(windows.Value("session"), "A sign out does not come back by itself.");
            Assert.IsNull(Read(fileJar).FirstOrDefault(a => a.Name == "session")?.Value);
        }

        [Test]
        public void SigningOutInTheFileCountsInTheWindowsBrowserTest()
        {
            var mirrorWithFile = FileMirror(out var fileJar);
            Write(fileJar, Cookie("session", "secret-1"));
            Write(fileJar, Cookie("remember", "keep-1", later));
            Write(fileJar, Cookie("visitor", "v1", later, false));
            Save(fileJar);
            mirrorWithFile.Activate();
            SyncWith(mirrorWithFile);
            Assert.AreEqual("secret-1", windows.Value("session"));

            fileJar.DeleteAsync(CookieSync.FromKey("store.test|/|session")).GetAwaiter().GetResult();
            fileJar.DeleteAsync(CookieSync.FromKey("store.test|/|remember")).GetAwaiter().GetResult();
            Save(fileJar);
            SyncWith(mirrorWithFile);

            Assert.IsNull(windows.Value("session"));
            Assert.IsNull(windows.Value("remember"));
            Assert.AreEqual("v1", windows.Value("visitor"));
            Restart();
            SyncWith(mirrorWithFile);
            Assert.IsNull(windows.Value("session"), "A sign out does not come back by itself.");
        }

        [Test]
        public void TheOtherSidesPictureSurvivesASwitchTest()
        {
            SignInWithAtrio();
            mirror.Activate();
            Sync();
            Assert.Greater(mirror.LoadSidePicture('C').Count, 0);

            var fileMirror = FileMirror(out var fileJar);
            foreach (var cookie in Read(atrio))
            {
                Write(fileJar, cookie);
            }

            Save(fileJar);
            fileMirror.SwitchBundled(fileJar, 'F');
            fileMirror.Activate();
            SyncWith(fileMirror);

            Assert.Greater(fileMirror.LoadSidePicture('F').Count, 0, "The file side has its own picture.");
            Assert.Greater(fileMirror.LoadSidePicture('C').Count, 0, "The Chromium side's picture is kept.");
            Assert.Greater(fileMirror.LoadSidePicture('W').Count, 0);
        }

        // ------------------------------------------ the Browser tab against an empty guardian (CookieBridge)

        private static List<BridgeCookie> Twenty()
        {
            var list = new List<BridgeCookie>();
            for (var i = 0; i < 20; i++)
            {
                list.Add(Cookie("c" + i, "v" + i, later));
            }

            return list;
        }

        // What CookieBridge.ToEdgeAsync decides, without WebView2: an empty guardian with sessions remembered
        // is the first merge again (nothing deleted); anything else goes by changes and safe deletes.
        private static void BridgeToEdge(Jar durable, Jar edge, Dictionary<string, string> lastCef, Dictionary<string, string> lastEdge)
        {
            var cef = Read(durable);
            var edgeBefore = Read(edge);
            if (CookieSync.NeedsFirstMerge(cef, lastCef, lastEdge))
            {
                var merge = CookieSync.FirstMerge(edgeBefore, cef);
                foreach (var cookie in merge.Item1)
                {
                    Write(edge, cookie);
                }

                foreach (var cookie in merge.Item2)
                {
                    Write(durable, cookie);
                }

                Save(durable);
                return;
            }

            var changes = CookieSync.Changes(cef, lastCef);
            foreach (var key in CookieSync.SafeDeletes(changes.Item2, edgeBefore, lastEdge))
            {
                edge.DeleteAsync(CookieSync.FromKey(key)).GetAwaiter().GetResult();
            }

            foreach (var cookie in changes.Item1)
            {
                Write(edge, cookie);
            }
        }

        [Test]
        public void AnEmptyGuardianTakesNothingFromTheTabTest()
        {
            // a) The tab remembers 20 sessions and the guardian (the file, or Chromium while it still serves:
            // the decision only sees lists and pictures) comes back empty: they've lost their data, nobody
            // signed out everywhere. Nothing is deleted in the tab and the guardian ends with the 20.
            var durable = new Jar();
            var edge = new Jar();
            foreach (var cookie in Twenty())
            {
                Write(edge, cookie);
            }

            var lastCef = CookieSync.Picture(Twenty());
            var lastEdge = CookieSync.Picture(Twenty());
            Assert.IsTrue(CookieSync.NeedsFirstMerge(Read(durable), lastCef, lastEdge));

            BridgeToEdge(durable, edge, lastCef, lastEdge);

            Assert.AreEqual(20, Read(edge).Count, "Nothing was deleted in the tab.");
            Assert.AreEqual(0, edge.Deletes);
            Assert.AreEqual(20, Read(durable).Count, "The guardian ends with the 20.");
            Assert.AreEqual("v7", durable.Value("c7"));
            Assert.AreEqual("v7", edge.Value("c7"));
        }

        [Test]
        public void SigningOutInOneStoreStillCountsInBothBrowserSidesTest()
        {
            // b) A real sign out in one store: one of 20 is missing on the durable side, which is not empty,
            // so it counts in the tab; and one missing in the tab counts on the durable side.
            var durable = new Jar();
            var edge = new Jar();
            foreach (var cookie in Twenty())
            {
                Write(durable, cookie);
                Write(edge, cookie);
            }

            var lastCef = CookieSync.Picture(Twenty());
            var lastEdge = CookieSync.Picture(Twenty());

            durable.Remove("c0");
            Assert.IsFalse(CookieSync.NeedsFirstMerge(Read(durable), lastCef, lastEdge), "19 of 20 is a sign out, not lost data.");
            BridgeToEdge(durable, edge, lastCef, lastEdge);
            Assert.IsNull(edge.Value("c0"), "The sign out counts in the tab.");
            Assert.AreEqual(19, Read(edge).Count);
            Assert.AreEqual(1, edge.Deletes);
            Assert.AreEqual("v1", edge.Value("c1"));

            edge.Remove("c1");
            var fromEdge = CookieSync.Changes(Read(edge), CookieSync.Picture(Read(edge).Concat(new[] { Cookie("c1", "v1", later) })));
            var gone = CookieSync.SafeDeletes(fromEdge.Item2, Read(durable), lastCef);
            foreach (var key in gone)
            {
                durable.DeleteAsync(CookieSync.FromKey(key)).GetAwaiter().GetResult();
            }

            Assert.IsNull(durable.Value("c1"), "The sign out in the tab counts on the durable side.");
            Assert.AreEqual(18, Read(durable).Count);
            Assert.AreEqual("v2", durable.Value("c2"));
        }

        // ------------------------------------------ the passing to the file (StoreSessions.FillFile)

        [Test]
        public void AFailedPassingIsRetriedAndTheTabKeepsItsOwnTest()
        {
            // c) The passing fails the first time (Chromium doesn't answer): no mark, no file. The tab opens
            // meanwhile and, not being file mode, writes to Chromium. At the second attempt the file holds
            // everything of Chromium and of the tab.
            var path = Path.Combine(folder, "atrio-sesiones.dat");
            var markPath = Path.Combine(folder, "atrio-sesiones-pasadas.txt");
            Action writeMark = () => File.WriteAllText(markPath, "1\n");
            var fileJar = new ProtectedCookieJar(path);

            Assert.IsFalse(StoreSessions.FillFile(fileJar, null, writeMark));
            Assert.IsFalse(File.Exists(markPath), "No mark without a passing.");
            Assert.IsFalse(File.Exists(path), "Nothing was written to the file.");

            foreach (var cookie in Twenty())
            {
                Write(atrio, cookie);
            }

            for (var i = 0; i < 4; i++)
            {
                Write(atrio, Cookie("tab" + i, "from-the-tab-" + i, i % 2 == 0 ? later : (DateTime?)null));
            }

            Assert.IsTrue(StoreSessions.FillFile(fileJar, Read(atrio), writeMark));
            Assert.IsTrue(File.Exists(markPath));

            var seeded = Read(new ProtectedCookieJar(path));
            Assert.AreEqual(24, seeded.Count, "Chromium's 20 and the tab's 4.");
            Assert.AreEqual("v3", seeded.Single(a => a.Name == "c3").Value);
            Assert.AreEqual("from-the-tab-2", seeded.Single(a => a.Name == "tab2").Value);
        }

        [Test]
        public void AFileWithoutTheMarkIsFilledAroundWhatItHasTest()
        {
            // d) A readable .dat with three cookies and no mark is not taken as already passed: Chromium's
            // missing ones go in around what the file has, the file's value wins where they differ, and the
            // mark comes only after saving and reading back.
            var path = Path.Combine(folder, "atrio-sesiones.dat");
            var markPath = Path.Combine(folder, "atrio-sesiones-pasadas.txt");
            Action writeMark = () => File.WriteAllText(markPath, "1\n");
            var fileJar = new ProtectedCookieJar(path);
            Write(fileJar, Cookie("c0", "from-the-file", later));
            Write(fileJar, Cookie("extra0", "kept-0", later));
            Write(fileJar, Cookie("extra1", "kept-1"));
            Save(fileJar);
            Assert.IsFalse(File.Exists(markPath));

            Assert.IsTrue(StoreSessions.FillFile(fileJar, Twenty(), writeMark));
            Assert.IsTrue(File.Exists(markPath), "The mark comes after the merge verifies.");

            var seeded = Read(new ProtectedCookieJar(path));
            Assert.AreEqual(22, seeded.Count, "The 20 of Chromium around the file's own.");
            Assert.AreEqual("from-the-file", seeded.Single(a => a.Name == "c0").Value, "The file's value wins where they differ.");
            Assert.AreEqual("kept-0", seeded.Single(a => a.Name == "extra0").Value);
            Assert.AreEqual("kept-1", seeded.Single(a => a.Name == "extra1").Value);
            Assert.AreEqual("v5", seeded.Single(a => a.Name == "c5").Value);
        }

        // ------------------------------------------ the file gone (recovery and loss)

        [Test]
        public void ALostFileIsRecoveredFromItsBackupTest()
        {
            // e) The .dat is gone and its .bak reads whole: the file comes back entire and the mark stays.
            var path = Path.Combine(folder, "atrio-sesiones.dat");
            var markPath = Path.Combine(folder, "atrio-sesiones-pasadas.txt");
            var jar = new ProtectedCookieJar(path);
            Write(jar, Cookie("session", "secret-1"));
            Write(jar, Cookie("remember", "keep-1", later));
            Save(jar);
            File.WriteAllText(markPath, "1\n");

            File.Copy(path, path + ".bak");
            File.Delete(path);

            var values = Read(new ProtectedCookieJar(path));
            Assert.AreEqual(2, values.Count, "Recovered whole from the backup.");
            Assert.AreEqual("secret-1", values.Single(a => a.Name == "session").Value);
            Assert.AreEqual("keep-1", values.Single(a => a.Name == "remember").Value);
            Assert.IsTrue(File.Exists(path), "The backup is the file again.");
            Assert.IsFalse(File.Exists(path + ".bak"));
            Assert.IsTrue(File.Exists(markPath), "A recovered file keeps its mark.");
        }

        [Test]
        public void ALostFileWithTheMarkForgetsItAndSignsOutNothingTest()
        {
            // e) The .dat is gone, no backup, mark present: a lost file. The mark and the pictures of the file
            // and of Chromium are forgotten (the Windows one stays), and turning the setting off then deletes
            // nothing in Chromium, which keeps everything.
            var path = Path.Combine(folder, "atrio-sesiones.dat");
            var markPath = Path.Combine(folder, "atrio-sesiones-pasadas.txt");
            var fileJar = new ProtectedCookieJar(path);
            SignInWithAtrio();
            foreach (var cookie in Read(atrio))
            {
                Write(fileJar, cookie);
            }

            Save(fileJar);
            File.WriteAllText(markPath, "1\n");
            var sideMirror = new SessionMirror(new ProtectedCookieJar(path), Path.Combine(folder, "atrio-sesiones.txt"));
            var picture = CookieSync.Picture(Read(atrio));
            sideMirror.SaveSidePicture('C', picture);
            sideMirror.SaveSidePicture('F', picture);
            sideMirror.SaveSidePicture('W', picture);
            File.Delete(path);

            Assert.AreEqual(0, Read(new ProtectedCookieJar(path)).Count, "The lost file starts empty.");
            Assert.IsFalse(File.Exists(markPath), "The mark goes with the lost file.");
            Assert.AreEqual(0, sideMirror.LoadSidePicture('C').Count, "No picture is left to call anything gone.");
            Assert.AreEqual(0, sideMirror.LoadSidePicture('F').Count);
            Assert.Greater(sideMirror.LoadSidePicture('W').Count, 0, "The picture of the Windows browser is kept.");

            // Turning the setting off passes the file to Chromium (Replay in StoreSessions): both sides are
            // read, then Chromium is compared with its picture, which the loss already removed.
            var fromList = Read(new ProtectedCookieJar(path));
            var toList = Read(atrio);
            var baseline = sideMirror.LoadSidePicture('C');
            var fromNow = CookieSync.Index(fromList);
            var toNow = CookieSync.Index(toList);
            var deletes = baseline.Keys.Where(k => !fromNow.ContainsKey(k) &&
                toNow.TryGetValue(k, out var there) && CookieSync.Fingerprint(there) == baseline[k]).ToList();
            foreach (var key in deletes)
            {
                atrio.DeleteAsync(CookieSync.FromKey(key)).GetAwaiter().GetResult();
            }

            Assert.AreEqual("secret-1", atrio.Value("session"), "Chromium keeps every session.");
            Assert.AreEqual("keep-1", atrio.Value("remember"));
            Assert.AreEqual("v1", atrio.Value("visitor"));
            Assert.AreEqual("p1", atrio.Value("plain"));
            Assert.AreEqual(0, atrio.Deletes);
        }
    }
}
