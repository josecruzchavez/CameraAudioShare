import AppKit
import SwiftUI

struct AboutView: View {
    @Environment(\.dismiss) private var dismiss
    @ObservedObject var releaseChecker: ReleaseChecker
    @State private var updateAlert: UpdateAlert?

    private struct UpdateAlert: Identifiable {
        let id = UUID()
        let title: String
        let message: String
        var url: URL?
    }

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                Label("Acerca de", systemImage: "info.circle")
                    .font(.title2.weight(.semibold))
                Spacer()
                Button("Listo") {
                    dismiss()
                }
                .keyboardShortcut(.defaultAction)
            }
            .padding()

            Divider()

            ScrollView {
                VStack(alignment: .leading, spacing: 14) {
                    VStack(alignment: .leading, spacing: 6) {
                        Text("GDW-CameraAudioShare")
                            .font(.title3.weight(.semibold))
                        Text("Recibe la cámara y el micrófono de Windows y publícalos en Mac como dispositivos virtuales independientes.")
                            .foregroundStyle(.secondary)
                            .fixedSize(horizontal: false, vertical: true)
                    }

                    GroupBox("Actualizaciones") {
                        VStack(alignment: .leading, spacing: 8) {
                            Text("Versión instalada: \(releaseChecker.installedVersion ?? "desconocida")")
                                .font(.caption)
                                .foregroundStyle(.secondary)

                            if let update = releaseChecker.availableUpdate {
                                Label(
                                    "Nueva versión \(update.version) disponible",
                                    systemImage: "arrow.down.circle"
                                )
                                Button("Ver release en GitHub") {
                                    openRelease(update.url)
                                }
                            } else {
                                Text("La app busca actualizaciones al iniciar y cada 72 horas. La descarga e instalación se hacen desde GitHub.")
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                                    .fixedSize(horizontal: false, vertical: true)
                            }

                            Button {
                                Task { await checkForUpdates() }
                            } label: {
                                if releaseChecker.isChecking {
                                    Label("Buscando actualizaciones…", systemImage: "arrow.triangle.2.circlepath")
                                } else {
                                    Label("Buscar actualizaciones", systemImage: "arrow.clockwise")
                                }
                            }
                            .disabled(releaseChecker.isChecking)
                        }
                        .frame(maxWidth: .infinity, alignment: .leading)
                    }

                    GroupBox("Cómo funciona") {
                        VStack(alignment: .leading, spacing: 8) {
                            Text("1. Windows captura la cámara y el micrófono seleccionados.")
                            Text("2. Envía video y audio mediante una conexión autenticada y cifrada en la red local.")
                            Text("3. Mac publica el video como cámara virtual y el audio como micrófono virtual.")
                            Text("4. En cada aplicación puedes seleccionar ambos dispositivos o solo uno.")
                        }
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .fixedSize(horizontal: false, vertical: true)
                    }

                    GroupBox("Ventajas y requisitos") {
                        VStack(alignment: .leading, spacing: 8) {
                            Text("• Reutiliza tus dispositivos, sin una capturadora HDMI.")
                            Text("• La transmisión va directamente por la red local; no depende de un servicio en la nube.")
                            Text("• La cámara virtual y el micrófono virtual son independientes; cada aplicación puede usar cualquiera de ellos o ambos.")
                            Text("• Requiere que Windows y Mac estén en la misma red y que los dispositivos virtuales estén instalados y autorizados.")
                            Text("• La latencia y la calidad dependen de la red y del equipo.")
                        }
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .fixedSize(horizontal: false, vertical: true)
                    }

                    GroupBox("Desarrollo") {
                        Text("Desarrollado con apoyo de inteligencia artificial, dirigido por José Cruz Chávez.")
                            .frame(maxWidth: .infinity, alignment: .leading)
                            .fixedSize(horizontal: false, vertical: true)
                    }

                    GroupBox("Enlaces") {
                        VStack(spacing: 7) {
                            aboutLink(
                                title: "Sitio del proyecto",
                                subtitle: "Información y novedades",
                                icon: "globe",
                                destination: URL(string: "https://sharecam.gdw.mx")!
                            )
                            Divider()
                            aboutLink(
                                title: "José Cruz Chávez",
                                subtitle: "Desarrollador",
                                icon: "person",
                                destination: URL(string: "https://josecruzchavez.com")!
                            )
                            Divider()
                            aboutLink(
                                title: "Desarrollos GDW",
                                subtitle: "Más proyectos",
                                icon: "hammer",
                                destination: URL(string: "https://gdw.mx")!
                            )
                            Divider()
                            aboutLink(
                                title: "Donaciones",
                                subtitle: "Apoya el desarrollo del proyecto",
                                icon: "heart.fill",
                                destination: URL(string: "https://www.paypal.com/paypalme/gestiondigitalweb")!
                            )
                        }
                        .frame(maxWidth: .infinity, alignment: .leading)
                    }
                }
                .padding()
            }
        }
        .frame(minWidth: 420, idealWidth: 460, minHeight: 420, idealHeight: 540)
        .alert(item: $updateAlert) { alert in
            if let url = alert.url {
                Alert(
                    title: Text(alert.title),
                    message: Text(alert.message),
                    primaryButton: .default(Text("Ver release")) {
                        openRelease(url)
                    },
                    secondaryButton: .cancel(Text("Ahora no"))
                )
            } else {
                Alert(
                    title: Text(alert.title),
                    message: Text(alert.message),
                    dismissButton: .default(Text("Aceptar"))
                )
            }
        }
    }

    @MainActor
    private func checkForUpdates() async {
        switch await releaseChecker.checkNow() {
        case .success(let update):
            if let update {
                updateAlert = UpdateAlert(
                    title: "Nueva versión disponible",
                    message: "GDW-CameraAudioShare \(update.version) está disponible. Se abrirá la página de GitHub para descargarla e instalarla.",
                    url: update.url
                )
            } else {
                updateAlert = UpdateAlert(
                    title: "Tienes la versión más reciente",
                    message: "No hay una versión más reciente de GDW-CameraAudioShare."
                )
            }
        case .failure(let error):
            updateAlert = UpdateAlert(
                title: "No se pudieron buscar actualizaciones",
                message: error.localizedDescription
            )
        }
    }

    private func openRelease(_ url: URL) {
        guard NSWorkspace.shared.open(url) else {
            updateAlert = UpdateAlert(
                title: "No se pudo abrir el release",
                message: "Abre la página de releases de GDW-CameraAudioShare en GitHub."
            )
            return
        }
    }

    private func aboutLink(
        title: String,
        subtitle: String,
        icon: String,
        destination: URL
    ) -> some View {
        Link(destination: destination) {
            HStack(spacing: 11) {
                Image(systemName: icon)
                    .font(.system(size: 14, weight: .semibold))
                    .foregroundStyle(Color.accentColor)
                    .frame(width: 34, height: 34)
                    .background(
                        Color.accentColor.opacity(0.1),
                        in: RoundedRectangle(cornerRadius: 9)
                    )

                VStack(alignment: .leading, spacing: 2) {
                    Text(title)
                        .font(.body.weight(.medium))
                        .foregroundStyle(.primary)
                    Text(subtitle)
                        .font(.caption)
                        .foregroundStyle(.secondary)
                }

                Spacer(minLength: 4)

                Image(systemName: "arrow.up.right")
                    .font(.caption.weight(.semibold))
                    .foregroundStyle(.tertiary)
            }
            .padding(.vertical, 4)
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
    }
}
