using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using AndroidMirror.Controls;
using AndroidMirror.Services;

namespace AndroidMirror;

/// <summary>
/// (v2.1) Ventana interna del escritorio: una ventana hija Win32 (HwndSource) del <see cref="DesktopWindow"/> con barra de
/// título propia, bordes para redimensionar y, dentro, la imagen de scrcpy. Al ser hija Win32, Windows ordena las
/// ventanas hermanas (traer al frente funciona) y la imagen de scrcpy no se tapa con otros elementos de WPF.
/// </summary>
public sealed class AppFrame : IDisposable
{
    public const double BorderDip = 6, TitleDip = 36;

    private readonly IntPtr _parent;
    private readonly HwndSource _source;
    private readonly Func<(int X, int Y, int W, int H)> _area;     // zona del escritorio (píxeles, relativa al padre)
    private readonly Func<double> _scale;                          // escala DPI del escritorio
    private readonly Grid _root = new();
    private readonly Border _titleBar = new();
    private readonly TextBlock _title = new();
    private readonly Image _icon = new() { Width = 18, Height = 18, VerticalAlignment = VerticalAlignment.Center };
    private readonly Dictionary<string, Button> _tools = [];
    private readonly List<(string Id, string Content, bool IsGlyph, string Tip, Action Click)> _toolDefs = [];
    private readonly TextBlock _wait = new();
    private readonly DispatcherTimer _toastTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private string _titleText;
    private string _style;
    private bool _active;
    private (int X, int Y, int W, int H)? _restore;
    private bool _snapped;

    public ExternalWindowHost Screen { get; } = new() { Visibility = Visibility.Collapsed };
    public IntPtr Handle => _source.Handle;
    public Dispatcher Dispatcher => _root.Dispatcher;

    /// <summary>Si está maximizada o ajustada a un borde, vuelve a su tamaño normal (sin avisar).</summary>
    public void RestoreFromMaximize()
    {
        if (_restore is not { } rs) return;
        _restore = null; _snapped = false;
        SetBoundsCore(rs.X, rs.Y, rs.W, rs.H);
    }
    public IntPtr ScreenChild => Screen.ChildHandle;
    public string Title { get => _titleText; set { _titleText = value; _title.Text = value; } }
    public bool IsMaximized => _restore != null && !_snapped;
    public bool IsMinimized { get; private set; }
    public int MinWidth { get; set; } = 300;
    public int MinHeight { get; set; } = 240;
    /// <summary>Si es mayor que 0, al redimensionar se conserva la proporción ancho / alto del contenido (modo Móvil).</summary>
    public double ContentAspect { get; set; }

    public static Action<string>? Trace;
    public event Action? CloseRequested;
    public event Action? MinimizeRequested;
    /// <summary>El usuario la trajo al frente (clic en la ventana).</summary>
    public event Action? Activated;
    /// <summary>Terminó de moverse o de cambiar de tamaño (guardar posición, reacomodar la app).</summary>
    public event Action? BoundsChanged;
    /// <summary>Se está redimensionando con el ratón (varias veces por segundo): la app se reacomoda cuando el usuario hace una pausa.</summary>
    public event Action? BoundsChanging;

    public AppFrame(IntPtr parent, string title, ImageSource? icon, (int X, int Y, int W, int H) bounds, string style,
                    Func<(int X, int Y, int W, int H)> area, Func<double> scale)
    {
        _parent = parent;
        _area = area;
        _scale = scale;
        _style = style;
        _titleText = title;
        var origin = new POINT { X = bounds.X, Y = bounds.Y };
        ClientToScreen(parent, ref origin);
        var p = new HwndSourceParameters("AMFrame", bounds.W, bounds.H)
        {
            ParentWindow = parent,   // con WS_POPUP el "padre" es el dueño: la ventana siempre queda encima del escritorio y se oculta con él
            PositionX = origin.X,
            PositionY = origin.Y,
            WindowStyle = unchecked((int)0x80000000 | 0x10000000 | 0x02000000),   // POPUP | VISIBLE | CLIPCHILDREN
            ExtendedWindowStyle = 0x00000080,                                      // TOOLWINDOW (sin botón en la barra de tareas de Windows)
        };
        _source = new HwndSource(p) { SizeToContent = SizeToContent.Manual };
        _source.AddHook(Hook);
        if (icon != null) _icon.Source = icon;
        _toastTimer.Tick += (_, _) => { _toastTimer.Stop(); _title.Text = _titleText; };

        BuildUi();
        _source.RootVisual = _root;
        // sombra y esquinas redondeadas del propio Windows (DWM): fluido al mover, sin recortes manuales
        var margins = new MARGINS { L = 1, R = 1, T = 1, B = 1 };
        try { DwmExtendFrameIntoClientArea(_source.Handle, ref margins); } catch { /* sin DWM */ }
        ApplyRegion();
    }

    /// <summary>Se está arrastrando o redimensionando con el ratón: los avisos de "cambió el tamaño" esperan al final.</summary>
    public bool IsInteracting => _moving || _resizing;
    private bool _resizing;

    // ---------------------------------------------------------------- Interfaz

    private void BuildUi()
    {
        _root.SetResourceReference(Panel.BackgroundProperty, "AmCardBg");
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(TitleDip) });
        _root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _titleBar.SetResourceReference(Panel.BackgroundProperty, "AmWindowBg");
        _titleBar.MouseLeftButtonDown += TitleDown;
        _titleBar.MouseMove += TitleMove;
        _titleBar.MouseLeftButtonUp += TitleUp;
        Grid.SetRow(_titleBar, 0);
        _root.Children.Add(_titleBar);
        BuildTitleBar();

        // contenido (con un margen para que ahí se puedan tomar los bordes de redimensión)
        var content = new Grid { Margin = new Thickness(BorderDip, 0, BorderDip, BorderDip) };
        _wait.HorizontalAlignment = HorizontalAlignment.Center;
        _wait.VerticalAlignment = VerticalAlignment.Center;
        _wait.TextWrapping = TextWrapping.Wrap;
        _wait.TextAlignment = TextAlignment.Center;
        _wait.Margin = new Thickness(20);
        _wait.SetResourceReference(TextBlock.ForegroundProperty, "AmText2");
        content.Children.Add(_wait);
        content.Children.Add(Screen);
        Grid.SetRow(content, 1);
        _root.Children.Add(content);

        // bordes y esquinas de redimensión
        AddGrip(HorizontalAlignment.Left, VerticalAlignment.Stretch, Cursors.SizeWE, Edge.Left);
        AddGrip(HorizontalAlignment.Right, VerticalAlignment.Stretch, Cursors.SizeWE, Edge.Right);
        AddGrip(HorizontalAlignment.Stretch, VerticalAlignment.Top, Cursors.SizeNS, Edge.Top, 4);
        AddGrip(HorizontalAlignment.Stretch, VerticalAlignment.Bottom, Cursors.SizeNS, Edge.Bottom);
        AddGrip(HorizontalAlignment.Left, VerticalAlignment.Top, Cursors.SizeNWSE, Edge.Left | Edge.Top, 10);
        AddGrip(HorizontalAlignment.Right, VerticalAlignment.Top, Cursors.SizeNESW, Edge.Right | Edge.Top, 10);
        AddGrip(HorizontalAlignment.Left, VerticalAlignment.Bottom, Cursors.SizeNESW, Edge.Left | Edge.Bottom, 10);
        AddGrip(HorizontalAlignment.Right, VerticalAlignment.Bottom, Cursors.SizeNWSE, Edge.Right | Edge.Bottom, 10);
    }

    /// <summary>(Re)construye la barra de título según el estilo: Mac = semáforo a la izquierda; Windows = botones a la derecha.</summary>
    private void BuildTitleBar()
    {
        _tools.Clear();
        var mac = _style == "mac";
        var dock = new DockPanel { LastChildFill = true };

        // ---- botones de ventana
        UIElement[] caption;
        if (mac)
        {
            var glyphs = new List<TextBlock>();
            UIElement Dot(string color, string tip, string glyph, Action click)
            {
                var g = new Grid { Width = 13, Height = 13, Margin = new Thickness(0, 0, 8, 0), ToolTip = tip, Cursor = Cursors.Hand, Background = Brushes.Transparent };
                g.Children.Add(new Ellipse { Fill = (SolidColorBrush)new BrushConverter().ConvertFromString(color)!, Stroke = new SolidColorBrush(Color.FromArgb(0x50, 0, 0, 0)), StrokeThickness = 0.5 });
                var t = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 7, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Color.FromArgb(0xC0, 0, 0, 0)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Visibility = Visibility.Collapsed, IsHitTestVisible = false };
                glyphs.Add(t);
                g.Children.Add(t);
                g.MouseLeftButtonUp += (_, ev) => { click(); ev.Handled = true; };
                g.MouseLeftButtonDown += (_, ev) => ev.Handled = true;
                return g;
            }
            var lights = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 8, 0), Background = Brushes.Transparent };
            lights.Children.Add(Dot("#FF5F57", Loc.T("Cerrar"), "\uE711", () => CloseRequested?.Invoke()));
            lights.Children.Add(Dot("#FEBC2E", Loc.T("Minimizar (la ventana queda en el dock; haz clic en su ícono para volver)"), "\uE921", () => MinimizeRequested?.Invoke()));
            lights.Children.Add(Dot("#28C840", Loc.T("Maximizar / restaurar"), "\uE739", ToggleMaximize));
            // como en macOS: al pasar el ratón por el grupo, los tres botones muestran su símbolo
            lights.MouseEnter += (_, _) => { foreach (var gl in glyphs) gl.Visibility = Visibility.Visible; };
            lights.MouseLeave += (_, _) => { foreach (var gl in glyphs) gl.Visibility = Visibility.Collapsed; };
            DockPanel.SetDock(lights, Dock.Left);
            caption = [lights];
        }
        else
        {
            Button Cap(string glyph, string tip, Action click, bool danger = false)
            {
                var b = new Button
                {
                    Content = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 10 },
                    Width = 44, Padding = new Thickness(0), ToolTip = tip, BorderThickness = new Thickness(0), Background = Brushes.Transparent,
                    Style = (Style)Application.Current.Resources["IconButton"],
                };
                b.Click += (_, _) => click();
                if (danger)
                {
                    b.MouseEnter += (_, _) => b.Background = new SolidColorBrush(Color.FromRgb(0xC4, 0x2B, 0x1C));
                    b.MouseLeave += (_, _) => b.Background = Brushes.Transparent;
                }
                DockPanel.SetDock(b, Dock.Right);
                return b;
            }
            caption = [Cap("\uE711", Loc.T("Cerrar"), () => CloseRequested?.Invoke(), true), Cap("\uE739", Loc.T("Maximizar / restaurar"), ToggleMaximize), Cap("\uE921", Loc.T("Minimizar"), () => MinimizeRequested?.Invoke())];
        }
        foreach (var c in caption) dock.Children.Add(c);

        // ---- herramientas (a la derecha del título; en Windows, antes de los botones de ventana)
        var tools = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 4, 0) };
        foreach (var (id, content, isGlyph, tip, click) in _toolDefs)
        {
            var b = new Button
            {
                Style = (Style)Application.Current.Resources["IconButton"], Height = 26, Margin = new Thickness(1, 0, 1, 0), ToolTip = tip,
                Padding = isGlyph ? new Thickness(0) : new Thickness(8, 0, 8, 0), MinWidth = isGlyph ? 30 : 0,
                Content = isGlyph
                    ? new TextBlock { Text = content, FontFamily = new FontFamily("Segoe MDL2 Assets"), FontSize = 13 }
                    : new TextBlock { Text = content, FontSize = 12, FontFamily = new FontFamily("Segoe UI") },
            };
            b.Click += (_, _) => click();
            _tools[id] = b;
            tools.Children.Add(b);
        }
        DockPanel.SetDock(tools, Dock.Right);
        dock.Children.Add(tools);

        // ---- ícono y título
        var head = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(mac ? 0 : 10, 0, 8, 0) };
        _icon.Margin = new Thickness(0, 0, 8, 0);
        if (_icon.Parent is Panel old) old.Children.Remove(_icon);
        head.Children.Add(_icon);
        _title.Text = _titleText;
        _title.VerticalAlignment = VerticalAlignment.Center;
        _title.FontSize = 12;
        _title.FontWeight = mac ? FontWeights.SemiBold : FontWeights.Normal;
        _title.TextTrimming = TextTrimming.CharacterEllipsis;
        _title.SetResourceReference(TextBlock.ForegroundProperty, "AmText");
        if (_title.Parent is Panel old2) old2.Children.Remove(_title);
        head.Children.Add(_title);
        dock.Children.Add(head);

        _titleBar.Child = dock;
        _titleBar.Opacity = 1;
        _title.Opacity = _active ? 1 : 0.6;
    }

    /// <summary>Agrega un botón a la barra de título (glifo de Segoe MDL2 o texto corto).</summary>
    public void AddTool(string id, string content, bool isGlyph, string tip, Action click)
    {
        _toolDefs.Add((id, content, isGlyph, tip, click));
        BuildTitleBar();
    }

    public void SetToolContent(string id, string text)
    {
        if (_tools.TryGetValue(id, out var b) && b.Content is TextBlock t) t.Text = text;
        for (var i = 0; i < _toolDefs.Count; i++)
            if (_toolDefs[i].Id == id) _toolDefs[i] = _toolDefs[i] with { Content = text };
    }

    /// <summary>Solo pruebas: pulsa una herramienta de la barra de título.</summary>
    public void RaiseTool(string id) { foreach (var t in _toolDefs) if (t.Id == id) t.Click(); }

    public void SetStyle(string style)
    {
        if (_style == style) return;
        _style = style;
        BuildTitleBar();
    }

    public void SetActive(bool active)
    {
        _active = active;
        _title.Opacity = active ? 1 : 0.6;
    }

    public void SetIcon(ImageSource icon) => _icon.Source = icon;
    public void SetWaitText(string text) { _wait.Text = text; _wait.Visibility = Visibility.Visible; }

    /// <summary>Avisos breves: se muestran en la barra de título (encima de la imagen no se puede dibujar).</summary>
    public void ShowToast(string text, double seconds = 3)
    {
        _title.Text = text;
        _toastTimer.Interval = TimeSpan.FromSeconds(seconds);
        _toastTimer.Stop();
        _toastTimer.Start();
    }

    public async Task AttachAsync(IntPtr scrcpyWindow)
    {
        _wait.Visibility = Visibility.Collapsed;
        Screen.Visibility = Visibility.Visible;
        await _root.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Render);
        Screen.Attach(scrcpyWindow);
        Screen.FocusChild();
    }

    // ---------------------------------------------------------------- Mover

    private bool _moving;
    private POINT _dragCursor;
    private (int X, int Y) _dragOrigin;

    private void TitleDown(object sender, MouseButtonEventArgs e)
    {
        BringToFront();
        if (e.ClickCount == 2) { ToggleMaximize(); return; }
        GetCursorPos(out _dragCursor);
        GetRect(out var r);
        _dragOrigin = (r.Left, r.Top);
        _moving = true;
        _titleBar.CaptureMouse();
    }

    private void TitleMove(object sender, MouseEventArgs e)
    {
        if (!_moving || e.LeftButton != MouseButtonState.Pressed) return;
        GetCursorPos(out var c);
        if (IsMaximized || _snapped)
        {
            // arrastrar una ventana maximizada / ajustada: se restaura bajo el cursor
            if (Math.Abs(c.X - _dragCursor.X) + Math.Abs(c.Y - _dragCursor.Y) < 6) return;
            var rs = _restore ?? GetBounds();
            var rel = (double)(_dragCursor.X - _dragOrigin.X) / Math.Max(1, GetBounds().W);
            _restore = null; _snapped = false;
            var nx = (int)(_dragCursor.X - rs.W * rel);
            Place(nx, _dragOrigin.Y, rs.W, rs.H, 0x0004 | 0x0010);
            ApplyRegion();
            _dragOrigin = (nx, _dragOrigin.Y);
        }
        var a = _area();
        GetRect(out var r);
        var w = r.Right - r.Left;
        // la ventana siempre queda completa dentro del escritorio (es una ventana de Windows aparte: no se puede recortar)
        var x = Math.Clamp(_dragOrigin.X + c.X - _dragCursor.X, a.X, Math.Max(a.X, a.X + a.W - w));
        var y = Math.Clamp(_dragOrigin.Y + c.Y - _dragCursor.Y, a.Y, a.Y + Math.Max(0, a.H - (r.Bottom - r.Top)));
        Place(x, y, 0, 0, 0x0001 | 0x0004 | 0x0010);   // NOSIZE | NOZORDER | NOACTIVATE
    }

    private void TitleUp(object sender, MouseButtonEventArgs e)
    {
        if (!_moving) return;
        _moving = false;
        _titleBar.ReleaseMouseCapture();
        // ajuste a los bordes del escritorio: arriba = maximizar, izquierda / derecha = mitad
        GetCursorPos(out var c);
        var a = _area();
        var p = new POINT { X = c.X, Y = c.Y };
        ScreenToClient(_parent, ref p);
        var s = _scale();
        var t = (int)(10 * s);
        if (p.Y <= a.Y + t && !IsMaximized) { ToggleMaximize(); return; }
        if (p.X <= a.X + t) { Snap(true); return; }
        if (p.X >= a.X + a.W - t) { Snap(false); return; }
        BoundsChanged?.Invoke();
    }

    private void Snap(bool left)
    {
        var a = _area();
        _restore ??= GetBounds();
        _snapped = true;
        SetBoundsCore(left ? a.X : a.X + a.W / 2, a.Y, a.W / 2, a.H);
        BoundsChanged?.Invoke();
    }

    // ---------------------------------------------------------------- Redimensionar

    [Flags] private enum Edge { None = 0, Left = 1, Right = 2, Top = 4, Bottom = 8 }

    private void AddGrip(HorizontalAlignment h, VerticalAlignment v, Cursor cursor, Edge edge, double size = BorderDip)
    {
        var g = new Border
        {
            Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)),   // casi invisible pero que recibe el ratón
            HorizontalAlignment = h, VerticalAlignment = v, Cursor = cursor,
            Width = h == HorizontalAlignment.Stretch ? double.NaN : size,
            Height = v == VerticalAlignment.Stretch ? double.NaN : size,
        };
        Grid.SetRowSpan(g, 2);
        Panel.SetZIndex(g, 5);
        POINT start = default; (int X, int Y, int W, int H) orig = default; var active = false;
        g.MouseLeftButtonDown += (_, e) =>
        {
            BringToFront();
            if (IsMaximized) return;
            GetCursorPos(out start);
            orig = GetBounds();
            active = true;
            _resizing = true;
            g.CaptureMouse();
            e.Handled = true;
        };
        g.MouseMove += (_, e) =>
        {
            if (!active || e.LeftButton != MouseButtonState.Pressed) return;
            GetCursorPos(out var c);
            int dx = c.X - start.X, dy = c.Y - start.Y;
            var a = _area();
            int x = orig.X, y = orig.Y, w = orig.W, hh = orig.H;
            if (edge.HasFlag(Edge.Right)) w = Math.Max(MinWidth, orig.W + dx);
            if (edge.HasFlag(Edge.Bottom)) hh = Math.Max(MinHeight, orig.H + dy);
            if (edge.HasFlag(Edge.Left)) { w = Math.Max(MinWidth, orig.W - dx); x = orig.X + orig.W - w; }
            if (edge.HasFlag(Edge.Top)) { hh = Math.Max(MinHeight, orig.H - dy); y = orig.Y + orig.H - hh; }
            if (y < a.Y) { hh -= a.Y - y; y = a.Y; }                       // no sale por arriba
            if (y + hh > a.Y + a.H) hh = a.Y + a.H - y;                    // ni por debajo del escritorio (cubriría el dock)
            if (hh < MinHeight) hh = MinHeight;
            if (x < a.X) { w -= a.X - x; x = a.X; }                        // ni fuera de los lados
            if (x + w > a.X + a.W) w = a.X + a.W - x;
            if (ContentAspect > 0) ConstrainAspect(ref x, ref y, ref w, ref hh, orig, edge, a);
            Place(x, y, w, hh, 0x0004 | 0x0010);
            BoundsChanging?.Invoke();
        };
        g.MouseLeftButtonUp += (_, _) =>
        {
            if (!active) return;
            active = false;
            _resizing = false;
            g.ReleaseMouseCapture();
            _snapped = false; _restore = null;
            ApplyRegion();
            BoundsChanged?.Invoke();
        };
        _root.Children.Add(g);
    }

    /// <summary>Modo Móvil: el ancho / alto del contenido se conserva al redimensionar.</summary>
    private void ConstrainAspect(ref int x, ref int y, ref int w, ref int h, (int X, int Y, int W, int H) orig, Edge edge, (int X, int Y, int W, int H) a)
    {
        var s = _scale();
        var chrome = ChromePx(s);
        var targetW = (int)Math.Round((h - chrome.H) * ContentAspect) + chrome.W;
        var targetH = (int)Math.Round((w - chrome.W) / ContentAspect) + chrome.H;
        if (edge.HasFlag(Edge.Left) || edge.HasFlag(Edge.Right))
        {
            if (edge is Edge.Left or Edge.Right) { h = Math.Min(targetH, a.Y + a.H - y); w = (int)Math.Round((h - chrome.H) * ContentAspect) + chrome.W; }
            else if (Math.Abs(targetW - w) > Math.Abs(targetH - h)) h = targetH; else w = targetW;
        }
        else w = targetW;
        if (edge.HasFlag(Edge.Left)) x = orig.X + orig.W - w;
        if (edge.HasFlag(Edge.Top)) y = orig.Y + orig.H - h;
    }

    // ---------------------------------------------------------------- Posición, tamaño y orden

    private (int W, int H) ChromePx(double s) => ((int)Math.Round(2 * BorderDip * s), (int)Math.Round((TitleDip + BorderDip) * s));

    /// <summary>Tamaño en píxeles reales del área donde se ve la app.</summary>
    public (int W, int H) ContentPixels()
    {
        var b = GetBounds();
        var c = ChromePx(_scale());
        return (Math.Max(0, b.W - c.W), Math.Max(0, b.H - c.H));
    }

    /// <summary>Tamaño de ventana que da (w × h) píxeles de contenido.</summary>
    public (int W, int H) OuterFor(int contentW, int contentH)
    {
        var c = ChromePx(_scale());
        return (contentW + c.W, contentH + c.H);
    }

    public void BringToFront()
    {
        SetWindowPos(Handle, IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);   // HWND_TOP, NOMOVE | NOSIZE | NOACTIVATE
        // que sea también la ventana activa de Windows (si no, el sondeo de foco la devolvería atrás); solo si el foco ya era de esta app
        if (IsOurForeground() && GetForegroundWindow() != Handle) SetForegroundWindow(Handle);
        Activated?.Invoke();
        Screen.FocusChild();
    }

    private static bool IsOurForeground()
    {
        var fg = GetForegroundWindow();
        if (fg == IntPtr.Zero) return false;
        GetWindowThreadProcessId(fg, out var pid);
        return pid == (uint)Environment.ProcessId;
    }

    /// <summary>Mueve la ventana (la del escritorio se movió): desplazamiento en píxeles de pantalla.</summary>
    public void OffsetScreen(int dx, int dy)
    {
        GetWindowRect(Handle, out var r);
        SetWindowPos(Handle, IntPtr.Zero, r.Left + dx, r.Top + dy, 0, 0, 0x0001 | 0x0004 | 0x0010);
    }

    /// <summary>Cambia posición y tamaño (se mantiene dentro del escritorio) y avisa para reacomodar la app.</summary>
    public void SetBounds(int x, int y, int w, int h, bool notify = true)
    {
        _snapped = false; _restore = null;
        SetBoundsCore(x, y, w, h);
        if (notify) BoundsChanged?.Invoke();
    }

    private void SetBoundsCore(int x, int y, int w, int h)
    {
        var a = _area();
        w = Math.Clamp(w, MinWidth, Math.Max(MinWidth, a.W));
        h = Math.Clamp(h, MinHeight, Math.Max(MinHeight, a.H));
        y = Math.Clamp(y, a.Y, a.Y + Math.Max(0, a.H - h));
        x = Math.Clamp(x, a.X, a.X + Math.Max(0, a.W - w));
        Place(x, y, w, h, 0x0004 | 0x0010);
        ApplyRegion();
    }

    /// <summary>Posición y tamaño en píxeles, relativos al padre.</summary>
    public (int X, int Y, int W, int H) GetBounds()
    {
        GetRect(out var r);
        return (r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    /// <summary>Posición y tamaño "normales" (si está maximizada o ajustada a un borde, los de antes).</summary>
    public (int X, int Y, int W, int H) NormalBounds => _restore ?? GetBounds();

    public void ToggleMaximize()
    {
        var a = _area();
        if (_restore is { } rs)
        {
            _restore = null; _snapped = false;
            SetBoundsCore(rs.X, rs.Y, rs.W, rs.H);
        }
        else
        {
            _restore = GetBounds();
            SetBoundsCore(a.X, a.Y, a.W, a.H);
        }
        BringToFront();
        BoundsChanged?.Invoke();
    }

    /// <summary>El escritorio cambió de tamaño: la ventana maximizada lo sigue y las demás se acomodan dentro.</summary>
    public void OnAreaChanged()
    {
        var a = _area();
        if (IsMaximized) SetBoundsCore(a.X, a.Y, a.W, a.H);
        else { var b = GetBounds(); SetBoundsCore(b.X, b.Y, b.W, b.H); }
        BoundsChanged?.Invoke();
    }

    public void Minimize()
    {
        IsMinimized = true;
        ShowWindow(Handle, 0);
    }

    public void Restore()
    {
        IsMinimized = false;
        ShowWindow(Handle, 5);
        BringToFront();
    }

    /// <summary>Oculta / muestra la ventana sin cambiar su estado (p. ej. mientras está abierto el Launchpad).</summary>
    public void SetHiddenTemporarily(bool hidden)
    {
        if (IsMinimized) return;
        ShowWindow(Handle, hidden ? 0 : 5);
    }

    /// <summary>Esquinas redondeadas (la región de una ventana hija recorta su contenido).</summary>
    public void ApplyRegion()
    {
        // DWMWA_WINDOW_CORNER_PREFERENCE: 2 = redondeadas, 1 = rectas (maximizada / ajustada a un borde)
        var pref = (IsMaximized || _snapped) ? 1 : 2;
        try { DwmSetWindowAttribute(Handle, 33, ref pref, 4); } catch { /* Windows 10: esquinas rectas */ }
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        switch (msg)
        {
            case 0x0021:   // WM_MOUSEACTIVATE
                BringToFront();
                break;
            case 0x0006:   // WM_ACTIVATE: el usuario cambió a esta ventana (clic, Alt+Tab…)
                if ((wParam.ToInt64() & 0xFFFF) != 0) _root.Dispatcher.BeginInvoke(() => { Activated?.Invoke(); Screen.FocusChild(); }, DispatcherPriority.Input);
                break;

        }
        return IntPtr.Zero;
    }

    public void Dispose()
    {
        _toastTimer.Stop();
        try { Screen.Detach(); } catch { /* ya liberada */ }
        try { _source.Dispose(); } catch { /* ya liberada */ }
    }

    // ---------------------------------------------------------------- Win32
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr h, ref POINT p);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [StructLayout(LayoutKind.Sequential)] private struct MARGINS { public int L, R, T, B; }
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS m);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);

    /// <summary>SetWindowPos con posición en coordenadas del cliente del escritorio (la ventana es de nivel superior: usa pantalla).</summary>
    private void Place(int x, int y, int w, int h, uint flags)
    {
        var p = new POINT { X = x, Y = y };
        ClientToScreen(_parent, ref p);
        SetWindowPos(Handle, IntPtr.Zero, p.X, p.Y, w, h, flags);
    }

    /// <summary>Rectángulo de la ventana en coordenadas del padre.</summary>
    private void GetRect(out RECT r)
    {
        GetWindowRect(Handle, out r);
        var tl = new POINT { X = r.Left, Y = r.Top };
        var br = new POINT { X = r.Right, Y = r.Bottom };
        ScreenToClient(_parent, ref tl);
        ScreenToClient(_parent, ref br);
        r = new RECT { Left = tl.X, Top = tl.Y, Right = br.X, Bottom = br.Y };
    }
}
