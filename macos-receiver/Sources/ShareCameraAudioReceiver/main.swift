import SwiftUI

@main
struct ShareCameraAudioReceiverApp: App {
    @StateObject private var receiver = ReceiverModel()

    var body: some Scene {
        WindowGroup {
            ReceiverView(receiver: receiver)
                .frame(minWidth: 500, minHeight: 440)
        }
    }
}

private struct ReceiverView: View {
    @ObservedObject var receiver: ReceiverModel

    var body: some View {
        VStack(alignment: .leading, spacing: 16) {
            Text("GDW-ShareCameraAudio")
                .font(.largeTitle.bold())

            Label("Receptor para macOS", systemImage: "video")
                .font(.title3)

            Label(receiver.status, systemImage: "network")
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)

            GroupBox("Vista previa recibida") {
                VStack(spacing: 10) {
                    if let image = receiver.previewImage {
                        Image(nsImage: image)
                            .resizable()
                            .aspectRatio(contentMode: .fit)
                            .frame(maxWidth: .infinity, maxHeight: 300)
                    } else {
                        Image(systemName: "video")
                            .font(.system(size: 44))
                            .foregroundStyle(.secondary)
                            .frame(maxWidth: .infinity, minHeight: 160)
                        Text("Esperando imagen de Windows")
                            .font(.footnote)
                            .foregroundStyle(.secondary)
                    }

                    HStack {
                        Label("\(receiver.receivedVideoFrames) cuadros de video", systemImage: "video")
                        Spacer()
                        Label("\(receiver.receivedAudioPackets) bloques de audio", systemImage: "waveform")
                    }
                    .font(.footnote)
                    .foregroundStyle(.secondary)
                }
                .padding(.vertical, 4)
            }

            Divider()

            GroupBox("Conexión desde Windows") {
                VStack(alignment: .leading, spacing: 10) {
                    Text("El emisor se detecta automáticamente. En el primer emparejamiento, confirma la PC en esta Mac y la Mac en Windows.")
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                    Text("Ambos equipos deben estar en la misma red local.")
                        .font(.footnote)
                        .foregroundStyle(.secondary)
                }
                .frame(maxWidth: .infinity, alignment: .leading)
                .padding(.vertical, 4)
            }

            Label("Cámara virtual: pendiente", systemImage: "camera")
            Label("Micrófono virtual: pendiente", systemImage: "mic")

            Text("El video se muestra aquí y el audio se recibe cifrado. Los dispositivos virtuales para usar la cámara y el micrófono en otras aplicaciones todavía están pendientes.")
                .font(.footnote)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)
        }
        .padding(28)
        .alert(item: Binding(
            get: { receiver.pendingApproval },
            set: { if $0 == nil { receiver.rejectPendingDevice() } }
        )) { approval in
            Alert(
                title: Text("¿Confiar en este emisor?"),
                message: Text(
                    "\(approval.displayName) solicita emparejarse.\nHuella: \(approval.fingerprint)\n\nSolo aprueba equipos que reconozcas."
                ),
                primaryButton: .default(Text("Confiar y recordar")) {
                    receiver.approvePendingDevice()
                },
                secondaryButton: .cancel(Text("Rechazar")) {
                    receiver.rejectPendingDevice()
                }
            )
        }
    }
}
