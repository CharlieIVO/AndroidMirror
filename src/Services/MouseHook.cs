using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AndroidMirror.Services;

/// <summary>
/// Gancho de ratón de bajo nivel (WH_MOUSE_LL). Mientras el ratón está "capturado" se consumen el movimiento
/// y los clics: el cursor no se mueve (queda fijo) y la diferencia con el punto fijo es el movimiento relativo.
/// </summary>
public sealed class MouseHook : IDisposable
{
    public enum Kind { Move, Button, Wheel }

    /// <summary>(tipo, x, y, VK del botón o delta de la rueda, presionado) → true para consumir el evento.</summary>
    public delegate bool Handler(Kind kind, int x, int y, int value, bool down);

    private readonly Handler _handler;
    private readonly LowLevelMouseProc _proc;
    private IntPtr _hook;

    public MouseHook(Handler handler)
    {
        _handler = handler;
        _proc = Callback;
        using var module = Process.GetCurrentProcess().MainModule!;
        _hook = SetWindowsHookEx(WH_MOUSE_LL, _proc, GetModuleHandle(module.ModuleName), 0);
    }

    private IntPtr Callback(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0)
        {
            var info = Marshal.PtrToStructure<MSLLHOOKSTRUCT>(lParam);
            if ((info.flags & LLMHF_INJECTED) == 0)
            {
                try
                {
                    var consumed = (int)wParam switch
                    {
                        WM_MOUSEMOVE => _handler(Kind.Move, info.pt.X, info.pt.Y, 0, false),
                        WM_LBUTTONDOWN => _handler(Kind.Button, info.pt.X, info.pt.Y, 0x01, true),
                        WM_LBUTTONUP => _handler(Kind.Button, info.pt.X, info.pt.Y, 0x01, false),
                        WM_RBUTTONDOWN => _handler(Kind.Button, info.pt.X, info.pt.Y, 0x02, true),
                        WM_RBUTTONUP => _handler(Kind.Button, info.pt.X, info.pt.Y, 0x02, false),
                        WM_MBUTTONDOWN => _handler(Kind.Button, info.pt.X, info.pt.Y, 0x04, true),
                        WM_MBUTTONUP => _handler(Kind.Button, info.pt.X, info.pt.Y, 0x04, false),
                        WM_XBUTTONDOWN => _handler(Kind.Button, info.pt.X, info.pt.Y, (info.mouseData >> 16) == 1 ? 0x05 : 0x06, true),
                        WM_XBUTTONUP => _handler(Kind.Button, info.pt.X, info.pt.Y, (info.mouseData >> 16) == 1 ? 0x05 : 0x06, false),
                        WM_MOUSEWHEEL => _handler(Kind.Wheel, info.pt.X, info.pt.Y, (short)(info.mouseData >> 16), false),
                        _ => false,
                    };
                    if (consumed) return (IntPtr)1;
                }
                catch
                {
                    // nunca bloquear el ratón por un error
                }
            }
        }
        return CallNextHookEx(_hook, nCode, wParam, lParam);
    }

    public static void SetCursor(int x, int y) => SetCursorPos(x, y);

    public void Dispose()
    {
        if (_hook != IntPtr.Zero)
        {
            UnhookWindowsHookEx(_hook);
            _hook = IntPtr.Zero;
        }
    }

    private const int WH_MOUSE_LL = 14;
    private const int WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_RBUTTONDOWN = 0x204,
        WM_RBUTTONUP = 0x205, WM_MBUTTONDOWN = 0x207, WM_MBUTTONUP = 0x208, WM_MOUSEWHEEL = 0x20A,
        WM_XBUTTONDOWN = 0x20B, WM_XBUTTONUP = 0x20C;
    private const uint LLMHF_INJECTED = 0x01;

    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSLLHOOKSTRUCT
    {
        public POINT pt;
        public int mouseData;
        public uint flags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    private delegate IntPtr LowLevelMouseProc(int nCode, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr SetWindowsHookEx(int idHook, LowLevelMouseProc lpfn, IntPtr hMod, uint dwThreadId);
    [DllImport("user32.dll")] private static extern bool UnhookWindowsHookEx(IntPtr hhk);
    [DllImport("user32.dll")] private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string? lpModuleName);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
}
