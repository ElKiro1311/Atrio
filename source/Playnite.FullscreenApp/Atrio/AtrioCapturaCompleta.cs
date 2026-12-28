#if ATRIO_BANCO
using Playnite.Atrio;
using Playnite.FullscreenApp.ViewModels;
using Playnite.Input;
using Playnite.SDK;
using Playnite.SDK.Events;
using SDL2;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Playnite.FullscreenApp.Atrio
{
    /// <summary>
    /// Development harness of this mode. With the ATRIO_CAPTURA variable set the app follows a script
    /// (guion.txt in that folder) and renders its own windows to PNG files, nothing else is captured.
    /// </summary>
    public static class AtrioCapturaCompleta
    {
        private static string Folder => AtrioInfo.GetTestSetting("ATRIO_CAPTURA");

        public static bool HasScript => File.Exists(Path.Combine(Folder, "guion.txt"));

        private static void Log(string message)
        {
            File.AppendAllText(Path.Combine(Folder, "guion.log"), $"{DateTime.Now:HH:mm:ss} {message}{Environment.NewLine}");
        }

        public static async Task Run(FullscreenAppViewModel model)
        {
            foreach (var rawLine in File.ReadAllLines(Path.Combine(Folder, "guion.txt")))
            {
                var line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith("#"))
                {
                    continue;
                }

                Log("> " + line);
                var parts = line.Split(new char[] { ' ' }, 2);
                var argument = parts.Length > 1 ? parts[1].Trim() : string.Empty;
                if (parts[0] == "apagar")
                {
                    // Ends the process: the hidden desktop of a test would otherwise keep it until its time is up.
                    Log("fin");
                    System.Diagnostics.Process.GetCurrentProcess().Kill();
                }

                if (parts[0] == "salir")
                {
                    break;
                }

                try
                {
                    await Execute(model, parts[0], argument);
                }
                catch (Exception e)
                {
                    Log("ERROR " + e);
                }

                await Task.Delay(120);
            }

            Log("fin");
        }

        private static async Task Execute(FullscreenAppViewModel model, string order, string argument)
        {
            switch (order)
            {
                case "espera":
                    await Task.Delay(int.Parse(argument));
                    break;
                case "captura":
                    Capture(model, argument);
                    break;
                case "tecla":
                    foreach (var key in argument.Split(' '))
                    {
                        SendKey((Key)Enum.Parse(typeof(Key), key));
                        await Task.Delay(260);
                    }

                    Log("foco: " + DescribeFocus());
                    break;
                case "juego":
                    var game = model.GamesView.Items.FirstOrDefault(a => a.Name.StartsWith(argument, StringComparison.OrdinalIgnoreCase));
                    Log(game == null ? "no encontrado" : "juego: " + game.Name);
                    if (game != null)
                    {
                        model.SelectedGame = game;
                    }

                    break;
                case "preset":
                    var preset = model.Database.FilterPresets.FirstOrDefault(a => a.Name.Equals(argument, StringComparison.OrdinalIgnoreCase));
                    Log(preset == null ? "filtro no encontrado" : "filtro: " + preset.Name);
                    model.ActiveFilterPreset = preset;
                    break;
                case "ficha":
                    model.ToggleGameDetailsCommand.Execute(null);
                    break;
                case "filtros":
                    model.ToggleFiltersCommand.Execute(null);
                    break;
                case "menu":
                    Later(() => model.OpenMainMenuCommand.Execute(null));
                    break;
                case "opciones":
                    Later(() => model.OpenGameMenuCommand.Execute());
                    break;
                case "notificaciones":
                    Later(() => model.OpenNotificationsMenuCommand.Execute(null));
                    break;
                case "buscar":
                    Later(() => model.OpenSearchCommand.Execute(null));
                    break;
                case "aviso":
                    Later(() => model.Dialogs.ShowMessage(argument, "Atrio", MessageBoxButton.YesNo));
                    break;
                case "error":
                    Later(() => model.Dialogs.ShowErrorMessage(argument, "Atrio"));
                    break;
                case "progreso":
                    Later(() => model.Dialogs.ActivateGlobalProgress(a =>
                    {
                        a.Text = argument;
                        a.IsIndeterminate = false;
                        a.ProgressMaxValue = 100;
                        a.CurrentProgressValue = 40;
                        System.Threading.Thread.Sleep(4000);
                    }, new GlobalProgressOptions(argument, true) { IsIndeterminate = false }));
                    break;
                case "lanzando":
                    model.GameListFocused = false;
                    model.GameStatusView = new GameStatusViewModel(model.SelectedGame) { GameStatusText = argument };
                    model.GameStatusVisible = true;
                    break;
                case "sinlanzar":
                    model.GameStatusVisible = false;
                    model.GameStatusView = null;
                    model.GameListFocused = true;
                    break;
                case "cerrar":
                    var child = Application.Current.Windows.OfType<Window>().Where(a => a != model.Window.Window && a.IsVisible).LastOrDefault();
                    Log("cierro: " + child);
                    child?.Close();
                    break;
                case "ventanas":
                    Log(string.Join(", ", Application.Current.Windows.OfType<Window>().Select(a => $"{a.GetType().Name} {a.IsVisible} {a.ActualWidth}x{a.ActualHeight}")));
                    break;
                case "estado":
                    Log($"juego: {model.SelectedGame?.Name}, instalado: {model.SelectedGame?.IsInstalled}, instalando: {model.SelectedGame?.IsInstalling}, accion: {model.SelectedGameDetails?.ContextActionDescription}, carpeta: {model.SelectedGame?.Game.InstallDirectory}, filtro: {model.ActiveFilterPreset?.Name}, juegos: {model.GamesView.CollectionView.Count}, inicio: {model.HomeActive}, colecciones: {model.CollectionsTabActive}, mando: {model.ControllerTabActive}, foco: {DescribeFocus()}");
                    break;
                case "fuentes":
                    Log(string.Join(" | ", Application.Current.Resources.MergedDictionaries.Select(a => a.Source?.OriginalString).Take(14)));
                    break;
                case "boton":
                    PressButton(argument);
                    break;
                case "ajuste":
                    var parts = argument.Split(' ');
                    var property = typeof(FullscreenSettings).GetProperty(parts[0]);
                    property.SetValue(model.AppSettings.Fullscreen, property.PropertyType.IsEnum ?
                        Enum.Parse(property.PropertyType, parts[1]) :
                        Convert.ChangeType(parts[1], property.PropertyType));
                    Log($"{parts[0]} = {property.GetValue(model.AppSettings.Fullscreen)}");
                    break;
                case "notificacion":
                    model.App.Notifications.Add(new NotificationMessage(Guid.NewGuid().ToString(), argument, NotificationType.Info));
                    break;
                case "seccion":
                    Later(() => PressButton(argument));
                    break;
                case "juegosteam":
                    var steamGame = model.GamesView.Items.FirstOrDefault(a => !a.IsInstalled && a.Game.PluginId == SteamContent.SteamPluginId && a.Copies.Count == 1);
                    Log("juego de Steam sin instalar: " + steamGame?.Name + " " + steamGame?.Game.GameId);
                    model.SelectedGame = steamGame;
                    break;
                case "leerventana":
                    Log(StoreWindows.Describe(argument));
                    break;
                case "juegotienda":
                    var partes = argument.Split(' ');
                    var tiendaGame = model.Database.Games.FirstOrDefault(a => a.PluginId.ToString().StartsWith(partes[0], StringComparison.OrdinalIgnoreCase) && a.GameId == partes[1]);
                    Log("juego: " + tiendaGame?.Name + " " + tiendaGame?.GameId + " instalado=" + tiendaGame?.IsInstalled);
                    tiendaGame.IsInstalled = false;
                    model.Database.Games.Update(tiendaGame);
                    var entrada = model.GamesView.Items.FirstOrDefault(a => a.Id == tiendaGame.Id || a.Copies.Any(b => b.Game.Id == tiendaGame.Id));
                    model.SelectedGame = entrada;
                    juegoDirecto = tiendaGame;
                    break;
                case "instalarjuego":
                    Later(() => model.InstallGame(juegoDirecto));
                    break;
                case "esperainstalado":
                    await EsperaInstalado(model, int.Parse(argument));
                    break;
                case "instalar":
                    Later(() => model.InstallGame(model.SelectedGame.Game));
                    break;
                case "desinstalarjuego":
                    // The Uninstall of the menu of the game: its question is modal, so it goes later.
                    var leaving = juegoDirecto ?? model.SelectedGame?.Game;
                    Log($"desinstalar: {leaving?.Name} instalado={leaving?.IsInstalled}");
                    Later(() => model.GamesEditor.UnInstallGame(leaving));
                    break;
                case "esperadesinstalado":
                    var gone2 = juegoDirecto ?? model.SelectedGame?.Game;
                    var leaveWatch = System.Diagnostics.Stopwatch.StartNew();
                    while (gone2 != null && model.Database.Games.Get(gone2.Id)?.IsInstalled == true && leaveWatch.Elapsed.TotalSeconds < int.Parse(argument))
                    {
                        await Task.Delay(500);
                    }

                    var after = gone2 == null ? null : model.Database.Games.Get(gone2.Id);
                    Log($"desinstalado: instalado={after?.IsInstalled} desinstalando={after?.IsUninstalling} carpeta={after?.InstallDirectory} tras {leaveWatch.Elapsed.TotalSeconds:0} s");
                    break;
                case "navegador":
                    Later(() => Windows.CouchBrowserWindow.Open(argument));
                    break;
                case "navegadordoble":
                    // navegadordoble <first>|<second>: the second address comes while the window is still starting.
                    var twice = argument.Split('|');
                    Later(() => Windows.CouchBrowserWindow.Open(twice[0]));
                    Later(() =>
                    {
                        Log($"segunda direccion con la ventana lista={Windows.CouchBrowserWindow.Current?.IsReady}");
                        Windows.CouchBrowserWindow.Open(twice[1]);
                    });
                    break;
                case "matarnavegador":
                    // Kills the browser process of the couch of this test, by its PID, as a crash of it would.
                    var victim = Windows.CouchBrowserWindow.Current?.BrowserProcessId ?? 0;
                    if (victim != 0)
                    {
                        System.Diagnostics.Process.GetProcessById((int)victim).Kill();
                    }

                    Log($"muerto el proceso del navegador {victim}");
                    break;
                case "sinnavegador":
                    // sinnavegador <si|no>: as if the computer lacked the browser of Windows.
                    Windows.CouchBrowserWindow.WindowsAvailability = argument == "si" ? (Func<bool>)(() => false) : null;
                    break;
                case "sincroeterna":
                    // From now on, passing the sessions on closing never ends.
                    Windows.CouchBrowserWindow.CloseSyncOverride = _ => new TaskCompletionSource<bool>().Task;
                    break;
                case "cierranavegador":
                    // Closes the browser and says how long the window stayed.
                    var closing = System.Diagnostics.Stopwatch.StartNew();
                    Windows.CouchBrowserWindow.Current?.Close();
                    while (Windows.CouchBrowserWindow.Current != null && closing.Elapsed.TotalSeconds < 45)
                    {
                        await Task.Delay(100);
                    }

                    Log($"cerrado={Windows.CouchBrowserWindow.Current == null} tras {closing.Elapsed.TotalSeconds:0.0} s");
                    break;
                case "sesiones":
                    // The cookies of the test server in the file of Atrio, and which pictures of sessions there are.
                    var saved = await Playnite.WebView.DurableSessions.File.ReadAsync();
                    var edgePicture = Path.Combine(PlaynitePaths.ConfigRootPath, "browser", "edge", "atrio-sesiones.txt");
                    var storesPicture = Path.Combine(PlaynitePaths.StoreBrowserPath, "atrio-sesiones.txt");
                    Log($"sesiones archivo: {(saved == null ? "?" : string.Join(" ", saved.Where(a => a.Domain == "127.0.0.1").Select(a => a.Name + "=" + a.Value)))} " +
                        $"foto edge={File.Exists(edgePicture)} foto tiendas={File.Exists(storesPicture)}");
                    break;
                case "descargas":
                    var downloadsFolder = AtrioInfo.GetTestSetting("ATRIO_WV2_DOWNLOADS");
                    var files = Directory.Exists(downloadsFolder) ? Directory.GetFiles(downloadsFolder) : new string[0];
                    Log($"descargas: {files.Length} {string.Join(" ", files.Select(a => Path.GetFileName(a) + " (" + new FileInfo(a).Length + ")"))}");
                    break;
                case "teclado":
                    // What the keyboard on screen holds, and where its focus is.
                    var keyboard = Application.Current.Windows.OfType<Windows.TextInputWindow>().FirstOrDefault(a => a.IsVisible);
                    Log(keyboard == null ? "teclado: cerrado" :
                        $"teclado: '{(keyboard.FindName("TextInputText") as System.Windows.Controls.TextBox)?.Text}' foco={(Keyboard.FocusedElement as FrameworkElement)?.Name}/{(Keyboard.FocusedElement as System.Windows.Controls.ContentControl)?.Content}");
                    break;
                case "esperanavegador":
                    var waitingPage = System.Diagnostics.Stopwatch.StartNew();
                    while ((Windows.CouchBrowserWindow.Current == null || Windows.CouchBrowserWindow.Current.IsLoading ||
                            !Windows.CouchBrowserWindow.Current.IsReady) && waitingPage.Elapsed.TotalSeconds < int.Parse(argument))
                    {
                        await Task.Delay(200);
                    }

                    await Task.Delay(600);
                    Log($"pagina: '{Windows.CouchBrowserWindow.Current?.CurrentTitle}' {Windows.CouchBrowserWindow.Current?.CurrentAddress} tras {waitingPage.Elapsed.TotalSeconds:0.0} s");
                    break;
                case "puntero":
                    var pointerMove = argument.Split('|');
                    Windows.CouchBrowserWindow.Current?.MoveBy(new Vector(
                        double.Parse(pointerMove[0], System.Globalization.CultureInfo.InvariantCulture),
                        double.Parse(pointerMove[1], System.Globalization.CultureInfo.InvariantCulture)));
                    Log($"puntero: {Windows.CouchBrowserWindow.Current?.PointerPosition}");
                    break;
                case "clicnavegador":
                    Windows.CouchBrowserWindow.Current?.Press(true);
                    await Task.Delay(80);
                    Windows.CouchBrowserWindow.Current?.Press(false);
                    break;
                case "ruedanavegador":
                    Windows.CouchBrowserWindow.Current?.ScrollBy(new Vector(0, double.Parse(argument, System.Globalization.CultureInfo.InvariantCulture)));
                    break;
                case "escribedegolpe":
                    // The text put at once, as the couch did before: only to compare.
                    await Windows.CouchBrowserWindow.Current.Browser.CoreWebView2.CallDevToolsProtocolMethodAsync(
                        "Input.insertText", Newtonsoft.Json.JsonConvert.SerializeObject(new { text = argument }));
                    break;
                case "escribenavegador":
                    Windows.CouchBrowserWindow.Current?.Type(argument);
                    break;
                case "intronavegador":
                    Windows.CouchBrowserWindow.Current?.SendEnter();
                    break;
                case "irnavegador":
                    Windows.CouchBrowserWindow.Current?.Go(argument);
                    break;
                case "atrasnavegador":
                    Windows.CouchBrowserWindow.Current?.GoBackOrClose();
                    break;
                case "jsnavegador":
                    var currentBrowser = Windows.CouchBrowserWindow.Current;
                    if (currentBrowser != null)
                    {
                        var response = await currentBrowser.RunScriptAsync(argument);
                        Log($"js: {response}");
                    }

                    break;
                case "cerrarnavegador":
                    Windows.CouchBrowserWindow.Current?.Close();
                    break;
                case "infonavegador":
                    var open = Windows.CouchBrowserWindow.Current;
                    Log($"navegador: abierto={open != null} activo={open?.IsActive} zoom={(open != null && open.IsReady ? open.Browser.ZoomFactor : 0):0.000} " +
                        $"fuente={(InputManager.Current.PrimaryKeyboardDevice?.ActiveSource == null ? "ninguna" : "wpf")} " +
                        $"foco={Keyboard.FocusedElement?.GetType().Name} puntero={open?.PointerPosition} {DescribeKeyboard()} " +
                        $"atras={(open != null && open.IsReady ? open.Browser.CanGoBack : false)} direccion={open?.CurrentAddress} " +
                        $"ventanas={string.Join(",", Application.Current.Windows.OfType<Window>().Where(a => a.IsVisible).Select(a => a.GetType().Name))}");
                    break;
                case "foco":
                    // A hidden desktop never gives a window the keyboard by itself: this does what a click on it does.
                    var top = WindowOnTop();
                    top.Activate();
                    SetFocus(new System.Windows.Interop.WindowInteropHelper(top).Handle);
                    await Task.Delay(300);
                    Log($"foco: {DescribeKeyboard()}");
                    break;
                case "mando":
                    await ConnectVirtualPad();
                    break;
                case "pulsa":
                    // pulsa <button>: down and up in the virtual pad, read by the loop of the controllers like a real one.
                    await PressVirtualPad(150, (ControllerInput)Enum.Parse(typeof(ControllerInput), argument));
                    break;
                case "manten":
                    // manten <button> <button> <milliseconds>: two buttons of the virtual pad held together.
                    var held = argument.Split(' ');
                    await PressVirtualPad(int.Parse(held[2]),
                        (ControllerInput)Enum.Parse(typeof(ControllerInput), held[0]), (ControllerInput)Enum.Parse(typeof(ControllerInput), held[1]));
                    break;
                case "fuera":
                    GoBehind();
                    await Task.Delay(400);
                    break;
                case "dentro":
                    // What Windows tells Atrio when one of its windows is in front again. Which of them has the
                    // activation stays as the program left it.
                    FullscreenApplication.Current.IsActive = true;
                    await Task.Delay(400);
                    break;
                case "mantenfuera":
                    // mantenfuera <button> <button>: held until the game comes to the front, and let go there.
                    var both = argument.Split(' ').Select(a => (ControllerInput)Enum.Parse(typeof(ControllerInput), a)).ToArray();
                    foreach (var button in both)
                    {
                        SetVirtualButton(VirtualPad, button, true);
                    }

                    await Task.Delay(1500);
                    GoBehind();
                    await Task.Delay(300);
                    foreach (var button in both)
                    {
                        SetVirtualButton(VirtualPad, button, false);
                    }

                    await Task.Delay(400);
                    break;
                case "delante":
                    // Who is in front: the mode for the couch, or whatever it went back to.
                    var view = model.Window.Window;
                    Log($"delante: atrio activo={FullscreenApplication.Current.IsActive} principal={view.WindowState}/{view.IsActive} " +
                        $"navegador activo={Windows.CouchBrowserWindow.Current?.IsActive} juego abierto={model.GameStatusVisible}");
                    break;
                case "palanca":
                    // palanca <izq|der> <x> <y> <milliseconds>: holds a stick of the virtual pad and lets it go.
                    await HoldVirtualStick(argument.Split(' '));
                    break;
                case "juegofalso":
                    // juegofalso <name>|<folder>: an installed game of the test data whose folder holds a fake program.
                    var fakeParts = argument.Split('|');
                    // Played just now, so it's the first of the start.
                    model.Database.Games.Add(new Playnite.SDK.Models.Game(fakeParts[0]) { IsInstalled = true, InstallDirectory = fakeParts[1], LastActivity = DateTime.Now, Playtime = 600 });
                    break;
                case "quitarjuego":
                    var gone = model.Database.Games.FirstOrDefault(a => a.Name == argument);
                    if (gone != null)
                    {
                        model.Database.Games.Remove(gone);
                    }

                    break;
                case "lanza":
                    // lanza <exe>|<arguments>: a program opened outside Atrio, as the person or their store would.
                    var launchParts = argument.Split('|');
                    var launched = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(launchParts[0], launchParts.Length > 1 ? launchParts[1] : string.Empty) { UseShellExecute = false });
                    Log($"lanzado: pid {launched.Id}");
                    break;
                case "esperaabierto":
                    // esperaabierto <name>|<si|no>|<seconds>
                    var waitParts = argument.Split('|');
                    var waited = model.Database.Games.FirstOrDefault(a => a.Name == waitParts[0]);
                    var openWatch = System.Diagnostics.Stopwatch.StartNew();
                    while (waited != null && Playnite.Atrio.OpenGames.IsOpen(waited.Id) != (waitParts[1] == "si") && openWatch.Elapsed.TotalSeconds < double.Parse(waitParts[2]))
                    {
                        await Task.Delay(100);
                    }

                    await Task.Delay(300);
                    Log($"abierto '{waitParts[0]}' = {(waited == null ? "sin juego" : Playnite.Atrio.OpenGames.IsOpen(waited.Id).ToString())} tras {openWatch.Elapsed.TotalSeconds:0.0} s");
                    break;
                case "estadoabierto":
                    // What the Guide button shows while a game is open, without bringing any window to the front.
                    var openOne = model.Database.Games.FirstOrDefault(a => a.Name == argument);
                    if (openOne != null)
                    {
                        model.ShowOpenGameStatus(openOne.Id);
                    }

                    Log($"estado: visible={model.GameStatusVisible} texto='{model.GameStatusView?.GameStatusText}' volver={model.GameStatusView?.CanReturn} pista='{model.GameStatusView?.ReturnHint}'");
                    break;
                case "botonluego":
                    // A button whose action opens a modal question: pressed later so the script goes on.
                    Later(() => PressButton(argument));
                    break;
                case "quitarinstalado":
                    var installed = model.Database.Games.Get(model.SelectedGame.Game.Id);
                    installed.IsInstalled = false;
                    installed.IsInstalling = false;
                    installed.InstallDirectory = null;
                    model.Database.Games.Update(installed);
                    break;
                case "busca":
                    model.AppSettings.Fullscreen.FilterSettings.Name = argument;
                    break;
                case "tiendas":
                    var group = model.GamesView.Unifier.GetGroup(model.SelectedGame.Game.Id);
                    Log("copias: " + group?.Copies.Count);
                    var choose = typeof(FullscreenAppViewModel).GetMethod("ChooseGameCopy", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    Later(() => choose.Invoke(model, new object[] { group }));
                    break;
                case "actualizacion":
                    Later(() => model.OpenUpdatesCommand.Execute(null));
                    break;
                case "clientes":
                    Later(() => new MainMenuViewModel(new Windows.MainMenuWindowFactory(), model).OpenClientsCommand.Execute(null));
                    break;
                default:
                    Log("orden desconocida");
                    break;
            }
        }

        /// <summary>
        /// The game in front. A hidden desktop has no window in front, so another one takes the activation from
        /// those of Atrio, and Atrio is told it isn't the active program.
        /// </summary>
        private static void GoBehind()
        {
            var elsewhere = new Window { Width = 200, Height = 100, Left = 0, Top = 0, ShowInTaskbar = false, Title = "elsewhere" };
            elsewhere.Show();
            elsewhere.Activate();
            FullscreenApplication.Current.IsActive = false;
        }

        private static int virtualPadInstance = -1;

        private static GameControllerManager.LoadedGameController VirtualPad =>
            FullscreenApplication.Current?.GameController?.Controllers.ToList().FirstOrDefault(a => a.InstanceId == virtualPadInstance);

        /// <summary>A virtual pad of SDL. The pads of the computer are turned off first: a test never reads them.</summary>
        private static async Task ConnectVirtualPad()
        {
            var device = SDL.SDL_JoystickAttachVirtual((int)SDL.SDL_JoystickType.SDL_JOYSTICK_TYPE_GAMECONTROLLER, 6, 15, 0);
            if (device < 0)
            {
                Log("mando: " + SDL.SDL_GetError());
                return;
            }

            virtualPadInstance = SDL.SDL_JoystickGetDeviceInstanceID(device);
            var waiting = System.Diagnostics.Stopwatch.StartNew();
            while (VirtualPad == null && waiting.Elapsed.TotalSeconds < 5)
            {
                await Task.Delay(100);
            }

            foreach (var controller in FullscreenApplication.Current.GameController.Controllers.ToList())
            {
                controller.Enabled = controller.InstanceId == virtualPadInstance;
            }

            Log($"mando virtual: {VirtualPad?.Name}, activos: {FullscreenApplication.Current.GameController.Controllers.Count(a => a.Enabled)}");
        }

        private static async Task PressVirtualPad(int milliseconds, params ControllerInput[] buttons)
        {
            var pad = VirtualPad;
            if (pad == null)
            {
                Log("sin mando virtual");
                return;
            }

            foreach (var button in buttons)
            {
                SetVirtualButton(pad, button, true);
            }

            await Task.Delay(milliseconds);
            foreach (var button in buttons)
            {
                SetVirtualButton(pad, button, false);
            }

            await Task.Delay(400);
        }

        private static void SetVirtualButton(GameControllerManager.LoadedGameController pad, ControllerInput button, bool pressed)
        {
            if (button == ControllerInput.TriggerLeft || button == ControllerInput.TriggerRight)
            {
                var axis = button == ControllerInput.TriggerLeft ? 4 : 5;
                SDL.SDL_JoystickSetVirtualAxis(pad.Joystic, axis, pressed ? short.MaxValue : short.MinValue);
                return;
            }

            var names = new[]
            {
                ControllerInput.A, ControllerInput.B, ControllerInput.X, ControllerInput.Y, ControllerInput.Back,
                ControllerInput.Guide, ControllerInput.Start, ControllerInput.LeftStick, ControllerInput.RightStick,
                ControllerInput.LeftShoulder, ControllerInput.RightShoulder, ControllerInput.DPadUp,
                ControllerInput.DPadDown, ControllerInput.DPadLeft, ControllerInput.DPadRight
            };
            SDL.SDL_JoystickSetVirtualButton(pad.Joystic, Array.IndexOf(names, button), pressed ? (byte)1 : (byte)0);
        }

        private static async Task HoldVirtualStick(string[] parts)
        {
            var pad = VirtualPad;
            if (pad == null)
            {
                Log("sin mando virtual");
                return;
            }

            var first = parts[0] == "der" ? 2 : 0;
            SDL.SDL_JoystickSetVirtualAxis(pad.Joystic, first, short.Parse(parts[1]));
            SDL.SDL_JoystickSetVirtualAxis(pad.Joystic, first + 1, short.Parse(parts[2]));
            await Task.Delay(int.Parse(parts[3]));
            SDL.SDL_JoystickSetVirtualAxis(pad.Joystic, first, 0);
            SDL.SDL_JoystickSetVirtualAxis(pad.Joystic, first + 1, 0);
            await Task.Delay(400);
            Log($"puntero: {Windows.CouchBrowserWindow.Current?.PointerPosition}");
        }

        // The menus are modal: they need the script to go on while they stay open.
        private static Playnite.SDK.Models.Game juegoDirecto;

        private static async Task EsperaInstalado(FullscreenAppViewModel model, int seconds)
        {
            var end = DateTime.Now.AddSeconds(seconds);
            var last = string.Empty;
            while (DateTime.Now < end)
            {
                await Task.Delay(1000);
                var game = model.Database.Games.Get(juegoDirecto.Id);
                var text = $"instalado={game.IsInstalled} instalando={game.IsInstalling} avance={DirectInstallProgress.Get(game.Id)} aviso={DirectInstallProgress.GetNotice(game.Id)} carpeta={game.InstallDirectory} accion={model.SelectedGameDetails?.ContextActionDescription}";
                if (text != last)
                {
                    Log(text);
                    last = text;
                }

                if (game.IsInstalled || !game.IsInstalling)
                {
                    return;
                }
            }

            Log("fin de la espera");
        }

        private static void Later(Action action)
        {
            Application.Current.Dispatcher.BeginInvoke(action, DispatcherPriority.Background);
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr SetFocus(IntPtr window);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetFocus();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetActiveWindow();

        private static string DescribeKeyboard()
        {
            var top = WindowOnTop();
            var handle = top == null ? IntPtr.Zero : new System.Windows.Interop.WindowInteropHelper(top).Handle;
            var focus = GetFocus();
            var active = GetActiveWindow();
            var holds = focus == IntPtr.Zero ? "nadie" : focus == handle ? "la ventana" : "otra ventana";
            var activeIs = active == IntPtr.Zero ? "nadie" : active == handle ? "la ventana" : "otra ventana";
            return $"wpf={(InputManager.Current.PrimaryKeyboardDevice?.ActiveSource == null ? "sin teclado" : "con teclado")} win32={holds} activa={activeIs}";
        }

        private static string DescribeFocus()
        {
            var focused = Keyboard.FocusedElement as FrameworkElement;
            var window = WindowOnTop();
            var logical = window == null ? null : FocusManager.GetFocusedElement(window) as FrameworkElement;
            return $"teclado={focused?.GetType().Name}:{focused?.Name}/{(focused?.DataContext as GamesCollectionViewEntry)?.Name} " +
                   $"logico={logical?.GetType().Name}:{logical?.Name}/{(logical?.DataContext as GamesCollectionViewEntry)?.Name}";
        }

        private static Window WindowOnTop()
        {
            return Application.Current.Windows.OfType<Window>().Where(a => a.IsVisible).LastOrDefault();
        }

        private static void SendKey(Key key)
        {
            var window = WindowOnTop();
            var target = (Keyboard.FocusedElement ?? FocusManager.GetFocusedElement(window) ?? window) as UIElement ?? window;
            var source = PresentationSource.FromVisual(window);
            var down = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            target.RaiseEvent(down);
            var pressed = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent };
            if (!down.Handled)
            {
                target.RaiseEvent(pressed);
            }

            // WPF moves the focus after going through the input manager, which this skips.
            if (!down.Handled && !pressed.Handled)
            {
                var direction = key == Key.Up ? FocusNavigationDirection.Up : key == Key.Down ? FocusNavigationDirection.Down :
                                key == Key.Left ? FocusNavigationDirection.Left : key == Key.Right ? FocusNavigationDirection.Right : (FocusNavigationDirection?)null;
                if (direction != null)
                {
                    target.MoveFocus(new TraversalRequest(direction.Value));
                }
            }

            target.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyUpEvent });
        }

        private static void PressButton(string name)
        {
            var window = WindowOnTop();
            foreach (var button in FindChildren<System.Windows.Controls.Primitives.ButtonBase>(window))
            {
                if (button.Name == name || (button.Content as string) == name)
                {
                    Log("pulso: " + button.Name);
                    if (button.Command != null)
                    {
                        button.Command.Execute(button.CommandParameter);
                    }
                    else if (button is System.Windows.Controls.Button plain)
                    {
                        // Buttons with a click handler instead of a command, like the ones of the questions.
                        (new System.Windows.Automation.Peers.ButtonAutomationPeer(plain).GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)
                            as System.Windows.Automation.Provider.IInvokeProvider)?.Invoke();
                    }

                    return;
                }
            }

            Log("sin boton: " + name);
        }

        private static IEnumerable<T> FindChildren<T>(DependencyObject parent) where T : DependencyObject
        {
            for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
            {
                var child = VisualTreeHelper.GetChild(parent, index);
                if (child is T match)
                {
                    yield return match;
                }

                foreach (var nested in FindChildren<T>(child))
                {
                    yield return nested;
                }
            }
        }

        /// <summary>All the windows of the app, one over the other, the way they are on the screen.</summary>
        private static void Capture(FullscreenAppViewModel model, string name)
        {
            var main = model.Window.Window;
            var width = (int)main.ActualWidth;
            var height = (int)main.ActualHeight;
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                foreach (var window in new[] { main }.Concat(Application.Current.Windows.OfType<Window>().Where(a => a != main && a.IsVisible)))
                {
                    var picture = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                    picture.Render(window);
                    // Every window of this mode covers the whole view.
                    context.DrawImage(picture, new Rect(0, 0, picture.PixelWidth, picture.PixelHeight));
                }
            }

            var result = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            result.Render(visual);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(result));
            using (var stream = File.Create(Path.Combine(Folder, name + ".png")))
            {
                encoder.Save(stream);
            }
        }
    }
}
#endif
