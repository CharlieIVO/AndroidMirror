using System.Text.RegularExpressions;

namespace AndroidMirror.Services;

/// <summary>Una notificación del teléfono (solo lo necesario para mostrarla en Windows).</summary>
public sealed record PhoneNotification(string Key, string Package, long When, string Title, string Text);

/// <summary>
/// Lee las notificaciones activas del teléfono con "dumpsys notification" (filtrado en el teléfono para
/// traer solo unas líneas) y detecta las nuevas. No muestra: persistentes (música, descargas…), resúmenes de
/// grupo, silenciosas ni las del sistema.
/// </summary>
public sealed partial class PhoneNotifications
{
    private readonly AdbService _adb;
    private readonly Dictionary<string, long> _seen = [];
    private bool _primed;

    private static readonly HashSet<string> IgnoredPackages =
    [
        "android", "com.android.systemui", "com.miui.securitycenter", "com.android.providers.downloads",
        "com.google.android.gms", "com.android.vending", "com.miui.powerkeeper", "com.lbe.security.miui",
    ];

    public PhoneNotifications(AdbService adb) => _adb = adb;

    /// <summary>
    /// (v1.8.1) Escucha el registro de eventos de Android ("notification_enqueue"): casi sin costo. Devuelve true
    /// por cada notificación que vale la pena revisar (no persistentes, no de grupo, no del sistema).
    /// Solo entonces se lee el detalle (PollAsync), que sí es costoso para el teléfono.
    /// </summary>
    public static System.Diagnostics.Process StartEventWatcher(string adbExe, string serial, Action onCandidate)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(adbExe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        // -T 1: solo lo nuevo a partir de ahora · solo la etiqueta notification_enqueue
        foreach (var a in new[] { "-s", serial, "logcat", "-b", "events", "-T", "1", "-v", "brief", "notification_enqueue:I", "*:S" })
            psi.ArgumentList.Add(a);
        var p = System.Diagnostics.Process.Start(psi)!;
        ChildProcessJob.Add(p);
        p.OutputDataReceived += (_, e) =>
        {
            var line = e.Data;
            if (line == null || !line.Contains("notification_enqueue")) return;
            // [uid,pid,paquete,id,tag,user,Notification(... flags=...)]
            var m = EventRx().Match(line);
            if (!m.Success) return;
            var pkg = m.Groups[1].Value;
            var flags = m.Groups[2].Value;
            if (IgnoredPackages.Contains(pkg) || flags.Contains("ONGOING_EVENT") || flags.Contains("FOREGROUND_SERVICE") ||
                flags.Contains("GROUP_SUMMARY") || flags.Contains("LOCAL_ONLY")) return;
            onCandidate();
        };
        p.ErrorDataReceived += (_, _) => { };
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        return p;
    }

    // "I/notification_enqueue( 2513): [2000,32154,com.android.shell,2020,tag,0,Notification(... flags=0 ...)]"
    [GeneratedRegex(@"notification_enqueue.*?\[\d+,\d+,([^,\]]+),.*?flags=([A-Z_|0-9x]*)")]
    private static partial Regex EventRx();

    /// <summary>Empezar de cero (otro teléfono): lo que ya estaba no se vuelve a mostrar.</summary>
    public void Reset()
    {
        _seen.Clear();
        _primed = false;
    }

    /// <summary>Notificaciones nuevas desde la última consulta (la primera consulta solo memoriza las existentes).</summary>
    public async Task<List<PhoneNotification>> PollAsync(string serial)
    {
        var r = await _adb.ShellAsync(serial,
            "dumpsys notification --noredact | grep -E '^    NotificationRecord\\(|^            when=|^                android\\.(title|text|bigText)='",
            15_000);
        var list = Parse(r.Output);
        var fresh = new List<PhoneNotification>();
        foreach (var n in list)
        {
            var isNew = !_seen.TryGetValue(n.Key, out var when) || n.When > when;
            _seen[n.Key] = Math.Max(n.When, when);
            if (_primed && isNew) fresh.Add(n);
        }
        _primed = true;
        return fresh;
    }

    [GeneratedRegex(@"pkg=(\S+) .*?importance=(\d+) key=(\S+).*?flags=([A-Z_|]*)")]
    private static partial Regex HeaderRx();

    [GeneratedRegex(@"android\.(title|text|bigText)=\w+ \((.*)\)\s*$")]
    private static partial Regex ExtraRx();

    private static List<PhoneNotification> Parse(string output)
    {
        var result = new List<PhoneNotification>();
        var byKey = new HashSet<string>();
        string? pkg = null, key = null, title = null, text = null;
        long when = 0;
        var skip = true;

        void Flush()
        {
            if (!skip && key != null && pkg != null && (title?.Length > 0 || text?.Length > 0) && byKey.Add(key))
                result.Add(new PhoneNotification(key, pkg, when, title ?? "", text ?? ""));
        }

        foreach (var raw in output.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (line.StartsWith("    NotificationRecord("))
            {
                Flush();
                pkg = key = title = text = null;
                when = 0;
                var m = HeaderRx().Match(line);
                skip = !m.Success;
                if (!m.Success) continue;
                pkg = m.Groups[1].Value;
                key = m.Groups[3].Value;
                var importance = int.Parse(m.Groups[2].Value);
                var flags = m.Groups[4].Value;
                skip = importance < 3 || IgnoredPackages.Contains(pkg) ||
                       flags.Contains("ONGOING_EVENT") || flags.Contains("FOREGROUND_SERVICE") || flags.Contains("GROUP_SUMMARY");
                continue;
            }
            if (skip || key == null) continue;
            var t = line.TrimStart();
            if (t.StartsWith("when="))
            {
                var v = t[5..].Split('/')[0];
                long.TryParse(v, out when);
                continue;
            }
            var x = ExtraRx().Match(line);
            if (!x.Success) continue;
            var value = x.Groups[2].Value.Trim();
            if (value == "null") continue;
            switch (x.Groups[1].Value)
            {
                case "title": title ??= value; break;
                case "bigText": text = value; break;   // el texto completo gana al resumido
                case "text": text ??= value; break;
            }
        }
        Flush();
        return result;
    }
}
