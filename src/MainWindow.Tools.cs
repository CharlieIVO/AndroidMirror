using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using AndroidMirror.Services;
using Microsoft.Win32;

namespace AndroidMirror;

// Wi-Fi, capturas, APK/archivos, texto y comandos shell
public partial class MainWindow
{
    // ---------- Wi-Fi ----------
    private async void EnableWifi_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetReadySerial(out var serial)) return;
        if (SelectedDevice!.IsWifi)
        {
            Log(Loc.T("Este dispositivo ya está conectado por Wi-Fi."));
            return;
        }
        await Safe(async () =>
        {
            Log(Loc.T("Obteniendo la IP Wi-Fi del teléfono…"));
            var ip = await _adb.GetWifiIpAsync(serial);
            if (ip == null)
            {
                Log(Loc.T("No se encontró IP. Verifica que el teléfono esté conectado a Wi-Fi (misma red que la PC)."));
                return;
            }
            if (_session?.IsRunning == true)
            {
                Log(Loc.T("Se detiene la transmisión USB para cambiar a Wi-Fi…"));
                _session.Stop();
            }

            Log(Loc.F("IP del teléfono: {0}. Activando ADB por TCP (puerto 5555)…", ip));
            var r = await _adb.RunAsync("-s", serial, "tcpip", "5555");
            Log(r.Output);
            await Task.Delay(2500);

            var addr = $"{ip}:5555";
            r = await _adb.RunAsync(20_000, "connect", addr);
            Log(r.Output);
            WifiIpBox.Text = ip;
            await RefreshDevicesAsync(verbose: false, selectSerial: addr);
            if (r.Output.Contains("connected", StringComparison.OrdinalIgnoreCase))
                Log(Loc.T("✔ Listo. Ya puedes desconectar el cable USB y presionar ▶ Iniciar."));
        });
    }

    private async void WifiConnect_Click(object sender, RoutedEventArgs e)
    {
        var addr = WifiIpBox.Text.Trim();
        if (addr.Length == 0)
        {
            Log(Loc.T("Escribe la IP del teléfono."));
            return;
        }
        if (!addr.Contains(':')) addr += ":5555";
        await Safe(async () =>
        {
            Log(Loc.F("Conectando a {0}…", addr));
            var r = await _adb.RunAsync(20_000, "connect", addr);
            Log(r.Output);
            await RefreshDevicesAsync(verbose: false, selectSerial: addr);
        });
    }

    private async void WifiDisconnect_Click(object sender, RoutedEventArgs e)
    {
        var addr = WifiIpBox.Text.Trim();
        if (addr.Length > 0 && !addr.Contains(':')) addr += ":5555";
        if (addr.Length == 0 && SelectedDevice is { IsWifi: true } d) addr = d.Serial;
        await Safe(async () =>
        {
            if (_session?.IsRunning == true && SelectedDevice?.Serial == addr) _session.Stop();
            var r = addr.Length > 0 ? await _adb.RunAsync("disconnect", addr) : await _adb.RunAsync("disconnect");
            Log(r.Output);
            await RefreshDevicesAsync(verbose: false);
        });
    }

    private async void Pair_Click(object sender, RoutedEventArgs e)
    {
        var addr = PairAddressBox.Text.Trim();
        var code = PairCodeBox.Text.Trim();
        if (addr.Length == 0 || code.Length == 0)
        {
            Log(Loc.T("En el teléfono: Opciones de desarrollador → Depuración inalámbrica → Vincular con código. Escribe la IP:puerto y el código que aparecen."));
            return;
        }
        await Safe(async () =>
        {
            var r = await _adb.RunAsync(30_000, "pair", addr, code);
            Log(r.Output);
            if (r.Ok)
                Log(Loc.T("Emparejado. Ahora conecta con la IP:puerto que muestra 'Depuración inalámbrica' (es un puerto distinto al de emparejamiento)."));
        });
    }

    // ---------- Capturas ----------
    private async void Screenshot_Click(object sender, RoutedEventArgs e) => await TakeScreenshotAsync();

    private async Task TakeScreenshotAsync()
    {
        if (!TryGetReadySerial(out var serial)) return;
        await Safe(async () =>
        {
            var png = await _adb.ExecOutBytesAsync(serial, "screencap -p");
            Directory.CreateDirectory(_capturesDir);
            var file = Path.Combine(_capturesDir, $"captura_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            await File.WriteAllBytesAsync(file, png);

            using (var ms = new MemoryStream(png))
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.StreamSource = ms;
                bmp.EndInit();
                bmp.Freeze();
                try { Clipboard.SetImage(bmp); } catch { /* portapapeles ocupado */ }
            }
            Log(Loc.F("📷 Captura guardada y copiada al portapapeles: {0}", file));
        });
    }

    private void OpenCaptures_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(_capturesDir);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{_capturesDir}\"") { UseShellExecute = true });
    }

    // ---------- APK y archivos ----------
    private async void InstallApk_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = Loc.T("Aplicaciones Android (*.apk)|*.apk"), Multiselect = true };
        if (dlg.ShowDialog(this) == true) await InstallApksAsync(dlg.FileNames);
    }

    private async void PushFile_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = Loc.T("Todos los archivos (*.*)|*.*"), Multiselect = true };
        if (dlg.ShowDialog(this) == true) await PushFilesAsync(dlg.FileNames);
    }

    private async Task InstallApksAsync(IEnumerable<string> files)
    {
        if (!TryGetReadySerial(out var serial)) return;
        foreach (var f in files)
        {
            await Safe(async () =>
            {
                Log(Loc.F("Instalando {0}…", Path.GetFileName(f)));
                var r = await _adb.RunAsync(300_000, "-s", serial, "install", "-r", f);
                Log(r.Output);
            });
        }
    }

    private async Task PushFilesAsync(IEnumerable<string> files)
    {
        if (!TryGetReadySerial(out var serial)) return;
        foreach (var f in files)
        {
            await Safe(async () =>
            {
                Log(Loc.F("Enviando {0} a /sdcard/Download/…", Path.GetFileName(f)));
                var r = await _adb.RunAsync(300_000, "-s", serial, "push", f, "/sdcard/Download/");
                Log(r.Output);
            });
        }
    }

    private void Window_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Window_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] files) return;
        var apks = files.Where(f => f.EndsWith(".apk", StringComparison.OrdinalIgnoreCase)).ToList();
        var others = files.Except(apks).Where(File.Exists).ToList();
        if (apks.Count > 0) await InstallApksAsync(apks);
        if (others.Count > 0) await PushFilesAsync(others);
    }

    // ---------- Texto y comandos ----------
    private async void SendText_Click(object sender, RoutedEventArgs e) => await SendTextAsync();

    private async void SendTextBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) await SendTextAsync();
    }

    private async Task SendTextAsync()
    {
        var text = SendTextBox.Text;
        if (text.Length == 0 || !TryGetReadySerial(out var serial)) return;
        if (text.Any(c => c > 127))
            Log(Loc.T("Aviso: 'input text' no admite acentos/emojis; escribe esos caracteres directamente en la pantalla."));
        await Safe(async () =>
        {
            var r = await _adb.InputTextAsync(serial, text);
            if (!r.Ok) Log(r.Output);
            else SendTextBox.Clear();
        });
    }

    private async void Shell_Click(object sender, RoutedEventArgs e) => await RunShellBoxAsync();

    private async void ShellBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) await RunShellBoxAsync();
    }

    private async Task RunShellBoxAsync()
    {
        var cmd = ShellBox.Text.Trim();
        if (cmd.Length == 0 || !TryGetReadySerial(out var serial)) return;
        await Safe(async () =>
        {
            Log("$ " + cmd);
            var r = await _adb.ShellAsync(serial, cmd, 60_000);
            Log(r.Output.Length > 0 ? r.Output : Loc.F("(sin salida, código {0})", r.ExitCode));
        });
    }

    private async void DeviceInfo_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetReadySerial(out var serial)) return;
        await Safe(async () =>
        {
            const string cmd =
                "echo \"Model: $(getprop ro.product.manufacturer) $(getprop ro.product.model)\"; " +
                "echo \"Android: $(getprop ro.build.version.release) (SDK $(getprop ro.build.version.sdk))\"; " +
                "echo \"Build: $(getprop ro.build.display.id)\"; " +
                "wm size; wm density; " +
                "dumpsys battery | grep -E 'level|status|temperature'";
            var r = await _adb.ShellAsync(serial, cmd);
            Log(Loc.F("ℹ Información del teléfono:\n{0}", r.Output));
        });
    }
}
