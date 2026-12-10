# Publicar una versión

Este procedimiento publica Windows y macOS en **una sola GitHub Release**.
Los paquetes de cada plataforma se preparan en su sistema correspondiente; la
Release se reúne y publica desde la Mac para aprovechar la firma y
notarización del receptor macOS.

## Canales y archivos

| Canal | Paquete que se entrega | Firma y actualizaciones |
| --- | --- | --- |
| GitHub, Windows | `GDW.CameraAudioShare.Sender-win-Setup.exe` | Instalador Velopack sin firma de código. La app comprueba actualizaciones al iniciar; el usuario puede iniciar la descarga desde «Acerca de» y confirmar el reinicio. |
| GitHub, macOS | `GDW-CameraAudioShare-macOS.zip` y `install-virtual-microphone.sh` | La app se firma con Developer ID, se notariza y se valida con Gatekeeper. El receptor comprueba versiones y abre el release para descarga e instalación manual. |
| Microsoft Store | Paquete de envío `.msixupload` | Se envía a Partner Center por separado. Microsoft Store firma el paquete que distribuye y administra sus actualizaciones. |

El EXE independiente que aparece bajo `windows-sender/publish/<versión>` es
solo un insumo de compilación: **no se adjunta a la Release**. El empaquetado
Velopack se ejecuta con `--noPortable`, así que tampoco genera su ZIP portátil.
El instalador `Setup.exe` y los paquetes/metadatos Velopack sí deben publicarse
juntos; son necesarios para la instalación y las actualizaciones. Los usuarios
deben ejecutar el `Setup.exe`, no descargar manualmente los archivos auxiliares.

El `.msixupload` no forma parte del flujo actual de
`publish-windows.ps1`; debe generarse con el empaquetado MSIX y enviarse a
Partner Center. No lo adjuntes como si fuera el instalador normal de GitHub.

## Versiones y etiqueta de Release

Las versiones de las aplicaciones avanzan por separado:

- **Windows:** versión SemVer que se pasa al script de publicación, por
  ejemplo `1.2.0`.
- **macOS:** `CFBundleShortVersionString` en
  `macos-receiver/Resources/Info.plist`; incrementa también `CFBundleVersion`
  para cada build que publiques.

Usa una etiqueta SemVer única para cada Release conjunta, por ejemplo
`v1.0.0`, incrementándola en cada publicación. La etiqueta identifica la
Release del repositorio; no reemplaza las versiones independientes de las apps.
Incluye ambas versiones en las notas, respetando la línea `macOS Receiver` que
el actualizador del receptor compara con `CFBundleShortVersionString`:

```text
Windows Sender: 1.2.0
macOS Receiver: 0.9.4
```

El receptor consulta la última GitHub Release al iniciar y cada 72 horas. Si
encuentra una versión macOS superior, permite abrir la página del release; la
descarga y la instalación siguen siendo manuales. Una búsqueda manual también
está disponible en «Acerca de».

Cada Release publicada debe contener la versión actual de ambas plataformas.
Si solo cambió macOS, adjunta igualmente **todos los archivos Velopack de la
última versión de Windows**. El actualizador de Windows consulta los assets de
la Release más reciente; si faltan sus archivos de feed, no encontrará la
versión y registrará el resultado como una consulta fallida/sin actualización.

## 1. Preparar Windows

En Windows, desde `windows-sender`, compila con la versión que se va a publicar:

```powershell
.\publish-windows.ps1 -Version 1.2.0
```

El script restaura la herramienta Velopack fijada en
`windows-sender/dotnet-tools.json`, publica `win-x64` y crea los paquetes en
`windows-sender/releases/1.2.0`. Transfiere **todo el contenido** de esa
carpeta a la Mac. Incluye el Setup, el paquete completo y los metadatos de
Velopack; no selecciones archivos individuales ni copies el EXE de
`windows-sender/publish/1.2.0`.

La carpeta `releases/<versión>` se excluye de Git para evitar subir binarios al
repositorio como cambios de código. Se adjunta como assets al Release desde la
interfaz de GitHub.

## 2. Preparar y validar macOS

Antes de compilar, actualiza en `macos-receiver/Resources/Info.plist`:

- `CFBundleShortVersionString`: versión visible de Receiver.
- `CFBundleVersion`: número de build creciente.

La firma de distribución requiere la identidad **Developer ID Application** y
los perfiles Developer ID de la app anfitriona y la extensión de cámara. El
[README de macOS](../macos-receiver/README.md) documenta los nombres de perfil
configurados y el equipo Apple asociado.

Guarda las credenciales de notarización en el llavero con el perfil
`GDWShareCameraAudio`; no guardes la contraseña específica de app en el
repositorio ni en el script. Con la identidad y los perfiles instalados, desde
`macos-receiver` ejecuta:

```sh
SIGNING_MODE=developer-id \
NOTARY_PROFILE=GDWShareCameraAudio \
sh package-app.sh
```

El script firma la extensión de cámara, el controlador de micrófono y la app
con Hardened Runtime; crea el ZIP, lo envía a Apple, espera la notarización,
adjunta el ticket y valida Gatekeeper. Si cualquiera de esas validaciones falla,
no publiques el paquete. El archivo listo es
`macos-receiver/GDW-CameraAudioShare-macOS.zip`.

Adjunta también `macos-receiver/install-virtual-microphone.sh`: el usuario lo
necesita para instalar el controlador HAL después de copiar la app a
`/Applications`. Ese paso solicita privilegios de administrador.

## 3. Crear una Release conjunta desde la Mac

1. Inicia sesión en GitHub con una cuenta que pueda publicar Releases en
   `josecruzchavez/CameraAudioShare`.
2. Ve a **Releases → Draft a new release** y crea una etiqueta nueva. Escribe
   un título que indique que es la publicación conjunta.
3. En las notas, indica la versión de Windows y de macOS por separado y señala
   qué archivo debe descargar el usuario para cada plataforma.
4. Adjunta todos los archivos de `windows-sender/releases/<versión>` y los
   archivos de macOS indicados arriba.
5. Revisa que la lista incluya el `Setup.exe` de Velopack, sus paquetes y
   metadatos, el ZIP notarizado de macOS y el instalador del micrófono virtual.
   No adjuntes `publish/<versión>/GDW_Camera_Audio_Share.exe`, un ZIP portátil
   de Windows ni el `.msixupload` de Partner Center.
6. Publica la Release solo después de comprobar que están los assets de ambas
   plataformas. No publiques una Release conjunta incompleta: se convierte en
   la versión más reciente y puede dejar temporalmente sin feed a Velopack.

La publicación se puede hacer desde el navegador de GitHub en la Mac; no exige
crear un token manual. Si usas GitHub CLI, autentícate localmente con
`gh auth login --web` y verifica la sesión con `gh auth status`. No incluyas un
PAT en comandos guardados, archivos, notas de Release ni en la aplicación. La
app busca el feed de GitHub sin token; por ello el repositorio y las Releases
deben ser públicos para que las instalaciones puedan actualizarse sin
autenticación. Si el repo es privado, no existe una Release compatible o falla
la consulta, Windows muestra «No hay actualizaciones disponibles» al comprobar
manualmente y registra el motivo en
`%AppData%\GDW\ShareCameraAudio\logs\updates.log`; la comprobación automática
no muestra alertas.

## Firma de Windows y Microsoft Store

El instalador Velopack de GitHub se publica intencionalmente **sin firma de
código**. Windows puede mostrar un aviso de editor desconocido o SmartScreen;
las notas de Release deben dejar claro que el instalador oficial se descarga
desde este repositorio.

La versión de Store usa un canal separado. El `.msixupload` se genera para
Partner Center y se presenta allí; Microsoft Store firma el paquete de
distribución. La app instalada desde MSIX/Store no usa el actualizador
Velopack de GitHub.
