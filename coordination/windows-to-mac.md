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
