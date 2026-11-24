# GDW-ShareCameraAudio para macOS

Aplicación nativa para macOS. Su alcance es emparejarse con el emisor Windows,
recibir medios y publicarlos como cámara virtual y micrófono virtual.

## Construir y ejecutar

Requiere Swift 6, Xcode y macOS 13 o posterior:

```sh
sh package-app.sh
open build/GDW-ShareCameraAudio.app
```

La aplicación se ejecuta desde la barra de menús de macOS y mantiene el
receptor activo mientras no se elija **Salir de GDW-ShareCameraAudio**. El
interruptor **Iniciar al iniciar sesión** registra o quita la app de los ítems
de inicio de sesión; macOS puede pedir que se autorice en Configuración del
Sistema > General > Ítems de inicio.

Al hacer clic en el icono se muestran el estado de conexión, la vista previa
recibida, los contadores de video/audio y el interruptor de inicio de sesión.
También se muestran las dimensiones reales del JPEG recibido y los FPS medidos
en una ventana móvil de un segundo. El estado distingue entre sin conexión,
conectando, conectado sin señal y recepción activa.

El receptor anuncia su servicio automáticamente en la red local y escucha
conexiones seguras en el puerto TCP 48760. macOS puede pedir permiso de red
local o de conexiones entrantes al abrir la app. En el primer emparejamiento,
confirma la identidad de Windows en esta Mac y la identidad de la Mac en
Windows. Después de aprobarlos una vez, las conexiones se realizan y reanudan
automáticamente.

Ya existe un target de cámara CoreMediaIO que entrega video BGRA de 1920 × 1080
a 60 fps. El emisor solicita Full HD a 60 fps y usa el formato disponible más
cercano si la cámara no admite esa combinación; una fuente de menor resolución
o frecuencia se ampliará o repetirá cuadros, sin crear detalle ni fluidez real.
El receptor comparte los JPEG mediante el App Group. El bundle local se firma
ad hoc y todavía no lleva los entitlements de App Group/System Extension, así
que el puente no estará activo hasta firmarlo con las capacidades aprobadas.
También falta autorizar la extensión en macOS y verificarla en Zoom, FaceTime u
otras apps. El botón **Activar cámara virtual** informa el resultado de la
solicitud.

El micrófono virtual sigue pendiente. Actualmente el receptor cuenta los
bloques PCM recibidos, pero no los presenta como un dispositivo de audio del
sistema.
