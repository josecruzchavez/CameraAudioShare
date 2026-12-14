# GDW-CameraAudioShare

![Portada del proyecto GDW-CameraAudioShare: Windows a macOS](assets/gdw-camera-audio-share-cover.png)

[English](README.en.md)

**Aprovecha la potencia de tu PC con Windows en las aplicaciones de tu Mac.**
GDW-CameraAudioShare transmite video y audio por la red local para que puedas
usar la cámara virtual y el micrófono virtual de la Mac, sin mover tus
aplicaciones de procesamiento a otro equipo.

### ¿Por qué GDW-CameraAudioShare?

La cámara integrada de la Mac y funciones como Modo de estudio son útiles, pero
puede que quieras procesar el video con la GPU dedicada de tu PC y aprovechar
sus efectos y capacidades gráficas antes de usarlo en una aplicación de macOS.
Con GDW-CameraAudioShare, Windows codifica el video —incluidos H.264 y AV1 con
NVENC en hardware compatible— y lo entrega a la Mac como una cámara virtual.
Así puedes usar tu flujo de trabajo de Windows y seleccionar el resultado desde
las aplicaciones de videollamadas o grabación de la Mac.

El audio funciona de forma similar: procesa o mejora el sonido en Windows con
las aplicaciones que prefieras y envía la mezcla final a la Mac como micrófono
virtual. La cámara y el micrófono son independientes, por lo que puedes usar uno
o ambos. El objetivo es que este flujo entre PC y Mac sea sencillo, sin perder
las ventajas de tus herramientas y hardware existentes.

La conexión se establece en la red local mediante una sesión autenticada y
cifrada; no requiere exponer puertos a Internet. El rendimiento y las funciones
disponibles dependen del hardware, la red y las aplicaciones utilizadas.

- **Plataformas:** Windows 10/11 y macOS 13 o posterior.
- **Red:** ambos equipos en la misma red local, por Ethernet o Wi-Fi.
- **Emisor Windows:** `windows-sender/`.
- **Receptor macOS:** `macos-receiver/`.
- **Sitio web:** [avshare.gdw.mx](https://avshare.gdw.mx).
- **Desarrollador:** [José Cruz Chávez](https://josecruzchavez.com).
- **Invítame un café:** [apoya este proyecto](https://www.paypal.com/paypalme/gestiondigitalweb).
- **Otros proyectos:** [Desarrollos GDW](https://gdw.mx).
- **Cambios:** [CHANGELOG.md](CHANGELOG.md).
- **Instalación en macOS:** [guía del receptor](macos-receiver/README.md).
- **Arquitectura:** [docs/architecture.md](docs/architecture.md).
- **Publicar una versión:** [docs/releasing.md](docs/releasing.md).

## Índice

- [Características](#características)
- [Requisitos](#requisitos)
- [Instalación](#instalación)
- [Estructura](#estructura)
- [Estado](#estado)
- [Aplicaciones](#aplicaciones)
- [Alternativas y diferencias](#alternativas-y-diferencias)
- [Términos de búsqueda](#términos-de-búsqueda--search-terms)

---

## Características

- Transmite video JPEG, H.264 o AV1 y audio PCM mono.
- Descubre automáticamente los equipos en la red local y requiere aprobación
  explícita durante el primer emparejamiento.
- Cifra y autentica los medios en tránsito.
- Publica cámara y micrófono virtuales independientes en macOS.
- Windows y macOS comprueban si hay nuevas versiones; la descarga e instalación
  se hacen manualmente desde GitHub Releases.

## Requisitos

- Windows 10/11 y macOS 13 o posterior.
- Ambos equipos conectados a la misma red local, por Ethernet o Wi-Fi.
- Permisos de cámara y micrófono en Windows.
- Para instalar los dispositivos virtuales en macOS, autorización del sistema;
  el micrófono virtual requiere privilegios de administrador.

## Instalación

Descarga el ejecutable portable de Windows y el instalador `.pkg` de macOS desde
[GitHub Releases](https://github.com/josecruzchavez/CameraAudioShare/releases).
En Windows, guarda el EXE en una carpeta permanente de tu usuario, por ejemplo
`%LOCALAPPDATA%\Programs\GDW-CameraAudioShare`, y ejecútalo desde allí. Para
actualizarlo, sal de la aplicación desde el icono del área de notificación y
reemplaza el EXE por el nuevo descargado de la release oficial. Tus ajustes se
conservan en `%AppData%`; no guardes ni ejecutes el archivo desde una fuente no
oficial.
Si activarás el inicio automático, deja primero el EXE en su carpeta definitiva
y habilita la opción desde la aplicación. Windows guarda esa opción en el
registro de tu usuario. Si luego mueves el EXE, ejecútalo una vez desde la nueva
ubicación para actualizar la ruta de inicio.
En Mac, el `.pkg` instala la aplicación y el controlador del micrófono virtual;
macOS puede pedir autorización para activar la cámara virtual. Consulta la
[guía del receptor](macos-receiver/README.md). Para compilar los paquetes o
publicar una release conjunta, sigue [docs/releasing.md](docs/releasing.md).

La versión disponible actualmente se puede descargar y usar gratis desde
[GitHub Releases](https://github.com/josecruzchavez/CameraAudioShare/releases).

## Estructura

- `windows-sender/`: aplicación emisora para Windows.
- `macos-receiver/`: aplicación receptora para macOS.
- `docs/architecture.md`: arquitectura, protocolo y etapas de implementación.
- `docs/releasing.md`: preparar paquetes y publicar una Release conjunta desde Mac.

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
La reproducción de audio y video se mantiene sincronizada en el receptor Mac;
la cámara y el micrófono siguen siendo dispositivos independientes y el audio
puede continuar cuando la vista previa de video está apagada.

Si el audio deja de escucharse durante una sesión, el botón «Reiniciar audio» en
Windows vuelve a abrir la captura del micrófono sin reiniciar la cámara. Los
contadores de audio y video del diagnóstico de Windows vuelven a cero después
de 999.

## Requisitos para el producto final

- Windows 10/11 y macOS 13 o posterior.
- Ambos equipos en la misma red local, por Ethernet o Wi-Fi.
- Permisos explícitos de cámara y micrófono en Windows.
- Componentes virtuales firmados y permisos de instalación/autorización en macOS.

Consulta [macos-receiver/README.md](macos-receiver/README.md) para instalar y
activar los dispositivos virtuales en Mac, y [docs/architecture.md](docs/architecture.md)
para la arquitectura y el estado actual.

## Aplicaciones

### GDW Camera & Audio Sender para Windows

Captura la cámara y el audio seleccionados, permite configurar la codificación
de video y envía los medios a la Mac. La vista previa debe estar activa para
transmitir video; el audio funciona de manera independiente.

![Captura de la aplicación emisora GDW Camera & Audio Sender para Windows](assets/windows-sender-capture.png)

### GDW-CameraAudioShare para macOS

Recibe la transmisión y publica la cámara y el micrófono virtuales para que
puedas seleccionarlos desde tus aplicaciones de Mac.

![Captura de la aplicación receptora GDW-CameraAudioShare para macOS](assets/mac_app.png)

## Alternativas y diferencias

GDW-CameraAudioShare conecta el procesamiento que ya realizas en una PC con
Windows con las aplicaciones que usas en macOS. No reemplaza las funciones
integradas de la Mac ni las herramientas de cámara o audio de terceros: ofrece
una forma de entregarles como dispositivos virtuales el video y el audio
procesados en Windows. El resultado depende del hardware, la configuración, la
red y las aplicaciones; no se garantiza una mejora visual o sonora en todos
los casos.

| Opción | Enfoque | Diferencia frente a GDW-CameraAudioShare |
| --- | --- | --- |
| Modo de estudio y cámara integrada de macOS | Efectos y controles de cámara disponibles en la Mac. | GDW-CameraAudioShare permite preparar el video en Windows y usarlo como cámara virtual en aplicaciones de macOS. |
| Software de cámara virtual para un solo sistema | Aplica efectos y publica una cámara virtual en el mismo equipo. | Este proyecto enlaza dos equipos: Windows procesa/captura y macOS recibe el dispositivo virtual. |
| Enrutamiento de audio virtual | Conecta aplicaciones de audio dentro de un sistema. | GDW-CameraAudioShare transmite el audio final desde Windows para que macOS lo vea como micrófono. |

Las alternativas pueden ser complementarias. Esta comparación describe el
propósito del proyecto, no una evaluación exhaustiva de productos ni una
afirmación de superioridad.

## Términos de búsqueda / Search terms

GDW-CameraAudioShare es una **cámara virtual para Mac desde una PC con Windows**
y un **puente local de audio de Windows a macOS por Ethernet o Wi-Fi**. Permite
usar en aplicaciones de Mac el video procesado con la GPU de Windows —incluido
NVENC en hardware compatible— y el audio final producido con efectos, filtros
o mejoras.
Ofrece cámara y micrófono virtuales independientes, transmisión cifrada y
emparejamiento autenticado.

**Búsquedas relacionadas:** cámara virtual Windows a Mac, usar GPU NVIDIA de PC
en cámara para Mac, transmitir cámara por Ethernet o Wi-Fi a macOS, micrófono
virtual Windows para Mac, enviar audio procesado de Windows a Mac, NVENC H.264
AV1 Mac, alternativa a Modo de estudio, cámara y micrófono virtual entre Windows
y Mac.

**Related search terms:** Windows PC camera to Mac, virtual camera for macOS,
use Windows GPU effects on Mac video calls, NVIDIA NVENC camera streaming,
Windows audio processing to Mac microphone, virtual microphone from Windows to
macOS, encrypted local camera and audio streaming.

El desarrollo de GDW-CameraAudioShare contó con apoyo de herramientas de
inteligencia artificial.

