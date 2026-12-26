using CefSharp;
using Microsoft.Web.WebView2.Core;
using Playnite.Atrio;
using Playnite.SDK;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using CefSameSite = CefSharp.Enums.CookieSameSite;

namespace Playnite.WebView
{
    /// <summary>The cookies of the browser of Atrio (CEF). Its jar is one for every view.</summary>
    public class CefCookieJar : ICookieJar
    {
        private static readonly ILogger logger = LogManager.GetLogger();

        public Task<List<BridgeCookie>> ReadAsync() => ReadAllAsync();

        public Task WriteAsync(BridgeCookie cookie) => SetAsync(Cef.GetGlobalCookieManager(), cookie);

        public Task DeleteAsync(BridgeCookie cookie)
        {
            // Only that cookie: an expired copy with its domain and path replaces it. Deleting by name would also
            // take the ones of the same name in the host, the domain or other paths. HttpOnly, because only a cookie
            // with it can replace one that has it.
            cookie.Value = string.Empty;
            cookie.HttpOnly = true;
            cookie.Expires = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            return Cef.GetGlobalCookieManager().SetCookieAsync(CookieSync.GetUrl(cookie), ToCef(cookie));
        }

        public Task SaveAsync() => Cef.GetGlobalCookieManager().FlushStoreAsync();

        /// <summary>Every cookie, null while the browser of Atrio isn't running.</summary>
        public static async Task<List<BridgeCookie>> ReadAllAsync()
        {
            if (!Cef.IsInitialized.GetValueOrDefault())
            {
                return null;
            }

            var cookies = await Cef.GetGlobalCookieManager().VisitAllCookiesAsync();
            return cookies.Select(a => new BridgeCookie
            {
                Name = a.Name,
                Value = a.Value,
                Domain = a.Domain,
                Path = a.Path.IsNullOrEmpty() ? "/" : a.Path,
                Expires = a.Expires,
                HttpOnly = a.HttpOnly,
                Secure = a.Secure,
                SameSite = a.SameSite == CefSameSite.NoRestriction ? 1 : a.SameSite == CefSameSite.LaxMode ? 2 : a.SameSite == CefSameSite.StrictMode ? 3 : 0
            }).ToList();
        }

        /// <summary>A cookie without HttpOnly can't replace one that has it: the second try keeps it.</summary>
        public static async Task<bool> SetAsync(ICookieManager manager, BridgeCookie cookie)
        {
            try
            {
                if (await manager.SetCookieAsync(CookieSync.GetUrl(cookie), ToCef(cookie)) ||
                    (!cookie.HttpOnly && await manager.SetCookieAsync(CookieSync.GetUrl(cookie), ToCef(cookie, true))))
                {
                    return true;
                }

                logger.Info($"The other browser refused the cookie {cookie.Name} of {cookie.Domain}.");
            }
            catch (Exception e) when (!(e is OutOfMemoryException))
            {
                logger.Debug(e, $"Failed to pass the cookie {cookie.Name} of {cookie.Domain} from Edge.");
            }

            return false;
        }

        public static CefSharp.Cookie ToCef(BridgeCookie a, bool httpOnly = false)
        {
            return new CefSharp.Cookie
            {
                Name = a.Name,
                Value = a.Value,

                // A cookie of only one host goes without a domain: with one it would reach its subdomains.
                Domain = a.Domain.StartsWith(".") ? a.Domain : null,
                Path = a.Path,
                Expires = a.Expires,
                HttpOnly = a.HttpOnly || httpOnly,
                Secure = a.Secure,
                SameSite = a.SameSite == 1 ? CefSameSite.NoRestriction : a.SameSite == 3 ? CefSameSite.StrictMode : a.SameSite == 2 ? CefSameSite.LaxMode : CefSameSite.Unspecified
            };
        }
    }

    /// <summary>The cookies of one profile of the browser of Windows. Only on the thread that owns the browser.</summary>
    public class WindowsCookieJar : ICookieJar
    {
        private readonly CoreWebView2CookieManager manager;

        public WindowsCookieJar(CoreWebView2CookieManager manager)
        {
            this.manager = manager;
        }

        public async Task<List<BridgeCookie>> ReadAsync() => (await manager.GetCookiesAsync(null)).Select(FromCore).ToList();

        public Task WriteAsync(BridgeCookie cookie)
        {
            manager.AddOrUpdateCookie(ToCore(manager, cookie));
            return Task.CompletedTask;
        }

        public async Task DeleteAsync(BridgeCookie cookie)
        {
            foreach (var found in (await manager.GetCookiesAsync(null)).Where(a => FromCore(a).Key == cookie.Key))
            {
                manager.DeleteCookie(found);
            }
        }

        // The browser of Windows writes its cookies by itself.
        public Task SaveAsync() => Task.CompletedTask;

        public static BridgeCookie FromCore(CoreWebView2Cookie a)
        {
            return new BridgeCookie
            {
                Name = a.Name,
                Value = a.Value,
                Domain = a.Domain,
                Path = a.Path.IsNullOrEmpty() ? "/" : a.Path,
                Expires = a.IsSession ? (DateTime?)null : a.Expires,
                HttpOnly = a.IsHttpOnly,
                Secure = a.IsSecure,
                SameSite = a.SameSite == CoreWebView2CookieSameSiteKind.None ? 1 : a.SameSite == CoreWebView2CookieSameSiteKind.Strict ? 3 : 2
            };
        }

        public static CoreWebView2Cookie ToCore(CoreWebView2CookieManager manager, BridgeCookie a)
        {
            var cookie = manager.CreateCookie(a.Name, a.Value, a.Domain, a.Path);
            cookie.IsHttpOnly = a.HttpOnly;
            cookie.IsSecure = a.Secure;
            if (a.Expires.HasValue)
            {
                cookie.Expires = a.Expires.Value;
            }

            if (a.SameSite == 1)
            {
                cookie.SameSite = CoreWebView2CookieSameSiteKind.None;
                cookie.IsSecure = true;
            }
            else if (a.SameSite == 3)
            {
                cookie.SameSite = CoreWebView2CookieSameSiteKind.Strict;
            }
            else
            {
                cookie.SameSite = CoreWebView2CookieSameSiteKind.Lax;
            }

            return cookie;
        }
    }
}
