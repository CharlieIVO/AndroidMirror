using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using AndroidMirror.Services;

namespace AndroidMirror;

/// <summary>Una app en el dock / barra de tareas del escritorio (fijada y/o abierta).</summary>
public sealed record ShellItem(string Package, string Name, ImageSource Icon, bool Running, bool Active, bool Minimized, bool Pinned);

/// <summary>
/// (v2.1) El escritorio de Android Mirror en una sola ventana (normal o pantalla completa): fondo, barra superior y dock
/// (estilo Mac) o barra de tareas (estilo Windows 11), Launchpad / menú Inicio y ventanas internas (<see cref="AppFrame"/>)
/// donde se abren las apps del teléfono, como si fuera una máquina virtual.
/// </summary>
public sealed class DesktopWindow : Window
{
    private const double MacTopBar = 30, MacDockRow = 92, WinTaskbar = 52;

    private readonly AppSettings _settings;
    private readonly Grid _rootGrid = new();
    private readonly Grid _area = new() { Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };   // recibe el clic derecho
    private readonly Border _topBarHost = new();
    private readonly Border _dockHost = new();
    private readonly Grid _launcher = new() { Visibility = Visibility.Collapsed };
    private readonly List<AppFrame> _frames = [];
    private readonly List<AppFrame> _z = [];   // orden de uso (la última es la de arriba)
    private readonly DispatcherTimer _focusTimer = new() { Interval = TimeSpan.FromMilliseconds(150) };
    private readonly DispatcherTimer _clockTimer = new() { Interval = TimeSpan.FromSeconds(15) };
    private readonly DispatcherTimer _volumeTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Popup _quick = new();
    private readonly Slider _volume = new(), _brightness = new();
    private readonly ToggleButton _screenOff = new();
    private readonly TextBlock _mediaText = new();
    private readonly Button _playButton = new();
    private readonly TextBlock _clockText = new(), _batteryText = new(), _batteryIcon = new(), _activeName = new();
    private readonly StackPanel _items = new() { Orientation = Orientation.Horizontal };
    private IReadOnlyList<ShellItem> _lastItems = [];
    private IReadOnlyList<ShellItem>? _pendingItems;
    private AppFrame? _active;
    private bool _fullScreen, _updatingVolume, _updatingBrightness, _launcherOpen;
    private WindowState _savedState;
    private Rect _savedBounds;
    private double _lastDpi = 1;
    private DateTime _volumeUserAt = DateTime.MinValue, _startClosedAt = DateTime.MinValue;
    private StartMenuWindow? _start;
    private FrameworkElement? _startButton;
    private (int Battery, bool Charging) _battery = (-1, false);

    public event Action<string>? ItemClicked;
    public event Action<string>? ItemCloseRequested;
    public event Action<string>? ItemPinToggled;
    /// <summary>Comandos del teléfono / escritorio: settings, files, camera, help, apps, exit, screenpower, mute, key:N.</summary>
    public event Action<string>? Command;
    public event Action<int>? VolumeRequested;
    public event Action<int>? BrightnessChanged;
    /// <summary>Cambió el frente (la ventana interna activa, o null).</summary>
    public event Action? ActiveChanged;

    /// <summary>Vista de apps (Launchpad / Inicio): la crea MainWindow, que sabe cargar las apps del teléfono.</summary>
    public AppsView? StartView { get; set; }

    public IReadOnlyList<AppFrame> Frames => _frames;
    public IntPtr Handle => new WindowInteropHelper(this).Handle;
    public bool IsFullScreen => _fullScreen;
    public AppFrame? ActiveFrame => _active;
    public double Scale => VisualTreeHelper.GetDpi(this).DpiScaleX;
    public string Style => _settings.DesktopStyle == "windows" ? "windows" : "mac";

    /// <summary>Abre la ventana (80 % × 85 %) centrada en el área de trabajo indicada (píxeles físicos): así aparece en el monitor donde estás trabajando.</summary>
    public void PlaceOnWorkArea(System.Drawing.Rectangle wa)
    {
        var w = (int)(wa.Width * 0.8);
        var h = (int)(wa.Height * 0.85);
        var x = wa.X + (wa.Width - w) / 2;
        var y = wa.Y + (wa.Height - h) / 2;
        WindowStartupLocation = WindowStartupLocation.Manual;
        SourceInitialized += (_, _) => SetWindowPos(Handle, IntPtr.Zero, x, y, w, h, 0x0004 | 0x0010);   // NOZORDER | NOACTIVATE
    }

    public DesktopWindow(AppSettings settings)
    {
        _settings = settings;
        Title = "Android Mirror — Escritorio";
        Width = 1440;
        Height = 880;
        MinWidth = 720;
        MinHeight = 480;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        ThemeManager.Attach(this);
        try { Icon = BitmapFrame.Create(new Uri("pack://application:,,,/app.ico")); } catch { /* sin ícono */ }

        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        Grid.SetRow(_topBarHost, 0);
        Grid.SetRow(_area, 1);
        Grid.SetRow(_dockHost, 2);
        _rootGrid.Children.Add(_area);
        _rootGrid.Children.Add(_topBarHost);
        _rootGrid.Children.Add(_dockHost);
        _rootGrid.Children.Add(_quick);
        Grid.SetRow(_launcher, 1);
        Panel.SetZIndex(_launcher, 10);
        _rootGrid.Children.Add(_launcher);
        Content = _rootGrid;
        BuildLauncherShell();
        ApplyWallpaper();
        _area.ContextMenu = BuildDesktopMenu();

        BuildQuickFlyout();
        BuildChrome();

        // las ventanas internas son ventanas de Windows aparte (propiedad de esta): siguen a la del escritorio cuando se mueve
        SourceInitialized += (_, _) => HwndSource.FromHwnd(Handle)?.AddHook(DeskHook);
        SizeChanged += (_, _) => Dispatcher.BeginInvoke(RelayoutFrames, DispatcherPriority.Render);
        DpiChanged += (_, e) =>
        {
            var ratio = e.NewDpi.DpiScaleX / _lastDpi;
            _lastDpi = e.NewDpi.DpiScaleX;
            Dispatcher.BeginInvoke(() => ScaleFrames(ratio), DispatcherPriority.Render);
        };
        LocationChanged += (_, _) => { if (_start != null) _start.Close(); };
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape && _launcherOpen) { CloseLauncher(); e.Handled = true; }
            else if (e.Key == Key.Escape && _fullScreen) { ToggleFullScreen(); e.Handled = true; }
            else if (e.Key == Key.F11) { ToggleFullScreen(); e.Handled = true; }
        };
        _focusTimer.Tick += (_, _) => PollFocus();
        _clockTimer.Tick += (_, _) => UpdateClock();
        _volumeTimer.Tick += (_, _) => { _volumeTimer.Stop(); VolumeRequested?.Invoke((int)Math.Round(_volume.Value)); };
        Loaded += (_, _) => { _lastDpi = Scale; _focusTimer.Start(); _clockTimer.Start(); UpdateClock(); if (_settings.Brightness < 100) SetBrightness(_settings.Brightness); };
        Closed += (_, _) =>
        {
            _focusTimer.Stop(); _clockTimer.Stop();
            try { _start?.Close(); } catch { /* ya cerrada */ }
            foreach (var f in _frames.ToList()) f.Dispose();
            _frames.Clear();
        };
    }

    // ---------------------------------------------------------------- Ventanas internas

    private POINT _lastOrigin;
    private bool _originKnown;

    private IntPtr DeskHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0047) FollowDesktop();   // WM_WINDOWPOSCHANGED
        return IntPtr.Zero;
    }

    /// <summary>Si el origen del área cliente cambió (la ventana del escritorio se movió), desplaza todas las ventanas internas igual.</summary>
    private void FollowDesktop()
    {
        var p = new POINT();
        ClientToScreen(Handle, ref p);
        if (!_originKnown) { _lastOrigin = p; _originKnown = true; return; }
        int dx = p.X - _lastOrigin.X, dy = p.Y - _lastOrigin.Y;
        _lastOrigin = p;
        if (dx == 0 && dy == 0) return;
        foreach (var f in _frames) f.OffsetScreen(dx, dy);
        PlaceDim();
    }

    /// <summary>Zona donde viven las ventanas (entre la barra superior y el dock), en píxeles relativos a la ventana.</summary>
    public (int X, int Y, int W, int H) AreaPx()
    {
        if (!IsLoaded || !_area.IsVisible) return (0, 0, (int)(ActualWidth * Scale), (int)(ActualHeight * Scale));
        var s = Scale;
        var p = _area.TransformToAncestor(this).Transform(new Point(0, 0));
        return ((int)Math.Round(p.X * s), (int)Math.Round(p.Y * s), (int)Math.Round(_area.ActualWidth * s), (int)Math.Round(_area.ActualHeight * s));
    }

    public AppFrame AddFrame(string title, ImageSource? icon, (int X, int Y, int W, int H) bounds)
    {
        var frame = new AppFrame(new WindowInteropHelper(this).EnsureHandle(), title, icon, bounds, Style, AreaPx, () => Scale);
        _frames.Add(frame);
        frame.Activated += () => { SetActive(frame); RaiseDim(); };
        frame.BringToFront();
        RaiseDim();
        Dispatcher.BeginInvoke(RaiseDim, DispatcherPriority.ContextIdle);   // Windows activa la ventana nueva después de crearla: la capa de brillo vuelve arriba
        return frame;
    }

    public void RemoveFrame(AppFrame frame)
    {
        _frames.Remove(frame);
        _z.Remove(frame);
        if (_active == frame) { _active = null; ActivateTopmost(); ActiveChanged?.Invoke(); }
        frame.Dispose();
    }

    private void SetActive(AppFrame frame)
    {
        if (_active == frame && _z.LastOrDefault() == frame) return;
        _active = frame;
        _z.Remove(frame);
        _z.Add(frame);
        foreach (var f in _frames) f.SetActive(f == frame);
        _activeName.Text = frame.Title;
        ActiveChanged?.Invoke();
    }

    /// <summary>Trae al frente la última ventana usada que no esté minimizada (al minimizar o cerrar otra).</summary>
    public void ActivateTopmost()
    {
        var next = _z.LastOrDefault(f => !f.IsMinimized && _frames.Contains(f));
        if (next != null) next.BringToFront();
        else { _active = null; _activeName.Text = ""; ActiveChanged?.Invoke(); }
    }

    private void RelayoutFrames()
    {
        foreach (var f in _frames) f.OnAreaChanged();
    }

    private void ScaleFrames(double ratio)
    {
        if (Math.Abs(ratio - 1) < 0.001) return;
        var a = AreaPx();
        foreach (var f in _frames)
        {
            var b = f.NormalBounds;
            f.SetBounds(a.X + (int)((b.X - a.X) * ratio), a.Y + (int)((b.Y - a.Y) * ratio), (int)(b.W * ratio), (int)(b.H * ratio));
        }
    }

    /// <summary>Si Windows activó una ventana interna (clic, Alt+Tab…), esa ventana pasa a ser la activa del escritorio.</summary>
    private void PollFocus()
    {
        if (_frames.Count == 0) return;
        var fg = GetForegroundWindow();
        var f = _frames.FirstOrDefault(x => x.Handle == fg);
        if (f != null && f != _active && !f.IsMinimized) f.BringToFront();
    }
    /// <summary>Minimiza todas las ventanas; otra vez las restaura.</summary>
    private List<AppFrame> _hiddenByShowDesktop = [];
    public void ShowDesktopToggle()
    {
        var open = _frames.Where(f => !f.IsMinimized).ToList();
        if (open.Count > 0)
        {
            _hiddenByShowDesktop = open;
            foreach (var f in open) f.Minimize();
        }
        else
        {
            foreach (var f in _hiddenByShowDesktop.Where(f => _frames.Contains(f))) f.Restore();
            _hiddenByShowDesktop = [];
        }
        ActiveChanged?.Invoke();
    }

    // ---------------------------------------------------------------- Pantalla completa

    public void ToggleFullScreen()
    {
        if (!_fullScreen)
        {
            _savedState = WindowState;
            _savedBounds = new Rect(Left, Top, Width, Height);
            _fullScreen = true;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;
            WindowState = WindowState.Maximized;
        }
        else
        {
            _fullScreen = false;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            WindowState = WindowState.Normal;
            Left = _savedBounds.Left; Top = _savedBounds.Top; Width = _savedBounds.Width; Height = _savedBounds.Height;
            WindowState = _savedState;
        }
    }

    // ---------------------------------------------------------------- Fondo

    private static readonly Dictionary<string, (string Name, string[] Colors)> Presets = new()
    {
        ["aurora"] = ("Aurora", ["#1B2A4E", "#5B3A8C", "#C25B7A"]),
        ["ocean"] = ("Océano", ["#06283D", "#1363DF", "#47B5FF"]),
        ["sunset"] = ("Atardecer", ["#2B1B3F", "#B83B5E", "#F9A826"]),
        ["forest"] = ("Bosque", ["#0B2B26", "#1B5E4F", "#7BC67E"]),
        ["graphite"] = ("Grafito", ["#14161B", "#2B2F3A", "#4A5163"]),
        ["midnight"] = ("Medianoche", ["#050816", "#1A1B41", "#3D2C8D"]),
    };

    public void ApplyWallpaper()
    {
        var w = _settings.DesktopWallpaper ?? "preset:aurora";
        Brush brush;
        if (w.StartsWith("preset:") && Presets.TryGetValue(w[7..], out var p))
        {
            var c = p.Colors.Select(x => (Color)ColorConverter.ConvertFromString(x)).ToArray();
            brush = new LinearGradientBrush([new GradientStop(c[0], 0), new GradientStop(c[1], 0.55), new GradientStop(c[2], 1)], new Point(0, 0), new Point(1, 1));
        }
        else if (!w.StartsWith("preset:") && System.IO.File.Exists(w))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.UriSource = new Uri(w);
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.DecodePixelWidth = 2560;
                bmp.EndInit();
                bmp.Freeze();
                brush = new ImageBrush(bmp) { Stretch = Stretch.UniformToFill };
            }
            catch { brush = DefaultBrush(); }
        }
        else brush = DefaultBrush();
        _rootGrid.Background = brush;

        static Brush DefaultBrush()
        {
            var c = Presets["aurora"].Colors.Select(x => (Color)ColorConverter.ConvertFromString(x)).ToArray();
            return new LinearGradientBrush([new GradientStop(c[0], 0), new GradientStop(c[1], 0.55), new GradientStop(c[2], 1)], new Point(0, 0), new Point(1, 1));
        }
    }

    /// <summary>Colores del tema en el menú y en todos sus elementos (si no, el texto puede heredar el color del fondo y no verse).</summary>
    private static void ThemeMenu(ItemsControl menu)
    {
        menu.SetResourceReference(Control.ForegroundProperty, "AmText");
        menu.FontFamily = new FontFamily("Segoe UI");   // el menú hereda la fuente del botón que lo abre (Segoe MDL2 = solo cuadros)
        menu.FontSize = 13;
        if (menu is ContextMenu) menu.SetResourceReference(Control.BackgroundProperty, "AmWindowBg");
        foreach (var item in menu.Items)
            if (item is MenuItem mi) { mi.SetResourceReference(Control.ForegroundProperty, "AmText"); ThemeMenu(mi); }
    }

    private ContextMenu BuildDesktopMenu()
    {
        var menu = new ContextMenu();
        menu.Opened += (_, _) => { menu.Items.Clear(); FillDesktopMenu(menu.Items); ThemeMenu(menu); };
        menu.Items.Add(new MenuItem());   // para que se abra; se rellena en Opened
        return menu;
    }

    private void FillDesktopMenu(ItemCollection items)
    {
        var style = new MenuItem { Header = Loc.T("Estilo del escritorio") };
        var mac = new MenuItem { Header = "Mac", IsCheckable = true, IsChecked = Style == "mac" };
        mac.Click += (_, _) => SetStyle("mac");
        var win = new MenuItem { Header = "Windows 11", IsCheckable = true, IsChecked = Style == "windows" };
        win.Click += (_, _) => SetStyle("windows");
        style.Items.Add(mac);
        style.Items.Add(win);
        items.Add(style);

        var bg = new MenuItem { Header = Loc.T("Fondo de escritorio") };
        foreach (var (id, (name, _)) in Presets)
        {
            var it = new MenuItem { Header = Loc.T(name), IsCheckable = true, IsChecked = _settings.DesktopWallpaper == "preset:" + id };
            var key = id;
            it.Click += (_, _) => { _settings.DesktopWallpaper = "preset:" + key; _settings.Save(); ApplyWallpaper(); };
            bg.Items.Add(it);
        }
        bg.Items.Add(new Separator());
        var pick = new MenuItem { Header = Loc.T("Elegir imagen…") };
        pick.Click += (_, _) => PickWallpaper();
        bg.Items.Add(pick);
        items.Add(bg);

        items.Add(new Separator());
        var all = new MenuItem { Header = Loc.T("Mostrar / restaurar ventanas") };
        all.Click += (_, _) => ShowDesktopToggle();
        items.Add(all);
        var apps = new MenuItem { Header = Loc.T("Todas las apps") };
        apps.Click += (_, _) => ToggleLauncher();
        items.Add(apps);
        items.Add(new Separator());
        var full = new MenuItem { Header = Loc.T(_fullScreen ? "Salir de pantalla completa (F11)" : "Pantalla completa (F11)") };
        full.Click += (_, _) => ToggleFullScreen();
        items.Add(full);
        var close = new MenuItem { Header = Loc.T("⏻ Cerrar escritorio") };
        close.Click += (_, _) => Command?.Invoke("exit");
        items.Add(close);
    }

    private void PickWallpaper()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = "Imágenes|*.jpg;*.jpeg;*.png;*.bmp;*.webp", Title = Loc.T("Elegir imagen de fondo") };
        if (dlg.ShowDialog(this) != true) return;
        _settings.DesktopWallpaper = dlg.FileName;
        _settings.Save();
        ApplyWallpaper();
    }

    public void SetStyle(string style)
    {
        if (_settings.DesktopStyle == style) return;
        _settings.DesktopStyle = style;
        _settings.Save();
        BuildChrome();
        foreach (var f in _frames) f.SetStyle(style);
        Dispatcher.BeginInvoke(RelayoutFrames, DispatcherPriority.Render);
    }

    // ---------------------------------------------------------------- Barra superior (Mac) y dock / barra de tareas

    private void BuildChrome()
    {
        var mac = Style == "mac";
        _items.Children.Clear();
        DetachFromParent(_clockText); DetachFromParent(_batteryIcon); DetachFromParent(_batteryText); DetachFromParent(_activeName);
        DetachFromParent(_items);

        // ---- reloj y batería (comunes)
        _clockText.FontSize = mac ? 12 : 12;
        _clockText.TextAlignment = TextAlignment.Right;
        _clockText.VerticalAlignment = VerticalAlignment.Center;
        _batteryIcon.FontFamily = new FontFamily("Segoe MDL2 Assets");
        _batteryIcon.FontSize = 15;
        _batteryIcon.VerticalAlignment = VerticalAlignment.Center;
        _batteryText.FontFamily = new FontFamily("Segoe UI");
        _batteryText.FontSize = 12;
        _batteryText.Margin = new Thickness(5, 0, 0, 0);
        _batteryText.VerticalAlignment = VerticalAlignment.Center;
        _quick.Placement = mac ? PlacementMode.Bottom : PlacementMode.Top;
        _quick.VerticalOffset = mac ? 6 : -6;

        var quickButton = new Button { Style = (Style)Application.Current.Resources["IconButton"], Padding = new Thickness(8, 0, 8, 0), Height = mac ? 24 : 40, Width = 78, ToolTip = Loc.T("Ajustes rápidos del teléfono") };
        var qp = new StackPanel { Orientation = Orientation.Horizontal };
        qp.Children.Add(_batteryIcon);
        qp.Children.Add(_batteryText);
        quickButton.Content = qp;
        quickButton.Click += (_, _) => _quick.IsOpen = !_quick.IsOpen;
        _quick.PlacementTarget = quickButton;

        if (mac)
        {
            // barra superior translúcida con texto blanco (sobre el fondo)
            Brush white = Brushes.White;
            _clockText.Foreground = white; _batteryIcon.Foreground = white; _batteryText.Foreground = white; _activeName.Foreground = white;
            _activeName.FontWeight = FontWeights.SemiBold; _activeName.FontSize = 12; _activeName.VerticalAlignment = VerticalAlignment.Center; _activeName.Margin = new Thickness(10, 0, 0, 0); _activeName.HorizontalAlignment = HorizontalAlignment.Left;
            _activeName.TextTrimming = TextTrimming.CharacterEllipsis; _activeName.MaxWidth = 360;

            var bar = new DockPanel { LastChildFill = true, Height = MacTopBar };
            var menuButton = new Button
            {
                Style = (Style)Application.Current.Resources["IconButton"], Height = 24, Width = 150, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(6, 0, 0, 0), HorizontalContentAlignment = HorizontalAlignment.Left,
                Content = new TextBlock { Text = "◈ Android Mirror", FontWeight = FontWeights.Bold, FontSize = 12, Foreground = white, FontFamily = new FontFamily("Segoe UI") },
            };
            menuButton.Click += (_, _) =>
            {
                var m = new ContextMenu { PlacementTarget = menuButton, Placement = PlacementMode.Bottom };
                m.Opened += (_, _) => ThemeMenu(m);
                var open = new MenuItem { Header = Loc.T("Todas las apps (Launchpad)") }; open.Click += (_, _) => ToggleLauncher(); m.Items.Add(open);
                m.Items.Add(new Separator());
                void Cmd(string text, string cmd) { var mi = new MenuItem { Header = text }; mi.Click += (_, _) => Command?.Invoke(cmd); m.Items.Add(mi); }
                Cmd(Loc.T("⚙ Configuración"), "settings"); Cmd(Loc.T("📁 Archivos"), "files"); Cmd(Loc.T("📷 Cámara"), "camera"); Cmd(Loc.T("❓ Ayuda"), "help");
                m.Items.Add(new Separator());
                FillDesktopMenu(m.Items);
                m.IsOpen = true;
            };
            DockPanel.SetDock(menuButton, Dock.Left);
            bar.Children.Add(menuButton);
            bar.Children.Add(_activeName);   // el nombre de la app activa
            // la zona vacía recibe el clic derecho también
            var right = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 12, 0) };
            right.Children.Add(quickButton);
            _clockText.Margin = new Thickness(8, 0, 0, 0);
            right.Children.Add(_clockText);
            DockPanel.SetDock(right, Dock.Right);
            bar.Children.Insert(0, right);
            _topBarHost.Child = bar;
            _topBarHost.Background = new SolidColorBrush(Color.FromArgb(0x66, 0, 0, 0));
            _topBarHost.Visibility = Visibility.Visible;
            _topBarHost.MouseRightButtonUp += (_, _) => { };
            quickButton.Foreground = white;

            // dock flotante centrado
            _dockHost.Child = null;
            _dockHost.Height = MacDockRow;
            _dockHost.Background = Brushes.Transparent;
            _dockHost.BorderThickness = new Thickness(0);
            _dockHost.CornerRadius = new CornerRadius(0);
            var pill = new Border
            {
                CornerRadius = new CornerRadius(22), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 14, 0, 10),
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom,
                Background = new SolidColorBrush(Color.FromArgb(0xB0, 0x1B, 0x1D, 0x26)),
                BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 255, 255, 255)), BorderThickness = new Thickness(1),
                Child = _items,
            };
            pill.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 24, ShadowDepth = 4, Opacity = 0.4 };
            _dockHost.Child = pill;
        }
        else
        {
            _topBarHost.Child = null;
            _topBarHost.Visibility = Visibility.Collapsed;
            _clockText.SetResourceReference(TextBlock.ForegroundProperty, "AmText");
            _batteryIcon.SetResourceReference(TextBlock.ForegroundProperty, "AmText");
            _batteryText.SetResourceReference(TextBlock.ForegroundProperty, "AmText");
            _clockText.Margin = new Thickness(6, 0, 12, 0);
            quickButton.SetResourceReference(Control.ForegroundProperty, "AmText");

            var bar = new Grid { Height = WinTaskbar };
            var showDesktop = new Button
            {
                Width = 8, Padding = new Thickness(0), BorderThickness = new Thickness(1, 0, 0, 0), Background = Brushes.Transparent, HorizontalAlignment = HorizontalAlignment.Right,
                ToolTip = Loc.T("Mostrar escritorio (minimiza / restaura las ventanas)"),
            };
            showDesktop.SetResourceReference(Control.BorderBrushProperty, "AmText3");
            showDesktop.Click += (_, _) => ShowDesktopToggle();
            _items.HorizontalAlignment = HorizontalAlignment.Center;
            _items.VerticalAlignment = VerticalAlignment.Center;
            var tray = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 14, 0) };
            tray.Children.Add(quickButton);
            tray.Children.Add(_clockText);
            bar.Children.Add(_items);
            bar.Children.Add(tray);
            bar.Children.Add(showDesktop);
            _dockHost.Height = WinTaskbar;
            _dockHost.CornerRadius = new CornerRadius(0);
            _dockHost.BorderThickness = new Thickness(0, 1, 0, 0);
            _dockHost.SetResourceReference(Border.BackgroundProperty, "AmWindowBg");
            _dockHost.SetResourceReference(Border.BorderBrushProperty, "AmText3");
            _dockHost.Child = bar;
        }
        UpdateClock();
        RenderItems(_lastItems);
    }

    private static void DetachFromParent(FrameworkElement e)
    {
        switch (e.Parent)
        {
            case Panel p: p.Children.Remove(e); break;
            case Decorator d: d.Child = null; break;
            case ContentControl c: c.Content = null; break;
        }
    }

    public void SetItems(IReadOnlyList<ShellItem> items)
    {
        _activeName.Text = _active?.Title ?? "";
        // No se redibujan los botones mientras hay un clic a medias (si no, el clic se pierde)
        if (Mouse.LeftButton == MouseButtonState.Pressed && (_dockHost.IsMouseOver))
        {
            _pendingItems = items;
            Dispatcher.BeginInvoke(() => { if (_pendingItems is { } p && Mouse.LeftButton != MouseButtonState.Pressed) { _pendingItems = null; RenderItems(p); } }, DispatcherPriority.ContextIdle);
            return;
        }
        _pendingItems = null;
        RenderItems(items);
    }

    private void RenderItems(IReadOnlyList<ShellItem> items)
    {
        _lastItems = items;
        _items.Children.Clear();
        var mac = Style == "mac";

        // Launchpad / Inicio
        var startGlyph = new TextBlock { Text = mac ? "\uE8A9" : "\uE71D", FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = mac ? 24 : 20, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        FrameworkElement startContent;
        if (mac)
        {
            var tile = new Border { Width = 44, Height = 44, CornerRadius = new CornerRadius(11), Child = startGlyph };
            tile.Background = new LinearGradientBrush(Color.FromRgb(0x5E, 0x8C, 0xFF), Color.FromRgb(0x8E, 0x5B, 0xFF), 90);
            startGlyph.Foreground = Brushes.White;
            startContent = tile;
        }
        else
        {
            startGlyph.SetResourceReference(TextBlock.ForegroundProperty, "AmAccent");
            startContent = startGlyph;
        }
        var startBtn = MakeDockButton(startContent, Loc.T("Todas las apps"), null);
        startBtn.Click += (_, _) => ToggleLauncher();
        _startButton = startBtn;
        _items.Children.Add(startBtn);

        if (items.Count > 0)
        {
            var sep = new Rectangle { Width = 1, Height = mac ? 40 : 26, Margin = new Thickness(5, 0, 5, 0), Fill = new SolidColorBrush(Color.FromArgb(0x50, 255, 255, 255)) };
            if (!mac) sep.SetResourceReference(Shape.FillProperty, "AmText3");
            _items.Children.Add(sep);
        }

        foreach (var it in items)
        {
            var img = new Image { Source = it.Icon, Width = mac ? 44 : 26, Height = mac ? 44 : 26, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
            var b = MakeDockButton(img, it.Name, it);
            b.Click += (_, _) => ItemClicked?.Invoke(it.Package);
            _items.Children.Add(b);
        }
    }

    /// <summary>Botón del dock: ícono grande que crece al pasar el mouse (Mac), indicador de app abierta y menú contextual.</summary>
    private Button MakeDockButton(FrameworkElement content, string tip, ShellItem? it)
    {
        var mac = Style == "mac";
        var b = new Button
        {
            Style = (Style)Application.Current.Resources["IconButton"],
            Width = mac ? 54 : 46, Height = mac ? 62 : 44, Margin = new Thickness(mac ? 2 : 1, 0, mac ? 2 : 1, 0), ToolTip = tip, Padding = new Thickness(0),
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
        };
        var g = new Grid();
        var host = new Grid { RenderTransformOrigin = new Point(0.5, 0.8), RenderTransform = new ScaleTransform(1, 1), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, mac ? 6 : 3) };
        host.Children.Add(content);
        g.Children.Add(host);
        if (it is { Running: true })
        {
            var dot = new Rectangle
            {
                Height = mac ? 4 : 3, Width = mac ? 4 : (it.Active ? 18 : 6), RadiusX = 2, RadiusY = 2, Opacity = it.Minimized ? 0.55 : 1,
                VerticalAlignment = VerticalAlignment.Bottom, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 0, 0, mac ? 0 : 1),
            };
            if (mac) dot.Fill = Brushes.White; else dot.SetResourceReference(Shape.FillProperty, "AmAccent");
            g.Children.Add(dot);
        }
        b.Content = g;
        if (mac)
        {
            var st = (ScaleTransform)host.RenderTransform;
            b.MouseEnter += (_, _) => { var a = new DoubleAnimation(1.28, TimeSpan.FromMilliseconds(110)) { EasingFunction = new QuadraticEase() }; st.BeginAnimation(ScaleTransform.ScaleXProperty, a); st.BeginAnimation(ScaleTransform.ScaleYProperty, a); };
            b.MouseLeave += (_, _) => { var a = new DoubleAnimation(1, TimeSpan.FromMilliseconds(140)) { EasingFunction = new QuadraticEase() }; st.BeginAnimation(ScaleTransform.ScaleXProperty, a); st.BeginAnimation(ScaleTransform.ScaleYProperty, a); };
        }
        if (it != null)
        {
            var menu = new ContextMenu();
            if (it.Running)
            {
                var close = new MenuItem { Header = Loc.T("Cerrar ventana (la app sigue en el teléfono)") };
                close.Click += (_, _) => ItemCloseRequested?.Invoke(it.Package);
                menu.Items.Add(close);
            }
            var pin = new MenuItem { Header = Loc.T(it.Pinned ? "Quitar del dock" : "Mantener en el dock") };
            pin.Click += (_, _) => ItemPinToggled?.Invoke(it.Package);
            menu.Items.Add(pin);
            b.ContextMenu = menu;
        }
        return b;
    }

    private void UpdateClock()
    {
        var now = DateTime.Now;
        _clockText.Text = Style == "mac" ? now.ToString("ddd d MMM  HH:mm") : now.ToString("HH:mm") + "\n" + now.ToString("d");
        _clockText.FontSize = Style == "mac" ? 12 : 11;
    }

    // ---------------------------------------------------------------- Launchpad (Mac) / menú Inicio (Windows)

    private Border? _launcherPanel;
    private StackPanel? _launcherFooter;

    private void BuildLauncherShell()
    {
        _launcher.Background = new SolidColorBrush(Color.FromArgb(0x16, 0x0E, 0x10, 0x18));
        _launcher.MouseLeftButtonDown += (_, e) => { if (e.OriginalSource == _launcher) CloseLauncher(); };
        _launcherPanel = new Border
        {
            MaxWidth = 980, MaxHeight = 700, Margin = new Thickness(40), CornerRadius = new CornerRadius(18), Padding = new Thickness(20, 16, 20, 12),
            HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Stretch,
            BorderThickness = new Thickness(1),
        };
        _launcherPanel.SetResourceReference(Border.BackgroundProperty, "AmWindowBg");
        _launcherPanel.SetResourceReference(Border.BorderBrushProperty, "AmText3");
        _launcherFooter = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
        void Add(string text, string cmd)
        {
            var b = new Button { Content = text, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
            b.Click += (_, _) => { CloseLauncher(); Command?.Invoke(cmd); };
            _launcherFooter.Children.Add(b);
        }
        Add(Loc.T("⚙ Configuración"), "settings");
        Add(Loc.T("📁 Archivos"), "files");
        Add(Loc.T("📷 Cámara"), "camera");
        Add(Loc.T("❓ Ayuda"), "help");
        Add(Loc.T("⏻ Cerrar escritorio"), "exit");
        _launcher.Children.Add(_launcherPanel);
    }

    public void ToggleLauncher()
    {
        if (StartView == null) return;
        if (Style == "mac")
        {
            if (_launcherOpen) CloseLauncher(); else OpenLauncher();
            return;
        }
        // Windows: menú Inicio como ventana flotante sobre la barra
        if (_start != null) { _start.Close(); return; }
        if (DateTime.Now - _startClosedAt < TimeSpan.FromMilliseconds(250)) return;
        var w = new StartMenuWindow(StartView, cmd => Command?.Invoke(cmd));
        _start = w;
        w.Closed += (_, _) => { _start = null; _startClosedAt = DateTime.Now; };
        w.ShowActivated = false;
        w.Show();
        var hwnd = new WindowInteropHelper(w).Handle;
        var me = Handle;
        if (hwnd != IntPtr.Zero && GetWindowRect(me, out var r))
        {
            var dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            // 1) primero se mueve al monitor del escritorio solo con la posición: así WPF adopta la escala (DPI) de ese monitor
            //    (antes se fijaba el tamaño en píxeles con la escala del monitor principal y en la laptop de 150 % salía enorme)
            SetWindowPos(hwnd, new IntPtr(-1), r.L + 20, r.T + 20, 0, 0, 0x0001 | 0x0010);   // NOSIZE | NOACTIVATE
            Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
            // 2) tamaño en DIP con la escala ya correcta, sin pasar del alto disponible
            var wdpi = VisualTreeHelper.GetDpi(w).DpiScaleX;
            var availDip = ((r.B - r.T) - WinTaskbar * dpi - 24) / wdpi;
            w.Height = Math.Max(300, Math.Min(700, availDip));
            w.Width = Math.Min(640, Math.Max(320, ((r.R - r.L) - 24) / wdpi));
            Dispatcher.Invoke(() => { }, DispatcherPriority.Render);
            // 3) posición final: centrada y apoyada sobre la barra
            if (GetWindowRect(hwnd, out var wr))
            {
                var x = r.L + ((r.R - r.L) - (wr.R - wr.L)) / 2;
                var y = r.B - (int)(WinTaskbar * dpi) - (wr.B - wr.T) - 8;
                SetWindowPos(hwnd, new IntPtr(-1), x, Math.Max(r.T, y), 0, 0, 0x0001 | 0x0010);
            }
        }
        w.Activate();
        w.FocusSearch();
    }

    private void OpenLauncher()
    {
        if (StartView == null || _launcherPanel == null || _launcherFooter == null) return;
        var root = new DockPanel();
        DockPanel.SetDock(_launcherFooter, Dock.Bottom);
        DetachFromParent(_launcherFooter);
        root.Children.Add(_launcherFooter);
        DetachFromParent(StartView);
        root.Children.Add(StartView);
        _launcherPanel.Child = root;
        StartView.OpenInWindow += OnLauncherOpen;
        foreach (var f in _frames) f.SetHiddenTemporarily(true);   // las ventanas hijas Win32 siempre quedan encima de WPF
        _launcher.Visibility = Visibility.Visible;
        _launcherOpen = true;
        Dispatcher.BeginInvoke(() => { StartView.FocusSearch(); Keyboard.Focus(StartView); }, DispatcherPriority.ContextIdle);
    }

    private void OnLauncherOpen(PhoneApp app, ImageSource icon) => CloseLauncher();

    public void CloseLauncher()
    {
        if (!_launcherOpen) return;
        _launcherOpen = false;
        _launcher.Visibility = Visibility.Collapsed;
        if (StartView != null) StartView.OpenInWindow -= OnLauncherOpen;
        if (_launcherPanel?.Child is DockPanel dp) { dp.Children.Clear(); _launcherPanel.Child = null; }
        foreach (var f in _frames) f.SetHiddenTemporarily(false);
        _active?.BringToFront();
    }

    // ---------------------------------------------------------------- Ajustes rápidos y estado del teléfono

    private void BuildQuickFlyout()
    {
        _quick.StaysOpen = false;
        _quick.AllowsTransparency = true;

        TextBlock Glyph(string g, double size = 16) { var t = new TextBlock { Text = g, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = size, VerticalAlignment = VerticalAlignment.Center }; t.SetResourceReference(TextBlock.ForegroundProperty, "AmText"); return t; }
        var panel = new StackPanel { Width = 300 };
        var head = new TextBlock { Text = Loc.T("Teléfono"), FontWeight = FontWeights.SemiBold, FontSize = 14, Margin = new Thickness(0, 0, 0, 10) };
        head.SetResourceReference(TextBlock.ForegroundProperty, "AmText");
        panel.Children.Add(head);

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

        var brRow = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
        var brIcon = Glyph("\uE706"); brIcon.Margin = new Thickness(9, 0, 9, 0); brIcon.ToolTip = Loc.T("Brillo de pantalla");
        DockPanel.SetDock(brIcon, Dock.Left);
        brRow.Children.Add(brIcon);
        _brightness.Minimum = 10; _brightness.Maximum = 100; _brightness.Value = Math.Clamp(_settings.Brightness, 10, 100); _brightness.IsMoveToPointEnabled = true; _brightness.VerticalAlignment = VerticalAlignment.Center;
        _brightness.ValueChanged += (_, _) => { if (!_updatingBrightness && IsLoaded) { SetBrightness((int)_brightness.Value); BrightnessChanged?.Invoke((int)_brightness.Value); } };
        brRow.Children.Add(_brightness);
        panel.Children.Add(brRow);

        _screenOff.Content = Loc.T("Apagar la pantalla del teléfono (sin bloquear)");
        _screenOff.Margin = new Thickness(0, 8, 0, 4);
        _screenOff.HorizontalAlignment = HorizontalAlignment.Stretch;
        _screenOff.Click += (_, _) => { _screenOff.IsChecked = !_screenOff.IsChecked; Command?.Invoke("screenpower"); };
        panel.Children.Add(_screenOff);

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

        var border = new Border { Padding = new Thickness(16), CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(1), Margin = new Thickness(8), Child = panel };
        border.SetResourceReference(Border.BackgroundProperty, "AmWindowBg");
        border.SetResourceReference(Border.BorderBrushProperty, "AmText3");
        border.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 16, ShadowDepth = 2, Opacity = 0.35 };
        _quick.Child = border;
    }

    public void UpdateStatus(PhoneStatus s)
    {
        if (s.Battery >= 0)
        {
            _battery = (s.Battery, s.Charging);
            _batteryText.Text = $"{s.Battery}%";
            var step = Math.Clamp(s.Battery / 10, 0, 10);
            _batteryIcon.Text = ((char)(s.Charging ? (step == 10 ? 0xE83E : 0xE85A + step) : (step == 10 ? 0xE83F : 0xE850 + step))).ToString();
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

    // ---------------------------------------------------------------- Brillo por software (ventana negra translúcida sobre todo el escritorio)

    private Window? _dim;
    private int _brightnessValue = 100;
    private bool _dimHooked;

    public void SetBrightness(int value)
    {
        _brightnessValue = value;
        SetBrightnessValue(value);
        double opacity = (100 - value) / 100.0 * 0.9;
        if (opacity <= 0.01) { _dim?.Hide(); return; }
        if (!IsLoaded || !IsVisible) return;
        if (_dim == null)
        {
            _dim = new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true,
                Background = Brushes.Transparent, ShowInTaskbar = false, ShowActivated = false, Owner = this,
                Focusable = false, Width = 10, Height = 10,
                Content = new Border { Background = Brushes.Black, IsHitTestVisible = false },
            };
            _dim.SourceInitialized += (_, _) =>
            {
                var h = new WindowInteropHelper(_dim).Handle;
                SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x20 | 0x80 | 0x08000000);   // TRANSPARENT | TOOLWINDOW | NOACTIVATE
            };
            if (!_dimHooked)
            {
                _dimHooked = true;
                LocationChanged += (_, _) => PlaceDim();
                SizeChanged += (_, _) => PlaceDim();
                StateChanged += (_, _) => PlaceDim();
                IsVisibleChanged += (_, _) => PlaceDim();
                Closed += (_, _) => { try { _dim?.Close(); } catch { /* ya cerrada */ } };
            }
        }
        ((Border)_dim.Content).Opacity = opacity;
        _dim.Show();
        PlaceDim();
    }

    /// <summary>La capa de brillo debe quedar por encima de las ventanas internas (son ventanas aparte del mismo dueño).</summary>
    private void RaiseDim()
    {
        if (_dim is { IsVisible: true })
        {
            var h = new WindowInteropHelper(_dim).Handle;
            if (h != IntPtr.Zero) SetWindowPos(h, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        }
    }

    private void PlaceDim()
    {
        if (_dim == null || _brightnessValue >= 100) return;
        try
        {
            if (!IsVisible || WindowState == WindowState.Minimized) { if (_dim.IsVisible) _dim.Hide(); return; }
            if (!_dim.IsVisible) _dim.Show();
            var h = new WindowInteropHelper(_dim).Handle;
            if (h == IntPtr.Zero) return;
            var scale = Scale;
            var p = _rootGrid.PointToScreen(new Point(0, 0));
            SetWindowPos(h, IntPtr.Zero, (int)Math.Round(p.X), (int)Math.Round(p.Y), (int)Math.Round(_rootGrid.ActualWidth * scale), (int)Math.Round(_rootGrid.ActualHeight * scale), 0x10 | 0x04 | 0x40);
        }
        catch { /* ventana cerrándose */ }
    }

    // ---------------------------------------------------------------- Win32
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int L, T, R, B; }
    [DllImport("user32.dll")] private static extern IntPtr GetFocus();
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] private static extern IntPtr GetParent(IntPtr h);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
}

/// <summary>Menú Inicio del escritorio estilo Windows: la cuadrícula de apps con búsqueda y accesos a archivos, cámara, configuración y salir.</summary>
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
        void Add(string text, string cmd)
        {
            var b = new Button { Content = text, Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(0, 0, 8, 0) };
            b.Click += (_, _) => { command(cmd); Close(); };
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
