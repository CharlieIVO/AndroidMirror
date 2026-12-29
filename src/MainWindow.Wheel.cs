using System.Runtime.InteropServices;
using System.Windows;
using AndroidMirror.Services;

namespace AndroidMirror;

// (v1.8) Rueda del ratón → deslizamiento de dedo (funciona en todas las apps)
public partial class MainWindow
{
    /// <summary>Ventana donde la rueda se convierte en deslizamiento (transmisión principal o ventana de app).</summary>
    internal sealed class WheelTarget
    {
        public IntPtr Top;        // ventana de Windows (para saber si está al frente)
        public IntPtr Child;      // ventana de scrcpy (donde se ve el teléfono)
        public required WheelSwiper Swiper;
        public required Func<(int W, int H)> DeviceSize;
        public bool StrictHit;    // (v2.1) varias ventanas internas comparten la ventana de arriba: la rueda va a la que está bajo el cursor
    }

    private volatile WheelTarget[] _wheelTargets = [];
    private volatile IntPtr[] _deskGroup = [];   // (v2.1) ventana del escritorio + sus ventanas internas (todas son ventanas de Windows distintas)
    private volatile (IntPtr Hwnd, AppSession Session)[] _appHwnds = [];
    private HookThread? _wheelHook;
    private WheelSwiper? _mainSwiper;
    private (int W, int H) _mainDevSize;

    /// <summary>Recalcula dónde aplica la rueda y pone/quita el gancho (solo existe si hace falta).</summary>
    private void RefreshWheelTargets()
    {
        var list = new List<WheelTarget>();
        // En modo escritorio la rueda normal es mejor (apps de escritorio con barras de desplazamiento)
        if (_streamWindow is { } sw && !_sessionDesktop && sw.ScreenChild != IntPtr.Zero)
        {
            if (_mainSwiper == null)
            {
                _mainSwiper = new WheelSwiper(EnsureControlAsync);
                if (_settings.WheelAsSwipe) _ = _mainSwiper.WarmUpAsync();   // la rueda responde desde la primera muesca
            }
            list.Add(new WheelTarget { Top = sw.Handle, Child = sw.ScreenChild, Swiper = _mainSwiper, DeviceSize = MainDeviceSizeNow });
        }
        foreach (var app in _appSessions)
            if (app.GetWheelTarget() is { } t) list.Add(t);
        foreach (var d in _deskApps)
            if (d.GetWheelTarget() is { } t2) list.Add(t2);
        _wheelTargets = list.ToArray();
        // ventanas de apps para los atajos F8 / F11 / F1 (el gancho de teclado corre en otro hilo)
        _appHwnds = _appSessions.Where(s => s.Window.IsLoaded).Select(s => (s.Window.Handle, s)).ToArray();

        _desktopHwnd = _shell?.Handle ?? IntPtr.Zero;
        _deskGroup = _shell == null ? [] : [_shell.Handle, .._deskApps.Select(d => d.Frame.Handle)];
        var needed = _settings.WheelAsSwipe && list.Count > 0;
        if (needed && _wheelHook == null)
            _wheelHook = new HookThread(() => new MouseHook(OnWheelHook), "AndroidMirror rueda");
        else if (!needed && _wheelHook != null)
        {
            _wheelHook.Dispose();
            _wheelHook = null;
        }
    }

    /// <summary>Gancho (hilo propio): solo atiende la rueda; todo lo demás pasa de inmediato.</summary>
    private bool OnWheelHook(MouseHook.Kind kind, int x, int y, int value, bool down)
    {
        if (kind != MouseHook.Kind.Wheel || _mouseCaptured) return false;
        if (KeyboardHook.IsDown(0x11)) return false;   // Ctrl + rueda = desplazamiento normal de Android
        var fg = KeyboardHook.ForegroundWindow;
        foreach (var t in _wheelTargets)
        {
            if (t.Top != fg && !(t.StrictHit && Array.IndexOf(_deskGroup, fg) >= 0)) continue;
            if (t.StrictHit && WindowFromPoint(new POINT { X = x, Y = y }) != t.Child) continue;
            if (!GetWindowRect(t.Child, out var r) || x < r.Left || x >= r.Right || y < r.Top || y >= r.Bottom) return false;
            var horizontal = KeyboardHook.IsDown(0x10);   // Shift + rueda = horizontal (carruseles)
            Dispatcher.BeginInvoke(() => HandleWheel(t, value, horizontal, x, y, r));
            return true;
        }
        return false;
    }

    private static void HandleWheel(WheelTarget t, int delta, bool horizontal, int x, int y, RECT r)
    {
        var (w, h) = t.DeviceSize();
        if (w <= 0 || h <= 0) return;
        double cw = r.Right - r.Left, ch = r.Bottom - r.Top;
        // scrcpy dibuja el teléfono centrado con barras negras: se descuentan para ubicar el punto
        var scale = Math.Min(cw / w, ch / h);
        var ox = (cw - w * scale) / 2;
        var oy = (ch - h * scale) / 2;
        var px = (x - r.Left - ox) / scale;
        var py = (y - r.Top - oy) / scale;
        if (px < 0 || py < 0 || px > w || py > h) return;
        t.Swiper.OnWheel(delta, horizontal, new Point(px, py), (w, h));
    }

    /// <summary>
    /// Tamaño de la pantalla del teléfono: se pregunta UNA vez al iniciar (lado corto × lado largo) y la orientación
    /// se toma del video de scrcpy (avisa cuando cambia al girar). Antes se preguntaba cada 3 s (carga extra).
    /// </summary>
    private async Task UpdateMainDeviceSizeAsync()
    {
        if (_sessionSerial != null && await _adb.GetCurrentSizeAsync(_sessionSerial) is { } s)
            _mainDevSize = (Math.Min(s.Width, s.Height), Math.Max(s.Width, s.Height));
    }

    /// <summary>Tamaño del teléfono en su orientación actual (según el video).</summary>
    private (int W, int H) MainDeviceSizeNow()
    {
        var (shortSide, longSide) = _mainDevSize;
        if (shortSide <= 0) return (0, 0);
        var video = _session?.VideoSize ?? (0, 0);
        return video.W > video.H ? (longSide, shortSide) : (shortSide, longSide);
    }

    private void WheelSetting_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingPrefs) return;
        _settings.WheelAsSwipe = WheelSwipeCheck.IsChecked == true;
        _settings.Save();
        RefreshWheelTargets();
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr h, out RECT r);
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
}
