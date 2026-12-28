namespace AndroidMirror.Services;

/// <summary>Diccionario español → inglés. La clave es el texto exacto en español.</summary>
public static class LocStrings
{
    public static readonly Dictionary<string, string> En = new()
    {
        // ---------------- Ventana principal (XAML) ----------------
        ["⚙ Preferencias"] = "⚙ Preferences",
        ["Idioma"] = "Language",
        ["Iniciar con Windows (en la bandeja)"] = "Start with Windows (in the tray)",
        ["Al cerrar la ventana, seguir en la bandeja"] = "Keep running in the tray when closed",
        ["Al conectar este teléfono"] = "When this phone connects",
        ["Preguntar si quiero transmitir"] = "Ask me whether to stream",
        ["Transmitir automáticamente"] = "Stream automatically",
        ["No hacer nada"] = "Do nothing",
        ["Las opciones de transmisión y pantalla se guardan para cada teléfono."] =
            "Streaming and screen options are saved for each phone.",

        ["📱 Dispositivo"] = "📱 Device",
        ["Buscar dispositivos"] = "Search for devices",
        ["🎥 Transmisión"] = "🎥 Streaming",
        ["Resolución video"] = "Video resolution",
        ["Tamaño del video transmitido a la PC (no cambia la pantalla del teléfono)"] =
            "Size of the video sent to the PC (does not change the phone screen)",
        ["Nativa"] = "Native",
        ["Calidad (bitrate)"] = "Quality (bitrate)",
        ["FPS máx."] = "Max FPS",
        ["Teclado de la PC"] = "PC keyboard",
        ["Teclado físico (UHID) — recomendado"] = "Physical keyboard (UHID) — recommended",
        ["Simula un teclado USB real: números, símbolos y atajos funcionan siempre."] =
            "Simulates a real USB keyboard: numbers, symbols and shortcuts always work.",
        ["Teclado físico por USB (AOA)"] = "Physical keyboard over USB (AOA)",
        ["Alternativa a UHID. Solo funciona por cable USB."] = "Alternative to UHID. Works over USB cable only.",
        ["Compatibilidad (SDK)"] = "Compatibility (SDK)",
        ["Modo antiguo. En ventana integrada los números/símbolos pueden no llegar."] =
            "Legacy mode. In the embedded window numbers/symbols may not arrive.",
        ["Ocultar teclado del teléfono al escribir"] = "Hide the phone keyboard while typing",
        ["Android detecta el teclado físico y oculta el teclado en pantalla. Se restaura al detener."] =
            "Android detects the physical keyboard and hides the on-screen keyboard. Restored when you stop.",
        ["⌨ Distribución del teclado (idioma)"] = "⌨ Keyboard layout (language)",
        ["Abre en el teléfono: Teclado físico → elige Español (Latinoamérica) u otro"] =
            "Opens on the phone: Physical keyboard → choose English (US) or another layout",
        ["Mostrar dentro de esta ventana"] = "Show inside this window",
        ["Desmárcala para usar una ventana flotante (también con la transmisión activa)"] =
            "Uncheck it to use a floating window (also while streaming)",
        ["Transmitir audio (Android 11+)"] = "Stream audio (Android 11+)",
        ["Mantener el teléfono despierto"] = "Keep the phone awake",
        ["Apagar la pantalla del teléfono"] = "Turn off the phone screen",
        ["Ventana flotante siempre visible"] = "Always-on-top floating window",
        ["Saca la pantalla del teléfono a una ventana aparte que queda encima de las demás"] =
            "Moves the phone screen to a separate window that stays on top of the others",
        ["Grabar video (.mp4)"] = "Record video (.mp4)",
        ["▶ Iniciar"] = "▶ Start",
        ["■ Detener"] = "■ Stop",

        ["🖥 Pantalla del teléfono"] = "🖥 Phone screen",
        ["Formato"] = "Aspect ratio",
        ["Original del teléfono"] = "Phone's original",
        ["4:3 (clásico / tablet)"] = "4:3 (classic / tablet)",
        ["16:9 (panorámico)"] = "16:9 (widescreen)",
        ["21:9 (ultra panorámico)"] = "21:9 (ultra-wide)",
        ["1:1 (cuadrado)"] = "1:1 (square)",
        ["Resolución"] = "Resolution",
        ["Ancho de la pantalla en vertical (lado corto)"] = "Screen width in portrait (short side)",
        ["Resolución personalizada"] = "Custom resolution",
        ["Ancho (px)"] = "Width (px)",
        ["Alto (px)"] = "Height (px)",
        ["Ajustar DPI automáticamente"] = "Adjust DPI automatically",
        ["Mantiene el tamaño de textos e íconos al cambiar la resolución"] =
            "Keeps text and icon size when changing the resolution",
        ["DPI (densidad)"] = "DPI (density)",
        ["Aplicar"] = "Apply",
        ["Restablecer"] = "Reset",
        ["Aplicar esta resolución al iniciar la transmisión"] = "Apply this resolution when streaming starts",
        ["Se restaura la original al detener, cerrar o desconectar."] =
            "The original is restored when you stop, close or disconnect.",

        ["📶 Conexión Wi-Fi"] = "📶 Wi-Fi connection",
        ["Opción 1: con el teléfono conectado por USB, actívala y luego desconecta el cable."] =
            "Option 1: with the phone connected via USB, enable it and then unplug the cable.",
        ["Activar Wi-Fi desde USB"] = "Enable Wi-Fi from USB",
        ["Opción 2: conectar directo a una IP (puerto 5555 por defecto)."] =
            "Option 2: connect directly to an IP (port 5555 by default).",
        ["Ej. 192.168.1.50 o 192.168.1.50:5555"] = "e.g. 192.168.1.50 or 192.168.1.50:5555",
        ["Conectar"] = "Connect",
        ["Desconectar Wi-Fi"] = "Disconnect Wi-Fi",
        ["Emparejar (Android 11+, depuración inalámbrica)"] = "Pair (Android 11+, wireless debugging)",
        ["IP:puerto de emparejamiento"] = "Pairing IP:port",
        ["Ej. 192.168.1.50:37123"] = "e.g. 192.168.1.50:37123",
        ["Código de 6 dígitos"] = "6-digit code",
        ["Emparejar"] = "Pair",

        ["🧰 Herramientas"] = "🧰 Tools",
        ["📦 Instalar APK"] = "📦 Install APK",
        ["📁 Enviar archivo"] = "📁 Send file",
        ["📷 Captura"] = "📷 Screenshot",
        ["🗂 Abrir capturas"] = "🗂 Open screenshots",
        ["Escribir texto en el teléfono"] = "Type text on the phone",
        ["Enviar"] = "Send",
        ["Comando adb shell"] = "adb shell command",
        ["Ej. getprop ro.product.model"] = "e.g. getprop ro.product.model",
        ["Ejecutar"] = "Run",
        ["ℹ Información del teléfono"] = "ℹ Phone information",

        ["Encender / apagar pantalla"] = "Screen on / off",
        ["Subir volumen"] = "Volume up",
        ["Bajar volumen"] = "Volume down",
        ["Silenciar"] = "Mute",
        ["Atrás"] = "Back",
        ["Inicio"] = "Home",
        ["Aplicaciones recientes"] = "Recent apps",
        ["Panel de notificaciones"] = "Notifications panel",
        ["Ajustes rápidos"] = "Quick settings",
        ["Cerrar paneles"] = "Close panels",
        ["Rotar pantalla"] = "Rotate screen",
        ["Captura de pantalla"] = "Screenshot",
        ["Reproducir / pausar"] = "Play / pause",
        ["Dar foco del teclado a la pantalla"] = "Give keyboard focus to the screen",
        ["Ventana flotante / acoplar a esta ventana"] = "Floating window / dock to this window",
        ["Registro"] = "Log",
        ["Limpiar"] = "Clear",

        // ---------------- Estado del dispositivo ----------------
        ["Conecta tu teléfono por USB con la depuración USB activada."] =
            "Connect your phone via USB with USB debugging enabled.",
        ["⚠ Acepta el aviso \"¿Permitir depuración USB?\" en el teléfono."] =
            "⚠ Accept the \"Allow USB debugging?\" prompt on the phone.",
        ["⚠ Dispositivo sin conexión. Desconecta y vuelve a conectar el cable."] =
            "⚠ Device offline. Unplug and reconnect the cable.",
        ["Conectado por Wi-Fi"] = "Connected via Wi-Fi",
        ["Conectado por USB"] = "Connected via USB",
        [" — transmitiendo"] = " — streaming",
        ["Estado: {0}"] = "Status: {0}",
        ["Selecciona un dispositivo conectado y autorizado."] = "Select a connected and authorized device.",

        // ---------------- Registro / mensajes ----------------
        ["Android Mirror listo. Buscando dispositivos…"] = "Android Mirror ready. Looking for devices…",
        ["ERROR: no se encontró scrcpy/adb en {0}"] = "ERROR: scrcpy/adb not found in {0}",
        ["No se encontraron scrcpy.exe / adb.exe en:\n{0}"] = "scrcpy.exe / adb.exe were not found in:\n{0}",
        ["No hay dispositivos. Revisa el cable y que la 'Depuración USB' esté activada."] =
            "No devices. Check the cable and that 'USB debugging' is enabled.",
        ["{0} dispositivo(s) encontrado(s)."] = "{0} device(s) found.",
        ["Error al buscar dispositivos: {0}"] = "Error while looking for devices: {0}",
        ["📱 Conectado: {0}"] = "📱 Connected: {0}",
        ["🔌 Desconectado: {0}"] = "🔌 Disconnected: {0}",
        ["Perfil cargado para {0}."] = "Profile loaded for {0}.",

        ["Selecciona un dispositivo y presiona ▶ Iniciar"] = "Select a device and press ▶ Start",
        ["Iniciando transmisión de {0}…"] = "Starting stream from {0}…",
        ["Conectando con el teléfono…"] = "Connecting to the phone…",
        ["No se encontró la ventana de scrcpy a tiempo."] = "The scrcpy window was not found in time.",
        ["Transmisión iniciada. Usa el mouse y el teclado directamente sobre la pantalla."] =
            "Streaming started. Use the mouse and keyboard directly on the screen.",
        ["Error al iniciar scrcpy: {0}"] = "Error starting scrcpy: {0}",
        ["Deteniendo transmisión…"] = "Stopping stream…",
        ["Transmisión detenida. Presiona ▶ Iniciar para volver a conectar."] =
            "Streaming stopped. Press ▶ Start to connect again.",
        ["La transmisión terminó (código {0}). Revisa el registro."] = "Streaming ended (code {0}). Check the log.",
        ["Transmisión finalizada (código {0})."] = "Streaming finished (code {0}).",
        ["Video guardado en: {0}"] = "Video saved to: {0}",
        ["↩ Teléfono restaurado: multimedia en pausa, resolución y teclado originales."] =
            "↩ Phone restored: media paused, original resolution and keyboard.",

        ["La pantalla está en una ventana flotante siempre visible.\nPresiona ⧉ para regresarla aquí."] =
            "The screen is in an always-on-top floating window.\nPress ⧉ to bring it back here.",
        ["La pantalla está en una ventana flotante.\nPresiona ⧉ para regresarla aquí."] =
            "The screen is in a floating window.\nPress ⧉ to bring it back here.",
        ["Pantalla en ventana flotante siempre visible."] = "Screen in always-on-top floating window.",
        ["Pantalla en ventana flotante."] = "Screen in floating window.",
        ["Pantalla acoplada a la ventana principal."] = "Screen docked to the main window.",
        ["Siempre visible: activado."] = "Always on top: on.",
        ["Siempre visible: desactivado."] = "Always on top: off.",

        ["No se pudo cambiar el ajuste del teclado en pantalla. En Xiaomi activa 'Depuración USB (ajustes de seguridad)'. Detalle: {0}"] =
            "Could not change the on-screen keyboard setting. On Xiaomi enable 'USB debugging (Security settings)'. Details: {0}",
        ["⌨ Teclado en pantalla: se ocultará al usar el teclado de la PC."] =
            "⌨ On-screen keyboard: hidden while using the PC keyboard.",
        ["⌨ Teclado en pantalla: se mostrará también con el teclado de la PC."] =
            "⌨ On-screen keyboard: also shown with the PC keyboard.",
        ["Sugerencia: inicia la transmisión primero; el teclado de la PC solo aparece en esa pantalla mientras está conectado."] =
            "Tip: start streaming first; the PC keyboard only appears on that screen while connected.",
        ["Abierto en el teléfono: Teclado físico. Elige el teclado de scrcpy → Español (Latinoamérica) o el que uses."] =
            "Opened on the phone: Physical keyboard. Choose the scrcpy keyboard → English (US) or the layout you use.",
        ["Rotación: horizontal"] = "Rotation: landscape",
        ["Rotación: vertical"] = "Rotation: portrait",

        ["Conecta un dispositivo para ver su resolución."] = "Connect a device to see its resolution.",
        ["No se pudo leer la resolución del teléfono."] = "Could not read the phone's resolution.",
        ["Física: {0} × {1} · {2} dpi ({3})"] = "Physical: {0} × {1} · {2} dpi ({3})",
        ["\nActual: {0} × {1} · {2} dpi ({3}) — modificada"] = "\nCurrent: {0} × {1} · {2} dpi ({3}) — modified",
        ["\nActual: sin cambios"] = "\nCurrent: unchanged",
        ["Error al leer la pantalla: {0}"] = "Error reading the screen: {0}",
        ["Escribe ancho y alto en píxeles."] = "Enter width and height in pixels.",
        ["Usa valores entre 240 y 8192 px."] = "Use values between 240 and 8192 px.",
        ["DPI inválido (72–1000)."] = "Invalid DPI (72–1000).",
        ["Nueva: {0} × {1} ({2}) · {3} dpi"] = "New: {0} × {1} ({2}) · {3} dpi",
        ["No se pudo leer la pantalla del teléfono."] = "Could not read the phone screen.",
        ["No se pudo leer la configuración actual; no se aplicó ningún cambio."] =
            "Could not read the current configuration; no change was applied.",
        ["Aplicando pantalla {0} × {1} · {2} dpi…"] = "Applying screen {0} × {1} · {2} dpi…",
        ["No se pudo cambiar la pantalla: {0}\n(En Xiaomi activa 'Depuración USB (ajustes de seguridad)')."] =
            "Could not change the screen: {0}\n(On Xiaomi enable 'USB debugging (Security settings)').",
        ["Pantalla del teléfono: {0} × {1} ({2}) · {3} dpi."] = "Phone screen: {0} × {1} ({2}) · {3} dpi.",
        ["✔ Resolución aplicada. Se restaurará la original al detener, cerrar o desconectar."] =
            "✔ Resolution applied. The original will be restored when you stop, close or disconnect.",
        ["↩ Cambio revertido."] = "↩ Change reverted.",
        ["Pantalla restablecida a la resolución y DPI originales."] = "Screen reset to the original resolution and DPI.",

        ["¿Mantener esta configuración de pantalla?"] = "Keep these display settings?",
        ["Mantener cambios"] = "Keep changes",
        ["Revertir"] = "Revert",
        ["Se revertirá automáticamente en {0} s."] = "Reverting automatically in {0} s.",

        ["Este dispositivo ya está conectado por Wi-Fi."] = "This device is already connected via Wi-Fi.",
        ["Obteniendo la IP Wi-Fi del teléfono…"] = "Getting the phone's Wi-Fi IP…",
        ["No se encontró IP. Verifica que el teléfono esté conectado a Wi-Fi (misma red que la PC)."] =
            "No IP found. Make sure the phone is on Wi-Fi (same network as the PC).",
        ["Se detiene la transmisión USB para cambiar a Wi-Fi…"] = "Stopping the USB stream to switch to Wi-Fi…",
        ["IP del teléfono: {0}. Activando ADB por TCP (puerto 5555)…"] =
            "Phone IP: {0}. Enabling ADB over TCP (port 5555)…",
        ["✔ Listo. Ya puedes desconectar el cable USB y presionar ▶ Iniciar."] =
            "✔ Done. You can now unplug the USB cable and press ▶ Start.",
        ["Escribe la IP del teléfono."] = "Enter the phone's IP.",
        ["Conectando a {0}…"] = "Connecting to {0}…",
        ["En el teléfono: Opciones de desarrollador → Depuración inalámbrica → Vincular con código. Escribe la IP:puerto y el código que aparecen."] =
            "On the phone: Developer options → Wireless debugging → Pair with code. Enter the IP:port and the code shown.",
        ["Emparejado. Ahora conecta con la IP:puerto que muestra 'Depuración inalámbrica' (es un puerto distinto al de emparejamiento)."] =
            "Paired. Now connect using the IP:port shown in 'Wireless debugging' (a different port than the pairing one).",

        ["📷 Captura guardada y copiada al portapapeles: {0}"] = "📷 Screenshot saved and copied to clipboard: {0}",
        ["Aplicaciones Android (*.apk)|*.apk"] = "Android apps (*.apk)|*.apk",
        ["Todos los archivos (*.*)|*.*"] = "All files (*.*)|*.*",
        ["Instalando {0}…"] = "Installing {0}…",
        ["Enviando {0} a /sdcard/Download/…"] = "Sending {0} to /sdcard/Download/…",
        ["Aviso: 'input text' no admite acentos/emojis; escribe esos caracteres directamente en la pantalla."] =
            "Note: 'input text' does not support accents/emojis; type those characters directly on the screen.",
        ["(sin salida, código {0})"] = "(no output, code {0})",
        ["ℹ Información del teléfono:\n{0}"] = "ℹ Phone information:\n{0}",

        // ---------------- Bandeja / preferencias ----------------
        ["Android Mirror sigue en la bandeja. Haz doble clic en el ícono para abrirla."] =
            "Android Mirror is still running in the tray. Double-click the icon to open it.",
        ["Abrir Android Mirror"] = "Open Android Mirror",
        ["▶ Iniciar transmisión"] = "▶ Start streaming",
        ["■ Detener transmisión"] = "■ Stop streaming",
        ["Salir"] = "Exit",
        ["Inicio con Windows: activado."] = "Start with Windows: on.",
        ["Inicio con Windows: desactivado."] = "Start with Windows: off.",
        ["No se pudo cambiar el inicio con Windows: {0}"] = "Could not change start with Windows: {0}",

        ["Teléfono conectado"] = "Phone connected",
        ["Se conectó {0}.\n¿Quieres comenzar a transmitir la pantalla?"] =
            "{0} was connected.\nDo you want to start streaming its screen?",
        ["Transmitir"] = "Stream",
        ["Ahora no"] = "Not now",
        ["Transmitir automáticamente la próxima vez con este teléfono"] =
            "Stream automatically next time with this phone",
        ["▶ Transmisión automática para {0}."] = "▶ Auto-streaming {0}.",

        // ---------------- v1.3: audio y video ----------------
        ["Códec de video"] = "Video codec",
        ["H.265 (más calidad)"] = "H.265 (higher quality)",
        ["Mejor imagen con el mismo bitrate. Recomendado en teléfonos recientes."] =
            "Better image at the same bitrate. Recommended for recent phones.",
        ["Fluidez"] = "Smoothness",
        ["Un pequeño retraso suaviza los saltos de imagen (animaciones entrecortadas)"] =
            "A small delay smooths out frame jumps (choppy animations)",
        ["Mínima latencia"] = "Lowest latency",
        ["Suave (+50 ms)"] = "Smooth (+50 ms)",
        ["Muy suave (+100 ms)"] = "Very smooth (+100 ms)",
        ["Automático (recomendado)"] = "Automatic (recommended)",
        ["Si hay audífonos conectados al teléfono, el sonido se queda en el teléfono; si no, se escucha en la PC."] =
            "If headphones are connected to the phone, sound stays on the phone; otherwise it plays on the PC.",
        ["Escuchar en la PC"] = "Play on the PC",
        ["Escuchar en la PC y en el teléfono"] = "Play on the PC and the phone",
        ["Android 13+. El teléfono sigue sonando normalmente."] = "Android 13+. The phone keeps playing normally.",
        ["Solo en el teléfono (no transmitir)"] = "Phone only (don't stream)",
        ["Más búfer = menos microcortes, pero un poco más de retraso"] =
            "More buffer = fewer dropouts, but slightly more delay",
        ["Audio: baja latencia (50 ms)"] = "Audio: low latency (50 ms)",
        ["Audio: equilibrado (120 ms)"] = "Audio: balanced (120 ms)",
        ["Audio: máxima estabilidad (250 ms)"] = "Audio: maximum stability (250 ms)",
        ["Audio: requiere Android 11 o superior; se transmite solo video."] =
            "Audio: requires Android 11 or later; streaming video only.",
        ["Audio: se queda en el teléfono (no se transmite)."] = "Audio: stays on the phone (not streamed).",
        ["Audio en PC y teléfono requiere Android 13+; se escuchará solo en la PC."] =
            "Audio on PC and phone requires Android 13+; it will play on the PC only.",
        ["Audio: en la PC y en el teléfono."] = "Audio: on the PC and the phone.",
        ["Audio: en la PC."] = "Audio: on the PC.",
        ["Audio automático: hay audífonos conectados al teléfono → el sonido se queda en el teléfono."] =
            "Automatic audio: headphones connected to the phone → sound stays on the phone.",
        ["Audio automático: sin audífonos en el teléfono → el sonido se escucha en la PC."] =
            "Automatic audio: no headphones on the phone → sound plays on the PC.",
    };
}
