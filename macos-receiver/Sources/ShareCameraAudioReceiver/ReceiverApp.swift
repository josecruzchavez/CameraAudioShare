import AppKit
import SystemExtensions
import SwiftUI

@main
struct ShareCameraAudioReceiverApp: App {
    @StateObject private var receiver = ReceiverModel()
    @StateObject private var cameraExtension = CameraExtensionManager()
    @StateObject private var releaseChecker = ReleaseChecker.shared

    init() {
        ReleaseChecker.shared.start()
    }

    var body: some Scene {
        MenuBarExtra("GDW-CameraAudioShare", image: "GDWMenuBarIcon") {
            ReceiverView(
                receiver: receiver,
                cameraExtension: cameraExtension,
                releaseChecker: releaseChecker
            )
        }
        .menuBarExtraStyle(.window)
    }
}

@MainActor
private final class CameraExtensionManager: NSObject, ObservableObject, @preconcurrency OSSystemExtensionRequestDelegate {
    @Published private(set) var status = "Cámara virtual pendiente de activar."
    @Published private(set) var isRequesting = false
    private var hasAttemptedActivation = false

    func activate() {
        guard !isRequesting, !hasAttemptedActivation else { return }
        hasAttemptedActivation = true
        let applicationDirectory = Bundle.main.bundleURL
            .deletingLastPathComponent()
            .resolvingSymlinksInPath()
        let requiredDirectory = URL(fileURLWithPath: "/Applications", isDirectory: true)
            .resolvingSymlinksInPath()
        guard applicationDirectory == requiredDirectory else {
            status = "Abre GDW-CameraAudioShare desde /Applications para activar la cámara virtual."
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

private struct ReceiverView: View {
    @ObservedObject var receiver: ReceiverModel
    @ObservedObject var cameraExtension: CameraExtensionManager
    @ObservedObject var releaseChecker: ReleaseChecker
    @AppStorage("showCameraPreview") private var isPreviewVisible = true
    @AppStorage("cameraMirrorHorizontally") private var mirrorHorizontally = false
    @AppStorage("cameraMirrorVertically") private var mirrorVertically = false
    @State private var isAboutPresented = false

    var body: some View {
        VStack(alignment: .leading, spacing: 6) {
            HStack(spacing: 12) {
                Text("GDW-CameraAudioShare")
                    .font(.headline)
                Spacer()
                Menu {
                    Section("Administración de cámara") {
                        Button("GDW Virtual Camera") {}
                            .disabled(true)
                        Button(cameraExtension.status) {}
                            .disabled(true)
                        Button(receiver.cameraShareStatus) {}
                            .disabled(true)
                        Button(receiver.microphoneShareStatus) {}
                            .disabled(true)
                    }
                    Divider()
                    Button {
                        cameraExtension.activate()
                    } label: {
                        Label(
                            cameraExtension.isRequesting ? "Activando…" : "Activar cámara",
                            systemImage: "video.badge.checkmark"
                        )
                        .font(.caption.weight(.medium))
                        .padding(.horizontal, 10)
                        .padding(.vertical, 5)
                    }
                    .buttonStyle(.borderedProminent)
                    .controlSize(.small)
                    .disabled(cameraExtension.isRequesting)
                } label: {
                    Image(systemName: "gearshape")
                }
                .buttonStyle(.plain)
                .help("Administración de cámara")
                .accessibilityLabel("Administración de cámara")

                Button {
                    isAboutPresented = true
                } label: {
                    Image(systemName: "info.circle")
                }
                .buttonStyle(.plain)
                .help("Acerca de GDW-CameraAudioShare")
                .accessibilityLabel("Acerca de")

                Link(destination: URL(string: "https://www.paypal.com/paypalme/gestiondigitalweb")!) {
                    Image(systemName: "heart")
                }
                .buttonStyle(.plain)
                .help("Donaciones")
                .accessibilityLabel("Donar")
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

            Button {
                isPreviewVisible.toggle()
                receiver.setWindowsPreviewEnabled(isPreviewVisible)
            } label: {
                ZStack {
                    if isPreviewVisible, let image = receiver.previewImage {
                        Image(nsImage: image)
                            .resizable()
                            .aspectRatio(contentMode: .fit)
                            .scaleEffect(x: mirrorHorizontally ? -1 : 1, y: mirrorVertically ? -1 : 1)
                    } else {
                        VStack(spacing: 8) {
                            Image(systemName: isPreviewVisible ? "video" : "video.slash")
                                .font(.system(size: 30))
                            Text(
                                isPreviewVisible
                                    ? "Esperando señal de Windows"
                                    : "Cámara apagada. Activa la vista previa para enviar video a la cámara virtual de Mac."
                            )
                                .font(.caption)
                                .multilineTextAlignment(.center)
                                .padding(.horizontal, 8)
                        }
                        .foregroundStyle(.secondary)
                    }
                }
                .frame(maxWidth: .infinity)
                .frame(height: 157.5)
                .background(Color.black.opacity(0.12))
                .clipShape(RoundedRectangle(cornerRadius: 8))
                .contentShape(Rectangle())
            }
            .buttonStyle(.plain)
            .help("Enciende o apaga la vista previa de la cámara en Windows")

            Text("Mantén activa la vista previa para transmitir video a la cámara virtual.")
                .font(.caption2)
                .foregroundStyle(.secondary)
                .fixedSize(horizontal: false, vertical: true)

            HStack {
                Text(
                    receiver.receivedVideoWidth > 0
                        ? "Windows: \(receiver.receivedVideoWidth) × \(receiver.receivedVideoHeight) px"
                        : "Windows: —"
                )
                Spacer()
                Text("\(receiver.receivedVideoFramesPerSecond, specifier: "%.1f") FPS reales")
            }
            .font(.caption)
            .foregroundStyle(.secondary)
            .help("FPS de cuadros recibidos y decodificados en Mac durante la ventana móvil de 1 segundo.")

            HStack(spacing: 8) {
                Label("\(receiver.receivedVideoFrames)", systemImage: "video")
                Spacer()
                Label("\(receiver.receivedAudioPackets)", systemImage: "waveform")
            }
            .font(.caption2)
            .foregroundStyle(.secondary)

            HStack(spacing: 8) {
                Text("Nivel de audio")
                    .font(.caption)
                    .foregroundStyle(.secondary)
                ProgressView(value: sqrt(receiver.receivedAudioLevel))
                    .tint(receiver.receivedAudioLevel > 0.02 ? .green : .secondary)
                    .controlSize(.regular)
                    .frame(height: 10)
            }

            Menu {
                VStack(alignment: .leading, spacing: 4) {
                    Toggle("Reflejar horizontalmente", isOn: $mirrorHorizontally)
                    Toggle("Reflejar verticalmente", isOn: $mirrorVertically)
                }
            } label: {
                menuLabel("Configuración de cámara")
            }

            VStack(spacing: 5) {
                Button {
                    NSApplication.shared.terminate(nil)
                } label: {
                    Label("Cerrar la aplicación", systemImage: "power")
                        .font(.caption.weight(.medium))
                        .frame(maxWidth: .infinity)
                }
                .buttonStyle(.bordered)
                .controlSize(.small)
                .frame(maxWidth: .infinity)

                Text("Al cerrar, se detendrán la cámara y el micrófono virtuales.")
                    .font(.caption2)
                    .foregroundStyle(.secondary)
                    .multilineTextAlignment(.center)
            }
            .frame(maxWidth: .infinity)

        }
        .frame(width: 300)
        .padding(10)
        .transaction { transaction in
            transaction.animation = nil
        }
        .sheet(isPresented: $isAboutPresented) {
            AboutView(releaseChecker: releaseChecker)
        }
        .onAppear {
            applyCameraImageReflection()
            cameraExtension.activate()
        }
        .onChange(of: mirrorHorizontally) { _ in
            applyCameraImageReflection()
        }
        .onChange(of: mirrorVertically) { _ in
            applyCameraImageReflection()
        }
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

    private func applyCameraImageReflection() {
        receiver.setCameraImageReflection(
            horizontal: mirrorHorizontally,
            vertical: mirrorVertically
        )
    }

    private func menuLabel(_ title: String) -> some View {
        HStack {
            Text(title)
            Spacer()
        }
        .font(.caption)
        .frame(maxWidth: .infinity, minHeight: 24, alignment: .leading)
        .contentShape(Rectangle())
    }
}
