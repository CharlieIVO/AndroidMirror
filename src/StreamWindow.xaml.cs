using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using System.Windows.Threading;
using AndroidMirror.Services;

namespace AndroidMirror;

/// <summary>
/// Ventana de transmisión: pantalla del teléfono + 3 paneles ocultables
/// (izquierdo: herramientas · derecho: pantalla/volumen/música · inferior: navegación Android).
/// </summary>
public partial class StreamWindow : Window
{
    private string _model = "";
    private string _mode = "keyboard";   // keyboard | gamepad | touch
    private bool _left = true, _right = true, _bottom = true;
    private bool _updatingVolume;
    private DateTime _volumeUserAt = DateTime.MinValue;   // última vez que el usuario movió la barra
    private readonly DispatcherTimer _volumeTimer = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(2.2) };

    // Sin bordes (v1.6): sin barra de título ni marco; se mueve arrastrando los paneles o el fondo
    private bool _borderless;

    /// <summary>Cambió el modo sin bordes (para recordarlo).</summary>
    public event Action<bool>? BorderlessChanged;
    public bool IsBorderless => _borderless;

    // Pantalla completa
    private bool _fullScreen;
    private WindowState _savedState;
    private Rect _savedBounds;

    /// <summary>Botón presionado ("key:26", "rotate", "gamepad", "stop", "hide:left"…).</summary>
    public event Action<string>? CommandRequested;
    /// <summary>Archivos soltados sobre la ventana.</summary>
    public event Action<string[]>? FilesDropped;
    /// <summary>Nuevo volumen elegido con el deslizador.</summary>
    public event Action<int>? VolumeRequested;
    /// <summary>Cambió qué paneles están visibles (izquierdo, derecho, inferior).</summary>
    public event Action<bool, bool, bool>? PanelsChanged;

    public bool AllowClose { get; set; }
    public bool IsFullScreen => _fullScreen;
    public IntPtr Handle => new WindowInteropHelper(this).Handle;

    /// <summary>Ventana de scrcpy integrada (donde se ve el teléfono).</summary>
    public IntPtr ScreenChild => ScreenHost.ChildHandle;

    /// <summary>(v1.8.2) Desacopla la ventana Win32 de scrcpy antes de que el contenedor se destruya.</summary>
    public void DetachScreen() => ScreenHost.Detach();

    public StreamWindow()
    {
        InitializeComponent();
        ThemeManager.Attach(this);
        Loc.Apply(this, new HashSet<string>());
        WaitText.Text = Loc.T("Conectando con el teléfono…");
        _volumeTimer.Tick += (_, _) =>
        {
            _volumeTimer.Stop();
            VolumeRequested?.Invoke((int)Math.Round(VolumeSlider.Value));
        };
        _toastTimer.Tick += (_, _) =>
        {
            _toastTimer.Stop();
            ToastPopup.IsOpen = false;
        };
        LocationChanged += (_, _) => RepositionToast();
        Loaded += (_, _) => ApplyBrightness(_brightness);   // (v1.8.2) brillo guardado
        // Al volver a la ventana (clic, Alt+Tab, bandeja) WPF le da el foco a su último control: se lo regresamos al teléfono
        Activated += (_, _) => RefocusScreenSoon();
        // Sin bordes: arrastrar cualquier zona libre (paneles, fondo, batería…) mueve la ventana.
        // Los botones y el deslizador manejan su propio clic, así que no la mueven.
        Root.MouseLeftButtonDown += (_, e) =>
        {
            if (!(_borderless || _immersive) || _fullScreen || e.ButtonState != MouseButtonState.Pressed) return;
            try { DragMove(); } catch (InvalidOperationException) { /* el botón ya se soltó */ }
        };
    }

    // ---------------------------------------------------------------- Sin bordes

    // ---------------------------------------------------------------- (v2.0) Estilo escritorio

    private bool _desktopStyle;
    public bool IsDesktopStyle => _desktopStyle;

    /// <summary>
    /// Ventana del escritorio de Android Mirror: barra de título normal (mover, minimizar, maximizar, cerrar), una barra de
    /// herramientas fina y sin paneles. El botón "⋯" de la barra muestra los paneles completos.
    /// </summary>
    public void SetDesktopStyle(bool on)
    {
        if (on == _desktopStyle) return;
        var before = on ? (0.0, 0.0, 0.0) : PanelSizes();
        _desktopStyle = on;
        UpdateDesktopBar();
        ApplyPanels(animate: !on);
        if (!on) CompensateWindowSize(before);
        RefocusScreenSoon();
    }

    public void SetModeLabel(string text) => DeskModeButton.Content = text;

    /// <summary>Tamaño en píxeles reales del área donde se ve la app (la pantalla virtual toma este tamaño en modo Tablet / PC).</summary>
    public (int W, int H) ScreenAreaPixels()
    {
        UpdateLayout();
        var d = VisualTreeHelper.GetDpi(this);
        return ((int)Math.Round(ScreenArea.ActualWidth * d.DpiScaleX), (int)Math.Round(ScreenArea.ActualHeight * d.DpiScaleY));
    }

    /// <summary>Cambia el tamaño de la ventana para que el área de la app mida (w × h) píxeles, sin salirse del monitor actual.</summary>
    public void SetScreenAreaPixels(int w, int h)
    {
        if (PresentationSource.FromVisual(this) == null) return;
        var d = VisualTreeHelper.GetDpi(this);
        var cur = ScreenAreaPixels();
        var wa = System.Windows.Forms.Screen.FromHandle(Handle).WorkingArea;
        double areaL = wa.Left / d.DpiScaleX, areaT = wa.Top / d.DpiScaleY, areaW = wa.Width / d.DpiScaleX, areaH = wa.Height / d.DpiScaleY;
        double nw = Math.Min(Width + (w - cur.W) / d.DpiScaleX, areaW * 0.98);
        double nh = Math.Min(Height + (h - cur.H) / d.DpiScaleY, areaH * 0.98);
        double cx = Left + Width / 2, cy = Top + Height / 2;
        Width = Math.Max(MinWidth, nw);
        Height = Math.Max(MinHeight, nh);
        Left = Math.Clamp(cx - Width / 2, areaL, Math.Max(areaL, areaL + areaW - Width));
        Top = Math.Clamp(cy - Height / 2, areaT, Math.Max(areaT, areaT + areaH - Height));
    }

    private void UpdateDesktopBar() =>
        DesktopBar.Visibility = _desktopStyle && !_immersive && !_fullScreen ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>Botón ⧉: ventana sin bordes (sin barra de título, con paneles). Se mueve con la línea • • • de arriba.</summary>
    public void ToggleBorderless()
    {
        if (_immersive) return;   // en inmersivo no hay paneles: se sale con F8 o doble clic en • • •
        SetBorderless(!_borderless, announce: true);
    }

    /// <summary>F8: modo inmersivo (solo la imagen). Al salir regresa a como estaba (con bordes o sin bordes).</summary>
    public void ToggleImmersive() => SetImmersive(!_immersive, announce: true);

    // ---------------------------------------------------------------- (v1.8) Ventana de app

    /// <summary>Ventana de una app (no la transmisión principal): solo las funciones útiles para una app.</summary>
    public bool AppMode { get; private set; }

    public void ConfigureForApp(string appName, ImageSource icon)
    {
        AppMode = true;
        Title = appName;
        Icon = icon;
        // Fuera: lo que es del teléfono completo o de juegos
        var hidden = new HashSet<string> { "notifications", "quicksettings", "collapse", "files", "camera", "gamepad", "touch", "touchedit", "settings", "lock", "unlock", "openapp" };
        foreach (var fe in Descendants(Outer).OfType<FrameworkElement>())
            if (fe.Tag is string tag && hidden.Contains(tag)) fe.Visibility = Visibility.Collapsed;
        LockButton.Visibility = Visibility.Collapsed;
        PinButton.Visibility = Visibility.Visible;
        BorderlessButton.ToolTip = Loc.T("Ventana sin bordes (F8 = modo inmersivo: solo la app)");
        StopButton.ToolTip = Loc.T("Regresar al teléfono (la app sigue abierta ahí)");
        StopButton.Content = "\uE8BB";
        RotateButton.ToolTip = Loc.T("Girar: vertical / horizontal");
        ScreenshotButton.ToolTip = Loc.T("Captura de esta app");
        RecordButton.ToolTip = Loc.T("Grabar video de esta app (clic otra vez para terminar)");
        HomeButton.ToolTip = Loc.T("Reiniciar la app (vuelve a su pantalla de inicio)");
        RecentsButton.ToolTip = Loc.T("Abrir otra app");
        WaitText.Text = Loc.F("Abriendo {0}…", appName);
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root).OfType<DependencyObject>())
        {
            yield return child;
            foreach (var d in Descendants(child)) yield return d;
        }
    }

    public void SetWaitText(string text) => WaitText.Text = text;

    /// <summary>Pruebas automatizadas: lo mismo que presionar el botón de un panel con ese comando.</summary>
    public void TestCommand(string cmd) => CommandRequested?.Invoke(cmd);

    // ---------------------------------------------------------------- (v1.8) Modo inmersivo

    private bool _immersive;
    public bool IsImmersive => _immersive;

    /// <summary>Ancho / alto de la imagen de la app (para ajustar la ventana en modo inmersivo).</summary>
    public double? ContentAspect { get; set; }
    public event Action<bool>? ImmersiveChanged;

    /// <summary>
    /// Solo la app: sin bordes, sin paneles ni pestañas; una línea delgada arriba (•••) para mover la ventana.
    /// La imagen del teléfono se queda del mismo tamaño y en el mismo lugar.
    /// </summary>
    public void SetImmersive(bool on, bool announce, bool keepWindowSize = false)
    {
        if (on == _immersive && !announce) return;
        var changed = on != _immersive;
        var before = ScreenRectDip();
        _immersive = on;
        // sin paneles la ventana puede ser más angosta (si no, el mínimo de 300 dejaría franjas a los lados)
        MinWidth = on ? 140 : 300;
        MinHeight = on ? 180 : 320;
        BorderlessButton.IsChecked = _borderless;
        ImmersiveBar.Visibility = (on || _borderless) && !_fullScreen ? Visibility.Visible : Visibility.Collapsed;
        UpdateDesktopBar();
        // un margen delgado alrededor deja agarrar las orillas para cambiar el tamaño
        ScreenArea.Margin = on ? new Thickness(5, 0, 5, 5) : new Thickness(8);
        if (!_fullScreen) ApplyBorderlessChrome(on || _borderless);
        ApplyPanels(animate: !on);
        if (changed && !keepWindowSize && WindowState == WindowState.Normal && !_fullScreen && before != Rect.Empty)
        {
            // Se ajusta cuando Windows ya aplicó el cambio de marco (con/sin barra de título); si no, se mide mal
            Dispatcher.BeginInvoke(() => KeepImageInPlace(before, on), DispatcherPriority.Loaded);
        }
        if (announce && on)
            ShowToast(Loc.T("Modo inmersivo") + "\n" +
                      Loc.T("Para salir: F8 o doble clic en la línea • • • de arriba") + "\n" +
                      Loc.T("Para mover la ventana: arrastra esa línea"), 5);
        else if (announce)
            ShowToast(Loc.T(_borderless ? "Ventana sin bordes (doble clic en • • • para el modo inmersivo)" : "Modo inmersivo desactivado"));
        if (changed) ImmersiveChanged?.Invoke(on);
        RefocusScreenSoon();
    }

    /// <summary>La imagen de la app queda del mismo tamaño y en el mismo lugar al entrar/salir del modo inmersivo.</summary>
    private void KeepImageInPlace(Rect before, bool immersive)
    {
        for (var pass = 0; pass < 2; pass++)   // segunda pasada: corrige lo que haya cambiado el marco
        {
            var after = ScreenRectDip();
            if (after == Rect.Empty) return;
            var dw = before.Width - after.Width;
            var dh = before.Height - after.Height;
            if (Math.Abs(dw) < 1 && Math.Abs(dh) < 1) break;
            Width = Math.Max(MinWidth, Width + dw);
            Height = Math.Max(MinHeight, Height + dh);
        }
        var now = ScreenRectDip();
        if (now != Rect.Empty)
        {
            Left += before.Left - now.Left;
            Top += before.Top - now.Top;
        }
        // Inmersivo: la ventana se ajusta a la proporción exacta de la app (sin franjas a los lados)
        if (immersive && ContentAspect is double ar && ar > 0)
        {
            UpdateLayout();
            var dw = ScreenArea.ActualHeight * ar - ScreenArea.ActualWidth;
            if (Math.Abs(dw) > 2 && Width + dw >= MinWidth)
            {
                Width += dw;
                Left -= dw / 2;
            }
        }
    }

    /// <summary>Dónde está la imagen del teléfono en la pantalla (en unidades de WPF).</summary>
    private Rect ScreenRectDip()
    {
        UpdateLayout();
        if (ScreenArea.ActualWidth <= 0 || PresentationSource.FromVisual(this) == null) return Rect.Empty;
        var dpi = VisualTreeHelper.GetDpi(this);
        var tl = ScreenArea.PointToScreen(new Point(0, 0));
        return new Rect(tl.X / dpi.DpiScaleX, tl.Y / dpi.DpiScaleY, ScreenArea.ActualWidth, ScreenArea.ActualHeight);
    }

    /// <summary>Doble clic en • • • alterna: inmersivo → ventana sin bordes (con paneles) · sin bordes → inmersivo.</summary>
    private void BarDoubleClick()
    {
        if (_immersive) { SetBorderless(true, announce: false); SetImmersive(false, announce: true); }
        else SetImmersive(true, announce: true);
    }

    public void TestDoubleClickBar() => BarDoubleClick();

    private void ImmersiveBar_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { BarDoubleClick(); return; }
        try { DragMove(); } catch (InvalidOperationException) { /* el botón ya se soltó */ }
    }

    // ---------------------------------------------------------------- (v1.8) Grabación rápida

    public void SetRecording(bool on, TimeSpan elapsed)
    {
        RecordButton.IsChecked = on;
        DeskRecordButton.IsChecked = on;
        RecordButton.Foreground = on ? (Brush)FindResource("AmDanger") : (Brush)FindResource("AmText");
        RecordChip.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        RecordText.Text = elapsed.TotalHours >= 1 ? elapsed.ToString(@"h\:mm\:ss") : elapsed.ToString(@"mm\:ss");
    }

    /// <summary>Activa/desactiva el modo sin bordes. announce = mostrar el aviso de cómo salir.</summary>
    public void SetBorderless(bool on, bool announce)
    {
        var changed = on != _borderless;
        var before = changed && !_immersive ? ScreenRectDip() : Rect.Empty;
        _borderless = on;
        BorderlessButton.IsChecked = on;
        ImmersiveBar.Visibility = (on || _immersive) && !_fullScreen ? Visibility.Visible : Visibility.Collapsed;
        if (!_fullScreen) ApplyBorderlessChrome(on || _immersive);
        if (before != Rect.Empty && WindowState == WindowState.Normal && !_fullScreen)
            Dispatcher.BeginInvoke(() => KeepImageInPlace(before, false), DispatcherPriority.Loaded);
        if (announce && on)
            ShowToast(Loc.T("Ventana sin bordes activada") + "\n" +
                      Loc.T("Para salir: el botón ⧉ del panel izquierdo") + "\n" +
                      Loc.T("Para moverla: arrastra la línea • • • (doble clic = modo inmersivo)"), 5);
        else if (announce)
            ShowToast(Loc.T("Ventana con bordes"));
        if (changed) BorderlessChanged?.Invoke(on);
        RefocusScreenSoon();
    }

    /// <summary>
    /// Quita la barra de título y el marco conservando el cambio de tamaño desde los bordes
    /// (WindowChrome sin zona de título). La pantalla del teléfono no cambia de tamaño.
    /// </summary>
    private void ApplyBorderlessChrome(bool on)
    {
        WindowChrome.SetWindowChrome(this, on
            ? new WindowChrome
            {
                CaptionHeight = 0,
                ResizeBorderThickness = new Thickness(6),
                GlassFrameThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false,
            }
            : null);
    }

    // ---------------------------------------------------------------- Estado

    public void SetDevice(string model)
    {
        _model = model;
        UpdateTitle();
    }

    public void SetInputMode(string mode)
    {
        _mode = mode;
        GamepadButton.IsChecked = mode == "gamepad";
        TouchButton.IsChecked = mode == "touch";
        UpdateTitle();
    }

    public void SetScreenOff(bool off) => ScreenOffButton.IsChecked = off;

    private void UpdateTitle() => Title = $"{_model} — Android Mirror   " + _mode switch
    {
        "gamepad" => Loc.T("🎮 Modo gamepad"),
        "touch" => Loc.T("🎯 Mapeo táctil"),
        _ => Loc.T("⌨ Modo teclado"),
    };

    public void UpdateStatus(PhoneStatus s)
    {
        if (s.Battery >= 0)
        {
            BatteryText.Text = $"{s.Battery}%";
            // Iconos de batería de Segoe: E850..E859 (0–90 %), E83F (100 %); cargando: E85A..E862, E83E
            var step = Math.Clamp(s.Battery / 10, 0, 10);
            BatteryIcon.Text = ((char)(s.Charging ? (step == 10 ? 0xE83E : 0xE85A + step) : (step == 10 ? 0xE83F : 0xE850 + step))).ToString();
            BatteryIcon.Foreground = s.Battery <= 15 && !s.Charging
                ? (System.Windows.Media.Brush)FindResource("AmDanger")
                : (System.Windows.Media.Brush)FindResource("AmText");
            BatteryChip.ToolTip = Loc.F("Batería: {0}% · {1:0.#} °C", s.Battery, s.TemperatureC) +
                                  (s.Charging ? " · " + Loc.T("cargando") : "");
        }
        // Justo después de mover la barra, el teléfono puede reportar todavía el volumen anterior:
        // se respeta el valor elegido por el usuario durante unos segundos para que la barra no "regrese"
        var recentlyChanged = DateTime.Now - _volumeUserAt < TimeSpan.FromSeconds(3);
        if (s.Volume >= 0 && !VolumeSlider.IsMouseCaptureWithin && !_volumeTimer.IsEnabled && !recentlyChanged)
        {
            _updatingVolume = true;
            VolumeSlider.Maximum = Math.Max(1, s.VolumeMax);
            VolumeSlider.Value = s.Volume;
            MuteButton.IsChecked = s.Volume == 0;
            _updatingVolume = false;
        }
        MediaText.Text = s.MediaTitle?.Split(',')[0] ?? "—";
        MediaText.ToolTip = s.MediaTitle;
        PlayButton.Content = s.MediaPlaying ? "\uE769" : "\uE768";
        LockButton.Content = s.Locked || !s.Awake ? "\uE785" : "\uE72E";
        LockButton.ToolTip = Loc.T(s.Locked || !s.Awake ? "Desbloquear el teléfono" : "Bloquear el teléfono");
        LockButton.Tag = s.Locked || !s.Awake ? "unlock" : "lock";
    }

    private void VolumeSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingVolume || !IsLoaded) return;
        _volumeUserAt = DateTime.Now;
        _volumeTimer.Stop();
        _volumeTimer.Start();
    }

    // (v1.8.2) Brillo por software: un Rectangle negro semi-transparente sobre la pantalla
    private bool _updatingBrightness;

    public void SetBrightness(int value)
    {
        if (value < 10) value = 10;
        _updatingBrightness = true;
        BrightnessSlider.Value = value;
        _updatingBrightness = false;
        ApplyBrightness(value);
    }

    // La imagen del teléfono es una ventana Win32 (scrcpy): ningún control WPF se puede dibujar encima de ella.
    // El atenuado es una ventana propia, negra, translúcida y "transparente al ratón", dueña de esta ventana
    // (queda encima de ella, pero debajo de las demás apps) y siempre del tamaño de la imagen.
    private Window? _dim;
    private int _brightness = 100;
    private bool _dimHooked;

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr h, int i);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr h, int i, int v);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int w, int cx, uint flags);

    private void ApplyBrightness(int value)
    {
        _brightness = value;
        // opacidad del negro: 0 = sin cambio (100 %), 0.9 = casi negro (10 %)
        double opacity = (100 - value) / 100.0 * 0.9;
        if (opacity <= 0.01)
        {
            _dim?.Hide();
            return;
        }
        if (!IsLoaded || !IsVisible) return;   // se aplica al terminar de cargar (ver Window_Loaded del brillo)
        if (_dim == null)
        {
            _dim = new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, AllowsTransparency = true,
                Background = Brushes.Transparent, ShowInTaskbar = false, ShowActivated = false, Owner = this,
                Focusable = false, Width = 10, Height = 10,
                Content = new System.Windows.Controls.Border { Background = Brushes.Black, IsHitTestVisible = false },
            };
            _dim.SourceInitialized += (_, _) =>
            {
                var h = new WindowInteropHelper(_dim).Handle;
                // 0x20 TRANSPARENT (el ratón lo atraviesa) | 0x80 TOOLWINDOW | 0x08000000 NOACTIVATE
                SetWindowLong(h, -20, GetWindowLong(h, -20) | 0x20 | 0x80 | 0x08000000);
            };
            if (!_dimHooked)
            {
                _dimHooked = true;
                LocationChanged += (_, _) => PlaceDim();
                SizeChanged += (_, _) => PlaceDim();
                StateChanged += (_, _) => PlaceDim();
                IsVisibleChanged += (_, _) => PlaceDim();
                ScreenHost.SizeChanged += (_, _) => PlaceDim();
                ScreenHost.IsVisibleChanged += (_, _) => PlaceDim();
                Closed += (_, _) => { try { _dim?.Close(); } catch { /* ya cerrada */ } };
            }
        }
        ((System.Windows.Controls.Border)_dim.Content).Opacity = opacity;
        _dim.Show();
        PlaceDim();
    }

    private void PlaceDim()
    {
        if (_dim == null || _brightness >= 100) return;
        try
        {
            if (!IsVisible || WindowState == WindowState.Minimized || !ScreenHost.IsVisible || ScreenHost.ActualWidth < 2)
            {
                if (_dim.IsVisible) _dim.Hide();
                return;
            }
            if (!_dim.IsVisible) _dim.Show();
            var h = new WindowInteropHelper(_dim).Handle;
            if (h == IntPtr.Zero) return;
            var src = PresentationSource.FromVisual(ScreenHost);
            var scale = src?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            var p = ScreenHost.PointToScreen(new Point(0, 0));   // píxeles físicos
            // 0x10 NOACTIVATE | 0x04 NOZORDER | 0x40 SHOWWINDOW
            SetWindowPos(h, IntPtr.Zero, (int)Math.Round(p.X), (int)Math.Round(p.Y),
                (int)Math.Round(ScreenHost.ActualWidth * scale), (int)Math.Round(ScreenHost.ActualHeight * scale), 0x10 | 0x04 | 0x40);
        }
        catch { /* ventana cerrándose */ }
    }

    private void BrightnessSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_updatingBrightness || !IsLoaded) return;
        ApplyBrightness((int)BrightnessSlider.Value);
        // Propagación ocurre desde MainWindow (para sincronizar entre ventanas si el usuario quiere)
        BrightnessChanged?.Invoke((int)BrightnessSlider.Value);
    }

    /// <summary>El usuario movió el slider de brillo (para sincronizar en todas las ventanas).</summary>
    public event Action<int>? BrightnessChanged;

    public void ShowToast(string text, double seconds = 2.2)
    {
        _toastTimer.Interval = TimeSpan.FromSeconds(seconds);
        // Nunca más ancho que la imagen del teléfono: los avisos largos se acomodan en varias líneas
        ToastText.MaxWidth = Math.Max(220, (ScreenHost.ActualWidth > 0 ? ScreenHost.ActualWidth : 400) - 48);
        ToastText.Text = text;
        ToastPopup.IsOpen = false;
        ToastPopup.IsOpen = true;
        RepositionToast();
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    private void RepositionToast()
    {
        if (!ToastPopup.IsOpen) return;
        ToastPopup.VerticalOffset = -Math.Max(0, ScreenHost.ActualHeight / 2 - 40);
        ToastPopup.HorizontalOffset += 0.01;   // fuerza a recolocar el Popup
        ToastPopup.HorizontalOffset -= 0.01;
    }

    // ---------------------------------------------------------------- Paneles

    public void SetPanels(bool left, bool right, bool bottom)
    {
        _left = left;
        _right = right;
        _bottom = bottom;
        ApplyPanels(animate: false);
    }

    public bool AnyPanelVisible => _left || _right || _bottom;

    public void TogglePanel(string which, bool? show = null)
    {
        if (_fullScreen || _immersive) return;
        var before = PanelSizes();
        switch (which)
        {
            case "left": _left = show ?? !_left; break;
            case "right": _right = show ?? !_right; break;
            case "bottom": _bottom = show ?? !_bottom; break;
            case "all":
                var target = show ?? !AnyPanelVisible;
                _left = _right = _bottom = target;
                break;
        }
        ApplyPanels(animate: true);
        CompensateWindowSize(before);
        PanelsChanged?.Invoke(_left, _right, _bottom);
        RefocusScreenSoon();   // ocultar/mostrar paneles (botón, pestaña o Ctrl+Alt+H) no debe quitarle el teclado al teléfono
    }

    private (double L, double R, double B) PanelSizes()
    {
        UpdateLayout();
        return (LeftArea.ActualWidth, RightArea.ActualWidth, BottomArea.ActualHeight);
    }

    /// <summary>Al ocultar/mostrar paneles la ventana cambia de tamaño para que la imagen del teléfono no cambie.</summary>
    private void CompensateWindowSize((double L, double R, double B) before)
    {
        if (WindowState != WindowState.Normal) return;
        var after = PanelSizes();
        var dl = after.L - before.L;
        var dr = after.R - before.R;
        var db = after.B - before.B;
        Left -= dl;
        Width = Math.Max(MinWidth, Width + dl + dr);
        Height = Math.Max(MinHeight, Height + db);
    }

    private void ApplyPanels(bool animate)
    {
        var showAll = !_fullScreen && !_immersive && !_desktopStyle;   // inmersivo / escritorio: ni paneles ni pestañas
        Set(LeftPanel, LeftTab, showAll && _left, showAll);
        Set(RightPanel, RightTab, showAll && _right, showAll);
        Set(BottomPanel, BottomTab, showAll && _bottom, showAll);

        void Set(FrameworkElement panel, FrameworkElement tab, bool visible, bool tabAllowed)
        {
            tab.Visibility = !visible && tabAllowed ? Visibility.Visible : Visibility.Collapsed;
            if (visible)
            {
                panel.Visibility = Visibility.Visible;
                if (animate)
                    panel.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160))
                    {
                        EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut },
                    });
            }
            else
            {
                panel.BeginAnimation(OpacityProperty, null);
                panel.Visibility = Visibility.Collapsed;
            }
        }
    }

    // ---------------------------------------------------------------- Pantalla completa

    public void ToggleFullScreen()
    {
        if (!_fullScreen)
        {
            _savedState = WindowState;
            _savedBounds = new Rect(Left, Top, Width, Height);
            _fullScreen = true;
            ApplyPanels(animate: false);
            ImmersiveBar.Visibility = Visibility.Collapsed;
            DesktopBar.Visibility = Visibility.Collapsed;
            if (_borderless || _immersive) ApplyBorderlessChrome(false);   // la pantalla completa usa su propio estilo
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            if (WindowState == WindowState.Maximized) WindowState = WindowState.Normal;   // para que cubra la barra de tareas
            WindowState = WindowState.Maximized;
            ShowToast(Loc.T("Pantalla completa · F11 o Esc para salir"));
        }
        else
        {
            _fullScreen = false;
            WindowStyle = WindowStyle.SingleBorderWindow;
            ResizeMode = ResizeMode.CanResize;
            if (_borderless || _immersive) ApplyBorderlessChrome(true);    // regresa sin bordes si así estaba
            if (_immersive || _borderless) ImmersiveBar.Visibility = Visibility.Visible;
            UpdateDesktopBar();
            WindowState = WindowState.Normal;
            Left = _savedBounds.Left;
            Top = _savedBounds.Top;
            Width = _savedBounds.Width;
            Height = _savedBounds.Height;
            WindowState = _savedState;
            ApplyPanels(animate: true);
        }
        RefocusScreenSoon();
    }

    // ---------------------------------------------------------------- Pantalla del teléfono

    /// <summary>Tamaño inicial proporcional al teléfono (solo si no hay una posición guardada).</summary>
    public void FitToPhone(double heightOverWidth)
    {
        var area = SystemParameters.WorkArea;
        double w, h;
        if (heightOverWidth >= 1)
        {
            h = Math.Round(area.Height * 0.9);
            w = Math.Round((h - 80) / heightOverWidth + 140);
        }
        else
        {
            // modo escritorio (horizontal)
            w = Math.Round(area.Width * 0.75);
            h = Math.Round((w - 140) * heightOverWidth + 80);
        }
        Width = Math.Min(w, area.Width * 0.95);
        Height = Math.Min(h, area.Height * 0.95);
        Left = area.Left + (area.Width - Width) / 2;
        Top = area.Top + (area.Height - Height) / 2;
    }

    /// <summary>
    /// (v1.9) Al girar la app (vertical ⇄ horizontal): la ventana se queda en el monitor donde está y con el mismo
    /// centro, con la imagen girada (sin saltar al monitor principal ni crecer de más).
    /// </summary>
    public void RotateKeepingMonitor(double newHeightOverWidth)
    {
        if (PresentationSource.FromVisual(this) == null) { FitToPhone(newHeightOverWidth); return; }
        var img = ScreenRectDip();
        if (img == Rect.Empty) { FitToPhone(newHeightOverWidth); return; }
        var dpi = VisualTreeHelper.GetDpi(this);
        var wa = System.Windows.Forms.Screen.FromHandle(Handle).WorkingArea;   // píxeles físicos del monitor actual
        double areaL = wa.Left / dpi.DpiScaleX, areaT = wa.Top / dpi.DpiScaleY;
        double areaW = wa.Width / dpi.DpiScaleX, areaH = wa.Height / dpi.DpiScaleY;

        // lo que no es imagen (marco, paneles, márgenes) se conserva; la imagen se gira
        double chromeW = Width - img.Width, chromeH = Height - img.Height;
        double ar = 1.0 / newHeightOverWidth;                         // ancho / alto de la imagen nueva
        double newImgH = img.Width;                                    // el lado largo pasa a ser el ancho y viceversa
        double newImgW = img.Height;
        if (ar >= 1) { newImgW = Math.Max(img.Width, img.Height); newImgH = newImgW / ar; }
        else { newImgH = Math.Max(img.Width, img.Height); newImgW = newImgH * ar; }
        double w = newImgW + chromeW, h = newImgH + chromeH;
        double k = Math.Min(1.0, Math.Min(areaW * 0.95 / w, areaH * 0.95 / h));
        w = Math.Max(MinWidth, w * k);
        h = Math.Max(MinHeight, h * k);

        double cx = Left + Width / 2, cy = Top + Height / 2;
        Width = w;
        Height = h;
        Left = Math.Clamp(cx - w / 2, areaL, Math.Max(areaL, areaL + areaW - w));
        Top = Math.Clamp(cy - h / 2, areaT, Math.Max(areaT, areaT + areaH - h));
    }

    public async Task AttachAsync(IntPtr scrcpyWindow)
    {
        WaitPanel.Visibility = Visibility.Collapsed;
        ScreenHost.Visibility = Visibility.Visible;
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        ScreenHost.Attach(scrcpyWindow);
        ScreenHost.FocusChild();
    }

    /// <summary>Da el foco del teclado a la pantalla del teléfono (solo si esta ventana es la activa).</summary>
    public void FocusScreen()
    {
        if (IsActive && !_editingText) ScreenHost.FocusChild();
    }

    /// <summary>
    /// Devuelve el teclado a la pantalla del teléfono después de que WPF lo tome (clic en un botón de un panel,
    /// ocultar un panel, volver a la ventana con Alt+Tab…). Se hace un instante después para que gane a WPF.
    /// </summary>
    private void RefocusScreenSoon() =>
        Dispatcher.BeginInvoke(() => RefocusWhenMouseUp(0), DispatcherPriority.ContextIdle);

    /// <summary>
    /// (v1.9.1) Si el foco pasa a la pantalla del teléfono mientras el botón del ratón sigue presionado (el clic que
    /// activa la ventana), WPF pierde el clic y el botón no responde. Se espera a que se suelte el botón.
    /// </summary>
    private void RefocusWhenMouseUp(int tries)
    {
        if (tries < 30 && (Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed
                           || (System.Windows.Forms.Control.MouseButtons & System.Windows.Forms.MouseButtons.Left) != 0))
        {
            var t = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            t.Tick += (_, _) => { t.Stop(); RefocusWhenMouseUp(tries + 1); };
            t.Start();
            return;
        }
        FocusScreen();
    }

    private bool _editingText;   // reservado: si algún día hay un cuadro de texto en esta ventana, no robarle el foco

    /// <summary>Rectángulo (píxeles físicos de pantalla) donde scrcpy dibuja la imagen del teléfono.</summary>
    public Rect VideoRect(int deviceWidth, int deviceHeight)
    {
        if (ScreenHost.ActualWidth <= 0 || deviceWidth <= 0 || deviceHeight <= 0) return Rect.Empty;
        var tl = ScreenHost.PointToScreen(new Point(0, 0));
        var br = ScreenHost.PointToScreen(new Point(ScreenHost.ActualWidth, ScreenHost.ActualHeight));
        var hostW = br.X - tl.X;
        var hostH = br.Y - tl.Y;
        var scale = Math.Min(hostW / deviceWidth, hostH / deviceHeight);
        var w = deviceWidth * scale;
        var h = deviceHeight * scale;
        return new Rect(tl.X + (hostW - w) / 2, tl.Y + (hostH - h) / 2, w, h);
    }

    /// <summary>Centro de la pantalla del teléfono (píxeles físicos), punto donde se fija el ratón capturado.</summary>
    public Point ScreenCenter()
    {
        var tl = ScreenHost.PointToScreen(new Point(0, 0));
        var br = ScreenHost.PointToScreen(new Point(ScreenHost.ActualWidth, ScreenHost.ActualHeight));
        return new Point((tl.X + br.X) / 2, (tl.Y + br.Y) / 2);
    }

    // ---------------------------------------------------------------- Eventos

    private void Command_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string cmd }) return;
        // Al usar cualquier botón de los paneles, el teclado regresa a la pantalla del teléfono
        // (si el comando abre otra ventana —apps, configuración, ayuda— esta deja de ser la activa y no se toca)
        RefocusScreenSoon();
        if (cmd.StartsWith("hide:")) { TogglePanel(cmd[5..], false); return; }
        if (cmd.StartsWith("show:")) { TogglePanel(cmd[5..], true); return; }
        if (cmd == "fullscreen") { ToggleFullScreen(); return; }
        if (cmd == "borderless") { ToggleBorderless(); return; }
        if (cmd == "pin") { Topmost = PinButton.IsChecked == true; return; }
        if (cmd == "deskpin") { Topmost = DeskPinButton.IsChecked == true; return; }
        if (cmd == "deskpanels") { SetDesktopStyle(false); return; }
        // Los botones de estado (gamepad, táctil, pantalla) los actualiza la app cuando el cambio se confirma
        if (sender is ToggleButton t) t.IsChecked = !t.IsChecked;
        CommandRequested?.Invoke(cmd);
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0) FilesDropped?.Invoke(files);
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (AllowClose)
        {
            _volumeTimer.Stop();
            _toastTimer.Stop();
            ToastPopup.IsOpen = false;
            DetachScreen();
            return;
        }
        // Cerrar la ventana = detener la transmisión; la app cierra la ventana al terminar
        e.Cancel = true;
        // (v1.9) Se pide DESPUÉS de terminar este evento: llamar a Close() dentro de Closing lanza una excepción
        // y la ventana se quedaba en negro hasta darle otra vez a la X.
        Dispatcher.BeginInvoke(() => CommandRequested?.Invoke("stop"), DispatcherPriority.Background);
    }
}
