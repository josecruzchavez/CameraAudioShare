# Publicar una versión

Este procedimiento publica Windows y macOS en **una sola GitHub Release**.
Cada release pública debe tener exactamente dos assets: el EXE portable de
Windows y el instalador `.pkg` de macOS. Los paquetes se preparan en sus
sistemas correspondientes y la release se publica desde la Mac.

## Canales y archivos

| Canal | Único archivo que se entrega | Instalación y actualizaciones |
| --- | --- | --- |
| GitHub, Windows | `GDW-CameraAudioShare-Windows-x64.exe` | Ejecutable portable autocontenido. Busca versiones al iniciar (si corresponde) y cada 72 horas, y abre GitHub Releases para descarga manual; nunca descarga ni instala la actualización. |
| GitHub, macOS | `GDW-CameraAudioShare-macOS.pkg` | Paquete firmado con Developer ID Installer y notarizado. Instala la app y el controlador del micrófono virtual; la activación de la cámara puede requerir autorización del usuario. |
| Microsoft Store | Paquete de envío `.msixupload` | Canal separado: se envía a Partner Center, donde Microsoft firma el paquete distribuido y administra sus actualizaciones. |

El `.msixupload` no forma parte del flujo de GitHub ni de
`publish-windows.ps1`; se genera y se envía a Partner Center por separado.

## Versiones y etiqueta de Release

Las versiones de las aplicaciones avanzan por separado:

- **Windows:** versión SemVer que se pasa al script de publicación, por
  ejemplo `1.0.0` para la primera publicación.
- **macOS:** `CFBundleShortVersionString` en
  `macos-receiver/Resources/Info.plist`; incrementa también `CFBundleVersion`
  para cada build que publiques.

Usa una etiqueta SemVer única para cada Release conjunta, por ejemplo
`v1.0.0`, incrementándola en cada publicación. La etiqueta identifica la
Release del repositorio; no reemplaza las versiones independientes de las apps.
Incluye ambas versiones en las notas. Los comprobadores buscan las líneas
`Windows Sender` y `macOS Receiver`, y las comparan con la versión instalada de
cada app:

```text
Windows Sender: 1.0.0
macOS Receiver: 1.0.0
```

El receptor consulta la última GitHub Release al iniciar y cada 72 horas. Si
encuentra una versión macOS superior, permite abrir la página del release; la
descarga y la instalación siguen siendo manuales. Una búsqueda manual también
está disponible en «Acerca de».

Cada Release debe contener las versiones actuales de ambas plataformas, aun
cuando solo una haya cambiado. Ambos comprobadores leen la versión
correspondiente de las notas de la release.

## 1. Preparar Windows

En Windows, desde `windows-sender`, compila con la versión que se va a publicar.
El proceso requiere .NET 8 SDK:

```powershell
.\publish-windows.ps1 -Version 1.0.0
```

El script publica `win-x64` como ejecutable autocontenido y copia el EXE final
a `windows-sender/releases/1.0.0/GDW-CameraAudioShare-Windows-x64.exe`.
Transfiere ese único archivo a la Mac. No adjuntes contenido de
`windows-sender/publish/1.0.0`; es una carpeta de compilación.

La carpeta `releases/<versión>` se excluye de Git para evitar subir binarios al
repositorio como cambios de código. La carpeta debe contener solo el EXE final;
el script se detiene si encuentra otros archivos para evitar incluir assets
obsoletos accidentalmente.

## 2. Preparar y validar macOS

Antes de compilar, actualiza en `macos-receiver/Resources/Info.plist`:

- `CFBundleShortVersionString`: versión visible de Receiver.
- `CFBundleVersion`: número de build creciente.

La firma de distribución requiere la identidad **Developer ID Application** y
los perfiles Developer ID de la app anfitriona y la extensión de cámara.
También se necesita un certificado **Developer ID Installer** para firmar el
`.pkg`. El [README de macOS](../macos-receiver/README.md) documenta los nombres
de perfil configurados y el equipo Apple asociado.

Guarda las credenciales de notarización en el llavero con el perfil
`GDWShareCameraAudio`; no guardes la contraseña específica de app en el
repositorio ni en el script. Con las identidades y los perfiles instalados,
desde `macos-receiver` ejecuta:

```sh
SIGNING_MODE=developer-id \
NOTARY_PROFILE=GDWShareCameraAudio \
sh package-app.sh
```

El script firma la extensión de cámara, el controlador HAL y la app con
Hardened Runtime. Primero notariza y valida la app; después crea el instalador,
lo firma con **Developer ID Installer**, lo notariza y valida el ticket y
Gatekeeper. El archivo listo es
`macos-receiver/GDW-CameraAudioShare-macOS.pkg`. El paquete instala la app en
`/Applications` y el controlador del micrófono en
`/Library/Audio/Plug-Ins/HAL`; el usuario puede tener que autorizar la
activación de la cámara desde macOS. No adjuntes el ZIP temporal ni
`install-virtual-microphone.sh`.

## 3. Crear una Release conjunta desde la Mac

1. Inicia sesión en GitHub con una cuenta que pueda publicar Releases en
   `josecruzchavez/CameraAudioShare`.
2. Ve a **Releases → Draft a new release** y crea una etiqueta nueva. Escribe
   un título que indique que es la publicación conjunta.
3. En las notas, indica la versión de Windows y de macOS por separado y señala
   qué archivo debe descargar el usuario para cada plataforma.
4. Adjunta únicamente
   `windows-sender/releases/<versión>/GDW-CameraAudioShare-Windows-x64.exe`
   y `macos-receiver/GDW-CameraAudioShare-macOS.pkg`.
5. Comprueba que la lista contiene exactamente esos dos assets. No adjuntes
   archivos auxiliares, el ZIP temporal, el script de instalación del
   micrófono, contenido de `publish/<versión>` ni el `.msixupload` de Partner
   Center.
6. Publica la Release después de validar ambos paquetes y las notas de versión.

La publicación se puede hacer desde el navegador de GitHub en la Mac; no exige
crear un token manual. Si usas GitHub CLI, autentícate localmente con
`gh auth login --web` y verifica la sesión con `gh auth status`. No incluyas un
PAT en comandos guardados, archivos, notas de Release ni en la aplicación. El
receptor y el emisor consultan las Releases públicas de GitHub sin token.
Windows abre la página de la release para que el usuario reemplace el EXE
portable manualmente; la app no lo descarga ni lo instala.

## Firma de Windows y Microsoft Store

El EXE portable de GitHub se publica intencionalmente **sin firma de código**.
Windows puede mostrar un aviso de editor desconocido o SmartScreen; las notas de
la Release deben dejar claro que el ejecutable oficial se descarga desde este
repositorio.

La versión de Store usa un canal separado. El `.msixupload` se genera para
Partner Center y se presenta allí; Microsoft Store firma el paquete de
distribución. La app instalada desde MSIX/Store usa el canal de actualización
de Microsoft Store.
