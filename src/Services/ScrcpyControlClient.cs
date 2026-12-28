using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;

namespace AndroidMirror.Services;

/// <summary>
/// Segunda sesión de scrcpy-server (solo control, sin video ni audio) usada para crear dispositivos
/// UHID en el teléfono, p. ej. el gamepad virtual. Usa el protocolo de control oficial de scrcpy 5.1:
///   UHID_CREATE (12): [type][id:u16][vendor:u16][product:u16][nameLen:u8][name][descLen:u16][desc]
///   UHID_INPUT  (13): [type][id:u16][len:u16][data]
///   UHID_DESTROY(14): [type][id:u16]          (enteros en big-endian)
/// </summary>
public sealed class ScrcpyControlClient : IAsyncDisposable
{
    private const string ServerVersion = "5.1";
    private const string DevicePath = "/data/local/tmp/androidmirror-server.jar";
    private const byte TypeUhidCreate = 12, TypeUhidInput = 13, TypeUhidDestroy = 14;
    private const byte TypeInjectKeycode = 0, TypeInjectTouch = 2, TypeSetDisplayPower = 10, TypeStartApp = 16;

    /// <summary>Pantalla destino de toques y teclas (0 = pantalla del teléfono; otra = pantalla virtual del modo escritorio).</summary>
    public int DisplayId { get; init; }

    private readonly AdbService _adb;
    private readonly string _serial;
    private readonly string _serverFile;
    private readonly Action<string>? _log;
    private readonly Channel<byte[]> _queue = Channel.CreateUnbounded<byte[]>(new UnboundedChannelOptions { SingleReader = true });

    private Process? _server;
    private TcpClient? _tcp;
    private NetworkStream? _stream;
    private int _port;
    private Task? _writer, _reader;

    public bool IsConnected => _tcp?.Connected == true && _server is { HasExited: false };

    public ScrcpyControlClient(AdbService adb, string serial, string serverFile, Action<string>? log = null)
    {
        _adb = adb;
        _serial = serial;
        _serverFile = serverFile;
        _log = log;
    }

    public async Task ConnectAsync(CancellationToken ct = default)
    {
        var scid = Random.Shared.Next(1, int.MaxValue).ToString("x8");

        var push = await _adb.RunAsync(30_000, "-s", _serial, "push", _serverFile, DevicePath);
        if (!push.Ok) throw new IOException("push: " + push.Output);

        _port = FreeTcpPort();
        var fwd = await _adb.RunAsync("-s", _serial, "forward", $"tcp:{_port}", $"localabstract:scrcpy_{scid}");
        if (!fwd.Ok) throw new IOException("forward: " + fwd.Output);

        var psi = new ProcessStartInfo(_adb.AdbPath)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "-s", _serial, "shell",
                     $"CLASSPATH={DevicePath} app_process / com.genymobile.scrcpy.Server {ServerVersion} " +
                     $"scid={scid} log_level=info video=false audio=false control=true tunnel_forward=true display_id={DisplayId} " +
                     // cleanup=true: si la pantalla se apagó con SetDisplayPower, scrcpy la vuelve a encender al terminar
                     "send_device_meta=false send_dummy_byte=true cleanup=true power_on=false clipboard_autosync=false" })
            psi.ArgumentList.Add(a);
        _server = Process.Start(psi)!;
        ChildProcessJob.Add(_server);
        _server.OutputDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _log?.Invoke("control: " + e.Data); };
        _server.ErrorDataReceived += (_, e) => { if (!string.IsNullOrWhiteSpace(e.Data)) _log?.Invoke("control: " + e.Data); };
        _server.BeginOutputReadLine();
        _server.BeginErrorReadLine();

        // Con "adb forward" la conexión TCP se acepta aunque el servidor aún no escuche:
        // se confirma leyendo el byte de prueba (send_dummy_byte) y se reintenta si llega EOF.
        for (var attempt = 0; attempt < 60; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            if (_server.HasExited) throw new IOException("scrcpy-server terminó al iniciar.");
            var tcp = new TcpClient { NoDelay = true };
            try
            {
                await tcp.ConnectAsync(IPAddress.Loopback, _port, ct);
                var stream = tcp.GetStream();
                var buf = new byte[1];
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(1500);
                var n = await stream.ReadAsync(buf, timeout.Token);
                if (n == 1)
                {
                    _tcp = tcp;
                    _stream = stream;
                    _writer = Task.Run(WriteLoopAsync);
                    _reader = Task.Run(ReadLoopAsync);
                    return;
                }
            }
            catch (Exception) when (!ct.IsCancellationRequested) { /* reintentar */ }
            tcp.Dispose();
            await Task.Delay(150, ct);
        }
        throw new IOException("No se pudo conectar con scrcpy-server.");
    }

    private static int FreeTcpPort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            await foreach (var msg in _queue.Reader.ReadAllAsync())
                await _stream!.WriteAsync(msg);
        }
        catch (Exception ex) { _log?.Invoke("gamepad: " + ex.Message); }
    }

    private async Task ReadLoopAsync()
    {
        // Se descartan los mensajes del dispositivo (salidas UHID, portapapeles)
        var buf = new byte[4096];
        try { while (await _stream!.ReadAsync(buf) > 0) { } }
        catch { /* conexión cerrada */ }
    }

    private void Enqueue(byte[] msg) => _queue.Writer.TryWrite(msg);

    private static void PutU16(List<byte> b, int v) { b.Add((byte)(v >> 8)); b.Add((byte)v); }

    public void UhidCreate(int id, int vendor, int product, string name, byte[] descriptor)
    {
        var b = new List<byte> { TypeUhidCreate };
        PutU16(b, id);
        PutU16(b, vendor);
        PutU16(b, product);
        var nameBytes = Encoding.UTF8.GetBytes(name);
        if (nameBytes.Length > 127) nameBytes = nameBytes[..127];
        b.Add((byte)nameBytes.Length);
        b.AddRange(nameBytes);
        PutU16(b, descriptor.Length);
        b.AddRange(descriptor);
        Enqueue(b.ToArray());
    }

    public void UhidInput(int id, byte[] data)
    {
        var b = new List<byte>(5 + data.Length) { TypeUhidInput };
        PutU16(b, id);
        PutU16(b, data.Length);
        b.AddRange(data);
        Enqueue(b.ToArray());
    }

    public void UhidDestroy(int id)
    {
        var b = new List<byte> { TypeUhidDestroy };
        PutU16(b, id);
        Enqueue(b.ToArray());
    }

    private static void PutI32(List<byte> b, int v) { b.Add((byte)(v >> 24)); b.Add((byte)(v >> 16)); b.Add((byte)(v >> 8)); b.Add((byte)v); }

    private static void PutI64(List<byte> b, long v) { PutI32(b, (int)(v >> 32)); PutI32(b, (int)v); }

    /// <summary>Toque de un dedo virtual (action: 0 abajo, 1 arriba, 2 mover). x/y en píxeles de la pantalla del teléfono.</summary>
    public void InjectTouch(int action, long pointerId, int x, int y, int screenWidth, int screenHeight)
    {
        var b = new List<byte>(32) { TypeInjectTouch, (byte)action };
        PutI64(b, pointerId);
        PutI32(b, x);
        PutI32(b, y);
        PutU16(b, screenWidth);
        PutU16(b, screenHeight);
        PutU16(b, action == 1 ? 0 : 0xFFFF);   // presión
        PutI32(b, 0);                          // actionButton
        PutI32(b, 0);                          // buttons
        Enqueue(b.ToArray());
    }

    /// <summary>Encender/apagar la pantalla física sin bloquear ni detener la transmisión.</summary>
    public void SetDisplayPower(bool on) => Enqueue([TypeSetDisplayPower, (byte)(on ? 1 : 0)]);

    /// <summary>Abrir una app por su paquete (en la pantalla destino).</summary>
    public void StartApp(string package)
    {
        var name = Encoding.UTF8.GetBytes(package);
        var b = new List<byte> { TypeStartApp, (byte)Math.Min(255, name.Length) };
        b.AddRange(name.Take(255));
        Enqueue(b.ToArray());
    }

    /// <summary>Pulsar y soltar una tecla de Android (KEYCODE_*) en la pantalla destino.</summary>
    public void PressKey(int keycode)
    {
        foreach (var action in new byte[] { 0, 1 })
        {
            var b = new List<byte>(14) { TypeInjectKeycode, action };
            PutI32(b, keycode);
            PutI32(b, 0);
            PutI32(b, 0);
            Enqueue(b.ToArray());
        }
    }

    public async ValueTask DisposeAsync()
    {
        _queue.Writer.TryComplete();
        if (_writer != null) await Task.WhenAny(_writer, Task.Delay(500));
        try { _tcp?.Dispose(); } catch { /* ignorar */ }
        try { if (_server is { HasExited: false }) _server.Kill(true); } catch { /* ignorar */ }
        _server?.Dispose();
        if (_port != 0)
            try { await _adb.RunAsync(5_000, "-s", _serial, "forward", "--remove", $"tcp:{_port}"); } catch { /* ignorar */ }
    }
}

/// <summary>
/// Gamepad virtual en el teléfono, alimentado con los controles presionados (y opcionalmente el ratón
/// para el stick derecho). Usa una conexión de control compartida que NO le pertenece.
/// </summary>
public sealed class VirtualGamepad
{
    private const int HidId = 1000;   // id libre (scrcpy usa 1 para teclado, 2 ratón, 3+ gamepads)
    private readonly ScrcpyControlClient _client;
    private readonly HashSet<PadControl> _pressed = [];
    private (double X, double Y)? _rightStick;
    private byte[] _last = [];

    public PadIdentity Identity { get; }
    public bool IsConnected => _client.IsConnected;
    public ScrcpyControlClient Client => _client;

    private VirtualGamepad(ScrcpyControlClient client, PadIdentity identity)
    {
        _client = client;
        Identity = identity;
    }

    public static VirtualGamepad Create(ScrcpyControlClient client, PadIdentity identity)
    {
        var (vendor, product, name) = GamepadMapping.IdentityInfo(identity);
        client.UhidCreate(HidId, vendor, product, name, GamepadMapping.ReportDescriptor);
        var pad = new VirtualGamepad(client, identity);
        pad.Send(force: true);
        return pad;
    }

    // Se usa desde el hilo de los ganchos (teclado/ratón) y desde la interfaz: todo pasa por este candado
    private readonly object _sync = new();

    public void Set(PadControl control, bool down)
    {
        lock (_sync)
            if (down ? _pressed.Add(control) : _pressed.Remove(control)) Send();
    }

    /// <summary>Stick derecho analógico (−1…1) controlado por el ratón; null = lo controlan las teclas.</summary>
    public void SetRightStick((double X, double Y)? value)
    {
        lock (_sync)
        {
            _rightStick = value;
            Send();
        }
    }

    public void ReleaseAll()
    {
        lock (_sync)
        {
            _pressed.Clear();
            _rightStick = null;
            Send();
        }
    }

    private void Send(bool force = false)
    {
        var report = GamepadMapping.BuildReport(_pressed, Identity, _rightStick);
        if (!force && report.AsSpan().SequenceEqual(_last)) return;
        _last = report;
        _client.UhidInput(HidId, report);
    }

    /// <summary>Quita el control del teléfono (la conexión sigue abierta).</summary>
    public void Destroy()
    {
        try
        {
            ReleaseAll();
            _client.UhidDestroy(HidId);
        }
        catch { /* ignorar */ }
    }
}
