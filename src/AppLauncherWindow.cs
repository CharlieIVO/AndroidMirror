using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using AndroidMirror.Services;

namespace AndroidMirror;

/// <summary>Lanzador: buscar y abrir apps del teléfono desde la PC.</summary>
public sealed class AppLauncherWindow : Window
{
    private readonly TextBox _search = new();
    private readonly ListBox _list = new();
    private readonly CheckBox _system = new();
    private readonly TextBlock _status = new();
    private List<PhoneApp> _apps = [];

    /// <summary>Se eligió una app (paquete).</summary>
    public event Action<PhoneApp>? AppChosen;

    public AppLauncherWindow(Window owner)
    {
        Owner = owner;
        Title = Loc.T("Abrir una app del teléfono");
        Width = 420;
        Height = 560;
        MinWidth = 320;
        MinHeight = 300;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        ThemeManager.Attach(this);

        _search.FontSize = 14;
        _search.Margin = new Thickness(0, 0, 0, 8);
        _search.TextChanged += (_, _) => Refilter();
        _search.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Down && _list.Items.Count > 0) { _list.SelectedIndex = 0; ((ListBoxItem)_list.ItemContainerGenerator.ContainerFromIndex(0))?.Focus(); e.Handled = true; }
            if (e.Key == Key.Enter) { Launch(_list.SelectedItem as PhoneApp ?? _list.Items.OfType<PhoneApp>().FirstOrDefault()); e.Handled = true; }
        };
        _system.Content = Loc.T("Mostrar apps del sistema");
        _system.Checked += (_, _) => Refilter();
        _system.Unchecked += (_, _) => Refilter();

        _list.BorderThickness = new Thickness(0);
        _list.Background = Brushes.Transparent;
        _list.ItemContainerStyle = (Style)Application.Current.Resources["NavItem"];
        _list.ItemTemplate = BuildTemplate();
        _list.MouseDoubleClick += (_, _) => Launch(_list.SelectedItem as PhoneApp);
        _list.KeyDown += (_, e) => { if (e.Key == Key.Enter) Launch(_list.SelectedItem as PhoneApp); };
        ScrollViewer.SetHorizontalScrollBarVisibility(_list, ScrollBarVisibility.Disabled);

        _status.Style = (Style)Application.Current.Resources["Muted"];
        _status.Margin = new Thickness(4, 6, 0, 0);
        _status.Text = Loc.T("Cargando apps…");

        var root = new DockPanel { Margin = new Thickness(16) };
        var header = new StackPanel();
        header.Children.Add(new TextBlock { Text = Loc.T("Apps"), Style = (Style)Application.Current.Resources["PageTitle"], Margin = new Thickness(2, 0, 0, 10) });
        header.Children.Add(_search);
        header.Children.Add(_system);
        DockPanel.SetDock(header, Dock.Top);
        DockPanel.SetDock(_status, Dock.Bottom);
        root.Children.Add(header);
        root.Children.Add(_status);
        root.Children.Add(new Border { Style = (Style)Application.Current.Resources["Card"], Padding = new Thickness(6), Margin = new Thickness(0, 8, 0, 0), Child = _list });
        Content = root;
        Loaded += (_, _) => _search.Focus();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
    }

    private static DataTemplate BuildTemplate()
    {
        var t = new DataTemplate(typeof(PhoneApp));
        var row = new FrameworkElementFactory(typeof(DockPanel));

        var avatar = new FrameworkElementFactory(typeof(Border));
        avatar.SetValue(WidthProperty, 32.0);
        avatar.SetValue(HeightProperty, 32.0);
        avatar.SetValue(Border.CornerRadiusProperty, new CornerRadius(9));
        // Inicial blanca sobre el color de acento (se ve igual seleccionada o no)
        avatar.SetResourceReference(Border.BackgroundProperty, "AmAccent");
        avatar.SetValue(Border.BorderBrushProperty, new SolidColorBrush(Color.FromArgb(0x66, 255, 255, 255)));
        avatar.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        avatar.SetValue(MarginProperty, new Thickness(0, 0, 10, 0));
        var letter = new FrameworkElementFactory(typeof(TextBlock));
        letter.SetBinding(TextBlock.TextProperty, new Binding(nameof(PhoneApp.Initial)));
        letter.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        letter.SetResourceReference(TextBlock.ForegroundProperty, "AmOnAccent");
        letter.SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        letter.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        avatar.AppendChild(letter);
        row.AppendChild(avatar);

        var texts = new FrameworkElementFactory(typeof(StackPanel));
        texts.SetValue(VerticalAlignmentProperty, VerticalAlignment.Center);
        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(PhoneApp.Name)));
        name.SetValue(TextBlock.FontSizeProperty, 13.0);
        var pkg = new FrameworkElementFactory(typeof(TextBlock));
        pkg.SetBinding(TextBlock.TextProperty, new Binding(nameof(PhoneApp.Package)));
        pkg.SetValue(TextBlock.FontSizeProperty, 11.0);
        pkg.SetValue(OpacityProperty, 0.6);
        texts.AppendChild(name);
        texts.AppendChild(pkg);
        row.AppendChild(texts);

        t.VisualTree = row;
        return t;
    }

    public void SetApps(List<PhoneApp> apps)
    {
        _apps = apps;
        Refilter();
    }

    public void SetError(string message) => _status.Text = message;

    private void Refilter()
    {
        var q = _search.Text.Trim();
        var items = _apps
            .Where(a => _system.IsChecked == true || !a.System)
            .Where(a => q.Length == 0 || a.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase)
                                      || a.Package.Contains(q, StringComparison.OrdinalIgnoreCase))
            .ToList();
        _list.ItemsSource = items;
        if (items.Count > 0) _list.SelectedIndex = 0;
        _status.Text = _apps.Count == 0 ? _status.Text : Loc.F("{0} apps · Enter o doble clic para abrir", items.Count);
    }

    private void Launch(PhoneApp? app)
    {
        if (app == null) return;
        AppChosen?.Invoke(app);
        Close();
    }
}
