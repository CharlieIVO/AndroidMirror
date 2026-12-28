using System.Windows;
using System.Windows.Controls;

namespace AndroidMirror;

// (v1.8) Archivos del teléfono: sección dentro de la app
public partial class MainWindow
{
    private FilesView? _filesView;

    /// <summary>Registro seguro desde cualquier hilo (las copias corren en segundo plano).</summary>
    private void LogFromAnyThread(string message) => Dispatcher.BeginInvoke(() => Log(message));

    private FilesView FilesSection()
    {
        if (_filesView == null)
        {
            _filesView = new FilesView(_adb, _settings, LogFromAnyThread) { Quiet = TestDir != null };
            FilesHost.Content = _filesView;
        }
        return _filesView;
    }

    /// <summary>Abre la app en la sección Archivos (desde la bandeja o el panel de la transmisión).</summary>
    private void OpenFileManager()
    {
        ShowFromTray();
        ShowPage("PageFiles");
    }

    /// <summary>Al mostrar una sección: Archivos y Apps cargan el teléfono seleccionado (o avisan si no hay).</summary>
    private void OnSectionShown(string page)
    {
        if (page is "PageFiles" or "PageApps") EnsureRoomForSection();
        if (page == "PageFiles")
        {
            var serial = ReadySerialQuiet(out var s) ? s : null;
            var model = SelectedDevice?.Model is { Length: > 0 } m ? m : s ?? "";
            _ = Safe(() => FilesSection().ShowDeviceAsync(serial, model));
        }
        else if (page == "PageApps")
        {
            ShowAppsSection();
        }
    }

    /// <summary>
    /// Archivos y Apps necesitan espacio: si la ventana es muy chica, se agranda (sin salirse del monitor donde está).
    /// </summary>
    private void EnsureRoomForSection()
    {
        if (WindowState != WindowState.Normal || !IsLoaded) return;
        const double wantW = 1180, wantH = 780;
        if (Width >= wantW && Height >= wantH) return;
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        var screen = System.Windows.Forms.Screen.FromHandle(hwnd).WorkingArea;   // píxeles reales
        var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
        double areaL = screen.Left / dpi.DpiScaleX, areaT = screen.Top / dpi.DpiScaleY;
        double areaW = screen.Width / dpi.DpiScaleX, areaH = screen.Height / dpi.DpiScaleY;
        var w = Math.Min(Math.Max(Width, wantW), areaW - 16);
        var h = Math.Min(Math.Max(Height, wantH), areaH - 16);
        var cx = Left + Width / 2;
        var cy = Top + Height / 2;
        Width = w;
        Height = h;
        Left = Math.Clamp(cx - w / 2, areaL + 8, areaL + areaW - w - 8);
        Top = Math.Clamp(cy - h / 2, areaT + 8, areaT + areaH - h - 8);
    }

    /// <summary>Si se cambia de teléfono con una de estas secciones abierta, se recarga.</summary>
    private void RefreshVisibleSection()
    {
        if (NavList?.SelectedItem is ListBoxItem { Tag: string page } && page is "PageFiles" or "PageApps")
            OnSectionShown(page);
    }
}
