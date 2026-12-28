using System.Windows;
using System.Windows.Controls;
using AndroidMirror.Services;

namespace AndroidMirror;

// Preferencias globales, perfil por teléfono, idioma, bandeja y aviso al conectar
public partial class MainWindow
{
    private static readonly HashSet<string> DynamicTextNames =
    [
        "DeviceStatusText", "DisplayInfoText", "DisplayPreviewText", "LogBox", "GamepadSummaryText", "VersionText",
        "DeviceCombo", "LangEsItem", "LangEnItem", "GamesPanel", "ThemeTiles", "AccentSwatches", "AccentNameText",
        "HelpPanel", "HelpChips",
    ];

    // ---------- Perfil por teléfono ----------
    private DeviceProfile? CurrentProfile =>
        _profileKey != null && _settings.Devices.TryGetValue(_profileKey, out var p) ? p : null;

    /// <summary>Clave estable del teléfono (número de serie real), igual por USB o Wi-Fi.</summary>
    private async Task<string> GetDeviceKeyAsync(string serial)
    {
        if (_deviceKeys.TryGetValue(serial, out var key)) return key;
        var r = await _adb.ShellAsync(serial, "getprop ro.serialno");
        key = r.Ok && r.Output.Trim().Length > 0 ? r.Output.Trim() : serial;
        _deviceKeys[serial] = key;
        return key;
    }

    private async Task LoadProfileForSelectedAsync()
    {
        var d = SelectedDevice;
        if (d is not { IsReady: true } || _profileSerial == d.Serial) return;
        SaveCurrentProfile();
        var key = await GetDeviceKeyAsync(d.Serial);
        _profileKey = key;
        _profileSerial = d.Serial;
        ProfileToUi(_settings.GetProfile(key, d.Model));
        Log(Loc.F("Perfil cargado para {0}.", d.Model));
    }

    private void SaveCurrentProfile()
    {
        if (CurrentProfile is not { } p) return;
        UiToProfile(p);
        _settings.Save();
    }

    private static void SelectByTag(ComboBox combo, string tag)
    {
        var item = combo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag as string == tag);
        if (item != null) combo.SelectedItem = item;
    }

    private static string TagOf(ComboBox combo, string fallback) =>
        combo.SelectedItem is ComboBoxItem { Tag: string t } ? t : fallback;

    private void ProfileToUi(DeviceProfile p)
    {
        _syncingChecks = true;     // no acoplar/desacoplar mientras se cargan las casillas
        _updatingDisplayUi = true;
        try
        {
            SelectByTag(OnConnectCombo, p.OnConnect);
            SelectByTag(ResolutionCombo, p.VideoMaxSize);
            SelectByTag(BitrateCombo, p.BitRate);
            SelectByTag(FpsCombo, p.MaxFps);
            SelectByTag(KeyboardModeCombo, p.KeyboardMode);
            HideImeCheck.IsChecked = p.HideIme;
            if (_session?.IsRunning != true)
            {
                OnTopCheck.IsChecked = p.OnTop;
            }
            SelectByTag(AudioModeCombo, p.Audio ? p.AudioMode : "phone");   // perfiles v1.2 sin audio → "solo teléfono"
            SelectByTag(AudioBufferCombo, p.AudioBuffer);
            SelectByTag(VideoCodecCombo, p.VideoCodec);
            SelectByTag(VideoBufferCombo, p.VideoBuffer);
            StayAwakeCheck.IsChecked = p.StayAwake;
            ScreenOffCheck.IsChecked = p.ScreenOff;
            RecordCheck.IsChecked = p.Record;

            SelectByTag(AspectCombo, p.Aspect);
            SelectByTag(DisplayResCombo, p.DisplayRes);
            CustomResCheck.IsChecked = p.CustomRes;
            CustomWidthBox.Text = p.CustomWidth;
            CustomHeightBox.Text = p.CustomHeight;
            AutoDpiCheck.IsChecked = p.AutoDpi;
            DpiBox.Text = p.Dpi;
            ApplyDisplayOnStartCheck.IsChecked = p.ApplyDisplayOnStart;

            SelectByTag(DisplayModeCombo, p.DisplayMode);
            SelectByTag(DesktopResCombo, p.DesktopRes);
            SelectByTag(DesktopScaleCombo, p.DesktopScale);
            DesktopForceAndroidCheck.IsChecked = p.DesktopForceAndroid;
        }
        finally
        {
            _syncingChecks = false;
            _updatingDisplayUi = false;
        }
        UpdateDisplayPreview();
    }

    private void UiToProfile(DeviceProfile p)
    {
        p.OnConnect = TagOf(OnConnectCombo, ConnectAction.Ask);
        p.VideoMaxSize = TagOf(ResolutionCombo, "auto");
        p.BitRate = TagOf(BitrateCombo, "8");
        p.MaxFps = TagOf(FpsCombo, "60");
        p.KeyboardMode = TagOf(KeyboardModeCombo, "uhid");
        p.HideIme = HideImeCheck.IsChecked == true;
        p.Embed = true;   // (v1.4) la pantalla siempre va en su propia ventana
        p.OnTop = OnTopCheck.IsChecked == true;
        p.AudioMode = TagOf(AudioModeCombo, "auto");
        p.Audio = p.AudioMode != "phone";
        p.AudioBuffer = TagOf(AudioBufferCombo, "120");
        p.VideoCodec = TagOf(VideoCodecCombo, "h264");
        p.VideoBuffer = TagOf(VideoBufferCombo, "0");
        p.StayAwake = StayAwakeCheck.IsChecked == true;
        p.ScreenOff = ScreenOffCheck.IsChecked == true;
        p.Record = RecordCheck.IsChecked == true;

        p.Aspect = TagOf(AspectCombo, "0");
        p.DisplayRes = TagOf(DisplayResCombo, "0");
        p.CustomRes = CustomResCheck.IsChecked == true;
        p.CustomWidth = CustomWidthBox.Text.Trim();
        p.CustomHeight = CustomHeightBox.Text.Trim();
        p.AutoDpi = AutoDpiCheck.IsChecked == true;
        p.Dpi = DpiBox.Text.Trim();
        p.ApplyDisplayOnStart = ApplyDisplayOnStartCheck.IsChecked == true;

        p.DisplayMode = TagOf(DisplayModeCombo, "normal");
        p.DesktopRes = TagOf(DesktopResCombo, "1920x1080");
        p.DesktopScale = TagOf(DesktopScaleCombo, "medium");
        p.DesktopForceAndroid = DesktopForceAndroidCheck.IsChecked == true;
    }

    // ---------- Preferencias globales ----------
    private void LoadGlobalPrefsToUi()
    {
        _loadingPrefs = true;
        LanguageCombo.SelectedItem = Loc.IsEnglish ? LangEnItem : LangEsItem;
        StartWithWindowsCheck.IsChecked = _settings.StartWithWindows;
        CloseToTrayCheck.IsChecked = _settings.CloseToTray;
        HideSettingsCheck.IsChecked = _settings.HideSettingsWhileStreaming;
        WifiAutoCheck.IsChecked = _settings.WifiAutoReconnect;
        MicaCheck.IsChecked = _settings.Mica;
        LoadGamepadPrefsToUi();
        BuildAppearanceUi();
        BuildHelp();
        WheelSwipeCheck.IsChecked = _settings.WheelAsSwipe;
        PhoneNotifCheck.IsChecked = _settings.PhoneNotificationsOn;
        UpdateCheckBox.IsChecked = _settings.UpdateCheckOnStart;
        UpdateAutoBox.IsChecked = _settings.UpdateAutoInstall;
        UpdateAutoBox.IsEnabled = _settings.UpdateCheckOnStart;
        _loadingPrefs = false;

        // Si la app se movió de carpeta, se actualiza la ruta del inicio automático
        if (_settings.StartWithWindows)
            try { StartupManager.RepairIfMoved(); } catch { /* ignorar */ }
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingPrefs || _applyingLanguage || LanguageCombo.SelectedItem is not ComboBoxItem { Tag: string lang }) return;
        if (lang == Loc.Language) return;
        _settings.Language = lang;
        _settings.Save();
        Loc.SetLanguage(lang);
        ApplyLanguage();
    }

    private void StartWithWindows_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingPrefs) return;
        var on = StartWithWindowsCheck.IsChecked == true;
        try
        {
            StartupManager.Apply(on);
            _settings.StartWithWindows = on;
            _settings.Save();
            Log(Loc.T(on ? "Inicio con Windows: activado." : "Inicio con Windows: desactivado."));
        }
        catch (Exception ex)
        {
            Log(Loc.F("No se pudo cambiar el inicio con Windows: {0}", ex.Message));
        }
    }

    private void GlobalPref_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingPrefs) return;
        _settings.CloseToTray = CloseToTrayCheck.IsChecked == true;
        _settings.HideSettingsWhileStreaming = HideSettingsCheck.IsChecked == true;
        _settings.Save();
    }

    /// <summary>Traduce toda la ventana al idioma actual y refresca los textos dinámicos.</summary>
    private void ApplyLanguage()
    {
        _applyingLanguage = true;
        try
        {
            Loc.Apply(this, DynamicTextNames);
            // Los ComboBox muestran el texto del elemento elegido: se vuelve a seleccionar para refrescarlo
            foreach (var cb in new[] { LanguageCombo, OnConnectCombo, ResolutionCombo, BitrateCombo, FpsCombo,
                                       VideoCodecCombo, VideoBufferCombo, AudioModeCombo, AudioBufferCombo,
                                       GamepadPresetCombo, GamepadHotkeyCombo, TouchHotkeyCombo,
                                       DisplayModeCombo, DesktopResCombo, DesktopScaleCombo,
                                       KeyboardModeCombo, AspectCombo, DisplayResCombo })
            {
                var i = cb.SelectedIndex;
                cb.SelectedIndex = -1;
                cb.SelectedIndex = i;
            }
        }
        finally
        {
            _applyingLanguage = false;
        }

        _tray?.UpdateTexts();
        if (!_initialized) return;
        UpdateDeviceStatus();
        _streamWindow?.SetInputMode(_inputMode);
        UpdateGamepadSummary();
        RefreshGamesUi();
        BuildAppearanceUi();
        BuildHelp();
        UpdateVersionText();
        _ = LoadDisplayInfoAsync();
    }

    // ---------- Bandeja ----------
    private void SetupTray()
    {
        _tray = new TrayIcon();
        _tray.OpenRequested += () => Dispatcher.BeginInvoke(ShowFromTray);
        _tray.StartRequested += () => Dispatcher.BeginInvoke(async () => await StartStreamAsync());
        _tray.FilesRequested += () => Dispatcher.BeginInvoke(OpenFileManager);
        _tray.AppsRequested += () => Dispatcher.BeginInvoke(OpenAppsWindow);
        _tray.ShellRequested += () => Dispatcher.BeginInvoke(async () => { if (_shell != null) return; if (TryGetReadySerial(out var sr)) await OpenShellAsync(sr); });
        _tray.CameraRequested += () => Dispatcher.BeginInvoke(OpenCameraWindow);
        _tray.NotificationClicked += tag => Dispatcher.BeginInvoke(() => OnPhoneNotificationClicked(tag));
        _tray.StopRequested += () => Dispatcher.BeginInvoke(StopStream);
        _tray.ExitRequested += () => Dispatcher.BeginInvoke(async () => await ExitAppAsync());
    }

    public void ShowFromTray()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;   // traer al frente de forma fiable
        Topmost = false;
        Focus();
    }

    private void HideToTray()
    {
        SaveCurrentProfile();
        // (v1.4) Cerrar la configuración ya no detiene la transmisión: la pantalla tiene su propia ventana
        SaveMainPlacement();
        Hide();
        if (!_settings.TrayHintShown)
        {
            _tray?.ShowBalloon(Loc.T("Android Mirror sigue en la bandeja. Haz doble clic en el ícono para abrirla."));
            _settings.TrayHintShown = true;
            _settings.Save();
        }
    }

    // ---------- Al conectar un teléfono ----------
    private async Task OnDeviceConnectedAsync(AndroidDevice device, bool initialScan)
    {
        var key = await GetDeviceKeyAsync(device.Serial);
        if (key == _profileKey && CurrentProfile is { } current) UiToProfile(current);
        var profile = _settings.GetProfile(key, device.Model);
        _settings.Save();

        if (_session?.IsRunning == true || _promptOpen) return;

        switch (profile.OnConnect)
        {
            case ConnectAction.Auto:
                await SelectDeviceAsync(device);
                Log(Loc.F("▶ Transmisión automática para {0}.", device.Model));
                await StartStreamAsync();
                break;

            case ConnectAction.Ask:
                // Al abrir la app a mano con el teléfono ya conectado no se pregunta (ya estás frente a ella)
                if (initialScan && IsVisible) return;
                _promptOpen = true;
                try
                {
                    var dlg = new ConnectPromptDialog(device.Model);
                    if (dlg.ShowDialog() != true) return;
                    if (dlg.RememberAuto)
                    {
                        profile.OnConnect = ConnectAction.Auto;
                        _settings.Save();
                    }
                    await SelectDeviceAsync(device);
                    if (_profileKey == key) SelectByTag(OnConnectCombo, profile.OnConnect);
                    await StartStreamAsync();
                }
                finally
                {
                    _promptOpen = false;
                }
                break;
        }
    }

    private async Task SelectDeviceAsync(AndroidDevice device)
    {
        var item = _devices.FirstOrDefault(d => d.Serial == device.Serial);
        if (item != null && !ReferenceEquals(DeviceCombo.SelectedItem, item)) DeviceCombo.SelectedItem = item;
        await LoadProfileForSelectedAsync();
    }
}
