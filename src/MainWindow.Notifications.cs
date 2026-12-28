using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using AndroidMirror.Services;

namespace AndroidMirror;

// (v1.8) Notificaciones del teléfono como notificaciones de Windows
// (v1.8.1) Apagadas por defecto y sin consultas periódicas: se escucha el registro de eventos de Android
// y solo cuando llega una notificación real se lee su texto (una vez, agrupando las que lleguen juntas).
public partial class MainWindow
{
    private readonly DispatcherTimer _notifTimer = new() { Interval = TimeSpan.FromMilliseconds(1500) };   // agrupa ráfagas
    private PhoneNotifications? _notifications;
    private Process? _notifWatcher;
    private string? _notifSerial;
    private bool _notifBusy;

    /// <summary>Se llama cuando cambia el teléfono listo o el ajuste: empieza o detiene la escucha.</summary>
    private void UpdateNotificationWatcher()
    {
        if (_notifTimer.Tag == null)
        {
            _notifTimer.Tag = true;
            _notifTimer.Tick += async (_, _) => { _notifTimer.Stop(); await PollNotificationsAsync(); };
        }
        var serial = _settings.PhoneNotificationsOn && ReadySerialQuiet(out var s) ? s : null;
        if (serial == _notifSerial && (serial == null || _notifWatcher is { HasExited: false })) return;
        StopNotificationWatcher();
        if (serial == null) return;
        _notifications ??= new PhoneNotifications(_adb);
        _notifications.Reset();
        _notifSerial = serial;
        // primera lectura: memoriza las que ya estaban (no se muestran)
        _ = PollNotificationsAsync();
        try
        {
            _notifWatcher = PhoneNotifications.StartEventWatcher(AdbExe, serial,
                () => Dispatcher.BeginInvoke(() => { _notifTimer.Stop(); _notifTimer.Start(); }));
        }
        catch (Exception ex) { Log(ex.Message); }
    }

    private void StopNotificationWatcher()
    {
        _notifTimer.Stop();
        try { if (_notifWatcher is { HasExited: false }) _notifWatcher.Kill(); } catch { /* ya terminó */ }
        _notifWatcher = null;
        _notifSerial = null;
    }

    private async Task PollNotificationsAsync()
    {
        if (_notifBusy || _notifSerial is not { } serial || _notifications == null) return;
        _notifBusy = true;
        try
        {
            var fresh = await _notifications.PollAsync(serial);
            foreach (var f in fresh) Log(Loc.F("🔔 {0}: {1}", AppNameFor(serial, f.Package), f.Title));
            // Si estás viendo el teléfono en la transmisión, no hace falta avisar
            if (fresh.Count == 0 || StreamInFront) return;
            var n = fresh[^1];   // la más reciente (Windows muestra una a la vez)
            var appName = AppNameFor(serial, n.Package);
            var title = n.Title.Length > 0 ? $"{appName} · {n.Title}" : appName;
            var text = n.Text.Length > 220 ? n.Text[..220] + "…" : n.Text;
            if (fresh.Count > 1) text += "\n" + Loc.F("(+{0} más)", fresh.Count - 1);
            _tray?.ShowPhoneNotification(title, text, (serial, n.Package, appName));
        }
        catch { /* teléfono ocupado o desconectado */ }
        finally { _notifBusy = false; }
    }

    private string AppNameFor(string serial, string package) =>
        _appsCache.TryGetValue(serial, out var apps) && apps.FirstOrDefault(a => a.Package == package) is { } app
            ? app.Name
            : package.Split('.').Last() is var last && last.Length > 0 ? char.ToUpper(last[0]) + last[1..] : package;

    /// <summary>Clic en la notificación de Windows: abre esa app en su propia ventana.</summary>
    private void OnPhoneNotificationClicked(object tag)
    {
        if (tag is not ValueTuple<string, string, string> t) return;
        var (serial, package, name) = t;
        _ = Safe(async () =>
        {
            if (!_appsCache.ContainsKey(serial))
            {
                var apps = await ListAppsAsync(serial);
                if (apps.Count > 0) _appsCache[serial] = apps;
            }
            var app = _appsCache.TryGetValue(serial, out var list) ? list.FirstOrDefault(a => a.Package == package) : null;
            app ??= new PhoneApp(name, package, false);
            var icon = IconsFor(serial).TryGetCached(package) ?? AppIcons.Fallback(app.Name, package);
            await OpenAppInWindowAsync(serial, app, icon);
        });
    }

    private void PhoneNotif_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingPrefs) return;
        _settings.PhoneNotificationsOn = PhoneNotifCheck.IsChecked == true;
        _settings.Save();
        UpdateNotificationWatcher();
    }
}
