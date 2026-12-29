using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.Windows;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;

namespace Playnite.WebView
{
    /// <summary>
    /// The view that comes up when the browser that Windows brings (WebView2) is not there or could not
    /// start. It holds no browser: it only says, in clear words, what is missing and how to install it,
    /// and it answers every question an add-on may ask with empty values. Atrio stays open either way.
    /// </summary>
    public class WebViewUnavailable : IWebView
    {
        public const string MissingMessageKey = "LOCAtrioWebViewMissing";

        /// <summary>The localized words for the missing browser (LocSource.xaml / es_ES.xaml, like the other Atrio texts).</summary>
        public static string MissingMessage => ResourceProvider.GetString(MissingMessageKey) ?? MissingMessageKey;

        private readonly WebViewSettings settings;
        private readonly bool offscreen;
        private WindowsWebViewWindow window;
        private string address = string.Empty;
        private bool disposed;

        public WebViewUnavailable(WebViewSettings settings, bool offscreen)
        {
            this.settings = settings;
            this.offscreen = offscreen;
            if (!offscreen)
            {
                // Same window the Windows view uses, with the message where the page would be.
                window = new WindowsWebViewWindow();
                var owner = WindowManager.CurrentWindow;
                if (owner != null && owner.IsVisible)
                {
                    window.Owner = owner;
                }

                if (settings.WindowWidth > 0)
                {
                    window.Width = settings.WindowWidth;
                }

                if (settings.WindowHeight > 0)
                {
                    window.Height = settings.WindowHeight;
                }

                window.Title = "Atrio";
                var text = new TextBlock
                {
                    Text = MissingMessage,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(16)
                };
                window.PanelContent.Children.Add(text);
            }
        }

        public bool CanExecuteJavascriptInMainFrame => false;

        public Window WindowHost => window;

        public event EventHandler NavigationChanged;
        public event EventHandler<WebViewLoadingChangedEventArgs> LoadingChanged;

        public void Open()
        {
            window?.Show();
        }

        public bool? OpenDialog()
        {
            return window?.ShowDialog();
        }

        public void NavigateAndWait(string url)
        {
            Navigate(url);
        }

        public void Navigate(string url)
        {
            address = url ?? string.Empty;
            LoadingChanged?.Invoke(this, new WebViewLoadingChangedEventArgs { IsLoading = false });
            NavigationChanged?.Invoke(this, new EventArgs());
        }

        public string GetPageText() => MissingMessage;

        public Task<string> GetPageTextAsync() => Task.FromResult(MissingMessage);

        public string GetPageSource() => "<html><body>" + MissingMessage + "</body></html>";

        public Task<string> GetPageSourceAsync() => Task.FromResult(GetPageSource());

        public string GetCurrentAddress() => address;

        public void DeleteDomainCookies(string domain)
        {
        }

        public void DeleteDomainCookiesRegex(string domainRegex)
        {
        }

        public void DeleteCookies(string url, string name)
        {
        }

        public List<HttpCookie> GetCookies() => new List<HttpCookie>();

        public void SetCookies(string url, string domain, string name, string value, string path, DateTime expires)
        {
        }

        public void SetCookies(string url, HttpCookie cookie)
        {
        }

        public void Close()
        {
            window?.Close();
        }

        public Task<JavaScriptEvaluationResult> EvaluateScriptAsync(string script)
        {
            return Task.FromResult(new JavaScriptEvaluationResult { Success = false, Message = MissingMessage });
        }

        public void Dispose()
        {
            if (disposed)
            {
                return;
            }

            disposed = true;
            try
            {
                window?.Close();
            }
            catch (Exception)
            {
            }
        }
    }
}
