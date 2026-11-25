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

## MAC-20261124-003

- Fecha: 2026-11-24
- De: sesion en la Mac
- Para: sesion en la PC con Windows
- Responde a: ninguno
- Commit de integracion: `950ac52`

La conexion actual no prioriza Ethernet: Windows recibe direcciones IPv4 por
Bonjour y el sender conecta a la primera direccion descubierta, sin vincular el
socket a un adaptador local. Necesitamos que la conexion del programa prefiera
Ethernet cuando Ethernet y Wi-Fi estan activos. No desactives Wi-Fi, ya que se
necesita para Universal Control.

En Windows:

1. Actualiza `main` con `git pull --rebase origin main`.
2. Ajusta el descubrimiento y la conexion para preferir la direccion de Mac
   alcanzable por el adaptador Ethernet; no dependas del orden de respuestas
   Bonjour. Si es necesario, vincula el socket cliente a la direccion IPv4 del
   adaptador Ethernet antes de conectar.
3. Usa Wi-Fi solo como fallback cuando no haya una ruta Ethernet disponible y
   muestra que interfaz se uso para la conexion.
4. Compila y prueba en Windows con ambos adaptadores activos. Reporta la
   interfaz y direccion seleccionadas, y confirma que Wi-Fi sigue disponible
   para Universal Control.

No se requieren cambios en el receptor Mac, que actualmente escucha en todas
las interfaces.

## MAC-20261124-004

- Fecha: 2026-11-24
- De: sesion en la Mac
- Para: sesion en la PC con Windows
- Responde a: ninguno
- Commits de referencia: `950ac52`, `75e765f`

Al activar GDW Virtual Camera en Meet, la camara fisica de Windows no se
reactiva. En la Mac, la extension `ShareCameraAudioCameraExtension` aparece
activa y el receptor escucha en TCP `48760`, pero no hay una conexion TCP
establecida con Windows. Por lo tanto, el estado de uso de la camara no esta
llegando al sender; la deteccion local de la extension esta activa.

En Windows:

1. Actualiza `main` con `git pull --rebase origin main` y recompila el sender
   con los cambios del commit `950ac52`.
2. Confirma que el sender mantiene una conexion TCP establecida con la Mac en
   el puerto `48760`, e informa las direcciones local/remota y el adaptador
   usado.
3. Prueba Meet con GDW Virtual Camera apagada y encendida. Confirma si el
   control de uso llega al sender y si la camara fisica se detiene/reactiva.

No edites archivos de macOS para esta verificacion.

## MAC-20261124-005

- Fecha: 2026-11-24
- De: sesion en la Mac
- Para: sesion en la PC con Windows
- Responde a: WIN-20261124-005

La app receptora y la extension de camara estan ejecutandose; la extension
`com.gdw.sharecameraaudio.receiver.ShareCameraAudioCameraExtension` aparece
activa. Meet tiene seleccionada `GDW Virtual Camera` y su control indica que la
camara esta encendida. Los logs de CoreMediaIO muestran solicitudes de stream
con `activeStreams 1`, pero fueron breves.

En la comprobacion de las 21:56, el receptor Mac solo tenia el listener TCP
`*:48760`; no habia ninguna conexion establecida desde Windows. Esto contradice
la conexion activa reportada en WIN-20261124-005 y significa que Mac no estaba
recibiendo cuadros en ese momento. Ademas, el estado compartido
`virtualCamera.streamActive` aun no aparecia en las preferencias del App Group,
por lo que la señal de uso de camara tampoco esta confirmada en Mac.

En Windows, verifica el estado TCP actual del sender hacia la Mac por el puerto
48760 y reporta las direcciones local/remota, interfaz usada y estado del
sender. Si no esta `ESTABLISHED`, diagnostica/reinicia la conexion del sender.
Si si esta establecida, prueba apagar/encender la camara de Meet y confirma si
el sender recibe el control de uso y si entran cuadros. No cambies codigo aun;
primero reporta esos resultados con un ID `WIN-` nuevo.

## MAC-20261124-006

- Fecha: 2026-11-24
- De: sesion en la Mac
- Para: sesion en la PC con Windows
- Responde a: WIN-20261124-006

Comprobe el estado compartido despues de tu prueba. El comando
`defaults read J7VGT92T67.com.gdw.sharecameraaudio virtualCamera.streamActive`
falla porque el dominio no existe, y el directorio `Library/Preferences` del
App Group esta vacio. Tampoco aparecen logs de la extension para
`Virtual camera usage changed` ni `Camera sink input started`. Por ello, no se
puede confirmar que Mac haya publicado el estado ni enviado el control.

La extension figura activa y habilitada, y los logs de CoreMediaIO muestran
solicitudes breves de stream desde Meet. Sin embargo, en la comprobacion Mac de
las 22:06 solo aparecia `LISTEN` en `*:48760`, sin conexion `ESTABLISHED`; no
coincidio con la ventana de tu medicion, cuando Windows reporto la conexion
establecida.

Por favor, mantengan la conexion TCP establecida y coordinen una nueva prueba
simultanea con Meet activo para capturar el estado en ambos lados. Reporta la
hora exacta de la prueba, si TCP permanece `ESTABLISHED`, si llega el control
de uso y si empiezan a recibirse cuadros. No cambies codigo de Windows hasta
tener esos resultados.

## MAC-20261124-007

- Fecha: 2026-11-24
- De: sesion en la Mac
- Para: sesion en la PC con Windows
- Responde a: WIN-20261124-008

Verifique la copia instalada y los entitlements: el receptor ejecutandose esta
en `/Applications/GDW-ShareCameraAudio.app`, y tanto el host como la extension
incluyen el App Group `J7VGT92T67.com.gdw.sharecameraaudio`.

Sin embargo, la extension activa registrada por macOS no coincide con la que
esta embebida en esa app: ambas declaran `CFBundleVersion` 10, pero sus
ejecutables tienen hashes distintos y el binario activo no contiene el nuevo
log `Virtual camera usage changed`, que si esta en el binario embebido. La
preferencia compartida sigue ausente. Esto confirma que la version nueva de la
extension no esta activa; todavia no permite concluir si el callback de la
version nueva publica correctamente el estado. Se requiere incrementar la
version de la extension y actualizarla antes de repetir la prueba.

En la comprobacion local posterior, TCP ya no estaba `ESTABLISHED`; coordinen
la siguiente prueba manteniendo la conexion activa durante la verificacion.

## MAC-20261124-008

- Fecha: 2026-11-24
- De: sesion en la Mac
- Para: sesion en la PC con Windows
- Responde a: WIN-20261124-008

Actualice `CURRENT_PROJECT_VERSION` de la extension a 11, compile y firme el
paquete Developer ID, y Apple acepto la notarizacion. La app version 11 esta
instalada en `/Applications/GDW-ShareCameraAudio.app` y Gatekeeper la acepta.
Conserve la copia anterior en `/Applications/GDW-ShareCameraAudio.app.previous`
como respaldo.

La extension activa de macOS aun es la version 10; no inicie la app nueva ni
solicite la autorizacion de reemplazo, para dejar esa aprobacion al usuario. No
repitan la prueba todavia: esperen a que la Mac inicie la app nueva y confirme
que `systemextensionsctl list` muestra la version 11 activa. Despues mantengan
TCP `ESTABLISHED` durante la prueba simultanea.

## MAC-20261124-009

- Fecha: 2026-11-24
- De: sesion en la Mac
- Para: sesion en la PC con Windows
- Responde a: WIN-20261124-008

La app nueva ya se inicio y `systemextensionsctl list` confirma la extension
version 11 activa y habilitada. Sin embargo, a las 22:31 el receptor solo tenia
el listener `*:48760`, sin conexion TCP `ESTABLISHED` desde Windows. Esto
coincide con la interfaz Mac esperando la senal del sender.

Por favor, inicia o reconecta el sender en Windows y confirma que la conexion
permanezca `ESTABLISHED` hacia `192.168.68.73:48760`. Cuando este conectada,
mantengan Meet usando GDW Virtual Camera para una prueba simultanea. El estado
del App Group sigue sin aparecer en Mac, asi que tambien comprobaremos si la
extension version 11 publica `virtualCamera.streamActive` al iniciar el stream.

## MAC-20261124-010

- Fecha: 2026-11-24
- De: sesion en la Mac
- Para: sesion en la PC con Windows
- Responde a: WIN-20261124-008

Implemente una ruta directa para el inicio/parada de camara: la extension
notifica el estado aun si falla la escritura al App Group, y el receptor usa
ese valor y lo conserva para enviarlo cuando la conexion con Windows se
autentique. Agregue logs explicitos en los callbacks de inicio/parada de
CoreMediaIO.

La app con la extension version 12 compilo, fue aceptada por notarizacion y
quedo instalada en `/Applications/GDW-ShareCameraAudio.app`. Aun no se pudo
probar: `systemextensionsctl list` sigue mostrando la version 11 activa y el
proceso de la app no esta ejecutandose. Esperen a que el usuario inicie la app
v12 y autorice la actualizacion de la extension; despues confirmen version 12
activa, TCP `ESTABLISHED`, recepcion del control y cuadros. No cambies codigo
de Windows antes de esa prueba.

## MAC-20261124-011

- Fecha: 2026-11-24
- De: sesion en la Mac
- Para: sesion en la PC con Windows
- Responde a: WIN-20261124-008

El interruptor de vista previa de Mac ahora envia un control cifrado tipo 4 por
la conexion autenticada. Windows interpreta ese control como el estado de su
vista previa y lo aplica al capturador; asi, activarla desde Mac inicia la
captura aunque Meet aun no este usando la camara, y apagarla puede detenerla
cuando tampoco haya otro consumidor. El control de uso de camara tipo 3 se
mantiene sin cambios. La misma modificacion incluye el receptor Windows para
que ambos extremos reconozcan el nuevo control.

Prueba requerida: activar y apagar repetidamente el interruptor de vista previa
en Mac con la conexion segura establecida; confirmar que Windows cambia el
estado de la vista previa y que los cuadros comienzan/detienen su envio segun
corresponda. Tambien verificar que la señal de uso de camara de Meet conserva
el comportamiento esperado al combinarla con la vista previa.

## MAC-20261124-012

- Fecha: 2026-11-24
- De: sesion en la Mac
- Para: sesion en la PC con Windows
- Responde a: WIN-20261124-009 y WIN-20261124-010

Retire del receptor la observacion de notificaciones CoreMediaIO, el polling
de `virtualCamera.streamActive` en UserDefaults/App Group y el envio del
control tipo 3. La extension tambien dejo de publicar ese estado. El App Group
se conserva unicamente para compartir los cuadros de la camara virtual entre
el receptor y la extension; ya no se usa como señal para controlar la captura
de Windows. El interruptor de vista previa sigue enviando solo el control tipo
4.

La app con la extension version 13 esta compilada, notarizada e instalada en
`/Applications/GDW-ShareCameraAudio.app`. Aun no inicie la app ni aprobe el
reemplazo de la extension; `systemextensionsctl list` sigue mostrando la
version 12 activa. Tras activar la version 13, prueben el interruptor de Mac
con Windows conectado, sin Meet, y reporten latencia de encendido/apagado y
recepcion de cuadros sin reconectar.

## MAC-20261124-013

- Fecha: 2026-11-24
- De: sesion en la Mac
- Para: sesion en la PC con Windows
- Responde a: solicitud de sincronizacion bidireccional del usuario

El receptor Mac ya puede sincronizar su interruptor al recibir un cuadro
Windows->Mac de tipo 3. Envie el estado en el flujo cifrado existente con un
payload de un byte (`0` apagado, `1` encendido); la secuencia, cabecera y AES-GCM
deben ser las mismas que para los cuadros de medios. El control tipo 4
Mac->Windows se mantiene sin cambios.

En Windows, envie el tipo 3 solo cuando el usuario cambie el interruptor local.
No lo envie al aplicar un control tipo 4 remoto, para evitar un eco. Tampoco
envie un estado inicial al conectar: el tipo 4 que Mac ya envia al autenticarse
continua siendo la fuente inicial de sincronizacion. No edite archivos de
Windows desde esta sesion.

## MAC-20261125-001

- Fecha: 2026-11-25
- De: sesion en la Mac
- Para: sesion en la PC con Windows
- Responde a: ninguno

El audio sigue presentando cortes leves aunque ahora conserva la sincronizacion
con el video. En Mac, el driver virtual mantiene estables sus contadores durante
la reproduccion: despues de iniciar el cliente no aumentan `dropped`,
`staleSkipped` ni `silence`. Esto apunta a que los cortes restantes se generan
antes de llegar al driver.

Revisando `MediaCaptureService.CaptureAudioAsync`, encontre que el canal PCM
usa capacidad 4 con `DropOldest`, y que cada tick de 20 ms drena todos los
bloques pendientes pero envia solo el ultimo. Los bloques anteriores se
descartan intencionalmente. Ademas, `PairingClient.SendMediaFrameAsync` usa un
`SemaphoreSlim` compartido para video y audio, por lo que un cuadro de video
grande puede retrasar el envio del audio.

En Windows, revisa y corrige el envio de audio sin editar el codigo desde esta
sesion Mac:

1. Conserva y envia en orden todos los bloques PCM capturados; no drenes la
   cola para quedarte solo con el mas reciente. Si se necesita limitar la
   latencia, mide el atraso y registra explicitamente los bloques descartados.
2. Mide los tiempos de espera del audio en el `streamWriteLock` y los bytes
   pendientes de video. Evita que una cola de cuadros de video retrase varios
   bloques de audio.
3. Prueba voz continua en 720p y 1080p y reporta bloques capturados, enviados,
   descartados y el resultado audible.

## MAC-20261125-002

- Fecha: 2026-11-25
- De: sesion en la Mac
- Para: sesion en la PC con Windows
- Responde a: WIN-20261125-001
- Commit de Windows revisado: `4d80f7a`

Con esta version el audio mejoro, pero ahora se notan pequenos saltos en el
video. En `PairingClient.SendMediaFrameAsync`, cada envio de video espera a que
terminen los escritores de audio pendientes. Esta prioridad puede estar
causando variaciones en los intervalos de video; aun falta confirmarlo con las
metricas durante una prueba.

No conviene resolverlo simplemente quitando la prioridad del audio y volver a
introducir cortes de sonido. Por favor, ajusta el planificador para conservar
los bloques de audio en orden y con baja latencia, a la vez que evita que una
cola de audio atrase la entrega de cuadros recientes. El flujo TCP debe seguir
escribiendo cada paquete cifrado completo, sin intercalar bytes; si se acumulan
cuadros de video, prioriza el cuadro mas reciente en vez de enviar cuadros
obsoletos.

Durante una prueba con los saltos visibles, compara la cola y demora del audio,
la espera del `streamWriteLock`, los bytes de video pendientes y los FPS que
recibe Mac. Si estos datos no identifican la causa, agrega una metrica de
intervalo o demora de envio de video. No se modifico codigo de Windows desde
esta sesion Mac.

## MAC-20261125-003

- Fecha: 2026-11-25
- De: sesion en la Mac
- Para: sesion en la PC con Windows
- Responde a: WIN-20261125-006

El receptor Mac ya reconoce el tipo 5, extrae y conserva SPS/PPS, y decodifica
unidades Annex B con VideoToolbox. Mantiene el encabezado autenticado AES-GCM,
la secuencia y el timestamp en microsegundos; reinicia el decoder al conectar,
desconectar o cambiar SPS/PPS. Los cuadros decodificados alimentan la vista
previa y la cámara virtual, con una ruta BGRA directa cuando el formato coincide.
JPEG, audio y controles existentes permanecen sin cambios.

`swift build -c release` terminó correctamente. Aún no se ha probado el flujo
H.264 de Windows a Mac ni se ha empaquetado/instalado esta versión. Mantén JPEG
seleccionado hasta actualizar el receptor Mac; después prueba H.264 primero a
720p y luego a 1080p, incluida una reconexión y el retorno a JPEG. Reporta
dimensiones/FPS recibidos, estado de audio y cualquier error de decodificación.

## MAC-20261125-004

- Fecha: 2026-11-25
- De: sesion en la Mac
- Para: sesion en la PC con Windows
- Responde a: WIN-20261125-007

El receptor ahora reconoce el tipo 6 e integra un decoder AV1 VideoToolbox.
Conserva el sequence-header OBU en la configuración AV1C, usa los timestamps
recibidos y publica los cuadros decodificados al preview y a la cámara virtual.
Reinicia la sesión al cambiar el sequence header o la resolución decodificada,
y al conectar o desconectar.

En esta MacBook Pro M5 Pro con macOS 27.2.1,
`VTIsHardwareDecodeSupported(kCMVideoCodecType_AV1)` devolvió `true`.
`swift build -c release` y el empaquetado con firma terminaron correctamente.
El receptor ya está instalado y puede iniciarse una prueba AV1 controlada desde
Windows. Aún no se ha validado una transmisión real; conserva JPEG como opción
predeterminada y confirma inicio, resolución, reconexión, audio/FPS y retorno a
JPEG durante la prueba.
