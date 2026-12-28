using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using AndroidMirror.Services;

namespace AndroidMirror;

/// <summary>
/// Capa transparente sobre la imagen del teléfono para el mapeo táctil.
///  - Edición: fondo oscurecido, se agregan/mueven controles y se asignan teclas.
///  - Guías: solo muestra las teclas encima de la imagen y deja pasar los clics.
/// Es una ventana aparte porque WPF no puede dibujar encima de la ventana de scrcpy integrada.
/// </summary>
public sealed class TouchOverlay : Window
{
    private readonly bool _editing;
    private readonly List<TouchControl> _controls;
    private readonly Canvas _canvas = new();
    private readonly CheckBox _autoCheck = new();
    private readonly TextBlock _help = new();
    private int _selected = -1;
    private int _captureStep = -1;          // -1 = no se está capturando; joystick: 0..3
    private Point? _dragStart;

    public List<TouchControl> Controls => _controls;
    public bool AutoActivate => _autoCheck.IsChecked == true;

    public event Action? SaveRequested;
    public event Action? CancelRequested;

    /// <summary>Equivalentes a los botones Guardar / Cancelar (usados por el canal de pruebas).</summary>
    public void RaiseSave() => SaveRequested?.Invoke();
    public void RaiseCancel() => CancelRequested?.Invoke();

    public TouchOverlay(Window owner, IEnumerable<TouchControl> controls, bool editing, string appName, bool autoActivate)
    {
        _editing = editing;
        _controls = controls.Select(Clone).ToList();
        Owner = owner;
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = editing;
        Background = editing ? new SolidColorBrush(Color.FromArgb(0x70, 0, 0, 0)) : Brushes.Transparent;
        FontFamily = (FontFamily)Application.Current.Resources["UiFont"];

        var root = new Grid();
        root.Children.Add(_canvas);
        if (editing)
        {
            root.Children.Add(BuildToolbar(appName, autoActivate));
            _help.Text = Loc.T("Arrastra para mover · Rueda = tamaño · Doble clic = asignar tecla · Supr = borrar");
            _help.Foreground = Brushes.White;
            _help.FontSize = 11;
            _help.Margin = new Thickness(0, 0, 0, 12);
            _help.HorizontalAlignment = HorizontalAlignment.Center;
            _help.VerticalAlignment = VerticalAlignment.Bottom;
            _help.TextWrapping = TextWrapping.Wrap;
            _help.TextAlignment = TextAlignment.Center;
            root.Children.Add(_help);
            PreviewKeyDown += OnKeyDown;   // "Preview" para que Espacio/Enter no activen el botón con foco
            MouseWheel += OnWheel;
        }
        Content = root;
        SizeChanged += (_, _) => Redraw();
        SourceInitialized += (_, _) =>
        {
            if (_editing) return;
            // Guías: no reciben clics ni el foco
            var hwnd = new WindowInteropHelper(this).Handle;
            var ex = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, ex | WS_EX_TRANSPARENT | WS_EX_LAYERED | WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW);
        };
    }

    private static TouchControl Clone(TouchControl c) => new()
    {
        Type = c.Type, X = c.X, Y = c.Y, Radius = c.Radius, Key = c.Key, Keys = c.Keys.ToArray(), Sensitivity = c.Sensitivity,
    };

    /// <summary>Coloca la capa exactamente sobre la imagen del teléfono (rectángulo en píxeles físicos).</summary>
    public void PlaceOver(Rect physical)
    {
        if (physical.IsEmpty) return;
        var source = PresentationSource.FromVisual(Owner);
        var m = source?.CompositionTarget?.TransformFromDevice ?? Matrix.Identity;
        var tl = m.Transform(physical.TopLeft);
        var br = m.Transform(physical.BottomRight);
        Left = tl.X;
        Top = tl.Y;
        Width = Math.Max(10, br.X - tl.X);
        Height = Math.Max(10, br.Y - tl.Y);
    }

    // ---------------------------------------------------------------- Barra de herramientas

    private FrameworkElement BuildToolbar(string appName, bool autoActivate)
    {
        var bar = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Center };
        Button B(string text, Action click, string? style = null)
        {
            var b = new Button { Content = Loc.T(text), Margin = new Thickness(3), Padding = new Thickness(10, 5, 10, 5) };
            if (style != null) b.Style = (Style)Application.Current.Resources[style];
            b.Click += (_, _) => click();
            bar.Children.Add(b);
            return b;
        }
        B("+ Botón", () => Add(new TouchControl { Type = "button", X = 0.8, Y = 0.7 }));
        B("+ Joystick", () => Add(new TouchControl { Type = "joystick", X = 0.18, Y = 0.7, Radius = 0.12, Keys = [0x57, 0x53, 0x41, 0x44] }));
        B("+ Cámara (ratón)", () =>
        {
            if (_controls.Any(c => c.Type == "look")) return;
            Add(new TouchControl { Type = "look", X = 0.65, Y = 0.45, Radius = 0.18 });
        });
        B("Asignar tecla", StartCapture);
        B("Clic izq.", () => AssignMouse(0x01));
        B("Clic der.", () => AssignMouse(0x02));
        B("Borrar", DeleteSelected);

        _autoCheck.Content = Loc.T("Activar al abrir la app");
        _autoCheck.IsChecked = autoActivate;
        _autoCheck.Foreground = Brushes.White;
        _autoCheck.Margin = new Thickness(10, 3, 10, 3);
        bar.Children.Add(_autoCheck);

        B("Guardar", () => SaveRequested?.Invoke(), "PrimaryButton");
        B("Cancelar", () => CancelRequested?.Invoke());

        var panel = new StackPanel { VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(10) };
        panel.Children.Add(new TextBlock
        {
            Text = Loc.F("Mapeo táctil · {0}", appName),
            Foreground = Brushes.White,
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 0, 0, 6),
        });
        panel.Children.Add(new Border
        {
            Child = bar,
            Background = (Brush)Application.Current.Resources["AmPanelBg"],
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(6),
            HorizontalAlignment = HorizontalAlignment.Center,
        });
        return panel;
    }

    private void Add(TouchControl c)
    {
        _controls.Add(c);
        _selected = _controls.Count - 1;
        StartCapture();
    }

    private void StartCapture()
    {
        if (_selected < 0) return;
        _captureStep = 0;
        Focus();
        UpdateHelp();
        Redraw();
    }

    private void AssignMouse(int vk)
    {
        if (_selected < 0 || _controls[_selected].Type != "button") return;
        _controls[_selected].Key = vk;
        _captureStep = -1;
        UpdateHelp();
        Redraw();
    }

    private void DeleteSelected()
    {
        if (_selected < 0) return;
        _controls.RemoveAt(_selected);
        _selected = -1;
        _captureStep = -1;
        UpdateHelp();
        Redraw();
    }

    private void UpdateHelp()
    {
        if (_selected < 0 || _captureStep < 0)
        {
            _help.Text = Loc.T("Arrastra para mover · Rueda = tamaño · Doble clic = asignar tecla · Supr = borrar");
            return;
        }
        var c = _controls[_selected];
        _help.Text = c.Type switch
        {
            "joystick" => Loc.F("Presiona la tecla para: {0}", Loc.T(new[] { "arriba", "abajo", "izquierda", "derecha" }[_captureStep])),
            "look" => Loc.T("La cámara se controla con el ratón. Usa la rueda para cambiar el área."),
            _ => Loc.T("Presiona una tecla (o usa Clic izq. / Clic der.)"),
        };
    }

    // ---------------------------------------------------------------- Entrada (edición)

    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            if (_captureStep >= 0) { _captureStep = -1; UpdateHelp(); Redraw(); }
            else CancelRequested?.Invoke();
            e.Handled = true;
            return;
        }
        if (_selected >= 0 && _captureStep >= 0)
        {
            var vk = KeyInterop.VirtualKeyFromKey(key);
            var c = _controls[_selected];
            if (c.Type == "button")
            {
                c.Key = vk;
                _captureStep = -1;
            }
            else if (c.Type == "joystick")
            {
                var keys = c.Keys.Length == 4 ? c.Keys : new int[4];
                keys[_captureStep] = vk;
                c.Keys = keys;
                _captureStep = _captureStep < 3 ? _captureStep + 1 : -1;
            }
            else _captureStep = -1;
            UpdateHelp();
            Redraw();
            e.Handled = true;
            return;
        }
        if (key == Key.Delete && _selected >= 0)
        {
            DeleteSelected();
            e.Handled = true;
        }
    }

    private void OnWheel(object sender, MouseWheelEventArgs e)
    {
        if (_selected < 0 || _controls[_selected].Type == "button") return;
        var c = _controls[_selected];
        c.Radius = Math.Clamp(c.Radius + (e.Delta > 0 ? 0.01 : -0.01), 0.04, 0.45);
        Redraw();
    }

    // ---------------------------------------------------------------- Dibujo

    private double ShortSide => Math.Min(ActualWidth, ActualHeight);

    public void Redraw()
    {
        _canvas.Children.Clear();
        if (ActualWidth <= 0) return;
        var accent = (SolidColorBrush)Application.Current.Resources["AmAccent"];
        var alpha = (byte)(_editing ? 0xC0 : 0x55);
        var fill = new SolidColorBrush(Color.FromArgb(alpha, accent.Color.R, accent.Color.G, accent.Color.B));
        var textBrush = new SolidColorBrush(Color.FromArgb(_editing ? (byte)0xFF : (byte)0xC0, 255, 255, 255));

        for (var i = 0; i < _controls.Count; i++)
        {
            var c = _controls[i];
            var cx = c.X * ActualWidth;
            var cy = c.Y * ActualHeight;
            var selected = _editing && i == _selected;
            FrameworkElement shape;
            switch (c.Type)
            {
                case "joystick":
                case "look":
                {
                    var r = c.Radius * ShortSide;
                    var grid = new Grid { Width = r * 2, Height = r * 2 };
                    grid.Children.Add(new Ellipse
                    {
                        Fill = new SolidColorBrush(Color.FromArgb((byte)(alpha / 3), 255, 255, 255)),
                        Stroke = selected ? accent : textBrush,
                        StrokeThickness = selected ? 3 : 1.5,
                        StrokeDashArray = c.Type == "look" ? new DoubleCollection { 4, 3 } : null,
                    });
                    if (c.Type == "joystick" && c.Keys.Length == 4)
                    {
                        AddLabel(grid, GamepadWindow.KeyName(c.Keys[0]), VerticalAlignment.Top, HorizontalAlignment.Center, textBrush);
                        AddLabel(grid, GamepadWindow.KeyName(c.Keys[1]), VerticalAlignment.Bottom, HorizontalAlignment.Center, textBrush);
                        AddLabel(grid, GamepadWindow.KeyName(c.Keys[2]), VerticalAlignment.Center, HorizontalAlignment.Left, textBrush);
                        AddLabel(grid, GamepadWindow.KeyName(c.Keys[3]), VerticalAlignment.Center, HorizontalAlignment.Right, textBrush);
                    }
                    else if (c.Type == "look")
                    {
                        grid.Children.Add(new TextBlock
                        {
                            Text = "\uE962", FontFamily = (FontFamily)Application.Current.Resources["IconFont"], FontSize = 20,
                            Foreground = textBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        });
                    }
                    shape = grid;
                    break;
                }
                default:
                {
                    var grid = new Grid { Width = 46, Height = 46 };
                    grid.Children.Add(new Ellipse
                    {
                        Fill = fill,
                        Stroke = selected ? Brushes.White : textBrush,
                        StrokeThickness = selected ? 3 : 1.5,
                    });
                    grid.Children.Add(new TextBlock
                    {
                        Text = c.Key == 0 ? "?" : MouseOrKeyName(c.Key),
                        Foreground = Brushes.White,
                        FontWeight = FontWeights.SemiBold,
                        FontSize = 12,
                        TextAlignment = TextAlignment.Center,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = 42,
                    });
                    shape = grid;
                    break;
                }
            }

            Canvas.SetLeft(shape, cx - shape.Width / 2);
            Canvas.SetTop(shape, cy - shape.Height / 2);
            if (_editing)
            {
                var index = i;
                shape.Cursor = Cursors.SizeAll;
                shape.MouseLeftButtonDown += (s, e) =>
                {
                    _selected = index;
                    if (e.ClickCount == 2) { StartCapture(); e.Handled = true; return; }
                    _dragStart = e.GetPosition(_canvas);
                    ((UIElement)s).CaptureMouse();
                    Redraw();
                    e.Handled = true;
                };
                shape.MouseMove += (s, e) =>
                {
                    if (_dragStart == null || !((UIElement)s).IsMouseCaptured) return;
                    var p = e.GetPosition(_canvas);
                    _controls[index].X = Math.Clamp(p.X / ActualWidth, 0.01, 0.99);
                    _controls[index].Y = Math.Clamp(p.Y / ActualHeight, 0.01, 0.99);
                    Canvas.SetLeft((UIElement)s, p.X - ((FrameworkElement)s).Width / 2);
                    Canvas.SetTop((UIElement)s, p.Y - ((FrameworkElement)s).Height / 2);
                };
                shape.MouseLeftButtonUp += (s, _) =>
                {
                    _dragStart = null;
                    ((UIElement)s).ReleaseMouseCapture();
                    Redraw();
                };
                shape.MouseRightButtonDown += (_, e) =>
                {
                    _selected = index;
                    DeleteSelected();
                    e.Handled = true;
                };
            }
            _canvas.Children.Add(shape);
        }
    }

    private static void AddLabel(Grid g, string text, VerticalAlignment v, HorizontalAlignment h, Brush brush) =>
        g.Children.Add(new TextBlock
        {
            Text = text, Foreground = brush, FontWeight = FontWeights.SemiBold, FontSize = 11,
            VerticalAlignment = v, HorizontalAlignment = h, Margin = new Thickness(6),
        });

    public static string MouseOrKeyName(int vk) => vk switch
    {
        0x01 => Loc.T("Clic izq."),
        0x02 => Loc.T("Clic der."),
        0x04 => Loc.T("Clic central"),
        0x05 => "X1",
        0x06 => "X2",
        _ => GamepadWindow.KeyName(vk),
    };

    private const int GWL_EXSTYLE = -20;
    private const int WS_EX_TRANSPARENT = 0x20, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x8000000, WS_EX_TOOLWINDOW = 0x80;
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hwnd, int index, int value);
}
