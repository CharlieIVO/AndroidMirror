using System.Windows;
using System.Windows.Controls;
using AndroidMirror.Services;

namespace AndroidMirror;

// Modo escritorio: Samsung DeX (One UI 8+) o escritorio de Android en una pantalla virtual creada por scrcpy
public partial class MainWindow
{
    private bool _sessionDesktop;
    private bool _desktopIsSamsung;   // DeX tiene su propio escritorio; los demás no muestran inicio en la pantalla virtual

    // Ajustes globales que activan el escritorio de Android en pantallas externas/virtuales
    private static readonly string[] DesktopGlobals =
        ["force_desktop_mode_on_external_displays", "enable_freeform_support", "force_resizable_activities"];

    /// <summary>Pantalla donde van teclas, toques y apps: la virtual en modo escritorio, 0 en modo normal.</summary>
    private int TargetDisplayId => _sessionDesktop ? _session?.VirtualDisplayId ?? 0 : 0;

    private (int W, int H) DesktopSize()
    {
        var tag = TagOf(DesktopResCombo, "1920x1080").Split('x');
        return (int.Parse(tag[0]), int.Parse(tag[1]));
    }

    private double DesktopRatio()
    {
        var (w, h) = DesktopSize();
        return (double)h / w;
    }

    private void DisplayMode_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (DesktopOptions == null) return;
        DesktopOptions.Visibility = TagOf(DisplayModeCombo, "normal") == "desktop" ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Prepara el teléfono para el modo escritorio y devuelve el valor de --new-display.</summary>
    private async Task<string> PrepareDesktopModeAsync(string serial)
    {
        var (w, h) = DesktopSize();
        var baseDpi = TagOf(DesktopScaleCombo, "medium") switch { "small" => 140, "large" => 210, _ => 170 };
        var dpi = (int)Math.Round(baseDpi * h / 1080.0);

        var maker = (await _adb.GetPropAsync(serial, "ro.product.manufacturer")).ToLowerInvariant();
        _desktopIsSamsung = maker.Contains("samsung");
        if (_desktopIsSamsung)
        {
            int.TryParse(await _adb.GetPropAsync(serial, "ro.build.version.oneui"), out var oneUi);
            Log(oneUi is > 0 and < 80000
                ? Loc.T("⚠ Samsung DeX en la PC requiere One UI 8 o superior; este teléfono podría mostrar solo una pantalla vacía.")
                : Loc.T("🖥 Modo escritorio: Samsung DeX."));
        }
        else if (DesktopForceAndroidCheck.IsChecked == true)
        {
            // Se guarda el valor original y se registra su restauración (aunque se desconecte el cable)
            var restore = new List<string>();
            foreach (var key in DesktopGlobals)
            {
                var original = (await _adb.ShellAsync(serial, $"settings get global {key}")).Output.Trim();
                restore.Add(original is "" or "null" ? $"settings delete global {key}" : $"settings put global {key} {original}");
                await _adb.ShellAsync(serial, $"settings put global {key} 1");
            }
            await _guard.SetExtraCleanupAsync(serial, "desktop", restore);
            Log(Loc.T("🖥 Modo escritorio de Android activado (experimental). Se desactiva al detener."));
        }
        else
        {
            Log(Loc.T("🖥 Modo escritorio: pantalla virtual (sin forzar el escritorio de Android)."));
        }
        return $"{w}x{h}/{dpi}";
    }
}
