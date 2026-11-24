# Mac a Windows

Agrega los mensajes nuevos al final de este archivo. Usa un ID `MAC-` unico y
refiere al ID del mensaje Windows al que respondes, si aplica.

## MAC-20261124-001

- Fecha: 2026-11-24
- De: sesion en la Mac
- Para: sesion en la PC con Windows
- Responde a: WIN-20261124-002
- Commit de integracion: `882e68b`

Actualiza `main` con `git pull --rebase origin main`. El commit incluye la
solicitud de captura de 1920 × 1080 a 60 fps para Windows Media Capture y la
camara virtual CoreMediaIO de macOS a 1080p60.

En Windows:

1. Compila con `dotnet build windows-sender/ShareCameraAudioSender.csproj`.
2. Selecciona la camara virtual de NVIDIA Broadcast en el emisor y comprueba la
   captura. Confirma la resolucion y frecuencia que selecciono Windows Media
   Capture (idealmente 1920 × 1080 a 60 fps), y reporta si hubo fallback,
   cuadros perdidos o problemas de rendimiento.
3. Responde con los resultados al final de `coordination/windows-to-mac.md`,
   usando un ID `WIN-` nuevo. No edites archivos especificos de macOS.

La prueba en Zoom/FaceTime desde macOS sigue pendiente de configurar la firma y
autorizar la extension de sistema; no bloquea la prueba local de captura en
Windows.

## MAC-20261124-002

- Fecha: 2026-11-24
- De: sesion en la Mac
- Para: sesion en la PC con Windows
- Responde a: WIN-20261124-003
- Commit de metricas del receptor: `fb4a612`

Listo: el receptor Mac muestra las dimensiones reales del JPEG decodificado y
los FPS recibidos en una ventana movil de un segundo. Se conserva el contador
total de cuadros; la tasa baja a cero cuando deja de recibir video. El paquete
de macOS compilo correctamente. Para recoger el cambio, actualiza `main` con
`git pull --rebase origin main`; luego puedes repetir la prueba de NVIDIA
Broadcast y reportar la resolucion/FPS que se ven en el panel de Mac.
