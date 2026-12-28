using System.IO;
using System.Windows;
using System.Windows.Media;
using AndroidMirror.Services;

namespace AndroidMirror;

// (v1.8) Sección Apps dentro de la app + cada app en su propia ventana (con paneles y modo inmersivo)
public partial class MainWindow
{
    private AppsView? _appsView;
    private readonly List<AppSession> _appSessions = [];
    private readonly Dictionary<string, AppIcons> _iconsBySerial = [];
    private readonly Dictionary<string, (int W, int H)> _phoneSizes = [];

    private AppIcons IconsFor(string serial)
    {
        if (!_iconsBySerial.TryGetValue(serial, out var icons)) _iconsBySerial[serial] = icons = new AppIcons(_adb, serial);
        icons.Enabled = _settings.DownloadAppIcons;
        return icons;
    }

    private AppsView AppsSection()
    {
        if (_appsView != null) return _appsView;
        var view = CreateAppsView();
        AppsHost.Content = view;
        _appsView = view;
        return view;
    }

    /// <summary>Crea una vista de apps con todos sus eventos conectados (sección Apps y menú Inicio del escritorio).</summary>
    private AppsView CreateAppsView()
    {
        var view = new AppsView(_settings);
        view.OpenInWindow += (app, icon) => _ = Safe(() => OpenAppInWindowAsync(view.Serial, app, icon));
        view.OpenOnPhone += app => _ = Safe(() => StartAppAsync(view.Serial, app));
        view.ShowInfo += app => _ = Safe(async () =>
        {
            await _adb.ShellAsync(view.Serial, $"am start -a android.settings.APPLICATION_DETAILS_SETTINGS -d package:{app.Package}");
            Log(Loc.F("ℹ Información de {0} abierta en el teléfono.", app.Name));
        });
        view.RefreshRequested += () => _ = Safe(async () =>
        {
            _appsCache.Remove(view.Serial);
            IconsFor(view.Serial).RetryFailed();
            view.SetLoading(Loc.T("Actualizando la lista de apps…"));
            await LoadAppsIntoAsync(view, view.Serial);
        });
        view.IconsSettingChanged += on =>
        {
            _settings.DownloadAppIcons = on;
            _settings.Save();
            foreach (var i in _iconsBySerial.Values) i.Enabled = on;
        };
        return view;
    }

    /// <summary>Al mostrar la sección Apps: carga las apps del teléfono seleccionado (solo si cambió o aún no hay lista).</summary>
    private void ShowAppsSection()
    {
        var view = AppsSection();
        if (!ReadySerialQuiet(out var serial))
        {
            view.SetError(Loc.T("Conecta un teléfono para ver sus apps."));
            return;
        }
        if (view.Serial != serial || !view.HasApps)
        {
            view.SetDevice(serial, IconsFor(serial));
            _ = Safe(() => LoadAppsIntoAsync(view, serial));
        }
        Dispatcher.BeginInvoke(view.FocusSearch, System.Windows.Threading.DispatcherPriority.ContextIdle);
    }

    /// <summary>Abre la app principal en la sección Apps (bandeja, botón Apps de los paneles).</summary>
    private void OpenAppsWindow()
    {
        ShowFromTray();
        ShowPage("PageApps");
    }

    private async Task LoadAppsIntoAsync(AppsView view, string serial)
    {
        if (!_appsCache.TryGetValue(serial, out var apps))
        {
            apps = await ListAppsAsync(serial);
            if (apps.Count > 0) _appsCache[serial] = apps;
        }
        if (view.Serial != serial) return;   // se cambió de teléfono mientras cargaba
        if (apps.Count == 0) view.SetError(Loc.T("No se pudo obtener la lista de apps."));
        else view.SetApps(apps);
    }

    /// <summary>Abre una app en su propia ventana (pantalla virtual). Si ya está abierta, la trae al frente.</summary>
    private async Task OpenAppInWindowAsync(string serial, PhoneApp app, ImageSource icon)
    {
        var existing = _appSessions.FirstOrDefault(s => s.Package == app.Package && s.Serial == serial);
        if (existing != null)
        {
            if (existing.Window.WindowState == WindowState.Minimized) existing.Window.WindowState = WindowState.Normal;
            existing.Window.Activate();
            return;
        }
        if (!_phoneSizes.TryGetValue(serial, out var size))
        {
            size = await _adb.GetCurrentSizeAsync(serial) ?? (1080, 2400);
            _phoneSizes[serial] = size;
        }
        var s = new AppSession(_adb, _settings, serial, ScrcpyExe, AdbExe, Path.Combine(_toolsDir, "scrcpy-server"),
                               app, icon, size, AppWindowMaxSize(serial), LogFromAnyThread) { DesktopStyle = _shell != null };
        s.PhoneCommand += cmd => _ = Safe(() => HandleAppPhoneCommandAsync(s, cmd));
        s.VolumeRequested += v => _ = Safe(() => SetVolumeAsync(v));
        s.Attached += RefreshWheelTargets;
        s.Window.Activated += (_, _) => _gamepad?.ReleaseAll();
        s.Closed += () =>
        {
            _appSessions.Remove(s);
            RefreshWheelTargets();
            ShellRefresh();
            Log(Loc.F("↩ {0} regresó a la pantalla del teléfono.", app.Name));
            if (_appSessions.Count == 0 && _streamWindow == null && _shell == null)
            {
                RemoveKeyboardHook();
                _statusTimer.Stop();
                if (_powerControl != null && _session == null) { _ = _powerControl.DisposeAsync(); _powerControl = null; _screenOff = false; }
            }
        };
        _appSessions.Add(s);
        s.Show();
        EnsureKeyboardHook();   // F8 / F11 / F1 también en las ventanas de apps
        EnsureStatusTimer();    // batería, volumen y música en el panel derecho
        // (v1.8.2) Brillo por software: mismas preferencias que la transmisión principal
        s.Window.SetBrightness(_settings.Brightness);
        _ = RefreshPhoneStatusAsync();
        s.Window.Activated += (_, _) => ShellRefresh();
        s.Window.Deactivated += (_, _) => { _shellLastDeact = (s.Package, DateTime.Now); ShellRefresh(); };
        s.Window.StateChanged += (_, _) => ShellRefresh();
        ShellRefresh();
        Log(Loc.F("▶ Abriendo {0} en su propia ventana…", app.Name));
        // Si el ícono real aún no estaba listo, la ventana lo toma en cuanto se extraiga (barra de tareas incluida)
        IconsFor(serial).Request(app.Package, img => { if (s.Window.IsLoaded) s.Window.Icon = img; });
    }

    /// <summary>(v1.8.1) Resolución del video de las ventanas de apps: la del perfil del teléfono (máximo 1600).</summary>
    private int AppWindowMaxSize(string serial)
    {
        var v = _settings.Devices.TryGetValue(serial, out var p) ? p.VideoMaxSize : "auto";
        var size = int.TryParse(v, out var n) && n > 0 ? n : v == "auto" ? AutoMaxSize() : 1600;
        return Math.Min(size, 1600);
    }

    /// <summary>Comandos del teléfono completo que llegan desde una ventana de app.</summary>
    private async Task HandleAppPhoneCommandAsync(AppSession s, string cmd)
    {
        switch (cmd)
        {
            case "apps":
                OpenAppsWindow();
                return;
            case "help":
                ShowHelp();
                return;
            case "screenpower":
                await ToggleScreenPowerAsync();
                s.Window.SetScreenOff(_screenOff);
                s.Window.ShowToast(_screenOff ? Loc.T("Pantalla del teléfono apagada (la app sigue en la ventana)") : Loc.T("Pantalla del teléfono encendida"));
                return;
            case "mute":
                await HandleStreamCommandAsync("mute");
                return;
        }
        if (cmd.StartsWith("key:") && int.TryParse(cmd[4..], out var key))
        {
            await _adb.KeyEventAsync(s.Serial, key);   // volumen y música: al teléfono completo
            _ = Task.Delay(400).ContinueWith(_ => Dispatcher.InvokeAsync(RefreshPhoneStatusAsync));
        }
    }

    /// <summary>Cierra todas las ventanas de apps (al salir).</summary>
    private void CloseAppWindows()
    {
        foreach (var s in _appSessions.ToList()) s.Close();
    }
}
