import Darwin
import Foundation

final class VirtualMicrophonePublisher {
    private let socketDescriptor: Int32
    private var destination: sockaddr_in
    private var pendingPCM = Data()
    private let datagramSize = 1_920

    init() throws {
        socketDescriptor = socket(AF_INET, SOCK_DGRAM, IPPROTO_UDP)
        guard socketDescriptor >= 0 else {
            throw PublisherError.socketCreation(errno)
        }

        var address = sockaddr_in()
        address.sin_len = UInt8(MemoryLayout<sockaddr_in>.size)
        address.sin_family = sa_family_t(AF_INET)
        address.sin_port = in_port_t(48761).bigEndian
        address.sin_addr = in_addr(s_addr: in_addr_t(0x7F000001).bigEndian)
        destination = address
    }

    deinit {
        Darwin.close(socketDescriptor)
    }

    func submit(_ pcm: Data) throws {
        guard !pcm.isEmpty, pcm.count <= 96_000, pcm.count.isMultiple(of: 2) else {
            throw PublisherError.invalidPacketSize(pcm.count)
        }
        pendingPCM.append(pcm)
        while pendingPCM.count >= datagramSize {
            try sendDatagram(Data(pendingPCM.prefix(datagramSize)))
            pendingPCM.removeFirst(datagramSize)
        }
    }

    private func sendDatagram(_ pcm: Data) throws {
        let sent = pcm.withUnsafeBytes { bytes in
            withUnsafePointer(to: &destination) { address in
                address.withMemoryRebound(to: sockaddr.self, capacity: 1) {
                    sendto(
                        socketDescriptor,
                        bytes.baseAddress,
                        pcm.count,
                        0,
                        $0,
                        socklen_t(MemoryLayout<sockaddr_in>.size)
                    )
                }
            }
        }
        guard sent == pcm.count else {
            throw PublisherError.sendFailed(errno)
        }
    }

    private enum PublisherError: LocalizedError {
        case socketCreation(Int32)
        case invalidPacketSize(Int)
        case sendFailed(Int32)

        var errorDescription: String? {
            switch self {
            case .socketCreation(let code):
                "No se pudo crear el canal de audio virtual (\(code))."
            case .invalidPacketSize(let size):
                "El bloque PCM tiene un tamaño inesperado (\(size) bytes)."
            case .sendFailed(let code):
                "No se pudo enviar audio al micrófono virtual (\(code))."
            }
        }
    }
}
