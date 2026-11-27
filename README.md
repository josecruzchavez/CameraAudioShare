# GDW-ShareCameraAudio

Proyecto para enviar por Ethernet la cámara y el micrófono seleccionados en una
PC con Windows 10/11 y recibirlos en una Mac como cámara y micrófono virtuales.

## Estructura

- `windows-sender/`: aplicación emisora para Windows.
- `macos-receiver/`: aplicación receptora para macOS.
- `docs/architecture.md`: arquitectura, protocolo y etapas de implementación.

## Estado

El emisor de Windows ya permite seleccionar y guardar una cámara y un
micrófono, quedarse en el área de notificación e iniciar opcionalmente con
Windows. Las dos apps se descubren automáticamente en la red local y establecen
una sesión autenticada. En el primer emparejamiento, cada equipo pide confirmar
la identidad del otro; después se reconectan automáticamente. Una vez conectadas,
Windows envía video JPEG por defecto o H.264/AV1 mediante NVENC, además de audio
PCM; los medios viajan cifrados. La Mac decodifica JPEG, H.264 y AV1, y publica
la señal mediante una cámara virtual y un micrófono virtual funcionales. Son
dispositivos independientes: cada aplicación puede seleccionar uno o ambos. El
video requiere que la vista previa de cámara esté activa; el audio se transmite
de forma independiente.
Si el audio deja de escucharse durante una sesión, el botón «Reiniciar audio» en
Windows vuelve a abrir la captura del micrófono sin reiniciar la cámara. Los
contadores de audio y video del diagnóstico de Windows vuelven a cero después
de 999.

## Requisitos para el producto final

- Windows 10/11 y macOS 13 o posterior.
- Ambos equipos en la misma red Ethernet.
- Permisos explícitos de cámara y micrófono en Windows.
- Componentes virtuales firmados y permisos de instalación/autorización en macOS.

Consulta [`macos-receiver/README.md`](macos-receiver/README.md) para instalar y
activar los dispositivos virtuales en Mac, y [`docs/architecture.md`](docs/architecture.md)
para la arquitectura y el estado actual.

Para coordinar las sesiones de Windows y macOS mediante Git, consulta
[`coordination/README.md`](coordination/README.md).
