# Arquitectura y estado actual

## Requisitos de la aplicación

- Nombre de la app macOS: **GDW-CamaraAudioShareReceiver**.
- El emisor de Windows permite seleccionar una sola cámara y un solo micrófono.
- La ventana se oculta al área de notificación al cerrarla; el proceso continúa
  ejecutándose hasta elegir **Salir** en el menú del icono.
- El usuario puede habilitar el inicio automático con Windows, que inicia la
  aplicación oculta.
- Si no hay cámara disponible, la cámara virtual de macOS debe entregar una
  imagen genérica hasta que la cámara seleccionada vuelva a estar disponible.
- Si no hay micrófono, se debe enviar silencio y reanudar automáticamente el
  audio al reconectarlo.

La implementación permite capturar y transmitir video y audio desde Windows,
emparejar los equipos de forma autenticada y recibir los medios en macOS. El
receptor decodifica JPEG, H.264 y AV1, y publica video y audio mediante una
cámara virtual CoreMediaIO y un micrófono virtual HAL. Ambos dispositivos son
independientes y pueden seleccionarse juntos o por separado en otras apps. La
vista previa activa el envío de video; el audio se transmite por separado.

## Flujo

1. En Windows, el usuario selecciona una cámara y un micrófono disponibles.
2. El emisor captura video y audio, y los transmite por la red local.
3. En macOS, el receptor valida la sesión y entrega el video y el audio a sus
   respectivos dispositivos virtuales.
4. Otras aplicaciones de la Mac seleccionan la cámara virtual, el micrófono
   virtual o ambos, según sus necesidades.

## Componentes

- **Emisor Windows:** interfaz de selección, captura de cámara y captura de
  micrófono mediante WASAPI compartido, emparejamiento y transporte. La captura
  convierte el formato de origen a PCM mono de 48 kHz y 16 bits.
- **Receptor macOS:** app residente de barra de menús, inicio de sesión
  opcional, interfaz de estado y recepción autenticada de medios.
- **Cámara virtual macOS:** extensión CoreMediaIO que publica video BGRA a
  720p/1080p y 60 fps; la app solicita su activación en macOS.
- **Micrófono virtual macOS:** controlador HAL incluido en el paquete. El
  instalador lo copia a `/Library/Audio/Plug-Ins/HAL`; publica audio PCM mono
  de 48 kHz y 16 bits.
- **Vista previa:** controla el envío de video a la cámara virtual; apagarla
  detiene el video sin afectar la transmisión de audio.

Los controladores de cámara y audio se mantienen aislados del transporte para
que la recepción y las pruebas de red no dependan del ciclo de instalación de
extensiones del sistema.

## Transporte

El receptor anuncia `_gdwsharecam._tcp` mediante Bonjour/mDNS; el emisor Windows
busca ese servicio y conecta automáticamente por TCP al puerto 48760. En el
primer emparejamiento, ambos extremos muestran la identidad del otro y requieren
una aprobación explícita. Las claves de identidad se guardan localmente y las
siguientes conexiones se autentican y reconectan automáticamente. Solo se
permite una conexión activa.

El protocolo usa identidades de firma P-256 persistentes, claves efímeras
P-256 para el acuerdo de sesión y HKDF-SHA256 para derivar la clave de sesión.
Los mensajes de saludo y finalización se firman para autenticar ambos extremos.
La clave privada de Windows está protegida con DPAPI; la identidad de macOS y
la lista de emisores confiables se almacenan con permisos de usuario.

El transporte de medios usa tramas TCP con longitud, tipo, secuencia y timestamp
monotónico en microsegundos. Cada trama se cifra y autentica con AES-GCM y la
clave de sesión; el encabezado también se autentica. El límite de trama es 8 MiB.
El emisor envía video JPEG, H.264 o AV1 y audio PCM mono de 48 kHz, 16 bits, en
bloques de 20 ms. Si la cámara no admite el modo solicitado, usa el formato
compatible más cercano. Si no está disponible la cámara se envía una imagen
genérica; si no está disponible el micrófono se envía silencio. macOS valida la
secuencia y el tag de autenticación, decodifica el video y publica ambos medios
sincronizados en dispositivos virtuales independientes. La sincronización de
reproducción A/V está implementada.

No enviar audio ni video en texto claro ni aceptar conexiones de equipos no
aprobados. El emparejamiento no debe depender de exponer puertos a Internet.

## Etapas

1. Crear las interfaces y validar que cada app se ejecute en su plataforma
   (completo).
2. Enumerar y seleccionar dispositivos de captura en Windows (completo).
3. Implementar el transporte cifrado de audio/video sobre la sesión emparejada
   (completo).
4. Recibir, decodificar y previsualizar medios en macOS (completo; sincronización
   A/V completa).
5. Implementar e integrar la cámara virtual CoreMediaIO (completo).
6. Implementar e integrar el micrófono virtual HAL (completo).
7. Integrar, empaquetar y documentar la instalación de ambos dispositivos
   virtuales (completo).

La cámara y el micrófono virtuales aparecen como dispositivos independientes en
las apps de macOS; la reproducción de audio y video se mantiene sincronizada.
