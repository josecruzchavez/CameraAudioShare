// swift-tools-version: 6.0
import PackageDescription

let package = Package(
    name: "ShareCameraAudioReceiver",
    platforms: [.macOS(.v13)],
    products: [
        .executable(name: "ShareCameraAudioReceiver", targets: ["ShareCameraAudioReceiver"])
    ],
    targets: [
        .executableTarget(name: "ShareCameraAudioReceiver"),
        .testTarget(
            name: "ShareCameraAudioReceiverTests",
            dependencies: ["ShareCameraAudioReceiver"]
        )
    ]
)
