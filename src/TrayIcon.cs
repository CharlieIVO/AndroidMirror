using AndroidMirror.Services;
using WinForms = System.Windows.Forms;

namespace AndroidMirror;

/// <summary>Ícono de Android Mirror en la bandeja del sistema (junto al reloj).</summary>
public sealed class TrayIcon : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly WinForms.ToolStripMenuItem _open, _start, _stop, _exit, _files, _apps, _camera, _shell;
    private object? _balloonTag;

    public event Action? FilesRequested;   // (v1.7) administrador de archivos
    public event Action? AppsRequested;    // (v1.7) apps del teléfono en ventanas
    public event Action? CameraRequested;  // (v1.8) cámara del teléfono
    public event Action? ShellRequested;   // (v2.0) escritorio de Android Mirror
    /// <summary>(v1.8) Clic en una notificación del teléfono mostrada en Windows (tag = la que se mostró).</summary>
    public event Action<object>? NotificationClicked;
    public event Action? OpenRequested;
    public event Action? StartRequested;
    public event Action? StopRequested;
    public event Action? ExitRequested;

    public TrayIcon()
    {
        _open = new WinForms.ToolStripMenuItem();
        _start = new WinForms.ToolStripMenuItem();
        _stop = new WinForms.ToolStripMenuItem();
        _exit = new WinForms.ToolStripMenuItem();
        _files = new WinForms.ToolStripMenuItem();
        _apps = new WinForms.ToolStripMenuItem();
        _camera = new WinForms.ToolStripMenuItem();
        _shell = new WinForms.ToolStripMenuItem();
        _shell.Click += (_, _) => ShellRequested?.Invoke();
        _camera.Click += (_, _) => CameraRequested?.Invoke();
        _files.Click += (_, _) => FilesRequested?.Invoke();
        _apps.Click += (_, _) => AppsRequested?.Invoke();
        _open.Font = new System.Drawing.Font(_open.Font, System.Drawing.FontStyle.Bold);
        _open.Click += (_, _) => OpenRequested?.Invoke();
        _start.Click += (_, _) => StartRequested?.Invoke();
        _stop.Click += (_, _) => StopRequested?.Invoke();
        _exit.Click += (_, _) => ExitRequested?.Invoke();

        var menu = new WinForms.ContextMenuStrip();
        menu.Items.AddRange([_open, new WinForms.ToolStripSeparator(), _start, _stop, new WinForms.ToolStripSeparator(),
                             _shell, _apps, _files, _camera, new WinForms.ToolStripSeparator(), _exit]);

        _icon = new WinForms.NotifyIcon
        {
            Icon = LoadAppIcon(),
            Text = "Android Mirror",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => OpenRequested?.Invoke();
        _icon.BalloonTipClicked += (_, _) => { if (_balloonTag is { } tag) NotificationClicked?.Invoke(tag); };
        _icon.BalloonTipClosed += (_, _) => _balloonTag = null;
        UpdateTexts();
    }

    private static System.Drawing.Icon LoadAppIcon()
    {
        try
        {
            // (v1.8) El tamaño exacto de la bandeja (24 px al 150 %): nítido, sin reescalar un ícono de 32 px
            var res = System.Windows.Application.GetResourceStream(new Uri("pack://application:,,,/app.ico"));
            if (res != null)
                using (var s = res.Stream)
                    return new System.Drawing.Icon(s, WinForms.SystemInformation.SmallIconSize);
        }
        catch { /* se intenta con el del ejecutable */ }
        try
        {
            if (Environment.ProcessPath is { } exe && System.Drawing.Icon.ExtractAssociatedIcon(exe) is { } ico)
                return ico;
        }
        catch { /* se usa el ícono genérico */ }
        return System.Drawing.SystemIcons.Application;
    }

    /// <summary>Actualiza los textos del menú (idioma) y qué opciones están disponibles.</summary>
    public void UpdateState(bool deviceReady, bool streaming)
    {
        _start.Enabled = deviceReady && !streaming;
        _stop.Enabled = streaming;
        _files.Enabled = deviceReady;
        _apps.Enabled = deviceReady;
        _camera.Enabled = deviceReady;
        _shell.Enabled = deviceReady;
        _icon.Text = streaming ? "Android Mirror ●" : "Android Mirror";
    }

    public void UpdateTexts()
    {
        _open.Text = Loc.T("⚙ Configuración");
        _start.Text = Loc.T("▶ Iniciar transmisión");
        _stop.Text = Loc.T("■ Detener transmisión");
        _exit.Text = Loc.T("Salir");
        _files.Text = Loc.T("📁 Archivos del teléfono");
        _apps.Text = Loc.T("📱 Apps del teléfono");
        _camera.Text = Loc.T("📷 Cámara del teléfono");
        _shell.Text = Loc.T("🖥 Escritorio de Android Mirror");
    }

    public void ShowBalloon(string text)
    {
        _balloonTag = null;
        _icon.ShowBalloonTip(4000, "Android Mirror", text, WinForms.ToolTipIcon.Info);
    }

    /// <summary>(v1.8) Notificación del teléfono como notificación de Windows. Al hacer clic se avisa con tag.</summary>
    public void ShowPhoneNotification(string title, string text, object tag)
    {
        _balloonTag = tag;
        _icon.ShowBalloonTip(6000, title, text.Length > 0 ? text : " ", WinForms.ToolTipIcon.None);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}
