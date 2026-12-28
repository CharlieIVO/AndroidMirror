namespace AndroidMirror.Services;

/// <summary>Controles del gamepad virtual. A/B/X/Y indican POSICIÓN: A=abajo, B=derecha, X=izquierda, Y=arriba.</summary>
public enum PadControl
{
    LeftUp, LeftDown, LeftLeft, LeftRight,
    RightUp, RightDown, RightLeft, RightRight,
    DpadUp, DpadDown, DpadLeft, DpadRight,
    A, B, X, Y,
    LB, RB, LT, RT,
    L3, R3,
    Start, Back, Guide,
}

/// <summary>Cómo se presenta el control ante Android (afecta los íconos que muestran los juegos).</summary>
public enum PadIdentity { Xbox, PlayStation }

public sealed record PadPreset(string Id, string Name, PadIdentity Identity,
    IReadOnlyDictionary<PadControl, string> Labels, IReadOnlyDictionary<PadControl, int[]> Keys);

/// <summary>Presets, etiquetas y generación del reporte HID (mismo formato que el gamepad de scrcpy).</summary>
public static class GamepadMapping
{
    // Códigos de tecla virtuales de Windows
    private const int VK_BACK = 0x08, VK_RETURN = 0x0D, VK_SPACE = 0x20, VK_HOME = 0x24;
    private const int VK_LEFT = 0x25, VK_UP = 0x26, VK_RIGHT = 0x27, VK_DOWN = 0x28;
    private const int VK_LSHIFT = 0xA0, VK_RSHIFT = 0xA1, VK_LCONTROL = 0xA2;
    private const int VK_LBUTTON = 0x01, VK_RBUTTON = 0x02, VK_MBUTTON = 0x04;   // botones del ratón
    private static int K(char c) => c;   // letras y números: el VK es el carácter en mayúscula

    public static readonly PadControl[] AllControls = Enum.GetValues<PadControl>();

    // ---------------- Etiquetas ----------------
    private static Dictionary<PadControl, string> BaseLabels(string a, string b, string x, string y,
        string lb, string rb, string lt, string rt, string l3, string r3, string start, string back, string guide) => new()
    {
        [PadControl.LeftUp] = "Stick izq. ↑", [PadControl.LeftDown] = "Stick izq. ↓",
        [PadControl.LeftLeft] = "Stick izq. ←", [PadControl.LeftRight] = "Stick izq. →",
        [PadControl.RightUp] = "Stick der. ↑", [PadControl.RightDown] = "Stick der. ↓",
        [PadControl.RightLeft] = "Stick der. ←", [PadControl.RightRight] = "Stick der. →",
        [PadControl.DpadUp] = "Cruceta ↑", [PadControl.DpadDown] = "Cruceta ↓",
        [PadControl.DpadLeft] = "Cruceta ←", [PadControl.DpadRight] = "Cruceta →",
        [PadControl.A] = a, [PadControl.B] = b, [PadControl.X] = x, [PadControl.Y] = y,
        [PadControl.LB] = lb, [PadControl.RB] = rb, [PadControl.LT] = lt, [PadControl.RT] = rt,
        [PadControl.L3] = l3, [PadControl.R3] = r3,
        [PadControl.Start] = start, [PadControl.Back] = back, [PadControl.Guide] = guide,
    };

    private static readonly Dictionary<PadControl, string> XboxLabels =
        BaseLabels("A", "B", "X", "Y", "LB", "RB", "LT", "RT", "LS (clic)", "RS (clic)", "Menu ☰", "View ⧉", "Xbox ⓧ");
    private static readonly Dictionary<PadControl, string> PsLabels =
        BaseLabels("✕ Cruz", "○ Círculo", "□ Cuadrado", "△ Triángulo", "L1", "R1", "L2", "R2", "L3", "R3", "Options", "Create", "PS");
    private static readonly Dictionary<PadControl, string> NintendoLabels =
        BaseLabels("B (abajo)", "A (derecha)", "Y (izquierda)", "X (arriba)", "L", "R", "ZL", "ZR", "L (clic)", "R (clic)", "+", "−", "Home");

    // ---------------- Teclas por defecto ----------------
    private static Dictionary<PadControl, int[]> DefaultKeys() => new()
    {
        [PadControl.LeftUp] = [K('W')], [PadControl.LeftDown] = [K('S')],
        [PadControl.LeftLeft] = [K('A')], [PadControl.LeftRight] = [K('D')],
        [PadControl.RightUp] = [K('I')], [PadControl.RightDown] = [K('K')],
        [PadControl.RightLeft] = [K('J')], [PadControl.RightRight] = [K('L')],
        [PadControl.DpadUp] = [VK_UP], [PadControl.DpadDown] = [VK_DOWN],
        [PadControl.DpadLeft] = [VK_LEFT], [PadControl.DpadRight] = [VK_RIGHT],
        [PadControl.A] = [VK_SPACE], [PadControl.B] = [K('E')], [PadControl.X] = [K('R')], [PadControl.Y] = [K('F')],
        [PadControl.LB] = [K('Q')], [PadControl.RB] = [K('C')],
        // Gatillos y R3 también con el ratón (clic derecho = apuntar, izquierdo = disparar, central = R3)
        [PadControl.LT] = [VK_LSHIFT, VK_RBUTTON], [PadControl.RT] = [VK_LCONTROL, VK_LBUTTON],
        [PadControl.L3] = [K('X')], [PadControl.R3] = [K('O'), VK_MBUTTON],
        [PadControl.Start] = [VK_RETURN], [PadControl.Back] = [VK_BACK], [PadControl.Guide] = [VK_HOME],
    };

    private static Dictionary<PadControl, int[]> RetroKeys() => new()
    {
        [PadControl.LeftUp] = [VK_UP], [PadControl.LeftDown] = [VK_DOWN],
        [PadControl.LeftLeft] = [VK_LEFT], [PadControl.LeftRight] = [VK_RIGHT],
        [PadControl.RightUp] = [], [PadControl.RightDown] = [], [PadControl.RightLeft] = [], [PadControl.RightRight] = [],
        [PadControl.DpadUp] = [VK_UP], [PadControl.DpadDown] = [VK_DOWN],
        [PadControl.DpadLeft] = [VK_LEFT], [PadControl.DpadRight] = [VK_RIGHT],
        [PadControl.A] = [K('Z')], [PadControl.B] = [K('X')], [PadControl.X] = [K('A')], [PadControl.Y] = [K('S')],
        [PadControl.LB] = [K('Q')], [PadControl.RB] = [K('W')],
        [PadControl.LT] = [K('1')], [PadControl.RT] = [K('2')],
        [PadControl.L3] = [], [PadControl.R3] = [],
        [PadControl.Start] = [VK_RETURN], [PadControl.Back] = [VK_RSHIFT], [PadControl.Guide] = [VK_HOME],
    };

    public static readonly PadPreset[] Presets =
    [
        new("xbox", "Xbox Series", PadIdentity.Xbox, XboxLabels, DefaultKeys()),
        new("playstation", "PlayStation (DualSense)", PadIdentity.PlayStation, PsLabels, DefaultKeys()),
        new("nintendo", "Nintendo Switch", PadIdentity.Xbox, NintendoLabels, DefaultKeys()),
        new("retro", "Retro (flechas)", PadIdentity.Xbox, XboxLabels, RetroKeys()),
    ];

    public static PadPreset GetPreset(string? id) => Presets.FirstOrDefault(p => p.Id == id) ?? Presets[0];

    // ---------------- Identidad ante Android ----------------
    public static (int Vendor, int Product, string Name) IdentityInfo(PadIdentity id) => id switch
    {
        PadIdentity.PlayStation => (0x054C, 0x0CE6, "DualSense Wireless Controller"),
        _ => (0x045E, 0x0B12, "Xbox Wireless Controller"),
    };

    /// <summary>Descriptor HID del gamepad (idéntico al de scrcpy: sticks X/Y + Rx/Ry, gatillos Z/Rz, 16 botones, cruceta).</summary>
    public static readonly byte[] ReportDescriptor =
    [
        0x05, 0x01, 0x09, 0x05, 0xA1, 0x01, 0xA1, 0x00,
        0x05, 0x01, 0x09, 0x30, 0x09, 0x31, 0x09, 0x33, 0x09, 0x34,
        0x15, 0x00, 0x27, 0xFF, 0xFF, 0x00, 0x00, 0x75, 0x10, 0x95, 0x04, 0x81, 0x02,
        0x05, 0x01, 0x09, 0x32, 0x09, 0x35, 0x15, 0x00, 0x26, 0xFF, 0x7F, 0x75, 0x10, 0x95, 0x02, 0x81, 0x02,
        0x05, 0x09, 0x19, 0x01, 0x29, 0x10, 0x15, 0x00, 0x25, 0x01, 0x95, 0x10, 0x75, 0x01, 0x81, 0x02,
        0x05, 0x01, 0x09, 0x39, 0x15, 0x01, 0x25, 0x08, 0x75, 0x04, 0x95, 0x01, 0x81, 0x42,
        0xC0, 0xC0,
    ];

    /// <summary>Genera el reporte HID de 15 bytes a partir de los controles presionados.</summary>
    public static byte[] BuildReport(IReadOnlySet<PadControl> p, PadIdentity identity, (double X, double Y)? rightAnalog = null)
    {
        static int Dir(bool neg, bool pos) => (pos ? 1 : 0) - (neg ? 1 : 0);

        var lx = Dir(p.Contains(PadControl.LeftLeft), p.Contains(PadControl.LeftRight));
        var ly = Dir(p.Contains(PadControl.LeftUp), p.Contains(PadControl.LeftDown));
        var rx = Dir(p.Contains(PadControl.RightLeft), p.Contains(PadControl.RightRight));
        var ry = Dir(p.Contains(PadControl.RightUp), p.Contains(PadControl.RightDown));

        var report = new byte[15];
        WriteStick(report, 0, lx, ly);
        // Si las teclas del stick derecho están presionadas mandan ellas; si no, el ratón (analógico)
        if ((rx != 0 || ry != 0) || rightAnalog is null) WriteStick(report, 4, rx, ry);
        else WriteAnalog(report, 4, rightAnalog.Value.X, rightAnalog.Value.Y);
        var lt = p.Contains(PadControl.LT);
        var rt = p.Contains(PadControl.RT);
        Write16(report, 8, lt ? 32767 : 0);
        Write16(report, 10, rt ? 32767 : 0);

        var ps = identity == PadIdentity.PlayStation;
        int buttons = 0;
        if (p.Contains(PadControl.A)) buttons |= 1 << 0;
        if (p.Contains(PadControl.B)) buttons |= 1 << 1;
        // En PlayStation, Android espera Cuadrado/Triángulo con el orden invertido respecto a Xbox
        if (p.Contains(PadControl.X)) buttons |= ps ? 1 << 4 : 1 << 3;
        if (p.Contains(PadControl.Y)) buttons |= ps ? 1 << 3 : 1 << 4;
        if (p.Contains(PadControl.LB)) buttons |= 1 << 6;
        if (p.Contains(PadControl.RB)) buttons |= 1 << 7;
        if (ps && lt) buttons |= 1 << 8;   // L2/R2 también como botón digital
        if (ps && rt) buttons |= 1 << 9;
        if (p.Contains(PadControl.Back)) buttons |= 1 << 10;
        if (p.Contains(PadControl.Start)) buttons |= 1 << 11;
        if (p.Contains(PadControl.Guide)) buttons |= 1 << 12;
        if (p.Contains(PadControl.L3)) buttons |= 1 << 13;
        if (p.Contains(PadControl.R3)) buttons |= 1 << 14;
        Write16(report, 12, buttons);

        report[14] = Hat(Dir(p.Contains(PadControl.DpadLeft), p.Contains(PadControl.DpadRight)),
                         Dir(p.Contains(PadControl.DpadUp), p.Contains(PadControl.DpadDown)));
        return report;
    }

    private static void WriteStick(byte[] r, int offset, int x, int y)
    {
        var scale = x != 0 && y != 0 ? 0.70710678 : 1.0;   // diagonal: misma inclinación total
        Write16(r, offset, (int)Math.Round(x * 32767 * scale) + 0x8000);
        Write16(r, offset + 2, (int)Math.Round(y * 32767 * scale) + 0x8000);
    }

    private static void WriteAnalog(byte[] r, int offset, double x, double y)
    {
        Write16(r, offset, (int)Math.Round(Math.Clamp(x, -1, 1) * 32767) + 0x8000);
        Write16(r, offset + 2, (int)Math.Round(Math.Clamp(y, -1, 1) * 32767) + 0x8000);
    }

    private static void Write16(byte[] r, int offset, int v)
    {
        r[offset] = (byte)(v & 0xFF);
        r[offset + 1] = (byte)((v >> 8) & 0xFF);
    }

    // 8 1 2 / 7 0 3 / 6 5 4
    private static byte Hat(int x, int y) => (x, y) switch
    {
        (0, -1) => 1, (1, -1) => 2, (1, 0) => 3, (1, 1) => 4,
        (0, 1) => 5, (-1, 1) => 6, (-1, 0) => 7, (-1, -1) => 8,
        _ => 0,
    };
}
