# GDW-CameraAudioShare para macOS

Aplicación nativa para macOS. Su alcance es emparejarse con el emisor Windows,
recibir medios y publicarlos como cámara virtual y micrófono virtual.

## Construir y ejecutar

Requiere Swift 6, Xcode y macOS 13 o posterior. El comando predeterminado
genera la app y un `.pkg` de desarrollo sin firma de distribución:

```sh
sh package-app.sh
```

Cuando se selecciona un equipo de desarrollo Apple en el proyecto Xcode, Xcode
firma la extensión automáticamente y el script firma la app anfitriona con la
misma identidad y sus entitlements. Xcode puede crear o actualizar perfiles de
aprovisionamiento. En modo de desarrollo, el script incluye el perfil de
aprovisionamiento de la app anfitriona que autoriza instalar la extensión del
sistema. Esta firma Apple Development no sustituye Developer ID ni
notarización para distribuir la app fuera de Xcode.

### Firmar y notarizar para distribución

Para crear el instalador `.pkg` firmado y notarizado que se publica junto al
ejecutable portable de Windows, consulta
[`docs/releasing.md`](../docs/releasing.md).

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

El modo `developer-id` firma la app y sus componentes, los envía a Apple para
notarización y después crea un `.pkg` firmado con Developer ID Installer que
instala la app en `/Applications` y el controlador de micrófono en
`/Library/Audio/Plug-Ins/HAL`. El `.pkg` también se notariza y valida con
Gatekeeper. El proceso falla si alguna firma, notarización o validación no pasa.

La app que genera el script está en `build/GDW-CameraAudioShare.app`; no la
uses para activar la extensión. macOS solo permite solicitar la activación
desde una copia instalada directamente en `/Applications`. Abre
`/Applications/GDW-CameraAudioShare.app`.

La aplicación se ejecuta desde la barra de menús. Cerrar el panel con **×**
solo lo oculta; **Salir de GDW-CameraAudioShare** termina el proceso receptor y
detiene la publicación de medios. El interruptor **Iniciar al iniciar sesión**
registra o quita la app de los ítems de inicio de sesión; macOS puede pedir que
se autorice en Configuración del Sistema > General > Ítems de inicio.

Al hacer clic en el icono se muestran el estado de conexión, la vista previa
recibida, los contadores de video/audio y el interruptor de inicio de sesión.
También se muestran las dimensiones reales del video JPEG/H.264/AV1 decodificado,
los FPS recibidos en ventanas de un segundo y la resolución recibida desde
Windows.
Los iconos de información y donaciones en la parte superior abren el panel
«Acerca de» y la página de PayPal, respectivamente.
En «Acerca de» puedes buscar actualizaciones. El receptor también consulta
GitHub al iniciar y cada 72 horas; cuando hay una versión nueva abre la página
del release para que descargues e instales la app manualmente.
La decodificación AV1 requiere compatibilidad de VideoToolbox en el hardware y
macOS; se verificó disponible en una MacBook Pro M5 Pro con macOS 27.2.1.
El estado distingue entre sin conexión, conectando, conectado sin señal y
recepción activa.

La vista previa de cámara debe permanecer activa para que Windows envíe video a
la cámara virtual de Mac. Al apagarla, se detiene el video; la transmisión del
micrófono continúa de forma independiente. La vista previa se controla desde
Mac y se sincroniza con Windows.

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
nuevo la cámara en esa aplicación. La salida virtual se mantiene a 60 fps; una
fuente de menor frecuencia repetirá cuadros, sin crear detalle ni fluidez real.
La cámara virtual se instala dentro de la app y macOS solicita su activación al
abrirla desde `/Applications`; si pide autorización, apruébala en Configuración
del Sistema. El estado de la extensión aparece en «Administración de cámara».
El receptor comparte los cuadros mediante el App Group
`$(TeamIdentifierPrefix)com.gdw.sharecameraudio`. El nombre Mach de la
extensión es el prefijo de equipo seguido del Bundle ID completo de la
extensión, y queda bajo el prefijo del App Group como requiere CoreMediaIO.

El micrófono virtual es un dispositivo HAL independiente que publica el audio
PCM mono de 48 kHz y 16 bits recibido desde Windows. El instalador `.pkg` de la
release coloca tanto la app como el controlador en sus ubicaciones del sistema.
macOS puede pedir autorización para activar la cámara virtual. Reinicia Core
Audio o la Mac para que el micrófono aparezca en las aplicaciones.

Si instalas una compilación manual copiando la app a `/Applications`, instala
el controlador del micrófono por separado:

```sh
sh install-virtual-microphone.sh
```

El instalador solicita permisos de administrador y copia el controlador a
`/Library/Audio/Plug-Ins/HAL`. Reinicia Core Audio o la Mac para que aparezca
**GDW Virtual Microphone** en las aplicaciones. La cámara virtual y el
micrófono virtual se pueden usar juntos o seleccionar por separado.

La sincronización de reproducción entre audio y video no está implementada;
cada dispositivo virtual recibe su medio de forma independiente.
