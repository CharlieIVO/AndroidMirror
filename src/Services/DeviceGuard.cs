using System.Diagnostics;

namespace AndroidMirror.Services;

/// <summary>
/// Garantiza que el teléfono vuelva a su estado original aunque se desconecte el cable de golpe.
///
/// Mientras el teléfono está conectado, se mantiene abierto en él un pequeño proceso "vigía"
/// (adb shell). Cuando la conexión se corta, Android termina esa sesión y el vigía ejecuta
/// /data/local/tmp/am_cleanup.sh, que contiene las acciones pendientes:
///   - pausar la música / video (KEYCODE_MEDIA_PAUSE)
///   - restaurar la resolución y DPI nativos
///   - restaurar el ajuste del teclado en pantalla
/// Al detener o cerrar normalmente, la PC ejecuta ese mismo archivo directamente.
/// </summary>
public sealed class DeviceGuard
{
    public const string CleanupFile = "/data/local/tmp/am_cleanup.sh";
    private const string ImeKey = "show_ime_with_hard_keyboard";

    private readonly AdbService _adb;
    private readonly Dictionary<string, Process> _watchers = [];
    private readonly Dictionary<string, State> _states = [];

    private sealed class State
    {
        public bool Streaming;
        public bool DisplayModified;
        public bool ImeChanged;
        public string? ImeOriginal;
        public readonly Dictionary<string, List<string>> Extra = [];   // (v1.5) p. ej. ajustes del modo escritorio
    }

    /// <summary>Acciones extra a ejecutar en la limpieza (null = quitar). Ej.: restaurar ajustes del modo escritorio.</summary>
    public Task SetExtraCleanupAsync(string serial, string key, IEnumerable<string>? lines)
    {
        var s = Get(serial);
        if (lines == null) s.Extra.Remove(key);
        else s.Extra[key] = lines.ToList();
        return WriteCleanupFileAsync(serial);
    }

    public DeviceGuard(AdbService adb) => _adb = adb;

    private State Get(string serial)
    {
        if (!_states.TryGetValue(serial, out var s)) _states[serial] = s = new State();
        return s;
    }

    public bool IsDisplayModified(string serial) => _states.TryGetValue(serial, out var s) && s.DisplayModified;

    // ------------------------------------------------------------------
    // Vigía
    // ------------------------------------------------------------------
    public void StartWatcher(string serial)
    {
        if (_watchers.TryGetValue(serial, out var existing) && !existing.HasExited) return;

        const string script =
            "trap '' PIPE; F=" + CleanupFile + "; " +
            "trap '[ -f $F ] && sh $F; rm -f $F; exit 0' HUP TERM INT; " +
            "while echo -n .; do sleep 2; done; " +
            "[ -f $F ] && sh $F; rm -f $F";

        var psi = new ProcessStartInfo(_adb.AdbPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.ArgumentList.Add("-s");
        psi.ArgumentList.Add(serial);
        psi.ArgumentList.Add("shell");
        psi.ArgumentList.Add(script);

        try
        {
            var p = Process.Start(psi)!;
            ChildProcessJob.Add(p);   // si la app muere, el vigía se cierra y el teléfono se restaura solo
            // Se descarta la salida (los puntos del latido) para que no se llene el búfer
            p.OutputDataReceived += (_, _) => { };
            p.ErrorDataReceived += (_, _) => { };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            _watchers[serial] = p;
        }
        catch
        {
            // Si no se puede iniciar, la limpieza normal (al detener/cerrar) sigue funcionando
        }
    }

    public void StopWatcher(string serial)
    {
        if (_watchers.Remove(serial, out var p))
        {
            try { if (!p.HasExited) p.Kill(true); } catch { /* ignorar */ }
            p.Dispose();
        }
    }

    /// <summary>El teléfono se desconectó: el vigía ya hizo la limpieza en el teléfono.</summary>
    public void Forget(string serial)
    {
        StopWatcher(serial);
        _states.Remove(serial);
    }

    // ------------------------------------------------------------------
    // Estado pendiente de restaurar
    // ------------------------------------------------------------------
    public Task SetStreamingAsync(string serial, bool on)
    {
        Get(serial).Streaming = on;
        return WriteCleanupFileAsync(serial);
    }

    public Task SetDisplayModifiedAsync(string serial, bool on)
    {
        Get(serial).DisplayModified = on;
        return WriteCleanupFileAsync(serial);
    }

    /// <summary>Recuerda el valor original del ajuste del teclado (solo la primera vez).</summary>
    public async Task RememberImeAsync(string serial)
    {
        var s = Get(serial);
        if (s.ImeChanged) return;
        s.ImeOriginal = await _adb.GetSecureSettingAsync(serial, ImeKey);
        s.ImeChanged = true;
        await WriteCleanupFileAsync(serial);
    }

    private async Task WriteCleanupFileAsync(string serial)
    {
        var s = Get(serial);
        var lines = new List<string>();
        if (s.Streaming) lines.Add("input keyevent 127");
        if (s.DisplayModified)
        {
            lines.Add("wm size reset");
            lines.Add("wm density reset");
        }
        if (s.ImeChanged)
            lines.Add(s.ImeOriginal == null
                ? $"settings delete secure {ImeKey}"
                : $"settings put secure {ImeKey} {s.ImeOriginal}");
        foreach (var extra in s.Extra.Values) lines.AddRange(extra);

        if (lines.Count == 0)
        {
            await _adb.ShellAsync(serial, $"rm -f {CleanupFile}");
            return;
        }
        var quoted = string.Join(" ", lines.Select(l => $"'{l}'"));
        await _adb.ShellAsync(serial, $"printf '%s\\n' {quoted} > {CleanupFile}");
    }

    /// <summary>
    /// Ejecuta ahora la limpieza en el teléfono (pausar multimedia, resolución nativa, teclado)
    /// y borra las acciones pendientes.
    /// </summary>
    public async Task RunCleanupAsync(string serial)
    {
        _states.Remove(serial);
        await _adb.ShellAsync(serial, $"[ -f {CleanupFile} ] && sh {CleanupFile}; rm -f {CleanupFile}", 15_000);
    }

    /// <summary>Al salir de la app: limpieza en todos los teléfonos y cierre de los vigías.</summary>
    public async Task ShutdownAsync()
    {
        foreach (var serial in _watchers.Keys.Concat(_states.Keys).Distinct().ToList())
        {
            try { await RunCleanupAsync(serial); } catch { /* teléfono ya desconectado */ }
            StopWatcher(serial);
        }
    }
}
