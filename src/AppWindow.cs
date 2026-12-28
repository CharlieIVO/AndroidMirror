using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AndroidMirror.Services;

namespace AndroidMirror;

/// <summary>
/// Una app del teléfono en su propia ventana de Windows (título e ícono de la app en la barra de tareas).
/// Usa la misma ventana que la transmisión, en "modo app": paneles solo con lo útil y modo inmersivo.
/// Corre en una pantalla virtual propia del teléfono; al cerrar, la app regresa a la pantalla del teléfono.
/// </summary>
public sealed class AppSession
{
    private readonly AdbService _adb;
    private readonly AppSettings _settings;
    private readonly string _scrcpyExe, _adbExe, _serverFile;
    private readonly PhoneApp _app;
    private readonly Action<string> _log;
    private readonly (int W, int H) _phone;   // resolución del teléfono en vertical
    private readonly int _maxSize;            // (v1.8.1) lado largo del video, como el perfil del teléfono
    private ScrcpySession? _session;
    private ScrcpyControlClient? _control;
    private readonly WheelSwiper _swiper;
    private readonly ScreenRecorder _recorder = new();
    private readonly DispatcherTimer _recTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _landscape, _restarting, _closing;

    public StreamWindow Window { get; }
    public string Package => _app.Package;
    public string Name => _app.Name;
    /// <summary>(v2.0) Abierta desde el escritorio: con barra de título y una barra de herramientas, sin paneles ni modo inmersivo.</summary>
    public bool DesktopStyle { get; init; }
    public string Serial { get; }
    public int DisplayId => _session?.VirtualDisplayId ?? 0;

    /// <summary>Comandos del teléfono completo (volumen, música, pantalla, ayuda, apps): los atiende la ventana principal.</summary>
    public event Action<string>? PhoneCommand;
    public event Action<int>? VolumeRequested;
    public event Action? Attached;
    public event Action? Closed;

    public AppSession(AdbService adb, AppSettings settings, string serial, string scrcpyExe, string adbExe, string serverFile,
                      PhoneApp app, ImageSource icon, (int W, int H) phoneSize, int maxSize, Action<string> log)
    {
        _adb = adb;
        _settings = settings;
        Serial = serial;
        _scrcpyExe = scrcpyExe;
        _adbExe = adbExe;
        _serverFile = serverFile;
        _app = app;
        _log = log;
        _maxSize = maxSize;
        _phone = phoneSize.W > 0 ? (Math.Min(phoneSize.W, phoneSize.H), Math.Max(phoneSize.W, phoneSize.H)) : (1080, 2400);
        _landscape = settings.AppWindowLandscape.TryGetValue(app.Package, out var l) && l;
        _noDecor = settings.AppVdNoDecorSerials.Contains(serial);
        _mode = settings.AppWindowModes.TryGetValue(app.Package, out var savedMode) && savedMode is "tablet" or "pc" ? savedMode : "phone";
        _swiper = new WheelSwiper(EnsureControlAsync);

        var win = new StreamWindow();
        Window = win;
        win.ConfigureForApp(app.Name, icon);
        win.ContentAspect = 1.0 / Ratio();
        win.SetPanels(settings.AppLeftPanel, settings.AppRightPanel, settings.AppBottomPanel);
        // (v1.8.2) Ventana sin bordes recordada por app (antes de mostrarla y de conectar los eventos)
        if (settings.AppsBorderless.Contains(app.Package)) win.SetBorderless(true, announce: false);
        win.BorderlessChanged += on =>
        {
            if (on) _settings.AppsBorderless.Add(_app.Package);
            else _settings.AppsBorderless.Remove(_app.Package);
            _settings.Save();
        };
        win.PanelsChanged += (left, right, bottom) =>
        {
            _settings.AppLeftPanel = left;
            _settings.AppRightPanel = right;
            _settings.AppBottomPanel = bottom;
            _settings.Save();
        };

        // (v1.8.2) Propagar brillo hacia la ventana principal para que se guarde en settings
        win.BrightnessChanged += value =>
        {
            _settings.Brightness = value;
            _settings.Save();
        };
        win.CommandRequested += cmd => _ = HandleAsync(cmd);
        win.SetModeLabel(ModeLabel(_mode));
        // Tablet / PC: al terminar de cambiar el tamaño de la ventana la app se reacomoda (la pantalla virtual toma el nuevo tamaño)
        _resizeTimer.Tick += async (_, _) =>
        {
            _resizeTimer.Stop();
            if (_mode == "phone" || _closing || _restarting || win.IsFullScreen) return;
            if (System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed) { _resizeTimer.Start(); return; }   // aún arrastrando el borde
            var c = ComputeCustom();
            if (Math.Abs(c.W - _custom.W) > _custom.W * 0.10 || Math.Abs(c.H - _custom.H) > _custom.H * 0.10)
            {
                _custom = c;
                win.ContentAspect = (double)c.W / c.H;
                await RestartAsync();
            }
        };
        win.SizeChanged += (_, _) => { if (_mode != "phone" && win.IsLoaded) { _resizeTimer.Stop(); _resizeTimer.Start(); } };
        win.VolumeRequested += v => VolumeRequested?.Invoke(v);
        win.FilesDropped += files => _ = SendFilesAsync(files);
        var placed = settings.AppWindowPlacementsV18.TryGetValue(app.Package, out var placement);
        if (!placed) win.FitToPhone(Ratio());
        win.SourceInitialized += (_, _) => { if (placed) WindowPlacementHelper.Restore(win, placement); };
        win.Loaded += async (_, _) =>
        {
            // (v1.8.1) Inmersivo por defecto (salvo que esa app la hayas dejado con paneles). Se aplica cuando la
            // ventana ya terminó de acomodarse (la posición guardada se aplica en dos pasadas; si no, la deshacía).
            if (DesktopStyle) win.SetDesktopStyle(true);
            // (v1.9.1) Siempre abre en inmersivo (el modo con paneles es solo temporal: doble clic en • • •)
            else
            {
                var announce = _settings.ImmersiveHintCount < 3;
                if (announce) { _settings.ImmersiveHintCount++; _settings.Save(); }
                // si la posición guardada ya era la del modo inmersivo, no se vuelve a achicar la ventana
                var keep = placed && _settings.AppPlacementIsImmersive.Contains(_app.Package);
                _ = win.Dispatcher.BeginInvoke(() => win.SetImmersive(true, announce, keepWindowSize: keep),
                    System.Windows.Threading.DispatcherPriority.ContextIdle);
            }
            await StartAsync();
        };
        _recTimer.Tick += (_, _) => Window.SetRecording(_recorder.IsRecording, _recorder.Elapsed);
        _recorder.Ended += file => Window.Dispatcher.BeginInvoke(() => RecordingFinished(file));
    }

    public void Show()
    {
        Window.Show();
        Window.Activate();
    }

    private double Ratio()
    {
        var (w, h, _) = DisplaySize();
        return (double)h / w;
    }

    /// <summary>Tamaño de la pantalla virtual: ancho 1080 en vertical (las apps se ven como en el teléfono).</summary>
    // (v2.0) Modo de la ventana: phone = pantalla de 1080 px de ancho escalada a la ventana; tablet / pc = la pantalla virtual
    // toma el tamaño de la ventana y la app se reacomoda (diseño de tablet / escritorio al agrandarla)
    private string _mode = "phone";
    private (int W, int H, int Dpi) _custom;
    private readonly System.Windows.Threading.DispatcherTimer _resizeTimer = new() { Interval = TimeSpan.FromMilliseconds(900) };

    public static string ModeLabel(string mode) => mode switch { "tablet" => Loc.T("Tablet"), "pc" => Loc.T("PC"), _ => Loc.T("Móvil") };

    /// <summary>Tamaño de la pantalla virtual según el tamaño actual de la ventana (múltiplos de 8, máx. 1920×1200) y su densidad.</summary>
    private (int W, int H, int Dpi) ComputeCustom()
    {
        var (pw, ph) = Window.ScreenAreaPixels();
        if (pw < 240 || ph < 240) return _custom.W > 0 ? _custom : (1280, 800, 200);
        var k = Math.Min(1.0, Math.Min(1920.0 / pw, 1200.0 / ph));
        var w = Math.Max(320, (int)Math.Round(pw * k / 8) * 8);
        var h = Math.Max(320, (int)Math.Round(ph * k / 8) * 8);
        // lado menor en dp: 480 (tablet) o 600 (PC, más contenido) para que Android use su diseño grande sin texto diminuto
        var dpi = Math.Clamp((int)Math.Round(Math.Min(w, h) * 160.0 / (_mode == "pc" ? 600 : 480)), 120, 320);
        return (w, h, dpi);
    }

    private (int W, int H, int Dpi) DisplaySize()
    {
        if (_mode != "phone" && _custom.W > 0) return _custom;
        var w = 1080;
        var h = (int)Math.Round(_phone.H * (1080.0 / _phone.W) / 8) * 8;
        return _landscape ? (h, w, 420) : (w, h, 420);
    }

    private bool _noDecor, _retriedNoDecor;
    private int _testNoVdAttempts;

    /// <summary>Solo pruebas (variable ANDROIDMIRROR_TEST_NOVD): simula un teléfono que no crea la pantalla virtual.</summary>
    private bool TestNoVirtualDisplay()
    {
        var v = Environment.GetEnvironmentVariable("ANDROIDMIRROR_TEST_NOVD");
        if (string.IsNullOrEmpty(v)) return false;
        _testNoVdAttempts++;
        return v == "2" || _testNoVdAttempts == 1;
    }

    private async Task StartAsync()
    {
        if (_mode != "phone") _custom = ComputeCustom();
        var (w, h, dpi) = DisplaySize();
        Window.ContentAspect = (double)w / h;
        try
        {
            var session = ScrcpySession.Start(_scrcpyExe, _adbExe, new ScrcpyOptions
            {
                Serial = Serial,
                WindowTitle = $"{_app.Name} — Android Mirror app",
                BitRateMbps = 8,
                MaxFps = 60,
                // la app conserva su diseño (pantalla de 1080 de ancho) pero el video viaja a la resolución del perfil:
                // mucho menos trabajo para el teléfono y para la PC (en v1.8.0 iba a 1080x2400)
                MaxSize = _maxSize,
                KeyboardMode = "uhid",
                VideoCodec = "h264",
                Audio = false,
                // "mantener despierto" lo maneja la transmisión principal (si no, al cerrar una ventana se restauraría para todas)
                StayAwake = false,
                StartOffscreen = true,
                // (v1.9.2) pruebas: ANDROIDMIRROR_TEST_NOVD=1 simula un teléfono que no crea la pantalla virtual (solo el 1.er intento); =2 siempre
                NewDisplay = TestNoVirtualDisplay() ? null : $"{w}x{h}/{dpi}",
                StartApp = _app.Package,
                KeepAppsOnClose = true,
                NoVdSystemDecorations = _noDecor,
            });
            _session = session;
            session.OutputReceived += line =>
            {
                // (v1.9.2) también los avisos (WARN) y lo relacionado con la pantalla virtual: sirven para diagnosticar teléfonos nuevos
                if (line.Contains("ERROR", StringComparison.OrdinalIgnoreCase) || line.Contains("WARN", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("display", StringComparison.OrdinalIgnoreCase))
                    _log($"[{_app.Name}] {line}");
            };
            session.Exited += code => Window.Dispatcher.BeginInvoke(() =>
            {
                if (!_closing && !_restarting && ReferenceEquals(session, _session))
                {
                    _log(Loc.F("La ventana de {0} se cerró (código {1}).", _app.Name, code));
                    Close();
                }
            });
            var hwnd = await session.WaitForWindowAsync(TimeSpan.FromSeconds(25));
            if (hwnd == IntPtr.Zero)
            {
                Window.SetWaitText(Loc.F("No se pudo abrir {0} en una ventana.", _app.Name));
                return;
            }
            // (v1.9.2) ¿Se creó de verdad la pantalla virtual? Si no (p. ej. algunos Samsung), scrcpy duplica la pantalla
            // principal y la "ventana de la app" dejaría navegar por todo el teléfono. Se reintenta sin decoraciones
            // del sistema y, si tampoco, se avisa en vez de mostrar el teléfono completo.
            for (var i = 0; i < 15 && session.VirtualDisplayId <= 0; i++) await Task.Delay(100);
            if (session.VirtualDisplayId <= 0)
            {
                StopSession();
                if (!_noDecor && !_retriedNoDecor)
                {
                    _retriedNoDecor = true;
                    _noDecor = true;
                    _log(Loc.T("⚠ El teléfono no creó la pantalla virtual; se reintenta en modo de compatibilidad…"));
                    await Task.Delay(600);
                    await StartAsync();
                    return;
                }
                _log(Loc.F("✖ {0}: el teléfono no permitió crear una pantalla virtual para la app.", _app.Name));
                Window.SetWaitText(Loc.F("Este teléfono no permite abrir {0} en una ventana individual (no se pudo crear la pantalla virtual). La app quedó abierta en el teléfono: úsala desde la transmisión principal.", _app.Name));
                return;
            }
            if (_noDecor && _settings.AppVdNoDecorSerials.Add(Serial)) _settings.Save();   // recordar que este teléfono lo necesita
            await Window.AttachAsync(hwnd);
            _log(Loc.F("🪟 {0} abierta en su propia ventana (pantalla virtual {1}).", _app.Name, session.VirtualDisplayId));
            Attached?.Invoke();
            if (_settings.WheelAsSwipe) _ = _swiper.WarmUpAsync();   // la rueda responde desde la primera muesca
        }
        catch (Exception ex)
        {
            Window.SetWaitText(ex.Message);
        }
    }

    private async Task RestartAsync()
    {
        _restarting = true;
        StopSession();
        await Task.Delay(600);
        _restarting = false;
        await StartAsync();
    }

    private void StopSession()
    {
        _swiper.Cancel();
        if (_control != null) { _ = _control.DisposeAsync(); _control = null; }
        try { _session?.Stop(); } catch { /* ignorar */ }
        _session = null;
    }

    /// <summary>Conexión de control a la pantalla virtual de esta app (rueda = deslizar, volver al inicio de la app).</summary>
    private async Task<ScrcpyControlClient?> EnsureControlAsync()
    {
        if (_control is { IsConnected: true }) return _control;
        if (DisplayId <= 0) return null;
        var c = new ScrcpyControlClient(_adb, Serial, _serverFile, _log) { DisplayId = DisplayId };
        try
        {
            await c.ConnectAsync();
            _control = c;
            return c;
        }
        catch (Exception ex)
        {
            _log(Loc.F("No se pudo abrir la conexión de control: {0}", ex.Message));
            await c.DisposeAsync();
            return null;
        }
    }

    internal MainWindow.WheelTarget? GetWheelTarget() =>
        Window.ScreenChild == IntPtr.Zero || DisplayId <= 0
            ? null
            : new MainWindow.WheelTarget
            {
                Top = Window.Handle,
                Child = Window.ScreenChild,
                Swiper = _swiper,
                DeviceSize = () => { var (w, h, _) = DisplaySize(); return (w, h); },
            };

    public void UpdateStatus(PhoneStatus s) => Window.UpdateStatus(s);

    // ---------------------------------------------------------------- Comandos de los paneles
    private async Task HandleAsync(string cmd)
    {
        try
        {
            switch (cmd)
            {
                case "stop":
                    Close();
                    return;
                case "focus":
                    Window.FocusScreen();
                    return;
                case "key:4":   // Atrás dentro de la app
                    if (DisplayId > 0) await _adb.KeyEventAsync(Serial, 4, DisplayId);
                    return;
                case "key:3":   // ○ = volver al inicio de la app
                    if (await EnsureControlAsync() is { } c) c.StartApp("+" + _app.Package);   // "+" = reiniciar desde el inicio
                    else await RestartAsync();
                    return;
                case "key:187":   // □ = abrir otra app
                    PhoneCommand?.Invoke("apps");
                    return;
                case "deskmode":
                    _mode = _mode switch { "phone" => "tablet", "tablet" => "pc", _ => "phone" };
                    _settings.AppWindowModes[_app.Package] = _mode;
                    _settings.Save();
                    Window.SetModeLabel(ModeLabel(_mode));
                    var normal = !Window.IsFullScreen && Window.WindowState == WindowState.Normal;
                    if (_mode == "phone")
                    {
                        Window.ContentAspect = 1.0 / Ratio();
                        if (normal) Window.RotateKeepingMonitor(Ratio());
                    }
                    else if (normal) Window.SetScreenAreaPixels(_mode == "pc" ? 1280 : 1100, _mode == "pc" ? 800 : 700);
                    if (_mode != "phone") { _custom = ComputeCustom(); Window.ContentAspect = (double)_custom.W / _custom.H; }
                    Window.ShowToast(Loc.F("Tamaño de la app: {0}", ModeLabel(_mode)));
                    await RestartAsync();
                    return;
                case "rotate":
                    if (_mode != "phone") { Window.ShowToast(Loc.T("En modo Tablet / PC la app se reacomoda sola: cambia el tamaño de la ventana")); return; }
                    _landscape = !_landscape;
                    _settings.AppWindowLandscape[_app.Package] = _landscape;
                    _settings.Save();
                    Window.ContentAspect = 1.0 / Ratio();
                    if (!Window.IsFullScreen && Window.WindowState == WindowState.Normal) Window.RotateKeepingMonitor(Ratio());
                    await RestartAsync();
                    return;
                case "screenshot":
                    TakeScreenshot();
                    return;
                case "record":
                    await ToggleRecordingAsync();
                    return;
                default:
                    PhoneCommand?.Invoke(cmd);   // volumen, música, pantalla, ayuda, apps…
                    return;
            }
        }
        catch (Exception ex)
        {
            _log($"[{_app.Name}] {ex.Message}");
        }
    }

    /// <summary>Captura de lo que muestra la ventana de la app (Imágenes\AndroidMirror).</summary>
    private void TakeScreenshot()
    {
        var child = Window.ScreenChild;
        if (child == IntPtr.Zero || !NativeRect.TryGet(child, out var r)) return;
        var (w, h, _) = DisplaySize();
        // solo la imagen de la app (sin las barras negras de los lados)
        var scale = Math.Min((double)r.Width / w, (double)r.Height / h);
        var iw = (int)(w * scale);
        var ih = (int)(h * scale);
        var x = r.Left + (r.Width - iw) / 2;
        var y = r.Top + (r.Height - ih) / 2;
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "AndroidMirror");
        Directory.CreateDirectory(folder);
        var safe = string.Concat(_app.Name.Split(Path.GetInvalidFileNameChars()));
        var file = Path.Combine(folder, $"{safe}_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png");
        using (var bmp = new System.Drawing.Bitmap(iw, ih))
        {
            using (var g = System.Drawing.Graphics.FromImage(bmp))
                g.CopyFromScreen(x, y, 0, 0, new System.Drawing.Size(iw, ih));
            bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        }
        Window.ShowToast(Loc.T("📸 Captura guardada en Imágenes\\AndroidMirror"));
        _log(Loc.F("📸 Captura de {0}: {1}", _app.Name, file));
    }

    private async Task ToggleRecordingAsync()
    {
        if (_recorder.IsRecording)
        {
            _recTimer.Stop();
            Window.SetRecording(false, TimeSpan.Zero);
            Window.ShowToast(Loc.T("Guardando el video…"));
            RecordingFinished(await _recorder.StopAsync());
            return;
        }
        if (DisplayId <= 0) return;
        _recorder.Start(_scrcpyExe, _adbExe, Serial, DisplayId, _app.Name, _log);
        Window.SetRecording(true, TimeSpan.Zero);
        _recTimer.Start();
        Window.ShowToast(Loc.T("⏺ Grabando · clic en ⏺ otra vez para terminar"));
    }

    private void RecordingFinished(string? file)
    {
        _recTimer.Stop();
        Window.SetRecording(false, TimeSpan.Zero);
        if (file != null)
        {
            Window.ShowToast(Loc.F("🎬 Video guardado: {0}", Path.GetFileName(file)), 4);
            _log(Loc.F("🎬 Video guardado en {0}", file));
        }
        else if (!_closing) Window.ShowToast(Loc.T("No se pudo guardar el video."));
    }

    private async Task SendFilesAsync(string[] files)
    {
        foreach (var f in files)
        {
            var r = await new PhoneFiles(_adb).PushAsync(Serial, f, "/sdcard/Download");
            _log(r.Ok ? Loc.F("📤 {0} enviado a Descargas del teléfono.", Path.GetFileName(f)) : r.Output);
        }
        Window.ShowToast(Loc.T("Archivos enviados a Descargas del teléfono"));
    }

    /// <summary>Cierra la ventana: la app regresa a la pantalla del teléfono (no se cierra).</summary>
    public async void Close()
    {
        if (_closing) return;
        _closing = true;
        try
        {
            if (_recorder.IsRecording)
            {
                _recTimer.Stop();
                try { RecordingFinished(await _recorder.StopAsync()); } catch { /* ignorar */ }
            }
            _resizeTimer.Stop();
            if (Window.IsFullScreen) Window.ToggleFullScreen();
            if (WindowPlacementHelper.Capture(Window) is { } p)
            {
                _settings.AppWindowPlacementsV18[_app.Package] = p;
                if (Window.IsImmersive) _settings.AppPlacementIsImmersive.Add(_app.Package);
                else _settings.AppPlacementIsImmersive.Remove(_app.Package);
                _settings.Save();
            }
            // (v1.8.2) Desacoplar la ventana Win32 ANTES de detener scrcpy:
            // si la ventana hija sigue ligada al contenedor cuando se destruye,
            // scrcpy queda colgado esperando a que Windows libere el HWND y la PC se relentiza.
            try { Window.DetachScreen(); } catch { /* ya se liberó */ }
            StopSession();
            Window.AllowClose = true;
            Window.Close();
            Closed?.Invoke();
        }
        catch (Exception ex)
        {
            _log($"[AppSession.Close] error: {ex.Message}");
            try { Window.AllowClose = true; Window.Close(); } catch { }
            Closed?.Invoke();
        }
    }
}

/// <summary>Rectángulo de una ventana en píxeles físicos.</summary>
internal static class NativeRect
{
    public readonly record struct R(int Left, int Top, int Width, int Height);

    public static bool TryGet(IntPtr hwnd, out R r)
    {
        if (GetWindowRect(hwnd, out var n)) { r = new R(n.L, n.T, n.R - n.L, n.B - n.T); return true; }
        r = default;
        return false;
    }

    private struct RECT { public int L, T, R, B; }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
}
