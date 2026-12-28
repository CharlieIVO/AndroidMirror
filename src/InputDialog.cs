using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AndroidMirror.Services;

namespace AndroidMirror;

/// <summary>Diálogo pequeño para pedir un texto (nueva carpeta, renombrar…), con el tema de la app.</summary>
public sealed class InputDialog : Window
{
    private readonly TextBox _box;

    private InputDialog(Window owner, string title, string label, string initial)
    {
        Owner = owner;
        Title = title;
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ThemeManager.Attach(this);

        var root = new StackPanel { Margin = new Thickness(20) };
        root.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 0, 0, 8) });
        _box = new TextBox { Text = initial, MinHeight = 32 };
        root.Children.Add(_box);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        var ok = new Button { Content = Loc.T("Aceptar"), MinWidth = 96, IsDefault = true, Style = (Style)Application.Current.Resources["PrimaryButton"] };
        ok.Click += (_, _) => { DialogResult = true; };
        var cancel = new Button { Content = Loc.T("Cancelar"), MinWidth = 96, IsCancel = true, Margin = new Thickness(8, 0, 0, 0) };
        buttons.Children.Add(ok);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);
        Content = root;

        Loaded += (_, _) =>
        {
            _box.Focus();
            // Selecciona el nombre sin la extensión (como el Explorador)
            var dot = initial.LastIndexOf('.');
            if (dot > 0) _box.Select(0, dot); else _box.SelectAll();
        };
        _box.KeyDown += (_, e) => { if (e.Key == Key.Enter) DialogResult = true; };
    }

    /// <summary>Devuelve el texto o null si se canceló.</summary>
    public static string? Ask(Window owner, string title, string label, string initial = "")
    {
        var d = new InputDialog(owner, title, label, initial);
        return d.ShowDialog() == true && d._box.Text.Trim().Length > 0 ? d._box.Text.Trim() : null;
    }
}
