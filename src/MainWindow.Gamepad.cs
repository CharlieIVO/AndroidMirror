using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AndroidMirror.Services;

namespace AndroidMirror;

// Entrada durante la transmisión: modo teclado / gamepad / mapeo táctil, ratón capturado,
// atajos (F11, Ctrl+Alt+H, gamepad, táctil) y perfiles por juego.
public partial class MainWindow
{
    private string _inputMode = "keyboard";       // keyboard | gamepad | touch
    private bool _autoMode;                       // el modo lo activó un perfil de juego
    private bool _inputStarting;
    private ScrcpyControlClient? _control;        // conexión de control (gamepad, toques, apps) en la pantalla destino
    private ScrcpyControlClient? _powerControl;   // en modo escritorio: conexión aparte para la pantalla física
    private VirtualGamepad? _gamepad;
    private TouchMapper? _touch;
    // Los ganchos corren en hilos propios (HookThread): así el ratón/teclado del PC nunca esperan a la interfaz
    private HookThread? _hook;          // teclado: mientras hay transmisión
    private HookThread? _mouseHook;     // ratón: SOLO mientras el ratón está capturado (gamepad/táctil)
    private Dictionary<int, PadControl[]> _keyMap = [];
    private readonly HashSet<int> _heldPadKeys = [];    // se usa con lock (hilo de ganchos + interfaz)
    private readonly HashSet<int> _physicalDown = [];   // solo lo toca el hilo del gancho de teclado
    private volatile IntPtr _streamHwnd;                // ventana de transmisión (leída desde los ganchos)
    private string? _currentGame;                 // paquete de la app en primer plano

    private bool _gamepadMode => _inputMode == "gamepad";
    private PadPreset CurrentPreset => GamepadMapping.GetPreset(CurrentGameProfile?.GamepadPreset ?? _settings.GamepadPreset);
    private GameProfile? CurrentGameProfile =>
        _currentGame != null && _settings.Games.TryGetValue(_currentGame, out var g) ? g : null;

    /// <summary>Teclas efectivas: las del juego abierto (si tiene perfil) o las globales sobre el preset.</summary>
    private Dictionary<PadControl, int[]> EffectiveKeys(bool global = false)
    {
        var keys = CurrentPreset.Keys.ToDictionary(k => k.Key, k => k.Value);
        var custom = !global && CurrentGameProfile?.GamepadKeys is { } gk ? gk : _settings.GamepadKeys;
        if (custom != null)
            foreach (var (name, vks) in custom)
                if (Enum.TryParse<PadControl>(name, out var c)) keys[c] = vks;
        return keys;
    }

    private void RebuildKeyMap()
    {
        _keyMap = EffectiveKeys()
            .SelectMany(kv => kv.Value.Select(vk => (vk, control: kv.Key)))
            .GroupBy(x => x.vk)
            .ToDictionary(g => g.Key, g => g.Select(x => x.control).ToArray());
        UpdateGamepadSummary();
    }

    // =====================================================================
    // Conexión de control (compartida por gamepad, toques, pantalla y apps)
    // =====================================================================
    private async Task<ScrcpyControlClient?> EnsureControlAsync()
    {
        if (_control is { IsConnected: true }) return _control;
        if (_sessionSerial == null) return null;
        if (_control != null) await _control.DisposeAsync();
        _gamepad = null;
        _control = new ScrcpyControlClient(_adb, _sessionSerial, Path.Combine(_toolsDir, "scrcpy-server"), Log)
        {
            DisplayId = TargetDisplayId,
        };
        try
        {
            await _control.ConnectAsync();
            return _control;
        }
        catch (Exception ex)
        {
            Log(Loc.F("No se pudo abrir la conexión de control: {0}", ex.Message));
            await _control.DisposeAsync();
            _control = null;
            return null;
        }
    }

    /// <summary>Conexión para encender/apagar la pantalla física (en modo escritorio la de control apunta a la virtual).</summary>
    private async Task<ScrcpyControlClient?> EnsurePowerControlAsync()
    {
        if (_sessionSerial != null && !_sessionDesktop) return await EnsureControlAsync();
        if (_powerControl is { IsConnected: true }) return _powerControl;
        // (v1.8) sin transmisión: desde una ventana de app también se puede apagar la pantalla del teléfono
        if (StatusSerial is not { } serial) return null;
        _powerControl = new ScrcpyControlClient(_adb, serial, Path.Combine(_toolsDir, "scrcpy-server"), Log);
        try
        {
            await _powerControl.ConnectAsync();
            return _powerControl;
        }
        catch (Exception ex)
        {
            Log(Loc.F("No se pudo abrir la conexión de control: {0}", ex.Message));
            _powerControl = null;
            return null;
        }
    }

    // =====================================================================
    // Ganchos de teclado y ratón (solo mientras hay transmisión)
    // =====================================================================
    // El temporizador del ratón solo corre en modo gamepad/táctil (en modo teclado no hay ningún trabajo extra)
    private readonly DispatcherTimer _mouseTimer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(10) };
    private volatile bool _mouseCaptured;
    private System.Drawing.Point _lockPoint;
    private int _accX, _accY;            // movimiento acumulado (Interlocked: lo suma el hilo del gancho de ratón)
    private double _stickX, _stickY;
    private volatile bool _altHeld;      // Alt presionado (lo actualiza el gancho de teclado)
    private Window? _cursorHider;

    private void EnsureKeyboardHook()
    {
        RebuildKeyMap();
        if (_streamWindow != null) _streamHwnd = _streamWindow.Handle;
        _hook ??= new HookThread(() => new KeyboardHook(OnHookKey), "AndroidMirror teclado");
        if (_mouseTimer.Tag == null)
        {
            _mouseTimer.Tag = true;
            _mouseTimer.Tick += (_, _) => MouseTick();
        }
    }

    private void RemoveKeyboardHook()
    {
        _mouseTimer.Stop();
        SetMouseCaptured(false);
        _hook?.Dispose();
        _hook = null;
        _streamHwnd = IntPtr.Zero;
        lock (_heldPadKeys) _heldPadKeys.Clear();
        _altHeld = false;
    }

    /// <summary>Solo en modo gamepad/táctil se revisa (cada 10 ms) si hay que capturar el ratón.</summary>
    private void UpdateMouseTimer()
    {
        if (_inputMode != "keyboard" && _hook != null) _mouseTimer.Start();
        else
        {
            _mouseTimer.Stop();
            if (_mouseCaptured) SetMouseCaptured(false);
        }
    }

    private bool StreamInFront => _streamHwnd != IntPtr.Zero && KeyboardHook.ForegroundWindow == _streamHwnd;
    private bool AltDown => _altHeld;
    private bool CtrlDown => _physicalDown.Contains(0xA2) || _physicalDown.Contains(0xA3);

    private bool Matches(string hotkey, int vk, char letter) => hotkey switch
    {
        "f9" => vk == 0x78,
        "f10" => vk == 0x79,
        "f12" => vk == 0x7B,
        _ => vk == letter && CtrlDown && AltDown,
    };

    /// <summary>Gancho de teclado (corre en su propio hilo; debe responder rápido).</summary>
    private bool OnHookKey(int vk, bool down)
    {
        if (down) _physicalDown.Add(vk);
        else _physicalDown.Remove(vk);
        _altHeld = _physicalDown.Contains(0xA4) || _physicalDown.Contains(0xA5);

        // (v1.8) Atajos en las ventanas de apps (el teclado lo tiene scrcpy, por eso se atienden aquí)
        if (down && _appHwnds.Length > 0 && vk is 0x77 or 0x7A or 0x70 or 0x1B)
        {
            var fg = KeyboardHook.ForegroundWindow;
            foreach (var (hwnd, session) in _appHwnds)
            {
                if (hwnd != fg) continue;
                var w = session.Window;
                if (vk == 0x77) { Dispatcher.BeginInvoke(w.ToggleImmersive); return true; }        // F8: modo inmersivo
                if (vk == 0x7A) { Dispatcher.BeginInvoke(w.ToggleFullScreen); return true; }        // F11
                if (vk == 0x70) { Dispatcher.BeginInvoke(ShowHelp); return true; }                  // F1
                if (vk == 0x1B && w.IsFullScreen) { Dispatcher.BeginInvoke(w.ToggleFullScreen); return true; }
                return false;
            }
        }

        // (v2.1) Escritorio de una sola ventana: F11 pantalla completa, F1 ayuda, Esc sale de pantalla completa
        if (down && _desktopHwnd != IntPtr.Zero && vk is 0x7A or 0x70 or 0x1B && Array.IndexOf(_deskGroup, KeyboardHook.ForegroundWindow) >= 0)
        {
            if (vk == 0x7A) { Dispatcher.BeginInvoke(() => _shell?.ToggleFullScreen()); return true; }
            if (vk == 0x70) { Dispatcher.BeginInvoke(ShowHelp); return true; }
            if (vk == 0x1B && _shell?.IsFullScreen == true) { Dispatcher.BeginInvoke(() => _shell?.ToggleFullScreen()); return true; }
        }

        if (!StreamInFront) return false;

        if (down)
        {
            // Atajos de la ventana de transmisión
            if (vk == 0x7A) { Dispatcher.BeginInvoke(() => _streamWindow?.ToggleFullScreen()); return true; }                 // F11
            if (vk == 0x77) { Dispatcher.BeginInvoke(() => _streamWindow?.ToggleImmersive()); return true; }                 // F8: modo inmersivo
            if (vk == 0x70) { Dispatcher.BeginInvoke(ShowHelp); return true; }                                               // F1: ayuda
            if (vk == 0x1B && _streamWindow?.IsFullScreen == true) { Dispatcher.BeginInvoke(() => _streamWindow?.ToggleFullScreen()); return true; }
            if (vk == 'H' && CtrlDown && AltDown) { Dispatcher.BeginInvoke(() => _streamWindow?.TogglePanel("all")); return true; }
            if (Matches(_settings.GamepadHotkey, vk, 'G')) { Dispatcher.BeginInvoke(async () => await ToggleGamepadAsync()); return true; }
            if (Matches(_settings.TouchHotkey, vk, 'T')) { Dispatcher.BeginInvoke(async () => await ToggleTouchAsync()); return true; }
        }

        if (_inputMode == "keyboard") return false;   // camino rápido: en modo teclado no se toca nada

        lock (_heldPadKeys)
        {
            if (down && !_heldPadKeys.Contains(vk))
            {
                if (!RouteInput(vk, true)) return false;
                _heldPadKeys.Add(vk);
                return true;
            }
            if (down) return true;   // repetición de una tecla ya consumida

            if (!_heldPadKeys.Remove(vk)) return false;
        }
        RouteInput(vk, false);
        return true;
    }

    /// <summary>Envía una tecla o botón del ratón al gamepad o al mapeo táctil. true = se usó.</summary>
    private bool RouteInput(int vk, bool down)
    {
        if (_inputMode == "gamepad" && _gamepad != null && _keyMap.TryGetValue(vk, out var controls))
        {
            foreach (var c in controls) _gamepad.Set(c, down);
            return true;
        }
        if (_inputMode == "touch" && _touch != null) return _touch.OnInput(vk, down);
        return false;
    }

    private bool WantsMouse =>
        StreamInFront && !AltDown && _editOverlay == null && _streamWindow?.IsActive == true &&
        ((_inputMode == "gamepad" && _gamepad != null && _settings.MouseAim) ||
         (_inputMode == "touch" && _touch != null && (_touch.HasLook || _touch.UsesMouseButtons)));

    /// <summary>Gancho de ratón (corre en su propio hilo y solo existe mientras el ratón está capturado).</summary>
    private bool OnHookMouse(MouseHook.Kind kind, int x, int y, int value, bool down)
    {
        if (!_mouseCaptured || _altHeld || !StreamInFront) return false;   // Alt libera el ratón mientras se mantiene
        switch (kind)
        {
            case MouseHook.Kind.Move:
                Interlocked.Add(ref _accX, x - _lockPoint.X);
                Interlocked.Add(ref _accY, y - _lockPoint.Y);
                return true;   // el cursor no se mueve
            case MouseHook.Kind.Button:
                bool route;
                lock (_heldPadKeys)
                    route = down ? !_heldPadKeys.Contains(value) : _heldPadKeys.Remove(value);
                if (route && RouteInput(value, down) && down)
                    lock (_heldPadKeys) _heldPadKeys.Add(value);
                return true;
            default:
                return true;   // la rueda no llega al teléfono mientras está capturado
        }
    }

    private void MouseTick()
    {
        var want = WantsMouse;
        if (want != _mouseCaptured) SetMouseCaptured(want);
        if (!_mouseCaptured) return;

        double dx = Interlocked.Exchange(ref _accX, 0);
        double dy = Interlocked.Exchange(ref _accY, 0) * (_settings.MouseInvertY ? -1 : 1);

        if (_inputMode == "touch")
        {
            if (dx != 0 || dy != 0) _touch?.OnMouseDelta(dx, dy);
            return;
        }

        // Ratón → stick derecho: velocidad del ratón = inclinación (con suavizado y sin zona muerta)
        double Target(double d) => Math.Clamp(d * _settings.MouseSensitivity / 14.0, -1, 1);
        _stickX = _stickX * 0.45 + Target(dx) * 0.55;
        _stickY = _stickY * 0.45 + Target(dy) * 0.55;
        static double AntiDeadzone(double v) => Math.Abs(v) < 0.02 ? 0 : Math.Sign(v) * (0.18 + 0.82 * Math.Abs(v));
        var sx = AntiDeadzone(_stickX);
        var sy = AntiDeadzone(_stickY);
        _gamepad?.SetRightStick(sx == 0 && sy == 0 ? null : (sx, sy));
    }

    private void SetMouseCaptured(bool on)
    {
        _mouseCaptured = false;
        Interlocked.Exchange(ref _accX, 0);
        Interlocked.Exchange(ref _accY, 0);
        _stickX = _stickY = 0;
        if (on && _streamWindow != null)
        {
            var c = _streamWindow.ScreenCenter();
            _lockPoint = new System.Drawing.Point((int)c.X, (int)c.Y);
            MouseHook.SetCursor(_lockPoint.X, _lockPoint.Y);
            ShowCursorHider(c);
            // El gancho de ratón solo se instala ahora (y en su propio hilo)
            _mouseHook ??= new HookThread(() => new MouseHook(OnHookMouse), "AndroidMirror ratón");
            _mouseCaptured = true;
        }
        else
        {
            _mouseHook?.Dispose();
            _mouseHook = null;
            _cursorHider?.Hide();
            _gamepad?.SetRightStick(null);
        }
    }

    /// <summary>Ventanita invisible bajo el cursor fijo: oculta la flecha mientras el ratón está capturado.</summary>
    private void ShowCursorHider(Point physicalCenter)
    {
        if (_cursorHider == null)
        {
            _cursorHider = new Window
            {
                WindowStyle = WindowStyle.None, AllowsTransparency = true, ResizeMode = ResizeMode.NoResize,
                Background = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromArgb(1, 0, 0, 0)),
                Width = 64, Height = 64, ShowInTaskbar = false, ShowActivated = false, Topmost = true,
                Cursor = System.Windows.Input.Cursors.None, Owner = _streamWindow,
            };
        }
        var m = PresentationSource.FromVisual(_streamWindow!)?.CompositionTarget?.TransformFromDevice ?? System.Windows.Media.Matrix.Identity;
        var p = m.Transform(physicalCenter);
        _cursorHider.Left = p.X - 32;
        _cursorHider.Top = p.Y - 32;
        if (!_cursorHider.IsVisible) _cursorHider.Show();
    }

    // =====================================================================
    // Modos de entrada
    // =====================================================================
    private void SetInputMode(string mode, bool auto = false)
    {
        if (_inputMode == mode) return;
        _gamepad?.ReleaseAll();
        _touch?.ReleaseAll();
        lock (_heldPadKeys) _heldPadKeys.Clear();
        _inputMode = mode;
        _autoMode = auto && mode != "keyboard";
        _streamWindow?.SetInputMode(mode);
        UpdateMouseTimer();
        UpdateHintOverlay();
        _streamWindow?.FocusScreen();
    }

    private async Task ToggleGamepadAsync()
    {
        if (_session?.IsRunning != true || _sessionSerial == null)
        {
            Log(Loc.T("Inicia la transmisión para usar el gamepad."));
            return;
        }
        if (_inputStarting) return;
        if (_inputMode == "gamepad")
        {
            SetInputMode("keyboard");
            Log(Loc.T("⌨ Modo teclado."));
            _streamWindow?.ShowToast(Loc.T("⌨ Modo teclado"));
            return;
        }

        _inputStarting = true;
        try
        {
            var client = await EnsureControlAsync();
            if (client == null) return;
            if (_gamepad == null || _gamepad.Identity != CurrentPreset.Identity || !_gamepad.IsConnected)
            {
                _gamepad?.Destroy();
                Log(Loc.T("Creando el control virtual en el teléfono…"));
                _gamepad = VirtualGamepad.Create(client, CurrentPreset.Identity);
            }
        }
        finally
        {
            _inputStarting = false;
        }
        RebuildKeyMap();
        SetInputMode("gamepad");
        var msg = Loc.F("🎮 Modo gamepad ({0}). Atajo para volver al teclado: {1}", CurrentPreset.Name, HotkeyLabel());
        Log(msg);
        _streamWindow?.ShowToast(Loc.T("🎮 Modo gamepad") + (_settings.MouseAim ? " · " + Loc.T("Alt libera el ratón") : ""));
    }

    private async Task ToggleTouchAsync()
    {
        if (_session?.IsRunning != true || _sessionSerial == null) return;
        if (_inputMode == "touch")
        {
            SetInputMode("keyboard");
            _streamWindow?.ShowToast(Loc.T("⌨ Modo teclado"));
            return;
        }
        await RefreshForegroundAppAsync();
        if (CurrentGameProfile is not { Touch.Count: > 0 })
        {
            // Aún no hay mapeo para esta app: se abre el editor
            await OpenTouchEditorAsync();
            return;
        }
        if (!await StartTouchMapperAsync()) return;
        SetInputMode("touch");
        _streamWindow?.ShowToast(Loc.F("🎯 Mapeo táctil · {0}", CurrentGameProfile!.AppName));
    }

    private async Task<bool> StartTouchMapperAsync()
    {
        var client = await EnsureControlAsync();
        if (client == null || CurrentGameProfile == null) return false;
        var size = await PhoneSizeAsync();
        if (size == null) return false;
        _touch?.ReleaseAll();
        _touch = new TouchMapper(client, CurrentGameProfile.Touch, size.Value.W, size.Value.H);
        return true;
    }

    private async Task<(int W, int H)?> PhoneSizeAsync()
    {
        if (_sessionDesktop) return DesktopSize();
        return _sessionSerial == null ? null : await _adb.GetCurrentSizeAsync(_sessionSerial);
    }

    /// <summary>Al terminar la transmisión: modo teclado y cierre de las conexiones de control.</summary>
    private async Task StopInputModesAsync()
    {
        _inputMode = "keyboard";
        _autoMode = false;
        UpdateMouseTimer();
        lock (_heldPadKeys) _heldPadKeys.Clear();
        _touch = null;
        CloseOverlays();
        _gamepad?.Destroy();
        _gamepad = null;
        _screenOff = false;
        var c = _control;
        var p = _powerControl;
        _control = _powerControl = null;
        if (c != null) await c.DisposeAsync();
        if (p != null) await p.DisposeAsync();
        _currentGame = null;
    }

    private string HotkeyLabel() =>
        (GamepadHotkeyCombo.Items.OfType<ComboBoxItem>().FirstOrDefault(i => i.Tag as string == _settings.GamepadHotkey)?.Content as string)
        ?? "Ctrl + Alt + G";

    // =====================================================================
    // Mapeo táctil: guías y editor
    // =====================================================================
    private TouchOverlay? _hintOverlay, _editOverlay;

    private void UpdateHintOverlay()
    {
        var want = _inputMode == "touch" && _settings.TouchShowHints && CurrentGameProfile is { Touch.Count: > 0 } && _editOverlay == null;
        if (!want)
        {
            _hintOverlay?.Close();
            _hintOverlay = null;
            return;
        }
        _hintOverlay?.Close();
        _hintOverlay = new TouchOverlay(_streamWindow!, CurrentGameProfile!.Touch, editing: false, CurrentGameProfile.AppName, false);
        _hintOverlay.Show();
        _ = RepositionOverlaysAsync();
    }

    private async Task RepositionOverlaysAsync()
    {
        if (_streamWindow == null || (_hintOverlay == null && _editOverlay == null)) return;
        var size = await PhoneSizeAsync();
        if (size == null) return;
        _touch?.SetSize(size.Value.W, size.Value.H);
        var rect = _streamWindow.VideoRect(size.Value.W, size.Value.H);
        _hintOverlay?.PlaceOver(rect);
        _editOverlay?.PlaceOver(rect);
    }

    private void CloseOverlays()
    {
        _hintOverlay?.Close();
        _hintOverlay = null;
        _editOverlay?.Close();
        _editOverlay = null;
    }

    private async Task OpenTouchEditorAsync()
    {
        if (_streamWindow == null || _sessionSerial == null || _editOverlay != null) return;
        await RefreshForegroundAppAsync();
        if (_currentGame == null)
        {
            Log(Loc.T("No se pudo saber qué app está abierta en el teléfono."));
            return;
        }
        var profile = CurrentGameProfile;
        var name = profile?.AppName ?? await AppNameAsync(_currentGame);
        _touch?.ReleaseAll();
        _hintOverlay?.Close();
        _hintOverlay = null;

        var editor = new TouchOverlay(_streamWindow, profile?.Touch ?? [], editing: true, name, profile?.Mode == "touch");
        _editOverlay = editor;
        editor.SaveRequested += () =>
        {
            var p = profile ?? new GameProfile { AppName = name };
            p.Touch = editor.Controls;
            if (editor.AutoActivate) p.Mode = "touch";
            else if (p.Mode == "touch") p.Mode = "none";
            _settings.Games[_currentGame!] = p;
            _settings.Save();
            Log(Loc.F("🎯 Mapeo táctil guardado para {0} ({1} controles).", name, p.Touch.Count));
            CloseEditor();
            RefreshGamesUi();
            _ = Dispatcher.InvokeAsync(async () =>
            {
                if (p.Touch.Count > 0 && await StartTouchMapperAsync()) SetInputMode("touch");
                else if (_inputMode == "touch") SetInputMode("keyboard");
                UpdateHintOverlay();
            });
        };
        editor.CancelRequested += () =>
        {
            CloseEditor();
            UpdateHintOverlay();
        };
        editor.Show();
        await RepositionOverlaysAsync();
        editor.Activate();

        void CloseEditor()
        {
            editor.Close();
            _editOverlay = null;
            _streamWindow?.Activate();
            _streamWindow?.FocusScreen();
        }
    }

    // =====================================================================
    // Perfiles por juego (app en primer plano)
    // =====================================================================
    private readonly DispatcherTimer _gameTimer = new() { Interval = TimeSpan.FromSeconds(2.5) };
    private bool _gamePolling;

    private void StartGameDetection()
    {
        if (_gameTimer.Tag == null)
        {
            _gameTimer.Tag = true;
            _gameTimer.Tick += async (_, _) =>
            {
                if (_gamePolling || _session?.IsRunning != true) return;
                _gamePolling = true;
                try { await RefreshForegroundAppAsync(); }
                catch { /* ignorar */ }
                finally { _gamePolling = false; }
            };
        }
        _gameTimer.Start();
    }

    private async Task RefreshForegroundAppAsync()
    {
        if (_sessionSerial == null) return;
        var pkg = await _adb.GetForegroundPackageAsync(_sessionSerial);
        if (pkg == null || pkg == _currentGame) return;
        _currentGame = pkg;
        await OnForegroundAppChangedAsync();
    }

    private async Task OnForegroundAppChangedAsync()
    {
        RebuildKeyMap();
        var p = CurrentGameProfile;
        if (_inputMode == "touch")
        {
            if (p is { Touch.Count: > 0 }) await StartTouchMapperAsync();
            else SetInputMode("keyboard");
        }
        if (p != null && _inputMode == "keyboard" && _editOverlay == null)
        {
            if (p.Mode == "gamepad") { await ToggleGamepadAsync(); _autoMode = true; }
            else if (p.Mode == "touch" && p.Touch.Count > 0 && await StartTouchMapperAsync())
            {
                SetInputMode("touch", auto: true);
                _streamWindow?.ShowToast(Loc.F("🎯 Mapeo táctil · {0}", p.AppName));
            }
        }
        else if (p == null && _autoMode)
        {
            SetInputMode("keyboard");   // se salió del juego que activó el modo
        }
        UpdateHintOverlay();
    }

    private readonly Dictionary<string, List<PhoneApp>> _appsCache = [];

    private async Task<string> AppNameAsync(string package)
    {
        if (_sessionSerial != null && _appsCache.TryGetValue(_sessionSerial, out var apps) &&
            apps.FirstOrDefault(a => a.Package == package) is { } app)
            return app.Name;
        await Task.CompletedTask;
        return package;
    }

    // =====================================================================
    // Configuración (página "Juegos y gamepad")
    // =====================================================================
    private void LoadGamepadPrefsToUi()
    {
        SelectByTag(GamepadPresetCombo, _settings.GamepadPreset);
        SelectByTag(GamepadHotkeyCombo, _settings.GamepadHotkey);
        SelectByTag(TouchHotkeyCombo, _settings.TouchHotkey);
        TouchHintsCheck.IsChecked = _settings.TouchShowHints;
        MouseAimCheck.IsChecked = _settings.MouseAim;
        MouseInvertCheck.IsChecked = _settings.MouseInvertY;
        MouseSensSlider.Value = _settings.MouseSensitivity;
        RebuildKeyMap();
        RefreshGamesUi();
    }

    private async void GamepadPreset_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingPrefs || _applyingLanguage || GamepadPresetCombo.SelectedItem is not ComboBoxItem { Tag: string id }) return;
        if (id == _settings.GamepadPreset) return;
        _settings.GamepadPreset = id;
        _settings.Save();
        RebuildKeyMap();
        // Si cambia la identidad (Xbox ↔ PlayStation) con el gamepad activo, se vuelve a crear
        if (_inputMode == "gamepad" && _gamepad != null && _gamepad.Identity != CurrentPreset.Identity)
        {
            SetInputMode("keyboard");
            await ToggleGamepadAsync();
        }
    }

    private void GamepadHotkey_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingPrefs || _applyingLanguage || GamepadHotkeyCombo.SelectedItem is not ComboBoxItem { Tag: string hk }) return;
        _settings.GamepadHotkey = hk;
        _settings.Save();
    }

    private void TouchPref_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingPrefs || _applyingLanguage || TouchHotkeyCombo == null || TouchHintsCheck == null) return;
        if (TouchHotkeyCombo.SelectedItem is ComboBoxItem { Tag: string hk }) _settings.TouchHotkey = hk;
        _settings.TouchShowHints = TouchHintsCheck.IsChecked == true;
        _settings.Save();
        UpdateHintOverlay();
    }

    private void MousePref_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingPrefs || MouseAimCheck == null || MouseInvertCheck == null) return;
        _settings.MouseAim = MouseAimCheck.IsChecked == true;
        _settings.MouseInvertY = MouseInvertCheck.IsChecked == true;
        _settings.Save();
    }

    private void MouseSens_Changed(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_loadingPrefs || !IsLoaded) return;
        _settings.MouseSensitivity = Math.Round(e.NewValue, 1);
        _settings.Save();
    }

    private void ConfigureGamepad_Click(object sender, RoutedEventArgs e)
    {
        var preset = GamepadMapping.GetPreset(_settings.GamepadPreset);
        var dlg = new GamepadWindow(preset, EffectiveKeys(global: true)) { Owner = IsVisible ? this : null };
        if (dlg.ShowDialog() != true) return;

        // Solo se guardan las teclas distintas a las del preset
        var custom = dlg.Result
            .Where(kv => !preset.Keys.TryGetValue(kv.Key, out var def) || !def.SequenceEqual(kv.Value))
            .ToDictionary(kv => kv.Key.ToString(), kv => kv.Value);
        _settings.GamepadKeys = custom.Count == 0 ? null : custom;
        _settings.Save();
        RebuildKeyMap();
        Log(Loc.T("🎮 Teclas del gamepad guardadas."));
    }

    /// <summary>Teclas del gamepad solo para el juego abierto en el teléfono.</summary>
    private async void GamepadForGame_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetReadySerial(out var serial)) return;
        var pkg = _sessionSerial == serial ? _currentGame : null;
        pkg ??= await _adb.GetForegroundPackageAsync(serial);
        if (pkg == null) { Log(Loc.T("No se pudo saber qué app está abierta en el teléfono.")); return; }
        var profile = _settings.Games.TryGetValue(pkg, out var g) ? g : new GameProfile { AppName = await AppNameAsync(pkg) };
        var preset = GamepadMapping.GetPreset(profile.GamepadPreset ?? _settings.GamepadPreset);
        var current = preset.Keys.ToDictionary(k => k.Key, k => k.Value);
        foreach (var (name, vks) in profile.GamepadKeys ?? _settings.GamepadKeys ?? [])
            if (Enum.TryParse<PadControl>(name, out var c)) current[c] = vks;

        var dlg = new GamepadWindow(preset, current) { Owner = IsVisible ? this : null, Title = Loc.F("Teclas del gamepad · {0}", profile.AppName) };
        if (dlg.ShowDialog() != true) return;
        profile.GamepadKeys = dlg.Result.ToDictionary(kv => kv.Key.ToString(), kv => kv.Value);
        if (profile.Mode == "none") profile.Mode = "gamepad";
        _settings.Games[pkg] = profile;
        _settings.Save();
        RebuildKeyMap();
        RefreshGamesUi();
        Log(Loc.F("🎮 Teclas del gamepad guardadas para {0}.", profile.AppName));
    }

    /// <summary>Lista de perfiles por juego en la configuración.</summary>
    private void RefreshGamesUi()
    {
        if (GamesPanel == null) return;
        GamesPanel.Children.Clear();
        GamesEmptyText.Visibility = _settings.Games.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (pkg, profile) in _settings.Games.OrderBy(g => g.Value.AppName))
        {
            var row = new DockPanel { Margin = new Thickness(0, 4, 0, 4) };
            var delete = new Button { Content = Loc.T("Borrar"), Style = (Style)FindResource("LinkButton"), Margin = new Thickness(8, 0, 0, 0) };
            delete.Click += (_, _) =>
            {
                _settings.Games.Remove(pkg);
                _settings.Save();
                RefreshGamesUi();
                RebuildKeyMap();
            };
            DockPanel.SetDock(delete, Dock.Right);
            var mode = new ComboBox { Width = 200 };
            foreach (var (tag, text) in new[] { ("none", "No activar nada"), ("gamepad", "Activar gamepad"), ("touch", "Activar mapeo táctil") })
                mode.Items.Add(new ComboBoxItem { Content = Loc.T(text), Tag = tag });
            SelectByTag(mode, profile.Mode);
            mode.SelectionChanged += (_, _) =>
            {
                if (mode.SelectedItem is ComboBoxItem { Tag: string t }) { profile.Mode = t; _settings.Save(); }
            };
            DockPanel.SetDock(mode, Dock.Right);
            var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            texts.Children.Add(new TextBlock { Text = profile.AppName });
            texts.Children.Add(new TextBlock
            {
                Text = $"{pkg} · " + Loc.F("{0} controles táctiles", profile.Touch.Count) +
                       (profile.GamepadKeys != null ? " · " + Loc.T("teclas de gamepad propias") : ""),
                Style = (Style)FindResource("Muted"),
            });
            row.Children.Add(delete);
            row.Children.Add(mode);
            row.Children.Add(texts);
            if (GamesPanel.Children.Count > 0) GamesPanel.Children.Add(new Border { Style = (Style)FindResource("RowSeparator") });
            GamesPanel.Children.Add(row);
        }
    }

    private void UpdateGamepadSummary()
    {
        if (GamepadSummaryText == null) return;
        var keys = EffectiveKeys(global: true);
        string Name(PadControl c) => keys.TryGetValue(c, out var v) && v.Length > 0 ? GamepadWindow.KeyName(v[0]) : "—";
        var labels = GamepadMapping.GetPreset(_settings.GamepadPreset).Labels;
        GamepadSummaryText.Text =
            $"{Loc.T("Stick izq.")}: {Name(PadControl.LeftUp)} {Name(PadControl.LeftLeft)} {Name(PadControl.LeftDown)} {Name(PadControl.LeftRight)}  ·  " +
            $"{labels[PadControl.A]}: {Name(PadControl.A)}  ·  {labels[PadControl.B]}: {Name(PadControl.B)}" +
            (_settings.GamepadKeys != null ? "  ·  " + Loc.T("(teclas personalizadas)") : "");
    }
}
