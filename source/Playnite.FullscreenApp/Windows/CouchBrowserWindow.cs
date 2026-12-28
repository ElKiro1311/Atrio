using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Newtonsoft.Json;
using Playnite.Atrio;
using Playnite.Common;
using Playnite.Controls;
using Playnite.Input;
using Playnite.SDK;
using Playnite.SDK.Events;
using Playnite.WebView;
using Playnite.Windows;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using System.Windows.Threading;

namespace Playnite.FullscreenApp.Windows
{
    /// <summary>
    /// The browser of the mode for the couch, for links and guides. The page fills the screen inside a
    /// WebView2CompositionControl so the drawn pointer and prompts stay layered on top inside WPF: the left
    /// stick moves the pointer, A clicks, the right stick scrolls, B goes back, X writes in the field, Y goes
    /// to an address or searches. It shares sessions with the browser of the desktop and the stores.
    /// </summary>
    public class CouchBrowserWindow : WindowBase
    {
        private static readonly ILogger logger = LogManager.GetLogger();
        private static Task<CoreWebView2Environment> sharedEnvironment;

        /// <summary>What closing waits for the sessions at most.</summary>
        private const int CloseSyncMilliseconds = 3000;

        private WebView2CompositionControl browser;
        private readonly Grid page;
        private readonly FrameworkElement pointer;
        private readonly TranslateTransform pointerPlace = new TranslateTransform();
        private readonly TextBlock titleText;
        private readonly TextBlock addressText;
        /// <summary>The page to open when the browser is ready.</summary>
        private string startUrl;
        private CookieBridge cookies;
        private readonly DispatcherTimer cookieTimer;
        private readonly DispatcherTimer cookieHeartbeat;
        private bool restarted;
        private readonly Stopwatch clock = Stopwatch.StartNew();
        private TimeSpan lastFrame;
        /// <summary>The windows under this dialog, watched while it is open.</summary>
        private readonly List<Window> windowsBelow = new List<Window>();
        private Point position;
        private Vector pendingScroll;
        private bool keysWereSimulated = true;
        private bool clicking;
        private bool isReady;
        private bool isLoading = true;
        private bool closing;
        private bool syncFinished;
        private bool closed;
        private double zoom;

        /// <summary>The browser that is open, for the bench of tests.</summary>
        internal static CouchBrowserWindow Current { get; private set; }

        /// <summary>Whether the Windows browser is available. Replaced in tests; null means the real check.</summary>
        internal static Func<bool> WindowsAvailability { get; set; }

        /// <summary>The passing of the sessions on closing. Replaced in tests; null means the real one.</summary>
        internal static Func<CoreWebView2CookieManager, Task> CloseSyncOverride { get; set; }

        internal WebView2CompositionControl Browser => browser;
        internal uint BrowserProcessId => GetCore()?.BrowserProcessId ?? 0;
        internal Point PointerPosition => position;
        internal bool IsReady => isReady;
        internal bool IsLoading => isLoading;
        internal string CurrentTitle => titleText?.Text ?? string.Empty;
        internal string CurrentAddress => addressText?.Text ?? string.Empty;

        private static bool IsEngineAvailable() => WindowsAvailability?.Invoke() ?? WebViewFactory.IsWindowsBrowserAvailable();

        private static string DataFolder => System.IO.Path.Combine(PlaynitePaths.ConfigRootPath, "browser", "edge");

        private static Task<CoreWebView2Environment> GetEnvironmentAsync(string language)
        {
            var current = sharedEnvironment;
            if (current == null || current.IsFaulted || current.IsCanceled)
            {
                current = sharedEnvironment = CreateEnvironmentAsync(language);
            }

            return current;
        }

        private static Task<CoreWebView2Environment> CreateEnvironmentAsync(string language)
        {
            var folder = DataFolder;
            var acceptLanguage = LinkBrowsers.GetAcceptLanguage(language);
            BrowserCaches.Clean(System.IO.Path.Combine(folder, "EBWebView", "Default"), DateTime.UtcNow);

            var browserArguments = "--disk-cache-size=" + BrowserCaches.EdgePageCacheBytes;
            var offlineArguments = AtrioInfo.OfflineBrowserArguments();
            if (!string.IsNullOrEmpty(offlineArguments))
            {
                browserArguments += " " + offlineArguments;
            }

            var testArguments = AtrioInfo.GetTestSetting("ATRIO_WV2_ARGS");
            if (!string.IsNullOrEmpty(testArguments))
            {
                browserArguments += " " + testArguments;
            }

            var options = new CoreWebView2EnvironmentOptions
            {
                AreBrowserExtensionsEnabled = true,
                AdditionalBrowserArguments = browserArguments
            };
            if (acceptLanguage != null)
            {
                options.Language = acceptLanguage.Split(',')[0];
            }

            return CoreWebView2Environment.CreateAsync(null, folder, options);
        }

        /// <summary>Opens the page in the browser of the mode for the couch. False when it can't be shown.</summary>
        public static bool Open(string url)
        {
            if (url.IsNullOrEmpty())
            {
                return false;
            }

            if (!IsEngineAvailable())
            {
                ShowNotice("LOCAtrioBrowserUnavailable");
                return false;
            }

            if (Current != null)
            {
                Current.NavigateCore(url);
                return true;
            }

            var window = new CouchBrowserWindow(url);
            var owner = WindowManager.CurrentWindow;
            if (owner != null && owner != window && owner.IsVisible)
            {
                window.Owner = owner;
            }

            window.ShowDialog();
            return true;
        }

        private static void ShowNotice(string text)
        {
            FullscreenApplication.Current?.Dialogs?.ShowMessage(
                ResourceProvider.GetString(text),
                ResourceProvider.GetString("LOCAtrioBrowser"));
        }

        private CouchBrowserWindow(string url) : base()
        {
            startUrl = url;
            SetResourceReference(StyleProperty, "ChildWindowStyle");
            ShowInTaskbar = false;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            WindowStartupLocation = WindowStartupLocation.CenterOwner;
            WindowTools.ConfigureChildWindow(this);
            var scale = double.IsNaN(Height) ? 1 : Math.Max(1, Height / 1080);

            zoom = CouchBrowser.GetStartZoom(scale);

            titleText = new TextBlock { FontSize = 24, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
            addressText = new TextBlock { FontSize = 18, Opacity = 0.6, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(18, 0, 0, 0) };
            addressText.Text = url;

            pointer = CreatePointer(scale);
            page = new Grid { ClipToBounds = true };
            CreateBrowserControl();
            var overlay = new Canvas { IsHitTestVisible = false };
            overlay.Children.Add(pointer);
            page.Children.Add(overlay);

            var top = new DockPanel { Margin = new Thickness(40, 14, 40, 14), LayoutTransform = new ScaleTransform(scale, scale) };
            top.Children.Add(titleText);
            top.Children.Add(addressText);

            var hints = new WrapPanel { Margin = new Thickness(40, 12, 40, 14), LayoutTransform = new ScaleTransform(scale, scale) };
            AddHint(hints, ConfirmationPrompt(), "LOCAtrioBrowserClick");
            AddHint(hints, CancellationPrompt(), "LOCAtrioBrowserBack");
            AddHint(hints, "ButtonPromptX", "LOCAtrioBrowserWrite");
            AddHint(hints, "ButtonPromptY", "LOCAtrioBrowserGo");
            AddHint(hints, "ButtonPromptStart", "LOCAtrioBrowserEnter");
            AddHint(hints, "ButtonPromptRS", "LOCAtrioBrowserScroll");
            AddHint(hints, "ButtonPromptRT", "LOCAtrioBrowserZoom");
            AddHint(hints, "ButtonPromptBack", "LOCAtrioBrowserClose");

            var root = new Grid();
            root.SetResourceReference(Panel.BackgroundProperty, "MainBackgourndBrush");
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(top, 0);
            Grid.SetRow(page, 1);
            Grid.SetRow(hints, 2);
            root.Children.Add(top);
            root.Children.Add(page);
            root.Children.Add(hints);
            Content = root;

            AddHandler(Keyboard.KeyDownEvent, new KeyEventHandler(OnPadKey), true);
            AddHandler(Keyboard.KeyUpEvent, new KeyEventHandler(OnPadKey), true);
            Loaded += OnLoaded;
            Deactivated += OnDeactivated;
            Closing += OnClosing;
            Closed += OnClosed;

            // Like the Browser tab: a sign in reaches the rest of Atrio soon after each page, and from time to time
            // for the pages that change their session without loading a new one.
            cookieTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
            cookieTimer.Tick += async (_, __) =>
            {
                cookieTimer.Stop();
                await PassSessionsAsync();
            };
            cookieHeartbeat = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
            cookieHeartbeat.Tick += async (_, __) => await PassSessionsAsync();
        }

        private void CreateBrowserControl()
        {
            browser = new WebView2CompositionControl
            {
                DefaultBackgroundColor = System.Drawing.Color.FromArgb(255, 27, 40, 56),
                Focusable = true
            };

            // A real mouse also works: the drawn pointer steps aside until a stick moves again.
            browser.MouseMove += (_, e) =>
            {
                position = e.GetPosition(browser);
                pointer.Visibility = Visibility.Collapsed;
            };

            page.Children.Insert(0, browser);
        }

        private static string ConfirmationPrompt()
        {
            return GameControllerGesture.ConfirmationBinding == ControllerInput.B ? "ButtonPromptB" : "ButtonPromptA";
        }

        private static string CancellationPrompt()
        {
            return GameControllerGesture.CancellationBinding == ControllerInput.A ? "ButtonPromptA" : "ButtonPromptB";
        }

        private static void AddHint(Panel panel, string prompt, string text)
        {
            var item = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 34, 4) };
            var icon = new ContentControl { Focusable = false, Height = 30, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
            icon.SetResourceReference(ContentControl.ContentTemplateProperty, prompt);
            item.Children.Add(icon);
            item.Children.Add(new TextBlock { Text = ResourceProvider.GetString(text), FontSize = 20, VerticalAlignment = VerticalAlignment.Center });
            panel.Children.Add(item);
        }

        private FrameworkElement CreatePointer(double scale)
        {
            var arrow = new System.Windows.Shapes.Path
            {
                Data = Geometry.Parse("M 0,0 L 0,26 L 7,19.5 L 12,30 L 16.5,28 L 11.5,17.5 L 20,17.5 Z"),
                Fill = Brushes.White,
                Stroke = Brushes.Black,
                StrokeThickness = 1.5,
                StrokeLineJoin = PenLineJoin.Round,
                IsHitTestVisible = false,
                Effect = new DropShadowEffect { BlurRadius = 6, ShadowDepth = 2, Opacity = 0.45 }
            };

            var group = new TransformGroup();
            group.Children.Add(new ScaleTransform(scale, scale));
            group.Children.Add(pointerPlace);
            arrow.RenderTransform = group;
            return arrow;
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            Current = this;
            var controllers = FullscreenApplication.Current?.GameController;
            if (controllers != null)
            {
                // The stick moves the pointer here: as arrows it would also scroll the page.
                keysWereSimulated = controllers.SimulateNavigationKeys;
                controllers.SimulateNavigationKeys = false;
                controllers.InputWithoutKeyboard += OnPadWithoutKeyboard;
            }

            // Coming back to Atrio (the guide, View + Menu, the game closing) restores the main window, which is
            // disabled while this one is a dialog: nothing would take the pad there.
            for (var below = Owner; below != null; below = below.Owner)
            {
                below.Activated += OnBackInFront;
                windowsBelow.Add(below);
            }

            if (FullscreenApplication.Current != null)
            {
                FullscreenApplication.Current.PropertyChanged += OnApplicationChanged;
            }

            position = new Point(browser.ActualWidth / 2, browser.ActualHeight / 2);
            pointerPlace.X = position.X;
            pointerPlace.Y = position.Y;
            pointer.Visibility = Visibility.Visible;
            CompositionTarget.Rendering += OnRendering;
            await StartBrowserSafeAsync();
        }

        private async Task StartBrowserSafeAsync()
        {
            try
            {
                await StartBrowserAsync(browser);
            }
            catch (Exception ex) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Error(ex, "Failed to start the browser of the mode for the couch.");
                if (!closed)
                {
                    ShowNotice(restarted ? "LOCAtrioBrowserCrashed" : "LOCAtrioBrowserUnavailable");
                    Close();
                }
            }
        }

        private async Task StartBrowserAsync(WebView2CompositionControl view)
        {
            var environment = await GetEnvironmentAsync(FullscreenApplication.Current?.AppSettings.Language);
            if (closed || view != browser)
            {
                return;
            }

            await view.EnsureCoreWebView2Async(environment);
            if (closed || view != browser)
            {
                return;
            }

            var core = view.CoreWebView2;
            core.IsMuted = AtrioInfo.BrowserMuted(false);
            core.Settings.IsStatusBarEnabled = false;
            core.Settings.AreDevToolsEnabled = PlayniteEnvironment.IsDebugBuild || Environment.GetEnvironmentVariable("ATRIO_BANCO") == "1";

            // Test builds keep what a page downloads in the folder of the test.
            var downloadsFolder = AtrioInfo.GetTestSetting("ATRIO_WV2_DOWNLOADS");
            if (!string.IsNullOrEmpty(downloadsFolder))
            {
                core.Profile.DefaultDownloadFolderPath = downloadsFolder;
            }

            // There is nowhere to see a download with the pad, so none is kept: without this the files land in the
            // Downloads folder unnoticed.
            core.DownloadStarting += (_, args) =>
            {
                logger.Info("A download of the browser of the mode for the couch was cancelled.");
                args.Cancel = true;
                args.Handled = true;
            };

            core.DocumentTitleChanged += (_, __) =>
            {
                if (!closed)
                {
                    titleText.Text = core.DocumentTitle;
                }
            };

            core.SourceChanged += (_, __) =>
            {
                if (!closed)
                {
                    addressText.Text = core.Source;
                }
            };

            core.NavigationStarting += (_, args) =>
            {
                if (LinkBrowsers.IsStoreClientLink(args.Uri))
                {
                    args.Cancel = true;
                    if (args.IsUserInitiated)
                    {
                        ProcessStarter.StartUrl(args.Uri)?.Dispose();
                    }

                    return;
                }

                isLoading = true;
            };

            core.LaunchingExternalUriScheme += (_, args) =>
            {
                args.Cancel = true;
                if (args.IsUserInitiated && LinkBrowsers.IsStoreClientLink(args.Uri))
                {
                    ProcessStarter.StartUrl(args.Uri)?.Dispose();
                }
            };

            core.NewWindowRequested += (_, args) =>
            {
                if (LinkBrowsers.IsStoreClientLink(args.Uri))
                {
                    args.Handled = true;
                    if (args.IsUserInitiated)
                    {
                        ProcessStarter.StartUrl(args.Uri)?.Dispose();
                    }

                    return;
                }

                if (args.WindowFeatures.HasSize || args.WindowFeatures.HasPosition)
                {
                    return;
                }

                args.Handled = true;
                if (!args.Uri.IsNullOrEmpty())
                {
                    core.Navigate(args.Uri);
                }
            };

            core.NavigationCompleted += (_, __) =>
            {
                if (closed || view != browser)
                {
                    return;
                }

                isLoading = false;
                ApplyZoom();
                cookieTimer.Stop();
                cookieTimer.Start();
            };

            core.ProcessFailed += (_, args) =>
            {
                logger.Error($"The browser process of the mode for the couch failed: {args.ProcessFailedKind}, {args.Reason}.");
                if (args.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited && !closed)
                {
                    // Not from inside the event: the control that raised it goes away.
                    Dispatcher.BeginInvoke(new Action(() => OnBrowserExited(view)));
                }
            };

            // Its sessions are those of the Browser tab, with the same folder and picture, not those of the store
            // views. A bridge for each life of the browser: Edge starts without the cookies of the last session.
            cookies = new CookieBridge(System.IO.Path.Combine(DataFolder, "atrio-sesiones.txt"),
                () => FullscreenApplication.Current?.AppSettings?.StoreWebViewsUseWindowsBrowser == true);
            await cookies.SyncAsync(core.CookieManager);
            if (closed || view != browser)
            {
                return;
            }

            isReady = true;
            ApplyZoom();
            NavigateCore(startUrl);
            cookieHeartbeat.Start();
            browser.Focus();
            MovePointer();
        }

        /// <summary>The browser starts again once; if it goes a second time, the window says so and closes.</summary>
        private async void OnBrowserExited(WebView2CompositionControl view)
        {
            if (closed || closing || view != browser)
            {
                return;
            }

            isReady = false;
            isLoading = true;
            clicking = false;
            cookieTimer.Stop();
            cookieHeartbeat.Stop();
            sharedEnvironment = null;
            if (restarted)
            {
                ShowNotice("LOCAtrioBrowserCrashed");
                Close();
                return;
            }

            restarted = true;
            startUrl = addressText.Text;
            page.Children.Remove(view);
            try
            {
                view.Dispose();
            }
            catch (Exception ex) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Debug(ex, "Failed to close the browser of the mode for the couch.");
            }

            CreateBrowserControl();
            await StartBrowserSafeAsync();
        }

        private async Task PassSessionsAsync()
        {
            try
            {
                var core = GetCore();
                if (core != null)
                {
                    await cookies.FromEdgeAsync(core.CookieManager);
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                logger.Warn(ex, "Failed to pass the sessions of the browser of the mode for the couch.");
            }
        }

        private async void OnClosing(object sender, System.ComponentModel.CancelEventArgs e)
        {
            if (syncFinished || closed)
            {
                return;
            }

            var core = GetCore();
            if (core == null)
            {
                return;
            }

            e.Cancel = true;
            if (closing)
            {
                return;
            }

            closing = true;
            cookieTimer.Stop();
            cookieHeartbeat.Stop();
            try
            {
                // The window stays while the sessions are passed, but not for long: whatever doesn't answer
                // mustn't keep it open with the pad doing nothing.
                var sync = CloseSyncOverride?.Invoke(core.CookieManager) ?? cookies.FromEdgeAsync(core.CookieManager);
                if (await Task.WhenAny(sync, Task.Delay(CloseSyncMilliseconds)) != sync)
                {
                    logger.Warn("The sessions of the browser of the mode for the couch take too long, closing anyway.");
                }
            }
            catch (Exception ex) when (!(ex is OutOfMemoryException))
            {
                logger.Warn(ex, "Failed to pass the sessions of the browser of the mode for the couch.");
            }
            finally
            {
                syncFinished = true;
                if (!closed)
                {
                    _ = Dispatcher.BeginInvoke(new Action(() =>
                    {
                        if (!closed)
                        {
                            Close();
                        }
                    }));
                }
            }
        }

        private void OnClosed(object sender, EventArgs e)
        {
            closed = true;
            cookieTimer.Stop();
            cookieHeartbeat.Stop();
            CompositionTarget.Rendering -= OnRendering;
            var controllers = FullscreenApplication.Current?.GameController;
            if (controllers != null)
            {
                controllers.SimulateNavigationKeys = keysWereSimulated;
                controllers.InputWithoutKeyboard -= OnPadWithoutKeyboard;
            }

            foreach (var below in windowsBelow)
            {
                below.Activated -= OnBackInFront;
            }

            windowsBelow.Clear();
            if (FullscreenApplication.Current != null)
            {
                FullscreenApplication.Current.PropertyChanged -= OnApplicationChanged;
            }

            if (Current == this)
            {
                Current = null;
            }

            browser.Dispose();
        }

        private CoreWebView2 GetCore()
        {
            try
            {
                return !closed && isReady ? browser?.CoreWebView2 : null;
            }
            catch (Exception e) when (e is InvalidOperationException || e is ObjectDisposedException)
            {
                return null;
            }
        }

        private void NavigateCore(string url)
        {
            if (url.IsNullOrEmpty())
            {
                return;
            }

            var core = GetCore();
            if (core == null)
            {
                // Still starting: it opens this instead of what it was going to open.
                startUrl = url;
                return;
            }

            try
            {
                isLoading = true;
                core.Navigate(url);
            }
            catch (Exception ex) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                isLoading = false;
                logger.Warn(ex, $"The browser of the mode for the couch couldn't open {url}.");
            }
        }

        private async void SendCdp(string method, object parameters)
        {
            var core = GetCore();
            if (core == null)
            {
                return;
            }

            try
            {
                await core.CallDevToolsProtocolMethodAsync(method, JsonConvert.SerializeObject(parameters));
            }
            catch (Exception ex) when (!PlayniteEnvironment.ThrowAllErrors)
            {
                logger.Debug(ex, $"Failed to send {method} to the browser of the mode for the couch.");
            }
        }

        private double CssScale => isReady && browser.ZoomFactor > 0 ? browser.ZoomFactor : 1;

        private void MovePointer()
        {
            pointerPlace.X = position.X;
            pointerPlace.Y = position.Y;
            pointer.Visibility = Visibility.Visible;
            var scale = CssScale;
            SendCdp("Input.dispatchMouseEvent", new
            {
                type = "mouseMoved",
                x = position.X / scale,
                y = position.Y / scale,
                button = clicking ? "left" : "none",
                buttons = clicking ? 1 : 0
            });
        }

        private void OnRendering(object sender, EventArgs e)
        {
            var now = clock.Elapsed;
            var seconds = Math.Min(0.05, (now - lastFrame).TotalSeconds);
            lastFrame = now;
            if (!IsActive || closing || closed)
            {
                return;
            }

            var left = new Vector();
            var right = new Vector();
            var fine = new Vector();
            try
            {
                foreach (var controller in FullscreenApplication.Current?.GameController?.Controllers?.ToList() ?? new List<GameControllerManager.LoadedGameController>())
                {
                    if (!controller.Enabled)
                    {
                        continue;
                    }

                    var axes = controller.LastAnalogInputState;
                    left += new Vector(CouchBrowser.ToAxis(axes[ControllerInput.LeftStickX]), CouchBrowser.ToAxis(axes[ControllerInput.LeftStickY]));
                    right += new Vector(CouchBrowser.ToAxis(axes[ControllerInput.RightStickX]), CouchBrowser.ToAxis(axes[ControllerInput.RightStickY]));
                    var buttons = controller.LastInputState;
                    fine += new Vector(
                        (buttons[ControllerInput.DPadRight] == ControllerInputState.Pressed ? 1 : 0) - (buttons[ControllerInput.DPadLeft] == ControllerInputState.Pressed ? 1 : 0),
                        (buttons[ControllerInput.DPadDown] == ControllerInputState.Pressed ? 1 : 0) - (buttons[ControllerInput.DPadUp] == ControllerInputState.Pressed ? 1 : 0));
                }
            }
            catch (InvalidOperationException)
            {
                // A controller came or went while reading.
                return;
            }

            MoveBy((CouchBrowser.GetPointerSpeed(left.X, left.Y, Math.Max(600, browser.ActualWidth * 0.9)) + (fine * 240)) * seconds);
            ScrollBy(CouchBrowser.GetScrollSpeed(right.X, right.Y) * seconds);
        }

        /// <summary>Moves the pointer, in pixels of the page. Also used by the bench of tests.</summary>
        internal void MoveBy(Vector distance)
        {
            if (distance.Length < 0.01)
            {
                return;
            }

            position = CouchBrowser.Clamp(position + distance, browser.ActualWidth, browser.ActualHeight);
            MovePointer();
        }

        /// <summary>Scrolls the page where the pointer is; small amounts wait until they make a pixel.</summary>
        internal void ScrollBy(Vector distance)
        {
            pendingScroll += distance;
            var x = (int)pendingScroll.X;
            var y = (int)pendingScroll.Y;
            if (x == 0 && y == 0)
            {
                return;
            }

            pendingScroll -= new Vector(x, y);
            var scale = CssScale;
            SendCdp("Input.dispatchMouseEvent", new
            {
                type = "mouseWheel",
                x = position.X / scale,
                y = position.Y / scale,
                deltaX = -x,
                deltaY = -y
            });
        }

        internal void Press(bool down)
        {
            if (GetCore() == null)
            {
                return;
            }

            if (down)
            {
                browser.Focus();
            }

            clicking = down;
            var scale = CssScale;
            SendCdp("Input.dispatchMouseEvent", new
            {
                type = down ? "mousePressed" : "mouseReleased",
                x = position.X / scale,
                y = position.Y / scale,
                button = "left",
                buttons = down ? 1 : 0,
                clickCount = 1
            });
        }

        private void OnPadKey(object sender, KeyEventArgs e)
        {
            if (closing || closed)
            {
                e.Handled = true;
                return;
            }

            if (e is GameControllerInputEventArgs pad)
            {
                e.Handled = true;
                HandlePad(pad.Button, e.RoutedEvent == Keyboard.KeyDownEvent);
            }
            else if (e.RoutedEvent == Keyboard.KeyDownEvent && e.Key == Key.Escape)
            {
                e.Handled = true;
                Close();
            }
        }

        /// <summary>
        /// What is held when another window comes to the front, such as the game after View + Menu, is let go
        /// there, where this window doesn't see it.
        /// </summary>
        private void OnDeactivated(object sender, EventArgs e)
        {
            viewDown = menuDown = bothPressed = false;
            if (clicking)
            {
                Press(false);
            }
        }

        private void OnApplicationChanged(object sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(PlayniteApplication.IsActive) && FullscreenApplication.Current?.IsActive == true)
            {
                OnBackInFront(sender, e);
            }
        }

        /// <summary>Puts this window, or the dialog it has open over it, back in front.</summary>
        private void OnBackInFront(object sender, EventArgs e)
        {
            // Not from inside the event: restoring a window goes on to place it, which takes the activation back.
            Dispatcher.BeginInvoke(new Action(() =>
            {
                if (closed)
                {
                    return;
                }

                Window top = this;
                while (top.OwnedWindows.Cast<Window>().LastOrDefault(a => a.IsVisible) is Window dialog)
                {
                    top = dialog;
                }

                top.Activate();
            }));
        }

        /// <summary>While the page holds the keyboard of Windows, WPF gets nothing of the pad: it comes this way.</summary>
        private void OnPadWithoutKeyboard(ControllerInput button, bool pressed)
        {
            if (IsActive && !closing && !closed)
            {
                HandlePad(button, pressed);
            }
        }

        private void HandlePad(ControllerInput button, bool pressed)
        {
            if (button == GameControllerGesture.ConfirmationBinding)
            {
                if (pressed != clicking)
                {
                    Press(pressed);
                }

                return;
            }

            // View and Menu together go back to the open game: alone they act when let go.
            if (button == ControllerInput.Back || button == ControllerInput.Start)
            {
                OnViewOrMenu(button, pressed);
                return;
            }

            if (!pressed)
            {
                return;
            }

            if (button == GameControllerGesture.CancellationBinding)
            {
                GoBackOrClose();
                return;
            }

            switch (button)
            {
                case ControllerInput.X:
                    Write();
                    break;
                case ControllerInput.Y:
                    AskAddress();
                    break;
                case ControllerInput.LeftShoulder:
                    if (isReady && browser.CanGoBack)
                    {
                        browser.GoBack();
                    }

                    break;
                case ControllerInput.RightShoulder:
                    if (isReady && browser.CanGoForward)
                    {
                        browser.GoForward();
                    }

                    break;
                case ControllerInput.TriggerLeft:
                    Zoom(-0.5);
                    break;
                case ControllerInput.TriggerRight:
                    Zoom(0.5);
                    break;
            }
        }

        private bool viewDown;
        private bool menuDown;
        private bool bothPressed;

        private void OnViewOrMenu(ControllerInput button, bool pressed)
        {
            var isView = button == ControllerInput.Back;
            if (pressed)
            {
                if (isView)
                {
                    viewDown = true;
                }
                else
                {
                    menuDown = true;
                }

                bothPressed |= viewDown && menuDown;
                return;
            }

            var wasDown = isView ? viewDown : menuDown;
            if (isView)
            {
                viewDown = false;
            }
            else
            {
                menuDown = false;
            }

            if (wasDown && !bothPressed)
            {
                if (isView)
                {
                    Close();
                }
                else
                {
                    SendEnter();
                }
            }

            if (!viewDown && !menuDown)
            {
                bothPressed = false;
            }
        }

        internal void GoBackOrClose()
        {
            if (isReady && browser.CanGoBack)
            {
                browser.GoBack();
            }
            else
            {
                Close();
            }
        }

        private void Zoom(double step)
        {
            zoom = Math.Max(-3, Math.Min(6, zoom + step));
            ApplyZoom();
        }

        private void ApplyZoom()
        {
            if (isReady)
            {
                browser.ZoomFactor = Math.Pow(1.2, zoom);
            }
        }

        /// <summary>Writes in the field of the page that has the focus, with the keyboard of the mode for the couch.</summary>
        internal void Write()
        {
            var input = AskText("LOCAtrioBrowserWriteTitle");
            if (input.Result && !input.SelectedString.IsNullOrEmpty())
            {
                Type(input.SelectedString);
            }
        }

        private StringSelectionDialogResult AskText(string title)
        {
            // The keys of the keyboard on screen are reached with the arrows the pad sends outside of the page.
            var controllers = FullscreenApplication.Current?.GameController;
            if (controllers != null)
            {
                controllers.SimulateNavigationKeys = keysWereSimulated;
            }

            try
            {
                return new TextInputWindow().ShowInput(this, ResourceProvider.GetString(title), string.Empty, string.Empty);
            }
            finally
            {
                if (controllers != null && !closed)
                {
                    controllers.SimulateNavigationKeys = false;
                }
            }
        }

        /// <summary>Types text in the page into the focused field.</summary>
        internal void Type(string text)
        {
            if (GetCore() == null || string.IsNullOrEmpty(text))
            {
                return;
            }

            browser.Focus();

            // One character after another, as a keyboard would: the boxes of a code of one digit each jump to the
            // next by themselves, and a text put at once would stay in the first one.
            var characters = StringInfo.GetTextElementEnumerator(text);
            while (characters.MoveNext())
            {
                SendCdp("Input.dispatchKeyEvent", new { type = "char", text = characters.GetTextElement() });
            }
        }

        internal void SendEnter()
        {
            if (GetCore() == null)
            {
                return;
            }

            browser.Focus();
            SendCdp("Input.dispatchKeyEvent", new
            {
                type = "rawKeyDown",
                windowsVirtualKeyCode = 0x0D,
                nativeVirtualKeyCode = 0x1C,
                key = "Enter",
                code = "Enter"
            });
            SendCdp("Input.dispatchKeyEvent", new
            {
                type = "char",
                text = "\r",
                windowsVirtualKeyCode = 0x0D,
                nativeVirtualKeyCode = 0x1C,
                key = "Enter",
                code = "Enter"
            });
            SendCdp("Input.dispatchKeyEvent", new
            {
                type = "keyUp",
                windowsVirtualKeyCode = 0x0D,
                nativeVirtualKeyCode = 0x1C,
                key = "Enter",
                code = "Enter"
            });
        }

        private void AskAddress()
        {
            var input = AskText("LOCAtrioBrowserGoTitle");
            if (input.Result)
            {
                Go(input.SelectedString);
            }
        }

        internal void Go(string typed)
        {
            var target = CouchBrowser.GetTarget(typed);
            if (target != null)
            {
                logger.Debug("Couch browser goes to a new address.");
                NavigateCore(target);
            }
        }

        internal Task<string> RunScriptAsync(string script)
        {
            var core = GetCore();
            if (core == null)
            {
                return Task.FromResult<string>(null);
            }

            return core.ExecuteScriptAsync(script);
        }
    }
}
