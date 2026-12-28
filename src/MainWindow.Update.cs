using System.Windows;
using AndroidMirror.Services;
using Microsoft.Win32;

namespace AndroidMirror;

// Actualizar desde un archivo .zip, con respaldo de la versión anterior
public partial class MainWindow
{
    private void UpdateVersionText()
    {
        if (VersionText != null)
            VersionText.Text = Loc.F("Versión instalada: {0}", Updater.VersionLabel(Updater.CurrentVersion));
    }

    // =====================================================================
    // (v1.9) Actualización desde GitHub
    // =====================================================================
    private bool _updateBusy;

    private void UpdatePref_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingPrefs) return;
        _settings.UpdateCheckOnStart = UpdateCheckBox.IsChecked == true;
        _settings.UpdateAutoInstall = UpdateAutoBox.IsChecked == true;
        UpdateAutoBox.IsEnabled = _settings.UpdateCheckOnStart;
        _settings.Save();
    }

    private async void UpdateNow_Click(object sender, RoutedEventArgs e) => await CheckForUpdatesAsync(startup: false);

    /// <summary>Al abrir la app (si está activado): espera unos segundos y busca una versión nueva.</summary>
    private async Task StartupUpdateCheckAsync()
    {
        if (!_settings.UpdateCheckOnStart || App.UpdatedFrom != null || App.ApplyUpdateZip != null) return;
        await Task.Delay(TimeSpan.FromSeconds(6));
        await CheckForUpdatesAsync(startup: true);
    }

    private void SetUpdateStatus(string text)
    {
        if (UpdateStatusText != null) UpdateStatusText.Text = text;
    }

    private async Task CheckForUpdatesAsync(bool startup)
    {
        if (_updateBusy) return;
        _updateBusy = true;
        UpdateNowButton.IsEnabled = false;
        try
        {
            SetUpdateStatus(Loc.T("Buscando actualizaciones…"));
            ReleaseInfo? latest;
            try { latest = await GitHubUpdater.GetLatestAsync(); }
            catch (Exception ex)
            {
                var msg = Loc.F("No se pudo buscar actualizaciones: {0}", ex.Message);
                SetUpdateStatus(msg);
                Log(msg);
                if (!startup) MessageBox.Show(this, msg, "Android Mirror", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var installed = GitHubUpdater.InstalledVersion;
            if (latest == null || !GitHubUpdater.IsNewer(latest))
            {
                SetUpdateStatus(Loc.F("✔ Tienes la última versión ({0}).", Updater.VersionLabel(installed)));
                return;
            }

            SetUpdateStatus(Loc.F("Hay una versión nueva: {0} (tienes la {1}).", Updater.VersionLabel(latest.Version), Updater.VersionLabel(installed)));
            Log(Loc.F("⬆ Versión nueva disponible: {0}", Updater.VersionLabel(latest.Version)));

            var streaming = _session != null || _streamWindow != null || _appSessions.Count > 0;
            if (startup)
            {
                if (_settings.UpdateAutoInstall)
                {
                    if (streaming) { Log(Loc.T("Actualización automática pospuesta: hay una transmisión en curso.")); return; }
                }
                else if (!IsVisible)
                {
                    // arranque en la bandeja: sin ventanas emergentes, solo un aviso
                    _tray?.ShowBalloon(Loc.F("Hay una versión nueva de Android Mirror: {0}. Ábrela y entra a Configuración → General para actualizar.",
                        Updater.VersionLabel(latest.Version)));
                    return;
                }
            }

            if (!(startup && _settings.UpdateAutoInstall))
            {
                var notes = latest.Notes.Trim();
                if (notes.Length > 700) notes = notes[..700] + "…";
                var q = Loc.F("Hay una versión nueva de Android Mirror: {0} (tienes la {1}).", Updater.VersionLabel(latest.Version), Updater.VersionLabel(installed));
                if (notes.Length > 0) q += "\n\n" + notes;
                q += "\n\n" + Loc.T("¿Descargarla e instalarla ahora? Se detendrá la transmisión, se guardará un respaldo y la app se reiniciará. Tus ajustes se conservan.");
                if (MessageBox.Show(this, q, "Android Mirror", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            }

            // Descargar (con avance) e instalar con el mismo mecanismo que "Actualizar desde .zip"
            var verLabel = Updater.VersionLabel(latest.Version);
            var win = NewProgressWindow(withDownload: true, $"{Updater.VersionLabel(installed)} → {verLabel}");
            string zip;
            try
            {
                win.SetStep("download", Loc.F("Descargando la versión {0}…", verLabel), 0, $"0 / {latest.AssetSize / 1048576.0:0.0} MB");
                var progress = new Progress<double>(p =>
                {
                    var txt = Loc.F("Descargando la versión {0}… {1:0}%", verLabel, p * 100);
                    SetUpdateStatus(txt);
                    win.SetStep("download", Loc.F("Descargando la versión {0}…", verLabel), p * 100,
                        $"{p * latest.AssetSize / 1048576.0:0.0} / {latest.AssetSize / 1048576.0:0.0} MB");
                });
                Log(Loc.F("Descargando {0}…", latest.AssetName));
                zip = await GitHubUpdater.DownloadAsync(latest, progress,
                    verifying: () => win.SetStep("verify", Loc.T("Verificando la descarga…")));
            }
            catch (Exception ex)
            {
                var msg = Loc.F("No se pudo descargar la actualización: {0}", ex.Message);
                SetUpdateStatus(msg);
                Log(msg);
                win.Fail(msg);
                return;
            }
            SetUpdateStatus(Loc.T("Instalando la actualización…"));
            await ApplyUpdateAsync(zip, interactive: false, win);
        }
        finally
        {
            _updateBusy = false;
            UpdateNowButton.IsEnabled = true;
        }
    }

    private async void UpdateFromZip_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = Loc.T("Actualización de Android Mirror (*.zip)|*.zip") };
        if (dlg.ShowDialog(this) != true) return;
        await ApplyUpdateAsync(dlg.FileName, interactive: true);
    }

    /// <summary>
    /// Actualiza desde un .zip. interactive=false se usa con el argumento --apply-update RUTA.zip
    /// (actualización silenciosa, sin preguntas).
    /// </summary>
    private UpdateProgressWindow NewProgressWindow(bool withDownload, string versionText)
    {
        var steps = new List<(string, string)>();
        if (withDownload)
        {
            steps.Add(("download", Loc.T("Descargar la actualización")));
            steps.Add(("verify", Loc.T("Verificar la descarga")));
        }
        steps.Add(("check", Loc.T("Revisar el paquete")));
        steps.Add(("stop", Loc.T("Detener la transmisión y los procesos")));
        steps.Add(("backup", Loc.T("Guardar un respaldo de la versión actual")));
        steps.Add(("install", Loc.T("Instalar los archivos nuevos")));
        steps.Add(("restart", Loc.T("Reiniciar Android Mirror")));
        var w = new UpdateProgressWindow(versionText, steps);
        w.Show();
        return w;
    }

    private async Task ApplyUpdateAsync(string zipPath, bool interactive, UpdateProgressWindow? win = null)
    {
        UpdatePackage pkg;
        try
        {
            Log(Loc.T("Revisando el archivo de actualización…"));
            win?.SetStep("check", Loc.T("Revisando el paquete…"));
            pkg = await Task.Run(() => Updater.Prepare(zipPath));
        }
        catch (Exception ex)
        {
            Log(Loc.F("Actualización no válida: {0}", ex.Message));
            win?.Fail(Loc.F("Actualización no válida: {0}", ex.Message));
            if (interactive && win == null)
                MessageBox.Show(this, Loc.F("Actualización no válida: {0}", ex.Message), "Android Mirror",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var cur = Updater.CurrentVersion;
        var question = Loc.F("¿Actualizar Android Mirror de la versión {0} a la {1}?", Updater.VersionLabel(cur), Updater.VersionLabel(pkg.NewVersion));
        if (pkg.NewVersion <= cur)
            question += "\n\n⚠ " + Loc.T("La versión del archivo no es más nueva que la instalada.");
        question += "\n\n" + Loc.T("Se detendrá la transmisión, se guardará un respaldo de la versión actual y la app se reiniciará. Tus ajustes se conservan.");
        if (interactive && MessageBox.Show(this, question, "Android Mirror", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        // 1) Detener todo lo que use archivos de la app (scrcpy, vigías y servidor ADB)
        Log(Loc.T("Preparando la actualización…"));
        win ??= NewProgressWindow(withDownload: false, $"{Updater.VersionLabel(cur)} → {Updater.VersionLabel(pkg.NewVersion)}");
        win.SetStep("stop", Loc.T("Deteniendo la transmisión y los procesos…"));
        _deviceTimer.Stop();
        _session?.Dispose();
        _session = null;
        CloseStreamWindow(reshowSettings: false);
        await StopInputModesAsync();
        if (_initialized)
        {
            try { await _guard.ShutdownAsync().WaitAsync(TimeSpan.FromSeconds(10)); } catch { /* ignorar */ }
            try { await _adb.RunAsync(10_000, "kill-server"); } catch { /* ignorar */ }
        }
        SaveCurrentProfile();
        if (IsVisible) SaveMainPlacement();
        _settings.LastVersion = Updater.VersionLabel(cur);
        _settings.Save();

        // 2) Respaldo + 3) reemplazo de archivos
        try
        {
            win.SetStep("backup", Loc.T("Guardando un respaldo de la versión actual…"));
            var backup = await Task.Run(Updater.Backup);
            Log(Loc.F("Respaldo guardado en: {0}", backup));
            await Task.Delay(500);
            win.SetStep("install", Loc.T("Instalando los archivos nuevos…"));
            await Task.Run(() => Updater.Apply(pkg));
        }
        catch (Exception ex)
        {
            Log(Loc.F("No se pudo actualizar: {0}", ex.Message));
            win.Fail(Loc.F("No se pudo actualizar: {0}", ex.Message));
            _deviceTimer.Start();
            return;
        }

        // 4) Abrir la versión nueva y cerrar esta
        Log(Loc.T("Actualización instalada. Reiniciando…"));
        win.SetStep("restart", Loc.T("Listo. Reiniciando Android Mirror…"));
        await Task.Delay(1200);   // que se alcance a ver el último paso
        Updater.Relaunch();
        win.Finish();
        _exiting = true;
        _exitDone = true;
        _tray?.Dispose();
        _tray = null;
        Application.Current.Shutdown();
    }

    /// <summary>Al arrancar después de actualizar: avisar y limpiar archivos viejos.</summary>
    private void OnStartedAfterUpdate()
    {
        if (App.ApplyUpdateZip is { } zip)
        {
            _ = ApplyUpdateAsync(zip, interactive: false);
            return;
        }
        if (App.UpdatedFrom is not { } from) return;
        Updater.CleanupAfterUpdate();
        _settings.LastVersion = Updater.VersionLabel(Updater.CurrentVersion);
        _settings.Save();
        var msg = Loc.F("✔ Android Mirror se actualizó de la versión {0} a la {1}. Tus ajustes se conservaron.",
            from, Updater.VersionLabel(Updater.CurrentVersion));
        Log(msg);
        _tray?.ShowBalloon(msg);
    }
}
