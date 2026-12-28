using System.Threading;
using System.Windows;

namespace AndroidMirror;

/// <summary>
/// Arranque: una sola instancia. Si ya hay una abierta (p. ej. en la bandeja), se le pide que se muestre.
/// Con el argumento --tray (inicio con Windows) la app arranca oculta en la bandeja.
/// </summary>
public partial class App : Application
{
    private const string MutexName = @"Local\AndroidMirror_SingleInstance";
    private const string ShowEventName = @"Local\AndroidMirror_Show";

    private Mutex? _mutex;

    /// <summary>Versión anterior si la app se abrió justo después de actualizarse (argumento --updated-from).</summary>
    public static string? UpdatedFrom { get; private set; }

    /// <summary>Actualización silenciosa: --apply-update RUTA.zip</summary>
    public static string? ApplyUpdateZip { get; private set; }
    private EventWaitHandle? _showEvent;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Modo de diagnóstico del gamepad (sin interfaz, no interfiere con la app abierta)
        var testIndex = Array.FindIndex(e.Args, a => a.Equals("--gamepad-selftest", StringComparison.OrdinalIgnoreCase));
        if (testIndex >= 0 && testIndex + 1 < e.Args.Length)
        {
            var serial = e.Args[testIndex + 1];
            var identity = testIndex + 2 < e.Args.Length ? e.Args[testIndex + 2] : "xbox";
            _ = Task.Run(async () =>
            {
                var code = await SelfTest.RunGamepadAsync(serial, identity);
                Dispatcher.Invoke(() => Shutdown(code));
            });
            return;
        }

        // Después de una actualización: esperar a que la versión anterior termine de cerrarse
        var waitIndex = Array.FindIndex(e.Args, a => a.Equals("--wait-pid", StringComparison.OrdinalIgnoreCase));
        if (waitIndex >= 0 && waitIndex + 1 < e.Args.Length && int.TryParse(e.Args[waitIndex + 1], out var pid))
        {
            try { System.Diagnostics.Process.GetProcessById(pid).WaitForExit(20_000); } catch { /* ya terminó */ }
        }
        var fromIndex = Array.FindIndex(e.Args, a => a.Equals("--updated-from", StringComparison.OrdinalIgnoreCase));
        if (fromIndex >= 0 && fromIndex + 1 < e.Args.Length) UpdatedFrom = e.Args[fromIndex + 1];
        var applyIndex = Array.FindIndex(e.Args, a => a.Equals("--apply-update", StringComparison.OrdinalIgnoreCase));
        if (applyIndex >= 0 && applyIndex + 1 < e.Args.Length) ApplyUpdateZip = e.Args[applyIndex + 1];

        // Opción de diagnóstico: permite una segunda copia (pruebas sin cerrar la app en uso)
        var single = !e.Args.Any(a => a.Equals("--no-single-instance", StringComparison.OrdinalIgnoreCase));

        _mutex = new Mutex(single, single ? MutexName : MutexName + "_test_" + Environment.ProcessId, out var isFirst);
        if (!isFirst)
        {
            // Ya está abierta: que la otra instancia se muestre y esta termina
            try { EventWaitHandle.OpenExisting(ShowEventName).Set(); } catch { /* ignorar */ }
            Shutdown();
            return;
        }

        var startInTray = e.Args.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));
        var window = new MainWindow(startInTray);
        MainWindow = window;
        if (!startInTray) window.Show();

        // Escucha la señal "muéstrate" de una segunda instancia
        if (!single) return;
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var thread = new Thread(() =>
        {
            while (_showEvent.WaitOne())
                Dispatcher.BeginInvoke(() => window.ShowFromTray());
        }) { IsBackground = true };
        thread.Start();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _mutex?.ReleaseMutex(); } catch { /* ignorar */ }
        _mutex?.Dispose();
        base.OnExit(e);
    }
}
