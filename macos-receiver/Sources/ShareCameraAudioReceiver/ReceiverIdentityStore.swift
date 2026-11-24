import CryptoKit
import Foundation

struct TrustedPeer: Codable {
    let displayName: String
    let publicKey: String
}

final class ReceiverIdentityStore {
    let signingKey: P256.Signing.PrivateKey
    private(set) var trustedPeers: [String: TrustedPeer]

    private let directory: URL
    private let peersURL: URL

    init() throws {
        directory = try FileManager.default.url(
            for: .applicationSupportDirectory,
            in: .userDomainMask,
            appropriateFor: nil,
            create: true
        )
        .appendingPathComponent("GDW/ShareCameraAudio", isDirectory: true)
        peersURL = directory.appendingPathComponent("trusted-peers.json")
        let identityURL = directory.appendingPathComponent("device-identity.key")

        try FileManager.default.createDirectory(
            at: directory,
            withIntermediateDirectories: true,
            attributes: [.posixPermissions: 0o700]
        )

        if FileManager.default.fileExists(atPath: identityURL.path) {
            signingKey = try P256.Signing.PrivateKey(
                rawRepresentation: Data(contentsOf: identityURL)
            )
        } else {
            let key = P256.Signing.PrivateKey()
            try key.rawRepresentation.write(to: identityURL, options: .atomic)
            try FileManager.default.setAttributes(
                [.posixPermissions: 0o600],
                ofItemAtPath: identityURL.path
            )
            signingKey = key
        }

        if FileManager.default.fileExists(atPath: peersURL.path) {
            trustedPeers = try JSONDecoder().decode(
                [String: TrustedPeer].self,
                from: Data(contentsOf: peersURL)
            )
        } else {
            trustedPeers = [:]
        }
    }

    func isTrusted(publicKey: Data) -> Bool {
        trustedPeers[publicKey.base64EncodedString()] != nil
    }

    func trust(publicKey: Data, displayName: String) throws {
        let encodedKey = publicKey.base64EncodedString()
        trustedPeers[encodedKey] = TrustedPeer(displayName: displayName, publicKey: encodedKey)
        let data = try JSONEncoder().encode(trustedPeers)
        try data.write(to: peersURL, options: .atomic)
        try FileManager.default.setAttributes(
            [.posixPermissions: 0o600],
            ofItemAtPath: peersURL.path
        )
    }

    static func fingerprint(of publicKey: Data) -> String {
        SHA256.hash(data: publicKey)
            .prefix(8)
            .map { String(format: "%02X", $0) }
            .joined(separator: ":")
    }
}
