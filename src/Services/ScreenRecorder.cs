using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace AndroidMirror.Services;

/// <summary>
/// Grabación rápida (botón ⏺ de los paneles): un scrcpy aparte, sin ventana, que solo graba a un MP4
/// mientras la transmisión sigue normal. Se detiene con Ctrl+C para que el archivo quede bien cerrado.
/// </summary>
public sealed class ScreenRecorder
{
    private static readonly object ConsoleLock = new();
    private Process? _process;
    private DateTime _started;

    public string? FilePath { get; private set; }
    public bool IsRecording => _process is { HasExited: false };
    public TimeSpan Elapsed => IsRecording ? DateTime.Now - _started : TimeSpan.Zero;
    public event Action<string?>? Ended;   // archivo (o null si falló) cuando el proceso termina solo

    public static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "AndroidMirror");

    /// <summary>Empieza a grabar la pantalla del teléfono (displayId 0) o una pantalla virtual (ventana de app).</summary>
    public void Start(string scrcpyExe, string adbExe, string serial, int displayId, string name, Action<string> log)
    {
        if (IsRecording) return;
        Directory.CreateDirectory(Folder);
        var safe = string.Concat(name.Split(Path.GetInvalidFileNameChars())).Trim();
        FilePath = Path.Combine(Folder, $"{(safe.Length > 0 ? safe : "Android")}_{DateTime.Now:yyyy-MM-dd_HH-mm-ss}.mp4");
        var psi = new ProcessStartInfo(scrcpyExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,   // consola propia (oculta): permite detenerlo con Ctrl+C
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(scrcpyExe)!,
        };
        psi.Environment["ADB"] = adbExe;
        foreach (var a in new[]
                 {
                     $"--serial={serial}", "--no-playback", "--no-window", "--no-control",
                     $"--record={FilePath}", "--record-format=mp4",
                     "--video-codec=h264", "--video-bit-rate=12M", "--max-fps=60", "--max-size=1920",
                     // sonido de las apps sin quitárselo al teléfono ni a la transmisión (Android 13+; si no, solo video)
                     "--audio-source=playback", "--audio-dup",
                 })
            psi.ArgumentList.Add(a);
        if (displayId > 0) psi.ArgumentList.Add($"--display-id={displayId}");
        _process = Process.Start(psi)!;
        ChildProcessJob.Add(_process);
        _started = DateTime.Now;
        _process.OutputDataReceived += (_, e) => { if (e.Data?.Contains("ERROR") == true) log("⏺ " + e.Data); };
        _process.ErrorDataReceived += (_, e) => { if (e.Data?.Contains("ERROR") == true) log("⏺ " + e.Data); };
        _process.BeginOutputReadLine();
        _process.BeginErrorReadLine();
        _process.EnableRaisingEvents = true;
        var p = _process;
        p.Exited += (_, _) => { if (ReferenceEquals(p, _process)) Ended?.Invoke(Result()); };
    }

    /// <summary>Termina la grabación y devuelve el archivo (null si no quedó nada).</summary>
    public async Task<string?> StopAsync()
    {
        var p = _process;
        if (p == null) return null;
        _process = null;
        if (!p.HasExited)
        {
            SendCtrlC(p);
            try { await p.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(8)); }
            catch (TimeoutException) { try { p.Kill(true); } catch { /* ya terminó */ } }
        }
        return Result();
    }

    private string? Result() =>
        FilePath != null && File.Exists(FilePath) && new FileInfo(FilePath).Length > 1024 ? FilePath : null;

    /// <summary>Ctrl+C a la consola (oculta) de scrcpy: así termina de escribir el MP4 correctamente.</summary>
    private static void SendCtrlC(Process p)
    {
        lock (ConsoleLock)
        {
            try
            {
                FreeConsole();
                if (!AttachConsole((uint)p.Id)) return;
                SetConsoleCtrlHandler(IntPtr.Zero, true);   // que el Ctrl+C no afecte a esta app
                GenerateConsoleCtrlEvent(0, 0);
                Thread.Sleep(300);
                FreeConsole();
            }
            finally
            {
                // se vuelve a habilitar un momento después (el evento llega de forma asíncrona)
                _ = Task.Delay(1500).ContinueWith(_ => { lock (ConsoleLock) SetConsoleCtrlHandler(IntPtr.Zero, false); });
            }
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool AttachConsole(uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool FreeConsole();
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetConsoleCtrlHandler(IntPtr handler, bool add);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GenerateConsoleCtrlEvent(uint ev, uint group);
}
