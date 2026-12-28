using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace AndroidMirror.Services;

/// <summary>
/// Temas de la app: modo (claro / oscuro / medianoche / automático), color de acento y fondo translúcido (Mica).
/// Usa el tema Fluent de WPF para los controles estándar y una paleta propia (claves "Am…") para el diseño.
/// </summary>
public static class ThemeManager
{
    public sealed record AccentInfo(string Id, string Name, Color Light, Color Dark, bool DarkText = false);

    // Paleta de acentos de Apple (versión clara / oscura)
    public static readonly AccentInfo[] Accents =
    [
        new("blue", "Azul", C("#007AFF"), C("#0A84FF")),
        new("purple", "Morado", C("#AF52DE"), C("#BF5AF2")),
        new("pink", "Rosa", C("#FF2D55"), C("#FF375F")),
        new("red", "Rojo", C("#FF3B30"), C("#FF453A")),
        new("orange", "Naranja", C("#FF9500"), C("#FF9F0A")),
        new("yellow", "Amarillo", C("#FFCC00"), C("#FFD60A"), DarkText: true),
        new("green", "Verde", C("#34C759"), C("#30D158")),
        new("graphite", "Grafito", C("#8E8E93"), C("#98989D")),
    ];

    public static string Mode { get; private set; } = "system";      // light | dark | midnight | system
    public static string AccentId { get; private set; } = "blue";
    public static bool Mica { get; private set; } = true;
    public static bool IsDark { get; private set; }

    /// <summary>Se dispara después de aplicar un tema (para refrescar colores puestos desde código).</summary>
    public static event Action? Changed;

    private static readonly List<WeakReference<Window>> Windows = [];
    private static bool _listening;

    private static Color C(string hex) => (Color)ColorConverter.ConvertFromString(hex);

    public static AccentInfo CurrentAccent => Accents.FirstOrDefault(a => a.Id == AccentId) ?? Accents[0];
    public static Color AccentColor => IsDark ? CurrentAccent.Dark : CurrentAccent.Light;

    public static void Apply(string mode, string accentId, bool mica)
    {
        Mode = mode;
        AccentId = accentId;
        Mica = mica;
        var effective = mode == "system" ? (SystemUsesLightTheme() ? "light" : "dark") : mode;
        IsDark = effective != "light";

        var app = Application.Current;
#pragma warning disable WPF0001 // API Fluent (experimental en WPF)
        app.ThemeMode = IsDark ? ThemeMode.Dark : ThemeMode.Light;
#pragma warning restore WPF0001

        // Paleta propia
        var dicts = app.Resources.MergedDictionaries;
        // Ojo: el diccionario de Fluent también está en una carpeta "Themes/": se distingue por el nombre del ensamblado
        var old = dicts.FirstOrDefault(d => d.Source?.OriginalString is { } s && s.Contains("Themes/")
                                            && !s.Contains("Fluent", StringComparison.OrdinalIgnoreCase));
        var palette = new ResourceDictionary
        {
            Source = new Uri($"pack://application:,,,/Themes/{effective switch { "midnight" => "Midnight", "dark" => "Dark", _ => "Light" }}.xaml"),
        };
        if (old != null) dicts[dicts.IndexOf(old)] = palette;
        else dicts.Add(palette);

        // Acento (propio + claves del tema Fluent)
        var accent = AccentColor;
        var r = app.Resources;
        r["AmAccent"] = Frozen(accent);
        r["AmAccentSoft"] = Frozen(Color.FromArgb(0x30, accent.R, accent.G, accent.B));
        r["AmOnAccent"] = Frozen(CurrentAccent.DarkText ? Colors.Black : Colors.White);
        r["SystemAccentColor"] = accent;
        foreach (var (key, f) in new[] { ("Light1", 0.15), ("Light2", 0.3), ("Light3", 0.45) })
            r["SystemAccentColor" + key] = Blend(accent, Colors.White, f);
        foreach (var (key, f) in new[] { ("Dark1", 0.15), ("Dark2", 0.3), ("Dark3", 0.45) })
            r["SystemAccentColor" + key] = Blend(accent, Colors.Black, f);
        // Controles de Fluent que tienen su propia clave de color (deslizador, foco de cuadros de texto)
        foreach (var key in new[] { "SliderThumbBackground", "SliderThumbBackgroundPointerOver", "SliderThumbBackgroundPressed",
                                    "SliderTrackValueFill", "SliderTrackValueFillPointerOver", "SliderTrackValueFillPressed",
                                    "SliderOuterThumbBackground", "TextControlFocusedBorderBrush", "TextControlBorderBrushFocused",
                                    "TextControlElevationBorderFocusedBrush", "ControlStrongFillColorAccentBrush" })
            r[key] = Frozen(accent);
        r["AccentFillColorDefaultBrush"] = Frozen(accent);
        r["AccentFillColorSecondaryBrush"] = Frozen(Color.FromArgb(0xE6, accent.R, accent.G, accent.B));
        r["AccentFillColorTertiaryBrush"] = Frozen(Color.FromArgb(0xCC, accent.R, accent.G, accent.B));
        r["AccentTextFillColorPrimaryBrush"] = Frozen(accent);
        r["AccentTextFillColorSecondaryBrush"] = Frozen(accent);
        r["AccentTextFillColorTertiaryBrush"] = Frozen(accent);

        ApplyControlTweaks(r);

        foreach (var w in LiveWindows()) ApplyChrome(w);

        if (!_listening)
        {
            _listening = true;
            SystemEvents.UserPreferenceChanged += (_, e) =>
            {
                if (Mode == "system" && e.Category == UserPreferenceCategory.General)
                    app.Dispatcher.BeginInvoke(() => Apply(Mode, AccentId, Mica));
            };
        }
        Changed?.Invoke();
    }

    /// <summary>Márgenes cómodos sobre los estilos Fluent de ComboBox / TextBox / Slider.</summary>
    private static void ApplyControlTweaks(ResourceDictionary r)
    {
        foreach (var t in new[] { typeof(ComboBox), typeof(TextBox) })
        {
            r.Remove(t);
            var baseStyle = Application.Current.TryFindResource(t) as Style;
            var s = new Style(t, baseStyle);
            s.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0, 4, 0, 4)));
            s.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 32.0));
            r[t] = s;
        }
    }

    private static SolidColorBrush Frozen(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }

    private static Color Blend(Color a, Color b, double f) => Color.FromRgb(
        (byte)(a.R + (b.R - a.R) * f), (byte)(a.G + (b.G - a.G) * f), (byte)(a.B + (b.B - a.B) * f));

    public static bool SystemUsesLightTheme()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is not int v || v != 0;
        }
        catch { return true; }
    }

    // ---------------- Ventanas ----------------

    /// <summary>Registra una ventana: barra de título y fondo acordes al tema, ahora y en cada cambio.</summary>
    public static void Attach(Window w, bool micaCapable = false)
    {
        w.SetResourceReference(Control.BackgroundProperty, "AmWindowBg");
        w.SetResourceReference(Control.ForegroundProperty, "AmText");
        w.FontFamily = (FontFamily)Application.Current.Resources["UiFont"];
        if (micaCapable) MicaWindows.Add(new WeakReference<Window>(w));
        Windows.Add(new WeakReference<Window>(w));
        if (new WindowInteropHelper(w).Handle != IntPtr.Zero) ApplyChrome(w);
        else w.SourceInitialized += (_, _) => ApplyChrome(w);
    }

    private static readonly List<WeakReference<Window>> MicaWindows = [];

    private static IEnumerable<Window> LiveWindows()
    {
        Windows.RemoveAll(r => !r.TryGetTarget(out _));
        foreach (var r in Windows) if (r.TryGetTarget(out var w)) yield return w;
    }

    private static bool WantsMica(Window w) =>
        Mica && Environment.OSVersion.Version.Build >= 22621 && MicaWindows.Any(r => r.TryGetTarget(out var x) && x == w);

    public static void ApplyChrome(Window w)
    {
        var hwnd = new WindowInteropHelper(w).Handle;
        if (hwnd == IntPtr.Zero) return;
        int dark = IsDark ? 1 : 0;
        DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
        int round = DWMWCP_ROUND;
        DwmSetWindowAttribute(hwnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));

        if (WantsMica(w))
        {
            // Fondo translúcido: la ventana deja ver el material Mica del sistema
            w.Background = Brushes.Transparent;
            if (HwndSource.FromHwnd(hwnd) is { CompositionTarget: { } ct }) ct.BackgroundColor = Colors.Transparent;
            var m = new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref m);
            int backdrop = DWMSBT_MAINWINDOW;
            DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
            int none = DWMWA_COLOR_DEFAULT;
            DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref none, sizeof(int));
        }
        else
        {
            w.SetResourceReference(Control.BackgroundProperty, "AmWindowBg");
            int backdrop = DWMSBT_NONE;
            DwmSetWindowAttribute(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, ref backdrop, sizeof(int));
            // Barra de título del mismo color que la ventana (aspecto limpio, Windows 11)
            if (Application.Current.TryFindResource("AmWindowBg") is SolidColorBrush bg)
            {
                int colorRef = bg.Color.R | (bg.Color.G << 8) | (bg.Color.B << 16);
                DwmSetWindowAttribute(hwnd, DWMWA_CAPTION_COLOR, ref colorRef, sizeof(int));
            }
        }
    }

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
    private const int DWMWA_CAPTION_COLOR = 35;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38;
    private const int DWMWCP_ROUND = 2;
    private const int DWMSBT_NONE = 1, DWMSBT_MAINWINDOW = 2;
    private const int DWMWA_COLOR_DEFAULT = unchecked((int)0xFFFFFFFF);

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);
}
