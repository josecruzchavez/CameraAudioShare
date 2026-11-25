# GDW-ShareCameraAudio para macOS

Aplicación nativa para macOS. Su alcance es emparejarse con el emisor Windows,
recibir medios y publicarlos como cámara virtual y micrófono virtual.

## Construir y ejecutar

Requiere Swift 6, Xcode y macOS 13 o posterior. El comando predeterminado
genera una compilación de desarrollo:

```sh
sh package-app.sh
```

Cuando se selecciona un equipo de desarrollo Apple en el proyecto Xcode, Xcode
firma la extensión automáticamente y el script firma la app anfitriona con la
misma identidad y sus entitlements. Xcode puede crear o actualizar perfiles de
aprovisionamiento. Esta firma Apple Development no sustituye Developer ID ni
notarización para distribuir la app fuera de Xcode.

### Firmar y notarizar para distribución

En Xcode, crea una identidad **Developer ID Application** para el equipo. Luego
crea e instala perfiles de aprovisionamiento **Developer ID** para el App ID
del receptor y el de la extensión de cámara. Los nombres deben coincidir con
los perfiles configurados en el proyecto:

- `GDW ShareCameraAudio Receiver Developer ID`
- `GDW ShareCameraAudio Camera Extension Developer ID`

Guarda después las credenciales de notarización en el llavero; notarytool pedirá
la contraseña específica de app de forma segura:

```sh
xcrun notarytool store-credentials GDWShareCameraAudio \
  --apple-id TU_APPLE_ID \
  --team-id J7VGT92T67
```

Con la identidad Developer ID instalada y el perfil del llavero creado, ejecuta:

```sh
SIGNING_MODE=developer-id \
NOTARY_PROFILE=GDWShareCameraAudio \
sh package-app.sh
```

El modo `developer-id` firma con Hardened Runtime, envía el ZIP a Apple para
notarización, espera el resultado, adjunta el ticket a la app y vuelve a crear
el ZIP con el ticket incluido. El paquete no se considera listo si notarización,
validación del ticket o evaluación de Gatekeeper fallan.

La app que genera el script está en `build/GDW-ShareCameraAudio.app`; no la
uses para activar la extensión. macOS solo permite solicitar la activación
desde una copia instalada directamente en `/Applications`. Abre
`/Applications/GDW-ShareCameraAudio.app`.

La aplicación se ejecuta desde la barra de menús. Cerrar el panel con **×**
solo lo oculta; **Salir de GDW-ShareCameraAudio** termina el proceso receptor.
Por ahora, al salir se detiene la recepción de medios aunque la extensión de
cámara ya esté instalada. Un servicio receptor independiente para seguir
recibiendo cuando la interfaz se cierre todavía no está implementado. El
interruptor **Iniciar al iniciar sesión** registra o quita la app de los ítems
de inicio de sesión; macOS puede pedir que se autorice en Configuración del
Sistema > General > Ítems de inicio.

Al hacer clic en el icono se muestran el estado de conexión, la vista previa
recibida, los contadores de video/audio y el interruptor de inicio de sesión.
También se muestran las dimensiones reales del video JPEG/H.264/AV1 decodificado,
los FPS recibidos en ventanas de un segundo y la resolución recibida desde
Windows.
La decodificación AV1 requiere compatibilidad de VideoToolbox en el hardware y
macOS; se verificó disponible en una MacBook Pro M5 Pro con macOS 27.2.1.
El estado distingue entre sin conexión, conectando, conectado sin señal y
recepción activa.

El receptor anuncia su servicio automáticamente en la red local y escucha
conexiones seguras en el puerto TCP 48760. macOS puede pedir permiso de red
local o de conexiones entrantes al abrir la app. En el primer emparejamiento,
confirma la identidad de Windows en esta Mac y la identidad de la Mac en
Windows. Después de aprobarlos una vez, las conexiones se realizan y reanudan
automáticamente.

El target de cámara CoreMediaIO admite video BGRA de 1280 × 720 y 1920 × 1080 a
60 fps. La cámara virtual selecciona automáticamente 720p o 1080p según las
dimensiones recibidas desde Windows y escala los cuadros a ese formato. Si la
aplicación que usa la cámara no renegocia el cambio en vivo, detén e inicia de
nuevo la cámara en esa aplicación. El emisor solicita Full HD a 60 fps y usa el
formato disponible más cercano si la cámara no admite esa combinación. La salida
virtual se mantiene a 60 fps; una fuente de menor frecuencia repetirá cuadros,
sin crear detalle ni fluidez real.
El receptor comparte los JPEG mediante el App Group
`$(TeamIdentifierPrefix)com.gdw.sharecameraudio`. El nombre Mach de la
extensión es el prefijo de equipo seguido del Bundle ID completo de la
extensión, y queda bajo el prefijo del App Group como requiere CoreMediaIO.
El paquete firmado
usa los entitlements de App Group y System Extension; todavía falta autorizar
la extensión en macOS y verificarla en Zoom, FaceTime u otras apps. El botón
**Activar cámara virtual** informa el resultado de la solicitud.
El interruptor **Mostrar vista previa** solo oculta la imagen en la interfaz;
la recepción y publicación de medios continúa.

El micrófono virtual sigue pendiente. Actualmente el receptor cuenta los
bloques PCM recibidos, pero no los presenta como un dispositivo de audio del
sistema.
