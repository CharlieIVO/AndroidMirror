using System.IO;
using AndroidMirror.Services;

namespace AndroidMirror;

/// <summary>
/// Modo de diagnóstico (sin interfaz):
///   AndroidMirror.exe --gamepad-selftest SERIAL [xbox|playstation]
/// Crea el gamepad virtual en el teléfono, lo mantiene ~12 s y envía una secuencia de prueba
/// (A, stick izquierdo a la derecha, Y, cruceta arriba, gatillo derecho). Registro en %TEMP%\AndroidMirror_selftest.log
/// </summary>
public static class SelfTest
{
    public static async Task<int> RunGamepadAsync(string serial, string identityName)
    {
        var logFile = Path.Combine(Path.GetTempPath(), "AndroidMirror_selftest.log");
        await using var log = new StreamWriter(logFile, append: false) { AutoFlush = true };
        void L(string s) => log.WriteLine($"[{DateTime.Now:HH:mm:ss.fff}] {s}");

        try
        {
            var dir = Path.Combine(Path.GetDirectoryName(Environment.ProcessPath)!, "scrcpy");
            var adb = new AdbService(Path.Combine(dir, "adb.exe"));
            var identity = identityName.StartsWith("p", StringComparison.OrdinalIgnoreCase) ? PadIdentity.PlayStation : PadIdentity.Xbox;
            L($"Creando gamepad {identity} en {serial}…");
            await using var client = new ScrcpyControlClient(adb, serial, Path.Combine(dir, "scrcpy-server"), L);
            await client.ConnectAsync();
            var pad = VirtualGamepad.Create(client, identity);
            L("Gamepad creado. Esperando 4 s antes de la secuencia…");
            await Task.Delay(4000);

            async Task Press(PadControl c, string name)
            {
                L("DOWN " + name);
                pad.Set(c, true);
                await Task.Delay(400);
                pad.Set(c, false);
                L("UP   " + name);
                await Task.Delay(400);
            }

            await Press(PadControl.A, "A");
            await Press(PadControl.LeftRight, "Stick izq. →");
            await Press(PadControl.Y, "Y");
            await Press(PadControl.DpadUp, "Cruceta ↑");
            await Press(PadControl.RT, "RT");
            L("Stick derecho con el ratón (analógico)");
            pad.SetRightStick((0.5, -0.5));
            await Task.Delay(400);
            pad.SetRightStick(null);
            await Task.Delay(2500);
            pad.Destroy();
            L("Fin de la secuencia.");
            return 0;
        }
        catch (Exception ex)
        {
            L("ERROR: " + ex);
            return 1;
        }
    }
}
