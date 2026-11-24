import AppKit
import ServiceManagement
import SystemExtensions
import SwiftUI

@main
struct ShareCameraAudioReceiverApp: App {
    @StateObject private var receiver = ReceiverModel()
    @StateObject private var loginItem = LoginItemSettings()
    @StateObject private var cameraExtension = CameraExtensionManager()

    var body: some Scene {
        MenuBarExtra("GDW-ShareCameraAudio", systemImage: "video") {
            ReceiverView(
                receiver: receiver,
                loginItem: loginItem,
                cameraExtension: cameraExtension
            )
        }
        .menuBarExtraStyle(.window)
    }
}

@MainActor
private final class CameraExtensionManager: NSObject, ObservableObject, @preconcurrency OSSystemExtensionRequestDelegate {
    @Published private(set) var status = "Cámara virtual pendiente de activar."
    @Published private(set) var isRequesting = false

    func activate() {
        let applicationDirectory = Bundle.main.bundleURL
            .deletingLastPathComponent()
            .resolvingSymlinksInPath()
        let requiredDirectory = URL(fileURLWithPath: "/Applications", isDirectory: true)
            .resolvingSymlinksInPath()
        guard applicationDirectory == requiredDirectory else {
            status = "Abre GDW-ShareCameraAudio desde /Applications para activar la cámara virtual."
            return
        }

        let request = OSSystemExtensionRequest.activationRequest(
            forExtensionWithIdentifier: "com.gdw.sharecameraaudio.receiver.ShareCameraAudioCameraExtension",
            queue: .main
        )
        request.delegate = self
        isRequesting = true
        status = "Solicitando activación de la cámara virtual..."
        OSSystemExtensionManager.shared.submitRequest(request)
    }

    func requestNeedsUserApproval(_ request: OSSystemExtensionRequest) {
        status = "Autoriza la cámara virtual en Configuración del Sistema."
    }

    func request(
        _ request: OSSystemExtensionRequest,
        didFinishWithResult result: OSSystemExtensionRequest.Result
    ) {
        isRequesting = false
        switch result {
        case .completed:
            status = "Cámara virtual activada."
        case .willCompleteAfterReboot:
            status = "Reinicia la Mac para terminar la activación."
        @unknown default:
            status = "La solicitud de activación terminó con un resultado desconocido."
        }
    }

    func request(_ request: OSSystemExtensionRequest, didFailWithError error: Error) {
        isRequesting = false
        status = "No se pudo activar la cámara virtual: \(error.localizedDescription)"
    }

    func request(
        _ request: OSSystemExtensionRequest,
        actionForReplacingExtension existing: OSSystemExtensionProperties,
        withExtension new: OSSystemExtensionProperties
    ) -> OSSystemExtensionRequest.ReplacementAction {
        .replace
    }
}

@MainActor
private final class LoginItemSettings: ObservableObject {
    @Published private(set) var isEnabled = false
    @Published private(set) var statusMessage: String?

    init() {
        refresh()
    }

    func setEnabled(_ enabled: Bool) {
        do {
            if enabled {
                try SMAppService.mainApp.register()
            } else {
                try SMAppService.mainApp.unregister()
            }
            refresh()
            if enabled && !isEnabled {
                statusMessage = "macOS no registró la app como ítem de inicio de sesión."
            } else if !enabled && isEnabled {
                statusMessage = "macOS no pudo quitar la app de los ítems de inicio de sesión."
            }
        } catch {
            refresh()
            statusMessage = "No se pudo actualizar el inicio de sesión: \(error.localizedDescription)"
        }
    }

    func refresh() {
        switch SMAppService.mainApp.status {
        case .enabled:
            isEnabled = true
            statusMessage = nil
        case .requiresApproval:
            isEnabled = true
            statusMessage = "Permite la app en Configuración del Sistema > General > Ítems de inicio."
        case .notRegistered, .notFound:
            isEnabled = false
            statusMessage = nil
        @unknown default:
            isEnabled = false
            statusMessage = "No se pudo determinar el estado de inicio de sesión."
        }
    }
}

private struct ReceiverView: View {
    @Environment(\.dismiss) private var dismiss
    @ObservedObject var receiver: ReceiverModel
    @ObservedObject var loginItem: LoginItemSettings
    @ObservedObject var cameraExtension: CameraExtensionManager
    @AppStorage("showCameraPreview") private var isPreviewVisible = true

    var body: some View {
        VStack(alignment: .leading, spacing: 12) {
            HStack {
                Text("GDW-ShareCameraAudio")
                    .font(.headline)
                Spacer()
                Button {
                    dismiss()
                } label: {
                    Image(systemName: "xmark")
                }
                .buttonStyle(.plain)
                .help("Cerrar panel")
                Button {
                    NSApplication.shared.terminate(nil)
                } label: {
                    Image(systemName: "power")
                }
                .buttonStyle(.plain)
                .help("Salir")
            }

            HStack(spacing: 8) {
                Circle()
                    .fill(connectionColor)
                    .frame(width: 9, height: 9)
                Text(receiver.connectionState.title)
                    .font(.subheadline)
                Spacer()
            }

            if receiver.connectionState == .error {
                Text(receiver.status)
                    .font(.caption)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }

            Toggle("Mostrar vista previa", isOn: $isPreviewVisible)
                .font(.subheadline)

            if isPreviewVisible {
                GroupBox("Vista previa") {
                    Group {
                        if let image = receiver.previewImage {
                            Image(nsImage: image)
                                .resizable()
                                .aspectRatio(contentMode: .fit)
                        } else {
                            VStack(spacing: 8) {
                                Image(systemName: "video")
                                    .font(.system(size: 36))
                                    .foregroundStyle(.secondary)
                                Text("Esperando señal de Windows")
                                    .font(.caption)
                                    .foregroundStyle(.secondary)
                            }
                        }
                    }
                    .frame(width: 320, height: 180)
                    .frame(maxWidth: .infinity)
                }
            } else {
                Text("Vista previa oculta; la recepción de medios continúa activa.")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }

            HStack {
                Label("Video: \(receiver.receivedVideoFrames)", systemImage: "video")
                Spacer()
                Label("Audio: \(receiver.receivedAudioPackets)", systemImage: "waveform")
            }
            .font(.caption)
            .foregroundStyle(.secondary)

            HStack {
                Text(
                    receiver.receivedVideoWidth > 0
                        ? "Resolución: \(receiver.receivedVideoWidth) × \(receiver.receivedVideoHeight) px"
                        : "Resolución: —"
                )
                Spacer()
                Text("FPS: \(receiver.receivedVideoFramesPerSecond, specifier: "%.1f")")
            }
            .font(.caption2)
            .foregroundStyle(.secondary)

            Text(receiver.cameraShareStatus)
                .font(.caption2)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)

            Button("Activar cámara virtual") {
                cameraExtension.activate()
            }
            .disabled(cameraExtension.isRequesting)

            Text(cameraExtension.status)
                .font(.caption2)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)

            Toggle(
                "Iniciar al iniciar sesión",
                isOn: Binding(
                    get: { loginItem.isEnabled },
                    set: { loginItem.setEnabled($0) }
                )
            )
            .font(.subheadline)
            .onAppear {
                loginItem.refresh()
            }

            if let statusMessage = loginItem.statusMessage {
                Text(statusMessage)
                    .font(.footnote)
                    .foregroundStyle(.secondary)
                    .fixedSize(horizontal: false, vertical: true)
            }
        }
        .frame(width: 360)
        .padding(16)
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

    private var connectionColor: Color {
        switch receiver.connectionState {
        case .waiting:
            .secondary
        case .connecting:
            .orange
        case .connected:
            .blue
        case .receiving:
            .green
        case .error:
            .red
        }
    }
}
