using System.IO;
using System.Windows.Threading;
using AndroidMirror.Services;

namespace AndroidMirror;

// (v1.8) Grabación rápida desde el panel (botón ⏺ con temporizador)
public partial class MainWindow
{
    private readonly ScreenRecorder _quickRecorder = new();
    private readonly DispatcherTimer _recordTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool _recordWired;

    private async Task ToggleQuickRecordingAsync()
    {
        if (!_recordWired)
        {
            _recordWired = true;
            _recordTimer.Tick += (_, _) => _streamWindow?.SetRecording(_quickRecorder.IsRecording, _quickRecorder.Elapsed);
            _quickRecorder.Ended += file => Dispatcher.BeginInvoke(() => QuickRecordingFinished(file));
        }
        if (_quickRecorder.IsRecording)
        {
            _recordTimer.Stop();
            _streamWindow?.SetRecording(false, TimeSpan.Zero);
            _streamWindow?.ShowToast(Loc.T("Guardando el video…"));
            QuickRecordingFinished(await _quickRecorder.StopAsync());
            return;
        }
        if (_sessionSerial == null) return;
        var name = SelectedDevice?.Model is { Length: > 0 } m ? m : "Android";
        _quickRecorder.Start(ScrcpyExe, AdbExe, _sessionSerial, TargetDisplayId, name, LogFromAnyThread);
        _streamWindow?.SetRecording(true, TimeSpan.Zero);
        _recordTimer.Start();
        _streamWindow?.ShowToast(Loc.T("⏺ Grabando · clic en ⏺ otra vez para terminar"));
        Log(Loc.T("⏺ Grabación iniciada."));
    }

    private void QuickRecordingFinished(string? file)
    {
        _recordTimer.Stop();
        _streamWindow?.SetRecording(false, TimeSpan.Zero);
        if (file != null)
        {
            _streamWindow?.ShowToast(Loc.F("🎬 Video guardado: {0}", Path.GetFileName(file)), 4);
            Log(Loc.F("🎬 Video guardado en {0}", file));
        }
        else if (!_exiting) _streamWindow?.ShowToast(Loc.T("No se pudo guardar el video."));
    }

    /// <summary>Al detener la transmisión o salir, la grabación se termina y se guarda.</summary>
    private async Task StopQuickRecordingAsync()
    {
        if (!_quickRecorder.IsRecording) return;
        _recordTimer.Stop();
        QuickRecordingFinished(await _quickRecorder.StopAsync());
    }
}
