# GDW-CameraAudioShare

![GDW-CameraAudioShare project cover: Windows to macOS](assets/gdw-camera-audio-share-cover.png)

[Español](README.md)

**Use your Windows PC's power in the apps on your Mac.** GDW-CameraAudioShare
streams video and audio over your local network so you can use them as virtual
camera and microphone devices on your Mac, while keeping your processing apps
on the PC.

### Why GDW-CameraAudioShare?

The Mac's built-in camera and features such as Studio Light are useful, but you
may want to process video with your PC's dedicated GPU and take advantage of
its effects and graphics capabilities before using it in a macOS app.
GDW-CameraAudioShare encodes video on Windows—including H.264 and AV1 with
NVENC on compatible hardware—and delivers it to your Mac as a virtual camera.
You can keep your Windows workflow and select the resulting feed in video
calling or recording apps on your Mac.

Audio works in a similar way: process or enhance sound in Windows with the apps
you choose, then send the final mix to your Mac as a virtual microphone. The
camera and microphone are independent, so you can use either one or both. The
goal is to make this PC-to-Mac workflow simple while preserving the benefits of
your existing tools and hardware.

The connection uses an authenticated and encrypted session on your local
network; you do not need to expose ports to the Internet. Performance and
available features depend on your hardware, network, and apps.

- **Platforms:** Windows 10/11 and macOS 13 or later.
- **Network:** Both computers must be on the same local network over Ethernet or Wi-Fi.
- **Windows sender:** `windows-sender/`.
- **macOS receiver:** `macos-receiver/`.
- **Website:** [avshare.gdw.mx](https://avshare.gdw.mx).
- **Developer:** [José Cruz Chávez](https://josecruzchavez.com).
- **Buy me a coffee:** [Support this project](https://www.paypal.com/paypalme/gestiondigitalweb).
- **More projects:** [Desarrollos GDW](https://gdw.mx).
- **Changelog:** [CHANGELOG.md](CHANGELOG.md).
- **macOS installation:** [Receiver guide](macos-receiver/README.md).
- **Architecture:** [docs/architecture.md](docs/architecture.md).
- **Releasing:** [docs/releasing.md](docs/releasing.md).

## Table of contents

- [Features](#features)
- [Requirements](#requirements)
- [Installation](#installation)
- [Project structure](#project-structure)
- [Status](#status)
- [Apps](#apps)
- [Alternatives and differences](#alternatives-and-differences)
- [Search terms](#search-terms)

---

## Features

- Streams JPEG, H.264, or AV1 video and mono PCM audio.
- Automatically discovers the computers on the local network and requires
  explicit approval during the first pairing.
- Encrypts and authenticates media in transit.
- Publishes independent virtual camera and microphone devices on macOS.
- Windows and macOS check for new releases; downloads and installation are
  handled manually from GitHub Releases.

## Requirements

- Windows 10/11 and macOS 13 or later.
- Both computers connected to the same local network over Ethernet or Wi-Fi.
- Camera and microphone permissions on Windows.
- System authorization to install the virtual devices on macOS; the virtual
  microphone requires administrator privileges.

## Installation

Download the portable Windows executable and macOS `.pkg` installer from
[GitHub Releases](https://github.com/josecruzchavez/CameraAudioShare/releases).
On Windows, keep the EXE in a permanent folder in your user profile, such as
`%LOCALAPPDATA%\Programs\GDW-CameraAudioShare`, and run it from there. To
update, exit the app from the notification-area icon and replace the EXE with
the new file from the official release. Your settings remain in `%AppData%`;
only download or run the executable from the official release.
If you enable automatic startup, first keep the EXE in its permanent folder
and then enable the option in the app. Windows stores that preference in your
user registry. If you later move the EXE, launch it once from the new location
to refresh the startup path.
On Mac, the `.pkg` installs the app and virtual microphone driver; macOS may
ask you to authorize activation of the virtual camera. See the
[receiver guide](macos-receiver/README.md). To build the packages or publish a
combined release, follow [docs/releasing.md](docs/releasing.md).

The currently available version is free to download and use from
[GitHub Releases](https://github.com/josecruzchavez/CameraAudioShare/releases).

## Project structure

- `windows-sender/`: Windows sender app.
- `macos-receiver/`: macOS receiver app.
- `docs/architecture.md`: architecture, protocol, and implementation status.
- `docs/releasing.md`: preparing packages and publishing a combined release
  from a Mac.

## Status

The Windows sender can select and save a camera and microphone, stay in the
notification area, and optionally start with Windows. The two apps discover
each other on the local network and establish an authenticated session. During
the first pairing, each computer asks the user to confirm the other's identity;
after that, they reconnect automatically. Once connected, Windows sends JPEG
video by default or H.264/AV1 through NVENC, along with PCM audio; media is
encrypted in transit. The Mac decodes JPEG, H.264, and AV1 and publishes the
feed through working virtual camera and microphone devices. They are
independent, so each app can select either or both. Video requires the camera
preview to be active; audio is transmitted independently.

Audio and video playback stays synchronized on the Mac receiver; the camera
and microphone remain independent devices, and audio can continue when the
video preview is off.

If audio stops during a session, the **Restart audio** button in Windows
reopens microphone capture without restarting the camera. Windows audio and
video diagnostic counters roll over after 999.

## Apps

### GDW Camera & Audio Sender for Windows

Captures the selected camera and audio, lets you configure video encoding, and
sends the media to the Mac. The preview must be active to transmit video;
audio works independently.

![Screenshot of the GDW Camera & Audio Sender app for Windows](assets/windows-sender-capture.png)

### GDW-CameraAudioShare for macOS

Receives the stream and publishes virtual camera and microphone devices that
you can select in your Mac apps.

![Screenshot of the GDW-CameraAudioShare receiver app for macOS](assets/mac_app.png)

## Alternatives and differences

GDW-CameraAudioShare connects the processing you already do on a Windows PC
with the apps you use on macOS. It does not replace built-in Mac features or
third-party camera and audio tools; it provides a way to deliver video and
audio processed on Windows to those apps as virtual devices. Results depend on
the hardware, configuration, network, and apps, so visual or audio improvements
are not guaranteed in every case.

| Option | Focus | Difference from GDW-CameraAudioShare |
| --- | --- | --- |
| macOS Studio Light and built-in camera | Camera effects and controls available on the Mac. | GDW-CameraAudioShare lets you prepare video on Windows and use it as a virtual camera in macOS apps. |
| Single-system virtual camera software | Applies effects and publishes a virtual camera on the same computer. | This project connects two computers: Windows processes/captures, and macOS receives the virtual device. |
| Virtual audio routing | Connects audio apps within one system. | GDW-CameraAudioShare streams the final audio from Windows so macOS can use it as a microphone. |

These alternatives can complement one another. This comparison describes the
project's purpose; it is not an exhaustive product evaluation or a claim of
superiority.

## Search terms

GDW-CameraAudioShare is a **virtual camera for Mac from a Windows PC** and a
**local Windows-to-macOS audio bridge over Ethernet or Wi-Fi**. It lets you use
video processed with your Windows GPU—including NVENC on compatible hardware—
and audio produced with effects, filters, or enhancements in Mac apps. It
provides independent virtual camera and microphone devices, encrypted
streaming, and authenticated pairing.

**Related searches:** Windows PC camera to Mac, use a Windows or NVIDIA GPU for
Mac camera effects, stream a camera to macOS over Ethernet or Wi-Fi, Windows
virtual microphone for Mac, send processed Windows audio to Mac, NVENC H.264/AV1
for Mac, alternative to macOS Studio Light, virtual camera and microphone
between Windows and Mac.

**Related search terms:** Windows PC camera to Mac, virtual camera for macOS,
use Windows GPU effects on Mac video calls, NVIDIA NVENC camera streaming,
Windows audio processing to Mac microphone, virtual microphone from Windows to
macOS, encrypted local camera and audio streaming.

Development of GDW-CameraAudioShare was assisted by artificial intelligence
tools.
