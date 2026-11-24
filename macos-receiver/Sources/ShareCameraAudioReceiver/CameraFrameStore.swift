import Foundation
import os.log

final class CameraFrameStore {
    private let frameURL = CameraFrameStore.resolveFrameURL()

    func write(_ frame: Data) throws {
        guard let frameURL else {
            throw CameraFrameStoreError.appGroupUnavailable
        }
        do {
            try FileManager.default.createDirectory(
                at: frameURL.deletingLastPathComponent(),
                withIntermediateDirectories: true
            )
            try frame.write(to: frameURL, options: .atomic)
        } catch {
            let nsError = error as NSError
            os_log(
                .error,
                "Camera frame write failed at %{public}@: %{public}@ (%{public}@ %ld)",
                frameURL.path,
                error.localizedDescription,
                nsError.domain,
                nsError.code
            )
            throw error
        }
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
        let group = "J7VGT92T67.com.gdw.sharecameraaudio"
        guard let container = FileManager.default.containerURL(
            forSecurityApplicationGroupIdentifier: group
        ) else {
            os_log(.error, "Camera frame store could not resolve App Group %{public}@", group)
            return nil
        }
        os_log(.info, "Camera frame store uses App Group %{public}@", group)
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
