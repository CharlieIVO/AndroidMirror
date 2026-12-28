using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AndroidMirror.Services;

namespace AndroidMirror;

/// <summary>
/// Ventana principal. El código está dividido por tema:
///   MainWindow.xaml.cs   → arranque, cierre, dispositivos, registro
///   MainWindow.Stream.cs → transmisión, ventana flotante, teclado, botones del teléfono
///   MainWindow.Display.cs→ resolución / formato / DPI del teléfono
///   MainWindow.Tools.cs  → Wi-Fi, capturas, APK, archivos, shell
///   MainWindow.Prefs.cs  → preferencias, perfil por teléfono, idioma, bandeja, aviso al conectar
/// </summary>
public partial class MainWindow : Window
{
    // Carpeta real del .exe (en la versión portátil AppContext.BaseDirectory apunta a %TEMP%)
    private readonly string _toolsDir = Path.Combine(
        Path.GetDirectoryName(Environment.ProcessPath) ?? AppContext.BaseDirectory, "scrcpy");
    private readonly string _capturesDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "AndroidMirror");
    private readonly string _videosDir =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "AndroidMirror");

    private string ScrcpyExe => Path.Combine(_toolsDir, "scrcpy.exe");
    private string AdbExe => Path.Combine(_toolsDir, "adb.exe");

    private readonly bool _startInTray;
    private readonly AppSettings _settings = AppSettings.Load();
    private AdbService _adb = null!;
    private DeviceGuard _guard = null!;
    private TrayIcon? _tray;

    // Transmisión
    private ScrcpySession? _session;
    private string? _sessionSerial;
    private string? _recordFile;
    private bool _syncingChecks;     // evita cambios en cadena mientras se cargan las casillas

    // Pantalla del teléfono
    private DisplayInfo? _displayInfo;
    private string? _displayInfoSerial;
    private bool _updatingDisplayUi;

    // Dispositivos y perfiles
    private readonly DispatcherTimer _deviceTimer = new() { Interval = TimeSpan.FromSeconds(3) };
    private bool _refreshing;
    private List<AndroidDevice> _devices = [];
    private readonly HashSet<string> _readySerials = [];
    private readonly Dictionary<string, string> _deviceKeys = [];
    private string? _profileKey;
    private string? _profileSerial;

    // Estado general
    private bool _loadingPrefs, _applyingLanguage, _promptOpen, _initialized, _exiting, _exitDone;

    public MainWindow() : this(false) { }

    public MainWindow(bool startInTray)
    {
        _startInTray = startInTray;
        Loc.SetLanguage(_settings.Language);
        // El tema se aplica antes de crear los controles (los estilos se basan en el tema Fluent)
        ThemeManager.Apply(_settings.ThemeMode, _settings.Accent, _settings.Mica);
        InitializeComponent();
        ThemeManager.Attach(this, micaCapable: true);
        ThemeManager.Changed += () => _streamWindow?.UpdateLayout();
        ApplyLanguage();
        DisplayInfoText.Text = Loc.T("Conecta un dispositivo para ver su resolución.");
        DeviceStatusText.Text = Loc.T("Conecta tu teléfono por USB con la depuración USB activada.");
        LoadGlobalPrefsToUi();
        UpdateVersionText();
        SetupTray();
        // Posición, tamaño y monitor de la última vez
        SourceInitialized += (_, _) => WindowPlacementHelper.Restore(this, _settings.MainPlacement);
        // Al abrir, la sección visible empieza desde arriba (los controles con foco no la desplazan)
        Loaded += (_, _) => Dispatcher.BeginInvoke(() => PageStream.ScrollToTop(), DispatcherPriority.ContextIdle);
        StartTestHook();   // solo en pruebas automatizadas (ver MainWindow.TestHook.cs)
        Dispatcher.BeginInvoke(async () => await InitAsync());
    }

    private AndroidDevice? SelectedDevice => DeviceCombo.SelectedItem as AndroidDevice;

    // =====================================================================
    // Inicio / cierre
    // =====================================================================
    private async Task InitAsync()
    {
        if (!File.Exists(ScrcpyExe) || !File.Exists(AdbExe))
        {
            Log(Loc.F("ERROR: no se encontró scrcpy/adb en {0}", _toolsDir));
            ShowFromTray();
            MessageBox.Show(this, Loc.F("No se encontraron scrcpy.exe / adb.exe en:\n{0}", _toolsDir),
                "Android Mirror", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }

        _adb = new AdbService(AdbExe);
        _guard = new DeviceGuard(_adb);
        _initialized = true;
        Log(Loc.T("Android Mirror listo. Buscando dispositivos…"));
        OnStartedAfterUpdate();
        await RefreshDevicesAsync(verbose: true, initialScan: true);

        _deviceTimer.Tick += async (_, _) =>
        {
            if (!DeviceCombo.IsDropDownOpen) await RefreshDevicesAsync(verbose: false);
        };
        _deviceTimer.Start();
        _ = StartupUpdateCheckAsync();   // (v1.9) buscar una versión nueva en GitHub
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_exitDone) return;
        e.Cancel = true;
        if (!_exiting && _settings.CloseToTray && _tray != null)
        {
            HideToTray();
            return;
        }
        _ = ExitAppAsync();
    }

    /// <summary>Salir de verdad: detener, restaurar los teléfonos (pausa + resolución nativa) y cerrar.</summary>
    private async Task ExitAppAsync()
    {
        if (_exiting) return;
        _exiting = true;
        if (IsVisible) SaveMainPlacement();
        Hide();
        SaveCurrentProfile();
        _settings.Save();
        _deviceTimer.Stop();

        _session?.Dispose();
        _session = null;
        CloseStreamWindow(reshowSettings: false);
        // (v1.7) Las apps abiertas en ventanas regresan a la pantalla del teléfono
        try { await StopQuickRecordingAsync().WaitAsync(TimeSpan.FromSeconds(8)); } catch { /* ignorar */ }
        CloseAppWindows();
        CloseShell(closeApps: false);
        _cameraWindow?.Close();
        _filesView?.CancelTransfers();
        StopNotificationWatcher();
        try { await StopInputModesAsync().WaitAsync(TimeSpan.FromSeconds(3)); } catch { /* ignorar */ }
        if (_initialized)
        {
            try { await _guard.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(10)); }
            catch { /* teléfono desconectado o lento */ }
        }

        _tray?.Dispose();
        _tray = null;
        _exitDone = true;
        Application.Current.Shutdown();
    }

    // =====================================================================
    // Dispositivos
    // =====================================================================
    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshDevicesAsync(verbose: true);

    private async Task RefreshDevicesAsync(bool verbose, string? selectSerial = null, bool initialScan = false)
    {
        if (_refreshing || !_initialized) return;
        _refreshing = true;
        var added = new List<AndroidDevice>();
        try
        {
            var list = await _adb.GetDevicesAsync();
            var changed = list.Count != _devices.Count || list.Zip(_devices).Any(p => p.First != p.Second);
            var keep = selectSerial ?? SelectedDevice?.Serial;

            if (changed)
            {
                _devices = list;
                DeviceCombo.ItemsSource = list;
                DeviceCombo.SelectedItem = list.FirstOrDefault(d => d.Serial == keep)
                                           ?? list.FirstOrDefault(d => d.IsReady)
                                           ?? list.FirstOrDefault();
            }
            else if (selectSerial != null)
            {
                DeviceCombo.SelectedItem = list.FirstOrDefault(d => d.Serial == selectSerial) ?? DeviceCombo.SelectedItem;
            }

            if (verbose)
                Log(list.Count == 0
                    ? Loc.T("No hay dispositivos. Revisa el cable y que la 'Depuración USB' esté activada.")
                    : Loc.F("{0} dispositivo(s) encontrado(s).", list.Count));

            // Conexiones y desconexiones
            var ready = list.Where(d => d.IsReady).ToList();
            var readySet = ready.Select(d => d.Serial).ToHashSet();
            foreach (var s in _readySerials.Where(s => !readySet.Contains(s)).ToList())
            {
                _readySerials.Remove(s);
                _guard.Forget(s);   // el vigía del teléfono ya restauró pantalla y pausó la multimedia
                Log(Loc.F("🔌 Desconectado: {0}", s));
            }
            foreach (var d in ready)
            {
                _guard.StartWatcher(d.Serial);
                if (_readySerials.Add(d.Serial)) added.Add(d);
            }
            UpdateDeviceStatus();
        }
        catch (Exception ex)
        {
            if (verbose) Log(Loc.F("Error al buscar dispositivos: {0}", ex.Message));
        }
        finally
        {
            _refreshing = false;
        }

        foreach (var d in added)
        {
            Log(Loc.F("📱 Conectado: {0}", $"{d.Model} ({d.Serial})"));
            await Safe(() => RememberWifiAsync(d));
            await Safe(() => OnDeviceConnectedAsync(d, initialScan));
        }
        await Safe(AutoReconnectWifiAsync);
    }

    private async void DeviceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        UpdateDeviceStatus();
        if (!_initialized) return;
        await Safe(LoadProfileForSelectedAsync);
        await LoadDisplayInfoAsync();
    }

    private void UpdateDeviceStatus()
    {
        var d = SelectedDevice;
        var running = _session?.IsRunning == true;
        DisplayPanel.IsEnabled = d?.IsReady == true;
        StartButton.IsEnabled = d?.IsReady == true && !running;
        StopButton.IsEnabled = running;
        // Iniciar y Detener ocupan el mismo lugar: solo se ve el que corresponde
        StartButton.Visibility = running ? Visibility.Collapsed : Visibility.Visible;
        StopButton.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
        _tray?.UpdateState(d?.IsReady == true, running);
        DeviceDot.SetResourceReference(System.Windows.Shapes.Shape.FillProperty, d switch
        {
            null => "AmText3",
            { IsReady: true } => running ? "AmDanger" : "AmSuccess",   // rojo = transmitiendo ("en vivo")
            _ => "AmWarning",
        });

        DeviceStatusText.Text = d switch
        {
            null => Loc.T("Conecta tu teléfono por USB con la depuración USB activada."),
            { State: "unauthorized" } => Loc.T("⚠ Acepta el aviso \"¿Permitir depuración USB?\" en el teléfono."),
            { State: "offline" } => Loc.T("⚠ Dispositivo sin conexión. Desconecta y vuelve a conectar el cable."),
            { IsReady: true } => Loc.T(d.IsWifi ? "Conectado por Wi-Fi" : "Conectado por USB") +
                                 (running ? Loc.T(" — transmitiendo") : ""),
            _ => Loc.F("Estado: {0}", d.State),
        };
        OnReadyDeviceMaybeChanged();
    }

    /// <summary>(v1.8) Como TryGetReadySerial pero sin escribir en el registro (revisiones en segundo plano).</summary>
    private bool ReadySerialQuiet(out string serial)
    {
        serial = SelectedDevice is { IsReady: true } d && _initialized ? d.Serial : "";
        return serial.Length > 0;
    }

    private string? _lastReadySerial;

    /// <summary>(v1.8) Cambió el teléfono listo: notificaciones y secciones Archivos/Apps se actualizan.</summary>
    private void OnReadyDeviceMaybeChanged()
    {
        var serial = ReadySerialQuiet(out var s) ? s : null;
        if (serial == _lastReadySerial) return;
        _lastReadySerial = serial;
        UpdateNotificationWatcher();
        RefreshVisibleSection();
    }

    private bool TryGetReadySerial(out string serial)
    {
        serial = "";
        var d = SelectedDevice;
        if (d is not { IsReady: true } || !_initialized)
        {
            Log(Loc.T("Selecciona un dispositivo conectado y autorizado."));
            return false;
        }
        serial = d.Serial;
        return true;
    }

    private static int TagInt(ComboBox combo, int fallback) =>
        combo.SelectedItem is ComboBoxItem { Tag: string s } && int.TryParse(s, out var v) ? v : fallback;

    // =====================================================================
    // Registro
    // =====================================================================
    private void ClearLog_Click(object sender, RoutedEventArgs e) => LogBox.Clear();

    private void Log(string message)
    {
        if (string.IsNullOrWhiteSpace(message)) return;
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(() => Log(message));
            return;
        }
        LogBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {message.TrimEnd()}\n");
        TestLog($"[{DateTime.Now:HH:mm:ss}] {message.TrimEnd()}");
        if (LogBox.LineCount > 2000) LogBox.Text = LogBox.Text[(LogBox.Text.Length / 2)..];
        LogBox.ScrollToEnd();
    }

    private async Task Safe(Func<Task> action)
    {
        try { await action(); }
        catch (Exception ex) { Log("Error: " + ex.Message); }
    }
}
