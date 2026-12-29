using System.IO;
using System.Text.Json;
using Microsoft.Win32;

namespace AndroidMirror.Services;

/// <summary>Qué hacer cuando se conecta un teléfono.</summary>
public static class ConnectAction
{
    public const string Ask = "ask";
    public const string Auto = "auto";
    public const string None = "none";
}

/// <summary>Opciones guardadas para un teléfono concreto (clave = número de serie real del equipo).</summary>
public sealed class DeviceProfile
{
    public string Model { get; set; } = "";
    public string OnConnect { get; set; } = ConnectAction.Ask;

    // Transmisión
    public string VideoMaxSize { get; set; } = "auto";   // (v1.8) automática según el monitor
    public string BitRate { get; set; } = "8";
    public string MaxFps { get; set; } = "60";
    public string KeyboardMode { get; set; } = "uhid";
    public bool HideIme { get; set; } = true;
    public bool Embed { get; set; } = true;
    public bool OnTop { get; set; }
    public bool Audio { get; set; } = true;            // (v1.2) se conserva para leer perfiles antiguos
    public string AudioMode { get; set; } = "auto";    // auto | pc | both | phone
    public string AudioBuffer { get; set; } = "120";
    public string VideoCodec { get; set; } = "h264";
    public string VideoBuffer { get; set; } = "0";
    public bool StayAwake { get; set; } = true;
    public bool ScreenOff { get; set; }
    public bool Record { get; set; }

    // Pantalla del teléfono
    public string Aspect { get; set; } = "0";
    public string DisplayRes { get; set; } = "0";
    public bool CustomRes { get; set; }
    public string CustomWidth { get; set; } = "";
    public string CustomHeight { get; set; } = "";
    public bool AutoDpi { get; set; } = true;
    public string Dpi { get; set; } = "";
    public bool ApplyDisplayOnStart { get; set; }

    // v1.5: modo escritorio (Samsung DeX / escritorio de Android) en una pantalla virtual
    public string DisplayMode { get; set; } = "normal";       // normal | desktop
    public string DesktopRes { get; set; } = "1920x1080";
    public string DesktopScale { get; set; } = "medium";      // small | medium | large
    public bool DesktopForceAndroid { get; set; } = true;     // activar el escritorio de Android si no es Samsung

    // v1.5: Wi-Fi
    public string? LastWifiAddress { get; set; }
    public DateTime? LastPhotoImport { get; set; }   // (v1.7) "Importar fotos nuevas": hasta qué fecha ya se importó
}

/// <summary>Un control táctil del mapeo para juegos (coordenadas relativas 0–1 de la pantalla).</summary>
public sealed class TouchControl
{
    public string Type { get; set; } = "button";   // button | joystick | look
    public double X { get; set; } = 0.5;
    public double Y { get; set; } = 0.5;
    public double Radius { get; set; } = 0.08;     // joystick / cámara: radio relativo al lado corto
    public int Key { get; set; }                   // botón: tecla o botón del ratón (VK)
    public int[] Keys { get; set; } = [];          // joystick: arriba, abajo, izquierda, derecha
    public double Sensitivity { get; set; } = 1.0; // cámara
}

/// <summary>Perfil de un juego/app: se aplica solo cuando esa app está en primer plano.</summary>
public sealed class GameProfile
{
    public string AppName { get; set; } = "";
    public string Mode { get; set; } = "none";          // none | gamepad | touch  (se activa al abrir la app)
    public string? GamepadPreset { get; set; }
    public Dictionary<string, int[]>? GamepadKeys { get; set; }
    public List<TouchControl> Touch { get; set; } = [];
    public bool Landscape { get; set; } = true;
}

/// <summary>Preferencias globales + perfiles por teléfono. Se guardan en %APPDATA%\AndroidMirror\settings.json.</summary>
public sealed class AppSettings
{
    public string Language { get; set; } = "es-MX";
    public bool StartWithWindows { get; set; }
    public bool CloseToTray { get; set; } = true;
    public bool TrayHintShown { get; set; }

    // v1.4: ventanas (iguales para cualquier teléfono)
    public bool HideSettingsWhileStreaming { get; set; } = true;
    public SavedPlacement? MainPlacement { get; set; }
    public SavedPlacement? StreamPlacement { get; set; }

    // v1.4: gamepad (global)
    public string GamepadPreset { get; set; } = "xbox";
    public Dictionary<string, int[]>? GamepadKeys { get; set; }   // null = teclas del preset
    public string GamepadHotkey { get; set; } = "ctrl+alt+g";

    // v1.4: actualizaciones
    public string? LastVersion { get; set; }

    // v1.5: apariencia
    public string ThemeMode { get; set; } = "system";   // light | dark | midnight | system
    public string Accent { get; set; } = "blue";
    public bool Mica { get; set; } = true;

    // v1.5: ventana de transmisión
    public bool LeftPanelOpen { get; set; } = true;
    public bool RightPanelOpen { get; set; } = true;
    public bool BottomPanelOpen { get; set; } = true;
    public SavedPlacement? DesktopPlacement { get; set; }   // posición de la ventana en modo escritorio
    public bool StreamBorderless { get; set; }              // (v1.6) ventana de transmisión sin bordes
    // (v1.8.2) Modo inmersivo en la transmisión principal (sin paneles, barra • • • arriba)
    public bool StreamImmersive { get; set; } = true;
    // (v1.8.2) Sin bordes (con paneles) por app; el inmersivo es el de AppsWithPanels (ausente = inmersivo)
    public HashSet<string> AppsBorderless { get; set; } = [];
    // (v1.8.2) Migración de los modos de ventana: el inmersivo pasa a ser el modo de arranque de todo
    public bool ModesMigrated182 { get; set; }
    public int Brightness { get; set; } = 100;   // brillo por software 10–100

    // (v1.7) Archivos del teléfono
    public string? FilesDestination { get; set; }            // carpeta de la PC donde se copian (null = Imágenes\AndroidMirror)
    public bool FilesOrganizeByDate { get; set; } = true;    // carpetas Año\Mes
    public bool FilesSkipExisting { get; set; } = true;      // no copiar lo que ya está (mismo nombre y tamaño)
    public bool FilesShowHidden { get; set; }
    public bool FilesGridView { get; set; } = true;          // miniaturas (true) o lista
    public SavedPlacement? FilesPlacement { get; set; }

    // (v1.8)
    public bool WheelAsSwipe { get; set; } = true;          // rueda del ratón = deslizar el dedo
    // (v1.8.1) Apagadas por defecto. Nombre nuevo: el "true" que v1.8 guardó solo no cuenta como elección del usuario
    public bool PhoneNotificationsOn { get; set; } = false; // notificaciones del teléfono en Windows
    public bool AppLeftPanel { get; set; } = true;          // paneles de las ventanas de apps
    public bool AppRightPanel { get; set; } = true;
    public bool AppBottomPanel { get; set; } = true;
    public Dictionary<string, bool> AppImmersive { get; set; } = [];   // (v1.8.0, ya no se usa)
    // (v1.8.1) Las ventanas de apps abren en modo inmersivo; aquí quedan las apps que prefieres con paneles
    public HashSet<string> AppsWithPanels { get; set; } = [];
    public HashSet<string> AppPlacementIsImmersive { get; set; } = [];   // la posición guardada ya es la del modo inmersivo
    public int ImmersiveHintCount { get; set; }   // el aviso de cómo salir se muestra las primeras 3 veces
    // Las posiciones de v1.7 eran de ventanas sin paneles (muy angostas): v1.8 guarda las suyas aparte
    public Dictionary<string, SavedPlacement> AppWindowPlacementsV18 { get; set; } = [];
    public string CameraFacing { get; set; } = "back";
    public HashSet<string> AppVdNoDecorSerials { get; set; } = [];   // (v1.9.2) teléfonos que necesitan la pantalla virtual sin decoraciones (p. ej. Samsung)
    public Dictionary<string, string> AppWindowModes { get; set; } = [];   // (v2.0) por app: phone | tablet | pc (la app se reacomoda al tamaño de la ventana)
    // (v2.1) Escritorio de una sola ventana
    public string DesktopStyle { get; set; } = "mac";               // mac | windows
    public string DesktopWallpaper { get; set; } = "preset:aurora";  // preset:<id> | ruta de una imagen
    public Dictionary<string, string> DesktopAppModes { get; set; } = [];   // por app: phone | tablet | pc (por defecto tablet)
    public Dictionary<string, double[]> DesktopAppLimits { get; set; } = [];   // por app: [proporción ancho/alto, ancho máximo en dp]; [0, 0] = la app llena la ventana (sin límite)
    public Dictionary<string, int[]> DesktopFrames { get; set; } = [];      // por app: x, y, ancho, alto (en DIP del escritorio)
    public Dictionary<string, int> CameraOrientation { get; set; } = [];   // (v1.9) giro recordado por cámara (front / back)
    // (v1.9) Actualización automática desde GitHub
    public bool UpdateCheckOnStart { get; set; } = true;     // buscar al iniciar (y preguntar)
    public bool UpdateAutoInstall { get; set; }              // instalar sin preguntar
    public SavedPlacement? CameraPlacement { get; set; }

    // (v1.7) Apps en ventanas
    public List<string> FavoriteApps { get; set; } = [];
    public bool DownloadAppIcons { get; set; } = true;       // íconos reales extraídos del APK en el teléfono (sin internet)
    public SavedPlacement? AppsPlacement { get; set; }
    public Dictionary<string, SavedPlacement> AppWindowPlacements { get; set; } = [];
    public Dictionary<string, bool> AppWindowLandscape { get; set; } = [];

    // v1.5: ratón en modo gamepad
    public bool MouseAim { get; set; } = true;
    public double MouseSensitivity { get; set; } = 1.0;
    public bool MouseInvertY { get; set; }

    // v1.5: mapeo táctil y perfiles por juego (clave = paquete de la app)
    public string TouchHotkey { get; set; } = "ctrl+alt+t";
    public bool TouchShowHints { get; set; } = true;
    public Dictionary<string, GameProfile> Games { get; set; } = [];

    // v1.5: Wi-Fi
    public bool WifiAutoReconnect { get; set; } = true;
    public Dictionary<string, DeviceProfile> Devices { get; set; } = [];

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    /// <summary>Carpeta de ajustes. La variable ANDROIDMIRROR_SETTINGS_DIR permite aislar los ajustes en pruebas.</summary>
    public static string Folder =>
        Environment.GetEnvironmentVariable("ANDROIDMIRROR_SETTINGS_DIR") is { Length: > 0 } dir
            ? dir
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AndroidMirror");

    public static string FilePath => Path.Combine(Folder, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath), JsonOptions) ?? new AppSettings();
                if (!s.ModesMigrated182)
                {
                    // v1.8.2: todo abre en modo inmersivo; se descartan las preferencias de modos de versiones anteriores
                    s.ModesMigrated182 = true;
                    s.StreamImmersive = true;
                    s.StreamBorderless = false;
                    s.AppsWithPanels.Clear();
                    s.AppsBorderless.Clear();
                    s.AppPlacementIsImmersive.Clear();
                }
                return s;
            }
        }
        catch
        {
            // Archivo dañado: se empieza con valores por defecto
        }
        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, JsonOptions));
            File.Move(tmp, FilePath, overwrite: true);
        }
        catch
        {
            // No es crítico si no se puede guardar
        }
    }

    public DeviceProfile GetProfile(string key, string model)
    {
        if (!Devices.TryGetValue(key, out var p))
        {
            p = new DeviceProfile();
            Devices[key] = p;
        }
        if (!string.IsNullOrEmpty(model)) p.Model = model;
        return p;
    }
}

/// <summary>Registro de inicio automático con Windows (solo para el usuario actual).</summary>
public static class StartupManager
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "AndroidMirror";

    /// <summary>Copia con ajustes aislados (pruebas): nunca toca el inicio con Windows del usuario.</summary>
    private static bool IsIsolatedCopy =>
        Environment.GetEnvironmentVariable("ANDROIDMIRROR_SETTINGS_DIR") is { Length: > 0 };

    /// <summary>
    /// Solo corrige la ruta si la registrada ya no existe (la app se movió de carpeta).
    /// Antes se sobrescribía siempre con la copia que arrancaba, y otra copia (p. ej. una de prueba
    /// o una versión vieja) podía "robarse" el inicio con Windows.
    /// </summary>
    public static void RepairIfMoved()
    {
        if (IsIsolatedCopy) return;
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        if (key?.GetValue(ValueName) is not string cmd) { Apply(true); return; }
        var m = System.Text.RegularExpressions.Regex.Match(cmd, "^\"([^\"]+)\"");
        var path = m.Success ? m.Groups[1].Value : cmd.Split(' ')[0];
        if (!File.Exists(path)) Apply(true);
    }

    public static void Apply(bool enabled)
    {
        if (IsIsolatedCopy) return;
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                        ?? Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled && Environment.ProcessPath is { } exe)
            key.SetValue(ValueName, $"\"{exe}\" --tray");
        else if (key.GetValue(ValueName) != null)
            key.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string;
    }
}
