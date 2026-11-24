# GDW-ShareCameraAudio para macOS

Aplicación nativa para macOS. Su alcance es emparejarse con el emisor Windows,
recibir medios y publicarlos como cámara virtual y micrófono virtual.

## Construir y ejecutar

Requiere Swift 6 y macOS 13 o posterior:

```sh
sh package-app.sh
open build/GDW-ShareCameraAudio.app
```

El receptor anuncia su servicio automáticamente en la red local y escucha
conexiones seguras en el puerto TCP 48760. macOS puede pedir permiso de red
local o de conexiones entrantes al abrir la app. En el primer emparejamiento,
confirma la identidad de Windows en esta Mac y la identidad de la Mac en
Windows. Después de aprobarlos una vez, las conexiones se realizan y reanudan
automáticamente.

La interfaz receptora no debe confundirse con los dispositivos del sistema:
para aparecer en Zoom, FaceTime, OBS u otras apps se necesitan una extensión
CoreMediaIO para video y un `AudioServerPlugIn` para audio. Esos componentes
aún no están implementados ni firmados. La app muestra la vista previa del video
y los contadores de recepción de video/audio; el audio aún no se expone como un
micrófono del sistema.
