import AppKit
import Combine
import CryptoKit
import Foundation
import ImageIO
import Network

struct PeerApproval: Identifiable {
    let id: String
    let displayName: String
    let fingerprint: String
}

enum ReceiverConnectionState {
    case waiting
    case connecting
    case connected
    case receiving
    case error

    var title: String {
        switch self {
        case .waiting:
            "Sin conexión"
        case .connecting:
            "Conectando..."
        case .connected:
            "Conectado · esperando señal"
        case .receiving:
            "Recibiendo señal"
        case .error:
            "Error de conexión"
        }
    }
}

final class ReceiverModel: ObservableObject, @unchecked Sendable {
    private static let cameraUsageAppGroup = "J7VGT92T67.com.gdw.sharecameraaudio"
    private static let cameraUsageDefaultsKey = "virtualCamera.streamActive"
    private static let cameraUsageNotification = Notification.Name(
        "com.gdw.sharecameraaudio.camera-stream-usage-changed"
    )

    @Published private(set) var status = "Iniciando receptor..."
    @Published private(set) var connectionState = ReceiverConnectionState.waiting
    @Published private(set) var cameraShareStatus = "Cámara virtual sin activar."
    @Published private(set) var cameraUsageStatus = "Esperando el estado de la cámara virtual."
    @Published private(set) var microphoneShareStatus = "Micrófono virtual en espera."
    @Published private(set) var pendingApproval: PeerApproval?
    @Published private(set) var previewImage: NSImage?
    @Published private(set) var receivedVideoFrames = 0
    @Published private(set) var receivedVideoWidth = 0
    @Published private(set) var receivedVideoHeight = 0
    @Published private(set) var receivedVideoFramesPerSecond = 0.0
    @Published private(set) var receivedAudioPackets = 0
    @Published private(set) var receivedAudioLevel = 0.0

    var virtualCameraOutputDescription: String {
        cameraSinkPublisher.outputFormatDescription
    }

    func setWindowsPreviewEnabled(_ isEnabled: Bool) {
        queue.async { [weak self] in
            guard let self else { return }
            self.latestWindowsPreviewState = isEnabled
            self.sendWindowsPreviewStateIfNeeded()
        }
    }

    private let maximumMediaFrameLength = 8 * 1024 * 1024
    private let mediaHeaderLength = 17
    private let mediaTagLength = 16
    private let videoFrameRateWindow: TimeInterval = 1

    private let queue = DispatchQueue(label: "com.gdw.sharecameraaudio.receiver")
    private let cameraSinkPublisher = CameraSinkPublisher()
    private let cameraUsageDefaults = UserDefaults(
        suiteName: ReceiverModel.cameraUsageAppGroup
    )
    private var microphonePublisher: VirtualMicrophonePublisher?
    private let deviceName = Host.current().localizedName ?? "Mac"
    private var identityStore: ReceiverIdentityStore?
    private var listener: NWListener?
    private var activeConnection: NWConnection?
    private var pendingApprovalCompletion: ((Bool) -> Void)?
    private var hasAuthenticatedConnection = false
    private var sessionKey: SymmetricKey?
    private var lastMediaSequence: UInt64 = 0
    private var lastMediaFrameAt: Date?
    private var hasMediaSignal = false
    private var currentCameraShareStatus: String?
    private var hasReceivedVideoFrame = false
    private var hasReceivedAudioFrame = false
    private var recentVideoFrameTimestamps: [TimeInterval] = []
    private var cameraUsageObserver: NSObjectProtocol?
    private var lastSentCameraUsageState: Bool?
    private var cameraControlSequence: UInt64 = 0
    private var latestCameraUsageState: Bool?
    private var lastCameraUsageNotificationState: Bool?
    private var currentCameraUsageStatus: String?
    private var latestWindowsPreviewState =
        UserDefaults.standard.object(forKey: "showCameraPreview") as? Bool ?? true
    private var lastSentWindowsPreviewState: Bool?

    init() {
        cameraUsageObserver = DistributedNotificationCenter.default().addObserver(
            forName: Self.cameraUsageNotification,
            object: nil,
            queue: nil
        ) { [weak self] notification in
            guard let self else { return }
            guard let isActive = notification.userInfo?["active"] as? Bool else {
                self.queue.async {
                    self.publishCameraUsageStatus("La extensión notificó un estado de cámara inválido.")
                }
                return
            }
            self.queue.async {
                self.latestCameraUsageState = isActive
                self.lastCameraUsageNotificationState = isActive
                self.sendCameraUsageStateIfNeeded(stateOverride: isActive)
            }
        }
        queue.asyncAfter(deadline: .now() + 1) { [weak self] in
            self?.pollCameraUsage()
        }
        do {
            microphonePublisher = try VirtualMicrophonePublisher()
        } catch {
            microphoneShareStatus = error.localizedDescription
        }
        do {
            identityStore = try ReceiverIdentityStore()
            startListener()
        } catch {
            publish(
                "No se pudo preparar la identidad segura del receptor: \(error.localizedDescription)",
                state: .error
            )
        }
    }

    deinit {
        if let cameraUsageObserver {
            DistributedNotificationCenter.default().removeObserver(cameraUsageObserver)
        }
    }

    func approvePendingDevice() {
        resolvePendingApproval(approved: true)
    }

    func rejectPendingDevice() {
        resolvePendingApproval(approved: false)
    }

    func setCameraImageReflection(horizontal: Bool, vertical: Bool) {
        cameraSinkPublisher.setImageReflection(horizontal: horizontal, vertical: vertical)
    }

    private func startListener() {
        do {
            guard let port = NWEndpoint.Port(rawValue: 48760) else {
                throw ReceiverError.invalidPort
            }

            let listener = try NWListener(using: .tcp, on: port)
            listener.service = NWListener.Service(
                name: deviceName,
                type: "_gdwsharecam._tcp",
                domain: "local"
            )
            self.listener = listener
            listener.stateUpdateHandler = { [weak self] state in
                switch state {
                case .ready:
                    self?.publish(
                        "Receptor visible en la red local; buscando el emisor automáticamente.",
                        state: .waiting
                    )
                case .failed(let error):
                    self?.publish(
                        "No se pudo iniciar el receptor: \(error.localizedDescription)",
                        state: .error
                    )
                case .cancelled:
                    self?.publish("El receptor está detenido.", state: .waiting)
                default:
                    break
                }
            }
            listener.newConnectionHandler = { [weak self] connection in
                guard let self else {
                    connection.cancel()
                    return
                }
                self.queue.async {
                    self.accept(connection)
                }
            }
            listener.start(queue: queue)
        } catch {
            publish("No se pudo iniciar el receptor: \(error.localizedDescription)", state: .error)
        }
    }

    private func accept(_ connection: NWConnection) {
        guard activeConnection == nil, identityStore != nil else {
            connection.cancel()
            return
        }

        activeConnection = connection
        hasAuthenticatedConnection = false
        lastMediaSequence = 0
        lastMediaFrameAt = nil
        hasMediaSignal = false
        hasReceivedVideoFrame = false
        hasReceivedAudioFrame = false
        recentVideoFrameTimestamps.removeAll(keepingCapacity: true)
        DispatchQueue.main.async {
            self.previewImage = nil
            self.receivedVideoFrames = 0
            self.receivedVideoWidth = 0
            self.receivedVideoHeight = 0
            self.receivedVideoFramesPerSecond = 0
            self.receivedAudioPackets = 0
        }
        publish("Emisor detectado. Verificando su identidad...", state: .connecting)

        connection.stateUpdateHandler = { [weak self, weak connection] state in
            guard let self, let connection else {
                return
            }
            switch state {
            case .failed(let error):
                self.close(
                    connection,
                    status: "La conexión falló: \(error.localizedDescription)",
                    state: .error
                )
            case .cancelled:
                self.close(
                    connection,
                    status: "La conexión con Windows se cerró.",
                    state: .waiting
                )
            default:
                break
            }
        }
        connection.start(queue: queue)

        queue.asyncAfter(deadline: .now() + 60) { [weak self, weak connection] in
            guard let self, let connection,
                  self.activeConnection === connection,
                  !self.hasAuthenticatedConnection else {
                return
            }
            self.close(connection, status: "Se agotó el tiempo para aprobar el emisor.")
        }

        guard let identityStore else {
            close(connection, status: "No se pudo cargar la identidad del receptor.")
            return
        }

        let ephemeralKey = P256.KeyAgreement.PrivateKey()
        let serverNonce = Self.randomBytes(count: 32)
        let serverPublicKey = Self.x963Representation(ephemeralKey.publicKey.rawRepresentation)
        let serverIdentity = Self.x963Representation(identityStore.signingKey.publicKey.rawRepresentation)
        let signedServerHello = Self.serverHelloData(
            nonce: serverNonce,
            ephemeralPublicKey: serverPublicKey,
            identityPublicKey: serverIdentity
        )
        do {
            let signature = try identityStore.signingKey.signature(for: signedServerHello)
            let hello = ServerHelloMessage(
                type: "hello",
                version: 2,
                nonce: serverNonce.base64EncodedString(),
                publicKey: serverPublicKey.base64EncodedString(),
                identityPublicKey: serverIdentity.base64EncodedString(),
                signature: signature.derRepresentation.base64EncodedString()
            )
            send(hello, on: connection) { [weak self] error in
                guard let self else {
                    return
                }
                guard error == nil else {
                    self.close(connection, status: "No se pudo iniciar el emparejamiento.")
                    return
                }
                self.receiveLine(on: connection) { [weak self] line in
                    guard let self, let line else {
                        self?.close(connection, status: "Se recibió un mensaje de emparejamiento inválido.")
                        return
                    }
                    self.verifyClient(
                        line,
                        connection: connection,
                        ephemeralKey: ephemeralKey,
                        serverNonce: serverNonce,
                        serverPublicKey: serverPublicKey,
                        serverIdentity: serverIdentity
                    )
                }
            }
        } catch {
            close(connection, status: "No se pudo firmar el saludo del receptor: \(error.localizedDescription)")
        }
    }

    private func verifyClient(
        _ line: Data,
        connection: NWConnection,
        ephemeralKey: P256.KeyAgreement.PrivateKey,
        serverNonce: Data,
        serverPublicKey: Data,
        serverIdentity: Data
    ) {
        do {
            let hello = try JSONDecoder().decode(ClientHelloMessage.self, from: line)
            guard hello.type == "hello", hello.version == 2,
                  !hello.deviceName.isEmpty, hello.deviceName.count <= 128,
                  let clientNonce = Data(base64Encoded: hello.nonce), clientNonce.count == 32,
                  let clientPublicKey = Data(base64Encoded: hello.publicKey), clientPublicKey.count == 65,
                  let clientIdentity = Data(base64Encoded: hello.identityPublicKey),
                  clientIdentity.count == 65,
                  clientPublicKey[0] == 0x04,
                  clientIdentity[0] == 0x04,
                  let clientSignatureData = Data(base64Encoded: hello.signature) else {
                throw ReceiverError.invalidHandshake
            }

            let clientSigningKey = try P256.Signing.PublicKey(rawRepresentation: Data(clientIdentity.dropFirst()))
            let clientSignature = try P256.Signing.ECDSASignature(derRepresentation: clientSignatureData)
            let transcript = Self.transcript(
                serverNonce: serverNonce,
                clientNonce: clientNonce,
                serverPublicKey: serverPublicKey,
                clientPublicKey: clientPublicKey,
                serverIdentity: serverIdentity,
                clientIdentity: clientIdentity,
                deviceName: hello.deviceName
            )
            guard clientSigningKey.isValidSignature(
                clientSignature,
                for: Self.labeledTranscript("client-hello", transcript)
            ) else {
                throw ReceiverError.authenticationFailed
            }

            let clientAgreementKey = try P256.KeyAgreement.PublicKey(rawRepresentation: Data(clientPublicKey.dropFirst()))
            let sharedSecret = try ephemeralKey.sharedSecretFromKeyAgreement(with: clientAgreementKey)
            let sessionKey = sharedSecret.hkdfDerivedSymmetricKey(
                using: SHA256.self,
                salt: serverNonce + clientNonce,
                sharedInfo: transcript,
                outputByteCount: 32
            )

            let finish = { [weak self] in
                guard let self else {
                    return
                }
                self.finishHandshake(
                    connection: connection,
                    transcript: transcript,
                    sessionKey: sessionKey,
                    clientSigningKey: clientSigningKey
                )
            }

            guard let identityStore else {
                throw ReceiverError.identityUnavailable
            }
            if identityStore.isTrusted(publicKey: clientIdentity) {
                finish()
            } else {
                let fingerprint = ReceiverIdentityStore.fingerprint(of: clientIdentity)
                requestApproval(
                    displayName: hello.deviceName,
                    fingerprint: fingerprint
                ) { [weak self] approved in
                    guard let self else {
                        return
                    }
                    guard approved else {
                        self.close(connection, status: "El emisor no fue aprobado.")
                        return
                    }
                    do {
                        try identityStore.trust(publicKey: clientIdentity, displayName: hello.deviceName)
                        finish()
                    } catch {
                        self.close(
                            connection,
                            status: "No se pudo guardar el emisor aprobado: \(error.localizedDescription)"
                        )
                    }
                }
            }
        } catch {
            close(connection, status: "No se pudo validar la identidad del emisor: \(error.localizedDescription)")
        }
    }

    private func finishHandshake(
        connection: NWConnection,
        transcript: Data,
        sessionKey: SymmetricKey,
        clientSigningKey: P256.Signing.PublicKey
    ) {
        guard let identityStore else {
            close(connection, status: "No se pudo cargar la identidad del receptor.")
            return
        }

        do {
            let serverSignature = try identityStore.signingKey.signature(
                for: Self.labeledTranscript("server-finished", transcript)
            )
            send(
                FinishMessage(type: "serverFinished", signature: serverSignature.derRepresentation.base64EncodedString()),
                on: connection
            ) { [weak self] error in
                guard let self else {
                    return
                }
                guard error == nil else {
                    self.close(connection, status: "No se pudo confirmar la identidad del receptor.")
                    return
                }
                self.receiveLine(on: connection) { [weak self] line in
                    guard let self, let line else {
                        self?.close(connection, status: "El emisor no completó la autenticación.")
                        return
                    }
                    do {
                        let finish = try JSONDecoder().decode(FinishMessage.self, from: line)
                        guard finish.type == "clientFinished",
                              let signatureData = Data(base64Encoded: finish.signature) else {
                            throw ReceiverError.invalidHandshake
                        }
                        let signature = try P256.Signing.ECDSASignature(derRepresentation: signatureData)
                        guard clientSigningKey.isValidSignature(
                            signature,
                            for: Self.labeledTranscript("client-finished", transcript)
                        ) else {
                            throw ReceiverError.authenticationFailed
                        }
                        self.sessionKey = sessionKey
                        self.hasAuthenticatedConnection = true
                        self.sendCameraUsageStateIfNeeded(force: true)
                        self.sendWindowsPreviewStateIfNeeded(force: true)
                        self.publish(
                            "Conexión segura. Esperando la transmisión de audio y video.",
                            state: .connected
                        )
                        self.monitorMediaSignal(on: connection)
                        self.receiveMedia(on: connection)
                    } catch {
                        self.close(
                            connection,
                            status: "No se pudo autenticar el emisor: \(error.localizedDescription)"
                        )
                    }
                }
            }
        } catch {
            close(connection, status: "No se pudo firmar la conexión: \(error.localizedDescription)")
        }
    }

    private func requestApproval(
        displayName: String,
        fingerprint: String,
        completion: @escaping (Bool) -> Void
    ) {
        pendingApprovalCompletion = completion
        let approval = PeerApproval(
            id: fingerprint,
            displayName: displayName,
            fingerprint: fingerprint
        )
        DispatchQueue.main.async {
            self.pendingApproval = approval
        }
        publish("Confirma el nuevo emisor en esta Mac.")
    }

    private func resolvePendingApproval(approved: Bool) {
        queue.async {
            let completion = self.pendingApprovalCompletion
            self.pendingApprovalCompletion = nil
            DispatchQueue.main.async {
                self.pendingApproval = nil
            }
            completion?(approved)
        }
    }

    private func receiveLine(
        on connection: NWConnection,
        accumulated: Data = Data(),
        completion: @escaping @Sendable (Data?) -> Void
    ) {
        connection.receive(minimumIncompleteLength: 1, maximumLength: 4096) {
            [weak self] data, _, isComplete, error in
            var buffer = accumulated
            if let data {
                buffer.append(data)
            }
            if let newline = buffer.firstIndex(of: 0x0A) {
                guard newline == buffer.index(before: buffer.endIndex) else {
                    completion(nil)
                    return
                }
                completion(Data(buffer[..<newline]))
                return
            }

            guard let self, error == nil, !isComplete, buffer.count <= 4096 else {
                completion(nil)
                return
            }
            self.receiveLine(on: connection, accumulated: buffer, completion: completion)
        }
    }

    private func receiveMedia(on connection: NWConnection, accumulated: Data = Data()) {
        connection.receive(minimumIncompleteLength: 1, maximumLength: 64 * 1024) {
            [weak self, weak connection] data, _, isComplete, error in
            guard let self, let connection, self.activeConnection === connection else {
                return
            }

            var buffer = accumulated
            if let data {
                buffer.append(data)
            }
            guard buffer.count <= self.maximumMediaFrameLength + 64 * 1024 + 4 else {
                self.close(connection, status: "La trama de medios excede el tamaño permitido.")
                return
            }

            do {
                while buffer.count >= 4 {
                    let frameLength = buffer.prefix(4).reduce(0) { ($0 << 8) | Int($1) }
                    guard frameLength >= self.mediaHeaderLength + self.mediaTagLength,
                          frameLength <= self.maximumMediaFrameLength else {
                        throw ReceiverError.invalidMediaFrame
                    }
                    guard buffer.count >= frameLength + 4 else {
                        break
                    }

                    let frameStart = buffer.index(buffer.startIndex, offsetBy: 4)
                    let frameEnd = buffer.index(frameStart, offsetBy: frameLength)
                    let frame = Data(buffer[frameStart..<frameEnd])
                    let consumedEnd = buffer.index(buffer.startIndex, offsetBy: frameLength + 4)
                    buffer.removeSubrange(buffer.startIndex..<consumedEnd)
                    try self.processMediaFrame(frame)
                }
            } catch {
                self.close(connection, status: "No se pudo validar la transmisión: \(error.localizedDescription)")
                return
            }

            if let error {
                self.close(connection, status: "Se interrumpió la transmisión: \(error.localizedDescription)")
            } else if isComplete {
                self.close(connection, status: "El emisor cerró la transmisión.")
            } else {
                self.receiveMedia(on: connection, accumulated: buffer)
            }
        }
    }

    private func processMediaFrame(_ frame: Data) throws {
        guard let sessionKey, frame.count >= mediaHeaderLength + mediaTagLength else {
            throw ReceiverError.invalidMediaFrame
        }

        let header = Data(frame.prefix(mediaHeaderLength))
        let sequence = header.dropFirst().prefix(8).reduce(UInt64(0)) {
            ($0 << 8) | UInt64($1)
        }
        guard lastMediaSequence < UInt64.max, sequence == lastMediaSequence + 1 else {
            throw ReceiverError.invalidMediaFrame
        }

        var nonceData = Data([0x57, 0x49, 0x4E, 0x31])
        nonceData.append(contentsOf: header.dropFirst().prefix(8))
        let ciphertextStart = frame.index(frame.startIndex, offsetBy: mediaHeaderLength)
        let tagStart = frame.index(frame.endIndex, offsetBy: -mediaTagLength)
        let ciphertext = Data(frame[ciphertextStart..<tagStart])
        let tag = Data(frame.suffix(mediaTagLength))
        let sealedBox = try AES.GCM.SealedBox(
            nonce: AES.GCM.Nonce(data: nonceData),
            ciphertext: ciphertext,
            tag: tag
        )
        let payload = try AES.GCM.open(sealedBox, using: sessionKey, authenticating: header)
        lastMediaSequence = sequence
        lastMediaFrameAt = Date()
        if !hasMediaSignal {
            hasMediaSignal = true
            publish("Recibiendo señal de audio y video.", state: .receiving)
        }

        switch frame[frame.startIndex] {
        case 1:
            guard let imageSource = CGImageSourceCreateWithData(payload as CFData, nil),
                  let cgImage = CGImageSourceCreateImageAtIndex(imageSource, 0, nil) else {
                throw ReceiverError.invalidVideoFrame
            }
            let width = cgImage.width
            let height = cgImage.height
            let image = NSImage(
                cgImage: cgImage,
                size: NSSize(width: CGFloat(width), height: CGFloat(height))
            )
            let now = ProcessInfo.processInfo.systemUptime
            recentVideoFrameTimestamps.append(now)
            let framesPerSecond = updateVideoFramesPerSecond(at: now)
            do {
                try cameraSinkPublisher.submit(cgImage)
                publishCameraShareStatus("Video enviado a la cámara virtual.")
            } catch {
                publishCameraShareStatus("No se pudo enviar el video a la cámara virtual: \(error.localizedDescription)")
            }
            if !hasReceivedVideoFrame {
                hasReceivedVideoFrame = true
                publish(hasReceivedAudioFrame
                    ? "Transmisión activa: video y audio cifrados recibidos."
                    : "Video cifrado recibido; esperando los primeros bloques de audio.")
            }
            DispatchQueue.main.async {
                self.previewImage = image
                self.receivedVideoFrames += 1
                self.receivedVideoWidth = width
                self.receivedVideoHeight = height
                self.receivedVideoFramesPerSecond = framesPerSecond
            }
        case 2:
            guard !payload.isEmpty, payload.count <= 96_000, payload.count.isMultiple(of: 2) else {
                throw ReceiverError.invalidAudioFrame
            }
            if let microphonePublisher {
                do {
                    try microphonePublisher.submit(payload)
                    publishMicrophoneShareStatus("Audio enviado a GDW Virtual Microphone.")
                } catch {
                    publishMicrophoneShareStatus("No se pudo enviar audio al micrófono virtual: \(error.localizedDescription)")
                }
            }
            if !hasReceivedAudioFrame {
                hasReceivedAudioFrame = true
                publish(hasReceivedVideoFrame
                    ? "Transmisión activa: video y audio cifrados recibidos."
                    : "Audio cifrado recibido; esperando la primera imagen.")
            }
            DispatchQueue.main.async {
                self.receivedAudioPackets += 1
                self.receivedAudioLevel = Self.audioRMSLevel(from: payload)
            }
        default:
            throw ReceiverError.invalidMediaFrame
        }
    }

    private func send<T: Encodable>(
        _ value: T,
        on connection: NWConnection,
        completion: @escaping @Sendable (NWError?) -> Void
    ) {
        do {
            var data = try JSONEncoder().encode(value)
            data.append(0x0A)
            connection.send(content: data, completion: .contentProcessed(completion))
        } catch {
            completion(.posix(.EINVAL))
        }
    }

    private func pollCameraUsage() {
        if let cameraUsageDefaults {
            _ = cameraUsageDefaults.synchronize()
            let persistedState = cameraUsageDefaults.bool(forKey: Self.cameraUsageDefaultsKey)
            if lastCameraUsageNotificationState == nil ||
                persistedState == lastCameraUsageNotificationState {
                latestCameraUsageState = persistedState
            }
        }
        sendCameraUsageStateIfNeeded()
        queue.asyncAfter(deadline: .now() + 1) { [weak self] in
            self?.pollCameraUsage()
        }
    }

    private func sendCameraUsageStateIfNeeded(
        force: Bool = false,
        stateOverride: Bool? = nil
    ) {
        let isActive: Bool
        if let stateOverride {
            latestCameraUsageState = stateOverride
            isActive = stateOverride
        } else if let latestCameraUsageState {
            isActive = latestCameraUsageState
        } else if let cameraUsageDefaults {
            isActive = cameraUsageDefaults.bool(forKey: Self.cameraUsageDefaultsKey)
            latestCameraUsageState = isActive
        } else {
            publishCameraUsageStatus("No se puede leer el estado de la cámara virtual.")
            return
        }
        let usageDescription = isActive ? "Stream virtual activo" : "Sin consumidores de cámara"
        guard let connection = activeConnection else {
            publishCameraUsageStatus("\(usageDescription); Windows desconectado.")
            return
        }
        guard hasAuthenticatedConnection else {
            publishCameraUsageStatus("\(usageDescription); autenticando conexión con Windows.")
            return
        }
        guard force || lastSentCameraUsageState != isActive else {
            publishCameraUsageStatus("\(usageDescription); estado ya enviado por TCP.")
            return
        }
        guard let sessionKey, cameraControlSequence < UInt64.max else {
            publishCameraUsageStatus("No se pudo preparar el estado de cámara para Windows.")
            close(connection, status: "No se pudo preparar el estado de la cámara virtual.")
            return
        }

        cameraControlSequence += 1
        let sequence = cameraControlSequence
        var header = Data([3])
        Self.appendBigEndian(sequence, to: &header)
        Self.appendBigEndian(UInt64(0), to: &header)
        var nonce = Data("MAC1".utf8)
        Self.appendBigEndian(sequence, to: &nonce)

        do {
            let sealedBox = try AES.GCM.seal(
                Data([isActive ? 1 : 0]),
                using: sessionKey,
                nonce: AES.GCM.Nonce(data: nonce),
                authenticating: header
            )
            var body = header
            body.append(sealedBox.ciphertext)
            body.append(sealedBox.tag)
            var packet = Data()
            Self.appendBigEndian(UInt32(body.count), to: &packet)
            packet.append(body)
            lastSentCameraUsageState = isActive
            publishCameraUsageStatus("\(usageDescription); enviando control a Windows.")
            connection.send(content: packet, completion: .contentProcessed { [weak self, weak connection] error in
                guard let self, let connection else { return }
                self.queue.async {
                    guard self.activeConnection === connection else { return }
                    if let error {
                        self.close(
                            connection,
                            status: "No se pudo informar a Windows del uso de la cámara: \(error.localizedDescription)"
                        )
                        return
                    }
                    self.publishCameraUsageStatus(
                        "\(usageDescription); control enviado a Windows por TCP."
                    )
                }
            })
        } catch {
            publishCameraUsageStatus("No se pudo cifrar el estado de cámara para Windows.")
            close(connection, status: "No se pudo cifrar el estado de la cámara: \(error.localizedDescription)")
        }
    }

    private static func appendBigEndian<Value: FixedWidthInteger>(
        _ value: Value,
        to data: inout Data
    ) {
        var bigEndianValue = value.bigEndian
        withUnsafeBytes(of: &bigEndianValue) {
            data.append(contentsOf: $0)
        }
    }

    private func sendWindowsPreviewStateIfNeeded(force: Bool = false) {
        let isEnabled = latestWindowsPreviewState
        let previewDescription = isEnabled
            ? "Vista previa de Windows encendida"
            : "Vista previa de Windows apagada"
        guard let connection = activeConnection else {
            publishCameraUsageStatus("\(previewDescription); Windows desconectado.")
            return
        }
        guard hasAuthenticatedConnection else {
            publishCameraUsageStatus("\(previewDescription); autenticando conexión con Windows.")
            return
        }
        guard force || lastSentWindowsPreviewState != isEnabled else {
            return
        }
        guard let sessionKey, cameraControlSequence < UInt64.max else {
            publishCameraUsageStatus("No se pudo preparar el control de vista previa para Windows.")
            close(connection, status: "No se pudo preparar el control de vista previa.")
            return
        }

        cameraControlSequence += 1
        let sequence = cameraControlSequence
        var header = Data([4])
        Self.appendBigEndian(sequence, to: &header)
        Self.appendBigEndian(UInt64(0), to: &header)
        var nonce = Data("MAC1".utf8)
        Self.appendBigEndian(sequence, to: &nonce)

        do {
            let sealedBox = try AES.GCM.seal(
                Data([isEnabled ? 1 : 0]),
                using: sessionKey,
                nonce: AES.GCM.Nonce(data: nonce),
                authenticating: header
            )
            var body = header
            body.append(sealedBox.ciphertext)
            body.append(sealedBox.tag)
            var packet = Data()
            Self.appendBigEndian(UInt32(body.count), to: &packet)
            packet.append(body)
            lastSentWindowsPreviewState = isEnabled
            connection.send(content: packet, completion: .contentProcessed { [weak self, weak connection] error in
                guard let self, let connection else { return }
                self.queue.async {
                    guard self.activeConnection === connection else { return }
                    if let error {
                        self.close(
                            connection,
                            status: "No se pudo cambiar la vista previa de Windows: \(error.localizedDescription)"
                        )
                        return
                    }
                    self.publishCameraUsageStatus("\(previewDescription); control enviado a Windows.")
                }
            })
        } catch {
            publishCameraUsageStatus("No se pudo cifrar el control de vista previa para Windows.")
            close(connection, status: "No se pudo cifrar el control de vista previa: \(error.localizedDescription)")
        }
    }

    private func close(
        _ connection: NWConnection,
        status: String,
        state: ReceiverConnectionState = .error
    ) {
        guard activeConnection === connection else {
            return
        }
        activeConnection = nil
        hasAuthenticatedConnection = false
        sessionKey = nil
        lastMediaSequence = 0
        cameraControlSequence = 0
        lastSentCameraUsageState = nil
        lastSentWindowsPreviewState = nil
        lastMediaFrameAt = nil
        hasMediaSignal = false
        hasReceivedVideoFrame = false
        hasReceivedAudioFrame = false
        recentVideoFrameTimestamps.removeAll(keepingCapacity: true)
        pendingApprovalCompletion?(false)
        pendingApprovalCompletion = nil
        connection.stateUpdateHandler = nil
        connection.cancel()
        DispatchQueue.main.async {
            self.pendingApproval = nil
            self.previewImage = nil
            self.receivedVideoFrames = 0
            self.receivedVideoWidth = 0
            self.receivedVideoHeight = 0
            self.receivedVideoFramesPerSecond = 0
            self.receivedAudioPackets = 0
            self.receivedAudioLevel = 0
        }
        cameraSinkPublisher.stop()
        publishCameraShareStatus("Sin señal para la cámara virtual.")
        publish(status, state: state)
    }

    private func publishCameraShareStatus(_ value: String) {
        guard currentCameraShareStatus != value else { return }
        currentCameraShareStatus = value
        DispatchQueue.main.async {
            self.cameraShareStatus = value
        }
    }

    private func publishMicrophoneShareStatus(_ value: String) {
        DispatchQueue.main.async {
            self.microphoneShareStatus = value
        }
    }

    private func publishCameraUsageStatus(_ value: String) {
        guard currentCameraUsageStatus != value else { return }
        currentCameraUsageStatus = value
        DispatchQueue.main.async {
            self.cameraUsageStatus = value
        }
    }

    private static func audioRMSLevel(from pcm: Data) -> Double {
        let bytes = pcm.withUnsafeBytes { $0.bindMemory(to: UInt8.self) }
        let sampleCount = bytes.count / 2
        guard sampleCount > 0 else { return 0 }

        var sumOfSquares = 0.0
        for index in 0..<sampleCount {
            let raw = UInt16(bytes[index * 2]) | (UInt16(bytes[index * 2 + 1]) << 8)
            let sample = Double(Int16(bitPattern: raw)) / 32768
            sumOfSquares += sample * sample
        }
        return min(sqrt(sumOfSquares / Double(sampleCount)), 1)
    }

    private func monitorMediaSignal(on connection: NWConnection) {
        queue.asyncAfter(deadline: .now() + 1) { [weak self, weak connection] in
            guard let self, let connection,
                  self.activeConnection === connection,
                  self.hasAuthenticatedConnection else {
                return
            }

            let framesPerSecond = self.updateVideoFramesPerSecond(
                at: ProcessInfo.processInfo.systemUptime
            )
            DispatchQueue.main.async {
                self.receivedVideoFramesPerSecond = framesPerSecond
            }

            let hasRecentSignal = self.lastMediaFrameAt.map {
                Date().timeIntervalSince($0) <= 2
            } ?? false
            if hasRecentSignal != self.hasMediaSignal {
                self.hasMediaSignal = hasRecentSignal
                self.publish(
                    hasRecentSignal
                        ? "Recibiendo señal de audio y video."
                        : "Conectado, esperando señal de audio y video.",
                    state: hasRecentSignal ? .receiving : .connected
                )
            }
            self.monitorMediaSignal(on: connection)
        }
    }

    private func updateVideoFramesPerSecond(at now: TimeInterval) -> Double {
        recentVideoFrameTimestamps.removeAll {
            now - $0 > videoFrameRateWindow
        }
        guard recentVideoFrameTimestamps.count > 1,
              let firstFrameAt = recentVideoFrameTimestamps.first,
              let lastFrameAt = recentVideoFrameTimestamps.last,
              lastFrameAt > firstFrameAt else {
            return 0
        }
        return Double(recentVideoFrameTimestamps.count - 1) / (lastFrameAt - firstFrameAt)
    }

    private func publish(_ value: String, state: ReceiverConnectionState? = nil) {
        DispatchQueue.main.async {
            self.status = value
            if let state {
                self.connectionState = state
            }
        }
    }

    private static func randomBytes(count: Int) -> Data {
        Data((0..<count).map { _ in UInt8.random(in: .min ... .max) })
    }

    private static func x963Representation(_ rawRepresentation: Data) -> Data {
        var representation = Data([0x04])
        representation.append(rawRepresentation)
        return representation
    }

    private static func serverHelloData(
        nonce: Data,
        ephemeralPublicKey: Data,
        identityPublicKey: Data
    ) -> Data {
        var data = Data("GDW-ShareCameraAudio server hello v2\n".utf8)
        data.append(nonce)
        data.append(ephemeralPublicKey)
        data.append(identityPublicKey)
        return data
    }

    private static func transcript(
        serverNonce: Data,
        clientNonce: Data,
        serverPublicKey: Data,
        clientPublicKey: Data,
        serverIdentity: Data,
        clientIdentity: Data,
        deviceName: String
    ) -> Data {
        var data = Data("GDW-ShareCameraAudio handshake v2\n".utf8)
        data.append(serverNonce)
        data.append(clientNonce)
        data.append(serverPublicKey)
        data.append(clientPublicKey)
        data.append(serverIdentity)
        data.append(clientIdentity)
        data.append(contentsOf: deviceName.utf8)
        return data
    }

    private static func labeledTranscript(_ label: String, _ transcript: Data) -> Data {
        var data = transcript
        data.append(contentsOf: label.utf8)
        return data
    }

    private static func localIPv4Addresses() -> [String] {
        var firstInterface: UnsafeMutablePointer<ifaddrs>?
        guard getifaddrs(&firstInterface) == 0, let firstInterface else {
            return []
        }
        defer { freeifaddrs(firstInterface) }

        return sequence(first: firstInterface, next: { $0.pointee.ifa_next })
            .compactMap { interface in
                guard let address = interface.pointee.ifa_addr,
                      address.pointee.sa_family == UInt8(AF_INET),
                      interface.pointee.ifa_flags & UInt32(IFF_LOOPBACK) == 0 else {
                    return nil
                }

                var ipv4 = address.withMemoryRebound(to: sockaddr_in.self, capacity: 1) {
                    $0.pointee.sin_addr
                }
                var buffer = [CChar](repeating: 0, count: Int(INET_ADDRSTRLEN))
                guard inet_ntop(AF_INET, &ipv4, &buffer, socklen_t(buffer.count)) != nil else {
                    return nil
                }
                let bytes = buffer.prefix { $0 != 0 }.map { UInt8(bitPattern: $0) }
                return String(decoding: bytes, as: UTF8.self)
            }
            .sorted()
    }

    private enum ReceiverError: LocalizedError {
        case invalidPort
        case invalidHandshake
        case authenticationFailed
        case identityUnavailable
        case invalidMediaFrame
        case invalidVideoFrame
        case invalidAudioFrame

        var errorDescription: String? {
            switch self {
            case .invalidPort:
                "Puerto de escucha inválido."
            case .invalidHandshake:
                "El formato de emparejamiento no es válido."
            case .authenticationFailed:
                "La identidad recibida no pudo autenticarse."
            case .identityUnavailable:
                "No se pudo cargar la identidad del receptor."
            case .invalidMediaFrame:
                "La trama de audio/video no es válida."
            case .invalidVideoFrame:
                "La imagen recibida no es válida."
            case .invalidAudioFrame:
                "El bloque de audio recibido no es válido."
            }
        }
    }
}

private struct ServerHelloMessage: Codable {
    let type: String
    let version: Int
    let nonce: String
    let publicKey: String
    let identityPublicKey: String
    let signature: String
}

private struct ClientHelloMessage: Codable {
    let type: String
    let version: Int
    let nonce: String
    let publicKey: String
    let identityPublicKey: String
    let deviceName: String
    let signature: String
}

private struct FinishMessage: Codable {
    let type: String
    let signature: String
}
