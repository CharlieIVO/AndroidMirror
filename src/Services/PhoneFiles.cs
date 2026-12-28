using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace AndroidMirror.Services;

/// <summary>Archivo o carpeta del teléfono.</summary>
public sealed class PhoneFile
{
    public required string Name { get; init; }
    public required string FullPath { get; init; }
    public bool IsDir { get; init; }
    public long Size { get; init; }
    public DateTime Modified { get; init; }

    public string Extension => IsDir ? "" : Path.GetExtension(Name).TrimStart('.').ToLowerInvariant();

    /// <summary>folder | image | video | audio | doc | apk | archive | other</summary>
    public string Kind => IsDir ? "folder" : Extension switch
    {
        "jpg" or "jpeg" or "png" or "webp" or "gif" or "bmp" or "heic" or "heif" or "dng" => "image",
        "mp4" or "mkv" or "mov" or "3gp" or "webm" or "avi" => "video",
        "mp3" or "m4a" or "aac" or "ogg" or "opus" or "wav" or "flac" or "amr" => "audio",
        "pdf" or "doc" or "docx" or "xls" or "xlsx" or "ppt" or "pptx" or "txt" or "csv" or "rtf" => "doc",
        "apk" or "apks" or "xapk" => "apk",
        "zip" or "rar" or "7z" or "tar" or "gz" => "archive",
        _ => "other",
    };

    /// <summary>Se puede generar miniatura en la PC (formatos que Windows decodifica sin extras).</summary>
    public bool CanThumbnail => Kind == "image" && Extension is not ("heic" or "heif" or "dng") && Size is > 0 and < 40_000_000;

    public string Icon => Kind switch
    {
        "folder" => "\uE8B7",
        "image" => "\uEB9F",
        "video" => "\uE714",
        "audio" => "\uE8D6",
        "doc" => "\uE8A5",
        "apk" => "\uE7B8",
        "archive" => "\uF012",
        _ => "\uE7C3",
    };

    public string SizeText => IsDir ? "" : PhoneFiles.FormatSize(Size);
    public string DateText => Modified.ToString("g", CultureInfo.CurrentCulture);
}

/// <summary>Operaciones de archivos del teléfono por ADB (listar, copiar a la PC, enviar, renombrar, borrar).</summary>
public sealed class PhoneFiles
{
    private readonly AdbService _adb;
    public PhoneFiles(AdbService adb) => _adb = adb;

    /// <summary>Ruta entre comillas simples para el shell del teléfono (soporta espacios y apóstrofos).</summary>
    public static string Q(string path) => "'" + path.Replace("'", "'\\''") + "'";

    public static string FormatSize(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.#} KB",
        < 1024L * 1024 * 1024 => $"{bytes / 1048576.0:0.#} MB",
        _ => $"{bytes / 1073741824.0:0.##} GB",
    };

    public static string Combine(string dir, string name) => dir.TrimEnd('/') + "/" + name;

    public static string Parent(string dir)
    {
        var d = dir.TrimEnd('/');
        var i = d.LastIndexOf('/');
        return i <= 0 ? "/" : d[..i];
    }

    // -rw-rw---- 1 10281 1023 5979994 2026-05-08 08:34:10.178000000 -0600 MVIMG_20260508_083410.jpg
    private static readonly Regex LsLine = new(
        @"^([\-dlcbps])\S*\s+\d+\s+\S+\s+\S+\s+(\d+)\s+(\d{4}-\d\d-\d\d) (\d\d:\d\d:\d\d)(?:\.\d+)?\s+[+-]\d{4}\s+(.+)$",
        RegexOptions.Compiled);

    /// <summary>Contenido de una carpeta: carpetas primero, luego archivos por nombre.</summary>
    public async Task<List<PhoneFile>> ListAsync(string serial, string dir, bool showHidden)
    {
        // "ls -l" es lo más rápido en el almacenamiento del teléfono (3.5 s para ~8,000 archivos)
        var r = await _adb.ShellAsync(serial, $"ls -lAn --full-time {Q(dir.TrimEnd('/') + "/")}", 120_000);
        var list = new List<PhoneFile>();
        foreach (var raw in r.Output.Split('\n'))
        {
            var m = LsLine.Match(raw.TrimEnd('\r'));
            if (!m.Success) continue;
            var type = m.Groups[1].Value;
            var name = m.Groups[5].Value;
            var isLink = type == "l";
            if (isLink && name.Contains(" -> ")) name = name[..name.IndexOf(" -> ", StringComparison.Ordinal)];
            if (!showHidden && name.StartsWith('.')) continue;
            DateTime.TryParseExact(m.Groups[3].Value + " " + m.Groups[4].Value, "yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal, out var when);
            list.Add(new PhoneFile
            {
                Name = name,
                FullPath = Combine(dir, name),
                IsDir = type == "d" || isLink,
                Size = long.TryParse(m.Groups[2].Value, out var s) ? s : 0,
                Modified = when,
            });
        }
        if (list.Count == 0 && r.ExitCode != 0 && r.Output.Length > 0)
            throw new IOException(r.Output.Split('\n')[0].Trim());
        return list.OrderByDescending(f => f.IsDir).ThenBy(f => f.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    /// <summary>Todos los archivos dentro de una carpeta (recursivo), para copiar carpetas completas.</summary>
    public async Task<List<PhoneFile>> ListRecursiveAsync(string serial, string dir, bool showHidden)
    {
        var result = new List<PhoneFile>();
        var pending = new Stack<string>();
        pending.Push(dir);
        while (pending.Count > 0)
        {
            var d = pending.Pop();
            foreach (var f in await ListAsync(serial, d, showHidden))
            {
                if (f.IsDir) pending.Push(f.FullPath);
                else result.Add(f);
            }
        }
        return result;
    }

    /// <summary>
    /// Copia un archivo del teléfono a la PC leyendo su contenido directo (adb exec-out cat):
    /// progreso exacto por bytes y se puede cancelar. Conserva la fecha original.
    /// </summary>
    public async Task PullAsync(string serial, PhoneFile file, string localPath, Action<long>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(localPath)!);
        var tmp = localPath + ".part";
        var psi = new ProcessStartInfo(_adb.AdbPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "-s", serial, "exec-out", "cat " + Q(file.FullPath) }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        ChildProcessJob.Add(p);
        var errTask = p.StandardError.ReadToEndAsync(ct);
        try
        {
            await using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
            {
                var buf = new byte[1 << 20];
                long total = 0;
                var src = p.StandardOutput.BaseStream;
                int n;
                while ((n = await src.ReadAsync(buf, ct)) > 0)
                {
                    await fs.WriteAsync(buf.AsMemory(0, n), ct);
                    total += n;
                    progress?.Invoke(total);
                }
            }
            await p.WaitForExitAsync(ct);
            var info = new FileInfo(tmp);
            if (file.Size > 0 && info.Length != file.Size)
                throw new IOException(Loc.F("Copia incompleta de {0} ({1} de {2}).", file.Name, FormatSize(info.Length), FormatSize(file.Size)) +
                                      " " + (await errTask).Trim());
            File.Move(tmp, localPath, overwrite: true);
            if (file.Modified > DateTime.MinValue) File.SetLastWriteTime(localPath, file.Modified);
        }
        catch
        {
            try { if (!p.HasExited) p.Kill(true); } catch { /* ignorar */ }
            try { File.Delete(tmp); } catch { /* ignorar */ }
            throw;
        }
    }

    /// <summary>Envía un archivo o carpeta de la PC a una carpeta del teléfono y avisa a la galería.</summary>
    public async Task<AdbResult> PushAsync(string serial, string localPath, string remoteDir)
    {
        var r = await _adb.RunAsync(30 * 60_000, "-s", serial, "push", localPath, remoteDir.TrimEnd('/') + "/");
        if (r.ExitCode == 0)
        {
            var target = Combine(remoteDir, Path.GetFileName(localPath.TrimEnd('\\')));
            await ScanAsync(serial, target);
        }
        return r;
    }

    /// <summary>Hace que las fotos/videos nuevos aparezcan en la galería del teléfono.</summary>
    public Task ScanAsync(string serial, string path) =>
        _adb.ShellAsync(serial, $"am broadcast -a android.intent.action.MEDIA_SCANNER_SCAN_FILE -d {Q("file://" + path)} >/dev/null 2>&1", 15_000);

    public Task<AdbResult> MkdirAsync(string serial, string path) => _adb.ShellAsync(serial, $"mkdir -p {Q(path)}");

    public Task<AdbResult> RenameAsync(string serial, string from, string to) => _adb.ShellAsync(serial, $"mv -n {Q(from)} {Q(to)}");

    public async Task<AdbResult> DeleteAsync(string serial, PhoneFile f)
    {
        var r = await _adb.ShellAsync(serial, (f.IsDir ? "rm -rf " : "rm -f ") + Q(f.FullPath), 120_000);
        if (r.ExitCode == 0) await ScanAsync(serial, f.FullPath);
        return r;
    }

    /// <summary>Espacio total / libre del almacenamiento interno.</summary>
    public async Task<(long Total, long Free)?> StorageAsync(string serial)
    {
        var r = await _adb.ShellAsync(serial, "df -k /sdcard/ | tail -n 1");
        var parts = r.Output.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 4 && long.TryParse(parts[1], out var total) && long.TryParse(parts[3], out var free))
            return (total * 1024, free * 1024);
        return null;
    }
}
