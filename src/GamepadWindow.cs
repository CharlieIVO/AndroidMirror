using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AndroidMirror.Services;

namespace AndroidMirror;

/// <summary>Ventana para asignar una tecla a cada botón del gamepad.</summary>
public sealed class GamepadWindow : Window
{
    private readonly PadPreset _preset;
    private readonly Dictionary<PadControl, int[]> _keys;
    private readonly Dictionary<PadControl, Button> _buttons = [];
    private PadControl? _capturing;

    public Dictionary<PadControl, int[]> Result => _keys;

    public GamepadWindow(PadPreset preset, Dictionary<PadControl, int[]> current)
    {
        _preset = preset;
        _keys = current.ToDictionary(k => k.Key, k => k.Value.ToArray());

        Title = Loc.T("Configurar teclas del gamepad");
        Width = 460;
        Height = 720;
        MinWidth = 380;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        FontFamily = new FontFamily("Segoe UI");
        Background = new SolidColorBrush(Color.FromRgb(0xF3, 0xF4, 0xF6));
        PreviewKeyDown += OnPreviewKeyDown;
        // También se pueden asignar botones del ratón (mientras se espera una tecla)
        PreviewMouseDown += (_, e) =>
        {
            if (_capturing is not { } c) return;
            var vk = e.ChangedButton switch
            {
                MouseButton.Left => 0x01, MouseButton.Right => 0x02, MouseButton.Middle => 0x04,
                MouseButton.XButton1 => 0x05, _ => 0x06,
            };
            _keys[c] = [vk];
            _capturing = null;
            e.Handled = true;
            RefreshButtons();
        };
        ThemeManager.Attach(this);

        var grid = new Grid { Margin = new Thickness(4, 0, 4, 0) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(170) });
        var row = 0;
        foreach (var c in GamepadMapping.AllControls)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var label = new TextBlock { Text = Loc.T(preset.Labels[c]), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 8, 2) };
            var btn = new Button { MinHeight = 28, Margin = new Thickness(0, 2, 0, 2), Tag = c };
            btn.Click += (_, _) => StartCapture((PadControl)btn.Tag);
            _buttons[c] = btn;
            Grid.SetRow(label, row);
            Grid.SetRow(btn, row);
            Grid.SetColumn(btn, 1);
            grid.Children.Add(label);
            grid.Children.Add(btn);
            row++;
        }

        var reset = new Button { Content = Loc.T("Restablecer teclas del preset"), Margin = new Thickness(0, 3, 8, 3) };
        reset.Click += (_, _) =>
        {
            foreach (var (c, v) in _preset.Keys) _keys[c] = v.ToArray();
            RefreshButtons();
        };
        var save = new Button { Content = Loc.T("Guardar"), MinWidth = 100, IsDefault = false, Style = (Style)Application.Current.Resources["PrimaryButton"] };
        save.Click += (_, _) => DialogResult = true;
        var cancel = new Button { Content = Loc.T("Cancelar"), MinWidth = 90, Margin = new Thickness(8, 3, 0, 3) };
        cancel.Click += (_, _) => DialogResult = false;

        var footer = new DockPanel { Margin = new Thickness(12, 6, 12, 12), LastChildFill = false };
        DockPanel.SetDock(reset, Dock.Left);
        footer.Children.Add(reset);
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(save);
        right.Children.Add(cancel);
        DockPanel.SetDock(right, Dock.Right);
        footer.Children.Add(right);

        var root = new DockPanel();
        var header = new StackPanel { Margin = new Thickness(12, 12, 12, 6) };
        header.Children.Add(new TextBlock { Text = "🎮 " + preset.Name, FontSize = 15, FontWeight = FontWeights.SemiBold });
        header.Children.Add(new TextBlock
        {
            Text = Loc.T("Haz clic en un botón y presiona la tecla (o el botón del ratón) nuevo. Supr = sin tecla · Esc = cancelar."),
            TextWrapping = TextWrapping.Wrap,
            Foreground = Brushes.DimGray,
            Margin = new Thickness(0, 4, 0, 0),
        });
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(footer);
        root.Children.Add(new ScrollViewer
        {
            Content = grid,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(8, 0, 8, 0),
        });
        Content = root;
        RefreshButtons();
    }

    private void StartCapture(PadControl c)
    {
        _capturing = c;
        RefreshButtons();
        _buttons[c].Content = Loc.T("…presiona una tecla…");
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_capturing is not { } c) return;
        e.Handled = true;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            // cancelar
        }
        else if (key == Key.Delete)
        {
            _keys[c] = [];
        }
        else
        {
            var vk = KeyInterop.VirtualKeyFromKey(key);
            if (vk != 0) _keys[c] = [vk];
        }
        _capturing = null;
        RefreshButtons();
    }

    private void RefreshButtons()
    {
        foreach (var (c, btn) in _buttons)
        {
            var v = _keys.TryGetValue(c, out var k) ? k : [];
            btn.Content = v.Length == 0 ? "—" : string.Join(" / ", v.Select(KeyName));
        }
    }

    /// <summary>Nombre legible de una tecla (código virtual de Windows).</summary>
    public static string KeyName(int vk) => vk switch
    {
        0x01 => Loc.T("Clic izq."), 0x02 => Loc.T("Clic der."), 0x04 => Loc.T("Clic central"), 0x05 => "X1", 0x06 => "X2",
        0x25 => "←", 0x26 => "↑", 0x27 => "→", 0x28 => "↓",
        0x20 => Loc.T("Espacio"), 0x0D => "Enter", 0x08 => Loc.T("Retroceso"), 0x09 => "Tab", 0x1B => "Esc",
        0xA0 => Loc.T("Shift izq."), 0xA1 => Loc.T("Shift der."),
        0xA2 => Loc.T("Ctrl izq."), 0xA3 => Loc.T("Ctrl der."),
        0xA4 => Loc.T("Alt izq."), 0xA5 => Loc.T("Alt der."),
        0x24 => Loc.T("Inicio"), 0x23 => Loc.T("Fin"),
        >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        _ => KeyInterop.KeyFromVirtualKey(vk).ToString(),
    };
}
