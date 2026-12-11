# GDW Camera & Audio Sender para Windows

Aplicación para Windows 10/11. Permite elegir y guardar una cámara y un
micrófono, abrir una vista previa local de la cámara con el botón del ojo y
comprobar la señal de entrada del micrófono con un medidor en vivo. Estas
pruebas locales funcionan sin conectar la Mac. El video se captura y envía solo
mientras la vista previa de Windows o la vista previa de Mac está encendida; la
vista previa de Mac se refleja en Windows. Al apagar la vista previa, la cámara
se libera y el envío de video se detiene, aunque Meet mantenga abierta la cámara
virtual. El audio continúa por separado. Al cerrar la ventana permanece
en el área de notificación; desde allí se puede volver a abrir o salir. La opción
de inicio automático ejecuta la aplicación oculta al iniciar sesión.

## Ejecutar desde código

Requiere .NET 8 SDK y Windows:

```powershell
dotnet run --project ShareCameraAudioSender.csproj
```

## Usar el ejecutable portable

Descarga el EXE desde la [GitHub Release oficial](https://github.com/josecruzchavez/CameraAudioShare/releases)
y guárdalo en una carpeta permanente de tu usuario, por ejemplo
`%LOCALAPPDATA%\Programs\GDW-CameraAudioShare`. No requiere instalación ni una
carpeta protegida como `Program Files`; puedes crear un acceso directo al EXE.
Tus preferencias se guardan por separado en `%AppData%`.

Para actualizar, sal completamente desde el icono del área de notificación,
descarga el EXE nuevo desde la release oficial y reemplaza el anterior en esa
misma carpeta. Windows puede mostrar SmartScreen porque el EXE no tiene firma
de código; verifica que lo descargaste desde la release oficial.
La opción de inicio automático se guarda en el registro de tu usuario de
Windows, no dentro del EXE. Configúrala después de elegir la carpeta definitiva;
si mueves el archivo más adelante, ejecútalo una vez desde la nueva ubicación
para actualizar la ruta de inicio.

## Preparar el ejecutable para publicar

Consulta [`docs/releasing.md`](../docs/releasing.md) para el flujo de
publicación conjunta. El emisor se distribuye como un único ejecutable portable.
Comprueba si hay una versión más reciente al iniciarse cuando ya pasaron 72
horas desde la última consulta y, mientras permanece abierto, cada 72 horas.
Cuando encuentra una versión nueva muestra un aviso con el enlace a GitHub
Releases. La descarga e instalación siguen siendo manuales; no instala ni
reemplaza actualizaciones automáticamente.
La versión instalada también aparece en la pestaña «Acerca de».

Desde PowerShell, ejecuta:

```powershell
.\publish-windows.ps1 -Version 1.0.0
```

El script compila un ejecutable autocontenido en
`publish\<versión>\GDW_Camera_Audio_Share.exe` y copia el archivo final a
`releases\<versión>\GDW-CameraAudioShare-Windows-x64.exe`. Esa carpeta debe
contener únicamente ese EXE; se publica como el único asset de Windows en la
GitHub Release. El usuario lo ejecuta directamente y descarga manualmente una
nueva versión cuando se publica. No se genera un instalador ni un paquete de
actualización. La app registra los errores de consulta en
`%AppData%\GDW\ShareCameraAudio\logs\updates.log`.

La app enumera cámaras mediante OpenCvSharp y obtiene sus nombres desde
DirectShow; los micrófonos se enumeran como dispositivos de captura WASAPI.
La captura de audio usa WASAPI compartido con conversión al formato PCM mono de
48 kHz y 16 bits que transmite la app. La selección del micrófono se guarda por
identificador de endpoint para conservarla aunque cambie el orden de los
dispositivos. La selección y la identidad confiable de la Mac se guardan en
`%AppData%\GDW\ShareCameraAudio\settings.json`; los dispositivos elegidos se
guardan automáticamente al cambiar la selección. Si cambia el índice de un
dispositivo entre ejecuciones, la app intenta restaurarlo por su nombre cuando
ese nombre es único.
Si usas NVIDIA Broadcast, selecciona en la lista la cámara o el micrófono
virtual de NVIDIA Broadcast para probar y transmitir la señal ya procesada.
La vista previa de la cámara y el medidor muestran la misma captura local que
se envía cuando la Mac está conectada. El interruptor de vista previa de Mac
también activa o apaga esta vista previa de Windows.
Al cambiar el interruptor local de Windows, el estado se sincroniza con Mac.
Los cambios recibidos desde Mac no se reenvían, y no se envía un estado inicial
al conectar.
Si la vista previa local está encendida y funciona, y el medidor reacciona al
hablar, pero la Mac no recibe video o audio, la captura de Windows sí está
generando señal y conviene
revisar la recepción en macOS. Si alguna prueba local falla, revisa el dispositivo
seleccionado, NVIDIA Broadcast y los permisos de privacidad de Windows.

El emisor busca el receptor automáticamente en la red local. En el primer
emparejamiento, Windows pide confirmar la Mac y el receptor pide aprobar la PC.
Después de aprobar ambos equipos una vez, se conectan y reconectan
automáticamente. Ambos deben estar en la misma red local.
La conexión intenta primero los adaptadores Ethernet IPv4 activos y enlaza el
socket a la dirección local de cada adaptador; Wi-Fi queda como respaldo y no
se desactiva. El estado de conexión muestra la interfaz y las direcciones usadas.
El diagnóstico de captura muestra discretamente las dimensiones de origen y los
FPS medidos de los cuadros procesados por Windows. Para confirmar la recepción
remota, verifica que el contador de video recibido aumente en la Mac.
Para emparejar otra Mac, usa «Cambiar Mac» en la sección de conexión; la app
desconecta y olvida la identidad guardada. Confirma la Mac que quieras enlazar;
si aparece la anterior y deseas usar otra, rechaza esa solicitud para continuar
la búsqueda.

La conexión segura por sí sola no inicia el video: la captura y transmisión de
cámara dependen del estado de la vista previa, no de que Meet active GDW Virtual
Camera. El selector de resolución permite enviar 720p (1280 × 720, opción
predeterminada) o 1080p (1920 × 1080) a 60 cuadros por segundo. JPEG es la
codificación predeterminada. H.264 NVENC y AV1 NVENC son opciones por
hardware que requieren FFmpeg y una GPU NVIDIA compatible; `ffmpeg.exe` debe
incluir `h264_nvenc` y `av1_nvenc`, y estar disponible en `PATH`, junto a la app
o mediante `GDW_FFMPEG_PATH`. No se incluye FFmpeg en el paquete.
H.264 usa el tipo de cuadro 5 y AV1 el tipo 6 dentro del mismo canal TCP
autenticado y cifrado con AES-GCM; el receptor Mac decodifica ambos formatos.
AV1 se transmite como un cuadro OBU por mensaje, sin la cabecera IVF ni su
cabecera de cuadro. Si FFmpeg o NVENC no puede iniciar,
el emisor informa el error y continúa con JPEG. La resolución y codificación
elegidas se conservan en los ajustes. Si la cámara
no admite el modo de captura elegido, se selecciona el formato disponible más
cercano y se ajusta la salida a la resolución seleccionada. El audio se envía
como PCM mono de 48 kHz y 16 bits. Si falta o se desconecta la cámara, se envía
una imagen genérica en la resolución seleccionada mientras la vista previa esté
encendida; si falta el micrófono, se envía silencio. El botón «Reiniciar audio»
vuelve a abrir la captura WASAPI sin reiniciar la cámara. El receptor Mac muestra
la vista previa y el estado de recepción.
El emisor conserva el orden de los bloques PCM y limita la cola a 25 bloques;
si se llena, descarta los más antiguos y contabiliza esos descartes. El
emisor conserva solo el cuadro de video más reciente mientras espera para
enviarlo, reemplazando cuadros obsoletos si la conexión se atrasa. El diagnóstico
muestra los contadores de audio y video, demoras de cola y envío, intervalos
entre cuadros de video, espera del audio por la escritura y bytes pendientes.
La captura intenta primero Windows Media Capture y luego abre el filtro
DirectShow por su nombre exacto; esto permite probar cámaras virtuales que no
aparecen en la enumeración de Media Capture. Si ambas rutas no están disponibles,
recurre a OpenCV y prueba DirectShow y Media Foundation con los formatos
predeterminado, MJPG y YUY2.

La app receptora de macOS publica la señal como GDW Virtual Camera y GDW Virtual
Microphone. Son dispositivos independientes y se pueden seleccionar juntos o
por separado en Zoom, FaceTime y otras aplicaciones. Consulta
[`macos-receiver/README.md`](../macos-receiver/README.md) para instalarlos y
activarlos.
