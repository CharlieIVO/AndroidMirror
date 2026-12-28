namespace AndroidMirror.Services;

/// <summary>Textos nuevos de la v1.8 (Archivos/Apps en la app, ventanas de apps, grabación, cámara, notificaciones, rueda). Español → inglés.</summary>
public static class LocStringsV18
{
    public static readonly Dictionary<string, string> En = new()
    {
        // Secciones
        ["Archivos"] = "Files",
        ["Conecta un teléfono para ver sus apps."] = "Connect a phone to see its apps.",
        ["Conecta un teléfono para ver sus archivos."] = "Connect a phone to see its files.",
        ["Íconos reales (se extraen del teléfono)"] = "Real icons (extracted from the phone)",
        ["Opciones de copia"] = "Copy options",
        ["Archivos enviados a Descargas del teléfono"] = "Files sent to the phone's Downloads",
        ["📤 {0} enviado a Descargas del teléfono."] = "📤 {0} sent to the phone's Downloads.",

        // Ventanas de apps / modo inmersivo
        // (v1.8.2)
        ["Para salir: el botón ⧉ del panel izquierdo"] = "To exit: the ⧉ button in the left panel",
        ["Para moverla: arrastra la línea • • • (doble clic = modo inmersivo)"] = "To move it: drag the • • • line (double-click = immersive mode)",
        ["Ventana sin bordes (doble clic en • • • para el modo inmersivo)"] = "Borderless window (double-click • • • for immersive mode)",
        ["Ventana sin bordes (F8 = modo inmersivo: solo la app)"] = "Borderless window (F8 = immersive mode: just the app)",
        ["Ventana sin bordes (F8 = modo inmersivo: solo la pantalla)"] = "Borderless window (F8 = immersive mode: just the screen)",
        ["Abrir la app de pantalla en ventana individual"] = "Open the app on screen in its own window",
        ["Brillo de pantalla"] = "Screen brightness",
        ["Brillo"] = "Brightness",
        ["No se pudo detectar la app en pantalla"] = "Could not detect the app on screen",
        ["Abriendo la app en su ventana…"] = "Opening the app in its window…",
        ["⚠ El teléfono no creó la pantalla virtual; se reintenta en modo de compatibilidad…"] = "⚠ The phone did not create the virtual display; retrying in compatibility mode…",
        ["✖ {0}: el teléfono no permitió crear una pantalla virtual para la app."] = "✖ {0}: the phone did not allow creating a virtual display for the app.",
        ["Este teléfono no permite abrir {0} en una ventana individual (no se pudo crear la pantalla virtual). La app quedó abierta en el teléfono: úsala desde la transmisión principal."] = "This phone does not allow opening {0} in its own window (the virtual display could not be created). The app stayed open on the phone: use it from the main stream.",
        // Ventana de progreso de actualización
        ["Actualizando Android Mirror"] = "Updating Android Mirror",
        ["No cierres esta ventana. La app se reiniciará sola al terminar."] = "Do not close this window. The app will restart on its own when done.",
        ["Buscando la versión más reciente…"] = "Looking for the latest version…",
        ["Descargando la versión {0}…"] = "Downloading version {0}…",
        ["Verificando la descarga…"] = "Verifying the download…",
        ["Revisando el paquete…"] = "Checking the package…",
        ["Deteniendo la transmisión y los procesos…"] = "Stopping the stream and processes…",
        ["Guardando un respaldo de la versión actual…"] = "Saving a backup of the current version…",
        ["Instalando los archivos nuevos…"] = "Installing the new files…",
        ["Listo. Reiniciando Android Mirror…"] = "Done. Restarting Android Mirror…",
        ["No se pudo completar la actualización."] = "The update could not be completed.",
        ["Cerrar"] = "Close",
        // Actualización desde GitHub
        ["Buscar actualizaciones al iniciar (y preguntar si instalarlas)"] = "Check for updates on startup (and ask before installing)",
        ["Instalar automáticamente, sin preguntar"] = "Install automatically, without asking",
        ["Si hay una versión nueva al abrir la app y no estás transmitiendo, se descarga e instala sola (con respaldo)"] = "If there is a new version when the app opens and you are not streaming, it is downloaded and installed on its own (with a backup)",
        ["Buscar actualizaciones ahora"] = "Check for updates now",
        ["Las versiones nuevas se descargan de GitHub (CharlieIVO/AndroidMirror)."] = "New versions are downloaded from GitHub (CharlieIVO/AndroidMirror).",
        ["Buscando actualizaciones…"] = "Checking for updates…",
        ["No se pudo buscar actualizaciones: {0}"] = "Could not check for updates: {0}",
        ["✔ Tienes la última versión ({0})."] = "✔ You have the latest version ({0}).",
        ["Hay una versión nueva: {0} (tienes la {1})."] = "A new version is available: {0} (you have {1}).",
        ["⬆ Versión nueva disponible: {0}"] = "⬆ New version available: {0}",
        ["Actualización automática pospuesta: hay una transmisión en curso."] = "Automatic update postponed: a stream is in progress.",
        ["Hay una versión nueva de Android Mirror: {0}. Ábrela y entra a Configuración → General para actualizar."] = "There is a new Android Mirror version: {0}. Open the app and go to Settings → General to update.",
        ["Hay una versión nueva de Android Mirror: {0} (tienes la {1})."] = "There is a new Android Mirror version: {0} (you have {1}).",
        ["¿Descargarla e instalarla ahora? Se detendrá la transmisión, se guardará un respaldo y la app se reiniciará. Tus ajustes se conservan."] = "Download and install it now? The stream will stop, a backup will be saved and the app will restart. Your settings are kept.",
        ["Descargando la versión {0}… {1:0}%"] = "Downloading version {0}… {1:0}%",
        ["Descargando {0}…"] = "Downloading {0}…",
        ["No se pudo descargar la actualización: {0}"] = "Could not download the update: {0}",
        ["Instalando la actualización…"] = "Installing the update…",
        ["La descarga quedó incompleta."] = "The download is incomplete.",
        ["La descarga está dañada (no coincide la firma SHA-256)."] = "The download is corrupted (SHA-256 does not match).",
        ["Modo inmersivo"] = "Immersive mode",
        ["Modo inmersivo desactivado"] = "Immersive mode off",
        ["Modo inmersivo: solo la app (F8)"] = "Immersive mode: just the app (F8)",
        ["Para salir: F8 o doble clic en la línea • • • de arriba"] = "To exit: F8 or double-click the • • • line at the top",
        ["Para mover la ventana: arrastra esa línea"] = "To move the window: drag that line",
        ["Arrastra para mover · doble clic o F8 para salir del modo inmersivo"] = "Drag to move · double-click or F8 to exit immersive mode",
        ["Regresar al teléfono (la app sigue abierta ahí)"] = "Back to the phone (the app stays open there)",
        ["Reiniciar la app (vuelve a su pantalla de inicio)"] = "Restart the app (back to its start screen)",
        ["Abrir otra app"] = "Open another app",
        ["Captura de esta app"] = "Screenshot of this app",
        ["Grabar video de esta app (clic otra vez para terminar)"] = "Record a video of this app (click again to stop)",
        ["Siempre visible (encima de las demás ventanas)"] = "Always on top",
        ["Pantalla del teléfono apagada (la app sigue en la ventana)"] = "Phone screen off (the app stays in the window)",
        ["📸 Captura guardada en Imágenes\\AndroidMirror"] = "📸 Screenshot saved to Pictures\\AndroidMirror",
        ["📸 Captura de {0}: {1}"] = "📸 Screenshot of {0}: {1}",

        // Grabación rápida
        ["Grabar video de la pantalla (clic otra vez para terminar)"] = "Record a screen video (click again to stop)",
        ["Grabando · clic en ⏺ para terminar"] = "Recording · click ⏺ to stop",
        ["⏺ Grabando · clic en ⏺ otra vez para terminar"] = "⏺ Recording · click ⏺ again to stop",
        ["⏺ Grabación iniciada."] = "⏺ Recording started.",
        ["Guardando el video…"] = "Saving the video…",
        ["No se pudo guardar el video."] = "The video could not be saved.",
        ["🎬 Video guardado: {0}"] = "🎬 Video saved: {0}",
        ["🎬 Video guardado en {0}"] = "🎬 Video saved to {0}",

        // Cámara
        ["Cámara del teléfono"] = "Phone camera",
        ["📷 Cámara del teléfono"] = "📷 Phone camera",
        ["Cámara del teléfono en una ventana"] = "Phone camera in a window",
        ["Abrir cámara"] = "Open camera",
        ["Muestra la cámara en una ventana para enseñar piezas o documentos. Trasera o frontal, girar y tomar fotos. Android 12 o superior."] =
            "Shows the camera in a window to present parts or documents. Back or front, rotate and take photos. Android 12 or later.",
        ["Cámara — {0}"] = "Camera — {0}",
        ["Abriendo la cámara del teléfono…"] = "Opening the phone camera…",
        ["📷 Trasera · cambiar a frontal"] = "📷 Back · switch to front",
        ["📷 Frontal · cambiar a trasera"] = "📷 Front · switch to back",
        ["Girar la imagen"] = "Rotate the image",
        ["Tomar foto (Imágenes\\AndroidMirror)"] = "Take a photo (Pictures\\AndroidMirror)",
        ["📸 Foto guardada: {0}"] = "📸 Photo saved: {0}",
        ["📸 Foto de la cámara guardada en {0}"] = "📸 Camera photo saved to {0}",
        ["📷 Cámara del teléfono abierta."] = "📷 Phone camera opened.",
        ["📷 La cámara se cerró (código {0}). {1}"] = "📷 The camera closed (code {0}). {1}",
        ["No se pudo usar la cámara (requiere Android 12 o superior y que ninguna otra app la esté usando)."] =
            "The camera could not be used (requires Android 12 or later and no other app using it).",

        // Notificaciones
        ["Mostrar las notificaciones del teléfono en Windows"] = "Show phone notifications in Windows",
        ["Mensajes y avisos nuevos de tus apps (no las persistentes ni las silenciosas). Clic en la notificación = abrir esa app en su propia ventana. No aparecen mientras ves la transmisión."] =
            "New messages and alerts from your apps (not ongoing or silent ones). Click the notification = open that app in its own window. They don't appear while you're watching the stream.",
        ["(+{0} más)"] = "(+{0} more)",
        ["🔔 {0}: {1}"] = "🔔 {0}: {1}",

        // Rueda y resolución automática
        ["Teclado y mouse"] = "Keyboard & mouse",
        ["Rueda del mouse como deslizar el dedo"] = "Mouse wheel as a finger swipe",
        ["Funciona en todas las apps (algunas ignoran la rueda normal, p. ej. varias pantallas de Mercado Libre). Ctrl + rueda = desplazamiento normal · Shift + rueda = horizontal"] =
            "Works in every app (some ignore the regular wheel, e.g. several Mercado Libre screens). Ctrl + wheel = regular scroll · Shift + wheel = horizontal",
        ["Automática (según tu monitor)"] = "Automatic (based on your monitor)",
        ["Usa la resolución de tu monitor más grande: se ve igual de nítido con menos retraso y menos trabajo para el teléfono y la PC"] =
            "Uses your largest monitor's resolution: just as sharp, with less lag and less work for the phone and the PC",
        ["📐 Resolución automática: {0} px (según tu monitor)."] = "📐 Automatic resolution: {0} px (based on your monitor).",
    };
}
