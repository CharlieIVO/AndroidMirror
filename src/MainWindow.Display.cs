using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using AndroidMirror.Services;

namespace AndroidMirror;

// Pantalla del teléfono: resolución, formato y DPI
public partial class MainWindow
{
    private async Task LoadDisplayInfoAsync()
    {
        var d = SelectedDevice;
        if (d is not { IsReady: true } || _adb == null)
        {
            _displayInfo = null;
            _displayInfoSerial = null;
            DisplayInfoText.Text = Loc.T("Conecta un dispositivo para ver su resolución.");
            UpdateDisplayPreview();
            return;
        }
        try
        {
            var info = await _adb.GetDisplayInfoAsync(d.Serial);
            _displayInfo = info;
            _displayInfoSerial = d.Serial;
            if (info == null)
            {
                DisplayInfoText.Text = Loc.T("No se pudo leer la resolución del teléfono.");
            }
            else
            {
                var text = Loc.F("Física: {0} × {1} · {2} dpi ({3})", info.PhysicalWidth, info.PhysicalHeight,
                    info.PhysicalDensity, AspectLabel(info.PhysicalWidth, info.PhysicalHeight));
                text += info.IsModified
                    ? Loc.F("\nActual: {0} × {1} · {2} dpi ({3}) — modificada", info.CurrentWidth, info.CurrentHeight,
                        info.CurrentDensity, AspectLabel(info.CurrentWidth, info.CurrentHeight))
                    : Loc.T("\nActual: sin cambios");
                DisplayInfoText.Text = text;
            }
        }
        catch (Exception ex)
        {
            DisplayInfoText.Text = Loc.F("Error al leer la pantalla: {0}", ex.Message);
        }
        UpdateDisplayPreview();
    }

    private void DisplayOption_Changed(object sender, RoutedEventArgs e) => UpdateDisplayPreview();

    private void UpdateDisplayPreview()
    {
        if (_updatingDisplayUi || DisplayPreviewText == null) return;
        var target = ComputeTargetDisplay(out var error);
        if (target is not { } t)
        {
            DisplayPreviewText.Text = error ?? "";
            DisplayPreviewText.Foreground = System.Windows.Media.Brushes.Firebrick;
            return;
        }
        if (AutoDpiCheck.IsChecked == true)
        {
            _updatingDisplayUi = true;
            DpiBox.Text = t.Dpi.ToString();
            _updatingDisplayUi = false;
        }
        DisplayPreviewText.Foreground = System.Windows.Media.Brushes.Black;
        DisplayPreviewText.Text = Loc.F("Nueva: {0} × {1} ({2}) · {3} dpi", t.W, t.H, AspectLabel(t.W, t.H), t.Dpi);
    }

    /// <summary>Calcula la resolución/DPI de destino a partir de las opciones elegidas.</summary>
    private (int W, int H, int Dpi)? ComputeTargetDisplay(out string? error)
    {
        error = null;
        var info = _displayInfo;
        if (info == null || CustomResCheck == null)
        {
            error = "";
            return null;
        }

        int w, h;
        if (CustomResCheck.IsChecked == true)
        {
            if (!int.TryParse(CustomWidthBox.Text.Trim(), out w) || !int.TryParse(CustomHeightBox.Text.Trim(), out h))
            {
                error = Loc.T("Escribe ancho y alto en píxeles.");
                return null;
            }
            if (w < 240 || h < 240 || w > 8192 || h > 8192)
            {
                error = Loc.T("Usa valores entre 240 y 8192 px.");
                return null;
            }
        }
        else
        {
            var shortSide = TagInt(DisplayResCombo, 0);
            if (shortSide <= 0) shortSide = info.PhysicalShort;

            double ratio = (double)info.PhysicalLong / info.PhysicalShort;
            if (AspectCombo.SelectedItem is ComboBoxItem { Tag: string tag } && tag.Contains(':'))
            {
                var parts = tag.Split(':');
                var a = double.Parse(parts[0], CultureInfo.InvariantCulture);
                var b = double.Parse(parts[1], CultureInfo.InvariantCulture);
                ratio = Math.Max(a, b) / Math.Min(a, b);
            }

            var longSide = (int)Math.Round(shortSide * ratio / 2.0) * 2; // número par
            // Respeta la orientación natural del teléfono (normalmente vertical)
            (w, h) = info.PhysicalWidth <= info.PhysicalHeight ? (shortSide, longSide) : (longSide, shortSide);
        }

        int dpi;
        if (AutoDpiCheck.IsChecked == true)
        {
            dpi = (int)Math.Round(info.PhysicalDensity * (double)Math.Min(w, h) / info.PhysicalShort);
        }
        else if (!int.TryParse(DpiBox.Text.Trim(), out dpi) || dpi < 72 || dpi > 1000)
        {
            error = Loc.T("DPI inválido (72–1000).");
            return null;
        }
        return (w, h, dpi);
    }

    private static string AspectLabel(int w, int h)
    {
        var l = Math.Max(w, h);
        var s = Math.Min(w, h);
        return l == s ? "1:1" : $"{(l * 9.0 / s).ToString("0.#", CultureInfo.InvariantCulture)}:9";
    }

    private async void ApplyDisplay_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetReadySerial(out var serial)) return;
        await Safe(() => ApplyDisplayCoreAsync(serial, confirm: true));
        SaveCurrentProfile();
    }

    /// <summary>
    /// Cambia la resolución/DPI del teléfono. Con confirm=true muestra "¿Mantener cambios?" (revierte en 15 s).
    /// El cambio queda registrado en el vigía para restaurarse al detener, cerrar o desconectar.
    /// </summary>
    private async Task ApplyDisplayCoreAsync(string serial, bool confirm)
    {
        if (_displayInfoSerial != serial) await LoadDisplayInfoAsync();
        var target = ComputeTargetDisplay(out var error);
        if (target is not { } t)
        {
            Log(string.IsNullOrEmpty(error) ? Loc.T("No se pudo leer la pantalla del teléfono.") : error);
            return;
        }

        var before = await _adb.GetDisplayInfoAsync(serial);
        if (before == null)
        {
            Log(Loc.T("No se pudo leer la configuración actual; no se aplicó ningún cambio."));
            return;
        }

        Log(Loc.F("Aplicando pantalla {0} × {1} · {2} dpi…", t.W, t.H, t.Dpi));
        var r = await _adb.SetDisplayAsync(serial, t.W, t.H, t.Dpi);
        if (!r.Ok)
        {
            Log(Loc.F("No se pudo cambiar la pantalla: {0}\n(En Xiaomi activa 'Depuración USB (ajustes de seguridad)').", r.Output));
            await _adb.RestoreDisplayAsync(serial, before);
            return;
        }
        await _guard.SetDisplayModifiedAsync(serial, true);
        await LoadDisplayInfoAsync();
        if (!confirm) return;

        var dlg = new KeepChangesDialog(this,
            Loc.F("Pantalla del teléfono: {0} × {1} ({2}) · {3} dpi.", t.W, t.H, AspectLabel(t.W, t.H), t.Dpi));
        if (dlg.ShowDialog() == true)
        {
            Log(Loc.T("✔ Resolución aplicada. Se restaurará la original al detener, cerrar o desconectar."));
        }
        else
        {
            await _adb.RestoreDisplayAsync(serial, before);
            if (!before.IsModified) await _guard.SetDisplayModifiedAsync(serial, false);
            Log(Loc.T("↩ Cambio revertido."));
        }
        await LoadDisplayInfoAsync();
    }

    private async void ResetDisplay_Click(object sender, RoutedEventArgs e)
    {
        if (!TryGetReadySerial(out var serial)) return;
        await Safe(async () =>
        {
            var r = await _adb.ResetDisplayAsync(serial);
            if (!r.Ok && r.Output.Length > 0) Log(r.Output);
            await _guard.SetDisplayModifiedAsync(serial, false);
            Log(Loc.T("Pantalla restablecida a la resolución y DPI originales."));
            await LoadDisplayInfoAsync();
        });
    }
}
