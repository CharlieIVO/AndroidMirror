using System.IO;
using System.Windows;
using System.Windows.Media;
using AndroidMirror.Services;

namespace AndroidMirror;

// (v2.1) Escritorio de Android Mirror: UNA ventana (normal o pantalla completa) con fondo, dock / barra de tareas y
// ventanas internas donde se abren las apps del teléfono.
public partial class MainWindow
{
    private DesktopWindow? _shell;
    private string? _shellSerial;
    private readonly List<DeskApp> _deskApps = [];
    private List<string>? _shellRestore;
    private volatile IntPtr _desktopHwnd;

    /// <summary>Abre el escritorio para el teléfono indicado.</summary>
    private async Task OpenShellAsync(string serial)
    {
        if (_shell != null) { _shell.Activate(); return; }
        _shellSerial = serial;
        var shell = new DesktopWindow(_settings);
        _shell = shell;
        try
        {
            var mainHwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
            if (mainHwnd != IntPtr.Zero) shell.PlaceOnWorkArea(System.Windows.Forms.Screen.FromHandle(mainHwnd).WorkingArea);
        }
        catch { /* se queda centrada en el monitor principal */ }

        shell.ItemClicked += pkg => _ = Safe(() => ShellItemClickedAsync(pkg));
        shell.ItemCloseRequested += pkg => _deskApps.FirstOrDefault(s => s.Package == pkg && s.Serial == serial)?.Close();
        shell.ItemPinToggled += pkg =>
        {
            if (!_settings.FavoriteApps.Remove(pkg)) _settings.FavoriteApps.Add(pkg);
            _settings.Save();
            ShellRefresh();
        };
        shell.ActiveChanged += ShellRefresh;
        shell.Command += cmd => _ = Safe(() => ShellCommandAsync(cmd));
        shell.VolumeRequested += v => _ = Safe(() => SetVolumeAsync(v));
        shell.BrightnessChanged += v =>
        {
            _settings.Brightness = v;
            _settings.Save();
            _streamWindow?.SetBrightness(v);
            foreach (var a in _appSessions) a.Window.SetBrightness(v);
        };
        shell.Closed += (_, _) => OnShellClosed(shell);

        var start = CreateAppsView();
        start.SetDevice(serial, IconsFor(serial));
        shell.StartView = start;

        // el escritorio ocupa el lugar de la configuración mientras se usa (como al transmitir)
        if (_settings.HideSettingsWhileStreaming && IsVisible)
        {
            SaveMainPlacement();
            Hide();
            _hiddenForStream = true;
        }

        // Que las apps acepten cambiar de tamaño con la ventana (se restaura al cerrar el escritorio, o al desconectar / salir)
        await Safe(async () =>
        {
            var original = (await _adb.ShellAsync(serial, "settings get global force_resizable_activities")).Output.Trim();
            _shellRestore = [original is "" or "null" ? "settings delete global force_resizable_activities" : $"settings put global force_resizable_activities {original}"];
            await _guard.SetExtraCleanupAsync(serial, "shell", _shellRestore);
            _guard.StartWatcher(serial);
            await _adb.ShellAsync(serial, "settings put global force_resizable_activities 1");
        });

        shell.Show();
        _desktopHwnd = shell.Handle;
        EnsureKeyboardHook();
        EnsureStatusTimer();
        _ = RefreshPhoneStatusAsync();
        Log(Loc.T("🖥 Escritorio de Android Mirror abierto. Usa el botón de apps (Launchpad / Inicio) para abrir apps."));
        ShellRefresh();

        // lista de apps (nombres e íconos para el dock y el Launchpad)
        await LoadAppsIntoAsync(start, serial);
        ShellRefresh();
    }

    /// <summary>Cierra el escritorio. closeApps = también las ventanas de apps (las apps regresan al teléfono).</summary>
    private void CloseShell(bool closeApps)
    {
        if (_shell is not { } shell) return;
        if (closeApps) foreach (var s in _deskApps.ToList()) s.Close();
        shell.Close();
    }

    private void OnShellClosed(DesktopWindow shell)
    {
        if (!ReferenceEquals(_shell, shell)) return;
        var serial = _shellSerial;
        var restore = _shellRestore;
        _shellRestore = null;
        // las apps que seguían abiertas en el escritorio regresan al teléfono
        foreach (var s in _deskApps.ToList()) s.Close();
        if (serial != null && restore != null)
            _ = Safe(async () =>
            {
                foreach (var line in restore) await _adb.ShellAsync(serial, line);
                await _guard.SetExtraCleanupAsync(serial, "shell", null);
            });
        _shell = null;
        _shellSerial = null;
        _desktopHwnd = IntPtr.Zero;
        RefreshWheelTargets();
        if (_appSessions.Count == 0 && _streamWindow == null)
        {
            RemoveKeyboardHook();
            _statusTimer.Stop();
        }
        if (_hiddenForStream && !_exiting)
        {
            _hiddenForStream = false;
            ShowFromTray();
        }
    }

    /// <summary>Abre una app dentro del escritorio (ventana interna). Si ya está abierta, la trae al frente.</summary>
    private async Task OpenDeskAppAsync(string serial, PhoneApp app, ImageSource icon)
    {
        if (_shell is not { } shell) return;
        var existing = _deskApps.FirstOrDefault(s => s.Package == app.Package && s.Serial == serial);
        if (existing != null)
        {
            if (existing.Frame.IsMinimized) existing.Frame.Restore(); else existing.Frame.BringToFront();
            return;
        }
        if (!_phoneSizes.TryGetValue(serial, out var size))
        {
            size = await _adb.GetCurrentSizeAsync(serial) ?? (1080, 2400);
            _phoneSizes[serial] = size;
        }
        if (!ReferenceEquals(_shell, shell)) return;   // se cerró el escritorio mientras tanto
        var d = new DeskApp(shell, _adb, _settings, serial, ScrcpyExe, AdbExe, Path.Combine(_toolsDir, "scrcpy-server"),
                            app, icon, size, _deskApps.Count, LogFromAnyThread);
        d.PhoneCommand += cmd => _ = Safe(() => ShellCommandAsync(cmd));
        d.Attached += RefreshWheelTargets;
        d.StateChanged += ShellRefresh;
        d.Closed += () =>
        {
            _deskApps.Remove(d);
            RefreshWheelTargets();
            ShellRefresh();
            Log(Loc.F("↩ {0} regresó a la pantalla del teléfono.", app.Name));
        };
        _deskApps.Add(d);
        RefreshWheelTargets();
        EnsureKeyboardHook();
        _ = RefreshPhoneStatusAsync();
        ShellRefresh();
        Log(Loc.F("▶ Abriendo {0} en el escritorio…", app.Name));
        IconsFor(serial).Request(app.Package, img => d.Frame.SetIcon(img));
    }

    /// <summary>Vuelve a dibujar el dock (apps fijadas + abiertas, cuál está activa o minimizada).</summary>
    private void ShellRefresh()
    {
        if (_shell is not { } shell || _shellSerial is not { } serial) return;
        var cache = _appsCache.TryGetValue(serial, out var l) ? l : [];
        var icons = IconsFor(serial);
        var running = _deskApps.Where(s => s.Serial == serial).ToList();
        var items = new List<ShellItem>();

        ShellItem Make(string pkg, DeskApp? sess, bool pinned)
        {
            var name = cache.FirstOrDefault(a => a.Package == pkg)?.Name ?? sess?.Name ?? (pkg.Split('.').LastOrDefault() ?? pkg);
            var icon = icons.TryGetCached(pkg) ?? AppIcons.Fallback(name, pkg);
            if (icons.TryGetCached(pkg) == null) icons.Request(pkg, _ => ShellRefreshSoon());
            var minimized = sess?.Frame.IsMinimized == true;
            return new ShellItem(pkg, name, icon, sess != null, sess != null && !minimized && ReferenceEquals(shell.ActiveFrame, sess.Frame), minimized, pinned);
        }

        foreach (var s in running)   // si la ventana se abrió antes de conocer el nombre real, se corrige
            if (cache.FirstOrDefault(a => a.Package == s.Package)?.Name is { Length: > 0 } real && real != s.Name) s.Rename(real);
        foreach (var pkg in _settings.FavoriteApps)
            items.Add(Make(pkg, running.FirstOrDefault(s => s.Package == pkg), true));
        foreach (var s in running.Where(s => !_settings.FavoriteApps.Contains(s.Package)))
            items.Add(Make(s.Package, s, false));
        shell.SetItems(items);
    }

    private bool _shellRefreshQueued;

    /// <summary>Agrupa varios cambios seguidos (íconos que van llegando) en un solo redibujado.</summary>
    private void ShellRefreshSoon()
    {
        if (_shellRefreshQueued) return;
        _shellRefreshQueued = true;
        Dispatcher.BeginInvoke(() => { _shellRefreshQueued = false; ShellRefresh(); }, System.Windows.Threading.DispatcherPriority.Background);
    }

    private async Task ShellItemClickedAsync(string pkg)
    {
        if (_shellSerial is not { } serial || _shell is not { } shell) return;
        var sess = _deskApps.FirstOrDefault(s => s.Package == pkg && s.Serial == serial);
        if (sess == null)
        {
            // sin la lista de apps el nombre salía como el último trozo del paquete ("whatsapp", "android"…): se carga antes de abrir
            if (!_appsCache.ContainsKey(serial))
            {
                var all = await ListAppsAsync(serial);
                if (all.Count > 0) _appsCache[serial] = all;
            }
            var cache = _appsCache.TryGetValue(serial, out var l) ? l : [];
            var app = cache.FirstOrDefault(a => a.Package == pkg) ?? new PhoneApp(pkg.Split('.').LastOrDefault() ?? pkg, pkg, false);
            var icon = IconsFor(serial).TryGetCached(pkg) ?? AppIcons.Fallback(app.Name, pkg);
            await OpenDeskAppAsync(serial, app, icon);
            return;
        }
        var f = sess.Frame;
        if (f.IsMinimized) f.Restore();
        else if (ReferenceEquals(shell.ActiveFrame, f)) { f.Minimize(); shell.ActivateTopmost(); }
        else f.BringToFront();
        ShellRefresh();
    }

    private async Task ShellCommandAsync(string cmd)
    {
        switch (cmd)
        {
            case "settings": ShowFromTray(); return;
            case "files": OpenFileManager(); return;
            case "camera": OpenCameraWindow(); return;
            case "help": ShowHelp(); return;
            case "exit": CloseShell(closeApps: true); return;
            case "apps": _shell?.ToggleLauncher(); return;
            case "mute": await HandleStreamCommandAsync("mute"); return;
            case "screenpower":
                await ToggleScreenPowerAsync();
                _shell?.SetScreenOff(_screenOff);
                foreach (var a in _appSessions) a.Window.SetScreenOff(_screenOff);
                return;
        }
        if (cmd.StartsWith("key:") && int.TryParse(cmd[4..], out var key) && _shellSerial is { } serial)
        {
            await _adb.KeyEventAsync(serial, key);
            _ = Task.Delay(400).ContinueWith(_ => Dispatcher.InvokeAsync(RefreshPhoneStatusAsync));
        }
    }
}
