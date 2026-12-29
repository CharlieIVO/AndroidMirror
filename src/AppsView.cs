using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AndroidMirror.Services;

namespace AndroidMirror;

/// <summary>App mostrada en el menú (con su ícono, que llega después).</summary>
public sealed class AppTile : INotifyPropertyChanged
{
    private ImageSource _icon;
    public AppTile(PhoneApp app, ImageSource icon) { App = app; _icon = icon; }
    public PhoneApp App { get; }
    public ImageSource Icon
    {
        get => _icon;
        set { _icon = value; PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Icon))); }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

/// <summary>
/// Menú gráfico de las apps del teléfono: cuadrícula de íconos con búsqueda y filtros.
/// Clic = abrir en su propia ventana · clic derecho = abrir en el teléfono, favoritas, información.
/// </summary>
public sealed class AppsView : UserControl
{
    private readonly AppSettings _settings;
    private AppIcons? _icons;
    private List<AppTile> _tiles = [];
    private readonly TextBox _search = new();
    private readonly StackPanel _content = new();
    private readonly TextBlock _status = new();
    private readonly CheckBox _iconsCheck = new();
    private string _filter = "all";
    private readonly List<ToggleButton> _filterButtons = [];

    /// <summary>Teléfono mostrado ("" = ninguno todavía).</summary>
    public string Serial { get; private set; } = "";

    public event Action<PhoneApp, ImageSource>? OpenInWindow;
    public event Action<PhoneApp>? OpenOnPhone;
    public event Action<PhoneApp>? ShowInfo;
    public event Action? RefreshRequested;
    public event Action<bool>? IconsSettingChanged;

    /// <summary>Cambia de teléfono (borra la lista; quien llama vuelve a cargarla).</summary>
    public void SetDevice(string serial, AppIcons icons)
    {
        Serial = serial;
        _icons = icons;
        _tiles = [];
        SetLoading(Loc.T("Cargando las apps del teléfono…"));
    }

    public bool HasApps => _tiles.Count > 0;

    /// <summary>Desplazamiento de la cuadrícula (pruebas de rendimiento).</summary>
    internal ScrollViewer? Scroller { get; private set; }

    public void FocusSearch() => _search.Focus();

    public AppsView(AppSettings settings)
    {
        _settings = settings;

        var root = new DockPanel();

        // Encabezado: búsqueda + filtros + actualizar
        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var refresh = new Button { Content = "\uE72C", ToolTip = Loc.T("Actualizar la lista (apps nuevas o desinstaladas)"), Style = (Style)Application.Current.Resources["IconButton"] };
        refresh.Click += (_, _) => RefreshRequested?.Invoke();
        DockPanel.SetDock(refresh, Dock.Right);
        header.Children.Add(refresh);
        var filters = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 0, 6, 0) };
        foreach (var (tag, text) in new[] { ("all", "Todas"), ("user", "Mis apps"), ("system", "Sistema"), ("fav", "Favoritas") })
        {
            var b = new ToggleButton { Content = Loc.T(text), Tag = tag, Margin = new Thickness(0, 0, 4, 0), Padding = new Thickness(12, 4, 12, 4), IsChecked = tag == "all" };
            b.Click += (_, _) =>
            {
                _filter = tag;
                foreach (var o in _filterButtons) o.IsChecked = ReferenceEquals(o, b);
                Rebuild();
            };
            _filterButtons.Add(b);
            filters.Children.Add(b);
        }
        DockPanel.SetDock(filters, Dock.Right);
        header.Children.Add(filters);
        _search.MinHeight = 34;
        _search.VerticalContentAlignment = VerticalAlignment.Center;
        _search.ToolTip = Loc.T("Escribe para buscar · Enter abre la primera");
        _search.TextChanged += (_, _) => Rebuild();
        _search.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter && Visible().FirstOrDefault() is { } first) { e.Handled = true; OpenInWindow?.Invoke(first.App, first.Icon); }
        };
        header.Children.Add(_search);
        DockPanel.SetDock(header, Dock.Top);
        root.Children.Add(header);

        // Abajo: estado + íconos reales
        var bottom = new DockPanel { Margin = new Thickness(2, 8, 0, 0) };
        _iconsCheck.Content = Loc.T("Íconos reales (se extraen del teléfono)");
        _iconsCheck.IsChecked = _settings.DownloadAppIcons;
        _iconsCheck.ToolTip = Loc.T("Se extraen del teléfono la primera vez (unos segundos por app) y se guardan en la PC. Si lo desactivas se usan íconos de color con la inicial.");
        _iconsCheck.Click += (_, _) => IconsSettingChanged?.Invoke(_iconsCheck.IsChecked == true);
        DockPanel.SetDock(_iconsCheck, Dock.Right);
        bottom.Children.Add(_iconsCheck);
        _status.FontSize = 12;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.TextTrimming = TextTrimming.CharacterEllipsis;   // en el menú Inicio (ventana angosta) no se encima con "Íconos reales"
        _status.SetResourceReference(TextBlock.ForegroundProperty, "AmText2");
        bottom.Children.Add(_status);
        DockPanel.SetDock(bottom, Dock.Bottom);
        root.Children.Add(bottom);

        var scroll = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _content };
        Scroller = scroll;
        root.Children.Add(scroll);
        Content = root;
        SetError(Loc.T("Conecta un teléfono para ver sus apps."));
    }

    public void SetLoading(string text)
    {
        _content.Children.Clear();
        var sp = new StackPanel { Margin = new Thickness(0, 120, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        sp.Children.Add(new ProgressBar { IsIndeterminate = true, Width = 200, Height = 4 });
        var t = new TextBlock { Text = text, Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        t.SetResourceReference(TextBlock.ForegroundProperty, "AmText2");
        sp.Children.Add(t);
        _content.Children.Add(sp);
    }

    public void SetError(string text)
    {
        _content.Children.Clear();
        _content.Children.Add(new TextBlock { Text = text, Margin = new Thickness(0, 120, 0, 0), HorizontalAlignment = HorizontalAlignment.Center });
    }

    public void SetApps(List<PhoneApp> apps)
    {
        _tiles = apps.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(a => new AppTile(a, _icons?.TryGetCached(a.Package) ?? AppIcons.Fallback(a.Name, a.Package)))
            .ToList();
        Rebuild();
        // Íconos reales: primero las favoritas y las apps del usuario (las del sistema al final)
        foreach (var t in _tiles.OrderByDescending(t => _settings.FavoriteApps.Contains(t.App.Package)).ThenBy(t => t.App.System))
        {
            var tile = t;
            _icons?.Request(tile.App.Package, img => tile.Icon = img);
        }
    }

    public ImageSource IconFor(PhoneApp app) =>
        _tiles.FirstOrDefault(t => t.App.Package == app.Package)?.Icon ?? AppIcons.Fallback(app.Name, app.Package);

    private IEnumerable<AppTile> Visible()
    {
        var q = _search.Text.Trim();
        IEnumerable<AppTile> list = _tiles;
        if (q.Length > 0)
            list = list.Where(t => t.App.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase) ||
                                   t.App.Package.Contains(q, StringComparison.OrdinalIgnoreCase));
        return _filter switch
        {
            "user" => list.Where(t => !t.App.System),
            "system" => list.Where(t => t.App.System),
            "fav" => list.Where(t => _settings.FavoriteApps.Contains(t.App.Package)),
            _ => list,
        };
    }

    private void Rebuild()
    {
        _content.Children.Clear();
        var visible = Visible().ToList();
        var favs = _filter == "all" && _search.Text.Trim().Length == 0
            ? visible.Where(t => _settings.FavoriteApps.Contains(t.App.Package)).ToList()
            : [];
        if (favs.Count > 0)
        {
            _content.Children.Add(SectionTitle(Loc.T("Favoritas")));
            _content.Children.Add(TilePanel(favs));
            _content.Children.Add(SectionTitle(Loc.T("Todas las apps")));
        }
        if (visible.Count == 0 && _tiles.Count > 0)
        {
            var t = new TextBlock
            {
                Text = _filter == "fav" ? Loc.T("Aún no tienes favoritas: clic derecho en una app → Agregar a favoritas.") : Loc.T("No hay apps que coincidan."),
                Margin = new Thickness(4, 30, 0, 0),
            };
            t.SetResourceReference(TextBlock.ForegroundProperty, "AmText2");
            _content.Children.Add(t);
        }
        else _content.Children.Add(TilePanel(visible));
        _status.Text = Loc.F("{0} apps", visible.Count) + " · " + Loc.T("clic = abrir en su propia ventana · clic derecho = más opciones");
    }

    private static TextBlock SectionTitle(string text) => new()
    {
        Text = text, FontSize = 13, FontWeight = FontWeights.SemiBold, Margin = new Thickness(6, 4, 0, 6),
    };

    private WrapPanel TilePanel(IEnumerable<AppTile> tiles)
    {
        var wrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 12) };
        foreach (var t in tiles) wrap.Children.Add(BuildTile(t));
        return wrap;
    }

    private FrameworkElement BuildTile(AppTile t)
    {
        var img = new Image { Width = 56, Height = 56, Margin = new Thickness(0, 10, 0, 6) };
        RenderOptions.SetBitmapScalingMode(img, BitmapScalingMode.HighQuality);
        img.SetBinding(Image.SourceProperty, new System.Windows.Data.Binding(nameof(AppTile.Icon)) { Source = t });
        var name = new TextBlock
        {
            Text = t.App.Name, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis, MaxHeight = 34, FontSize = 12, Margin = new Thickness(4, 0, 4, 6),
        };
        var stack = new StackPanel();
        stack.Children.Add(img);
        stack.Children.Add(name);
        var isFav = _settings.FavoriteApps.Contains(t.App.Package);
        var tile = new Border
        {
            Width = 104, Height = 112, Margin = new Thickness(3), CornerRadius = new CornerRadius(12),
            Background = Brushes.Transparent, Cursor = Cursors.Hand, Child = stack,
            ToolTip = $"{t.App.Name}\n{t.App.Package}" + (isFav ? "\n★ " + Loc.T("Favorita") : ""),
        };
        tile.MouseEnter += (_, _) => tile.SetResourceReference(Border.BackgroundProperty, "AmHover");
        tile.MouseLeave += (_, _) => tile.Background = Brushes.Transparent;
        tile.MouseLeftButtonUp += (_, _) => OpenInWindow?.Invoke(t.App, t.Icon);

        var menu = new ContextMenu();
        menu.Items.Add(MenuItem(Loc.T("Abrir en su propia ventana"), () => OpenInWindow?.Invoke(t.App, t.Icon)));
        menu.Items.Add(MenuItem(Loc.T("Abrir en la pantalla del teléfono"), () => OpenOnPhone?.Invoke(t.App)));
        menu.Items.Add(new Separator());
        menu.Items.Add(MenuItem(isFav ? Loc.T("Quitar de favoritas") : Loc.T("Agregar a favoritas"), () =>
        {
            if (!_settings.FavoriteApps.Remove(t.App.Package)) _settings.FavoriteApps.Add(t.App.Package);
            _settings.Save();
            Rebuild();
        }));
        menu.Items.Add(MenuItem(Loc.T("Información de la app (en el teléfono)"), () => ShowInfo?.Invoke(t.App)));
        tile.ContextMenu = menu;
        return tile;
    }

    private static MenuItem MenuItem(string text, Action action)
    {
        var m = new MenuItem { Header = text };
        m.Click += (_, _) => action();
        return m;
    }
}
