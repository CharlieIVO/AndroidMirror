using System.Collections.Concurrent;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AndroidMirror.Services;

/// <summary>
/// Íconos de las apps del teléfono: se extraen del APK la primera vez (en segundo plano) y se guardan en
/// %LOCALAPPDATA%\AndroidMirror\iconos. Mientras tanto (o si no se puede) se usa un ícono de color con la inicial.
/// </summary>
public sealed class AppIcons
{
    private static readonly string Folder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AndroidMirror", "iconos");

    private readonly AdbService _adb;
    private readonly string _serial;
    private readonly ConcurrentQueue<(string Package, Action<ImageSource> Done)> _queue = new();
    private readonly ConcurrentDictionary<string, ImageSource> _memory = new();
    private readonly ConcurrentDictionary<string, byte> _failed = new();
    private int _workers;

    public bool Enabled { get; set; } = true;

    public AppIcons(AdbService adb, string serial)
    {
        _adb = adb;
        _serial = serial;
        // (v1.8.1) Las apps cuyo ícono no se pudo extraer se recuerdan en disco: no se reintentan en cada inicio
        // (cada intento lee archivos del APK por USB y dibuja en el hilo de la interfaz). "Actualizar" las reintenta.
        try
        {
            if (File.Exists(FailedPath))
                foreach (var p in File.ReadAllLines(FailedPath)) if (p.Length > 0) _failed[p] = 1;
        }
        catch { /* no es crítico */ }
    }

    private static string FailedPath => Path.Combine(Folder, "sin-icono.txt");

    private void SaveFailed()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllLines(FailedPath, _failed.Keys.OrderBy(k => k));
        }
        catch { /* no es crítico */ }
    }

    /// <summary>Vuelve a intentar las apps sin ícono (botón Actualizar de la sección Apps).</summary>
    public void RetryFailed()
    {
        _failed.Clear();
        try { File.Delete(FailedPath); } catch { /* no es crítico */ }
    }

    private string CachePath(string package) => Path.Combine(Folder, $"{package}.png");

    /// <summary>Ícono ya disponible (memoria o caché en disco), sin tocar el teléfono.</summary>
    public ImageSource? TryGetCached(string package)
    {
        if (_memory.TryGetValue(package, out var img)) return img;
        var path = CachePath(package);
        if (!File.Exists(path)) return null;
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.UriSource = new Uri(path);
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.EndInit();
            bi.Freeze();
            _memory[package] = bi;
            return bi;
        }
        catch { return null; }
    }

    /// <summary>Pide el ícono real; cuando esté listo se llama a done en el hilo de la interfaz.</summary>
    public void Request(string package, Action<ImageSource> done)
    {
        if (!Enabled || _failed.ContainsKey(package)) return;
        if (TryGetCached(package) is { } cached) { done(cached); return; }
        _queue.Enqueue((package, done));
        if (Interlocked.Increment(ref _workers) <= 3) _ = Task.Run(WorkerAsync);
        else Interlocked.Decrement(ref _workers);
    }

    private async Task WorkerAsync()
    {
        try
        {
            while (_queue.TryDequeue(out var job))
            {
                if (TryGetCached(job.Package) is { } c) { Dispatch(job.Done, c); continue; }
                BitmapSource? icon = null;
                // un extractor por app (cada una tiene su propio APK y tabla de recursos)
                try { icon = await new ApkIconExtractor(_adb, _serial).ExtractAsync(job.Package); }
                catch { /* APK raro: se queda el ícono de color */ }
                if (icon == null) { _failed[job.Package] = 1; SaveFailed(); continue; }
                Save(job.Package, icon);
                _memory[job.Package] = icon;
                Dispatch(job.Done, icon);
            }
        }
        finally
        {
            Interlocked.Decrement(ref _workers);
        }
    }

    private static void Dispatch(Action<ImageSource> done, ImageSource img) =>
        Application.Current?.Dispatcher.BeginInvoke(() => done(img));

    private void Save(string package, BitmapSource icon)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(icon));
            using var fs = File.Create(CachePath(package));
            enc.Save(fs);
        }
        catch { /* no es crítico */ }
    }

    /// <summary>Borra los íconos guardados (p. ej. tras actualizar apps) para volver a extraerlos.</summary>
    public static void ClearCache()
    {
        try { if (Directory.Exists(Folder)) Directory.Delete(Folder, true); } catch { /* ignorar */ }
    }

    // ---------------------------------------------------------------- Ícono de respaldo
    private static readonly Color[] Palette =
    [
        Color.FromRgb(0x00, 0x7A, 0xFF), Color.FromRgb(0x34, 0xC7, 0x59), Color.FromRgb(0xFF, 0x95, 0x00), Color.FromRgb(0xFF, 0x3B, 0x30),
        Color.FromRgb(0xAF, 0x52, 0xDE), Color.FromRgb(0x5A, 0xC8, 0xFA), Color.FromRgb(0xFF, 0x2D, 0x55), Color.FromRgb(0x58, 0x56, 0xD6),
        Color.FromRgb(0x30, 0xB0, 0xC7), Color.FromRgb(0xA2, 0x84, 0x5E),
    ];

    private static readonly ConcurrentDictionary<string, ImageSource> Fallbacks = new();

    /// <summary>Ícono redondeado con color (según el paquete) y la inicial del nombre.</summary>
    public static ImageSource Fallback(string name, string package) => Fallbacks.GetOrAdd(package, _ =>
    {
        var hash = SHA1.HashData(Encoding.UTF8.GetBytes(package));
        var c1 = Palette[hash[0] % Palette.Length];
        var c2 = Color.FromRgb((byte)(c1.R * 0.75), (byte)(c1.G * 0.75), (byte)(c1.B * 0.75));
        var letter = string.IsNullOrWhiteSpace(name) ? "?" : char.ToUpper(name.Trim()[0], CultureInfo.CurrentCulture).ToString();
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            var brush = new LinearGradientBrush(c1, c2, 90);
            dc.DrawRoundedRectangle(brush, null, new Rect(0, 0, 96, 96), 24, 24);
            var ft = new FormattedText(letter, CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI Variable Display, Segoe UI"), FontStyles.Normal, FontWeights.SemiBold, FontStretches.Normal),
                46, Brushes.White, 1.0);
            dc.DrawText(ft, new Point((96 - ft.Width) / 2, (96 - ft.Height) / 2));
        }
        var rtb = new RenderTargetBitmap(96, 96, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    });
}
