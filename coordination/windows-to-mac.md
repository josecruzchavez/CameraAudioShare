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
- Commit de Windows: pendiente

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
