using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace AndroidMirror.Services;

/// <summary>Una versión publicada en GitHub (Releases).</summary>
public sealed record ReleaseInfo(Version Version, string Tag, string Notes, string AssetName, string AssetUrl, long AssetSize, string? Sha256);

/// <summary>
/// (v1.9) Busca y descarga actualizaciones publicadas como "Releases" del repositorio público de GitHub.
/// No lleva ninguna clave: solo lee la API pública. La instalación la hace <see cref="Updater"/> (con respaldo).
/// </summary>
public static class GitHubUpdater
{
    public const string Repo = "CharlieIVO/AndroidMirror";

    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        // Usa el proxy de Windows (y las credenciales de la sesión) como el navegador
        var handler = new HttpClientHandler
        {
            UseProxy = true,
            DefaultProxyCredentials = CredentialCache.DefaultCredentials,
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate,
        };
        var c = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(15) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd($"AndroidMirror/{Updater.VersionLabel(Updater.CurrentVersion)}");
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    /// <summary>Versión instalada (solo 3 números). La variable ANDROIDMIRROR_FAKE_VERSION permite simular otra en pruebas.</summary>
    public static Version InstalledVersion
    {
        get
        {
            var fake = Environment.GetEnvironmentVariable("ANDROIDMIRROR_FAKE_VERSION");
            if (Version.TryParse(fake, out var f)) return Normalize(f);
            return Normalize(Updater.CurrentVersion);
        }
    }

    private static Version Normalize(Version v) => new(v.Major, Math.Max(0, v.Minor), Math.Max(0, v.Build));

    /// <summary>La última versión publicada, o null si no se pudo consultar. Lanza excepción con el motivo si falla la red.</summary>
    public static async Task<ReleaseInfo?> GetLatestAsync(CancellationToken ct = default)
    {
        using var resp = await Http.GetAsync($"https://api.github.com/repos/{Repo}/releases/latest", ct);
        if (resp.StatusCode == HttpStatusCode.NotFound) return null;   // todavía no hay ninguna publicada
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct));
        var root = doc.RootElement;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!Version.TryParse(tag.TrimStart('v', 'V'), out var ver)) return null;
        var notes = root.TryGetProperty("body", out var b) ? b.GetString() ?? "" : "";
        if (!root.TryGetProperty("assets", out var assets)) return null;
        foreach (var a in assets.EnumerateArray())
        {
            var name = a.GetProperty("name").GetString() ?? "";
            if (!name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase)) continue;
            string? sha = null;
            if (a.TryGetProperty("digest", out var d) && d.GetString() is { } dg && dg.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase))
                sha = dg[7..];
            return new ReleaseInfo(Normalize(ver), tag, notes, name, a.GetProperty("browser_download_url").GetString() ?? "",
                a.GetProperty("size").GetInt64(), sha);
        }
        return null;
    }

    public static bool IsNewer(ReleaseInfo r) => r.Version > InstalledVersion;

    /// <summary>Descarga el .zip a una carpeta temporal y comprueba su tamaño (y su SHA-256 si GitHub lo informa).</summary>
    public static async Task<string> DownloadAsync(ReleaseInfo r, IProgress<double>? progress, Action? verifying = null, CancellationToken ct = default)
    {
        var dir = Path.Combine(Path.GetTempPath(), "AndroidMirror_update_dl");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, r.AssetName);
        using (var resp = await Http.GetAsync(r.AssetUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            resp.EnsureSuccessStatusCode();
            var total = resp.Content.Headers.ContentLength ?? r.AssetSize;
            await using var src = await resp.Content.ReadAsStreamAsync(ct);
            await using var dst = File.Create(file);
            var buf = new byte[81920];
            long done = 0;
            int n;
            var last = DateTime.MinValue;
            while ((n = await src.ReadAsync(buf, ct)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct);
                done += n;
                if (progress != null && total > 0 && DateTime.Now - last > TimeSpan.FromMilliseconds(500))
                {
                    last = DateTime.Now;
                    progress.Report((double)done / total);
                }
            }
        }
        verifying?.Invoke();
        if (new FileInfo(file).Length != r.AssetSize)
            throw new InvalidDataException(Loc.T("La descarga quedó incompleta."));
        if (r.Sha256 != null)
        {
            await using var fs = File.OpenRead(file);
            var hash = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct));
            if (!hash.Equals(r.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(Loc.T("La descarga está dañada (no coincide la firma SHA-256)."));
        }
        return file;
    }
}
