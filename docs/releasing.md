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
  ejemplo `1.0.0` para la primera publicación. Para GitHub Actions, se lee de
  la propiedad `Version` del proyecto.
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

## 1. Preparar Windows localmente

Para preparar manualmente el EXE en Windows, desde `windows-sender`, compila
con la versión que se va a publicar. El proceso requiere .NET 8 SDK:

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

## 3. Automatizar las GitHub Releases

El workflow `.github/workflows/release.yml` se ejecuta al subir una etiqueta
`vMAJOR.MINOR.PATCH`. Compila Windows y macOS en runners separados, firma y
notariza el `.pkg`, y publica una Release con únicamente el EXE y el `.pkg`
como assets subidos. Incluye automáticamente las líneas de versión que leen
los comprobadores. GitHub también muestra sus archivos de código fuente
generados automáticamente.

La versión `v1.0.0` se publicó manualmente antes de añadir este workflow. Para
cada release futura:

1. Actualiza la propiedad `Version` en
   `windows-sender/ShareCameraAudioSender.csproj` y
   `CFBundleShortVersionString` en `macos-receiver/Resources/Info.plist`.
   Las versiones pueden avanzar por separado. El workflow establece
   `CFBundleVersion` usando el número de ejecución de Actions.
2. Sube esos cambios a `main`.
3. Crea y sube una etiqueta nueva, por ejemplo:

   ```sh
   git tag -a v1.0.1 -m "GDW-CameraAudioShare 1.0.1"
   git push origin v1.0.1
   ```

4. Revisa **Actions** para verificar los builds y la publicación de la Release.

### Configuración inicial de firma de macOS en Actions

En **Settings → Secrets and variables → Actions**, configura la variable
`APPLE_TEAM_ID` y estos secretos:

| Secret | Contenido |
| --- | --- |
| `APPLE_APPLICATION_CERTIFICATE_P12_BASE64` | Certificado Developer ID Application exportado como `.p12` y codificado en Base64 |
| `APPLE_APPLICATION_CERTIFICATE_P12_PASSWORD` | Contraseña del `.p12` de Application |
| `APPLE_INSTALLER_CERTIFICATE_P12_BASE64` | Certificado Developer ID Installer exportado como `.p12` y codificado en Base64 |
| `APPLE_INSTALLER_CERTIFICATE_P12_PASSWORD` | Contraseña del `.p12` de Installer |
| `APPLE_RECEIVER_PROFILE_BASE64` | Perfil Developer ID de la app anfitriona codificado en Base64 |
| `APPLE_CAMERA_PROFILE_BASE64` | Perfil Developer ID de la extensión de cámara codificado en Base64 |
| `APPLE_NOTARY_API_KEY_P8_BASE64` | Clave privada `.p8` de App Store Connect, codificada en Base64 |
| `APPLE_NOTARY_API_KEY_ID` | Key ID de la clave de App Store Connect |
| `APPLE_NOTARY_ISSUER_ID` | Issuer ID de App Store Connect |

No guardes estos archivos o valores en el repositorio ni los compartas por chat.
La carga de secretos es una configuración única; las releases siguientes
compilan y suben sus assets automáticamente al publicar la etiqueta.

Windows abre la página de la release para que el usuario reemplace el EXE
portable manualmente; la app no lo descarga ni lo instala.

## Firma de Windows y Microsoft Store

El EXE portable de GitHub se publica intencionalmente **sin firma de código**.
Windows puede mostrar un aviso de editor desconocido o SmartScreen; las notas de
la Release deben dejar claro que el ejecutable oficial se descarga desde este
repositorio.

La versión de Store usa un canal separado. Ejecuta manualmente el workflow
**Build Microsoft Store package** desde **Actions** para generar el `.msixupload`
y descarga el artifact `windows-store-msixupload-*` desde la ejecución. Extrae
el `.msixupload` y súbelo en la sección **Packages** de Partner Center. Este
archivo no se adjunta a la GitHub Release; Microsoft Store firma el paquete de
distribución y administra las actualizaciones de la app instalada desde Store.

El proyecto MSIX usa la identidad reservada en Partner Center:
`JosCruzChvez.GDWCameraAudioSender`. El workflow crea un paquete x64 sin firma
local, con versión derivada de `Version` en el proyecto Windows; Partner Center
lo firma al distribuirlo.
