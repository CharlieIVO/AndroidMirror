namespace AndroidMirror.Services;

/// <summary>Textos nuevos de la v1.4 (ventana de transmisión, gamepad, actualización). Español → inglés.</summary>
public static class LocStringsV14
{
    public static readonly Dictionary<string, string> En = new()
    {
        // Configuración
        ["Ocultar la configuración al transmitir"] = "Hide settings while streaming",
        ["Al iniciar, solo queda la ventana de la pantalla. La configuración se abre desde la bandeja o con 🛠"] =
            "When streaming starts only the screen window stays open. Open settings from the tray or with 🛠",
        ["Ventana de transmisión siempre visible"] = "Streaming window always on top",
        ["La ventana con la pantalla del teléfono queda encima de las demás"] = "The phone screen window stays on top of other windows",
        ["⚙ Configuración"] = "⚙ Settings",

        // Ventana de transmisión
        ["Cambiar entre teclado y gamepad"] = "Switch between keyboard and gamepad",
        ["Abrir la configuración"] = "Open settings",
        ["Detener transmisión"] = "Stop streaming",
        ["🎮 Modo gamepad"] = "🎮 Gamepad mode",
        ["⌨ Modo teclado"] = "⌨ Keyboard mode",

        // Tarjeta gamepad
        ["🎮 Gamepad"] = "🎮 Gamepad",
        ["Simula un control con el teclado. Cambia entre teclado y gamepad con el botón 🎮 de la ventana de transmisión o con el atajo."] =
            "Simulates a controller with the keyboard. Switch between keyboard and gamepad with the 🎮 button in the streaming window or with the shortcut.",
        ["Modelo"] = "Model",
        ["Atajo"] = "Shortcut",
        ["Retro (flechas)"] = "Retro (arrows)",
        ["⌨ Configurar teclas del gamepad"] = "⌨ Configure gamepad keys",
        ["Stick izq."] = "Left stick",
        ["(teclas personalizadas)"] = "(custom keys)",
        ["Inicia la transmisión para usar el gamepad."] = "Start streaming to use the gamepad.",
        ["⌨ Modo teclado."] = "⌨ Keyboard mode.",
        ["Creando el control virtual en el teléfono…"] = "Creating the virtual controller on the phone…",
        ["No se pudo crear el gamepad: {0}"] = "Could not create the gamepad: {0}",
        ["🎮 Modo gamepad ({0}). Atajo para volver al teclado: {1}"] = "🎮 Gamepad mode ({0}). Shortcut to go back to keyboard: {1}",
        ["🎮 Teclas del gamepad guardadas."] = "🎮 Gamepad keys saved.",

        // Ventana de configuración del gamepad
        ["Configurar teclas del gamepad"] = "Configure gamepad keys",
        ["Restablecer teclas del preset"] = "Reset preset keys",
        ["Guardar"] = "Save",
        ["Cancelar"] = "Cancel",
        ["Haz clic en un botón y presiona la tecla nueva. Supr = sin tecla · Esc = cancelar."] =
            "Click a button and press the new key. Delete = no key · Esc = cancel.",
        ["…presiona una tecla…"] = "…press a key…",
        ["Espacio"] = "Space",
        ["Retroceso"] = "Backspace",
        ["Shift izq."] = "Left Shift",
        ["Shift der."] = "Right Shift",
        ["Ctrl izq."] = "Left Ctrl",
        ["Ctrl der."] = "Right Ctrl",
        ["Alt izq."] = "Left Alt",
        ["Alt der."] = "Right Alt",
        ["Fin"] = "End",

        // Nombres de los controles
        ["Stick izq. ↑"] = "Left stick ↑", ["Stick izq. ↓"] = "Left stick ↓",
        ["Stick izq. ←"] = "Left stick ←", ["Stick izq. →"] = "Left stick →",
        ["Stick der. ↑"] = "Right stick ↑", ["Stick der. ↓"] = "Right stick ↓",
        ["Stick der. ←"] = "Right stick ←", ["Stick der. →"] = "Right stick →",
        ["Cruceta ↑"] = "D-pad ↑", ["Cruceta ↓"] = "D-pad ↓", ["Cruceta ←"] = "D-pad ←", ["Cruceta →"] = "D-pad →",
        ["LS (clic)"] = "LS (click)", ["RS (clic)"] = "RS (click)",
        ["L (clic)"] = "L (click)", ["R (clic)"] = "R (click)",
        ["✕ Cruz"] = "✕ Cross", ["○ Círculo"] = "○ Circle", ["□ Cuadrado"] = "□ Square", ["△ Triángulo"] = "△ Triangle",
        ["B (abajo)"] = "B (bottom)", ["A (derecha)"] = "A (right)", ["Y (izquierda)"] = "Y (left)", ["X (arriba)"] = "X (top)",

        // Actualización
        ["⬆ Actualización"] = "⬆ Update",
        ["Actualizar desde archivo .zip…"] = "Update from .zip file…",
        ["Se guarda un respaldo de la versión actual y se conservan todos tus ajustes."] =
            "A backup of the current version is saved and all your settings are kept.",
        ["Versión instalada: {0}"] = "Installed version: {0}",
        ["Actualización de Android Mirror (*.zip)|*.zip"] = "Android Mirror update (*.zip)|*.zip",
        ["Revisando el archivo de actualización…"] = "Checking the update file…",
        ["Actualización no válida: {0}"] = "Invalid update: {0}",
        ["El archivo no contiene AndroidMirror.exe."] = "The file does not contain AndroidMirror.exe.",
        ["El archivo no contiene la carpeta scrcpy completa."] = "The file does not contain the complete scrcpy folder.",
        ["¿Actualizar Android Mirror de la versión {0} a la {1}?"] = "Update Android Mirror from version {0} to {1}?",
        ["La versión del archivo no es más nueva que la instalada."] = "The file's version is not newer than the installed one.",
        ["Se detendrá la transmisión, se guardará un respaldo de la versión actual y la app se reiniciará. Tus ajustes se conservan."] =
            "Streaming will stop, a backup of the current version will be saved and the app will restart. Your settings are kept.",
        ["Preparando la actualización…"] = "Preparing the update…",
        ["Respaldo guardado en: {0}"] = "Backup saved to: {0}",
        ["No se pudo actualizar: {0}"] = "Could not update: {0}",
        ["Actualización instalada. Reiniciando…"] = "Update installed. Restarting…",
        ["✔ Android Mirror se actualizó de la versión {0} a la {1}. Tus ajustes se conservaron."] =
            "✔ Android Mirror was updated from version {0} to {1}. Your settings were kept.",
    };
}
