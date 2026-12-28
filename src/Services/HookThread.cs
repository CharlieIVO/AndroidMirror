using System.Runtime.InteropServices;

namespace AndroidMirror.Services;

/// <summary>
/// Hilo propio para un gancho de bajo nivel (teclado o ratón).
/// Windows llama al gancho en el hilo que lo instaló y espera su respuesta antes de mover el cursor o
/// entregar la tecla a CUALQUIER programa. Si ese hilo fuera el de la interfaz y estuviera ocupado un
/// momento, todo el ratón del PC iría a tirones. Con un hilo dedicado (solo atiende el gancho) la respuesta
/// es inmediata.
/// </summary>
public sealed class HookThread : IDisposable
{
    private readonly Thread _thread;
    private uint _threadId;
    private IDisposable? _hook;

    public HookThread(Func<IDisposable> createHook, string name)
    {
        using var ready = new ManualResetEventSlim();
        _thread = new Thread(() =>
        {
            _threadId = GetCurrentThreadId();
            // Fuerza la creación de la cola de mensajes del hilo antes de instalar el gancho
            PeekMessage(out _, IntPtr.Zero, 0, 0, 0);
            try { _hook = createHook(); }
            finally { ready.Set(); }
            while (GetMessage(out var msg, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref msg);
                DispatchMessage(ref msg);
            }
            _hook?.Dispose();
        })
        {
            IsBackground = true,
            Name = name,
            Priority = ThreadPriority.AboveNormal,
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait(3000);
    }

    public void Dispose()
    {
        if (_threadId != 0) PostThreadMessage(_threadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
        _thread.Join(1500);
    }

    private const uint WM_QUIT = 0x0012;

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public int ptX, ptY;
    }

    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool PeekMessage(out MSG msg, IntPtr hwnd, uint min, uint max, uint remove);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessage(ref MSG msg);
    [DllImport("user32.dll")] private static extern bool PostThreadMessage(uint threadId, uint msg, IntPtr w, IntPtr l);
}
