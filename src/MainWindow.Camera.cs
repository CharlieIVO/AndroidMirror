using System.Windows;

namespace AndroidMirror;

// (v1.8) Cámara del teléfono en una ventana
public partial class MainWindow
{
    private CameraWindow? _cameraWindow;

    private void OpenCameraWindow()
    {
        if (!TryGetReadySerial(out var serial)) { ShowFromTray(); return; }
        if (_cameraWindow is { IsLoaded: true } w && w.Serial == serial)
        {
            if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
            w.Activate();
            return;
        }
        _cameraWindow?.Close();
        var model = SelectedDevice?.Model is { Length: > 0 } m ? m : serial;
        var win = new CameraWindow(_settings, serial, model, ScrcpyExe, AdbExe, LogFromAnyThread);
        win.Closed += (_, _) => { if (ReferenceEquals(_cameraWindow, win)) _cameraWindow = null; };
        _cameraWindow = win;
        win.Show();
    }

    private void OpenCamera_Click(object sender, RoutedEventArgs e) => OpenCameraWindow();
}
