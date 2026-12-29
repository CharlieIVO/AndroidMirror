using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using AndroidMirror.Services;

namespace AndroidMirror;

/// <summary>
/// (v2.1) Una app del teléfono dentro del escritorio de Android Mirror: vive en una ventana interna (<see cref="AppFrame"/>)
/// y corre en su propia pantalla virtual del teléfono. En modo Tablet / PC la pantalla virtual mide lo mismo que la ventana
/// (1:1, imagen nítida) y se reacomoda al cambiar el tamaño; en modo Móvil se ve como en el teléfono.
/// </summary>
public sealed class DeskApp
{
    private readonly DesktopWindow _desk;
    private readonly AdbService _adb;
    private readonly AppSettings _settings;
    private readonly string _scrcpyExe, _adbExe, _serverFile;
    private readonly PhoneApp _app;
    private readonly Action<string> _log;
    private readonly (int W, int H) _phone;
    private readonly WheelSwiper _swiper;
    private readonly ScreenRecorder _recorder = new();
    private readonly DispatcherTimer _recTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private readonly DispatcherTimer _reflowTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private ScrcpySession? _session;
    private ScrcpyControlClient? _control;
    private string _mode;
    private bool _landscape, _closing, _reflowing, _noDecor, _retriedNoDecor;
    private (int W, int H, int Dpi) _custom;

    public AppFrame Frame { get; private set; } = null!;
    public string Package => _app.Package;
    public string Name => _app.Name;
    public string Serial { get; }
    public int DisplayId => _session?.VirtualDisplayId ?? 0;
    public string Mode => _mode;

    public event Action<string>? PhoneCommand;
    public event Action? Attached;
    public event Action? Closed;
    /// <summary>La ventana interna cambió (activa, minimizada, tamaño): el dock se vuelve a dibujar.</summary>
    public event Action? StateChanged;

    public DeskApp(DesktopWindow desk, AdbService adb, AppSettings settings, string serial, string scrcpyExe, string adbExe, string serverFile,
                   PhoneApp app, ImageSource icon, (int W, int H) phoneSize, int index, Action<string> log)
    {
        _desk = desk;
        _adb = adb;
        _settings = settings;
        Serial = serial;
        _scrcpyExe = scrcpyExe;
        _adbExe = adbExe;
        _serverFile = serverFile;
        _app = app;
        _log = log;
        _phone = phoneSize.W > 0 ? (Math.Min(phoneSize.W, phoneSize.H), Math.Max(phoneSize.W, phoneSize.H)) : (1080, 2400);
        _landscape = settings.AppWindowLandscape.TryGetValue(app.Package, out var l) && l;
        _noDecor = settings.AppVdNoDecorSerials.Contains(serial);
        _mode = settings.DesktopAppModes.TryGetValue(app.Package, out var m) && m is "phone" or "tablet" or "pc" ? m : "tablet";
        _swiper = new WheelSwiper(EnsureControlAsync);

        Frame = desk.AddFrame(app.Name, icon, InitialBounds(index));
        Frame.MinWidth = 320;
        Frame.MinHeight = 260;
        Frame.AddTool("back", "\uE72B", true, Loc.T("Atrás"), () => _ = BackAsync());
        Frame.AddTool("home", "\uE80F", true, Loc.T("Inicio de la app"), () => _ = HomeAsync());
        Frame.AddTool("mode", ModeLabel(_mode), false, Loc.T("Tamaño de la app: Móvil / Tablet / PC. En Tablet y PC la app se reacomoda al tamaño de la ventana."), () => _ = CycleModeAsync());
        Frame.AddTool("rotate", "\uE7AD", true, Loc.T("Girar: vertical / horizontal (modo Móvil)"), () => _ = RotateAsync());
        Frame.AddTool("shot", "\uE722", true, Loc.T("Captura de pantalla"), TakeScreenshot);
        Frame.AddTool("rec", "\uE7C8", true, Loc.T("Grabar video"), () => _ = ToggleRecordingAsync());
        Frame.CloseRequested += Close;
        Frame.MinimizeRequested += () => { Frame.Minimize(); _desk.ActivateTopmost(); StateChanged?.Invoke(); };
        Frame.Activated += () => StateChanged?.Invoke();
        Frame.BoundsChanged += () => { ScheduleReflow(); StateChanged?.Invoke(); };
        UpdatePhoneAspect();
        _reflowTimer.Tick += async (_, _) => { _reflowTimer.Stop(); await ReflowIfNeededAsync(); };
        _recTimer.Tick += (_, _) => Frame.SetToolContent("rec", _recorder.IsRecording ? "\uE71A" : "\uE7C8");
        _recorder.Ended += file => Frame.Dispatcher.BeginInvoke(() => RecordingFinished(file));
        Frame.SetWaitText(Loc.F("Abriendo {0}…", app.Name));
        _ = StartAsync();
    }

    public static string ModeLabel(string mode) => mode switch { "tablet" => Loc.T("Tablet"), "pc" => Loc.T("PC"), _ => Loc.T("Móvil") };

    // ---------------------------------------------------------------- Tamaños

    private (int X, int Y, int W, int H) InitialBounds(int index)
    {
        var s = _desk.Scale;
        var a = _desk.AreaPx();
        if (_settings.DesktopFrames.TryGetValue(_app.Package, out var f) && f.Length == 4)
        {
            var fw = Math.Min((int)(f[2] * s), a.W); var fh = Math.Min((int)(f[3] * s), a.H);
            return (Math.Clamp(a.X + (int)(f[0] * s), a.X - fw + 100, a.X + Math.Max(0, a.W - 100)), Math.Clamp(a.Y + (int)(f[1] * s), a.Y, a.Y + Math.Max(0, a.H - fh)), fw, fh);
        }
        var cascade = (int)((index % 8) * 34 * s);
        int w, h;
        if (_mode == "phone")
        {
            h = Math.Min((int)(760 * s), a.H - (int)(40 * s));
            w = (int)Math.Round(h * (double)PhoneSize().W / PhoneSize().H) + (int)(2 * AppFrame.BorderDip * s);
            h += (int)((AppFrame.TitleDip + AppFrame.BorderDip) * s);
        }
        else { w = Math.Min((int)((_mode == "pc" ? 1180 : 1040) * s), a.W - (int)(60 * s)); h = Math.Min((int)(700 * s), a.H - (int)(30 * s)); }
        // dentro del escritorio (nunca debajo del dock)
        var x = Math.Min(a.X + (int)(70 * s) + cascade, a.X + Math.Max(0, a.W - w));
        var y = Math.Min(a.Y + (int)(24 * s) + cascade, a.Y + Math.Max(0, a.H - h));
        return (x, y, w, h);
    }

    private (int W, int H, int Dpi) PhoneSize()
    {
        var w = 1080;
        var h = (int)Math.Round(_phone.H * (1080.0 / _phone.W) / 8) * 8;
        return _landscape ? (h, w, 420) : (w, h, 420);
    }

    /// <summary>Pantalla virtual igual (1:1) al área de la ventana: máx. 1920×1200, múltiplos de 8, densidad según el modo.</summary>
    private (int W, int H, int Dpi) ComputeCustom()
    {
        var (pw, ph) = Frame.ContentPixels();
        if (pw < 240 || ph < 240) return _custom.W > 0 ? _custom : (1280, 800, 200);
        var k = Math.Min(1.0, Math.Min(1920.0 / pw, 1200.0 / ph));
        var w = Math.Max(320, (int)Math.Round(pw * k / 8) * 8);
        var h = Math.Max(320, (int)Math.Round(ph * k / 8) * 8);
        // lado menor en dp: 600 (tablet) o 720 (PC, más contenido): con menos, Android usa el diseño de teléfono en una columna
        var dpi = Math.Clamp((int)Math.Round(Math.Min(w, h) * 160.0 / (_mode == "pc" ? 720 : 600)), 110, 320);
        return (w, h, dpi);
    }

    private (int W, int H, int Dpi) CurrentSize() => _mode != "phone" && _custom.W > 0 ? _custom : PhoneSize();

    private void UpdatePhoneAspect()
    {
        var s = CurrentSize();
        Frame.ContentAspect = _mode == "phone" ? (double)s.W / s.H : 0;
        Frame.SetToolContent("mode", ModeLabel(_mode));
    }

    // ---------------------------------------------------------------- Sesión de scrcpy

    private async Task StartAsync()
    {
        if (_mode != "phone") _custom = ComputeCustom();
        UpdatePhoneAspect();
        var ok = await LaunchAsync(first: true);
        if (!ok || _closing) return;
        Attached?.Invoke();
        if (_settings.WheelAsSwipe) _ = _swiper.WarmUpAsync();
    }

    /// <summary>Arranca scrcpy con el tamaño actual y lo muestra en la ventana. En un reacomodo la sesión anterior sigue visible hasta que la nueva está lista.</summary>
    private async Task<bool> LaunchAsync(bool first)
    {
        var (w, h, dpi) = CurrentSize();
        var old = _session;
        try
        {
            var session = ScrcpySession.Start(_scrcpyExe, _adbExe, new ScrcpyOptions
            {
                Serial = Serial,
                WindowTitle = $"{_app.Name} — Android Mirror desktop",
                BitRateMbps = _mode == "phone" ? 10 : 16,
                MaxFps = 60,
                MaxSize = Math.Min(1920, Math.Max(w, h)),   // 1:1 con la pantalla virtual: sin reescalado, imagen nítida
                KeyboardMode = "uhid",
                VideoCodec = "h264",
                Audio = false,
                StayAwake = false,
                StartOffscreen = true,
                NewDisplay = $"{w}x{h}/{dpi}",
                StartApp = _app.Package,
                KeepAppsOnClose = true,
                NoVdSystemDecorations = _noDecor,
            });
            _session = session;
            session.OutputReceived += line =>
            {
                if (line.Contains("ERROR", StringComparison.OrdinalIgnoreCase) || line.Contains("WARN", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("display", StringComparison.OrdinalIgnoreCase))
                    _log($"[{_app.Name}] {line}");
            };
            session.Exited += code => Frame.Dispatcher.BeginInvoke(() =>
            {
                if (!_closing && !_reflowing && ReferenceEquals(session, _session))
                {
                    _log(Loc.F("La ventana de {0} se cerró (código {1}).", _app.Name, code));
                    Close();
                }
            });
            var hwnd = await session.WaitForWindowAsync(TimeSpan.FromSeconds(25));
            if (_closing) { session.Stop(); return false; }
            if (hwnd == IntPtr.Zero)
            {
                session.Stop();
                _session = old;
                if (first) Frame.SetWaitText(Loc.F("No se pudo abrir {0} en una ventana.", _app.Name));
                return false;
            }
            for (var i = 0; i < 15 && session.VirtualDisplayId <= 0; i++) await Task.Delay(100);
            if (session.VirtualDisplayId <= 0)
            {
                session.Stop();
                _session = old;
                if (!_noDecor && !_retriedNoDecor)
                {
                    _retriedNoDecor = true;
                    _noDecor = true;
                    _log(Loc.T("⚠ El teléfono no creó la pantalla virtual; se reintenta en modo de compatibilidad…"));
                    await Task.Delay(600);
                    return await LaunchAsync(first);
                }
                _log(Loc.F("✖ {0}: el teléfono no permitió crear una pantalla virtual para la app.", _app.Name));
                if (first) Frame.SetWaitText(Loc.F("Este teléfono no permite abrir {0} en una ventana individual (no se pudo crear la pantalla virtual). La app quedó abierta en el teléfono: úsala desde la transmisión principal.", _app.Name));
                return false;
            }
            if (_noDecor && _settings.AppVdNoDecorSerials.Add(Serial)) _settings.Save();
            await Frame.AttachAsync(hwnd);   // suelta la imagen anterior, si la había
            if (_control != null) { _ = _control.DisposeAsync(); _control = null; }
            if (old != null) { try { old.Stop(); } catch { /* ya terminó */ } }
            _log(Loc.F("🪟 {0} abierta en su propia ventana (pantalla virtual {1}).", _app.Name, session.VirtualDisplayId));
            return true;
        }
        catch (Exception ex)
        {
            if (first) Frame.SetWaitText(ex.Message); else _log($"[{_app.Name}] {ex.Message}");
            return false;
        }
    }

    private void ScheduleReflow()
    {
        if (_mode == "phone" || _closing) return;
        _reflowTimer.Stop();
        _reflowTimer.Start();
    }

    /// <summary>Si el área de la ventana cambió lo suficiente, la pantalla virtual se vuelve a crear con el tamaño nuevo (sin dejar la ventana en blanco).</summary>
    private async Task ReflowIfNeededAsync()
    {
        if (_mode == "phone" || _closing || _reflowing || Frame.IsMinimized || _session == null) return;
        if (System.Windows.Input.Mouse.LeftButton == System.Windows.Input.MouseButtonState.Pressed) { _reflowTimer.Start(); return; }   // aún arrastrando
        var c = ComputeCustom();
        if (Math.Abs(c.W - _custom.W) <= Math.Max(16, _custom.W * 0.05) && Math.Abs(c.H - _custom.H) <= Math.Max(16, _custom.H * 0.05)) return;
        _reflowing = true;
        try
        {
            Frame.ShowToast(Loc.T("Reajustando la app al nuevo tamaño…"), 4);
            _custom = c;
            await LaunchAsync(first: false);
        }
        finally { _reflowing = false; }
        // si mientras tanto volvió a cambiar el tamaño, otra pasada
        var again = ComputeCustom();
        if (!_closing && (Math.Abs(again.W - _custom.W) > Math.Max(16, _custom.W * 0.05) || Math.Abs(again.H - _custom.H) > Math.Max(16, _custom.H * 0.05)))
            ScheduleReflow();
    }

    private async Task RestartAsync()
    {
        _reflowing = true;
        try { await LaunchAsync(first: false); }
        finally { _reflowing = false; }
    }

    private void StopSession()
    {
        _swiper.Cancel();
        if (_control != null) { _ = _control.DisposeAsync(); _control = null; }
        try { _session?.Stop(); } catch { /* ignorar */ }
        _session = null;
    }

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
        Frame.ScreenChild == IntPtr.Zero || DisplayId <= 0 || Frame.IsMinimized
            ? null
            : new MainWindow.WheelTarget
            {
                Top = _desk.Handle,
                Child = Frame.ScreenChild,
                Swiper = _swiper,
                DeviceSize = () => { var (w, h, _) = CurrentSize(); return (w, h); },
                StrictHit = true,
            };

    // ---------------------------------------------------------------- Herramientas de la ventana

    private async Task BackAsync()
    {
        if (DisplayId > 0) await _adb.KeyEventAsync(Serial, 4, DisplayId);
    }

    private async Task HomeAsync()
    {
        if (await EnsureControlAsync() is { } c) c.StartApp("+" + _app.Package);   // "+" = reiniciar desde el inicio
        else await RestartAsync();
    }

    private async Task CycleModeAsync()
    {
        _mode = _mode switch { "phone" => "tablet", "tablet" => "pc", _ => "phone" };
        _settings.DesktopAppModes[_app.Package] = _mode;
        _settings.Save();
        Frame.RestoreFromMaximize();
        if (_mode == "phone")
        {
            // ventana con la proporción del teléfono (misma altura que tenía)
            var b = Frame.GetBounds();
            var p = PhoneSize();
            var chrome = Frame.OuterFor(0, 0);
            var contentH = b.H - chrome.H;
            var (ow, oh) = Frame.OuterFor((int)Math.Round(contentH * (double)p.W / p.H), contentH);
            Frame.SetBounds(b.X, b.Y, ow, oh, notify: false);
        }
        else
        {
            var b = Frame.GetBounds();
            var s = _desk.Scale;
            var (ow, oh) = Frame.OuterFor((int)((_mode == "pc" ? 1100 : 960) * s), (int)(640 * s));
            Frame.SetBounds(b.X, b.Y, Math.Max(b.W, ow), Math.Max(b.H, oh), notify: false);
            _custom = ComputeCustom();
        }
        UpdatePhoneAspect();
        Frame.ShowToast(Loc.F("Tamaño de la app: {0}", ModeLabel(_mode)));
        await RestartAsync();
        StateChanged?.Invoke();
    }

    private async Task RotateAsync()
    {
        if (_mode != "phone") { Frame.ShowToast(Loc.T("En modo Tablet / PC la app se reacomoda sola: cambia el tamaño de la ventana")); return; }
        _landscape = !_landscape;
        _settings.AppWindowLandscape[_app.Package] = _landscape;
        _settings.Save();
        var b = Frame.GetBounds();
        var p = PhoneSize();
        var chrome = Frame.OuterFor(0, 0);
        var contentH = b.H - chrome.H;   // misma altura; el ancho sigue la proporción nueva (vertical u horizontal)
        var (ow, oh) = Frame.OuterFor((int)Math.Round(contentH * (double)p.W / p.H), contentH);
        Frame.SetBounds(b.X, b.Y, ow, oh, notify: false);
        UpdatePhoneAspect();
        await RestartAsync();
        StateChanged?.Invoke();
    }

    private void TakeScreenshot()
    {
        var child = Frame.ScreenChild;
        if (child == IntPtr.Zero || !NativeRect.TryGet(child, out var r)) return;
        var (w, h, _) = CurrentSize();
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
        Frame.ShowToast(Loc.T("📸 Captura guardada en Imágenes\\AndroidMirror"));
        _log(Loc.F("📸 Captura de {0}: {1}", _app.Name, file));
    }

    private async Task ToggleRecordingAsync()
    {
        if (_recorder.IsRecording)
        {
            _recTimer.Stop();
            Frame.ShowToast(Loc.T("Guardando el video…"));
            RecordingFinished(await _recorder.StopAsync());
            return;
        }
        if (DisplayId <= 0) return;
        _recorder.Start(_scrcpyExe, _adbExe, Serial, DisplayId, _app.Name, _log);
        Frame.SetToolContent("rec", "\uE71A");
        _recTimer.Start();
        Frame.ShowToast(Loc.T("⏺ Grabando · clic en ⏺ otra vez para terminar"));
    }

    private void RecordingFinished(string? file)
    {
        _recTimer.Stop();
        Frame.SetToolContent("rec", "\uE7C8");
        if (file != null)
        {
            Frame.ShowToast(Loc.F("🎬 Video guardado: {0}", Path.GetFileName(file)), 4);
            _log(Loc.F("🎬 Video guardado en {0}", file));
        }
        else if (!_closing) Frame.ShowToast(Loc.T("No se pudo guardar el video."));
    }

    public void UpdateTitleBarStyle(string style) => Frame.SetStyle(style);

    // ---------------------------------------------------------------- Cierre

    /// <summary>Cierra la ventana: la app regresa a la pantalla del teléfono (no se cierra).</summary>
    public async void Close()
    {
        if (_closing) return;
        _closing = true;
        _reflowTimer.Stop();
        try
        {
            if (_recorder.IsRecording)
            {
                _recTimer.Stop();
                try { RecordingFinished(await _recorder.StopAsync()); } catch { /* ignorar */ }
            }
            // posición y tamaño (en DIP, relativos al escritorio) para la próxima vez
            var a = _desk.AreaPx();
            var b = Frame.NormalBounds;
            var s = _desk.Scale;
            _settings.DesktopFrames[_app.Package] = [(int)((b.X - a.X) / s), (int)((b.Y - a.Y) / s), (int)(b.W / s), (int)(b.H / s)];
            _settings.Save();
            // desacoplar la ventana de scrcpy ANTES de detenerlo (si no, scrcpy queda colgado esperando que Windows libere el HWND)
            try { Frame.Screen.Detach(); } catch { /* ya liberada */ }
            StopSession();
            _desk.RemoveFrame(Frame);
        }
        catch (Exception ex) { _log($"[DeskApp.Close] error: {ex.Message}"); }
        Closed?.Invoke();
    }
}
