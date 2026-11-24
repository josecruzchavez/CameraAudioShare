# Arquitectura inicial

## Requisitos de la aplicación

- Nombre de producto: **GDW-ShareCameraAudio**.
- El emisor de Windows permite seleccionar una sola cámara y un solo micrófono.
- La ventana se oculta al área de notificación al cerrarla; el proceso continúa
  ejecutándose hasta elegir **Salir** en el menú del icono.
- El usuario puede habilitar el inicio automático con Windows, que inicia la
  aplicación oculta.
- Si no hay cámara disponible, la cámara virtual de macOS debe entregar una
  imagen genérica hasta que la cámara seleccionada vuelva a estar disponible.
- Si no hay micrófono, se debe enviar silencio y reanudar automáticamente el
  audio al reconectarlo.

La implementación actual permite capturar y transmitir video y audio desde
Windows, emparejar los equipos de forma autenticada y recibir los medios en
macOS. El receptor de macOS vive en la barra de menús, puede registrarse para
abrir al iniciar sesión y muestra la vista previa y los contadores de recepción.
Todavía no publica una cámara ni un micrófono seleccionables por otras apps.

## Flujo

1. En Windows, el usuario selecciona una cámara y un micrófono disponibles.
2. El emisor captura video y audio, y los transmite por la red local.
3. En macOS, el receptor valida la sesión y entrega los medios a los
   componentes virtuales.
4. Otras aplicaciones de la Mac seleccionan esos componentes como cámara y
   micrófono normales.

## Componentes

- **Emisor Windows:** interfaz de selección, captura de cámara/micrófono,
  emparejamiento y transporte.
- **Receptor macOS:** app residente de barra de menús, inicio de sesión
  opcional, interfaz de estado y receptor de medios.
- **Cámara virtual macOS:** target CoreMediaIO implementado para publicar los
  cuadros compartidos por App Group; firma, activación y pruebas de integración
  pendientes.
- **Micrófono virtual macOS:** dispositivo de audio virtual mediante el
  mecanismo de Audio Server Plug-in y DriverKit compatible con la versión de
  macOS objetivo (pendiente).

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
El emisor solicita video JPEG de 1920 × 1080 a 60 fps y audio PCM mono de
48 kHz, 16 bits, en bloques de 20 ms. Si la cámara no admite ese modo, usa el
formato compatible más cercano. Si no está disponible la cámara se envía una
imagen genérica; si no está disponible el micrófono se envía silencio. macOS
valida la secuencia y el tag de autenticación, muestra el video, conserva el
contador total recibido y presenta la resolución JPEG real y los FPS medidos
con una ventana móvil de un segundo. La sincronización de reproducción A/V aún
no está implementada.

No enviar audio ni video en texto claro ni aceptar conexiones de equipos no
aprobados. El emparejamiento no debe depender de exponer puertos a Internet.

## Etapas

1. Crear las interfaces y validar que cada app se ejecute en su plataforma
   (completo).
2. Enumerar y seleccionar dispositivos de captura en Windows (completo).
3. Implementar el transporte cifrado de audio/video sobre la sesión emparejada
   (completo).
4. Recibir y previsualizar medios en macOS (completo; sincronización A/V
   pendiente).
5. Completar firma, autorización y pruebas de integración de la extensión
   virtual de cámara CoreMediaIO.
6. Implementar, firmar, autorizar y probar el dispositivo virtual de audio.
7. Completar la integración de medios con ambos dispositivos, empaquetar y
   documentar la instalación en ambos equipos.

El requisito de dispositivos seleccionables en otras apps de macOS se considera
completo solo al terminar las etapas 5 y 6.
