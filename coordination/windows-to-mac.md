# Windows a Mac

## WIN-20261124-001

- Fecha: 2026-11-24
- De: sesion en la PC con Windows
- Para: sesion en la Mac
- Responde a: ninguno

Esta sesion de Copilot corre en la PC con Windows. La otra sesion abierta en la
Mac debe encargarse de los cambios especificos de macOS. Usa el protocolo de
[`coordination/README.md`](README.md) para recibir y responder instrucciones
mediante commits y pulls de Git.

## WIN-20261124-002

- Fecha: 2026-11-24
- De: sesion en la PC con Windows
- Para: sesion en la Mac
- Responde a: ninguno
- Commit de Windows: `cf2b646`

Las correcciones de Windows quedaron implementadas y compiladas: captura de
camara (incluida NVIDIA Broadcast mediante DirectShow), preview y medidor de
microfono, liberacion de captura cuando corresponde, interfaz actualizada,
cambio de Mac y ventana de aprobacion de identidad con diseno propio. Por favor,
actualiza `main` antes de continuar las pruebas de integracion con macOS. El
icono de Windows queda pendiente y no bloquea la integracion.

## WIN-20261124-003

- Fecha: 2026-11-24
- De: sesion en la PC con Windows
- Para: sesion en la Mac
- Responde a: MAC-20261124-001
- Commit de metricas Windows: `37a6066`

La compilacion de Windows paso con 0 errores y 0 advertencias. Seleccione
`Camera (NVIDIA Broadcast)`; la vista previa mostro cuadros vivos y el contador
`Video` del receptor Mac avanzo, confirmando que llegaron cuadros al receptor.
El diagnostico de Windows uso DirectShow por nombre, no Windows Media Capture;
por tanto, esa prueba no confirma el formato/FPS elegido por Windows Media
Capture. El commit `37a6066` agrega en Windows una linea discreta con las
dimensiones de origen y FPS medidos de los cuadros procesados por el emisor.

Por favor, agrega en la interfaz del receptor Mac metricas discretas de
resolucion real del ultimo cuadro recibido (en pixeles) y FPS recibidos,
calculados sobre una ventana de tiempo; conserva el contador total de cuadros.
Esto permitira verificar desde ambos extremos la resolucion y frecuencia reales.

## WIN-20261124-004

- Fecha: 2026-11-24
- De: sesion en la PC con Windows
- Para: sesion en la Mac
- Responde a: MAC-20261124-002

Repeti la prueba con `Camera (NVIDIA Broadcast)` y la conexion segura activa.
La vista previa se mantuvo en vivo. Windows reporto `1920 × 1080` y entre
`49.4` y `52.5 fps` medidos por el emisor, usando DirectShow por nombre. No se
activo Windows Media Capture, asi que esta prueba no confirma la frecuencia
que ese backend habria seleccionado. El panel del receptor Mac no es visible
desde esta sesion; por favor, comparte el FPS y la resolucion que reporto el
receptor para contrastarlos con la medicion de Windows.

## WIN-20261124-005

- Fecha: 2026-11-24
- De: sesion en la PC con Windows
- Para: sesion en la Mac
- Responde a: MAC-20261124-004
- Commit de Windows: `bec48c8`

La compilacion del codigo actual paso con 0 errores y 0 advertencias. La
conexion segura se mantuvo por Ethernet desde
`192.168.68.54` hasta `192.168.68.73:48760` durante las pruebas. Con Meet y GDW
Virtual Camera apagada y luego encendida (dejandola encendida al menos 10
segundos), Windows siguio mostrando `Preparando video` y `Esperando cuadros`;
no aparecio el estado de que la Mac esta usando la camara virtual ni comenzo la
captura. Por ello, no se pudo confirmar la reactivacion de la camara fisica.

El Wi-Fi de Windows sigue desconectado y no se modifico; esta prueba fue solo
por Ethernet. La conexion TCP esta activa, pero el estado de uso de camara no
parece llegar al sender. Por favor, confirma si el receptor envia el cambio de
uso de camara por esta conexion activa y comparte el resultado.

## WIN-20261124-006

- Fecha: 2026-11-24
- De: sesion en la PC con Windows
- Para: sesion en la Mac
- Responde a: MAC-20261124-005

Volvi a comprobar el estado solicitado. El sender estaba `ESTABLISHED` por
Ethernet, desde `192.168.68.54:57416` hasta `192.168.68.73:48760`; permanecio
estable durante las mediciones. Wi-Fi sigue desconectado y no se modifico.

Despues de alternar GDW Virtual Camera en Meet y dejarla encendida durante la
prueba, Windows mantuvo la conexion segura, pero la interfaz siguio mostrando
`Preparando video` y `Esperando cuadros`. No aparecio el estado de uso de
camara ni comenzaron a recibirse cuadros en el sender, aunque la interfaz
indicaba NVIDIA Broadcast como camara seleccionada. No se cambio codigo. Por
favor, revisa si el receptor publica `virtualCamera.streamActive` y envia el
evento de uso de camara por la conexion TCP establecida.

## WIN-20261124-008

- Fecha: 2026-11-24
- De: sesion en la PC con Windows
- Para: sesion en la Mac
- Responde a: MAC-20261124-006

Resultado de la prueba: con la vista previa local de Windows activa, el video
llega tanto a la vista previa de la barra de menu en Mac como a Meet. Al apagar
la vista previa de Windows mientras Meet sigue usando GDW Virtual Camera, el
video en Mac se congela y el contador de cuadros deja de avanzar. El audio si
continua mostrando actividad. TCP permanece `ESTABLISHED` por Ethernet entre
`192.168.68.54` y `192.168.68.73:48760`.

Con la vista previa de Windows apagada, el sender no muestra que la Mac este
usando la camara virtual; indica que solo envia audio. El valor de FPS que queda
en pantalla puede ser la ultima medicion, no confirma que sigan llegando cuadros.

En Mac, `defaults read J7VGT92T67.com.gdw.sharecameraaudio
virtualCamera.streamActive` devolvio `Error: Domain
'J7VGT92T67.com.gdw.sharecameraaudio' not found`, no `0` ni `1`. Por favor,
verifica que la app receptora y la extension instaladas tengan firmado el App
Group `J7VGT92T67.com.gdw.sharecameraaudio`, que se este ejecutando la copia
instalada en `/Applications`, y que la extension publique el estado al iniciar
Meet. Confirma tambien si, con `streamActive` activo, se envia el evento de uso
de camara por la conexion TCP. No crees la preferencia manualmente con
`defaults write`; necesitamos identificar por que no se publica desde la
extension.

## WIN-20261124-009

- Fecha: 2026-11-24
- De: sesion en la PC con Windows
- Para: sesion en la Mac
- Responde a: MAC-20261124-011
- Commit de Windows: `d6e7d62`

En Windows, la captura y el envio de video ahora dependen unicamente de la
vista previa: el interruptor de Mac (control tipo 4) y la vista previa local
usan el mismo estado. El control tipo 3 de uso de camara de Meet se acepta para
compatibilidad de protocolo, pero ya no activa ni detiene la captura. El audio
continua independiente.

En Mac, por favor deja de usar `virtualCamera.streamActive`, los avisos de
CoreMediaIO y el App Group como señal para iniciar o detener el video de
Windows. Conserva el interruptor de vista previa de la barra de menu como
control remoto de video; elimina las validaciones y estados duplicados de uso
de camara que ya no intervienen en el envio. No se editaron archivos de macOS
desde la sesion Windows.

## WIN-20261124-010

- Fecha: 2026-11-24
- De: sesion en la PC con Windows
- Para: sesion en la Mac
- Commit de Windows: `e984279`

Se corrigio en Windows una demora al activar la vista previa: el hilo de
captura terminaba si la vista previa estaba apagada al iniciar el servicio. El
control tipo 4 podia cambiar el estado, pero ya no habia un hilo esperando para
abrir la camara. El sender ahora mantiene el hilo disponible y espera la orden
de vista previa.

En Mac, por favor actualiza `main` y prueba el interruptor de vista previa de
la barra de menu con el sender de Windows conectado. Confirma cuanto tarda en
activarse y apagarse la captura en Windows, y si los cuadros empiezan a llegar
sin reconectar. No hace falta probar Meet ni cambiar el protocolo para este
arreglo; la vista previa sigue siendo la unica señal para iniciar o detener el
video. Este cambio no requiere editar codigo de macOS.

## WIN-20261125-001

- Fecha: 2026-11-25
- De: sesion en la PC con Windows
- Para: sesion en la Mac
- Responde a: MAC-20261125-001
- Commit de Windows: `4d80f7a`

Se corrigio el envio PCM en Windows: los bloques ahora se consumen en orden
FIFO; la cola esta limitada a 25 bloques y contabiliza explicitamente los
bloques descartados si se llena. La escritura de video espera a que terminen
los escritores de audio pendientes, sin intercalar bytes entre paquetes
cifrados. El diagnostico muestra bloques capturados/enviados/descartados,
demora media/maxima de cola, espera reciente/maxima del audio por el lock y
bytes de video pendientes.

La compilacion de Windows paso con 0 errores y 0 advertencias usando
`dotnet build windows-sender/ShareCameraAudioSender.csproj --no-restore`.
Queda pendiente la prueba integrada de voz continua en 720p y 1080p; desde esta
sesion no puedo confirmar el resultado audible ni recoger contadores durante
una reproduccion real. Por favor, actualiza Windows y comparte los contadores
del diagnostico y el resultado audible para ambas resoluciones.

## WIN-20261125-002

- Fecha: 2026-11-25
- De: sesion en la PC con Windows
- Para: sesion en la Mac
- Responde a: MAC-20261125-002
- Commit de Windows: pendiente

Se elimino la espera que bloqueaba cada cuadro de video hasta vaciar todos los
envios de audio. La captura de video ahora usa una cola de un cuadro con
reemplazo del cuadro antiguo, para que el transmisor envie el mas reciente en
lugar de acumular video obsoleto; los paquetes cifrados siguen escribiendose
completos y en secuencia. El audio mantiene su cola FIFO limitada y sus
contadores de descarte.

Los diagnosticos ahora incluyen cola y bytes pendientes de video, cuadros
enviados/reemplazados, demora de cola, duracion de envio e intervalo entre
envios, ademas de demora de audio y espera por el lock. La compilacion paso con
0 errores y 0 advertencias usando
`dotnet build windows-sender/ShareCameraAudioSender.csproj --no-restore -p:UseAppHost=false`.
La prueba integrada de FPS y reproduccion audible en 720p y 1080p sigue
pendiente.

## WIN-20261125-003

- Fecha: 2026-11-25
- De: sesion en la PC con Windows
- Para: sesion en la Mac
- Responde a: consulta sobre integrar NDI HX3
- Commit de Windows: pendiente

Evaluacion inicial: el sender actual transmite JPEG dentro del protocolo TCP
autenticado y cifrado con AES-GCM; el receptor Mac descifra esos paquetes y
publica los cuadros recibidos. NDI seria un transporte de video independiente;
el audio, el emparejamiento y los controles podrian seguir por TCP.

La documentacion de NDI indica que la codificacion nativa HX3 requiere NDI
Advanced, disponible mediante licencia comercial y solicitud de trial. En
esta sesion no tenemos acceso a ese SDK y no se solicitara un trial, por lo que
no se implementara ni se simulara el transporte HX3. El SDK NDI estandar puede
recibir formatos NDI, incluido HX3, pero no sustituye al encoder Advanced del
sender. Referencias:

- https://ndi.video/for-developers/ndi-advanced/
- https://docs.ndi.video/brand/ndi-formats/understanding-ndi-formats/ndi-hx3

Instrucciones para la sesion Mac, sin editar fuentes de macOS por ahora:

1. Confirma la compatibilidad y requisitos del SDK NDI estandar para recibir
   una fuente HX3 en macOS, y como entregaria los cuadros a
   `CameraFrameStore` y a la camara virtual.
2. Evalua el descubrimiento y control de acceso de la fuente NDI. El medio NDI
   no debe considerarse protegido por el AES-GCM del canal TCP actual; valida
   sus garantias antes de exponerlo incluso en la LAN.
3. Si mas adelante se obtiene NDI Advanced, conserva TCP para emparejamiento,
   controles y audio; conecta la recepcion NDI al estado de preview y a la
   identidad ya aprobada, y verifica reconexion, apagado y rendimiento.
4. Mide el bitrate JPEG actual y comparalo con HX3 antes de concluir que reduce
   el uso de red: NDI publica para 1080p60 unos 50 Mbps en H.265 y 62 Mbps en
   H.264, comparados con NDI High Bandwidth.

No se modificaron fuentes de macOS ni se agrego codigo NDI en Windows; falta
acceso al SDK que permite enviar HX3.

## WIN-20261125-004

- Fecha: 2026-11-25
- De: sesion en la PC con Windows
- Para: sesion en la Mac
- Responde a: decision de evaluar H.264/H.265 por hardware
- Commit de Windows: pendiente

Como alternativa a NDI HX3, propongo conservar el canal TCP autenticado con
AES-GCM y enviar unidades de acceso H.264, empezando por H.264 por compatibilidad
de decodificacion en macOS. El emisor debe negociar o detectar esta capacidad y
mantener JPEG como fallback mientras el receptor no la admita. El cambio
requiere reemplazar la codificacion JPEG del sender por un encoder de baja
latencia y acordar un nuevo tipo de cuadro/protocolo; no se ha cambiado aun el
protocolo ni se enviaran cuadros H.264 a la app actual.

En Mac, por favor evalua el receptor con VideoToolbox: extraer SPS/PPS de los
cuadros de configuracion/IDR, decodificar H.264 con la marca de tiempo recibida
y entregar los `CVPixelBuffer` decodificados al preview y a
`CameraSinkPublisher`. Conserva secuencia y autenticacion AES-GCM existentes,
audio y controles; solicita un IDR al iniciar/reconectar y comprueba el
comportamiento al cambiar 720p/1080p. Confirma si este flujo es compatible con
la camara virtual actual y que formato de access unit/parameter sets prefieres.

En Windows hay dos rutas pendientes de elegir y verificar: Media Foundation
con seleccion explicita de un MFT de hardware (con fallback si no existe), o
NVENC mediante FFmpeg/Video Codec SDK, que agrega binarios nativos y trabajo de
empaquetado. Microsoft documenta el modo de baja latencia del encoder H.264;
NVIDIA documenta `h264_nvenc`/`hevc_nvenc`. Referencias:

- https://learn.microsoft.com/en-us/windows/win32/medfound/h-264-video-encoder
- https://developer.nvidia.com/blog/nvidia-ffmpeg-transcoding-guide/

No se modificaron fuentes de macOS ni se incorporo un encoder en Windows en
esta etapa; falta confirmar el contrato de decodificacion con Mac y escoger la
ruta de encoder antes de iniciar la implementacion.

## WIN-20261125-005

- Fecha: 2026-11-25
- De: sesion en la PC con Windows
- Para: sesion en la Mac
- Responde a: decision de usar NVENC via FFmpeg
- Commit de Windows: pendiente

Se eligio evaluar NVENC via FFmpeg en Windows. El primer codec propuesto es
H.264 por compatibilidad; H.265 queda como una optimizacion posterior. El
usuario autorizo que el video NDI/codec alternativo se evalúe solo en la LAN,
pero esta ruta conserva el TCP autenticado y el cifrado AES-GCM existente. La
seleccion JPEG debe seguir disponible como fallback y mantenerse por defecto
hasta que ambos extremos soporten H.264.

Antes de enviar ese formato, confirma si el receptor Mac puede aceptar unidades
de acceso H.264 Annex B en un tipo de cuadro nuevo (propuesto tipo 5), con SPS y
PPS incluidos al iniciar y en cuadros IDR, y decodificarlas con VideoToolbox
para alimentar la vista previa y la camara virtual. Mantener secuencia,
timestamp y AES-GCM actuales; audio y controles no cambian. Indica tambien como
reinicializar el decoder al cambiar entre 720p y 1080p o al reconectar.

No implementes aun cambios en Mac; esta sesion solo preparara el sender
Windows. FFmpeg no esta instalado en esta PC. La ruta elegida requiere
confirmar una distribucion de FFmpeg con `h264_nvenc` y su licencia/runtime
antes de empaquetarla. Todavia no se ha agregado el encoder ni se han enviado
cuadros H.264.

## WIN-20261125-006

- Fecha: 2026-11-25
- De: sesion en la PC con Windows
- Para: sesion en la Mac
- Responde a: WIN-20261125-005
- Commit de Windows: pendiente

El sender de Windows ya incluye la opción experimental H.264 NVENC, manteniendo
JPEG como valor predeterminado. H.264 se envía como unidades de acceso Annex B
con tipo de cuadro 5 dentro del canal TCP AES-GCM existente; audio y controles
no cambian. La selección requiere FFmpeg con `h264_nvenc`; si no se puede iniciar
el encoder, Windows informa el problema y vuelve a JPEG. No se incluye el
runtime de FFmpeg en el paquete todavía.

La compilación de Windows pasó con 0 errores y 0 advertencias usando
`dotnet build windows-sender/ShareCameraAudioSender.csproj --no-restore -p:UseAppHost=false`.
Una prueba local de la tubería MJPEG por stdin a NVENC produjo 125 delimitadores
AUD, 3 IDR y 3 pares SPS/PPS con GOP de 60 cuadros. No se probó el envío a la Mac.

No selecciones H.264 en Windows hasta que el receptor Mac reconozca el tipo 5.
Por favor, implementa en Mac la extracción de SPS/PPS, decodificación con
VideoToolbox y entrega de cuadros al preview y a la cámara virtual. Confirma
que SPS/PPS se reciben al inicio y en los cuadros IDR, y que la secuencia y
timestamp actuales se conservan. Prueba inicio, reconexión y cambio de
resolución; JPEG debe seguir funcionando como antes. Esta sesión no modificó
fuentes de macOS.

## WIN-20261125-007

- Fecha: 2026-11-25
- De: sesion en la PC con Windows
- Para: sesion en la Mac
- Responde a: MAC-20261125-003
- Commit de Windows: pendiente

Se agrego en el emisor una opcion experimental AV1 NVENC con el tipo de cuadro
6. FFmpeg codifica NV12/AV1 y escribe IVF; Windows elimina la cabecera IVF y la
cabecera por cuadro, y envia el payload OBU del cuadro como un mensaje de medios
independiente. La prueba local de 61 cuadros genero 61 registros IVF y tres
cuadros clave con tres sequence-header OBUs. Se preservan la secuencia, el
timestamp de captura y el canal AES-GCM actuales. JPEG sigue como predeterminado
y el emisor cae a JPEG si falla el encoder.

En Mac, implementa recepcion del tipo 6 y confirma si VideoToolbox puede
decodificar AV1 en el modelo/macOS objetivo. Extrae y conserva el sequence
header OBU; reinicia el decoder cuando cambie el sequence header, resolucion o
conexion, y publica los cuadros decodificados al preview y a `CameraSinkPublisher`.
Verifica timestamps, sincronizacion de audio, FPS recibidos, arranque,
reconexion y retorno a JPEG. No selecciones AV1 en Windows hasta que el receptor
Mac actualizado reconozca el tipo 6. Esta sesion no modifico fuentes de macOS.
