using System.Diagnostics;
using System.IO;
using System.IO.Compression;

namespace AndroidMirror.Services;

/// <summary>Paquete de actualización ya extraído y validado.</summary>
public sealed record UpdatePackage(string StagingDir, Version NewVersion);

/// <summary>
/// Actualización desde un .zip:
///   1) Prepare: extrae a una carpeta temporal y valida (AndroidMirror.exe + scrcpy\).
///   2) Backup:  copia la versión actual y settings.json a "AndroidMirror_backups\vX.Y.Z_fecha" junto a la carpeta de la app.
///   3) Apply:   renombra el .exe en uso a .old (Windows lo permite) y copia los archivos nuevos encima.
///   4) Relaunch: abre la versión nueva, que espera a que esta termine y borra los .old.
/// </summary>
public static class Updater
{
    public static Version CurrentVersion => typeof(Updater).Assembly.GetName().Version ?? new Version(1, 0, 0);

    public static string VersionLabel(Version v) => v.ToString(3);

    public static string AppDir => Path.GetDirectoryName(Environment.ProcessPath)!;

    public static UpdatePackage Prepare(string zipPath)
    {
        var staging = Path.Combine(Path.GetTempPath(), $"AndroidMirror_update_{DateTime.Now:yyyyMMdd_HHmmss}");
        Directory.CreateDirectory(staging);
        var stagingFull = Path.GetFullPath(staging) + Path.DirectorySeparatorChar;

        using (var zip = ZipFile.OpenRead(zipPath))
        {
            var exeEntry = zip.Entries.FirstOrDefault(e => e.Name.Equals("AndroidMirror.exe", StringComparison.OrdinalIgnoreCase))
                           ?? throw new InvalidDataException(Loc.T("El archivo no contiene AndroidMirror.exe."));
            var root = exeEntry.FullName[..^exeEntry.Name.Length];   // carpeta dentro del zip (p. ej. "AndroidMirror/")

            foreach (var entry in zip.Entries)
            {
                if (entry.Name.Length == 0 || !entry.FullName.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
                var dest = Path.GetFullPath(Path.Combine(staging, entry.FullName[root.Length..]));
                if (!dest.StartsWith(stagingFull, StringComparison.OrdinalIgnoreCase)) continue;   // protección "zip slip"
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                entry.ExtractToFile(dest, overwrite: true);
            }
        }

        var exe = Path.Combine(staging, "AndroidMirror.exe");
        if (!File.Exists(Path.Combine(staging, "scrcpy", "scrcpy.exe")) || !File.Exists(Path.Combine(staging, "scrcpy", "adb.exe")))
            throw new InvalidDataException(Loc.T("El archivo no contiene la carpeta scrcpy completa."));

        var info = FileVersionInfo.GetVersionInfo(exe);
        var version = Version.TryParse(info.FileVersion, out var v) ? v : new Version(0, 0, 0);
        return new UpdatePackage(staging, version);
    }

    /// <summary>Respaldo de la versión actual (incluye settings.json). Devuelve la carpeta del respaldo.</summary>
    public static string Backup()
    {
        var parent = Path.GetDirectoryName(AppDir) ?? AppDir;
        var dest = Path.Combine(parent, "AndroidMirror_backups", $"v{VersionLabel(CurrentVersion)}_{DateTime.Now:yyyyMMdd_HHmmss}");
        CopyDirectory(AppDir, dest, skip: f => f.EndsWith(".old", StringComparison.OrdinalIgnoreCase));
        if (File.Exists(AppSettings.FilePath))
            File.Copy(AppSettings.FilePath, Path.Combine(dest, "settings.json"), overwrite: true);
        return dest;
    }

    /// <summary>Reemplaza los archivos. Si algo falla, intenta dejar la versión actual como estaba.</summary>
    public static void Apply(UpdatePackage pkg)
    {
        var exe = Environment.ProcessPath!;
        var old = exe + ".old";
        if (File.Exists(old)) File.Delete(old);
        File.Move(exe, old);   // el .exe en uso se puede renombrar, no sobrescribir
        try
        {
            CopyDirectory(pkg.StagingDir, AppDir);
        }
        catch
        {
            if (!File.Exists(exe)) File.Move(old, exe);
            throw;
        }
    }

    /// <summary>Abre la versión nueva; esta espera a que la actual termine.</summary>
    public static void Relaunch()
    {
        var args = $"--updated-from {VersionLabel(CurrentVersion)} --wait-pid {Environment.ProcessId}";
        if (Environment.GetCommandLineArgs().Any(a => a.Equals("--no-single-instance", StringComparison.OrdinalIgnoreCase)))
            args += " --no-single-instance";
        Process.Start(new ProcessStartInfo(Environment.ProcessPath!, args) { UseShellExecute = false, WorkingDirectory = AppDir });
    }

    /// <summary>En la versión nueva: borra los archivos .old y las carpetas temporales de actualización.</summary>
    public static void CleanupAfterUpdate()
    {
        foreach (var f in Directory.EnumerateFiles(AppDir, "*.old"))
            try { File.Delete(f); } catch { /* aún en uso: se borra la próxima vez */ }
        foreach (var d in Directory.EnumerateDirectories(Path.GetTempPath(), "AndroidMirror_update_*"))
            try { Directory.Delete(d, recursive: true); } catch { /* ignorar */ }
    }

    private static void CopyDirectory(string source, string dest, Func<string, bool>? skip = null)
    {
        Directory.CreateDirectory(dest);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            if (skip?.Invoke(file) == true) continue;
            var rel = Path.GetRelativePath(source, file);
            if (rel.StartsWith("AndroidMirror_backups", StringComparison.OrdinalIgnoreCase)) continue;
            var target = Path.Combine(dest, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }
    }
}
