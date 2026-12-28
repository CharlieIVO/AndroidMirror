# Android Mirror

Aplicación para Windows (WPF, .NET 11) para **ver y controlar un teléfono Android desde la PC**: transmisión con baja latencia, mouse y teclado, gamepad con el teclado, mapeo táctil para juegos, apps del teléfono en su propia ventana, archivos, cámara, grabación, notificaciones y más.

Usa [scrcpy](https://github.com/Genymobile/scrcpy) (Apache 2.0) y ADB por debajo.

## Descargar

Ve a **[Releases](https://github.com/CharlieIVO/AndroidMirror/releases/latest)** y baja el `.zip` (`AndroidMirror-vX.Y.Z-win-x64.zip`).
No necesita instalación: descomprime **toda** la carpeta y abre `AndroidMirror.exe` (Windows 10/11 de 64 bits).

La app se **actualiza sola desde estos Releases**: al abrirla busca una versión nueva y te pregunta si quieres instalarla
(se puede cambiar a "automática" en *Configuración → General → Actualización*). También puedes actualizar a mano con un `.zip`.

## Escritorio de Android Mirror

Un escritorio tipo Samsung DeX / Windows hecho por la app: barra de tareas con Inicio, apps fijadas y abiertas, bandeja con reloj, batería y ajustes rápidos, y cada app en su propia ventana de Windows. Botón **Móvil / Tablet / PC** para que la app se reacomode al tamaño de la ventana. Se abre desde *Transmisión → Modo de pantalla → Escritorio de Android Mirror* o desde el ícono de la bandeja.

## Preparar el teléfono (una sola vez)

1. *Ajustes → Acerca del teléfono →* toca 7 veces **Número de compilación** (Xiaomi: **Versión de HyperOS / MIUI**).
2. En *Opciones de desarrollador* activa **Depuración USB**.
   Xiaomi: activa también **Depuración USB (ajustes de seguridad)**; sin esto se ve la pantalla pero el mouse y el teclado no funcionan.
3. Conecta el cable y acepta *"¿Permitir depuración USB?"*.

## Ventanas y atajos

| Modo | Cómo |
|---|---|
| Normal | Barra de título y paneles |
| Sin bordes | Botón ⧉ del panel izquierdo (con paneles y la línea • • • para moverla) |
| Inmersivo | **F8**: solo la imagen. Doble clic en • • • alterna inmersivo ⇄ sin bordes |

`F11` pantalla completa · `F1` ayuda (manual completo dentro de la app) · `Ctrl+Alt+H` ocultar paneles.

## Compilar desde el código

Requisitos: SDK de .NET 11 (Windows) o Visual Studio 2026.

1. Descarga [scrcpy 5.1 para Windows](https://github.com/Genymobile/scrcpy/releases) y copia su contenido en `tools/scrcpy-win64-v5.1/`.
2. Abre `AndroidMirror.slnx` y presiona **F5**, o:
   ```
   dotnet build src/AndroidMirror.csproj -c Debug
   ```
   (scrcpy y adb se copian a `bin/.../scrcpy/`).
3. Para publicar la versión portable: `dotnet publish src/AndroidMirror.csproj -c Release -p:PublishProfile=Portable`.

## Publicar una versión nueva (para quien mantiene el proyecto)

1. Sube la versión en `src/AndroidMirror.csproj` (`<Version>`), publica y comprime la carpeta `AndroidMirror` como `AndroidMirror-vX.Y.Z-win-x64.zip`.
2. En GitHub: *Releases → Draft a new release*, etiqueta `vX.Y.Z`, adjunta el `.zip` y publícalo.
   Las copias instaladas lo detectan solas.

## Créditos

- [scrcpy](https://github.com/Genymobile/scrcpy) © Genymobile — Apache License 2.0 (su licencia va incluida en la carpeta `scrcpy/` de cada versión).
- Android Debug Bridge (ADB) © The Android Open Source Project.
