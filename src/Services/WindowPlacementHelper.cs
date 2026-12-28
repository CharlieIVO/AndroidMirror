using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AndroidMirror.Services;

/// <summary>Posición guardada de una ventana (coordenadas de Windows, incluye el monitor).</summary>
public sealed class SavedPlacement
{
    public int Left { get; set; }
    public int Top { get; set; }
    public int Right { get; set; }
    public int Bottom { get; set; }
    public bool Maximized { get; set; }
}

/// <summary>
/// Guarda y restaura posición, tamaño, monitor y estado (maximizada) con Get/SetWindowPlacement,
/// que maneja correctamente varios monitores y distintas escalas (DPI).
/// </summary>
public static class WindowPlacementHelper
{
    public static SavedPlacement? Capture(Window window)
    {
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return null;
        var wp = new WINDOWPLACEMENT { length = Marshal.SizeOf<WINDOWPLACEMENT>() };
        if (!GetWindowPlacement(hwnd, ref wp)) return null;
        var r = wp.rcNormalPosition;
        if (r.Right - r.Left < 50 || r.Bottom - r.Top < 50) return null;
        return new SavedPlacement
        {
            Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom,
            Maximized = wp.showCmd == SW_SHOWMAXIMIZED,
        };
    }

    /// <summary>Restaura la posición (llamar en SourceInitialized). Devuelve false si no se pudo (p. ej. el monitor ya no existe).</summary>
    public static bool Restore(Window window, SavedPlacement? p)
    {
        if (p == null) return false;
        var hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero) return false;

        var rect = new RECT { Left = p.Left, Top = p.Top, Right = p.Right, Bottom = p.Bottom };
        // Si el monitor donde estaba ya no existe, se deja la posición por defecto
        if (MonitorFromRect(ref rect, MONITOR_DEFAULTTONULL) == IntPtr.Zero) return false;

        var wp = new WINDOWPLACEMENT
        {
            length = Marshal.SizeOf<WINDOWPLACEMENT>(),
            showCmd = p.Maximized ? SW_SHOWMAXIMIZED : SW_SHOWNORMAL,
            rcNormalPosition = rect,
        };
        // Con monitores de distinta escala (p. ej. laptop al 150 % y monitores al 100 %): la ventana se crea en
        // el monitor principal y, al llevarla a otro con distinta escala, Windows la reescala (WM_DPICHANGED) y
        // quedaba 1.5× más grande. Primera pasada = llevarla al monitor (cambia la escala);
        // segunda = aplicar el tamaño exacto, ya con la escala correcta.
        var ok = SetWindowPlacement(hwnd, ref wp);
        if (ok) SetWindowPlacement(hwnd, ref wp);

        // Por si Windows aplica el cambio de escala hasta que la ventana se muestra: una pasada más al mostrarse
        if (ok && !p.Maximized)
        {
            void Again(object? s, EventArgs e)
            {
                window.ContentRendered -= Again;
                var again = wp;
                SetWindowPlacement(hwnd, ref again);
            }
            window.ContentRendered += Again;
        }
        return ok;
    }

    private const int SW_SHOWNORMAL = 1, SW_SHOWMAXIMIZED = 3;
    private const uint MONITOR_DEFAULTTONULL = 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPLACEMENT
    {
        public int length;
        public int flags;
        public int showCmd;
        public POINT ptMinPosition;
        public POINT ptMaxPosition;
        public RECT rcNormalPosition;
    }

    [DllImport("user32.dll")] private static extern bool GetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT wp);
    [DllImport("user32.dll")] private static extern bool SetWindowPlacement(IntPtr hWnd, ref WINDOWPLACEMENT wp);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromRect(ref RECT rect, uint flags);
}
