using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using AndroidMirror.Controls;
using AndroidMirror.Services;

namespace AndroidMirror;

/// <summary>Elemento mostrado en el administrador (archivo + miniatura + selección).</summary>
public sealed class FileItem : INotifyPropertyChanged
{
    private readonly FilesView _owner;
    private ImageSource? _thumb;
    private bool _thumbRequested, _selected;

    public FileItem(FilesView owner, PhoneFile file)
    {
        _owner = owner;
        File = file;
        ClickCommand = new RelayCommand(_ => _owner.TileClicked(this));
        OpenCommand = new RelayCommand(_ => _owner.OpenItem(this));
    }

    public PhoneFile File { get; }
    public ICommand ClickCommand { get; }
    public ICommand OpenCommand { get; }
    public string Name => File.Name;
    public string Icon => File.Icon;
    public string SizeText => File.SizeText;
    public string DateText => File.DateText;
    public string KindText => Loc.T(File.Kind switch
    {
        "folder" => "Carpeta", "image" => "Imagen", "video" => "Video", "audio" => "Audio",
        "doc" => "Documento", "apk" => "App (APK)", "archive" => "Comprimido", _ => "Archivo",
    });
    public bool IsVideo => File.Kind == "video";
    public string Tip => File.IsDir ? File.Name : $"{File.Name}\n{File.SizeText} · {File.DateText}";

    /// <summary>La miniatura se pide solo cuando la casilla se dibuja en pantalla (virtualización).</summary>
    public ImageSource? Thumb
    {
        get
        {
            if (_thumb == null && !_thumbRequested && File.CanThumbnail)
            {
                _thumbRequested = true;
                _owner.RequestThumb(this);
            }
            return _thumb;
        }
        set { _thumb = value; OnChanged(nameof(Thumb)); OnChanged(nameof(HasThumb)); }
    }

    public bool HasThumb => _thumb != null;

    public bool Selected
    {
        get => _selected;
        set { if (_selected != value) { _selected = value; OnChanged(nameof(Selected)); } }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void OnChanged(string p) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(p));
}

/// <summary>
/// Administrador de archivos del teléfono: lugares rápidos, miniaturas, copiar a la PC organizado por fecha
/// (sin duplicados), importar fotos nuevas, enviar al teléfono (también arrastrando), renombrar y eliminar.
/// </summary>
public sealed class FilesView : UserControl
{
    private readonly AdbService _adb;
    private readonly PhoneFiles _files;
    private readonly AppSettings _settings;
    private string _serial = "", _model = "";
    private readonly Action<string> _log;

    private string _dir = "";
    private readonly Stack<string> _history = new();
    private List<FileItem> _all = [];
    private List<FileItem> _view = [];
    private readonly ObservableCollection<List<FileItem>> _rows = [];
    private int _cols = 1;
    private FileItem? _anchor;
    private int _generation;
    private CancellationTokenSource? _transferCts;

    // UI
    private readonly ListBox _places = new();
    private readonly TextBox _pathBox = new();
    private readonly TextBox _searchBox = new();
    private readonly ComboBox _sortCombo = new();
    private readonly ToggleButton _gridToggle = new();
    private readonly ItemsControl _grid;
    private readonly ListView _list = new();
    private readonly TextBlock _status = new();
    private readonly TextBlock _storageText = new();
    private readonly ProgressBar _storageBar = new();
    private readonly Border _busyPanel = new();
    private readonly TextBlock _busyText = new();
    private readonly ProgressBar _busyBar = new();
    private readonly Button _cancelButton = new();
    private readonly TextBlock _destText = new();
    private readonly CheckBox _organizeCheck = new();
    private readonly CheckBox _skipCheck = new();
    private readonly CheckBox _hiddenCheck = new();
    private readonly TextBlock _emptyText = new();
    private readonly Border _loadingOverlay = new();

    private static readonly (string Es, string En, string Icon, string Path)[] Places =
    [
        ("Cámara", "Camera", "\uE722", "/sdcard/DCIM/Camera"),
        ("Capturas", "Screenshots", "\uE7F4", "/sdcard/DCIM/Screenshots"),
        ("WhatsApp fotos", "WhatsApp photos", "\uE8BD", "/sdcard/Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images"),
        ("WhatsApp videos", "WhatsApp videos", "\uE8BD", "/sdcard/Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Video"),
        ("WhatsApp docs", "WhatsApp docs", "\uE8BD", "/sdcard/Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Documents"),
        ("Imágenes", "Pictures", "\uEB9F", "/sdcard/Pictures"),
        ("Descargas", "Downloads", "\uE896", "/sdcard/Download"),
        ("Documentos", "Documents", "\uE8A5", "/sdcard/Documents"),
        ("Música", "Music", "\uE8D6", "/sdcard/Music"),
        ("Películas", "Movies", "\uE714", "/sdcard/Movies"),
        ("Todo", "All storage", "\uEDA2", "/sdcard"),
    ];

    /// <summary>Fuentes de "Importar fotos y videos nuevos".</summary>
    private static readonly string[] ImportSources =
    [
        "/sdcard/DCIM/Camera",
        "/sdcard/DCIM/Screenshots",
        "/sdcard/Pictures/Screenshots",
        "/sdcard/Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Images",
        "/sdcard/Android/media/com.whatsapp/WhatsApp/Media/WhatsApp Video",
    ];

    public string Serial => _serial;

    /// <summary>Ventana que contiene la sección (para diálogos y mensajes).</summary>
    private Window? OwnerWindow => Window.GetWindow(this);

    public FilesView(AdbService adb, AppSettings settings, Action<string> log)
    {
        _adb = adb;
        _files = new PhoneFiles(adb);
        _settings = settings;
        _log = log;
        AllowDrop = true;

        _grid = BuildGrid();
        _grid.SizeChanged += (_, _) => Relayout();
        Content = BuildLayout();

        PreviewKeyDown += OnKey;
        DragOver += (_, e) =>
        {
            e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) && _serial.Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
            e.Handled = true;
        };
        Drop += async (_, e) =>
        {
            if (_serial.Length > 0 && e.Data.GetData(DataFormats.FileDrop) is string[] paths) await SendToPhoneAsync(paths);
        };
    }

    /// <summary>
    /// Se llama al mostrar la sección: carga el teléfono indicado (la primera vez o si cambió de teléfono).
    /// Sin teléfono listo, muestra un aviso.
    /// </summary>
    public async Task ShowDeviceAsync(string? serial, string model)
    {
        if (serial == null)
        {
            _transferCts?.Cancel();
            _serial = "";
            _all = [];
            ApplyFilter();
            _status.Text = Loc.T("Conecta un teléfono para ver sus archivos.");
            return;
        }
        if (serial == _serial) return;
        _transferCts?.Cancel();
        _serial = serial;
        _model = model;
        _history.Clear();
        _dir = "";
        UpdateDestText();
        if (_places.SelectedIndex != 0) _places.SelectedIndex = 0;   // Cámara (navega por SelectionChanged)
        else await NavigateAsync(Places[0].Path, addHistory: false);
        await RefreshStorageAsync();
    }

    /// <summary>Al salir de la sección o desconectar: detiene copias en curso.</summary>
    public void CancelTransfers() => _transferCts?.Cancel();

    // Estilo "chip" para los lugares rápidos (fila horizontal arriba)
    private static readonly Style ChipStyle = (Style)System.Windows.Markup.XamlReader.Parse(
        """
        <Style xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="ListBoxItem">
          <Setter Property="Margin" Value="0,0,5,5"/>
          <Setter Property="FontSize" Value="12.5"/>
          <Setter Property="Cursor" Value="Hand"/>
          <Setter Property="Foreground" Value="{DynamicResource AmText}"/>
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="ListBoxItem">
                <Border x:Name="Bd" xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml" CornerRadius="13" Padding="9,4,11,4"
                        Background="{DynamicResource AmControlBg}" BorderBrush="{DynamicResource AmBorder}" BorderThickness="1">
                  <ContentPresenter/>
                </Border>
                <ControlTemplate.Triggers>
                  <Trigger Property="IsMouseOver" Value="True">
                    <Setter TargetName="Bd" Property="Background" Value="{DynamicResource AmHover}"/>
                  </Trigger>
                  <Trigger Property="IsSelected" Value="True">
                    <Setter TargetName="Bd" Property="Background" Value="{DynamicResource AmAccent}"/>
                    <Setter TargetName="Bd" Property="BorderBrush" Value="{DynamicResource AmAccent}"/>
                    <Setter Property="Foreground" Value="{DynamicResource AmOnAccent}"/>
                  </Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Style>
        """);

    // =====================================================================
    // Interfaz
    // =====================================================================
    private UIElement BuildLayout()
    {
        var main = new DockPanel();

        // ---- Arriba: lugares rápidos (chips) + Importar fotos nuevas
        var top = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var importBtn = new Button
        {
            Content = IconText("\uE896", Loc.T("Importar fotos nuevas")),
            Style = (Style)Application.Current.Resources["PrimaryButton"],
            Margin = new Thickness(10, 0, 0, 6),
            MinHeight = 34,
            VerticalAlignment = VerticalAlignment.Top,
            ToolTip = Loc.T("Copia a la PC las fotos y videos de Cámara, Capturas y WhatsApp que aún no has importado, ordenados por año y mes"),
        };
        importBtn.Click += async (_, _) => { if (_serial.Length > 0) await ImportNewAsync(); };

        _places.Background = Brushes.Transparent;
        _places.BorderThickness = new Thickness(0);
        _places.Padding = new Thickness(0);
        ScrollViewer.SetHorizontalScrollBarVisibility(_places, ScrollBarVisibility.Disabled);
        ScrollViewer.SetVerticalScrollBarVisibility(_places, ScrollBarVisibility.Disabled);
        _places.ItemsPanel = new ItemsPanelTemplate(new FrameworkElementFactory(typeof(WrapPanel)));
        _places.ItemContainerStyle = ChipStyle;
        foreach (var p in Places)
        {
            var chip = new StackPanel { Orientation = Orientation.Horizontal };
            chip.Children.Add(new TextBlock { Text = p.Icon, Style = (Style)Application.Current.Resources["Icon"], FontSize = 12, Margin = new Thickness(0, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center });
            chip.Children.Add(new TextBlock { Text = Loc.IsEnglish ? p.En : p.Es, VerticalAlignment = VerticalAlignment.Center });
            _places.Items.Add(new ListBoxItem { Tag = p.Path, Content = chip });
        }
        _places.SelectionChanged += async (_, _) =>
        {
            if (_serial.Length > 0 && _places.SelectedItem is ListBoxItem { Tag: string path } && path != _dir)
                await NavigateAsync(path, addHistory: true);
        };
        top.Children.Add(_places);
        DockPanel.SetDock(top, Dock.Top);
        main.Children.Add(top);

        // ---- Abajo del todo: espacio libre del teléfono
        var storage = new DockPanel { Margin = new Thickness(0, 6, 0, 0) };
        _storageBar.Height = 5;
        _storageBar.Maximum = 1;
        _storageBar.Width = 160;
        _storageBar.VerticalAlignment = VerticalAlignment.Center;
        _storageText.FontSize = 11;
        _storageText.Margin = new Thickness(8, 0, 0, 0);
        _storageText.VerticalAlignment = VerticalAlignment.Center;
        _storageText.SetResourceReference(TextBlock.ForegroundProperty, "AmText2");
        var storageRight = new StackPanel { Orientation = Orientation.Horizontal };
        storageRight.Children.Add(_storageBar);
        storageRight.Children.Add(_storageText);
        DockPanel.SetDock(storageRight, Dock.Right);
        storage.Children.Add(storageRight);
        _status.FontSize = 12;
        _status.VerticalAlignment = VerticalAlignment.Center;
        _status.SetResourceReference(TextBlock.ForegroundProperty, "AmText2");
        storage.Children.Add(_status);
        DockPanel.SetDock(storage, Dock.Bottom);
        main.Children.Add(storage);

        // ---- Contenido

        // Barra de navegación
        var nav = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        nav.Children.Add(ToolButton("\uE72B", Loc.T("Atrás (Retroceso)"), async () => await GoBackAsync()));
        nav.Children.Add(ToolButton("\uE74A", Loc.T("Subir un nivel"), async () => await NavigateAsync(PhoneFiles.Parent(_dir), true)));
        nav.Children.Add(ToolButton("\uE72C", Loc.T("Actualizar (F5)"), async () => await NavigateAsync(_dir, false)));
        foreach (UIElement c in nav.Children) DockPanel.SetDock(c, Dock.Left);

        _gridToggle.Style = (Style)Application.Current.Resources["IconButton"];
        _gridToggle.Content = "\uE80A";
        _gridToggle.ToolTip = Loc.T("Ver miniaturas / lista");
        _gridToggle.IsChecked = _settings.FilesGridView;
        _gridToggle.Click += (_, _) =>
        {
            _settings.FilesGridView = _gridToggle.IsChecked == true;
            _settings.Save();
            ApplyViewMode();
        };
        DockPanel.SetDock(_gridToggle, Dock.Right);
        nav.Children.Add(_gridToggle);

        _sortCombo.Width = 170;
        _sortCombo.Margin = new Thickness(8, 0, 4, 0);
        foreach (var (tag, text) in new[] { ("date", "Más recientes primero"), ("name", "Nombre"), ("size", "Tamaño (más grandes)"), ("type", "Tipo") })
            _sortCombo.Items.Add(new ComboBoxItem { Tag = tag, Content = Loc.T(text) });
        _sortCombo.SelectedIndex = 0;
        _sortCombo.SelectionChanged += (_, _) => ApplyFilter();
        DockPanel.SetDock(_sortCombo, Dock.Right);
        nav.Children.Add(_sortCombo);

        _searchBox.Width = 200;
        _searchBox.Margin = new Thickness(8, 0, 0, 0);
        _searchBox.ToolTip = Loc.T("Buscar en esta carpeta");
        _searchBox.TextChanged += (_, _) => ApplyFilter();
        DockPanel.SetDock(_searchBox, Dock.Right);
        nav.Children.Add(_searchBox);

        _pathBox.Margin = new Thickness(6, 0, 0, 0);
        _pathBox.VerticalContentAlignment = VerticalAlignment.Center;
        _pathBox.ToolTip = Loc.T("Ruta en el teléfono (escribe una y presiona Enter)");
        _pathBox.KeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter) { e.Handled = true; await NavigateAsync(_pathBox.Text.Trim(), true); }
        };
        nav.Children.Add(_pathBox);
        DockPanel.SetDock(nav, Dock.Top);
        main.Children.Add(nav);

        // Acciones
        var actions = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        actions.Children.Add(ActionButton("\uE8C8", Loc.T("Copiar a la PC"), async () => await CopySelectionToPcAsync(), primary: true));
        importBtn.Content = IconText("\uE896", Loc.T("Importar fotos nuevas"));
        importBtn.MinHeight = 0;
        importBtn.Padding = new Thickness(12, 5, 12, 5);
        importBtn.Margin = new Thickness(0, 0, 6, 6);
        importBtn.VerticalAlignment = VerticalAlignment.Center;
        actions.Children.Add(importBtn);
        actions.Children.Add(ActionButton("\uE898", Loc.T("Enviar al teléfono…"), async () => await PickAndSendAsync()));
        actions.Children.Add(ActionButton("\uE8F4", Loc.T("Nueva carpeta"), async () => await NewFolderAsync()));
        actions.Children.Add(ActionButton("\uE8AC", Loc.T("Renombrar"), async () => await RenameAsync()));
        actions.Children.Add(ActionButton("\uE74D", Loc.T("Eliminar"), async () => await DeleteAsync()));
        actions.Children.Add(ActionButton("\uE8A7", Loc.T("Abrir"), async () => { if (Selected().FirstOrDefault() is { } f) await OpenFileAsync(f); }));
        actions.Children.Add(ActionButton("\uE8E5", Loc.T("Seleccionar todo"), () => { SelectAll(); return Task.CompletedTask; }));
        DockPanel.SetDock(actions, Dock.Top);
        main.Children.Add(actions);


        // Progreso de copia (abajo)
        var busy = new DockPanel();
        _cancelButton.Content = Loc.T("Cancelar");
        _cancelButton.MinWidth = 90;
        _cancelButton.Margin = new Thickness(12, 0, 0, 0);
        _cancelButton.Click += (_, _) => _transferCts?.Cancel();
        DockPanel.SetDock(_cancelButton, Dock.Right);
        busy.Children.Add(_cancelButton);
        var busyStack = new StackPanel();
        _busyText.Margin = new Thickness(0, 0, 0, 6);
        _busyText.TextTrimming = TextTrimming.CharacterEllipsis;
        _busyBar.Height = 6;
        busyStack.Children.Add(_busyText);
        busyStack.Children.Add(_busyBar);
        busy.Children.Add(busyStack);
        _busyPanel.Child = busy;
        _busyPanel.Style = (Style)Application.Current.Resources["Card"];
        _busyPanel.Margin = new Thickness(0, 8, 0, 0);
        _busyPanel.Visibility = Visibility.Collapsed;
        DockPanel.SetDock(_busyPanel, Dock.Bottom);
        main.Children.Add(_busyPanel);

        // Opciones de copia (abajo)
        var opts = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        opts.Children.Add(new TextBlock { Text = Loc.T("Copiar en:"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        _destText.VerticalAlignment = VerticalAlignment.Center;
        _destText.FontWeight = FontWeights.SemiBold;
        _destText.MaxWidth = 380;
        _destText.TextTrimming = TextTrimming.CharacterEllipsis;
        opts.Children.Add(_destText);
        var change = new Button { Content = Loc.T("Cambiar…"), Style = (Style)Application.Current.Resources["LinkButton"], Margin = new Thickness(4, 0, 0, 0) };
        change.Click += (_, _) => ChooseDestination();
        opts.Children.Add(change);
        var openDest = new Button { Content = Loc.T("Abrir carpeta"), Style = (Style)Application.Current.Resources["LinkButton"] };
        openDest.Click += (_, _) => OpenFolder(Destination);
        opts.Children.Add(openDest);
        _organizeCheck.Content = Loc.T("Ordenar por año y mes");
        _organizeCheck.IsChecked = _settings.FilesOrganizeByDate;
        _organizeCheck.Margin = new Thickness(16, 0, 0, 0);
        _organizeCheck.VerticalAlignment = VerticalAlignment.Center;
        _organizeCheck.Click += (_, _) => { _settings.FilesOrganizeByDate = _organizeCheck.IsChecked == true; _settings.Save(); };
        opts.Children.Add(_organizeCheck);
        _skipCheck.Content = Loc.T("Omitir los que ya tengo");
        _skipCheck.IsChecked = _settings.FilesSkipExisting;
        _skipCheck.Margin = new Thickness(12, 0, 0, 0);
        _skipCheck.VerticalAlignment = VerticalAlignment.Center;
        _skipCheck.Click += (_, _) => { _settings.FilesSkipExisting = _skipCheck.IsChecked == true; _settings.Save(); };
        opts.Children.Add(_skipCheck);
        _hiddenCheck.Content = Loc.T("Mostrar ocultos");
        _hiddenCheck.IsChecked = _settings.FilesShowHidden;
        _hiddenCheck.Margin = new Thickness(12, 0, 0, 0);
        _hiddenCheck.VerticalAlignment = VerticalAlignment.Center;
        _hiddenCheck.Click += async (_, _) =>
        {
            _settings.FilesShowHidden = _hiddenCheck.IsChecked == true;
            _settings.Save();
            await NavigateAsync(_dir, false);
        };
        opts.Children.Add(_hiddenCheck);
        opts.MaxWidth = 440;
        foreach (FrameworkElement c in opts.Children) c.Margin = new Thickness(0, 4, 10, 4);
        var optsCard = new Border { Child = opts, Style = (Style)Application.Current.Resources["Card"], Margin = new Thickness(0), Padding = new Thickness(14, 10, 14, 10) };
        var optsButton = new ToggleButton { Content = IconText("\uE713", Loc.T("Opciones de copia")), Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 6, 6) };
        var optsPopup = new Popup
        {
            Child = optsCard, PlacementTarget = optsButton, Placement = PlacementMode.Bottom, StaysOpen = false,
            AllowsTransparency = true, VerticalOffset = 4,
        };
        optsButton.Click += (_, _) => optsPopup.IsOpen = optsButton.IsChecked == true;
        optsPopup.Closed += (_, _) => optsButton.IsChecked = false;
        actions.Children.Add(optsButton);
        UpdateDestText();

        // Lista / miniaturas
        var area = new Grid();
        BuildList();
        area.Children.Add(_grid);
        area.Children.Add(_list);
        _emptyText.Text = Loc.T("Esta carpeta está vacía.");
        _emptyText.HorizontalAlignment = HorizontalAlignment.Center;
        _emptyText.VerticalAlignment = VerticalAlignment.Center;
        _emptyText.Visibility = Visibility.Collapsed;
        _emptyText.SetResourceReference(TextBlock.ForegroundProperty, "AmText2");
        area.Children.Add(_emptyText);
        var loading = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        loading.Children.Add(new ProgressBar { IsIndeterminate = true, Width = 180, Height = 4 });
        var lt = new TextBlock { Text = Loc.T("Cargando…"), HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) };
        lt.SetResourceReference(TextBlock.ForegroundProperty, "AmText2");
        loading.Children.Add(lt);
        _loadingOverlay.Child = loading;
        _loadingOverlay.Visibility = Visibility.Collapsed;
        area.Children.Add(_loadingOverlay);
        var areaBorder = new Border { Child = area, CornerRadius = new CornerRadius(12), ClipToBounds = true };
        areaBorder.SetResourceReference(Border.BackgroundProperty, "AmCardBg");
        main.Children.Add(areaBorder);

        ApplyViewMode();
        return main;
    }

    private static StackPanel IconText(string icon, string text)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(new TextBlock { Text = icon, Style = (Style)Application.Current.Resources["Icon"], FontSize = 15, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        sp.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        return sp;
    }

    private static Button ToolButton(string icon, string tip, Func<Task> action)
    {
        var b = new Button { Content = icon, ToolTip = tip, Style = (Style)Application.Current.Resources["IconButton"], Margin = new Thickness(0, 0, 2, 0) };
        b.Click += async (_, _) => await action();
        return b;
    }

    private static Button ActionButton(string icon, string text, Func<Task> action, bool primary = false)
    {
        var b = new Button { Content = IconText(icon, text), Margin = new Thickness(0, 0, 6, 0), Padding = new Thickness(12, 5, 12, 5) };
        if (primary) b.Style = (Style)Application.Current.Resources["PrimaryButton"];
        b.Click += async (_, _) => await action();
        return b;
    }

    /// <summary>Vista de miniaturas virtualizada (solo se crean las filas visibles; miles de fotos sin problema).</summary>
    private ItemsControl BuildGrid()
    {
        const string xaml = """
<ItemsControl xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
              xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml"
              VirtualizingPanel.IsVirtualizing="True" VirtualizingPanel.VirtualizationMode="Recycling"
              VirtualizingPanel.ScrollUnit="Pixel" ScrollViewer.CanContentScroll="True" Padding="6">
  <ItemsControl.Resources>
    <BooleanToVisibilityConverter x:Key="B2V"/>
    <DataTemplate x:Key="Tile">
      <Border Width="132" Height="150" Margin="4" CornerRadius="10" BorderThickness="2" Cursor="Hand" ToolTip="{Binding Tip}" Background="Transparent">
        <Border.Style>
          <Style TargetType="Border">
            <Setter Property="BorderBrush" Value="Transparent"/>
            <Style.Triggers>
              <Trigger Property="IsMouseOver" Value="True">
                <Setter Property="Background" Value="{DynamicResource AmHover}"/>
              </Trigger>
              <DataTrigger Binding="{Binding Selected}" Value="True">
                <Setter Property="Background" Value="{DynamicResource AmAccentSoft}"/>
                <Setter Property="BorderBrush" Value="{DynamicResource AmAccent}"/>
              </DataTrigger>
            </Style.Triggers>
          </Style>
        </Border.Style>
        <Border.InputBindings>
          <MouseBinding Gesture="LeftDoubleClick" Command="{Binding OpenCommand}"/>
          <MouseBinding Gesture="LeftClick" Command="{Binding ClickCommand}"/>
        </Border.InputBindings>
        <Grid Margin="6">
          <Grid.RowDefinitions><RowDefinition Height="*"/><RowDefinition Height="Auto"/></Grid.RowDefinitions>
          <TextBlock Text="{Binding Icon}" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" FontSize="44"
                     HorizontalAlignment="Center" VerticalAlignment="Center" Foreground="{DynamicResource AmText2}"/>
          <Border CornerRadius="6" ClipToBounds="True" Visibility="{Binding HasThumb, Converter={StaticResource B2V}}">
            <Image Source="{Binding Thumb}" Stretch="UniformToFill" RenderOptions.BitmapScalingMode="HighQuality"/>
          </Border>
          <Border Width="28" Height="28" CornerRadius="14" Background="#80000000" HorizontalAlignment="Center" VerticalAlignment="Center"
                  Visibility="{Binding IsVideo, Converter={StaticResource B2V}}">
            <TextBlock Text="&#xE768;" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" FontSize="12" Foreground="White"
                       HorizontalAlignment="Center" VerticalAlignment="Center" Margin="2,0,0,0"/>
          </Border>
          <TextBlock Grid.Row="1" Text="{Binding Name}" TextTrimming="CharacterEllipsis" FontSize="11" TextAlignment="Center" Margin="0,5,0,0"/>
        </Grid>
      </Border>
    </DataTemplate>
  </ItemsControl.Resources>
  <ItemsControl.Template>
    <ControlTemplate TargetType="ItemsControl">
      <ScrollViewer CanContentScroll="True" Focusable="False" Padding="{TemplateBinding Padding}">
        <ItemsPresenter/>
      </ScrollViewer>
    </ControlTemplate>
  </ItemsControl.Template>
  <ItemsControl.ItemsPanel>
    <ItemsPanelTemplate><VirtualizingStackPanel/></ItemsPanelTemplate>
  </ItemsControl.ItemsPanel>
  <ItemsControl.ItemTemplate>
    <DataTemplate>
      <ItemsControl ItemsSource="{Binding}" ItemTemplate="{StaticResource Tile}">
        <ItemsControl.ItemsPanel>
          <ItemsPanelTemplate><StackPanel Orientation="Horizontal"/></ItemsPanelTemplate>
        </ItemsControl.ItemsPanel>
      </ItemsControl>
    </DataTemplate>
  </ItemsControl.ItemTemplate>
</ItemsControl>
""";
        var grid = (ItemsControl)XamlReader.Parse(xaml);
        grid.ItemsSource = _rows;
        grid.Focusable = true;
        return grid;
    }

    private void BuildList()
    {
        _list.SelectionMode = SelectionMode.Extended;
        _list.BorderThickness = new Thickness(0);
        _list.Background = Brushes.Transparent;
        VirtualizingPanel.SetIsVirtualizing(_list, true);
        VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Recycling);
        var gv = new GridView();
        gv.Columns.Add(new GridViewColumn
        {
            Header = Loc.T("Nombre"),
            Width = 420,
            CellTemplate = (DataTemplate)XamlReader.Parse("""
<DataTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation">
  <StackPanel Orientation="Horizontal">
    <TextBlock Text="{Binding Icon}" FontFamily="Segoe Fluent Icons, Segoe MDL2 Assets" FontSize="15" Margin="0,0,10,0"
               VerticalAlignment="Center" Foreground="{DynamicResource AmAccent}"/>
    <TextBlock Text="{Binding Name}" VerticalAlignment="Center" TextTrimming="CharacterEllipsis"/>
  </StackPanel>
</DataTemplate>
"""),
        });
        gv.Columns.Add(new GridViewColumn { Header = Loc.T("Fecha"), Width = 170, DisplayMemberBinding = new System.Windows.Data.Binding(nameof(FileItem.DateText)) });
        gv.Columns.Add(new GridViewColumn { Header = Loc.T("Tamaño"), Width = 100, DisplayMemberBinding = new System.Windows.Data.Binding(nameof(FileItem.SizeText)) });
        gv.Columns.Add(new GridViewColumn { Header = Loc.T("Tipo"), Width = 120, DisplayMemberBinding = new System.Windows.Data.Binding(nameof(FileItem.KindText)) });
        _list.View = gv;
        _list.MouseDoubleClick += (_, e) =>
        {
            if ((e.OriginalSource as FrameworkElement)?.DataContext is FileItem f) OpenItem(f);
        };
        _list.SelectionChanged += (_, _) => UpdateStatus();
    }

    private void ApplyViewMode()
    {
        var grid = _gridToggle.IsChecked == true;
        _grid.Visibility = grid ? Visibility.Visible : Visibility.Collapsed;
        _list.Visibility = grid ? Visibility.Collapsed : Visibility.Visible;
        if (grid)
        {
            // pasa la selección de la lista a las miniaturas
            var sel = _list.SelectedItems.Cast<FileItem>().ToHashSet();
            foreach (var f in _view) f.Selected = sel.Contains(f);
            Relayout();
        }
        else
        {
            _list.ItemsSource = _view;
            _list.SelectedItems.Clear();
            foreach (var f in _view.Where(f => f.Selected)) _list.SelectedItems.Add(f);
        }
        UpdateStatus();
    }

    /// <summary>Reparte los elementos en filas según el ancho disponible (miniaturas).</summary>
    private void Relayout()
    {
        if (_gridToggle.IsChecked != true) return;
        var width = Math.Max(200, _grid.ActualWidth - 30);
        var cols = Math.Max(1, (int)(width / 140));
        if (cols == _cols && _rows.Sum(r => r.Count) == _view.Count && _rows.Count > 0) return;
        _cols = cols;
        _rows.Clear();
        for (var i = 0; i < _view.Count; i += cols) _rows.Add(_view.GetRange(i, Math.Min(cols, _view.Count - i)));
    }

    // =====================================================================
    // Navegación
    // =====================================================================
    private async Task NavigateAsync(string dir, bool addHistory)
    {
        if (string.IsNullOrWhiteSpace(dir)) return;
        if (!dir.StartsWith('/')) dir = "/sdcard/" + dir;
        var gen = ++_generation;
        _loadingOverlay.Visibility = Visibility.Visible;
        _emptyText.Visibility = Visibility.Collapsed;
        _status.Text = Loc.T("Leyendo la carpeta…");
        try
        {
            var files = await _files.ListAsync(_serial, dir, _settings.FilesShowHidden);
            if (gen != _generation) return;   // el usuario ya cambió de carpeta
            if (addHistory && _dir != dir) _history.Push(_dir);
            _dir = dir;
            _pathBox.Text = dir;
            _all = files.Select(f => new FileItem(this, f)).ToList();
            _anchor = null;
            // marcar el lugar si coincide
            var match = _places.Items.Cast<ListBoxItem>().FirstOrDefault(i => (string)i.Tag == dir);
            if (!ReferenceEquals(_places.SelectedItem, match)) _places.SelectedItem = match;
            ApplyFilter();
        }
        catch (Exception ex)
        {
            if (gen != _generation) return;
            _status.Text = Loc.F("No se pudo abrir la carpeta: {0}", ex.Message);
        }
        finally
        {
            if (gen == _generation) _loadingOverlay.Visibility = Visibility.Collapsed;
        }
    }

    private async Task GoBackAsync()
    {
        if (_history.Count > 0) await NavigateAsync(_history.Pop(), false);
        else await NavigateAsync(PhoneFiles.Parent(_dir), false);
    }

    private void ApplyFilter()
    {
        var q = _searchBox.Text.Trim();
        IEnumerable<FileItem> items = _all;
        if (q.Length > 0) items = items.Where(f => f.Name.Contains(q, StringComparison.CurrentCultureIgnoreCase));
        var sort = (_sortCombo.SelectedItem as ComboBoxItem)?.Tag as string ?? "date";
        items = sort switch
        {
            "name" => items.OrderByDescending(f => f.File.IsDir).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase),
            "size" => items.OrderByDescending(f => f.File.IsDir).ThenByDescending(f => f.File.Size),
            "type" => items.OrderByDescending(f => f.File.IsDir).ThenBy(f => f.File.Kind).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase),
            _ => items.OrderByDescending(f => f.File.IsDir).ThenByDescending(f => f.File.Modified),
        };
        _view = items.ToList();
        _rows.Clear();
        _cols = 0;
        if (_gridToggle.IsChecked == true) Relayout();
        else _list.ItemsSource = _view;
        _emptyText.Visibility = _view.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateStatus();
    }

    private void UpdateStatus()
    {
        var files = _view.Count(f => !f.File.IsDir);
        var dirs = _view.Count - files;
        var sel = Selected();
        var text = Loc.F("{0} carpetas · {1} archivos", dirs, files);
        if (sel.Count > 0)
            text += " · " + Loc.F("{0} seleccionados ({1})", sel.Count, PhoneFiles.FormatSize(sel.Where(f => !f.IsDir).Sum(f => f.Size)));
        _status.Text = text;
    }

    // =====================================================================
    // Selección
    // =====================================================================
    public void TileClicked(FileItem item)
    {
        _grid.Focus();
        var mods = Keyboard.Modifiers;
        if (mods.HasFlag(ModifierKeys.Shift) && _anchor != null)
        {
            var a = _view.IndexOf(_anchor);
            var b = _view.IndexOf(item);
            if (!mods.HasFlag(ModifierKeys.Control)) foreach (var f in _view) f.Selected = false;
            for (var i = Math.Min(a, b); i <= Math.Max(a, b); i++) if (i >= 0) _view[i].Selected = true;
        }
        else if (mods.HasFlag(ModifierKeys.Control))
        {
            item.Selected = !item.Selected;
            _anchor = item;
        }
        else
        {
            foreach (var f in _view) f.Selected = false;
            item.Selected = true;
            _anchor = item;
        }
        UpdateStatus();
    }

    private void SelectAll()
    {
        if (_gridToggle.IsChecked == true) foreach (var f in _view) f.Selected = true;
        else _list.SelectAll();
        UpdateStatus();
    }

    private List<PhoneFile> Selected() =>
        (_gridToggle.IsChecked == true ? _view.Where(f => f.Selected) : _list.SelectedItems.Cast<FileItem>())
        .Select(f => f.File).ToList();

    private async void OnKey(object sender, KeyEventArgs e)
    {
        if (e.OriginalSource is TextBox) return;
        switch (e.Key)
        {
            case Key.A when Keyboard.Modifiers == ModifierKeys.Control: SelectAll(); e.Handled = true; break;
            case Key.Delete: e.Handled = true; await DeleteAsync(); break;
            case Key.F2: e.Handled = true; await RenameAsync(); break;
            case Key.F5: e.Handled = true; await NavigateAsync(_dir, false); break;
            case Key.Back: e.Handled = true; await GoBackAsync(); break;
            case Key.Enter:
                if (Selected().FirstOrDefault() is { } f) { e.Handled = true; await OpenFileAsync(f); }
                break;
        }
    }

    // =====================================================================
    // Abrir
    // =====================================================================
    public async void OpenItem(FileItem item) => await OpenFileAsync(item.File);

    private async Task OpenFileAsync(PhoneFile f)
    {
        if (f.IsDir) { await NavigateAsync(f.FullPath, true); return; }
        // Se copia a una carpeta temporal y se abre con el programa de Windows
        var local = Path.Combine(Path.GetTempPath(), "AndroidMirror", "abrir", f.Name);
        await RunTransferAsync(Loc.F("Abriendo {0}…", f.Name), async (ct, report) =>
        {
            await _files.PullAsync(_serial, f, local, b => report(b, f.Size, f.Name, 1, 1), ct);
        });
        if (File.Exists(local))
            try { Process.Start(new ProcessStartInfo(local) { UseShellExecute = true }); }
            catch (Exception ex) { _status.Text = ex.Message; }
    }

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
        }
        catch { /* ignorar */ }
    }

    // =====================================================================
    // Copiar a la PC
    // =====================================================================
    private string Destination => _settings.FilesDestination is { Length: > 0 } d
        ? d
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "AndroidMirror", SafeName(_model));

    private static string SafeName(string s) => string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c)).Trim();

    private void UpdateDestText()
    {
        _destText.Text = Destination;
        _destText.ToolTip = Destination;
    }

    private void ChooseDestination()
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog { Title = Loc.T("Carpeta de la PC donde se copian los archivos"), InitialDirectory = Destination };
        if (dlg.ShowDialog(OwnerWindow) == true)
        {
            _settings.FilesDestination = dlg.FolderName;
            _settings.Save();
            UpdateDestText();
        }
    }

    /// <summary>Carpeta destino de un archivo: Año\Mes (por la fecha del archivo) o la estructura original.</summary>
    private string TargetFolder(PhoneFile f, string relDir, bool byDate)
    {
        if (!byDate) return Path.Combine(Destination, relDir);
        var d = f.Modified > DateTime.MinValue ? f.Modified : DateTime.Now;
        // nombre del mes en el idioma de la app ("12 - Diciembre"), no en el formato regional de Windows
        var culture = CultureInfo.GetCultureInfo(Loc.IsEnglish ? "en-US" : "es-MX");
        var month = culture.DateTimeFormat.GetMonthName(d.Month);
        month = char.ToUpper(month[0], culture) + month[1..];
        return Path.Combine(Destination, d.ToString("yyyy"), $"{d:MM} - {month}");
    }

    private async Task CopySelectionToPcAsync()
    {
        var sel = Selected();
        if (sel.Count == 0)
        {
            _status.Text = Loc.T("Selecciona fotos, archivos o carpetas (Ctrl+A = todo).");
            return;
        }
        // Expande carpetas (con su estructura relativa)
        var plan = new List<(PhoneFile File, string RelDir)>();
        foreach (var s in sel)
        {
            if (!s.IsDir) { plan.Add((s, "")); continue; }
            _status.Text = Loc.F("Leyendo {0}…", s.Name);
            var root = PhoneFiles.Parent(s.FullPath);
            foreach (var f in await _files.ListRecursiveAsync(_serial, s.FullPath, _settings.FilesShowHidden))
            {
                var rel = PhoneFiles.Parent(f.FullPath)[(root.Length)..].Trim('/').Replace('/', Path.DirectorySeparatorChar);
                plan.Add((f, rel));
            }
        }
        await CopyPlanAsync(plan, _settings.FilesOrganizeByDate, _settings.FilesSkipExisting, isImport: false);
    }

    /// <summary>Copia con progreso, sin duplicados y conservando fechas. Devuelve (copiados, omitidos, errores).</summary>
    private async Task<(int Copied, int Skipped, int Failed)> CopyPlanAsync(
        List<(PhoneFile File, string RelDir)> plan, bool byDate, bool skipExisting, bool isImport)
    {
        int copied = 0, skipped = 0, failed = 0;
        var totalBytes = plan.Sum(p => p.File.Size);
        await RunTransferAsync(Loc.F("Copiando {0} archivos a la PC…", plan.Count), async (ct, report) =>
        {
            long done = 0;
            for (var i = 0; i < plan.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var (f, rel) = plan[i];
                var folder = TargetFolder(f, rel, byDate);
                var target = Path.Combine(folder, f.Name);
                if (File.Exists(target))
                {
                    if (skipExisting && new FileInfo(target).Length == f.Size)
                    {
                        skipped++;
                        done += f.Size;
                        report(done, totalBytes, f.Name, i + 1, plan.Count);
                        continue;
                    }
                    target = UniquePath(target);
                }
                try
                {
                    var before = done;
                    await _files.PullAsync(_serial, f, target, b => report(before + b, totalBytes, f.Name, i + 1, plan.Count), ct);
                    copied++;
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    failed++;
                    _log(Loc.F("No se pudo copiar {0}: {1}", f.FullPath, ex.Message));
                }
                done += f.Size;
            }
        });
        var msg = Loc.F("Listo: {0} copiados, {1} ya estaban, {2} con error.", copied, skipped, failed);
        _status.Text = msg;
        _log("📁 " + msg + " → " + Destination);
        if (copied > 0 && !isImport) ShowDoneBar(msg);
        return (copied, skipped, failed);
    }

    private static string UniquePath(string path)
    {
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (var i = 1; ; i++)
        {
            var p = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(p)) return p;
        }
    }

    /// <summary>En pruebas automatizadas no se muestran preguntas (no hay nadie para contestarlas).</summary>
    public bool Quiet { get; set; }

    private void ShowDoneBar(string msg)
    {
        if (Quiet) return;
        var r = MessageBox.Show(OwnerWindow!, msg + "\n\n" + Loc.T("¿Abrir la carpeta en la PC?"), "Android Mirror", MessageBoxButton.YesNo, MessageBoxImage.Information);
        if (r == MessageBoxResult.Yes) OpenFolder(Destination);
    }

    /// <summary>Importa fotos y videos nuevos (Cámara, Capturas, WhatsApp) ordenados por año y mes.</summary>
    private async Task ImportNewAsync()
    {
        if (_transferCts != null) return;
        var profile = _settings.Devices.TryGetValue(_serial, out var p) ? p : null;
        var since = profile?.LastPhotoImport;
        _status.Text = Loc.T("Buscando fotos y videos nuevos…");
        _loadingOverlay.Visibility = Visibility.Visible;
        var found = new List<PhoneFile>();
        try
        {
            foreach (var src in ImportSources)
            {
                try { found.AddRange(await _files.ListAsync(_serial, src, false)); }
                catch { /* la carpeta no existe en este teléfono */ }
            }
        }
        finally { _loadingOverlay.Visibility = Visibility.Collapsed; }

        var media = found.Where(f => !f.IsDir && f.Kind is "image" or "video").ToList();
        if (since is { } s)
        {
            media = media.Where(f => f.Modified > s.AddMinutes(-2)).ToList();
        }
        else if (media.Count > 0)
        {
            var size = PhoneFiles.FormatSize(media.Sum(f => f.Size));
            var recent = media.Where(f => f.Modified > DateTime.Now.AddDays(-30)).ToList();
            var answer = Quiet ? MessageBoxResult.No : MessageBox.Show(OwnerWindow!,
                Loc.F("Primera importación de este teléfono: hay {0} fotos y videos ({1}).", media.Count, size) + "\n\n" +
                Loc.F("Sí = copiar todo\nNo = solo los últimos 30 días ({0})\nCancelar = no copiar nada", recent.Count),
                Loc.T("Importar fotos y videos"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
            if (answer == MessageBoxResult.Cancel) return;
            if (answer == MessageBoxResult.No) media = recent;
        }

        if (media.Count == 0)
        {
            _status.Text = Loc.T("No hay fotos ni videos nuevos desde la última importación.");
            return;
        }
        var newest = media.Max(f => f.Modified);
        var (copied, skipped, failed) = await CopyPlanAsync(media.Select(f => (f, "")).ToList(), byDate: true, skipExisting: true, isImport: true);
        if (failed == 0 && _transferWasCompleted)
        {
            var prof = _settings.GetProfile(_serial, _model);
            prof.LastPhotoImport = newest;
            _settings.Save();
        }
        ShowDoneBar(Loc.F("Importación: {0} nuevos, {1} ya estaban, {2} con error.", copied, skipped, failed));
    }

    private bool _transferWasCompleted;

    /// <summary>Ejecuta una transferencia mostrando el panel de progreso (MB/s y Cancelar).</summary>
    private async Task RunTransferAsync(string title, Func<CancellationToken, Action<long, long, string, int, int>, Task> work)
    {
        if (_transferCts != null) { _status.Text = Loc.T("Ya hay una copia en curso."); return; }
        _transferCts = new CancellationTokenSource();
        _transferWasCompleted = false;
        _busyPanel.Visibility = Visibility.Visible;
        _busyText.Text = title;
        _busyBar.Value = 0;
        _busyBar.Maximum = 1;
        var sw = Stopwatch.StartNew();
        var lastUi = 0L;
        void Report(long done, long total, string name, int index, int count)
        {
            if (sw.ElapsedMilliseconds - lastUi < 120 && done < total) return;
            lastUi = sw.ElapsedMilliseconds;
            var speed = done / Math.Max(0.5, sw.Elapsed.TotalSeconds);
            Dispatcher.BeginInvoke(() =>
            {
                _busyBar.Value = total > 0 ? (double)done / total : 0;
                _busyText.Text = Loc.F("{0} de {1} · {2} de {3} · {4}/s · {5}", index, count,
                    PhoneFiles.FormatSize(done), PhoneFiles.FormatSize(total), PhoneFiles.FormatSize((long)speed), name);
            });
        }
        try
        {
            await Task.Run(() => work(_transferCts.Token, Report));
            _transferWasCompleted = true;
        }
        catch (OperationCanceledException)
        {
            _status.Text = Loc.T("Copia cancelada.");
        }
        catch (Exception ex)
        {
            _status.Text = ex.Message;
            _log(ex.Message);
        }
        finally
        {
            _transferCts.Dispose();
            _transferCts = null;
            _busyPanel.Visibility = Visibility.Collapsed;
        }
    }

    // =====================================================================
    // Enviar al teléfono, nueva carpeta, renombrar, eliminar
    // =====================================================================
    private async Task PickAndSendAsync()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Multiselect = true, Title = Loc.F("Enviar a {0}", _dir) };
        if (dlg.ShowDialog(OwnerWindow) == true) await SendToPhoneAsync(dlg.FileNames);
    }

    private async Task SendToPhoneAsync(string[] paths)
    {
        var ok = 0;
        var fail = 0;
        var dir = _dir;
        await RunTransferAsync(Loc.F("Enviando {0} elementos a {1}…", paths.Length, dir), async (ct, report) =>
        {
            for (var i = 0; i < paths.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                report(i, paths.Length, Path.GetFileName(paths[i]), i + 1, paths.Length);
                var r = await _files.PushAsync(_serial, paths[i], dir);
                if (r.ExitCode == 0) ok++;
                else { fail++; _log(Loc.F("No se pudo enviar {0}: {1}", paths[i], r.Output)); }
            }
        });
        _status.Text = Loc.F("Enviados: {0} · con error: {1}", ok, fail);
        await NavigateAsync(_dir, false);
    }

    private async Task NewFolderAsync()
    {
        var name = InputDialog.Ask(OwnerWindow!, Loc.T("Nueva carpeta"), Loc.F("Nombre de la carpeta nueva en {0}:", _dir), Loc.T("Carpeta nueva"));
        if (name == null) return;
        var r = await _files.MkdirAsync(_serial, PhoneFiles.Combine(_dir, name));
        if (r.ExitCode != 0) _status.Text = r.Output;
        await NavigateAsync(_dir, false);
    }

    private async Task RenameAsync()
    {
        var sel = Selected();
        if (sel.Count != 1) { _status.Text = Loc.T("Selecciona un solo elemento para renombrarlo."); return; }
        var f = sel[0];
        var name = InputDialog.Ask(OwnerWindow!, Loc.T("Renombrar"), Loc.T("Nombre nuevo:"), f.Name);
        if (name == null || name == f.Name) return;
        var r = await _files.RenameAsync(_serial, f.FullPath, PhoneFiles.Combine(_dir, name));
        if (r.ExitCode != 0) _status.Text = r.Output;
        else await _files.ScanAsync(_serial, PhoneFiles.Combine(_dir, name));
        await NavigateAsync(_dir, false);
    }

    private async Task DeleteAsync()
    {
        var sel = Selected();
        if (sel.Count == 0) return;
        var what = sel.Count == 1 ? $"\"{sel[0].Name}\"" : Loc.F("{0} elementos", sel.Count);
        var answer = MessageBox.Show(OwnerWindow!,
            Loc.F("¿Eliminar {0} del teléfono?", what) + "\n\n" + Loc.T("Esto no se puede deshacer (no va a la papelera)."),
            Loc.T("Eliminar"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No);
        if (answer != MessageBoxResult.Yes) return;
        var fail = 0;
        foreach (var f in sel)
        {
            var r = await _files.DeleteAsync(_serial, f);
            if (r.ExitCode != 0) { fail++; _log(Loc.F("No se pudo eliminar {0}: {1}", f.FullPath, r.Output)); }
        }
        _log(Loc.F("🗑 Eliminados del teléfono: {0} (errores: {1}) en {2}", sel.Count - fail, fail, _dir));
        await NavigateAsync(_dir, false);
        await RefreshStorageAsync();
    }

    private async Task RefreshStorageAsync()
    {
        if (await _files.StorageAsync(_serial) is { } s && s.Total > 0)
        {
            _storageBar.Value = 1 - (double)s.Free / s.Total;
            _storageText.Text = Loc.F("{0} libres de {1}", PhoneFiles.FormatSize(s.Free), PhoneFiles.FormatSize(s.Total));
        }
    }

    // =====================================================================
    // Miniaturas (se descargan solo las visibles; caché en la PC)
    // =====================================================================
    private readonly Stack<FileItem> _thumbQueue = new();
    private int _thumbWorkers;
    private static readonly string ThumbDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AndroidMirror", "miniaturas");

    public void RequestThumb(FileItem item)
    {
        lock (_thumbQueue) _thumbQueue.Push(item);   // LIFO: primero lo que se acaba de mostrar
        if (_thumbWorkers < 3)
        {
            _thumbWorkers++;
            _ = Task.Run(ThumbWorkerAsync);
        }
    }

    private async Task ThumbWorkerAsync()
    {
        try
        {
            while (true)
            {
                FileItem? item;
                lock (_thumbQueue) item = _thumbQueue.Count > 0 ? _thumbQueue.Pop() : null;
                if (item == null) return;
                if (!_all.Contains(item)) continue;   // ya se cambió de carpeta
                try
                {
                    var img = await LoadThumbAsync(item.File);
                    if (img != null) await Dispatcher.InvokeAsync(() => item.Thumb = img);
                }
                catch { /* sin miniatura */ }
            }
        }
        finally
        {
            Dispatcher.Invoke(() => _thumbWorkers--);
        }
    }

    private async Task<ImageSource?> LoadThumbAsync(PhoneFile f)
    {
        Directory.CreateDirectory(ThumbDir);
        var key = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes($"{_serial}|{f.FullPath}|{f.Size}|{f.Modified.Ticks}")));
        var cache = Path.Combine(ThumbDir, key + ".jpg");
        if (File.Exists(cache)) return LoadBitmap(cache, 0);

        var tmp = Path.Combine(ThumbDir, key + "." + f.Extension);
        try
        {
            await _files.PullAsync(_serial, f, tmp, null, CancellationToken.None);
            var bmp = LoadBitmap(tmp, 240);
            if (bmp is BitmapSource bs)
            {
                var enc = new JpegBitmapEncoder { QualityLevel = 82 };
                enc.Frames.Add(BitmapFrame.Create(bs));
                await using var fs = File.Create(cache);
                enc.Save(fs);
            }
            return bmp;
        }
        finally
        {
            try { File.Delete(tmp); } catch { /* ignorar */ }
        }
    }

    /// <summary>Carga una imagen reducida y la gira según su EXIF (las fotos verticales salen derechas).</summary>
    private static ImageSource? LoadBitmap(string path, int decodeWidth)
    {
        var bytes = File.ReadAllBytes(path);
        var orientation = 1;
        try
        {
            using var ms0 = new MemoryStream(bytes);
            var frame = BitmapFrame.Create(ms0, BitmapCreateOptions.DelayCreation, BitmapCacheOption.None);
            if (frame.Metadata is BitmapMetadata md && md.GetQuery("/app1/ifd/{ushort=274}") is ushort o) orientation = o;
        }
        catch { /* sin EXIF */ }

        var bi = new BitmapImage();
        bi.BeginInit();
        bi.StreamSource = new MemoryStream(bytes);
        bi.CacheOption = BitmapCacheOption.OnLoad;
        bi.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        if (decodeWidth > 0) bi.DecodePixelWidth = decodeWidth;
        bi.EndInit();
        bi.Freeze();
        if (decodeWidth == 0 || orientation is not (3 or 6 or 8)) return bi;
        var rotated = new TransformedBitmap(bi, new RotateTransform(orientation switch { 6 => 90, 8 => 270, _ => 180 }));
        rotated.Freeze();
        return rotated;
    }

    // ---- Pruebas automatizadas
    public Task TestNavigateAsync(string dir) => NavigateAsync(dir, true);
    public void TestSelect(int count)
    {
        foreach (var f in _view) f.Selected = false;
        foreach (var f in _view.Where(f => !f.File.IsDir).Take(count)) f.Selected = true;
        if (_gridToggle.IsChecked != true) { _list.SelectedItems.Clear(); foreach (var f in _view.Where(f => f.Selected)) _list.SelectedItems.Add(f); }
        UpdateStatus();
    }
    public Task TestCopyAsync() => CopySelectionToPcAsync();
    public string TestStatus => _status.Text;
}
