using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;

namespace AndroidMirror.Services;

/// <summary>
/// Convierte la rueda del ratón en deslizamientos de dedo. Algunas pantallas (WebView, apps híbridas como
/// varias pestañas de Mercado Libre) ignoran el evento de "rueda" de Android pero todas responden a un dedo.
/// </summary>
/// <remarks>
/// (v1.8.1) Movimiento suave: el dedo se mueve en su propio hilo con reloj preciso (~8 ms), a una velocidad que
/// depende de lo que falta y frena al final (sin saltos). Mientras sigas girando la rueda el dedo NO se levanta:
/// el desplazamiento es continuo. Al terminar se queda quieto un instante antes de soltar → sin inercia.
/// </remarks>
public sealed class WheelSwiper
{
    private const long PointerId = 0x5A;            // dedo virtual propio (no choca con el ratón de scrcpy)
    private const double NotchFraction = 0.09;      // cada muesca = 9 % del alto de la pantalla
    private const double EaseMs = 70;               // en ~70 ms recorre lo que falta (frena al final)
    private const double MinSpeedFraction = 0.0006; // velocidad mínima (fracción del alto por ms)
    private const double MaxSpeedFraction = 0.006;  // velocidad máxima (fracción del alto por ms)
    private const int HoldMs = 60;                  // quieto antes de soltar (evita la inercia)
    private const int EdgeHoldMs = 20;              // en la orilla de la pantalla: pausa mínima antes de reiniciar
    private const int IdleMs = 110;                 // sin muescas nuevas durante esto = terminó el giro

    private readonly Func<Task<ScrcpyControlClient?>> _getClient;
    private readonly object _sync = new();
    private ScrcpyControlClient? _client;
    private Thread? _thread;
    private volatile bool _connecting;
    private int _queuedDelta;

    // Estado del dedo (protegido por _sync)
    private bool _active, _wantStop;
    private (int W, int H) _dev;
    private Point _start, _cur, _target;
    private Vector _pending;
    private long _lastNotch, _lastMove;

    public WheelSwiper(Func<Task<ScrcpyControlClient?>> getClient) => _getClient = getClient;

    /// <summary>Abre la conexión de antemano (la primera vez tarda unos segundos).</summary>
    public async Task WarmUpAsync()
    {
        if (_client is { IsConnected: true } || _connecting) return;
        _connecting = true;
        try { _client = await _getClient(); }
        catch { /* se reintenta con la rueda */ }
        finally { _connecting = false; }
    }

    /// <summary>Una muesca de la rueda (delta de Windows: ±120 por muesca) en un punto de la pantalla del teléfono.</summary>
    public async void OnWheel(int delta, bool horizontal, Point devicePoint, (int W, int H) device)
    {
        if (device.W <= 0 || device.H <= 0) return;
        if (_connecting) { _queuedDelta += delta; return; }   // se aplica en cuanto conecte (no se pierden muescas)
        if (_client is not { IsConnected: true })
        {
            _connecting = true;
            try { _client = await _getClient(); }
            finally { _connecting = false; }
            if (_client == null) { _queuedDelta = 0; return; }
            delta += _queuedDelta;
            _queuedDelta = 0;
        }

        lock (_sync)
        {
            if (!_active)
            {
                _dev = device;
                Begin(devicePoint);
            }
            // Rueda hacia arriba (delta > 0) = ver lo de arriba = el dedo baja
            var amount = (horizontal ? _dev.W : _dev.H) * NotchFraction * (delta / 120.0);
            if (horizontal) _target.X += amount; else _target.Y += amount;
            ClampTarget();
            _lastNotch = Now();
            _wantStop = false;
        }
        EnsureThread();
    }

    private static long Now() => Stopwatch.GetTimestamp() * 1000 / Stopwatch.Frequency;

    private void Begin(Point p)
    {
        // empezar lejos de las orillas para tener recorrido
        _start = new Point(Math.Clamp(p.X, _dev.W * 0.08, _dev.W * 0.92), Math.Clamp(p.Y, _dev.H * 0.15, _dev.H * 0.85));
        _cur = _target = _start;
        _active = true;
        _lastMove = Now();
        Inject(0, _cur);   // dedo abajo
    }

    /// <summary>Si el recorrido se sale de la pantalla, el resto se hace con otro deslizamiento.</summary>
    private void ClampTarget()
    {
        double minX = _dev.W * 0.03, maxX = _dev.W * 0.97, minY = _dev.H * 0.04, maxY = _dev.H * 0.96;
        var cx = Math.Clamp(_target.X, minX, maxX);
        var cy = Math.Clamp(_target.Y, minY, maxY);
        _pending += new Vector(_target.X - cx, _target.Y - cy);
        _target = new Point(cx, cy);
    }

    private void EnsureThread()
    {
        lock (_sync)
        {
            if (_thread is { IsAlive: true }) return;
            _thread = new Thread(Loop) { IsBackground = true, Name = "AndroidMirror deslizar", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }
    }

    /// <summary>Hilo del dedo: corre solo mientras hay un deslizamiento.</summary>
    private void Loop()
    {
        timeBeginPeriod(1);   // reloj de 1 ms mientras se desliza (movimiento parejo)
        try
        {
            var last = Now();
            while (true)
            {
                Thread.Sleep(7);
                var now = Now();
                var dt = Math.Clamp(now - last, 1, 40);
                last = now;
                lock (_sync)
                {
                    if (!_active) return;
                    var d = _target - _cur;
                    var len = d.Length;
                    var size = Math.Max(_dev.W, _dev.H);
                    if (len > 0.5)
                    {
                        // velocidad proporcional a lo que falta (frena al final), con mínimo y máximo
                        var speed = Math.Clamp(len / EaseMs, size * MinSpeedFraction, size * MaxSpeedFraction);
                        var step = Math.Min(len, speed * dt);
                        _cur += d * (step / len);
                        Inject(2, _cur);   // mover
                        _lastMove = now;
                        continue;
                    }
                    // llegó al punto pedido
                    var atEdge = _pending.Length > 1;   // se acabó la pantalla: hay que volver a empezar desde abajo/arriba
                    // si siguen llegando muescas, el dedo espera abajo (desplazamiento continuo)…
                    // …salvo en la orilla: ahí se reinicia de inmediato (antes se quedaba esperando = "trabado")
                    if (!atEdge && !_wantStop && now - _lastNotch < IdleMs) continue;
                    if (now - _lastMove < (atEdge ? EdgeHoldMs : HoldMs)) continue;   // quieto un momento → sin inercia
                    Inject(1, _cur);   // dedo arriba
                    _active = false;
                    if (_pending.Length > 1)
                    {
                        // lo que no cupo en la pantalla: otro deslizamiento desde el inicio
                        var rest = _pending;
                        _pending = default;
                        Begin(_start);
                        _target += rest;
                        ClampTarget();
                        _lastNotch = now;
                        continue;
                    }
                    return;
                }
            }
        }
        finally { timeEndPeriod(1); }
    }

    private int _downs, _moves, _ups, _errors;
    /// <summary>Diagnóstico (pruebas): cuántos toques se enviaron.</summary>
    public string Stats => $"conectado={_client?.IsConnected == true} abajo={_downs} mover={_moves} arriba={_ups} errores={_errors} dispositivo={_dev.W}x{_dev.H}";

    private void Inject(int action, Point p)
    {
        if (action == 0) _downs++; else if (action == 2) _moves++; else _ups++;
        try { _client?.InjectTouch(action, PointerId, (int)Math.Round(p.X), (int)Math.Round(p.Y), _dev.W, _dev.H); }
        catch { _active = false; _errors++; }
    }

    /// <summary>Cancela un deslizamiento en curso (al cerrar la ventana o cambiar de modo).</summary>
    public void Cancel()
    {
        lock (_sync)
        {
            if (_active) Inject(1, _cur);
            _active = false;
            _pending = default;
        }
    }

    [DllImport("winmm.dll")] private static extern uint timeBeginPeriod(uint ms);
    [DllImport("winmm.dll")] private static extern uint timeEndPeriod(uint ms);
}
