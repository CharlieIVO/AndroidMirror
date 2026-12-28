using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace AndroidMirror.Services;

public sealed class ScrcpyOptions
{
    public required string Serial { get; init; }
    public string WindowTitle { get; init; } = "Android";
    public int MaxSize { get; init; }            // 0 = resolución nativa
    public int BitRateMbps { get; init; } = 8;
    public int MaxFps { get; init; } = 60;
    public bool Audio { get; init; } = true;
    public string AudioSource { get; init; } = "output";   // output | playback
    public bool AudioDup { get; init; }                     // seguir sonando en el teléfono (solo playback)
    public int AudioBufferMs { get; init; } = 50;
    public string VideoCodec { get; init; } = "h264";      // h264 | h265
    public int VideoBufferMs { get; init; }
    public string KeyboardMode { get; init; } = "uhid";  // uhid | sdk | aoa
    public bool StayAwake { get; init; } = true;
    public bool TurnScreenOff { get; init; }
    public bool AlwaysOnTop { get; init; }
    public bool Borderless { get; init; }
    public bool StartOffscreen { get; init; }
    public string? RecordFile { get; init; }

    /// <summary>(v1.5) Modo escritorio: crea una pantalla virtual "ANCHOxALTO/DPI" (Samsung DeX / escritorio de Android).</summary>
    public string? NewDisplay { get; init; }

    /// <summary>(v1.7) App que se abre en la pantalla virtual (ventana de app independiente).</summary>
    public string? StartApp { get; init; }

    /// <summary>(v1.7) Al cerrar, la app regresa a la pantalla del teléfono en vez de cerrarse.</summary>
    public bool KeepAppsOnClose { get; init; }

    /// <summary>(v1.9.2) Pantalla virtual sin "decoraciones del sistema" (lanzador/barras): para teléfonos como Samsung que fallan con ellas.</summary>
    public bool NoVdSystemDecorations { get; init; }

    /// <summary>(v1.8) Transmitir la cámara del teléfono: "back" (trasera) o "front" (frontal). null = la pantalla.</summary>
    public string? CameraFacing { get; init; }

    /// <summary>(v1.8) Girar la imagen: 0, 90, 180 o 270 grados.</summary>
    public int Orientation { get; init; }
}

/// <summary>Un proceso de scrcpy en ejecución.</summary>
public sealed class ScrcpySession : IDisposable
{
    private readonly Process _process;

    public event Action<string>? OutputReceived;
    public event Action<int>? Exited;

    public IntPtr WindowHandle { get; private set; }

    /// <summary>(v1.5) Id de la pantalla virtual creada en modo escritorio (0 = pantalla normal).</summary>
    public int VirtualDisplayId { get; private set; }

    private void ParseLine(string line)
    {
        // "[server] INFO: New display: 1920x1080/240 (id=12)"
        var m = System.Text.RegularExpressions.Regex.Match(line, @"New display: .*\(id=(\d+)\)");
        if (m.Success) VirtualDisplayId = int.Parse(m.Groups[1].Value);
        // (v1.8.1) "INFO: Texture: 576x1280": tamaño del video (cambia al girar el teléfono). Sin preguntarle al teléfono.
        var t = System.Text.RegularExpressions.Regex.Match(line, @"Texture: (\d+)x(\d+)");
        if (t.Success) VideoSize = (int.Parse(t.Groups[1].Value), int.Parse(t.Groups[2].Value));
    }

    /// <summary>Tamaño actual del video (0×0 hasta que llega el primer cuadro).</summary>
    public (int W, int H) VideoSize { get; private set; }
    public bool IsRunning => !_process.HasExited;

    private ScrcpySession(Process p) => _process = p;

    public static ScrcpySession Start(string scrcpyExe, string adbExe, ScrcpyOptions o)
    {
        var psi = new ProcessStartInfo(scrcpyExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Path.GetDirectoryName(scrcpyExe)!,
        };
        psi.Environment["ADB"] = adbExe;

        var a = psi.ArgumentList;
        a.Add($"--serial={o.Serial}");
        a.Add($"--window-title={o.WindowTitle}");
        a.Add($"--video-bit-rate={o.BitRateMbps}M");
        a.Add($"--max-fps={o.MaxFps}");
        if (o.MaxSize > 0) a.Add($"--max-size={o.MaxSize}");
        if (o.CameraFacing != null)
        {
            // (v1.8) Cámara del teléfono: sin control (no hay teclado ni toques)
            a.Add("--video-source=camera");
            a.Add($"--camera-facing={o.CameraFacing}");
            a.Add("--no-control");
            if (o.Orientation != 0) a.Add($"--orientation={o.Orientation}");
        }
        else a.Add($"--keyboard={o.KeyboardMode}");
        a.Add($"--video-codec={o.VideoCodec}");
        if (o.VideoBufferMs > 0) a.Add($"--video-buffer={o.VideoBufferMs}");
        if (!o.Audio)
        {
            a.Add("--no-audio");
        }
        else
        {
            a.Add($"--audio-source={o.AudioSource}");
            if (o.AudioDup && o.AudioSource == "playback") a.Add("--audio-dup");
            a.Add($"--audio-buffer={o.AudioBufferMs}");
        }
        if (o.StayAwake) a.Add("--stay-awake");
        if (o.TurnScreenOff) a.Add("--turn-screen-off");
        if (o.AlwaysOnTop) a.Add("--always-on-top");
        if (o.Borderless) a.Add("--window-borderless");
        if (o.StartOffscreen)
        {
            a.Add("--window-x=-32000");
            a.Add("--window-y=-32000");
        }
        if (!string.IsNullOrEmpty(o.RecordFile)) a.Add($"--record={o.RecordFile}");
        if (!string.IsNullOrEmpty(o.NewDisplay))
        {
            a.Add($"--new-display={o.NewDisplay}");
            a.Add("--mouse-bind=++++:++++");       // clic derecho/central reales (menús contextuales del escritorio)
            a.Add("--display-ime-policy=local");   // el teclado en pantalla aparece en el escritorio, no en el teléfono
        }
        if (!string.IsNullOrEmpty(o.StartApp)) a.Add($"--start-app={o.StartApp}");
        if (o.KeepAppsOnClose) a.Add("--no-vd-destroy-content");
        if (o.NoVdSystemDecorations && !string.IsNullOrEmpty(o.NewDisplay)) a.Add("--no-vd-system-decorations");

        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        var session = new ScrcpySession(p);
        p.OutputDataReceived += (_, e) => { if (e.Data != null) { session.ParseLine(e.Data); session.OutputReceived?.Invoke(e.Data); } };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) { session.ParseLine(e.Data); session.OutputReceived?.Invoke(e.Data); } };
        p.Exited += (_, _) => session.Exited?.Invoke(SafeExitCode(p));
        p.Start();
        ChildProcessJob.Add(p);   // scrcpy (y sus adb) se cierran si la app se cierra de golpe
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        return session;
    }

    private static int SafeExitCode(Process p)
    {
        try { return p.ExitCode; } catch { return -1; }
    }

    /// <summary>Espera a que aparezca la ventana de scrcpy (se busca por PID).</summary>
    public async Task<IntPtr> WaitForWindowAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        var pid = (uint)_process.Id;
        while (sw.Elapsed < timeout && !ct.IsCancellationRequested)
        {
            if (_process.HasExited) return IntPtr.Zero;
            var h = FindMainWindow(pid);
            if (h != IntPtr.Zero)
            {
                WindowHandle = h;
                return h;
            }
            await Task.Delay(150, ct);
        }
        return IntPtr.Zero;
    }

    private static IntPtr FindMainWindow(uint pid)
    {
        IntPtr found = IntPtr.Zero;
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out var wpid);
            if (wpid == pid && IsWindowVisible(h) && GetWindowTextLength(h) > 0)
            {
                found = h;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    public void Stop()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(true);
                _process.WaitForExit(3000);
            }
        }
        catch { /* ignorar */ }
    }

    public void Dispose()
    {
        Stop();
        _process.Dispose();
    }

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hWnd);
}
