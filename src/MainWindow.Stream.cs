using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AndroidMirror.Controls;
using AndroidMirror.Services;

namespace AndroidMirror;

// Transmisión (scrcpy), ventana integrada / flotante, teclado y botones del teléfono
public partial class MainWindow
{
    private const string ImeSettingKey = "show_ime_with_hard_keyboard";

    private async void Start_Click(object sender, RoutedEventArgs e) => await StartStreamAsync();

    private async Task StartStreamAsync()
    {
        if (!TryGetReadySerial(out var serial) || _session?.IsRunning == true) return;
        // (v2.0) Escritorio de Android Mirror: no hay transmisión completa, sino barra de tareas + apps en ventanas
        if (TagOf(DisplayModeCombo, "normal") == "shell") { await OpenShellAsync(serial); return; }
        var device = SelectedDevice!;
        await LoadProfileForSelectedAsync();
        SaveCurrentProfile();


        _recordFile = null;
        if (RecordCheck.IsChecked == true)
        {
            Directory.CreateDirectory(_videosDir);
            _recordFile = Path.Combine(_videosDir, $"grabacion_{DateTime.Now:yyyyMMdd_HHmmss}.mp4");
        }

        var keyboardMode = KeyboardModeCombo.SelectedItem is ComboBoxItem { Tag: string km } ? km : "uhid";
        if (keyboardMode != "sdk")
            await Safe(() => ApplyImeSettingAsync(serial, hide: HideImeCheck.IsChecked == true));

        var desktop = TagOf(DisplayModeCombo, "normal") == "desktop";
        if (ApplyDisplayOnStartCheck.IsChecked == true && !desktop)
            await Safe(() => ApplyDisplayCoreAsync(serial, confirm: false));

        // A partir de aquí, al detener/cerrar/desconectar se pausa la multimedia
        await Safe(() => _guard.SetStreamingAsync(serial, true));

        string? newDisplay = null;
        if (desktop) await Safe(async () => newDisplay = await PrepareDesktopModeAsync(serial));
        _sessionDesktop = newDisplay != null;

        var audio = (Enabled: false, Source: "output", Dup: false);
        await Safe(async () => audio = await ResolveAudioAsync(serial));

        var options = new ScrcpyOptions
        {
            Serial = serial,
            WindowTitle = $"{device.Model} — Android Mirror",
            MaxSize = _sessionDesktop ? 0 : StreamMaxSize(),
            NewDisplay = newDisplay,
            BitRateMbps = TagInt(BitrateCombo, 8),
            MaxFps = TagInt(FpsCombo, 60),
            Audio = audio.Enabled,
            AudioSource = audio.Source,
            AudioDup = audio.Dup,
            AudioBufferMs = TagInt(AudioBufferCombo, 120),
            VideoCodec = TagOf(VideoCodecCombo, "h264"),
            VideoBufferMs = TagInt(VideoBufferCombo, 0),
            KeyboardMode = keyboardMode,
            StayAwake = StayAwakeCheck.IsChecked == true,
            TurnScreenOff = ScreenOffCheck.IsChecked == true,
            // La ventana conserva su barra de título para poder sacarla a flotante;
            // al integrarla se le quitan los bordes. "Siempre visible" se aplica desde la app.
            AlwaysOnTop = false,
            Borderless = false,
            StartOffscreen = true,   // la ventana de scrcpy se integra en la ventana de transmisión
            RecordFile = _recordFile,
        };

        try
        {
            Log(Loc.F("Iniciando transmisión de {0}…", device.Model));
            var session = ScrcpySession.Start(ScrcpyExe, AdbExe, options);
            _session = session;
            _sessionSerial = serial;
            session.OutputReceived += line => Log("scrcpy: " + line);
            session.Exited += code => Dispatcher.BeginInvoke(() => OnSessionEnded(session, code));
            UpdateDeviceStatus();

            OpenStreamWindow(device.Model, _sessionDesktop ? DesktopRatio() : PhoneRatio);
            var hwnd = await session.WaitForWindowAsync(TimeSpan.FromSeconds(25));
            if (hwnd == IntPtr.Zero)
            {
                if (session.IsRunning) Log(Loc.T("No se encontró la ventana de scrcpy a tiempo."));
                return;
            }

            if (_streamWindow != null) await _streamWindow.AttachAsync(hwnd);
            Log(Loc.T("Transmisión iniciada. Usa el mouse y el teclado directamente sobre la pantalla."));
            OnStreamStarted();
        }
        catch (Exception ex)
        {
            Log(Loc.F("Error al iniciar scrcpy: {0}", ex.Message));
            _session?.Dispose();
            _session = null;
            CloseStreamWindow();
            UpdateDeviceStatus();
            if (_sessionSerial != null)
            {
                var s = _sessionSerial;
                _sessionSerial = null;
                await Safe(() => _guard.RunCleanupAsync(s));
            }
        }
    }

    private void Stop_Click(object sender, RoutedEventArgs e) => StopStream();

    private void StopStream()
    {
        if (_session == null) return;
        Log(Loc.T("Deteniendo transmisión…"));
        _session.Stop();
    }

    private void OnSessionEnded(ScrcpySession session, int exitCode)
    {
        if (!ReferenceEquals(session, _session)) return;
        _ = StopInputModesAsync();
        _ = StopQuickRecordingAsync();   // (v1.8) una grabación rápida en curso se guarda
        CloseStreamWindow();
        if (exitCode != 0 && exitCode != -1)
            Log(Loc.F("La transmisión terminó (código {0}). Revisa el registro.", exitCode));
        Log(Loc.F("Transmisión finalizada (código {0}).", exitCode));
        if (_recordFile != null && File.Exists(_recordFile)) Log(Loc.F("Video guardado en: {0}", _recordFile));

        session.Dispose();
        _session = null;
        UpdateDeviceStatus();

        if (_sessionSerial != null)
        {
            var serial = _sessionSerial;
            _sessionSerial = null;
            // Pausar multimedia + resolución nativa + teclado original
            _ = Safe(async () =>
            {
                if (!_readySerials.Contains(serial)) return; // desconectado: el vigía del teléfono ya lo hizo
                await _guard.RunCleanupAsync(serial);
                Log(Loc.T("↩ Teléfono restaurado: multimedia en pausa, resolución y teclado originales."));
                await LoadDisplayInfoAsync();
            });
        }
    }

    // ---------- Audio ----------
    /// <summary>
    /// Decide cómo transmitir el audio. Se usa la captura "playback" (Android 13+) porque no le quita el
    /// sonido al teléfono: con "output", un sonido de notificación (p. ej. al enviar un WhatsApp) con
    /// audífonos Bluetooth cambiaba la ruta del audio y la transmisión se quedaba muda.
    /// </summary>
    private async Task<(bool Enabled, string Source, bool Dup)> ResolveAudioAsync(string serial)
    {
        var mode = TagOf(AudioModeCombo, "auto");
        int.TryParse((await _adb.ShellAsync(serial, "getprop ro.build.version.sdk")).Output.Trim(), out var sdk);
        if (sdk is > 0 and < 30)
        {
            Log(Loc.T("Audio: requiere Android 11 o superior; se transmite solo video."));
            return (false, "output", false);
        }
        var playbackOk = sdk == 0 || sdk >= 33;
        var source = playbackOk ? "playback" : "output";

        switch (mode)
        {
            case "phone":
                Log(Loc.T("Audio: se queda en el teléfono (no se transmite)."));
                return (false, source, false);
            case "both":
                if (!playbackOk)
                {
                    Log(Loc.T("Audio en PC y teléfono requiere Android 13+; se escuchará solo en la PC."));
                    return (true, "output", false);
                }
                Log(Loc.T("Audio: en la PC y en el teléfono."));
                return (true, "playback", true);
            case "pc":
                Log(Loc.T("Audio: en la PC."));
                return (true, source, false);
            default:
                if (await GetPhoneHeadphonesAsync(serial) is { } name)
                {
                    Log(Loc.T("Audio automático: hay audífonos conectados al teléfono → el sonido se queda en el teléfono.") + $" ({name})");
                    return (false, source, false);
                }
                Log(Loc.T("Audio automático: sin audífonos en el teléfono → el sonido se escucha en la PC."));
                return (true, source, false);
        }
    }

    /// <summary>Nombre de los audífonos (Bluetooth, cable o USB) conectados al teléfono, o null.</summary>
    private async Task<string?> GetPhoneHeadphonesAsync(string serial)
    {
        var r = await _adb.ShellAsync(serial, "dumpsys audio | sed -n '/Connected devices:/,/^devices:/p'");
        var m = System.Text.RegularExpressions.Regex.Match(r.Output,
            @"\((bt_a2dp|ble_headset|ble_speaker|wired_headset|wired_headphone|usb_headset|hearing_aid)\) name:(.*?) addr:");
        return m.Success ? m.Groups[2].Value.Trim() : null;
    }

    // (v1.4) La ventana de transmisión está en MainWindow.StreamWindow.cs

    // ---------- Teclado ----------
    private async Task ApplyImeSettingAsync(string serial, bool hide)
    {
        await _guard.RememberImeAsync(serial);   // para restaurarlo al detener/desconectar
        var r = await _adb.SetSecureSettingAsync(serial, ImeSettingKey, hide ? "0" : "1");
        if (!r.Ok)
            Log(Loc.F("No se pudo cambiar el ajuste del teclado en pantalla. En Xiaomi activa 'Depuración USB (ajustes de seguridad)'. Detalle: {0}", r.Output));
        else
            Log(Loc.T(hide
                ? "⌨ Teclado en pantalla: se ocultará al usar el teclado de la PC."
                : "⌨ Teclado en pantalla: se mostrará también con el teclado de la PC."));
    }

    private async void KeyboardLayout_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetReadySerial(out var serial)) return;
        if (_session?.IsRunning != true)
            Log(Loc.T("Sugerencia: inicia la transmisión primero; el teclado de la PC solo aparece en esa pantalla mientras está conectado."));
        await Safe(async () =>
        {
            var r = await _adb.ShellAsync(serial, "am start -a android.settings.HARD_KEYBOARD_SETTINGS");
            Log(r.Ok
                ? Loc.T("Abierto en el teléfono: Teclado físico. Elige el teclado de scrcpy → Español (Latinoamérica) o el que uses.")
                : r.Output);
        });
    }

    // ---------- Botones del teléfono ----------
    private async void Key_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string tag } || !int.TryParse(tag, out var key)) return;
        if (!TryGetReadySerial(out var serial)) return;
        await Safe(async () =>
        {
            var r = await _adb.KeyEventAsync(serial, key);
            if (!r.Ok) Log(r.Output);
        });
    }

    private async void Notifications_Click(object sender, RoutedEventArgs e) =>
        await ShellQuiet("cmd statusbar expand-notifications");

    private async void QuickSettings_Click(object sender, RoutedEventArgs e) =>
        await ShellQuiet("cmd statusbar expand-settings");

    private async void Collapse_Click(object sender, RoutedEventArgs e) =>
        await ShellQuiet("cmd statusbar collapse");

    private async Task RotateAsync(string serial)
    {
        await Safe(async () =>
        {
            var cur = (await _adb.ShellAsync(serial, "settings get system user_rotation")).Output.Trim();
            var next = cur == "0" ? 1 : 0;
            await _adb.ShellAsync(serial,
                $"settings put system accelerometer_rotation 0; settings put system user_rotation {next}");
            Log(Loc.T(next == 1 ? "Rotación: horizontal" : "Rotación: vertical"));
        });
    }

    private async Task ShellQuiet(string command)
    {
        if (!TryGetReadySerial(out var serial)) return;
        await Safe(async () =>
        {
            var r = await _adb.ShellAsync(serial, command);
            if (!r.Ok || r.Output.Length > 0) Log(r.Output);
        });
    }
}
