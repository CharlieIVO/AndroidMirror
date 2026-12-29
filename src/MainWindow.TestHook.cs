using System.IO;
using System.Windows.Threading;

namespace AndroidMirror;

// Canal de pruebas automatizadas. SOLO se activa si existen las variables de entorno
// ANDROIDMIRROR_SETTINGS_DIR (ajustes aislados) y ANDROIDMIRROR_TEST=1. En uso normal no hace nada.
//  - Lee <dir>\cmd.txt cada 0.5 s: cada línea es un comando de la ventana de transmisión
//    (los mismos que envían sus botones: "touch", "gamepad", "screenpower", "panel:left", "fullscreen"…).
//  - Escribe el registro también en <dir>\log.txt.
public partial class MainWindow
{
    private static readonly string? TestDir =
        Environment.GetEnvironmentVariable("ANDROIDMIRROR_TEST") == "1"
            ? Environment.GetEnvironmentVariable("ANDROIDMIRROR_SETTINGS_DIR")
            : null;

    private DispatcherTimer? _testTimer;

    private void StartTestHook()
    {
        if (TestDir == null) return;
        // En pruebas, las copias van a una carpeta de la prueba (nunca a Imágenes del usuario)
        _settings.FilesDestination = Path.Combine(TestDir, "copias");
        _testTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _testTimer.Tick += async (_, _) =>
        {
            var file = Path.Combine(TestDir, "cmd.txt");
            if (!File.Exists(file)) return;
            string[] lines;
            try
            {
                lines = File.ReadAllLines(file);
                File.Delete(file);
            }
            catch { return; }
            foreach (var raw in lines.Select(l => l.Trim()).Where(l => l.Length > 0))
            {
                Log("[prueba] " + raw);
                await Safe(() => RunTestCommandAsync(raw));
            }
        };
        _testTimer.Start();
    }

    private async Task RunTestCommandAsync(string cmd)
    {
        switch (cmd)
        {
            case "fullscreen": _streamWindow?.ToggleFullScreen(); return;
            case "borderless": _streamWindow?.ToggleBorderless(); return;
            case "immersive": _streamWindow?.ToggleImmersive(); return;
            case "dots2": _streamWindow?.TestDoubleClickBar(); return;
            case "state": if (_streamWindow != null) Log($"[prueba] principal: inmersivo={_streamWindow.IsImmersive} sinBordes={_streamWindow.IsBorderless}"); return;
            case "help": ShowHelp(); return;
            case "panel:left": _streamWindow?.TogglePanel("left"); return;
            case "panel:right": _streamWindow?.TogglePanel("right"); return;
            case "panel:bottom": _streamWindow?.TogglePanel("bottom"); return;
            case "panel:all": _streamWindow?.TogglePanel("all"); return;
            case "touchsave": TestSaveEditor(); return;
            case "touchcancel": TestCancelEditor(); return;
            case "status":
                Log($"[prueba] modo={_inputMode} juego={_currentGame ?? "-"} escritorio={_sessionDesktop} display={TargetDisplayId} " +
                    $"control={(_control?.IsConnected == true)} gamepad={(_gamepad != null)} toque={(_touch != null)} " +
                    $"guías={(_hintOverlay != null)} editor={(_editOverlay != null)} pantallaApagada={_screenOff} " +
                    $"ganchoTeclado={(_hook != null)} ganchoRatón={(_mouseHook != null)} timerRatón={_mouseTimer.IsEnabled}");
                return;
        }
        // ---- (v1.7) Archivos y apps
        if (cmd == "stream") { await StartStreamAsync(); return; }
        if (cmd == "files") { OpenFileManager(); return; }
        if (cmd.StartsWith("files:nav:") && _filesView != null) { await _filesView.TestNavigateAsync(cmd[10..]); Log("[prueba] " + _filesView.TestStatus); return; }
        if (cmd.StartsWith("files:select:") && _filesView != null) { _filesView.TestSelect(int.Parse(cmd[13..])); Log("[prueba] " + _filesView.TestStatus); return; }
        if (cmd == "files:copy" && _filesView != null) { await _filesView.TestCopyAsync(); Log("[prueba] " + _filesView.TestStatus); return; }
        if (cmd == "apps") { OpenAppsWindow(); return; }
        if (cmd.StartsWith("page:")) { ShowFromTray(); ShowPage(cmd[5..]); return; }
        if (cmd.StartsWith("app:") && TryGetReadySerial(out var appSerial))
        {
            var pkg = cmd[4..];
            var app = (_appsCache.TryGetValue(appSerial, out var list) ? list.FirstOrDefault(a => a.Package == pkg) : null)
                      ?? new Services.PhoneApp(pkg, pkg, false);
            await OpenAppInWindowAsync(appSerial, app, _appsView?.IconFor(app) ?? Services.AppIcons.Fallback(app.Name, app.Package));
            return;
        }
        if (cmd.StartsWith("appclose:")) { _appSessions.FirstOrDefault(s => s.Package == cmd[9..])?.Close(); return; }
        if (cmd == "appwindows") { Log("[prueba] ventanas de apps: " + string.Join(", ", _appSessions.Select(s => $"{s.Package}(pantalla {s.DisplayId})"))); return; }
        if (cmd.StartsWith("appcmd:"))   // appcmd:paquete:comando  (p. ej. appcmd:com.miui.calculator:borderless)
        {
            var parts = cmd.Split(':', 3);
            var s = _appSessions.FirstOrDefault(x => x.Package == parts[1]);
            if (s != null && parts.Length == 3)
            {
                if (parts[2] == "borderless") s.Window.ToggleBorderless();
                else if (parts[2] == "immersive") s.Window.ToggleImmersive();
                else if (parts[2] == "dots2") s.Window.TestDoubleClickBar();
                else if (parts[2] == "state") Log($"[prueba] {s.Package}: inmersivo={s.Window.IsImmersive} sinBordes={s.Window.IsBorderless} chrome={s.Window.WindowStyle}");
                else if (parts[2] == "fullscreen") s.Window.ToggleFullScreen();
                else s.Window.TestCommand(parts[2]);
            }
            return;
        }
        if (cmd == "record") { await ToggleQuickRecordingAsync(); return; }
        if (cmd is "notif:on" or "notif:off")
        {
            _settings.PhoneNotificationsOn = cmd == "notif:on";
            _lastReadySerial = "—";   // fuerza a reevaluar
            OnReadyDeviceMaybeChanged();
            Log($"[prueba] notificaciones={_settings.PhoneNotificationsOn}");
            return;
        }
        if (cmd is "wheelswipe:on" or "wheelswipe:off")
        {
            _settings.WheelAsSwipe = cmd == "wheelswipe:on";
            RefreshWheelTargets();
            Log($"[prueba] rueda como deslizar={_settings.WheelAsSwipe} gancho={(_wheelHook != null)}");
            return;
        }
        if (cmd == "notifpoll" && TryGetReadySerial(out var nSerial))
        {
            Log($"[prueba] vigilante activo={_notifTimer.IsEnabled} serial={_notifSerial ?? "—"} ajuste={_settings.PhoneNotificationsOn}");
            try
            {
                var probe = new Services.PhoneNotifications(_adb);
                var first = await probe.PollAsync(nSerial);
                Log($"[prueba] lectura OK (nuevas en la 1ª lectura: {first.Count}, deben ser 0)");
            }
            catch (Exception ex) { Log("[prueba] error: " + ex); }
            return;
        }
        if (cmd == "camera") { OpenCameraWindow(); return; }
        if (cmd == "shell") { if (TryGetReadySerial(out var shs)) await OpenShellAsync(shs); return; }
        if (cmd == "shellclose") { CloseShell(closeApps: true); return; }
        if (cmd.StartsWith("shellclick:")) { await ShellItemClickedAsync(cmd[11..]); return; }
        if (cmd == "shelldesk") { _shell?.ShowDesktopToggle(); return; }
        if (cmd == "shellfs") { _shell?.ToggleFullScreen(); return; }
        if (cmd == "launcher") { _shell?.ToggleLauncher(); return; }
        if (cmd.StartsWith("shellstyle:")) { _shell?.SetStyle(cmd[11..]); return; }
        if (cmd.StartsWith("shellmode:")) { _deskApps.FirstOrDefault(d => d.Package == cmd[10..])?.Frame.RaiseTool("mode"); return; }
        if (cmd.StartsWith("shellmove:"))   // shellmove:paquete:x:y:w:h (en DIP del escritorio)
        {
            var p = cmd[10..].Split(":");
            var d = _deskApps.FirstOrDefault(x => x.Package == p[0]);
            if (d != null && _shell != null)
            {
                var a = _shell.AreaPx(); var s = _shell.Scale;
                d.Frame.SetBounds(a.X + (int)(int.Parse(p[1]) * s), a.Y + (int)(int.Parse(p[2]) * s), (int)(int.Parse(p[3]) * s), (int)(int.Parse(p[4]) * s));
            }
            return;
        }
        if (cmd == "shellstate")
        {
            Log($"[prueba] escritorio={_shell != null} estilo={_shell?.Style} fullscreen={_shell?.IsFullScreen} apps=" + string.Join(" | ", _deskApps.Select(a => { var b = a.Frame.GetBounds(); var c = a.Frame.ContentPixels(); return $"{a.Package}[{a.Mode}]{(a.Frame.IsMinimized ? "(min)" : ReferenceEquals(_shell?.ActiveFrame, a.Frame) ? "(act)" : "")}@{b.X},{b.Y} {b.W}x{b.H} contenido={c.W}x{c.H} display={a.DisplayId}"; })));
            return;
        }
        if (cmd == "camera:close") { _cameraWindow?.Close(); return; }
        if (cmd == "appsscroll" && _appsView?.Scroller is { } sv)   // desplaza la sección Apps y mide los cuadros de WPF
        {
            var times = new List<double>();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            double last = 0, dir = 1;
            void OnFrame(object? s, EventArgs e)
            {
                var now = watch.Elapsed.TotalMilliseconds;
                if (last > 0) times.Add(now - last);
                last = now;
                if (sv.VerticalOffset >= sv.ScrollableHeight - 1) dir = -1;
                else if (sv.VerticalOffset <= 0) dir = 1;
                sv.ScrollToVerticalOffset(sv.VerticalOffset + dir * 12);
            }
            System.Windows.Media.CompositionTarget.Rendering += OnFrame;
            await Task.Delay(4000);
            System.Windows.Media.CompositionTarget.Rendering -= OnFrame;
            times.Sort();
            var p95 = times.Count > 0 ? times[(int)(times.Count * 0.95)] : 0;
            Log($"[prueba] Apps desplazamiento: {times.Count / 4.0:N1} cuadros/s · p95 {p95:N1} ms · máx {(times.Count > 0 ? times[^1] : 0):N0} ms · >50 ms: {times.Count(x => x > 50)}");
            return;
        }
        if (cmd.StartsWith("wheelrun:"))   // wheelrun:<muescas>:<ms entre muescas>  (negativo = hacia abajo)
        {
            var parts = cmd.Split(':');
            int count = int.Parse(parts[1]), interval = int.Parse(parts[2]);
            var t = _wheelTargets.FirstOrDefault();
            if (t == null || !GetWindowRect(t.Child, out var r)) { Log("[prueba] sin destino de rueda"); return; }
            for (var i = 0; i < Math.Abs(count); i++)
            {
                HandleWheel(t, Math.Sign(count) * 120, false, (r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2, r);
                await Task.Delay(interval);
            }
            await Task.Delay(400);
            Log($"[prueba] giro de rueda: {count} muescas cada {interval} ms · {t.Swiper.Stats}");
            return;
        }
        if (cmd.StartsWith("wheel:"))   // wheel:+1 / wheel:-3  → simula muescas de la rueda sobre el centro del teléfono
        {
            var notches = int.Parse(cmd[6..]);
            var t = _wheelTargets.FirstOrDefault();
            if (t != null && GetWindowRect(t.Child, out var r))
                for (var i = 0; i < Math.Abs(notches); i++)
                    HandleWheel(t, Math.Sign(notches) * 120, false, (r.Left + r.Right) / 2, (r.Top + r.Bottom) / 2, r);
            Log($"[prueba] rueda {notches} (destinos: {_wheelTargets.Length})");
            return;
        }

        if (cmd.StartsWith("slider:") && _streamWindow != null)
        {
            // slider:40 → mueve la barra de volumen como si se arrastrara
            _streamWindow.VolumeSlider.Value = double.Parse(cmd[7..], System.Globalization.CultureInfo.InvariantCulture);
            return;
        }
        if (cmd.StartsWith("bright:") && _streamWindow != null)
        {
            // bright:40 → mueve la barra de brillo como si se arrastrara
            _streamWindow.BrightnessSlider.Value = double.Parse(cmd[7..], System.Globalization.CultureInfo.InvariantCulture);
            return;
        }
        if (cmd == "openapp") { _ = Safe(OpenCurrentAppInWindowAsync); return; }
        if (cmd.StartsWith("drop:"))
        {
            // drop:C:\ruta\archivo → igual que soltar el archivo en la ventana de transmisión
            await HandleDroppedFilesAsync([cmd[5..]]);
            return;
        }
        if (cmd.StartsWith("touchadd:"))
        {
            // touchadd:button,0.5,0.5,0x41  → agrega un control al editor abierto
            var p = cmd[9..].Split(',');
            _editOverlay?.Controls.Add(new Services.TouchControl
            {
                Type = p[0], X = double.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture),
                Y = double.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture),
                Key = p.Length > 3 ? Convert.ToInt32(p[3], 16) : 0,
                Keys = p[0] == "joystick" ? [0x57, 0x53, 0x41, 0x44] : [],
                Radius = p[0] == "button" ? 0.05 : 0.12,
            });
            _editOverlay?.Redraw();
            return;
        }
        if (cmd.StartsWith("key:") || cmd.StartsWith("input:"))
        {
            // input:0x41,down → simula una tecla/botón como si pasara por el gancho de teclado
            if (cmd.StartsWith("input:"))
            {
                var p = cmd[6..].Split(',');
                RouteInput(Convert.ToInt32(p[0], 16), p[1] == "down");
                return;
            }
        }
        await HandleStreamCommandAsync(cmd);
    }

    private void TestSaveEditor() => _editOverlay?.RaiseSave();
    private void TestCancelEditor() => _editOverlay?.RaiseCancel();

    private void TestLog(string line)
    {
        if (TestDir == null) return;
        try { File.AppendAllText(Path.Combine(TestDir, "log.txt"), line + Environment.NewLine); }
        catch { /* ignorar */ }
    }
}
