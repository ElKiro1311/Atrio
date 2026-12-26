using NUnit.Framework;
using Playnite.Atrio;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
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
    }
}
