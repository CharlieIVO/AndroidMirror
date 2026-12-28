using AndroidMirror.Services;
using WinForms = System.Windows.Forms;

namespace AndroidMirror;

// (v1.8) Resolución de video automática según el monitor
public partial class MainWindow
{
    /// <summary>Lado largo del video: el elegido, o con "Automática" el lado largo del monitor más grande.</summary>
    private int StreamMaxSize()
    {
        if (TagOf(ResolutionCombo, "auto") != "auto") return TagInt(ResolutionCombo, 1600);
        var size = AutoMaxSize();
        Log(Loc.F("📐 Resolución automática: {0} px (según tu monitor).", size));
        return size;
    }

    /// <summary>
    /// El lado largo del monitor más grande (en píxeles reales): el teléfono vertical a pantalla completa y un juego
    /// en horizontal se ven nítidos, sin mandar más píxeles de los que el monitor puede mostrar (menos retraso).
    /// </summary>
    internal static int AutoMaxSize()
    {
        var longest = 0;
        try
        {
            foreach (var s in WinForms.Screen.AllScreens)
                longest = Math.Max(longest, Math.Max(s.Bounds.Width, s.Bounds.Height));
        }
        catch { /* sin información de monitores */ }
        if (longest <= 0) longest = 1920;
        return Math.Clamp(longest / 8 * 8, 1024, 3840);   // múltiplo de 8 (requisito de los codificadores)
    }
}
