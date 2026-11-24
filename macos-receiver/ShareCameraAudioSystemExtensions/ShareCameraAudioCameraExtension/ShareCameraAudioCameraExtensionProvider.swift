import CoreMediaIO
import Foundation
import ImageIO
import IOKit.audio
import Security
import os.log

private let cameraWidth = 1920
private let cameraHeight = 1080
private let cameraFrameRate: Int32 = 60
private let appGroupSuffix = "group.com.gdw.sharecameraaudio"
private let latestFrameName = "LatestCameraFrame.jpg"

private func sharedLatestFrameURL() -> URL? {
    guard let task = SecTaskCreateFromSelf(nil) else { return nil }
    let value = SecTaskCopyValueForEntitlement(
        task,
        "com.apple.security.application-groups" as CFString,
        nil
    )
    guard let groups = value as? [String],
          let group = groups.first(where: { $0.hasSuffix(appGroupSuffix) }),
          let container = FileManager.default.containerURL(
            forSecurityApplicationGroupIdentifier: group
          ) else {
        return nil
    }
    return container.appendingPathComponent(latestFrameName)
}

private final class CameraDeviceSource: NSObject, CMIOExtensionDeviceSource {
    private(set) var device: CMIOExtensionDevice!
    private var streamSource: CameraStreamSource!
    private var streamCount = 0
    private var timer: DispatchSourceTimer?
    private let timerQueue = DispatchQueue(label: "com.gdw.sharecameraaudio.camera", qos: .userInteractive)
    private let frameURL = sharedLatestFrameURL()
    private var videoDescription: CMFormatDescription!
    private var bufferPool: CVPixelBufferPool!
    private let bufferAuxAttributes: NSDictionary = [
        kCVPixelBufferPoolAllocationThresholdKey: 3
    ]

    override init() {
        super.init()
        device = CMIOExtensionDevice(
            localizedName: "GDW-ShareCameraAudio Camera",
            deviceID: UUID(uuidString: "7E0420B0-AB15-4B47-AC24-71FD4A639F05")!,
            legacyDeviceID: nil,
            source: self
        )

        let result = CMVideoFormatDescriptionCreate(
            allocator: kCFAllocatorDefault,
            codecType: kCVPixelFormatType_32BGRA,
            width: Int32(cameraWidth),
            height: Int32(cameraHeight),
            extensions: nil,
            formatDescriptionOut: &videoDescription
        )
        guard result == noErr else {
            fatalError("Unable to create camera format: \(result)")
        }

        let pixelBufferAttributes: NSDictionary = [
            kCVPixelBufferWidthKey: cameraWidth,
            kCVPixelBufferHeightKey: cameraHeight,
            kCVPixelBufferPixelFormatTypeKey: kCVPixelFormatType_32BGRA,
            kCVPixelBufferIOSurfacePropertiesKey: [:] as NSDictionary
        ]
        let poolResult = CVPixelBufferPoolCreate(
            kCFAllocatorDefault,
            nil,
            pixelBufferAttributes,
            &bufferPool
        )
        guard poolResult == kCVReturnSuccess else {
            fatalError("Unable to create camera buffer pool: \(poolResult)")
        }

        let format = CMIOExtensionStreamFormat(
            formatDescription: videoDescription,
            maxFrameDuration: CMTime(value: 1, timescale: cameraFrameRate),
            minFrameDuration: CMTime(value: 1, timescale: cameraFrameRate),
            validFrameDurations: nil
        )
        streamSource = CameraStreamSource(
            localizedName: "GDW-ShareCameraAudio Camera",
            streamID: UUID(uuidString: "3EA4BE49-9A08-4535-9CD6-8325425A13BA")!,
            streamFormat: format,
            device: device
        )
        do {
            try device.addStream(streamSource.stream)
        } catch {
            fatalError("Unable to add camera stream: \(error.localizedDescription)")
        }
    }

    var availableProperties: Set<CMIOExtensionProperty> {
        [.deviceTransportType, .deviceModel]
    }

    func deviceProperties(
        forProperties properties: Set<CMIOExtensionProperty>
    ) throws -> CMIOExtensionDeviceProperties {
        let result = CMIOExtensionDeviceProperties(dictionary: [:])
        if properties.contains(.deviceTransportType) {
            result.transportType = kIOAudioDeviceTransportTypeVirtual
        }
        if properties.contains(.deviceModel) {
            result.model = "GDW-ShareCameraAudio"
        }
        return result
    }

    func setDeviceProperties(_ deviceProperties: CMIOExtensionDeviceProperties) throws {}

    func startStreaming() {
        streamCount += 1
        guard streamCount == 1 else { return }

        let timer = DispatchSource.makeTimerSource(queue: timerQueue)
        timer.schedule(deadline: .now(), repeating: 1.0 / Double(cameraFrameRate))
        timer.setEventHandler { [weak self] in
            self?.sendFrame()
        }
        self.timer = timer
        timer.resume()
    }

    func stopStreaming() {
        guard streamCount > 0 else { return }
        streamCount -= 1
        guard streamCount == 0 else { return }
        timer?.cancel()
        timer = nil
    }

    private func sendFrame() {
        var pixelBuffer: CVPixelBuffer?
        let result = CVPixelBufferPoolCreatePixelBufferWithAuxAttributes(
            kCFAllocatorDefault,
            bufferPool,
            bufferAuxAttributes,
            &pixelBuffer
        )
        guard result == kCVReturnSuccess, let pixelBuffer else {
            os_log(.error, "Could not allocate camera frame: %d", result)
            return
        }

        renderLatestFrame(into: pixelBuffer)
        let timestamp = CMClockGetTime(CMClockGetHostTimeClock())
        var timing = CMSampleTimingInfo()
        timing.presentationTimeStamp = timestamp
        var sampleBuffer: CMSampleBuffer?
        let sampleResult = CMSampleBufferCreateForImageBuffer(
            allocator: kCFAllocatorDefault,
            imageBuffer: pixelBuffer,
            dataReady: true,
            makeDataReadyCallback: nil,
            refcon: nil,
            formatDescription: videoDescription,
            sampleTiming: &timing,
            sampleBufferOut: &sampleBuffer
        )
        guard sampleResult == noErr, let sampleBuffer else {
            os_log(.error, "Could not create camera sample buffer: %d", sampleResult)
            return
        }
        streamSource.stream.send(
            sampleBuffer,
            discontinuity: [],
            hostTimeInNanoseconds: UInt64(timestamp.seconds * Double(NSEC_PER_SEC))
        )
    }

    private func renderLatestFrame(into pixelBuffer: CVPixelBuffer) {
        guard CVPixelBufferLockBaseAddress(pixelBuffer, []) == kCVReturnSuccess else { return }
        defer { CVPixelBufferUnlockBaseAddress(pixelBuffer, []) }
        guard let baseAddress = CVPixelBufferGetBaseAddress(pixelBuffer),
              let context = CGContext(
                data: baseAddress,
                width: cameraWidth,
                height: cameraHeight,
                bitsPerComponent: 8,
                bytesPerRow: CVPixelBufferGetBytesPerRow(pixelBuffer),
                space: CGColorSpaceCreateDeviceRGB(),
                bitmapInfo: CGBitmapInfo.byteOrder32Little.rawValue
                    | CGImageAlphaInfo.premultipliedFirst.rawValue
              ) else {
            return
        }

        let bounds = CGRect(x: 0, y: 0, width: cameraWidth, height: cameraHeight)
        context.setFillColor(CGColor(gray: 0.05, alpha: 1))
        context.fill(bounds)
        guard let frameURL,
              let attributes = try? FileManager.default.attributesOfItem(atPath: frameURL.path),
              let modifiedAt = attributes[.modificationDate] as? Date,
              Date().timeIntervalSince(modifiedAt) <= 2,
              let data = try? Data(contentsOf: frameURL),
              let imageSource = CGImageSourceCreateWithData(data as CFData, nil),
              let image = CGImageSourceCreateImageAtIndex(imageSource, 0, nil) else {
            return
        }
        context.draw(image, in: bounds)
    }
}

private final class CameraStreamSource: NSObject, CMIOExtensionStreamSource {
    private(set) var stream: CMIOExtensionStream!
    let device: CMIOExtensionDevice
    private let streamFormat: CMIOExtensionStreamFormat

    init(
        localizedName: String,
        streamID: UUID,
        streamFormat: CMIOExtensionStreamFormat,
        device: CMIOExtensionDevice
    ) {
        self.device = device
        self.streamFormat = streamFormat
        super.init()
        stream = CMIOExtensionStream(
            localizedName: localizedName,
            streamID: streamID,
            direction: .source,
            clockType: .hostTime,
            source: self
        )
    }

    var formats: [CMIOExtensionStreamFormat] { [streamFormat] }
    var activeFormatIndex = 0

    var availableProperties: Set<CMIOExtensionProperty> {
        [.streamActiveFormatIndex, .streamFrameDuration]
    }

    func streamProperties(
        forProperties properties: Set<CMIOExtensionProperty>
    ) throws -> CMIOExtensionStreamProperties {
        let result = CMIOExtensionStreamProperties(dictionary: [:])
        if properties.contains(.streamActiveFormatIndex) {
            result.activeFormatIndex = activeFormatIndex
        }
        if properties.contains(.streamFrameDuration) {
            result.frameDuration = CMTime(value: 1, timescale: cameraFrameRate)
        }
        return result
    }

    func setStreamProperties(_ streamProperties: CMIOExtensionStreamProperties) throws {
        if let index = streamProperties.activeFormatIndex, index == 0 {
            activeFormatIndex = index
        }
    }

    func authorizedToStartStream(for client: CMIOExtensionClient) -> Bool { true }

    func startStream() throws {
        guard let source = device.source as? CameraDeviceSource else {
            throw CameraExtensionError.invalidDeviceSource
        }
        source.startStreaming()
    }

    func stopStream() throws {
        guard let source = device.source as? CameraDeviceSource else {
            throw CameraExtensionError.invalidDeviceSource
        }
        source.stopStreaming()
    }
}

private enum CameraExtensionError: Error {
    case invalidDeviceSource
}

final class CameraExtensionProviderSource: NSObject, CMIOExtensionProviderSource {
    private(set) var provider: CMIOExtensionProvider!
    private let deviceSource: CameraDeviceSource

    init(clientQueue: DispatchQueue?) {
        deviceSource = CameraDeviceSource()
        super.init()
        provider = CMIOExtensionProvider(source: self, clientQueue: clientQueue)
        do {
            try provider.addDevice(deviceSource.device)
        } catch {
            fatalError("Unable to publish camera device: \(error.localizedDescription)")
        }
    }

    func connect(to client: CMIOExtensionClient) throws {}
    func disconnect(from client: CMIOExtensionClient) {}
    var availableProperties: Set<CMIOExtensionProperty> { [.providerManufacturer] }

    func providerProperties(
        forProperties properties: Set<CMIOExtensionProperty>
    ) throws -> CMIOExtensionProviderProperties {
        let result = CMIOExtensionProviderProperties(dictionary: [:])
        if properties.contains(.providerManufacturer) {
            result.manufacturer = "GDW"
        }
        return result
    }

    func setProviderProperties(_ providerProperties: CMIOExtensionProviderProperties) throws {}
}
