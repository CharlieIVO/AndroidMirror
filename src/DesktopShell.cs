using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using AndroidMirror.Services;

namespace AndroidMirror;

/// <summary>Una app en la barra de tareas del escritorio (fijada y/o abierta).</summary>
public sealed record ShellItem(string Package, string Name, ImageSource Icon, bool Running, bool Active, bool Minimized, bool Pinned);

/// <summary>
/// (v2.0) Escritorio de Android Mirror: una barra de tareas tipo DeX / Windows que reserva su espacio en pantalla
/// (AppBar, así las ventanas maximizadas no la tapan) con botón Inicio, apps fijadas y abiertas, y una bandeja con reloj,
/// batería y ajustes rápidos del teléfono. Cada app vive en su propia ventana de Windows.
/// </summary>
public sealed class DesktopShell : Window
{
    private const double BarHeight = 48;

    private readonly AppSettings _settings;
    private readonly StackPanel _items = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _clockTime = new(), _clockDate = new(), _batteryText = new();
    private readonly TextBlock _batteryIcon = new();
    private readonly Popup _quick = new();
    private readonly Slider _volume = new(), _brightness = new();
    private readonly ToggleButton _screenOff = new();
    private readonly TextBlock _mediaText = new();
    private readonly Button _playButton = new();
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    private readonly DispatcherTimer _volumeTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private bool _updatingVolume, _updatingBrightness;
    private DateTime _volumeUserAt = DateTime.MinValue;
    private StartMenuWindow? _start;
    private DateTime _startClosedAt = DateTime.MinValue;
    private uint _callbackMessage;
    private bool _barRegistered;

    /// <summary>Apps (fijadas y abiertas) de la barra.</summary>
    public event Action<string>? ItemClicked;
    public event Action<string>? ItemCloseRequested;
    public event Action<string>? ItemPinToggled;
    public event Action? ShowDesktopRequested;
    /// <summary>Comandos del teléfono: screenpower, mute, key:N, settings, files, camera, apps, help, exit.</summary>
    public event Action<string>? Command;
    public event Action<int>? VolumeRequested;
    public event Action<int>? BrightnessChanged;

    /// <summary>Vista de apps del menú Inicio (la crea MainWindow, que sabe cargar las apps del teléfono).</summary>
    public AppsView? StartView { get; set; }

    public DesktopShell(AppSettings settings)
    {
        _settings = settings;
        Title = "Android Mirror — Escritorio";
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Height = BarHeight;
        Width = 900;
        ThemeManager.Attach(this);
        SetResourceReference(BackgroundProperty, "AmCardBg");
        try { Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/app.ico")); } catch { /* sin ícono */ }

        var root = new Grid();
        var dock = new DockPanel { LastChildFill = true };
        root.Children.Add(dock);
        root.Children.Add(_quick);

        // ---- Derecha: "mostrar escritorio" (franja delgada), reloj y ajustes rápidos
        var showDesktop = new Button
        {
            Width = 10, Padding = new Thickness(0), BorderThickness = new Thickness(1, 0, 0, 0), Background = Brushes.Transparent,
            ToolTip = Loc.T("Mostrar escritorio (minimiza / restaura las ventanas)"),
        };
        showDesktop.SetResourceReference(Control.BorderBrushProperty, "AmText3");
        showDesktop.Click += (_, _) => ShowDesktopRequested?.Invoke();
        DockPanel.SetDock(showDesktop, Dock.Right);
        dock.Children.Add(showDesktop);

        var clock = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 10, 0) };
        _clockTime.FontSize = 13; _clockTime.FontWeight = FontWeights.SemiBold; _clockTime.TextAlignment = TextAlignment.Right;
        _clockDate.FontSize = 10; _clockDate.TextAlignment = TextAlignment.Right;
        _clockTime.SetResourceReference(TextBlock.ForegroundProperty, "AmText");
        _clockDate.SetResourceReference(TextBlock.ForegroundProperty, "AmText2");
        clock.Children.Add(_clockTime);
        clock.Children.Add(_clockDate);
        DockPanel.SetDock(clock, Dock.Right);
        dock.Children.Add(clock);

        var quickButton = new Button { Style = (Style)Application.Current.Resources["IconButton"], Width = 70, Margin = new Thickness(0, 0, 2, 0), ToolTip = Loc.T("Ajustes rápidos del teléfono") };
        var qp = new StackPanel { Orientation = Orientation.Horizontal };
        _batteryIcon.FontFamily = new FontFamily("Segoe MDL2 Assets"); _batteryIcon.Text = "\uE850"; _batteryIcon.FontSize = 16; _batteryIcon.VerticalAlignment = VerticalAlignment.Center;
        _batteryText.Text = "—"; _batteryText.FontFamily = new FontFamily("Segoe UI"); _batteryText.FontSize = 12; _batteryText.Margin = new Thickness(5, 0, 0, 0); _batteryText.VerticalAlignment = VerticalAlignment.Center;
        qp.Children.Add(_batteryIcon);
        qp.Children.Add(_batteryText);
        quickButton.Content = qp;
        quickButton.Click += (_, _) => _quick.IsOpen = !_quick.IsOpen;
        DockPanel.SetDock(quickButton, Dock.Right);
        dock.Children.Add(quickButton);

        BuildQuickFlyout(quickButton);

        // ---- Izquierda: Inicio
        var startButton = new Button { Style = (Style)Application.Current.Resources["IconButton"], Width = 52, Margin = new Thickness(6, 0, 4, 0), ToolTip = Loc.T("Inicio · todas las apps") };
        startButton.Content = new TextBlock { Text = "\uE71D", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 20 };
        startButton.Click += (_, _) => ToggleStart();
        DockPanel.SetDock(startButton, Dock.Left);
        dock.Children.Add(startButton);

        // ---- Centro: apps
        _items.VerticalAlignment = VerticalAlignment.Center;
        dock.Children.Add(_items);

        Content = root;

        PreviewMouseLeftButtonUp += (_, _) => Dispatcher.BeginInvoke(() => { if (_pendingItems is { } p) SetItems(p); }, DispatcherPriority.ContextIdle);
        _clockTimer.Tick += (_, _) => UpdateClock();
        _clockTimer.Start();
        UpdateClock();
        _volumeTimer.Tick += (_, _) => { _volumeTimer.Stop(); VolumeRequested?.Invoke((int)Math.Round(_volume.Value)); };

        SourceInitialized += (_, _) => OnSourceInitialized();
        // Hay que quitar la reserva de espacio ANTES de que se destruya la ventana (después ya no tiene identificador)
        Closing += (_, _) => RemoveBar();
        Closed += (_, _) => { _clockTimer.Stop(); try { _start?.Close(); } catch { /* ya cerrada */ } };
    }

    // ---------------------------------------------------------------- Apps de la barra

    private IReadOnlyList<ShellItem>? _pendingItems;

    public void SetItems(IReadOnlyList<ShellItem> items)
    {
        // No se redibujan los botones mientras hay un clic a medias (si no, el clic se pierde)
        if (Mouse.LeftButton == MouseButtonState.Pressed && IsMouseOver)
        {
            _pendingItems = items;
            return;
        }
        _pendingItems = null;
        _items.Children.Clear();
        foreach (var it in items) _items.Children.Add(MakeItemButton(it));
    }

    private Button MakeItemButton(ShellItem it)
    {
        var b = new Button { Style = (Style)Application.Current.Resources["IconButton"], Width = 46, Height = 42, Margin = new Thickness(1, 0, 1, 0), ToolTip = it.Name };
        var g = new Grid();
        g.Children.Add(new Image { Source = it.Icon, Width = 26, Height = 26, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 3) });
        if (it.Running)
        {
            var bar = new Rectangle
            {
                Height = 3, RadiusX = 1.5, RadiusY = 1.5, Width = it.Active ? 18 : 6, Opacity = it.Minimized ? 0.55 : 1,
                VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, 1),
            };
            bar.SetResourceReference(Shape.FillProperty, "AmAccent");
            g.Children.Add(bar);
        }
        b.Content = g;
        b.Click += (_, _) => ItemClicked?.Invoke(it.Package);
        var menu = new ContextMenu();
        if (it.Running)
        {
            var close = new MenuItem { Header = Loc.T("Cerrar ventana (la app sigue en el teléfono)") };
            close.Click += (_, _) => ItemCloseRequested?.Invoke(it.Package);
            menu.Items.Add(close);
        }
        var pin = new MenuItem { Header = Loc.T(it.Pinned ? "Quitar de la barra" : "Fijar en la barra") };
        pin.Click += (_, _) => ItemPinToggled?.Invoke(it.Package);
        menu.Items.Add(pin);
        b.ContextMenu = menu;
        return b;
    }

    // ---------------------------------------------------------------- Inicio

    private void ToggleStart()
    {
        if (_start != null) { _start.Close(); return; }
        if (DateTime.Now - _startClosedAt < TimeSpan.FromMilliseconds(250)) return;   // el mismo clic que lo cerró al perder el foco
        if (StartView == null) return;
        var w = new StartMenuWindow(StartView, cmd => Command?.Invoke(cmd));
        _start = w;
        w.Closed += (_, _) => { _start = null; _startClosedAt = DateTime.Now; };
        w.Show();
        PlaceAbove(w);
        w.Activate();
        w.FocusSearch();
    }

    private void PlaceAbove(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        var me = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero || me == IntPtr.Zero || !GetWindowRect(me, out var r)) return;
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var scr = System.Windows.Forms.Screen.FromHandle(me).WorkingArea;
        var wpx = (int)Math.Round(w.Width * dpi);
        var hpx = (int)Math.Min(Math.Round(w.Height * dpi), scr.Height - 12);
        var x = Math.Clamp(r.L + 6, scr.Left, Math.Max(scr.Left, scr.Right - wpx));
        SetWindowPos(hwnd, new IntPtr(-1), x, r.T - hpx - 6, wpx, hpx, 0x10);   // HWND_TOPMOST, SWP_NOACTIVATE
    }

    // ---------------------------------------------------------------- Bandeja: reloj, batería y ajustes rápidos

    private void UpdateClock()
    {
        var now = DateTime.Now;
        _clockTime.Text = now.ToString("HH:mm");
        _clockDate.Text = now.ToString("d");
    }

    private void BuildQuickFlyout(UIElement target)
    {
        _quick.PlacementTarget = target;
        _quick.Placement = PlacementMode.Top;
        _quick.StaysOpen = false;
        _quick.AllowsTransparency = true;
        _quick.VerticalOffset = -6;

        TextBlock Glyph(string g, double size = 16) { var t = new TextBlock { Text = g, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = size, VerticalAlignment = VerticalAlignment.Center }; t.SetResourceReference(TextBlock.ForegroundProperty, "AmText"); return t; }
        var panel = new StackPanel { Width = 300 };

        var head = new TextBlock { Text = Loc.T("Teléfono"), FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 0, 0, 10) };
        head.SetResourceReference(TextBlock.ForegroundProperty, "AmText");
        panel.Children.Add(head);

        // Volumen
        var volRow = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        var mute = new Button { Style = (Style)Application.Current.Resources["IconButton"], Content = Glyph("\uE995"), ToolTip = Loc.T("Silenciar"), Width = 34, Height = 30 };
        mute.Click += (_, _) => Command?.Invoke("mute");
        DockPanel.SetDock(mute, Dock.Left);
        volRow.Children.Add(mute);
        _volume.Minimum = 0; _volume.Maximum = 15; _volume.IsMoveToPointEnabled = true; _volume.VerticalAlignment = VerticalAlignment.Center;
        _volume.ValueChanged += (_, _) =>
        {
            if (_updatingVolume || !IsLoaded) return;
            _volumeUserAt = DateTime.Now;
            _volumeTimer.Stop(); _volumeTimer.Start();
        };
        volRow.Children.Add(_volume);
        panel.Children.Add(volRow);

        // Brillo (por software, igual que en las ventanas)
        var brRow = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        var brIcon = Glyph("\uE706"); brIcon.Margin = new Thickness(9, 0, 9, 0); brIcon.ToolTip = Loc.T("Brillo de pantalla");
        DockPanel.SetDock(brIcon, Dock.Left);
        brRow.Children.Add(brIcon);
        _brightness.Minimum = 10; _brightness.Maximum = 100; _brightness.Value = Math.Clamp(_settings.Brightness, 10, 100); _brightness.IsMoveToPointEnabled = true; _brightness.VerticalAlignment = VerticalAlignment.Center;
        _brightness.ValueChanged += (_, _) => { if (!_updatingBrightness && IsLoaded) BrightnessChanged?.Invoke((int)_brightness.Value); };
        brRow.Children.Add(_brightness);
        panel.Children.Add(brRow);

        // Pantalla del teléfono
        _screenOff.Content = Loc.T("Apagar la pantalla del teléfono (sin bloquear)");
        _screenOff.Margin = new Thickness(0, 8, 0, 4);
        _screenOff.HorizontalAlignment = HorizontalAlignment.Stretch;
        _screenOff.Click += (_, _) => { _screenOff.IsChecked = !_screenOff.IsChecked; Command?.Invoke("screenpower"); };
        panel.Children.Add(_screenOff);

        // Música
        var media = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
        var ctl = new StackPanel { Orientation = Orientation.Horizontal };
        Button MediaBtn(string glyph, string cmd, string tip) { var bt = new Button { Style = (Style)Application.Current.Resources["IconButton"], Content = Glyph(glyph), ToolTip = tip, Width = 34, Height = 30 }; bt.Click += (_, _) => Command?.Invoke(cmd); return bt; }
        ctl.Children.Add(MediaBtn("\uE892", "key:88", Loc.T("Anterior")));
        _playButton.Style = (Style)Application.Current.Resources["IconButton"]; _playButton.Content = Glyph("\uE768"); _playButton.Width = 34; _playButton.Height = 30; _playButton.ToolTip = Loc.T("Reproducir / pausar");
        _playButton.Click += (_, _) => Command?.Invoke("key:85");
        ctl.Children.Add(_playButton);
        ctl.Children.Add(MediaBtn("\uE893", "key:87", Loc.T("Siguiente")));
        DockPanel.SetDock(ctl, Dock.Right);
        media.Children.Add(ctl);
        _mediaText.Text = "—"; _mediaText.TextTrimming = TextTrimming.CharacterEllipsis; _mediaText.VerticalAlignment = VerticalAlignment.Center; _mediaText.FontSize = 12;
        _mediaText.SetResourceReference(TextBlock.ForegroundProperty, "AmText2");
        media.Children.Add(_mediaText);
        panel.Children.Add(media);

        var border = new Border { Padding = new Thickness(16), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1), Margin = new Thickness(8), Child = panel };
        border.SetResourceReference(Border.BackgroundProperty, "AmWindowBg");
        border.SetResourceReference(Border.BorderBrushProperty, "AmText3");
        border.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 2, Opacity = 0.35 };
        _quick.Child = border;
    }

    public void UpdateStatus(PhoneStatus s)
    {
        if (s.Battery >= 0)
        {
            _batteryText.Text = $"{s.Battery}%";
            var step = Math.Clamp(s.Battery / 10, 0, 10);
            _batteryIcon.Text = ((char)(s.Charging ? (step == 10 ? 0xE83E : 0xE85A + step) : (step == 10 ? 0xE83F : 0xE850 + step))).ToString();
            _batteryIcon.SetResourceReference(TextBlock.ForegroundProperty, s.Battery <= 15 && !s.Charging ? "AmDanger" : "AmText");
            _batteryText.SetResourceReference(TextBlock.ForegroundProperty, "AmText");
        }
        var recently = DateTime.Now - _volumeUserAt < TimeSpan.FromSeconds(3);
        if (s.Volume >= 0 && !_volume.IsMouseCaptureWithin && !_volumeTimer.IsEnabled && !recently)
        {
            _updatingVolume = true;
            _volume.Maximum = Math.Max(1, s.VolumeMax);
            _volume.Value = s.Volume;
            _updatingVolume = false;
        }
        _mediaText.Text = s.MediaTitle?.Split(',')[0] is { Length: > 0 } t ? t : "—";
        _mediaText.ToolTip = s.MediaTitle;
        if (_playButton.Content is TextBlock pb) pb.Text = s.MediaPlaying ? "\uE769" : "\uE768";
    }

    public void SetScreenOff(bool off) => _screenOff.IsChecked = off;

    public void SetBrightnessValue(int v)
    {
        _updatingBrightness = true;
        _brightness.Value = Math.Clamp(v, 10, 100);
        _updatingBrightness = false;
    }

    // ---------------------------------------------------------------- AppBar (reserva su espacio en el escritorio)

    private void OnSourceInitialized()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        // No activable: hacer clic en la barra no le quita el foco a la ventana de la app (así se puede minimizar la que está activa)
        SetWindowLong(hwnd, -20, GetWindowLong(hwnd, -20) | 0x08000000 | 0x80);   // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
        _callbackMessage = RegisterWindowMessage("AndroidMirrorShellBar");
        HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
        var abd = NewData(hwnd);
        abd.uCallbackMessage = _callbackMessage;
        _barRegistered = SHAppBarMessage(0, ref abd) != 0;   // ABM_NEW
        PositionBar();
    }

    private void PositionBar()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return;
        var screen = System.Windows.Forms.Screen.PrimaryScreen ?? System.Windows.Forms.Screen.AllScreens[0];
        var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        var h = (int)Math.Round(BarHeight * dpi);
        var b = screen.Bounds;
        var abd = NewData(hwnd);
        abd.uEdge = 3;   // ABE_BOTTOM
        abd.rc = new RECT { L = b.Left, T = b.Bottom - h, R = b.Right, B = b.Bottom };
        if (_barRegistered)
        {
            SHAppBarMessage(2, ref abd);   // ABM_QUERYPOS (se aparta de la barra de Windows)
            abd.rc.T = abd.rc.B - h;
            SHAppBarMessage(3, ref abd);   // ABM_SETPOS
        }
        SetWindowPos(hwnd, new IntPtr(-1), abd.rc.L, abd.rc.T, abd.rc.R - abd.rc.L, abd.rc.B - abd.rc.T, 0x10);
    }

    private void RemoveBar()
    {
        if (!_barRegistered) return;
        _barRegistered = false;
        var hwnd = new WindowInteropHelper(this).Handle;
        var abd = NewData(hwnd);
        SHAppBarMessage(1, ref abd);   // ABM_REMOVE
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (_callbackMessage != 0 && msg == _callbackMessage && wParam.ToInt32() == 1)   // ABN_POSCHANGED
            Dispatcher.BeginInvoke(PositionBar);
        else if (msg == 0x007E)   // WM_DISPLAYCHANGE (resolución / monitores)
            Dispatcher.BeginInvoke(PositionBar);
        else if (msg == 0x0021)   // WM_MOUSEACTIVATE: clic en la barra sin quitarle el foco a la app activa
        {
            handled = true;
            return new IntPtr(3);   // MA_NOACTIVATE
        }
        return IntPtr.Zero;
    }

    private static APPBARDATA NewData(IntPtr hwnd) => new() { cbSize = Marshal.SizeOf<APPBARDATA>(), hWnd = hwnd };

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [StructLayout(LayoutKind.Sequential)]
    private struct APPBARDATA { public int cbSize; public IntPtr hWnd; public uint uCallbackMessage; public uint uEdge; public RECT rc; public IntPtr lParam; }
    [DllImport("shell32.dll")] private static extern uint SHAppBarMessage(uint msg, ref APPBARDATA data);
    [DllImport("user32.dll")] private static extern uint RegisterWindowMessage(string s);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
}

/// <summary>Menú Inicio del escritorio: la cuadrícula de apps con búsqueda y accesos a archivos, cámara, configuración y salir.</summary>
internal sealed class StartMenuWindow : Window
{
    private readonly AppsView _view;
    private bool _closing;

    public StartMenuWindow(AppsView view, Action<string> command)
    {
        _view = view;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        Width = 640;
        Height = 700;
        ThemeManager.Attach(this);
        SetResourceReference(BackgroundProperty, "AmWindowBg");

        var root = new DockPanel { Margin = new Thickness(16, 14, 16, 10) };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        void Add(string text, string cmd, bool right = false)
        {
            var b = new Button { Content = text, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
            b.Click += (_, _) => { command(cmd); if (cmd != "exit") Close(); };
            footer.Children.Add(b);
        }
        Add(Loc.T("⚙ Configuración"), "settings");
        Add(Loc.T("📁 Archivos"), "files");
        Add(Loc.T("📷 Cámara"), "camera");
        Add(Loc.T("❓ Ayuda"), "help");
        Add(Loc.T("⏻ Cerrar escritorio"), "exit");
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        // la vista pertenece al menú mientras esté abierto
        if (view.Parent is Panel p) p.Children.Remove(view);
        else if (view.Parent is Decorator d) d.Child = null;
        else if (view.Parent is ContentControl c) c.Content = null;
        root.Children.Add(view);
        view.OpenInWindow += OnOpen;
        Content = new Border { Child = root, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(0) };
        ((Border)Content).SetResourceReference(Border.BorderBrushProperty, "AmText3");

        Deactivated += (_, _) => CloseOnce();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) CloseOnce(); };
        Closed += (_, _) =>
        {
            view.OpenInWindow -= OnOpen;
            root.Children.Remove(view);
            Content = null;
        };
    }

    private void OnOpen(PhoneApp app, ImageSource icon) => CloseOnce();

    public void FocusSearch() => Dispatcher.BeginInvoke(_view.FocusSearch, DispatcherPriority.ContextIdle);

    private void CloseOnce()
    {
        if (_closing) return;
        _closing = true;
        try { Close(); } catch { /* ya cerrada */ }
    }
}
