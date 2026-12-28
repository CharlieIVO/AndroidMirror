using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace AndroidMirror.Services;

public sealed record AndroidDevice(string Serial, string State, string Model)
{
    public bool IsWifi => Serial.Contains(':');
    public bool IsReady => State == "device";

    public string Display =>
        $"{(IsWifi ? "📶" : "🔌")} {Model}  ({Serial})" + (IsReady ? "" : $"  [{State}]");

    public override string ToString() => Display;
}

/// <summary>Resolución y densidad de la pantalla del teléfono (físicas y modificadas).</summary>
public sealed record DisplayInfo(int PhysicalWidth, int PhysicalHeight, int PhysicalDensity,
    int? OverrideWidth, int? OverrideHeight, int? OverrideDensity)
{
    public int CurrentWidth => OverrideWidth ?? PhysicalWidth;
    public int CurrentHeight => OverrideHeight ?? PhysicalHeight;
    public int CurrentDensity => OverrideDensity ?? PhysicalDensity;
    public int PhysicalShort => Math.Min(PhysicalWidth, PhysicalHeight);
    public int PhysicalLong => Math.Max(PhysicalWidth, PhysicalHeight);
    public bool IsModified => OverrideWidth.HasValue || OverrideDensity.HasValue;
}

public sealed record AdbResult(int ExitCode, string Output)
{
    public bool Ok => ExitCode == 0;
}

/// <summary>Wrapper sencillo sobre adb.exe.</summary>
public sealed class AdbService
{
    public string AdbPath { get; }

    public AdbService(string adbPath) => AdbPath = adbPath;

    private ProcessStartInfo CreatePsi(IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(AdbPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    /// <summary>Ejecuta adb con los argumentos dados (cada uno se pasa tal cual, sin problemas de comillas).</summary>
    public async Task<AdbResult> RunAsync(int timeoutMs, params string[] args)
    {
        // (v1.8.1) Lanzar adb.exe tarda ~350 ms en esta PC (antivirus): se hace en segundo plano.
        // Antes se lanzaba en el hilo de la interfaz y la congelaba ~1/3 de segundo en cada consulta.
        using var p = await StartAsync(CreatePsi(args));
        var outTask = p.StandardOutput.ReadToEndAsync();
        var errTask = p.StandardError.ReadToEndAsync();
        using var cts = new CancellationTokenSource(timeoutMs);
        try
        {
            await p.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(true); } catch { /* ignorar */ }
            return new AdbResult(-1, $"Tiempo de espera agotado: adb {string.Join(' ', args)}");
        }
        var output = (await outTask + await errTask).Trim();
        return new AdbResult(p.ExitCode, output);
    }

    public Task<AdbResult> RunAsync(params string[] args) => RunAsync(30_000, args);

    /// <summary>Inicia un proceso fuera del hilo que llama (nunca bloquea la interfaz).</summary>
    private static Task<Process> StartAsync(ProcessStartInfo psi) =>
        Task.Run(() => Process.Start(psi) ?? throw new InvalidOperationException("No se pudo iniciar adb."));

    /// <summary>adb -s SERIAL shell "comando" (el comando lo interpreta el shell del teléfono).</summary>
    public Task<AdbResult> ShellAsync(string serial, string command, int timeoutMs = 30_000) =>
        RunAsync(timeoutMs, "-s", serial, "shell", command);

    /// <summary>Lee la salida binaria de adb exec-out (p. ej. screencap -p).</summary>
    public async Task<byte[]> ExecOutBytesAsync(string serial, string command, int timeoutMs = 20_000)
    {
        using var p = await StartAsync(CreatePsi(["-s", serial, "exec-out", command]));
        using var ms = new MemoryStream();
        using var cts = new CancellationTokenSource(timeoutMs);
        var errTask = p.StandardError.ReadToEndAsync();
        await p.StandardOutput.BaseStream.CopyToAsync(ms, cts.Token);
        await p.WaitForExitAsync(cts.Token);
        if (p.ExitCode != 0) throw new InvalidOperationException(await errTask);
        return ms.ToArray();
    }

    public async Task<List<AndroidDevice>> GetDevicesAsync()
    {
        var r = await RunAsync(15_000, "devices", "-l");
        var list = new List<AndroidDevice>();
        foreach (var raw in r.Output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("List of devices") || line.StartsWith('*')) continue;
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            var model = parts.FirstOrDefault(x => x.StartsWith("model:"))?["model:".Length..].Replace('_', ' ')
                        ?? "Dispositivo";
            list.Add(new AndroidDevice(parts[0], parts[1], model));
        }
        return list;
    }

    /// <summary>Obtiene la IP Wi-Fi (wlan0) del teléfono, o null.</summary>
    public async Task<string?> GetWifiIpAsync(string serial)
    {
        var r = await ShellAsync(serial, "ip -f inet addr show wlan0");
        var m = Regex.Match(r.Output, @"inet\s+(\d{1,3}(?:\.\d{1,3}){3})");
        if (m.Success) return m.Groups[1].Value;

        // Alternativa: ruta por defecto
        r = await ShellAsync(serial, "ip route");
        m = Regex.Match(r.Output, @"wlan\d+.*?src\s+(\d{1,3}(?:\.\d{1,3}){3})");
        return m.Success ? m.Groups[1].Value : null;
    }

    // ------------------------------------------------------------------
    // Pantalla del teléfono (wm size / wm density)
    // ------------------------------------------------------------------
    public async Task<DisplayInfo?> GetDisplayInfoAsync(string serial)
    {
        var size = (await ShellAsync(serial, "wm size")).Output;
        var dens = (await ShellAsync(serial, "wm density")).Output;

        var phys = Regex.Match(size, @"Physical size:\s*(\d+)x(\d+)");
        var over = Regex.Match(size, @"Override size:\s*(\d+)x(\d+)");
        var pd = Regex.Match(dens, @"Physical density:\s*(\d+)");
        var od = Regex.Match(dens, @"Override density:\s*(\d+)");
        if (!phys.Success || !pd.Success) return null;

        return new DisplayInfo(
            int.Parse(phys.Groups[1].Value), int.Parse(phys.Groups[2].Value), int.Parse(pd.Groups[1].Value),
            over.Success ? int.Parse(over.Groups[1].Value) : null,
            over.Success ? int.Parse(over.Groups[2].Value) : null,
            od.Success ? int.Parse(od.Groups[1].Value) : null);
    }

    public Task<AdbResult> SetDisplayAsync(string serial, int width, int height, int? density) =>
        ShellAsync(serial, density is > 0
            ? $"wm size {width}x{height} && wm density {density}"
            : $"wm size {width}x{height}");

    public Task<AdbResult> ResetDisplayAsync(string serial) =>
        ShellAsync(serial, "wm size reset; wm density reset");

    /// <summary>Restaura la pantalla al estado indicado (override previo o valores físicos).</summary>
    public async Task RestoreDisplayAsync(string serial, DisplayInfo previous)
    {
        if (previous.OverrideWidth is int w && previous.OverrideHeight is int h)
            await ShellAsync(serial, $"wm size {w}x{h}");
        else
            await ShellAsync(serial, "wm size reset");

        if (previous.OverrideDensity is int d)
            await ShellAsync(serial, $"wm density {d}");
        else
            await ShellAsync(serial, "wm density reset");
    }

    // ------------------------------------------------------------------
    // Ajustes del sistema
    // ------------------------------------------------------------------
    public async Task<string?> GetSecureSettingAsync(string serial, string key)
    {
        var r = await ShellAsync(serial, $"settings get secure {key}");
        var v = r.Output.Trim();
        return !r.Ok || v.Length == 0 || v == "null" ? null : v;
    }

    public Task<AdbResult> SetSecureSettingAsync(string serial, string key, string? value) =>
        value == null
            ? ShellAsync(serial, $"settings delete secure {key}")
            : ShellAsync(serial, $"settings put secure {key} {value}");

    public Task<AdbResult> KeyEventAsync(string serial, int keyCode) =>
        ShellAsync(serial, $"input keyevent {keyCode}");

    /// <summary>Tecla en una pantalla concreta (modo escritorio: pantalla virtual). displayId 0 = teléfono.</summary>
    public Task<AdbResult> KeyEventAsync(string serial, int keyCode, int displayId) =>
        displayId == 0 ? KeyEventAsync(serial, keyCode) : ShellAsync(serial, $"input -d {displayId} keyevent {keyCode}");

    /// <summary>Tamaño actual de la pantalla en su orientación actual (para el mapeo táctil).</summary>
    public async Task<(int Width, int Height)?> GetCurrentSizeAsync(string serial)
    {
        // (v1.8.1) Solo la pantalla del teléfono (display 0): scrcpy 5 crea una pantalla espejo (p. ej. 576x1280)
        // que aparece primero en la lista; tomarla hacía que los toques llegaran con el tamaño equivocado.
        var r = await ShellAsync(serial,
            "dumpsys window displays | grep -A3 -E 'mDisplayId=0( |$)' | grep -m1 -o 'cur=[0-9]*x[0-9]*'", 10_000);
        var m = System.Text.RegularExpressions.Regex.Match(r.Output, @"cur=(\d+)x(\d+)");
        return m.Success ? (int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value)) : null;
    }

    /// <summary>Paquete de la app en primer plano (o null).</summary>
    public async Task<string?> GetForegroundPackageAsync(string serial)
    {
        var r = await ShellAsync(serial, "dumpsys activity activities | grep -m1 -E 'topResumedActivity|mResumedActivity'", 10_000);
        var m = System.Text.RegularExpressions.Regex.Match(r.Output, @"\s([a-zA-Z0-9_.]+)/");
        return m.Success ? m.Groups[1].Value : null;
    }

    public async Task<string> GetPropAsync(string serial, string prop) =>
        (await ShellAsync(serial, $"getprop {prop}", 10_000)).Output.Trim();

    /// <summary>Estado del teléfono para los paneles: batería, volumen multimedia, música y bloqueo (una sola llamada).</summary>
    public async Task<PhoneStatus?> GetStatusAsync(string serial)
    {
        const string cmd =
            "dumpsys battery | grep -E '^  (level|status|temperature):'; echo '#VOL'; " +
            "cmd media_session volume --stream 3 --get 2>/dev/null | tail -n 1; echo '#MEDIA'; " +
            "dumpsys media_session | grep -E 'state=PlaybackState|description=' | head -n 12; echo '#LOCK'; " +
            "dumpsys window | grep -m1 -o 'isKeyguardShowing=[a-z]*'; dumpsys power | grep -m1 -o 'mWakefulness=[A-Za-z]*'";
        var r = await ShellAsync(serial, cmd, 10_000);
        if (!r.Ok && string.IsNullOrWhiteSpace(r.Output)) return null;
        return PhoneStatus.Parse(r.Output);
    }

    /// <summary>Envía texto con "input text" (solo caracteres ASCII).</summary>
    public Task<AdbResult> InputTextAsync(string serial, string text)
    {
        // input text usa %s para los espacios; se protege todo con comillas simples para el shell del teléfono
        var escaped = text.Replace("%", "\\%").Replace(" ", "%s").Replace("'", "'\\''");
        return ShellAsync(serial, $"input text '{escaped}'");
    }

    /// <summary>Volumen multimedia (STREAM_MUSIC).</summary>
    /// <remarks>
    /// "cmd audio set-volume" llama directo a AudioManager.setStreamVolume (funciona en HyperOS/Xiaomi, donde
    /// "cmd media_session volume --set" dice que cambia el volumen pero lo ignora). Si el teléfono no tiene ese
    /// comando (Android antiguo), se usa media_session.
    /// </remarks>
    public Task<AdbResult> SetMediaVolumeAsync(string serial, int value) =>
        ShellAsync(serial,
            $"cmd audio set-volume 3 {value} 2>&1 | grep -q setStreamVolume || cmd media_session volume --stream 3 --set {value}",
            10_000);
}

/// <summary>Estado del teléfono mostrado en los paneles de la ventana de transmisión.</summary>
public sealed record PhoneStatus(int Battery, bool Charging, double TemperatureC, int Volume, int VolumeMax,
    string? MediaTitle, bool MediaPlaying, bool Locked, bool Awake)
{
    public static PhoneStatus Parse(string text)
    {
        static int Int(string s, string pattern, int def = -1)
        {
            var m = System.Text.RegularExpressions.Regex.Match(s, pattern);
            return m.Success && int.TryParse(m.Groups[1].Value, out var v) ? v : def;
        }
        var level = Int(text, @"level:\s*(\d+)");
        var status = Int(text, @"status:\s*(\d+)");
        var temp = Int(text, @"temperature:\s*(\d+)", 0) / 10.0;
        var vol = Int(text, @"volume is (\d+)");
        var volMax = Int(text, @"range \[\d+\.\.(\d+)\]", 15);

        // Sesión de música: la que está reproduciendo; si no hay, la primera en pausa con título
        string? title = null;
        var playing = false;
        var media = text.Split('\n');
        for (var i = 0; i < media.Length; i++)
        {
            if (!media[i].Contains("state=PlaybackState")) continue;
            var state = Int(media[i], @"state=[A-Z_]+\((\d+)\)", 0);
            var desc = media.Skip(i + 1).Take(2).FirstOrDefault(l => l.Contains("description="));
            var t = desc == null ? null : desc[(desc.IndexOf("description=", StringComparison.Ordinal) + 12)..].Trim();
            if (string.IsNullOrWhiteSpace(t) || t == "null") continue;
            if (state == 3) { title = t; playing = true; break; }
            if (state == 2 && title == null) title = t;
        }

        var locked = text.Contains("isKeyguardShowing=true");
        var awake = !text.Contains("mWakefulness=Asleep") && !text.Contains("mWakefulness=Dozing");
        return new PhoneStatus(level, status == 2 || status == 5, temp, vol, volMax, title, playing, locked, awake);
    }
}

/// <summary>Una app instalada en el teléfono (para el lanzador).</summary>
public sealed record PhoneApp(string Name, string Package, bool System)
{
    public string Initial => string.IsNullOrEmpty(Name) ? "?" : Name[..1].ToUpperInvariant();
}

public static class PhoneAppList
{
    /// <summary>Interpreta la salida de "scrcpy --list-apps": " * Nombre   paquete" (* = sistema, - = usuario).</summary>
    public static List<PhoneApp> Parse(string output)
    {
        var list = new List<PhoneApp>();
        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            var m = System.Text.RegularExpressions.Regex.Match(line, @"^\s*([*-])\s+(.+?)\s+([a-zA-Z][\w]*(?:\.[\w]+)+)\s*$");
            if (m.Success) list.Add(new PhoneApp(m.Groups[2].Value.Trim(), m.Groups[3].Value, m.Groups[1].Value == "*"));
        }
        return list.OrderBy(a => a.System).ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }
}

/// <summary>Códigos de tecla de Android (KeyEvent).</summary>
public static class AndroidKeys
{
    public const int Home = 3;
    public const int Back = 4;
    public const int VolumeUp = 24;
    public const int VolumeDown = 25;
    public const int Power = 26;
    public const int Camera = 27;
    public const int Enter = 66;
    public const int Menu = 82;
    public const int MediaPlayPause = 85;
    public const int VolumeMute = 164;
    public const int AppSwitch = 187;
    public const int Sleep = 223;
    public const int Wakeup = 224;
}
