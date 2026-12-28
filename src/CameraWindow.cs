using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media.Imaging;
using AndroidMirror.Controls;
using AndroidMirror.Services;

namespace AndroidMirror;

/// <summary>
/// La cámara del teléfono en una ventana (para mostrar piezas, documentos, etc.).
/// Trasera/frontal, girar, tomar foto (PNG en Imágenes\AndroidMirror) y siempre visible.
/// </summary>
public sealed class CameraWindow : Window
{
    private readonly AppSettings _settings;
    private readonly string _serial, _model, _scrcpyExe, _adbExe;
    private readonly Action<string> _log;
    private readonly ExternalWindowHost _host = new();
    private readonly TextBlock _wait = new();
    private readonly Button _facingButton = new();
    private ScrcpySession? _session;
    private int _orientation;
    private bool _closing, _restarting;

    /// <summary>Giro inicial que deja la imagen derecha en el Xiaomi 14 Ultra (frontal 270°, trasera 90°); se recuerda lo que elijas.</summary>
    private static int DefaultOrientation(string facing) => facing == "front" ? 270 : 90;

    public string Serial => _serial;

    public CameraWindow(AppSettings settings, string serial, string model, string scrcpyExe, string adbExe, Action<string> log)
    {
        _settings = settings;
        _serial = serial;
        _model = model;
        _scrcpyExe = scrcpyExe;
        _adbExe = adbExe;
        _log = log;
        _orientation = settings.CameraOrientation.TryGetValue(settings.CameraFacing, out var savedOrientation) ? savedOrientation : DefaultOrientation(settings.CameraFacing);
        Title = Loc.F("Cámara — {0}", model);
        Width = 960;
        Height = 620;
        MinWidth = 420;
        MinHeight = 320;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ThemeManager.Attach(this);
        SetResourceReference(BackgroundProperty, "AmStreamBg");
        try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/app.ico")); } catch { /* sin ícono */ }

        var root = new DockPanel();
        var bar = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(8, 6, 8, 6) };
        _facingButton.Style = (Style)Application.Current.Resources["LinkButton"];
        _facingButton.Margin = new Thickness(0, 0, 14, 0);
        _facingButton.Click += async (_, _) =>
        {
            _settings.CameraFacing = _settings.CameraFacing == "front" ? "back" : "front";
            _orientation = _settings.CameraOrientation.TryGetValue(_settings.CameraFacing, out var o) ? o : DefaultOrientation(_settings.CameraFacing);
            _settings.Save();
            await RestartAsync();
        };
        bar.Children.Add(_facingButton);
        bar.Children.Add(Tool("\uE7AD", Loc.T("Girar la imagen"), async () =>
        {
            _orientation = (_orientation + 90) % 360;
            _settings.CameraOrientation[_settings.CameraFacing] = _orientation;   // se recuerda para la próxima vez
            _settings.Save();
            await RestartAsync();
        }));
        bar.Children.Add(Tool("\uE722", Loc.T("Tomar foto (Imágenes\\AndroidMirror)"), () => { TakePhoto(); return Task.CompletedTask; }));
        var pin = new ToggleButton { Content = "\uE718", ToolTip = Loc.T("Siempre visible"), Style = (Style)Application.Current.Resources["IconButton"] };
        pin.Click += (_, _) => Topmost = pin.IsChecked == true;
        bar.Children.Add(pin);
        DockPanel.SetDock(bar, Dock.Top);
        root.Children.Add(bar);

        var area = new Grid { Margin = new Thickness(6, 0, 6, 6) };
        _wait.HorizontalAlignment = HorizontalAlignment.Center;
        _wait.VerticalAlignment = VerticalAlignment.Center;
        _wait.TextWrapping = TextWrapping.Wrap;
        _wait.TextAlignment = TextAlignment.Center;
        _wait.SetResourceReference(TextBlock.ForegroundProperty, "AmText2");
        area.Children.Add(_wait);
        area.Children.Add(_host);
        root.Children.Add(area);
        Content = root;
        UpdateFacingText();

        SourceInitialized += (_, _) => WindowPlacementHelper.Restore(this, _settings.CameraPlacement);
        Loaded += async (_, _) => await StartAsync();
        Closing += (_, _) =>
        {
            _closing = true;
            if (WindowPlacementHelper.Capture(this) is { } p) { _settings.CameraPlacement = p; _settings.Save(); }
            StopSession();
        };
    }

    private static Button Tool(string icon, string tip, Func<Task> action)
    {
        var b = new Button { Content = icon, ToolTip = tip, Style = (Style)Application.Current.Resources["IconButton"], Margin = new Thickness(2, 0, 2, 0) };
        b.Click += async (_, _) => await action();
        return b;
    }

    private void UpdateFacingText() =>
        _facingButton.Content = _settings.CameraFacing == "front" ? Loc.T("📷 Frontal · cambiar a trasera") : Loc.T("📷 Trasera · cambiar a frontal");

    private async Task StartAsync()
    {
        UpdateFacingText();
        _wait.Text = Loc.T("Abriendo la cámara del teléfono…");
        _wait.Visibility = Visibility.Visible;
        try
        {
            var session = ScrcpySession.Start(_scrcpyExe, _adbExe, new ScrcpyOptions
            {
                Serial = _serial,
                WindowTitle = "Android Mirror cámara",
                CameraFacing = _settings.CameraFacing,
                Orientation = _orientation,
                MaxSize = 1920,
                BitRateMbps = 12,
                MaxFps = 30,
                VideoCodec = "h264",
                Audio = false,
                StayAwake = false,
                StartOffscreen = true,
            });
            _session = session;
            var errors = new List<string>();
            session.OutputReceived += line => { if (line.Contains("ERROR")) lock (errors) errors.Add(line); };
            session.Exited += code => Dispatcher.BeginInvoke(() =>
            {
                if (_closing || _restarting || !ReferenceEquals(session, _session)) return;
                _host.Detach();
                _host.Visibility = Visibility.Collapsed;
                string detail;
                lock (errors) detail = errors.LastOrDefault() ?? "";
                _wait.Text = Loc.T("No se pudo usar la cámara (requiere Android 12 o superior y que ninguna otra app la esté usando).")
                             + (detail.Length > 0 ? "\n\n" + detail : "");
                _wait.Visibility = Visibility.Visible;
                _log(Loc.F("📷 La cámara se cerró (código {0}). {1}", code, detail));
            });
            var hwnd = await session.WaitForWindowAsync(TimeSpan.FromSeconds(20));
            if (hwnd == IntPtr.Zero) return;
            _host.Visibility = Visibility.Visible;
            _host.Attach(hwnd);
            _wait.Visibility = Visibility.Collapsed;
            _log(Loc.T("📷 Cámara del teléfono abierta."));
        }
        catch (Exception ex)
        {
            _wait.Text = ex.Message;
        }
    }

    private async Task RestartAsync()
    {
        _restarting = true;
        StopSession();
        await Task.Delay(700);   // la cámara tarda un momento en liberarse
        _restarting = false;
        await StartAsync();
    }

    private void StopSession()
    {
        _host.Detach();
        try { _session?.Stop(); } catch { /* ignorar */ }
        _session = null;
    }

    /// <summary>Guarda lo que muestra la ventana (sin las barras negras de los lados).</summary>
    private void TakePhoto()
    {
        var child = _host.ChildHandle;
        if (child == IntPtr.Zero || !NativeRect.TryGet(child, out var r) || r.Width <= 0) return;
        using var full = new System.Drawing.Bitmap(r.Width, r.Height);
        using (var g = System.Drawing.Graphics.FromImage(full))
            g.CopyFromScreen(r.Left, r.Top, 0, 0, new System.Drawing.Size(r.Width, r.Height));
        var crop = TrimBlackBars(full);
        var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "AndroidMirror");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, $"Camara_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.png");
        using (var part = full.Clone(crop, full.PixelFormat)) part.Save(file, System.Drawing.Imaging.ImageFormat.Png);
        _wait.Visibility = Visibility.Collapsed;
        _log(Loc.F("📸 Foto de la cámara guardada en {0}", file));
        Title = Loc.F("📸 Foto guardada: {0}", Path.GetFileName(file));
        _ = Task.Delay(2500).ContinueWith(_ => Dispatcher.BeginInvoke(() => Title = Loc.F("Cámara — {0}", _model)));
    }

    private static System.Drawing.Rectangle TrimBlackBars(System.Drawing.Bitmap b)
    {
        bool Dark(int x, int y) { var c = b.GetPixel(x, y); return c.R < 8 && c.G < 8 && c.B < 8; }
        bool RowDark(int y) { for (var x = 0; x < b.Width; x += 7) if (!Dark(x, y)) return false; return true; }
        bool ColDark(int x) { for (var y = 0; y < b.Height; y += 7) if (!Dark(x, y)) return false; return true; }
        int top = 0, bottom = b.Height - 1, left = 0, right = b.Width - 1;
        while (top < bottom && RowDark(top)) top++;
        while (bottom > top && RowDark(bottom)) bottom--;
        while (left < right && ColDark(left)) left++;
        while (right > left && ColDark(right)) right--;
        return right - left < 16 || bottom - top < 16
            ? new System.Drawing.Rectangle(0, 0, b.Width, b.Height)
            : new System.Drawing.Rectangle(left, top, right - left + 1, bottom - top + 1);
    }
}
