# GDW-ShareCameraAudio para Windows

Aplicación para Windows 10/11. Permite elegir y guardar una cámara y un
micrófono. Al cerrar la ventana permanece en el área de notificación; desde
allí se puede volver a abrir o salir. La opción de inicio automático ejecuta
la aplicación oculta al iniciar sesión.

## Ejecutar

Requiere .NET 8 SDK y Windows:

```powershell
dotnet run --project ShareCameraAudioSender.csproj
```

La app enumera cámaras mediante OpenCvSharp y obtiene sus nombres desde
DirectShow; los micrófonos se enumeran mediante NAudio. La selección y la
identidad confiable de la Mac se guardan en `%AppData%\GDW\ShareCameraAudio\settings.json`.

El emisor busca el receptor automáticamente en la red local. En el primer
emparejamiento, Windows pide confirmar la Mac y el receptor pide aprobar la PC.
Después de aprobar ambos equipos una vez, se conectan y reconectan
automáticamente. Ambos deben estar en la misma red local.

Al establecer la conexión segura, la captura y transmisión empiezan
automáticamente. El video se envía como JPEG a 640 × 360 y hasta 15 cuadros por
segundo; el audio se envía como PCM mono de 48 kHz y 16 bits. Si falta o se
desconecta la cámara, se envía una imagen genérica; si falta el micrófono, se
envía silencio. El receptor Mac muestra la vista previa y el estado de recepción.
La captura prueba DirectShow y cambia a Media Foundation si recibe cuadros
negros; si ambos backends reportan negro, revisa los permisos de cámara y el
obturador físico.

Esta etapa aún no instala dispositivos virtuales en macOS, por lo que la cámara
y el micrófono todavía no aparecen como opciones en Zoom, FaceTime u otras apps.
