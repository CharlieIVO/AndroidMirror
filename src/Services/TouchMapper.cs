namespace AndroidMirror.Services;

/// <summary>
/// Convierte teclas / botones del ratón / movimiento del ratón en toques multitáctiles en el teléfono,
/// según los controles de un perfil de juego:
///   - button:   tecla presionada = dedo abajo en ese punto; soltada = dedo arriba.
///   - joystick: 4 teclas mueven un dedo desde el centro hacia la dirección (como el joystick en pantalla).
///   - look:     el ratón arrastra un dedo (cámara de juegos de disparos); se recentra al llegar al borde.
/// </summary>
public sealed class TouchMapper
{
    private const long PointerBase = 40;   // ids propios (scrcpy usa -1 ratón, -2 dedo genérico)

    private readonly ScrcpyControlClient _client;
    private readonly List<TouchControl> _controls;
    private readonly HashSet<int> _down = [];               // índices de botones con dedo abajo
    private readonly Dictionary<int, HashSet<int>> _joyDirs = [];   // índice joystick → direcciones presionadas (0..3)
    private (double X, double Y)? _lookFinger;
    private int _lookIndex = -1;

    public int Width { get; private set; }
    public int Height { get; private set; }
    public bool HasLook => _lookIndex >= 0;

    public TouchMapper(ScrcpyControlClient client, List<TouchControl> controls, int width, int height)
    {
        _client = client;
        _controls = controls;
        _lookIndex = controls.FindIndex(c => c.Type == "look");
        SetSize(width, height);
    }

    public void SetSize(int width, int height)
    {
        lock (_sync)
        {
            if (width == Width && height == Height) return;
            ReleaseAllCore();
            Width = width;
            Height = height;
        }
    }

    /// <summary>¿Este VK lo usa algún control? (para decidir si se consume la tecla).</summary>
    public bool Uses(int vk) => _controls.Any(c => c.Key == vk || c.Keys.Contains(vk));

    /// <summary>¿Algún control usa botones del ratón? (entonces el ratón se captura).</summary>
    public bool UsesMouseButtons => _controls.Any(c => c.Type == "button" && c.Key is >= 1 and <= 6);

    private double Short => Math.Min(Width, Height);

    private void Touch(int action, int index, double x, double y) =>
        _client.InjectTouch(action, PointerBase + index,
            (int)Math.Clamp(Math.Round(x), 0, Width - 1), (int)Math.Clamp(Math.Round(y), 0, Height - 1), Width, Height);

    // Se usa desde el hilo de los ganchos (teclado/ratón) y desde la interfaz: todo pasa por este candado
    private readonly object _sync = new();

    /// <summary>Tecla o botón del ratón. Devuelve true si algún control lo usa.</summary>
    public bool OnInput(int vk, bool down)
    {
        lock (_sync) return OnInputCore(vk, down);
    }

    public void OnMouseDelta(double dx, double dy)
    {
        lock (_sync) OnMouseDeltaCore(dx, dy);
    }

    public void ReleaseAll()
    {
        lock (_sync) ReleaseAllCore();
    }

    private bool OnInputCore(int vk, bool down)
    {
        if (Width <= 0) return false;
        var used = false;
        for (var i = 0; i < _controls.Count; i++)
        {
            var c = _controls[i];
            if (c.Type == "button" && c.Key == vk)
            {
                used = true;
                if (down && _down.Add(i)) Touch(0, i, c.X * Width, c.Y * Height);
                else if (!down && _down.Remove(i)) Touch(1, i, c.X * Width, c.Y * Height);
            }
            else if (c.Type == "joystick" && c.Keys.Length == 4 && Array.IndexOf(c.Keys, vk) is var dir and >= 0)
            {
                used = true;
                UpdateJoystick(i, c, dir, down);
            }
        }
        return used;
    }

    private void UpdateJoystick(int index, TouchControl c, int dir, bool down)
    {
        if (!_joyDirs.TryGetValue(index, out var dirs)) _joyDirs[index] = dirs = [];
        var wasActive = dirs.Count > 0;
        if (down) dirs.Add(dir); else dirs.Remove(dir);

        var cx = c.X * Width;
        var cy = c.Y * Height;
        if (dirs.Count == 0)
        {
            if (wasActive) Touch(1, index, cx, cy);
            return;
        }
        double dx = (dirs.Contains(3) ? 1 : 0) - (dirs.Contains(2) ? 1 : 0);
        double dy = (dirs.Contains(1) ? 1 : 0) - (dirs.Contains(0) ? 1 : 0);
        var len = Math.Sqrt(dx * dx + dy * dy);
        var r = c.Radius * Short;
        var tx = len > 0 ? cx + dx / len * r : cx;
        var ty = len > 0 ? cy + dy / len * r : cy;
        if (!wasActive)
        {
            Touch(0, index, cx, cy);
            // pequeño paso intermedio para que el juego reconozca el arrastre
            Touch(2, index, (cx + tx) / 2, (cy + ty) / 2);
        }
        Touch(2, index, tx, ty);
    }

    /// <summary>Movimiento relativo del ratón (píxeles de la PC) para el control de cámara.</summary>
    private void OnMouseDeltaCore(double dx, double dy)
    {
        if (_lookIndex < 0 || Width <= 0) return;
        var c = _controls[_lookIndex];
        var cx = c.X * Width;
        var cy = c.Y * Height;
        var r = c.Radius * Short;
        if (_lookFinger is null)
        {
            _lookFinger = (cx, cy);
            Touch(0, _lookIndex, cx, cy);
        }
        var (fx, fy) = _lookFinger.Value;
        fx += dx * c.Sensitivity * 1.5;
        fy += dy * c.Sensitivity * 1.5;
        if (Math.Abs(fx - cx) > r || Math.Abs(fy - cy) > r)
        {
            // llegó al borde del área: se levanta el dedo y se vuelve a apoyar en el centro
            Touch(1, _lookIndex, _lookFinger.Value.X, _lookFinger.Value.Y);
            _lookFinger = (cx, cy);
            Touch(0, _lookIndex, cx, cy);
            return;
        }
        _lookFinger = (fx, fy);
        Touch(2, _lookIndex, fx, fy);
    }

    private void ReleaseAllCore()
    {
        if (Width <= 0) return;
        foreach (var i in _down.ToList()) Touch(1, i, _controls[i].X * Width, _controls[i].Y * Height);
        _down.Clear();
        foreach (var (i, dirs) in _joyDirs)
            if (dirs.Count > 0) Touch(1, i, _controls[i].X * Width, _controls[i].Y * Height);
        _joyDirs.Clear();
        if (_lookFinger is { } f) Touch(1, _lookIndex, f.X, f.Y);
        _lookFinger = null;
    }
}
