using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace AndroidMirror.Controls;

/// <summary>
/// Integra una ventana Win32 externa (la ventana de scrcpy) dentro de la interfaz WPF.
/// </summary>
public sealed class ExternalWindowHost : HwndHost
{
    private IntPtr _container;
    private IntPtr _child;
    private int _origStyle, _origExStyle;
    private readonly DispatcherTimer _fitTimer;

    public ExternalWindowHost()
    {
        // scrcpy redimensiona su ventana al girar el teléfono; la volvemos a ajustar periódicamente
        _fitTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
        _fitTimer.Tick += (_, _) => FitChild();
    }

    public bool HasChild => _child != IntPtr.Zero && IsWindow(_child);

    /// <summary>Ventana integrada (la de scrcpy) o IntPtr.Zero.</summary>
    public IntPtr ChildHandle => HasChild ? _child : IntPtr.Zero;

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        // (v1.8.1) SS_BLACKRECT: si la imagen de scrcpy tarda en repintarse, se ve negro (igual que las orillas) y no un destello blanco
        _container = CreateWindowEx(0, "static", "", WS_CHILD | WS_VISIBLE | WS_CLIPCHILDREN | SS_BLACKRECT,
            0, 0, 100, 100, hwndParent.Handle, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
        return new HandleRef(this, _container);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _fitTimer.Stop();
        if (HasChild)
        {
            try { ShowWindow(_child, 0); SetParent(_child, IntPtr.Zero); } catch { /* ya se liberó */ }   // oculta primero: si no, queda suelta en el escritorio de Windows
        }
        _child = IntPtr.Zero;
        DestroyWindow(hwnd.Handle);
    }

    public void Attach(IntPtr child)
    {
        if (_container == IntPtr.Zero || child == IntPtr.Zero) return;
        SetTopmost(child, false);
        var previous = _child;
        _child = child;

        var style = GetWindowLong(child, GWL_STYLE);
        _origStyle = style;
        _origExStyle = GetWindowLong(child, GWL_EXSTYLE) & ~WS_EX_TOPMOST;
        style &= ~(WS_POPUP | WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX);
        style |= WS_CHILD | WS_VISIBLE;
        SetWindowLong(child, GWL_STYLE, style);

        var ex = GetWindowLong(child, GWL_EXSTYLE);
        ex &= ~(WS_EX_APPWINDOW | WS_EX_TOPMOST);
        SetWindowLong(child, GWL_EXSTYLE, ex);

        SetParent(child, _container);
        FitChild();
        ShowWindow(child, SW_SHOW);
        _fitTimer.Start();
        // (v2.1) cambio de sesión: la imagen anterior se suelta una vez que la nueva ya se ve
        if (previous != IntPtr.Zero && previous != child && IsWindow(previous))
        {
            ShowWindow(previous, 0);
            SetParent(previous, IntPtr.Zero);
        }
    }

    public void Detach()
    {
        _fitTimer.Stop();
        if (HasChild && _container != IntPtr.Zero)
        {
            ShowWindow(_child, 0);   // oculta primero (si no, la ventana de scrcpy aparece suelta en el monitor principal hasta que se cierre)
            SetParent(_child, IntPtr.Zero);
        }
        _child = IntPtr.Zero;
    }

    /// <summary>
    /// Saca la ventana integrada y la convierte de nuevo en una ventana normal (flotante),
    /// con la proporción indicada (alto / ancho) y centrada sobre el área actual.
    /// </summary>
    public IntPtr Release(double heightOverWidth, bool topmost)
    {
        if (!HasChild) return IntPtr.Zero;
        _fitTimer.Stop();
        var child = _child;
        _child = IntPtr.Zero;

        GetWindowRect(_container, out var area);
        var areaW = Math.Max(200, area.Right - area.Left);
        var areaH = Math.Max(300, area.Bottom - area.Top);
        if (heightOverWidth <= 0) heightOverWidth = 2.2;
        var h = (int)(areaH * 0.95);
        var w = (int)(h / heightOverWidth);
        if (w > areaW) { w = areaW; h = (int)(w * heightOverWidth); }
        var x = area.Left + (areaW - w) / 2;
        var y = area.Top + (areaH - h) / 2;

        SetParent(child, IntPtr.Zero);
        var style = _origStyle != 0 ? _origStyle : (WS_CAPTION | WS_THICKFRAME | WS_SYSMENU | WS_MINIMIZEBOX | WS_MAXIMIZEBOX);
        style &= ~WS_CHILD;
        SetWindowLong(child, GWL_STYLE, style | WS_VISIBLE);
        SetWindowLong(child, GWL_EXSTYLE, _origExStyle);
        SetWindowPos(child, topmost ? HWND_TOPMOST : HWND_NOTOPMOST, x, y, w, h, SWP_FRAMECHANGED | SWP_SHOWWINDOW);
        SetForegroundWindow(child);
        return child;
    }

    /// <summary>Activa o desactiva "siempre visible" en una ventana de nivel superior.</summary>
    public static void SetTopmost(IntPtr hwnd, bool on)
    {
        if (hwnd == IntPtr.Zero) return;
        SetWindowPos(hwnd, on ? HWND_TOPMOST : HWND_NOTOPMOST, 0, 0, 0, 0, SWP_NOMOVE | SWP_NOSIZE | SWP_NOACTIVATE);
    }

    /// <summary>Le da el foco del teclado a la pantalla del teléfono.</summary>
    public void FocusChild()
    {
        if (HasChild) SetFocus(_child);
    }

    private void FitChild()
    {
        if (_container == IntPtr.Zero) return;
        var child = _child;
        if (child == IntPtr.Zero || !IsWindow(child)) return;
        if (!GetClientRect(_container, out var rc)) return;
        if (GetWindowRect(child, out var cr))
        {
            var p = new POINT { X = cr.Left, Y = cr.Top };
            ScreenToClient(_container, ref p);
            if (p.X == 0 && p.Y == 0 && cr.Right - cr.Left == rc.Right && cr.Bottom - cr.Top == rc.Bottom)
                return; // ya está ajustada
        }
        MoveWindow(child, 0, 0, rc.Right, rc.Bottom, true);
    }

    protected override IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_SIZE) FitChild();
        return base.WndProc(hwnd, msg, wParam, lParam, ref handled);
    }

    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        base.OnWindowPositionChanged(rcBoundingBox);
        FitChild();
    }

    // ---------- Win32 ----------
    private const int GWL_STYLE = -16, GWL_EXSTYLE = -20;
    private const int WS_CHILD = 0x40000000, WS_VISIBLE = 0x10000000, WS_CLIPCHILDREN = 0x02000000, SS_BLACKRECT = 0x4;
    private const int WS_POPUP = unchecked((int)0x80000000), WS_CAPTION = 0x00C00000, WS_THICKFRAME = 0x00040000;
    private const int WS_SYSMENU = 0x00080000, WS_MINIMIZEBOX = 0x00020000, WS_MAXIMIZEBOX = 0x00010000;
    private const int WS_EX_APPWINDOW = 0x00040000, WS_EX_TOPMOST = 0x00000008;
    private const int WM_SIZE = 0x0005, SW_SHOW = 5;
    private static readonly IntPtr HWND_TOPMOST = new(-1), HWND_NOTOPMOST = new(-2);
    private const uint SWP_NOSIZE = 0x0001, SWP_NOMOVE = 0x0002, SWP_NOACTIVATE = 0x0010;
    private const uint SWP_FRAMECHANGED = 0x0020, SWP_SHOWWINDOW = 0x0040;

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int w, int h, uint flags);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr CreateWindowEx(int exStyle, string className, string windowName, int style,
        int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr SetParent(IntPtr child, IntPtr parent);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr hWnd, int index);
    [DllImport("user32.dll")] private static extern int SetWindowLong(IntPtr hWnd, int index, int value);
    [DllImport("user32.dll")] private static extern bool MoveWindow(IntPtr hWnd, int x, int y, int w, int h, bool repaint);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr hWnd, ref POINT p);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int cmd);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern IntPtr SetFocus(IntPtr hWnd);
}
