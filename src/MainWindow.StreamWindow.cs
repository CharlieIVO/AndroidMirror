using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using AndroidMirror.Services;

namespace AndroidMirror;

// Ventana de transmisión: abrir/cerrar, posición recordada, paneles, estado del teléfono y botones
public partial class MainWindow
{
    private StreamWindow? _streamWindow;
    private bool _hiddenForStream;   // la configuración se ocultó al iniciar la transmisión
    private bool _screenOff;
    private int _volumeBeforeMute = -1;
    private PhoneStatus? _lastStatus;
    private readonly DispatcherTimer _statusTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool _statusBusy;

    private double PhoneRatio =>
        _displayInfo is { CurrentWidth: > 0 } info ? (double)info.CurrentHeight / info.CurrentWidth : 2.2;

    private SavedPlacement? StreamPlacementFor(bool desktop) => desktop ? _settings.DesktopPlacement : _settings.StreamPlacement;

    private void OpenStreamWindow(string model, double ratio)
    {
        CloseStreamWindow(reshowSettings: false);

        var desktop = _sessionDesktop;
        var win = new StreamWindow { Topmost = OnTopCheck.IsChecked == true };
        win.SetDevice(model);
        win.SetInputMode(_inputMode);
        win.SetPanels(_settings.LeftPanelOpen, _settings.RightPanelOpen, _settings.BottomPanelOpen);
        win.SetBorderless(_settings.StreamBorderless, announce: false);
        // (v1.8.2) Modo inmersivo para transmisión principal
        win.SetImmersive(true, announce: false);   // (v1.9.1) la transmisión siempre abre en inmersivo
        // (v1.8.2) Brillo por software
        win.SetBrightness(_settings.Brightness);
        win.BrightnessChanged += value =>
        {
            _settings.Brightness = value;
            _settings.Save();
            // Sincronizar a todas las ventanas de apps abiertas
            foreach (var app in _appSessions) app.Window.SetBrightness(value);
        };
        win.BorderlessChanged += on =>
        {
            _settings.StreamBorderless = on;
            _settings.Save();
            _ = RepositionOverlaysAsync();
        };
        win.CommandRequested += cmd => _ = Safe(() => HandleStreamCommandAsync(cmd));
        win.FilesDropped += files => _ = Safe(() => HandleDroppedFilesAsync(files));
        win.VolumeRequested += v => _ = Safe(() => SetVolumeAsync(v));
        win.PanelsChanged += (l, r, b) =>
        {
            _settings.LeftPanelOpen = l;
            _settings.RightPanelOpen = r;
            _settings.BottomPanelOpen = b;
            _settings.Save();
            _ = RepositionOverlaysAsync();
        };
        win.Deactivated += (_, _) =>
        {
            // no dejar botones "pegados" al cambiar de ventana
            _gamepad?.ReleaseAll();
            _touch?.ReleaseAll();
            lock (_heldPadKeys) _heldPadKeys.Clear();
        };
        win.LocationChanged += (_, _) => _ = RepositionOverlaysAsync();
        win.SizeChanged += (_, _) => _ = RepositionOverlaysAsync();
        if (StreamPlacementFor(desktop) == null) win.FitToPhone(ratio);
        win.SourceInitialized += (_, _) => WindowPlacementHelper.Restore(win, StreamPlacementFor(desktop));
        _streamWindow = win;
        win.Show();
        win.Activate();
        EnsureKeyboardHook();

        // Solo queda la ventana de la pantalla; la configuración se abre desde la bandeja o con ⚙
        if (_settings.HideSettingsWhileStreaming && IsVisible)
        {
            SaveMainPlacement();
            Hide();
            _hiddenForStream = true;
        }
    }

    /// <summary>La transmisión ya tiene imagen: estado del teléfono y detección de juegos.</summary>
    private void OnStreamStarted()
    {
        EnsureStatusTimer();
        _ = RefreshPhoneStatusAsync();
        StartGameDetection();
        // (v1.8) rueda = deslizar: ya existe la ventana de scrcpy integrada
        _ = UpdateMainDeviceSizeAsync().ContinueWith(_ => Dispatcher.BeginInvoke(RefreshWheelTargets));
        if (_streamWindow?.IsBorderless == true && !_sessionDesktop)
            _streamWindow.ShowToast(Loc.T("Ventana sin bordes · F8 para volver a mostrar los bordes"), 4);
        if (_sessionDesktop)
            _streamWindow?.ShowToast(_desktopIsSamsung
                ? Loc.T("🖥 Modo escritorio")
                : Loc.T("🖥 Modo escritorio · abre apps con ○ o con el botón Apps"));
    }

    /// <summary>(v1.8) Teléfono del que se muestra el estado: el de la transmisión o el de las ventanas de apps.</summary>
    private string? StatusSerial => _sessionSerial ?? _appSessions.FirstOrDefault()?.Serial ?? _shellSerial;

    private void EnsureStatusTimer()
    {
        if (_statusTimer.Tag == null)
        {
            _statusTimer.Tag = true;
            _statusTimer.Tick += async (_, _) => await RefreshPhoneStatusAsync();
        }
        _statusTimer.Start();
    }

    private async Task RefreshPhoneStatusAsync()
    {
        if (_statusBusy || StatusSerial is not { } serial || (_streamWindow == null && _appSessions.Count == 0 && _shell == null)) return;
        _statusBusy = true;
        try
        {
            var s = await _adb.GetStatusAsync(serial);
            if (s != null)
            {
                _lastStatus = s;
                _streamWindow?.UpdateStatus(s);
                _shell?.UpdateStatus(s);
                foreach (var app in _appSessions) app.UpdateStatus(s);
            }
        }
        catch { /* teléfono ocupado o desconectado */ }
        finally { _statusBusy = false; }
    }

    private void CloseStreamWindow(bool reshowSettings = true)
    {
        if (_appSessions.Count == 0 && _shell == null) _statusTimer.Stop();   // las ventanas de apps siguen mostrando batería y volumen
        _gameTimer.Stop();
        CloseOverlays();
        if (_streamWindow is { } win)
        {
            if (win.IsFullScreen) win.ToggleFullScreen();
            var placement = WindowPlacementHelper.Capture(win);
            if (placement != null)
            {
                if (_sessionDesktop) _settings.DesktopPlacement = placement;
                else _settings.StreamPlacement = placement;
            }
            _settings.Save();
            win.AllowClose = true;
            win.Close();
            _streamWindow = null;
        }
        _cursorHider?.Close();
        _cursorHider = null;
        _mainSwiper?.Cancel();
        _mainSwiper = null;
        RefreshWheelTargets();
        // el gancho de teclado sigue si hay ventanas de apps abiertas (F8/F11 en ellas)
        if (_appSessions.Count == 0 && _shell == null) RemoveKeyboardHook();

        if (reshowSettings && _hiddenForStream && !_exiting)
        {
            _hiddenForStream = false;
            ShowFromTray();
        }
    }

    private void SaveMainPlacement()
    {
        if (WindowPlacementHelper.Capture(this) is { } p)
        {
            _settings.MainPlacement = p;
            _settings.Save();
        }
    }

    private async Task HandleStreamCommandAsync(string cmd)
    {
        switch (cmd)
        {
            case "stop":
                if (_session == null) CloseStreamWindow();
                else StopStream();
                return;
            case "settings":
                ShowFromTray();
                return;
            case "help":
                ShowHelp();
                return;
            case "gamepad":
                await ToggleGamepadAsync();
                _streamWindow?.SetInputMode(_inputMode);
                return;
            case "touch":
                await ToggleTouchAsync();
                _streamWindow?.SetInputMode(_inputMode);
                return;
            case "touchedit":
                await OpenTouchEditorAsync();
                return;
            case "focus":
                _streamWindow?.FocusScreen();
                return;
            case "screenshot":
                await TakeScreenshotAsync();
                return;
            case "apps":
                OpenAppsWindow();
                return;
            case "openapp":
                await OpenCurrentAppInWindowAsync();
                return;
            case "files":
                OpenFileManager();
                return;
            case "screenpower":
                await ToggleScreenPowerAsync();
                return;
            case "record":
                await ToggleQuickRecordingAsync();
                return;
            case "camera":
                OpenCameraWindow();
                return;
        }

        if (!TryGetReadySerial(out var serial)) return;
        if (cmd.StartsWith("key:") && int.TryParse(cmd[4..], out var key))
        {
            // Escritorio sin DeX (Xiaomi, Pixel…): no hay pantalla de inicio en la pantalla virtual → ○ abre el lanzador
            if (key == 3 && _sessionDesktop && !_desktopIsSamsung)
            {
                await OpenLauncherAsync();
                return;
            }
            // Atrás / Inicio / Recientes van a la pantalla que se ve (la virtual en modo escritorio)
            var display = key is 3 or 4 or 187 ? TargetDisplayId : 0;
            var r = await _adb.KeyEventAsync(serial, key, display);
            if (!r.Ok) Log(r.Output);
            if (key is 24 or 25 or 85 or 87 or 88) _ = Task.Delay(400).ContinueWith(_ => Dispatcher.InvokeAsync(RefreshPhoneStatusAsync));
        }
        else if (cmd == "notifications") await ShellQuiet("cmd statusbar expand-notifications");
        else if (cmd == "quicksettings") await ShellQuiet("cmd statusbar expand-settings");
        else if (cmd == "collapse") await ShellQuiet("cmd statusbar collapse");
        else if (cmd == "rotate") await RotateAsync(serial);
        else if (cmd == "lock")
        {
            await _adb.KeyEventAsync(serial, AndroidKeys.Sleep);
            _streamWindow?.ShowToast(Loc.T("🔒 Teléfono bloqueado"));
            await Task.Delay(500);
            await RefreshPhoneStatusAsync();
        }
        else if (cmd == "unlock")
        {
            await _adb.KeyEventAsync(serial, AndroidKeys.Wakeup);
            await _adb.ShellAsync(serial, "wm dismiss-keyguard");
            _streamWindow?.ShowToast(Loc.T("🔓 Si tienes PIN o patrón, escríbelo con el teclado"));
            await Task.Delay(600);
            await RefreshPhoneStatusAsync();
        }
        else if (cmd == "mute")
        {
            if (_lastStatus is { Volume: > 0 } s)
            {
                _volumeBeforeMute = s.Volume;
                await SetVolumeAsync(0);
            }
            else await SetVolumeAsync(_volumeBeforeMute > 0 ? _volumeBeforeMute : Math.Max(1, (_lastStatus?.VolumeMax ?? 15) / 3));
        }
    }

    private async Task SetVolumeAsync(int value)
    {
        if (StatusSerial is not { } serial) return;
        await _adb.SetMediaVolumeAsync(serial, value);
        await Task.Delay(600);   // el teléfono tarda un momento en reportar el volumen nuevo
        await RefreshPhoneStatusAsync();
    }

    /// <summary>Apagar/encender la pantalla física sin bloquear: la transmisión sigue.</summary>
    private async Task ToggleScreenPowerAsync()
    {
        var client = await EnsurePowerControlAsync();
        if (client == null)
        {
            _streamWindow?.SetScreenOff(_screenOff);
            return;
        }
        _screenOff = !_screenOff;
        client.SetDisplayPower(!_screenOff);
        _streamWindow?.SetScreenOff(_screenOff);
        foreach (var app in _appSessions) app.Window.SetScreenOff(_screenOff);
        _streamWindow?.ShowToast(_screenOff ? Loc.T("Pantalla del teléfono apagada (sigue transmitiendo)") : Loc.T("Pantalla del teléfono encendida"));
    }

    // ---------- Lanzador de apps ----------
    private async void OpenLauncher_Click(object sender, RoutedEventArgs e) => await OpenLauncherAsync();

    private async Task OpenLauncherAsync()
    {
        if (!TryGetReadySerial(out var serial)) return;
        var owner = (Window?)_streamWindow ?? this;
        var launcher = new AppLauncherWindow(owner);
        launcher.AppChosen += app => _ = Safe(() => StartAppAsync(serial, app));
        launcher.Show();
        if (_appsCache.TryGetValue(serial, out var cached))
        {
            launcher.SetApps(cached);
            return;
        }
        var apps = await ListAppsAsync(serial);
        if (apps.Count == 0) launcher.SetError(Loc.T("No se pudo obtener la lista de apps."));
        else
        {
            _appsCache[serial] = apps;
            launcher.SetApps(apps);
        }
    }

    /// <summary>Lista de apps con su nombre, usando "scrcpy --list-apps".</summary>
    private async Task<List<PhoneApp>> ListAppsAsync(string serial)
    {
        var psi = new ProcessStartInfo(ScrcpyExe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = _toolsDir,
        };
        psi.Environment["ADB"] = AdbExe;
        psi.ArgumentList.Add($"--serial={serial}");
        psi.ArgumentList.Add("--list-apps");
        using var p = Process.Start(psi)!;
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(40));
        return PhoneAppList.Parse(await outTask + "\n" + await errTask);
    }

    private async Task StartAppAsync(string serial, PhoneApp app)
    {
        if (_sessionSerial == serial && await EnsureControlAsync() is { } client)
            client.StartApp(app.Package);
        else
            await _adb.ShellAsync(serial, $"monkey -p {app.Package} -c android.intent.category.LAUNCHER 1");
        Log(Loc.F("▶ Abriendo {0}", app.Name));
        _streamWindow?.ShowToast(Loc.F("▶ Abriendo {0}", app.Name));
    }

    // ---------- Arrastrar y soltar ----------
    private async Task HandleDroppedFilesAsync(string[] files)
    {
        if (!TryGetReadySerial(out var serial)) return;
        foreach (var f in files.Where(File.Exists))
        {
            var name = Path.GetFileName(f);
            if (f.EndsWith(".apk", StringComparison.OrdinalIgnoreCase))
            {
                _streamWindow?.ShowToast(Loc.F("📦 Instalando {0}…", name));
                var r = await _adb.RunAsync(300_000, "-s", serial, "install", "-r", f);
                var ok = r.Ok && r.Output.Contains("Success");
                Log(ok ? Loc.F("📦 Instalado: {0}", name) : Loc.F("No se pudo instalar {0}: {1}", name, r.Output.Trim()));
                _streamWindow?.ShowToast(ok ? Loc.F("✔ Instalado: {0}", name) : Loc.T("✖ No se pudo instalar (ver Actividad)"));
            }
            else
            {
                _streamWindow?.ShowToast(Loc.F("📁 Enviando {0}…", name));
                var r = await _adb.RunAsync(600_000, "-s", serial, "push", f, "/sdcard/Download/");
                Log(r.Ok ? Loc.F("📁 Enviado a Descargas: {0}", name) : Loc.F("No se pudo enviar {0}: {1}", name, r.Output.Trim()));
                _streamWindow?.ShowToast(r.Ok ? Loc.F("✔ En Descargas: {0}", name) : Loc.T("✖ No se pudo enviar (ver Actividad)"));
            }
        }
    }

    private void OnTopCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_streamWindow != null) _streamWindow.Topmost = OnTopCheck.IsChecked == true;
    }

    // (v1.8.2) Botón "Abrir app actual en ventana individual"
    private bool _openingCurrentApp;

    private async Task OpenCurrentAppInWindowAsync()
    {
        // (v1.9) Respuesta inmediata y sin repetir: antes la lista de apps tardaba ~2 s y parecía que había que dar doble clic
        if (_openingCurrentApp) return;
        _openingCurrentApp = true;
        try { await OpenCurrentAppCoreAsync(); }
        finally { _openingCurrentApp = false; }
    }

    private async Task OpenCurrentAppCoreAsync()
    {
        if (!TryGetReadySerial(out var serial)) return;
        _streamWindow?.ShowToast(Loc.T("Abriendo la app en su ventana…"), 3);
        var pkg = await _adb.GetForegroundPackageAsync(serial);
        if (string.IsNullOrEmpty(pkg))
        {
            _streamWindow?.ShowToast(Loc.T("No se pudo detectar la app en pantalla"));
            return;
        }
        var needList = !_appsCache.ContainsKey(serial);
        var app = _appsCache.TryGetValue(serial, out var list) ? list.FirstOrDefault(a => a.Package == pkg) : null;
        if (app == null)
        {
            // La caché no tiene esta app; usar el paquete como nombre temporal
            var name = pkg.Split('.').LastOrDefault() ?? pkg;
            app = new PhoneApp(name, pkg, false);
        }
        // Ícono: cacheado o fallback con inicial
        var icon = IconsFor(serial).TryGetCached(pkg) ?? AppIcons.Fallback(app.Name, pkg);
        await OpenAppInWindowAsync(serial, app, icon);

        if (needList)
        {
            // el nombre real se obtiene en segundo plano y se pone al título de la ventana cuando esté listo
            _ = Task.Run(async () =>
            {
                var all = await ListAppsAsync(serial);
                if (all.Count == 0) return;
                await Dispatcher.InvokeAsync(() =>
                {
                    _appsCache[serial] = all;
                    var real = all.FirstOrDefault(a => a.Package == pkg);
                    var s = _appSessions.FirstOrDefault(x => x.Package == pkg && x.Serial == serial);
                    if (real != null && s != null) s.Window.Title = real.Name;
                });
            });
        }
    }
}
