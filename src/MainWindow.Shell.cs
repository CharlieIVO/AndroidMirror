using System.Windows;
using AndroidMirror.Services;

namespace AndroidMirror;

// (v2.0) Escritorio de Android Mirror: barra de tareas + menú Inicio propios; cada app en su ventana de Windows.
public partial class MainWindow
{
    private DesktopShell? _shell;
    private string? _shellSerial;
    private readonly List<AppSession> _shellMinimized = [];
    private (string Package, DateTime At) _shellLastDeact;
    private List<string>? _shellRestore;

    /// <summary>Abre el escritorio para el teléfono indicado (barra de tareas abajo y apps en sus propias ventanas).</summary>
    private async Task OpenShellAsync(string serial)
    {
        if (_shell != null) { return; }
        _shellSerial = serial;
        var shell = new DesktopShell(_settings);
        _shell = shell;

        shell.ItemClicked += pkg => _ = Safe(() => ShellItemClickedAsync(pkg));
        shell.ItemCloseRequested += pkg => _appSessions.FirstOrDefault(s => s.Package == pkg && s.Serial == serial)?.Close();
        shell.ItemPinToggled += pkg =>
        {
            if (!_settings.FavoriteApps.Remove(pkg)) _settings.FavoriteApps.Add(pkg);
            _settings.Save();
            ShellRefresh();
        };
        shell.ShowDesktopRequested += ShellShowDesktop;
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
        EnsureKeyboardHook();
        EnsureStatusTimer();
        _ = RefreshPhoneStatusAsync();
        Log(Loc.T("🖥 Escritorio de Android Mirror abierto. Usa Inicio (abajo a la izquierda) para abrir apps."));
        ShellRefresh();

        // lista de apps (nombres e íconos para la barra y el menú Inicio)
        await LoadAppsIntoAsync(start, serial);
        ShellRefresh();
    }

    /// <summary>Cierra el escritorio. closeApps = también las ventanas de apps (las apps regresan al teléfono).</summary>
    private void CloseShell(bool closeApps)
    {
        if (_shell is not { } shell) return;
        if (closeApps) foreach (var s in _appSessions.ToList()) s.Close();
        shell.Close();
    }

    private void OnShellClosed(DesktopShell shell)
    {
        if (!ReferenceEquals(_shell, shell)) return;
        var serial = _shellSerial;
        var restore = _shellRestore;
        _shellRestore = null;
        if (serial != null && restore != null)
            _ = Safe(async () =>
            {
                foreach (var line in restore) await _adb.ShellAsync(serial, line);
                await _guard.SetExtraCleanupAsync(serial, "shell", null);
            });
        _shell = null;
        _shellSerial = null;
        _shellMinimized.Clear();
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

    /// <summary>Vuelve a dibujar la barra de tareas (apps fijadas + abiertas, cuál está activa o minimizada).</summary>
    private void ShellRefresh()
    {
        if (_shell is not { } shell || _shellSerial is not { } serial) return;
        var cache = _appsCache.TryGetValue(serial, out var l) ? l : [];
        var icons = IconsFor(serial);
        var running = _appSessions.Where(s => s.Serial == serial).ToList();
        var items = new List<ShellItem>();

        ShellItem Make(string pkg, AppSession? sess, bool pinned)
        {
            var name = cache.FirstOrDefault(a => a.Package == pkg)?.Name ?? sess?.Name ?? (pkg.Split('.').LastOrDefault() ?? pkg);
            var icon = icons.TryGetCached(pkg) ?? sess?.Window.Icon ?? AppIcons.Fallback(name, pkg);
            if (icons.TryGetCached(pkg) == null) icons.Request(pkg, _ => ShellRefreshSoon());
            return new ShellItem(pkg, name, icon, sess != null, sess?.Window.IsActive == true,
                                 sess?.Window.WindowState == WindowState.Minimized, pinned);
        }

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
        if (_shellSerial is not { } serial) return;
        var sess = _appSessions.FirstOrDefault(s => s.Package == pkg && s.Serial == serial);
        if (sess == null)
        {
            var cache = _appsCache.TryGetValue(serial, out var l) ? l : [];
            var app = cache.FirstOrDefault(a => a.Package == pkg) ?? new PhoneApp(pkg.Split('.').LastOrDefault() ?? pkg, pkg, false);
            var icon = IconsFor(serial).TryGetCached(pkg) ?? AppIcons.Fallback(app.Name, pkg);
            await OpenAppInWindowAsync(serial, app, icon);
            return;
        }
        var w = sess.Window;
        Log($"[escritorio] clic en {pkg}: minimizada={w.WindowState == WindowState.Minimized} activa={w.IsActive}");
        if (w.WindowState == WindowState.Minimized) { w.WindowState = WindowState.Normal; ForceForeground(w); }
        // al hacer clic en la barra Windows puede desactivar la ventana justo antes: se cuenta como "estaba activa"
        else if (w.IsActive || (_shellLastDeact.Package == pkg && DateTime.Now - _shellLastDeact.At < TimeSpan.FromMilliseconds(400)))
            w.WindowState = WindowState.Minimized;
        else ForceForeground(w);
        ShellRefresh();
    }

    /// <summary>
    /// Trae una ventana al frente aunque Windows no nos deje (la barra no se activa al hacer clic, así que el
    /// foreground sigue siendo de otra app): se acopla momentáneamente al hilo de la ventana que está al frente.
    /// </summary>
    private static void ForceForeground(Window w)
    {
        var hwnd = new System.Windows.Interop.WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) { w.Activate(); return; }
        var fg = NativeShell.GetForegroundWindow();
        var fgThread = fg == IntPtr.Zero ? 0 : NativeShell.GetWindowThreadProcessId(fg, out _);
        var me = NativeShell.GetCurrentThreadId();
        var attached = fgThread != 0 && fgThread != me && NativeShell.AttachThreadInput(me, fgThread, true);
        try
        {
            NativeShell.ShowWindow(hwnd, 9);   // SW_RESTORE
            NativeShell.BringWindowToTop(hwnd);
            NativeShell.SetForegroundWindow(hwnd);
        }
        finally { if (attached) NativeShell.AttachThreadInput(me, fgThread, false); }
        w.Activate();
    }

    /// <summary>Franja de la derecha: minimiza todas las ventanas; otra vez las restaura.</summary>
    private void ShellShowDesktop()
    {
        var open = _appSessions.Where(s => s.Window.WindowState != WindowState.Minimized).ToList();
        if (open.Count > 0)
        {
            _shellMinimized.Clear();
            foreach (var s in open) { _shellMinimized.Add(s); s.Window.WindowState = WindowState.Minimized; }
        }
        else
        {
            foreach (var s in _shellMinimized.Where(s => _appSessions.Contains(s))) s.Window.WindowState = WindowState.Normal;
            _shellMinimized.Clear();
        }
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
            case "apps": return;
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

internal static class NativeShell
{
    [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] internal static extern uint GetCurrentThreadId();
    [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern bool BringWindowToTop(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern bool SetForegroundWindow(IntPtr h);
    [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern bool ShowWindow(IntPtr h, int cmd);
}
