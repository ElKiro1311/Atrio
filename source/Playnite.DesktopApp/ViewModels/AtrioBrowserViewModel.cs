using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Playnite.Atrio;
using Playnite.Commands;
using Playnite.Common;
using Playnite.DesktopApp.Atrio;
using Playnite.SDK;
using Playnite.WebView;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace Playnite.DesktopApp.ViewModels
{
    /// <summary>
    /// The browser of Atrio. It is a page of the application, next to the others, and it shares its
    /// sessions with the views used to connect the stores. It runs on the engine of Edge that Windows brings, which
    /// plays the videos of the stores with their sound and carries extensions; without it, the page says so and
    /// links to where Microsoft offers it.
    /// </summary>
    public class BrowserViewModel : ObservableObject
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private readonly DesktopAppViewModel main;
        private FrameworkElement browser;
        private WebView2 edge;
        private Task edgeReady;
        private bool edgeStarted;
        private CookieBridge cookies;
        private readonly DispatcherTimer cookieTimer;
        private readonly DispatcherTimer cookieHeartbeat;
        private bool visitedSteam;
        private bool shown;
        private bool restarted;

        /// <summary>The number the engine gave the navigation under way, which its end comes back with.</summary>
        private ulong loading;

        // While nobody sees the page (another tab, the window minimized or in the tray) the engine of Windows draws
        // nothing of it and, a while later, the page is suspended: it takes no processor and Windows gets its memory
        // back. It comes back as it was, with what was written in its fields. A page that plays sound or downloads
        // something is left as it is. A game brings nothing of its own: launching one minimizes Atrio unless the person
        // chose otherwise, and a window left on screen may be on another monitor, being read.
        private readonly DispatcherTimer restTimer;
        private readonly HashSet<CoreWebView2DownloadOperation> downloads = new HashSet<CoreWebView2DownloadOperation>();
        private Window watchedWindow;

        /// <summary>Unseen for this long before it is suspended, so a quick look elsewhere freezes nothing.</summary>
        private const int RestAfterSeconds = 30;

        /// <summary>Until then, the pages of extensions open by themselves (see IsUnaskedExtensionPage).</summary>
        private DateTime quietUntil = DateTime.MinValue;

        /// <summary>Applications of the extensions under way, all on the thread of the window.</summary>
        private int installing;

        /// <summary>The last page asked for by the person or by a page, not by an extension on its own.</summary>
        private string pageWanted;

        /// <summary>Created with the first page: most of the time nobody needs it.</summary>
        public FrameworkElement Browser => browser ?? (browser = CreateBrowser());

        /// <summary>True when the page runs on the engine of Edge.</summary>
        public bool UsesEdge => Browser is WebView2;

        private string address;
        public string Address
        {
            get => address;
            set => SetValue(ref address, value);
        }

        private bool isLoading;
        public bool IsLoading
        {
            get => isLoading;
            private set => SetValue(ref isLoading, value);
        }

        public RelayCommand<object> BackCommand { get; }
        public RelayCommand<object> ForwardCommand { get; }
        public RelayCommand<object> ReloadCommand { get; }
        public RelayCommand<object> GoCommand { get; }
        public RelayCommand<object> OpenOutsideCommand { get; }
        public RelayCommand<object> CloseCommand { get; }

        public BrowserViewModel(DesktopAppViewModel main)
        {
            this.main = main;
            BackCommand = new RelayCommand<object>(_ => OnPage(core => core.GoBack()), _ => PageAllows(core => core.CanGoBack));
            ForwardCommand = new RelayCommand<object>(_ => OnPage(core => core.GoForward()), _ => PageAllows(core => core.CanGoForward));
            ReloadCommand = new RelayCommand<object>(_ => OnPage(core => core.Reload()),
                _ => PageAllows(core => core.Source != "about:blank"));
            GoCommand = new RelayCommand<object>(_ => Go());
            OpenOutsideCommand = new RelayCommand<object>(_ =>
            {
                if (!Address.IsNullOrEmpty())
                {
                    ProcessStarter.StartUrl(Address)?.Dispose();
                }
            });
            CloseCommand = new RelayCommand<object>(_ =>
            {
                main.CloseBrowser();
                Navigate("about:blank");
            });

            // A sign in done in the browser reaches the rest of Atrio soon after each page, and from time to time
            // while it stays open, for the pages that change their session without loading a new one.
            cookieTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            cookieTimer.Tick += async (_, __) =>
            {
                cookieTimer.Stop();
                await PassSessionsFromEdgeAsync();
            };

            cookieHeartbeat = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            cookieHeartbeat.Tick += async (_, __) => await PassSessionsFromEdgeAsync();

            // Test builds don't wait as long.
            restTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(int.TryParse(AtrioInfo.GetTestSetting("ATRIO_BROWSER_REST_SECONDS"), out var seconds)
                    ? seconds
                    : RestAfterSeconds)
            };
            restTimer.Tick += async (_, __) => await SuspendPageAsync();
        }

        private FrameworkElement CreateBrowser()
        {
            if (EdgeBrowser.IsAvailable())
            {
                try
                {
                    return CreateEdge();
                }
                catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
                {
                    logger.Error(e, "Failed to create the browser of Edge.");
                    edge = null;
                    edgeReady = null;
                }
            }

            return CreateNotice("LOCAtrioBrowserUnavailable");
        }

        /// <summary>What takes the place of the page. Without the engine, with the link to where Microsoft offers it.</summary>
        private FrameworkElement CreateNotice(string text)
        {
            var message = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                FontSize = 16,
                TextAlignment = TextAlignment.Center,
                Foreground = Brushes.White
            };
            message.Inlines.Add(new Run(ResourceProvider.GetString(text)));
            if (text == "LOCAtrioBrowserUnavailable")
            {
                message.Inlines.Add(new LineBreak());
                message.Inlines.Add(new LineBreak());
                message.Inlines.Add(new Hyperlink(new Run(ResourceProvider.GetString("LOCAtrioStoreWindowsBrowserDownload")))
                {
                    Command = GlobalCommands.NavigateUrlCommand,
                    CommandParameter = "https://developer.microsoft.com/microsoft-edge/webview2/"
                });
            }

            return new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(27, 40, 56)),
                Padding = new Thickness(40),
                Child = new Grid
                {
                    Children =
                    {
                        new StackPanel
                        {
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            MaxWidth = 640,
                            Children = { message }
                        }
                    }
                }
            };
        }

        private WebView2 CreateEdge()
        {
            edge = new WebView2 { DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 27, 40, 56) };
            cookies = new CookieBridge(EdgeBrowser.SessionsPicturePath, () => main.AppSettings.StoreWebViewsUseWindowsBrowser);
            edgeReady = StartEdgeSafeAsync(edge);
            return edge;
        }

        private async Task StartEdgeSafeAsync(WebView2 view)
        {
            try
            {
                await StartEdgeAsync(view);
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Error(e, "Failed to start the browser of Edge.");
                if (edge == view)
                {
                    ReplaceEdge(CreateNotice(restarted ? "LOCAtrioBrowserCrashed" : "LOCAtrioBrowserUnavailable"));
                }
            }
        }

        /// <summary>The engine starts again once; if it goes a second time, the page says so.</summary>
        private void OnEdgeExited(WebView2 view)
        {
            if (edge != view)
            {
                return;
            }

            if (restarted)
            {
                ReplaceEdge(CreateNotice("LOCAtrioBrowserCrashed"));
                return;
            }

            restarted = true;
            logger.Info("Starting the browser of Edge again.");
            EdgeBrowser.ForgetEnvironment();
            ReplaceEdge(null);
        }

        /// <summary>Puts something else where the failed view was: a notice, or (null) a new view.</summary>
        private void ReplaceEdge(FrameworkElement replacement)
        {
            var failed = edge;
            edge = null;
            edgeReady = null;
            edgeStarted = false;
            loading = 0;
            IsLoading = false;
            restTimer.Stop();
            downloads.Clear();
            cookieTimer.Stop();
            cookieHeartbeat.Stop();
            browser = replacement ?? CreateBrowser();
            OnPropertyChanged(nameof(Browser));
            OnPropertyChanged(nameof(UsesEdge));
            CommandManager.InvalidateRequerySuggested();
            try
            {
                failed?.Dispose();
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Debug(e, "Failed to close the browser of Edge.");
            }
        }

        private async Task StartEdgeAsync(WebView2 view)
        {
            var environment = await EdgeBrowser.GetEnvironmentAsync(main.AppSettings.Language);
            await view.EnsureCoreWebView2Async(environment);
            if (edge != view)
            {
                return;
            }

            var core = view.CoreWebView2;
            core.Settings.IsStatusBarEnabled = true;
            core.Settings.AreDevToolsEnabled = PlayniteEnvironment.IsDebugBuild || Environment.GetEnvironmentVariable("ATRIO_BANCO") == "1";
            MuteEdge(core, !shown);

            // Test builds keep what a page downloads in the folder of the test.
            var downloadsFolder = AtrioInfo.GetTestSetting("ATRIO_WV2_DOWNLOADS");
            if (!string.IsNullOrEmpty(downloadsFolder))
            {
                core.Profile.DefaultDownloadFolderPath = downloadsFolder;
            }

            core.ProcessFailed += (_, e) =>
            {
                logger.Error($"The engine of Edge failed: {e.ProcessFailedKind}, {e.Reason}.");
                if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited &&
                    Application.Current?.Dispatcher.HasShutdownStarted == false)
                {
                    // Not from inside the event: the view that raised it goes away.
                    Application.Current.Dispatcher.BeginInvoke(new Action(() => OnEdgeExited(view)));
                }
            };

            core.SourceChanged += (_, __) =>
            {
                // Extensions open their welcome and their news by themselves when they're installed or updated, and
                // here there's only one tab: the page the person was opening comes back.
                if (IsUnaskedExtensionPage(core.Source) && !IsExtensionPage(pageWanted) && !pageWanted.IsNullOrEmpty())
                {
                    logger.Info($"Page opened by an extension left closed: {core.Source}");
                    core.Navigate(pageWanted);
                    return;
                }

                OnAddress(core.Source);
                CommandManager.InvalidateRequerySuggested();
            };

            core.HistoryChanged += (_, __) => CommandManager.InvalidateRequerySuggested();

            core.NavigationStarting += (_, e) =>
            {
                // The links to the clients of the stores open the client, and only after a click.
                if (LinkBrowsers.IsStoreClientLink(e.Uri))
                {
                    e.Cancel = true;
                    if (e.IsUserInitiated)
                    {
                        ProcessStarter.StartUrl(e.Uri)?.Dispose();
                    }

                    return;
                }

                // A page of an extension the person opens, from one of its links, is theirs.
                if (!IsUnaskedExtensionPage(e.Uri))
                {
                    pageWanted = e.Uri;
                }

                loading = e.NavigationId;
                IsLoading = true;
            };

            core.LaunchingExternalUriScheme += (_, e) =>
            {
                e.Cancel = true;
                if (e.IsUserInitiated && LinkBrowsers.IsStoreClientLink(e.Uri))
                {
                    ProcessStarter.StartUrl(e.Uri)?.Dispose();
                }
            };

            core.NewWindowRequested += (_, e) =>
            {
                if (LinkBrowsers.IsStoreClientLink(e.Uri))
                {
                    e.Handled = true;
                    if (e.IsUserInitiated)
                    {
                        ProcessStarter.StartUrl(e.Uri)?.Dispose();
                    }

                    return;
                }

                if (IsUnaskedExtensionPage(e.Uri))
                {
                    e.Handled = true;
                    logger.Info($"Page opened by an extension left closed: {e.Uri}");
                    return;
                }

                // Signing in with another account needs its own small window to report back to the page; the rest
                // opens here, like the browser of Atrio always did.
                if (e.WindowFeatures.HasSize || e.WindowFeatures.HasPosition)
                {
                    return;
                }

                e.Handled = true;
                if (!e.Uri.IsNullOrEmpty())
                {
                    core.Navigate(e.Uri);
                }
            };

            core.NavigationCompleted += (_, e) =>
            {
                // One that was canceled, or overtaken by another, ends without ending the one under way.
                if (e.NavigationId == loading)
                {
                    IsLoading = false;
                }

                RestartCookieTimer();

                // Going somewhere wakes a suspended page: unseen, it rests again.
                UpdateRest();
            };

            core.IsDocumentPlayingAudioChanged += (_, __) =>
            {
                if (AtrioInfo.IsBrowserKeptMuted)
                {
                    logger.Info($"Browser muted for the test: playing audio = {core.IsDocumentPlayingAudio}, IsMuted = {core.IsMuted}");
                }

                UpdateRest();
            };
            core.DownloadStarting += (_, e) =>
            {
                var download = e.DownloadOperation;
                downloads.Add(download);
                download.StateChanged += (s, a) =>
                {
                    // One that was interrupted can go on again.
                    if (download.State == CoreWebView2DownloadState.InProgress)
                    {
                        downloads.Add(download);
                    }
                    else
                    {
                        downloads.Remove(download);
                    }

                    UpdateRest();
                };
                UpdateRest();
            };

            await cookies.SyncAsync(core.CookieManager);

            // The engine could have failed meanwhile, and another view or a notice took its place.
            if (edge != view)
            {
                return;
            }

            // The page opens right away; the extensions loaded before are in the browser already.
            edgeStarted = true;
            CommandManager.InvalidateRequerySuggested();
            WatchWindow();
            if (!Address.IsNullOrEmpty())
            {
                pageWanted = Address;
                core.Navigate(Address);
            }

            if (shown)
            {
                cookieHeartbeat.Start();
            }

            // The tab could have been left, or the window minimized, while the engine was starting.
            UpdateRest();
            await RefreshExtensionsAsync();
        }

        /// <summary>
        /// Loads or removes the extensions after the person changes them. An extension that just arrived works on
        /// the open page when it loads again.
        /// </summary>
        public async Task RefreshExtensionsAsync()
        {
            installing++;
            quietUntil = DateTime.MaxValue;
            bool added;
            try
            {
                added = await ApplyExtensionsAsync();
            }
            finally
            {
                if (--installing == 0)
                {
                    quietUntil = DateTime.UtcNow.AddSeconds(10);
                }
            }

            if (added)
            {
                var core = GetCore();
                var source = core?.Source;
                if (!source.IsNullOrEmpty() && !source.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
                {
                    core.Reload();
                }
            }
        }

        /// <summary>
        /// A page of an extension while extensions are being installed: their welcome and their news. Edge says those
        /// were asked for by the person, so the time is what tells them apart.
        /// </summary>
        private bool IsUnaskedExtensionPage(string url)
        {
            return IsExtensionPage(url) && DateTime.UtcNow < quietUntil;
        }

        private static void TryNavigate(CoreWebView2 core, string url)
        {
            try
            {
                core.Navigate(url);
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Warn(e, $"The browser of Edge couldn't open {url}.");
            }
        }

        private static bool IsExtensionPage(string url)
        {
            return url?.StartsWith("chrome-extension:", StringComparison.OrdinalIgnoreCase) == true;
        }

        /// <summary>The engine of Edge, null when it isn't ready or it failed.</summary>
        private CoreWebView2 GetCore()
        {
            try
            {
                return edgeStarted ? edge?.CoreWebView2 : null;
            }
            catch (Exception e) when (e is InvalidOperationException || e is ObjectDisposedException)
            {
                return null;
            }
        }

        /// <summary>What a button of the bar does to the page, when there is one.</summary>
        private void OnPage(Action<CoreWebView2> action)
        {
            try
            {
                var core = GetCore();
                if (core != null)
                {
                    action(core);
                }
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Debug(e, "The page of the browser didn't do what its button asked.");
            }
        }

        /// <summary>False without an engine, so the buttons of the bar stay off.</summary>
        private bool PageAllows(Func<CoreWebView2, bool> question)
        {
            try
            {
                var core = GetCore();
                return core != null && question(core);
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                // Asked between the failure of the engine and its replacement.
                logger.Debug(e, "Failed to ask the browser of Edge about its page.");
                return false;
            }
        }

        private void RestartCookieTimer()
        {
            cookieTimer.Stop();
            cookieTimer.Start();
        }

        private async Task PassSessionsFromEdgeAsync()
        {
            try
            {
                var core = GetCore();
                if (core != null)
                {
                    await cookies.FromEdgeAsync(core.CookieManager);
                }
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Warn(e, "Failed to pass the sessions of the browser.");
            }
        }

        /// <summary>Loads or removes the extensions the person turned on. True when one was added.</summary>
        private async Task<bool> ApplyExtensionsAsync()
        {
            var core = GetCore();
            if (core == null)
            {
                return false;
            }

            try
            {
                return await EdgeBrowser.ApplyExtensionsAsync(core,
                    () => new List<string>(GameUnifier.Current?.Settings.BrowserExtensions ?? new List<string>()), CancellationToken.None);
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Error(e, "Failed to apply the extensions of the browser.");
                return false;
            }
        }

        private void OnAddress(string newAddress)
        {
            Address = newAddress;
            visitedSteam |= Address?.IndexOf("steam", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private void Navigate(string url)
        {
            var core = GetCore();
            if (core != null)
            {
                pageWanted = url;
                TryNavigate(core, url);
            }
            else
            {
                // Still starting: it opens this instead of what it was going to open.
                Address = url;
                pageWanted = url;
            }
        }

        public void Open(string url)
        {
            Address = url;
            pageWanted = url;
            var view = Browser;
            // Before the engine is ready, it opens Address when it is.
            var core = GetCore();
            if (core != null)
            {
                TryNavigate(core, url);
            }

            view.Focus();
        }

        private void Go()
        {
            var target = Address?.Trim();
            if (target.IsNullOrEmpty())
            {
                return;
            }

            Open(Regex.IsMatch(target, @"^[a-zA-Z][a-zA-Z0-9+.\-]*://") ? target : "https://" + target);
        }

        public async void OnShown()
        {
            shown = true;
            SetMuted(false);
            UpdateRest();
            try
            {
                var core = GetCore();
                if (core != null)
                {
                    // A sign in done meanwhile in a window of a store reaches this browser.
                    await cookies.SyncAsync(core.CookieManager);
                    if (shown)
                    {
                        cookieHeartbeat.Start();
                    }
                }
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Warn(e, "Failed to pass the sessions to the browser.");
            }
        }

        /// <summary>A trailer shouldn't keep playing behind the library.</summary>
        public async void OnHidden()
        {
            shown = false;
            SetMuted(true);
            cookieTimer.Stop();
            cookieHeartbeat.Stop();
            UpdateRest();
            await PassSessionsFromEdgeAsync();

            // Signing in or entering the PIN of Family View are done here: the pages of the games should notice.
            if (visitedSteam)
            {
                visitedSteam = false;
                SteamFriends.ForgetSession();
                main.SelectedGameDetails?.ReloadFriends();
                main.SelectedGameDetails?.Cards?.Reload();
            }
        }

        private void SetMuted(bool muted)
        {
            try
            {
                var core = GetCore();
                if (core != null)
                {
                    MuteEdge(core, muted);
                }
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Debug(e, "Failed to mute the browser.");
            }
        }

        /// <summary>The only place that sets the sound of the engine of Edge.</summary>
        private static void MuteEdge(CoreWebView2 core, bool muted)
        {
            core.IsMuted = AtrioInfo.BrowserMuted(muted);
            if (AtrioInfo.IsBrowserKeptMuted)
            {
                // Read back from the engine: the test plays nothing before seeing this.
                logger.Info($"Browser muted for the test: IsMuted = {core.IsMuted}");
            }
        }

        private void WatchWindow()
        {
            var window = main.Window?.Window;
            if (window == null || watchedWindow != null)
            {
                return;
            }

            watchedWindow = window;
            window.StateChanged += (_, __) => UpdateRest();
            window.IsVisibleChanged += (_, __) => UpdateRest();
        }

        /// <summary>
        /// Called whenever what decides it changes: the tab, the window, the sound of the page, its downloads and where it is.
        /// </summary>
        private void UpdateRest()
        {
            var core = GetCore();
            if (core == null)
            {
                return;
            }

            try
            {
                var seen = shown && (watchedWindow == null || !LightWhilePlaying.IsWindowHidden(watchedWindow));
                if (seen || downloads.Count > 0 || core.IsDocumentPlayingAudio)
                {
                    restTimer.Stop();

                    // Showing the view resumes the page by itself; with the window still out of sight, it's asked to.
                    edge.Visibility = Visibility.Visible;
                    if (core.IsSuspended)
                    {
                        core.Resume();
                    }
                }
                else
                {
                    // Minimizing the window leaves the view visible for WPF: hiding it is what tells the engine.
                    edge.Visibility = Visibility.Hidden;
                    if (!core.IsSuspended && !restTimer.IsEnabled)
                    {
                        restTimer.Start();
                    }
                }
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Debug(e, "Failed to rest the browser of Edge.");
            }
        }

        private async Task SuspendPageAsync()
        {
            restTimer.Stop();
            try
            {
                var core = GetCore();
                if (core == null)
                {
                    return;
                }

                // False for a page the engine keeps running, such as one in a call: it goes on, not drawn.
                logger.Debug($"Page of the browser suspended: {await core.TrySuspendAsync()}.");
            }
            catch (Exception e) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Debug(e, "The page of the browser did not suspend.");
            }

            // Seen again, or with sound or a download, while it was going to sleep.
            UpdateRest();
        }

        /// <summary>For the bench: runs a script on the page and gives back what it returns, as JSON.</summary>
        internal async Task<string> RunScriptAsync(string script)
        {
            await WaitReadyAsync();
            var core = GetCore();
            if (core != null)
            {
                return await core.ExecuteScriptAsync(script);
            }

            return null;
        }

        /// <summary>For the bench: waits until the engine of Edge is ready.</summary>
        internal Task WaitReadyAsync()
        {
            return edgeReady ?? Task.CompletedTask;
        }

        internal CoreWebView2 EdgeCore => GetCore();
    }
}
