using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Windows;
using AndroidMirror.Services;

namespace AndroidMirror;

// Wi-Fi: reconexión automática al último teléfono y conexión por el hotspot del teléfono
public partial class MainWindow
{
    private DateTime _lastAutoReconnect = DateTime.MinValue;
    private bool _reconnecting;

    /// <summary>Recuerda la dirección Wi-Fi (IP:puerto) del teléfono para reconectarlo después.</summary>
    private async Task RememberWifiAsync(AndroidDevice d)
    {
        if (!d.IsWifi) return;
        var key = await GetDeviceKeyAsync(d.Serial);
        var profile = _settings.GetProfile(key, d.Model);
        if (profile.LastWifiAddress == d.Serial) return;
        profile.LastWifiAddress = d.Serial;
        _settings.Save();
    }

    /// <summary>Cada 30 s intenta reconectar por Wi-Fi los teléfonos conocidos que no estén conectados.</summary>
    private async Task AutoReconnectWifiAsync()
    {
        if (!_settings.WifiAutoReconnect || _reconnecting || DateTime.Now - _lastAutoReconnect < TimeSpan.FromSeconds(30)) return;
        _lastAutoReconnect = DateTime.Now;
        var connectedKeys = _readySerials.Select(s => _deviceKeys.TryGetValue(s, out var k) ? k : s).ToHashSet();
        var targets = _settings.Devices
            .Where(kv => kv.Value.LastWifiAddress is { Length: > 0 } && !connectedKeys.Contains(kv.Key)
                         && !_devices.Any(d => d.Serial == kv.Value.LastWifiAddress))
            .Select(kv => (kv.Value.Model, Address: kv.Value.LastWifiAddress!))
            .ToList();
        if (targets.Count == 0) return;

        _reconnecting = true;
        try
        {
            foreach (var (model, address) in targets)
            {
                var r = await _adb.RunAsync(4_000, "connect", address);
                if (r.Output.Contains("connected to", StringComparison.OrdinalIgnoreCase) && !r.Output.Contains("cannot"))
                    Log(Loc.F("📶 Reconectado por Wi-Fi: {0} ({1})", model, address));
            }
        }
        finally
        {
            _reconnecting = false;
        }
    }

    private void WifiAuto_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingPrefs || WifiAutoCheck == null) return;
        _settings.WifiAutoReconnect = WifiAutoCheck.IsChecked == true;
        _settings.Save();
    }

    /// <summary>
    /// Hotspot del teléfono: con la PC conectada a la red compartida del teléfono, la "puerta de enlace"
    /// de la PC es el propio teléfono. Se intenta "adb connect" a esa IP (puerto 5555).
    /// </summary>
    private async void Hotspot_Click(object sender, RoutedEventArgs e)
    {
        var gateways = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up &&
                        n.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet)
            .OrderBy(n => n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211 ? 0 : 1)
            .SelectMany(n => n.GetIPProperties().GatewayAddresses)
            .Select(g => g.Address)
            .Where(a => a.AddressFamily == AddressFamily.InterNetwork && !a.ToString().StartsWith("0."))
            .Select(a => a.ToString())
            .Distinct()
            .ToList();

        if (gateways.Count == 0)
        {
            Log(Loc.T("No se encontró ninguna red. Conecta la PC al hotspot del teléfono primero."));
            return;
        }
        foreach (var gw in gateways)
        {
            Log(Loc.F("Probando el hotspot en {0}:5555…", gw));
            var r = await _adb.RunAsync(6_000, "connect", $"{gw}:5555");
            if (r.Output.Contains("connected to", StringComparison.OrdinalIgnoreCase) && !r.Output.Contains("cannot"))
            {
                Log(Loc.F("📶 Conectado por hotspot: {0}", gw));
                await RefreshDevicesAsync(verbose: false, selectSerial: $"{gw}:5555");
                return;
            }
        }
        Log(Loc.T("No respondió ningún teléfono. Activa \"Wi-Fi desde USB\" una vez con el cable y vuelve a intentar."));
    }
}
