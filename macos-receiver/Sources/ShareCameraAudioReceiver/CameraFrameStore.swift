import Foundation
import Security

final class CameraFrameStore {
    private let frameURL = CameraFrameStore.resolveFrameURL()

    func write(_ frame: Data) throws {
        guard let frameURL else {
            throw CameraFrameStoreError.appGroupUnavailable
        }
        try FileManager.default.createDirectory(
            at: frameURL.deletingLastPathComponent(),
            withIntermediateDirectories: true
        )
        try frame.write(to: frameURL, options: .atomic)
    }

    func clear() throws {
        guard let frameURL else {
            throw CameraFrameStoreError.appGroupUnavailable
        }
        if FileManager.default.fileExists(atPath: frameURL.path) {
            try FileManager.default.removeItem(at: frameURL)
        }
    }

    private static func resolveFrameURL() -> URL? {
        guard let task = SecTaskCreateFromSelf(nil),
              let value = SecTaskCopyValueForEntitlement(
                task,
                "com.apple.security.application-groups" as CFString,
                nil
              ) as? [String],
              let group = value.first(where: { $0.hasSuffix("group.com.gdw.sharecameraaudio") }),
              let container = FileManager.default.containerURL(
                forSecurityApplicationGroupIdentifier: group
              ) else {
            return nil
        }
        return container.appendingPathComponent("LatestCameraFrame.jpg")
    }
}

private enum CameraFrameStoreError: LocalizedError {
    case appGroupUnavailable

    var errorDescription: String? {
        switch self {
        case .appGroupUnavailable:
            "El App Group de la cámara no está disponible en la firma de esta app."
        }
    }
}
