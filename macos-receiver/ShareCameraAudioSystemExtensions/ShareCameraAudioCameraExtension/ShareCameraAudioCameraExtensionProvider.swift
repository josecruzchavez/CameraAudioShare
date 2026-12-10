import CoreImage
import CoreMediaIO
import Foundation
import IOKit.audio
import os.log

private let cameraFrameRate: Int32 = 60
private let cameraResolutions = [
    (width: 1280, height: 720),
    (width: 1920, height: 1080)
]

private final class CameraDeviceSource: NSObject, CMIOExtensionDeviceSource {
    private(set) var device: CMIOExtensionDevice!
    private var streamSource: CameraStreamSource!
    private var streamSink: CameraStreamSink!
    private var streamCount = 0
    private var sinkStarted = false
    private var consumingSinkBuffer = false
    private var sinkClient: CMIOExtensionClient?
    private var latestPixelBuffer: CVPixelBuffer?
    private let frameLock = NSLock()
    private var timer: DispatchSourceTimer?
    private var consumeTimer: DispatchSourceTimer?
    private let timerQueue = DispatchQueue(label: "com.gdw.sharecameraaudio.camera", qos: .userInteractive)
    private let imageContext = CIContext()
    private var videoDescriptions: [CMVideoFormatDescription] = []
    private var bufferPools: [CVPixelBufferPool] = []
    private var activeFormatIndex = 1
    private var preferredOutputFormatIndex: Int?
    private var frameFormatGeneration: UInt64 = 0
    private var videoDescription: CMFormatDescription!
    private var bufferPool: CVPixelBufferPool!
    private let bufferAuxAttributes: NSDictionary = [
        kCVPixelBufferPoolAllocationThresholdKey: 8
    ]

    override init() {
        super.init()
        device = CMIOExtensionDevice(
            localizedName: "GDW Virtual Camera",
            deviceID: UUID(uuidString: "7E0420B0-AB15-4B47-AC24-71FD4A639F05")!,
            legacyDeviceID: nil,
            source: self
        )

        var streamFormats: [CMIOExtensionStreamFormat] = []
        for resolution in cameraResolutions {
            var description: CMVideoFormatDescription?
            let result = CMVideoFormatDescriptionCreate(
                allocator: kCFAllocatorDefault,
                codecType: kCVPixelFormatType_32BGRA,
                width: Int32(resolution.width),
                height: Int32(resolution.height),
                extensions: nil,
                formatDescriptionOut: &description
            )
            guard result == noErr, let description else {
                fatalError("Unable to create camera format: \(result)")
            }
            let pixelBufferAttributes: NSDictionary = [
                kCVPixelBufferWidthKey: resolution.width,
                kCVPixelBufferHeightKey: resolution.height,
                kCVPixelBufferPixelFormatTypeKey: kCVPixelFormatType_32BGRA,
                kCVPixelBufferIOSurfacePropertiesKey: [:] as NSDictionary
            ]
            var pool: CVPixelBufferPool?
            let poolResult = CVPixelBufferPoolCreate(
                kCFAllocatorDefault,
                nil,
                pixelBufferAttributes,
                &pool
            )
            guard poolResult == kCVReturnSuccess, let pool else {
                fatalError("Unable to create camera buffer pool: \(poolResult)")
            }
            videoDescriptions.append(description)
            bufferPools.append(pool)
            streamFormats.append(
                CMIOExtensionStreamFormat(
                    formatDescription: description,
                    maxFrameDuration: CMTime(value: 1, timescale: cameraFrameRate),
                    minFrameDuration: CMTime(value: 1, timescale: cameraFrameRate),
                    validFrameDurations: nil
                )
            )
        }
        videoDescription = videoDescriptions[activeFormatIndex]
        bufferPool = bufferPools[activeFormatIndex]
        streamSource = CameraStreamSource(
            localizedName: "GDW Virtual Camera",
            streamID: UUID(uuidString: "3EA4BE49-9A08-4535-9CD6-8325425A13BA")!,
            streamFormats: streamFormats,
            initialActiveFormatIndex: activeFormatIndex,
            device: device
        )
        streamSink = CameraStreamSink(
            localizedName: "GDW Virtual Camera Input",
            streamID: UUID(uuidString: "B8E4D2A1-5C63-4F90-8A17-6D0E9B4C2F31")!,
            streamFormats: streamFormats,
            device: device
        )
        do {
            try device.addStream(streamSource.stream)
            try device.addStream(streamSink.stream)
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
            result.model = "GDW-CamaraAudioShareReceiver"
        }
        return result
    }

    func setDeviceProperties(_ deviceProperties: CMIOExtensionDeviceProperties) throws {}

    func startStreaming() {
        streamCount += 1
        os_log(
            .default,
            "CoreMediaIO camera stream started; active streams=%{public}d",
            Int32(streamCount)
        )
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
        os_log(
            .default,
            "CoreMediaIO camera stream stopped; active streams=%{public}d",
            Int32(streamCount)
        )
        guard streamCount == 0 else { return }
        timer?.cancel()
        timer = nil
    }

    func startStreamingSink(client: CMIOExtensionClient) {
        sinkClient = client
        sinkStarted = true
        guard consumeTimer == nil else { return }
        let timer = DispatchSource.makeTimerSource(queue: timerQueue)
        timer.schedule(deadline: .now(), repeating: 1.0 / Double(cameraFrameRate * 2))
        timer.setEventHandler { [weak self] in
            self?.consumeSinkBuffer()
        }
        consumeTimer = timer
        timer.resume()
        os_log(.info, "Camera sink input started")
    }

    func stopStreamingSink() {
        sinkStarted = false
        sinkClient = nil
        consumeTimer?.cancel()
        consumeTimer = nil
    }

    func configureOutputFormat(index: Int, selectedBySink: Bool = false) throws {
        guard cameraResolutions.indices.contains(index) else {
            throw CameraExtensionError.invalidFormatIndex
        }
        timerQueue.sync {
            if selectedBySink {
                preferredOutputFormatIndex = index
            }
            let outputIndex = preferredOutputFormatIndex ?? index
            guard activeFormatIndex != outputIndex else { return }
            frameLock.lock()
            activeFormatIndex = outputIndex
            videoDescription = videoDescriptions[outputIndex]
            bufferPool = bufferPools[outputIndex]
            latestPixelBuffer = nil
            frameFormatGeneration &+= 1
            frameLock.unlock()
            streamSource.updateActiveFormatIndex(outputIndex)
        }
    }

    private func consumeSinkBuffer() {
        guard sinkStarted, !consumingSinkBuffer, let sinkClient else { return }
        consumingSinkBuffer = true
        streamSink.stream.consumeSampleBuffer(from: sinkClient) { [weak self] sampleBuffer, sequenceNumber, _, _, error in
            guard let self else { return }
            defer {
                self.timerQueue.async {
                    self.consumingSinkBuffer = false
                }
            }
            if let error {
                os_log(.error, "Camera sink consume failed: %{public}@", error.localizedDescription)
                return
            }
            if let sampleBuffer {
                self.storeLatestFrame(from: sampleBuffer)
            }
            let hostTime = CMClockGetTime(CMClockGetHostTimeClock())
            self.streamSink.stream.notifyScheduledOutputChanged(
                CMIOExtensionScheduledOutput(
                    sequenceNumber: sequenceNumber,
                    hostTimeInNanoseconds: UInt64(hostTime.seconds * Double(NSEC_PER_SEC))
                )
            )
        }
    }

    private func storeLatestFrame(from sampleBuffer: CMSampleBuffer) {
        guard let sourceBuffer = CMSampleBufferGetImageBuffer(sampleBuffer) else { return }
        frameLock.lock()
        guard let destinationPool = bufferPool else {
            frameLock.unlock()
            return
        }
        let outputWidth = cameraResolutions[activeFormatIndex].width
        let outputHeight = cameraResolutions[activeFormatIndex].height
        let generation = frameFormatGeneration
        frameLock.unlock()

        var destination: CVPixelBuffer?
        let status = CVPixelBufferPoolCreatePixelBuffer(
            kCFAllocatorDefault,
            destinationPool,
            &destination
        )
        guard status == kCVReturnSuccess, let destination else {
            os_log(.error, "Could not copy camera sink frame: %d", status)
            return
        }
        if CVPixelBufferGetWidth(sourceBuffer) != outputWidth
            || CVPixelBufferGetHeight(sourceBuffer) != outputHeight
            || CVPixelBufferGetPixelFormatType(sourceBuffer) != kCVPixelFormatType_32BGRA {
            let bounds = CGRect(x: 0, y: 0, width: outputWidth, height: outputHeight)
            let sourceImage = CIImage(cvPixelBuffer: sourceBuffer)
            let scaledImage = sourceImage
                .transformed(by: CGAffineTransform(
                    scaleX: CGFloat(outputWidth) / CGFloat(CVPixelBufferGetWidth(sourceBuffer)),
                    y: CGFloat(outputHeight) / CGFloat(CVPixelBufferGetHeight(sourceBuffer))
                ))
                .cropped(to: bounds)
            imageContext.render(
                scaledImage,
                to: destination,
                bounds: bounds,
                colorSpace: CGColorSpaceCreateDeviceRGB()
            )
        } else {
            guard CVPixelBufferLockBaseAddress(sourceBuffer, .readOnly) == kCVReturnSuccess else {
                return
            }
            guard CVPixelBufferLockBaseAddress(destination, []) == kCVReturnSuccess else {
                CVPixelBufferUnlockBaseAddress(sourceBuffer, .readOnly)
                return
            }
            defer {
                CVPixelBufferUnlockBaseAddress(sourceBuffer, .readOnly)
                CVPixelBufferUnlockBaseAddress(destination, [])
            }
            guard let sourceAddress = CVPixelBufferGetBaseAddress(sourceBuffer),
                  let destinationAddress = CVPixelBufferGetBaseAddress(destination) else {
                return
            }
            let rows = min(CVPixelBufferGetHeight(sourceBuffer), CVPixelBufferGetHeight(destination))
            let sourceStride = CVPixelBufferGetBytesPerRow(sourceBuffer)
            let destinationStride = CVPixelBufferGetBytesPerRow(destination)
            let rowBytes = min(sourceStride, destinationStride)
            for row in 0..<rows {
                memcpy(
                    destinationAddress.advanced(by: row * destinationStride),
                    sourceAddress.advanced(by: row * sourceStride),
                    rowBytes
                )
            }
        }
        frameLock.lock()
        if generation == frameFormatGeneration {
            latestPixelBuffer = destination
        }
        frameLock.unlock()
    }

    private func sendFrame() {
        frameLock.lock()
        let currentFrame = latestPixelBuffer
        frameLock.unlock()

        var pixelBuffer: CVPixelBuffer?
        if let currentFrame {
            pixelBuffer = currentFrame
        } else {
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
            renderPlaceholder(into: pixelBuffer)
        }
        guard let pixelBuffer else { return }
        let timestamp = CMClockGetTime(CMClockGetHostTimeClock())
        var timing = CMSampleTimingInfo()
        timing.duration = CMTime(value: 1, timescale: cameraFrameRate)
        timing.presentationTimeStamp = timestamp
        timing.decodeTimeStamp = .invalid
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

    private func renderPlaceholder(into pixelBuffer: CVPixelBuffer) {
        let resolution = cameraResolutions[activeFormatIndex]
        guard CVPixelBufferLockBaseAddress(pixelBuffer, []) == kCVReturnSuccess else { return }
        defer { CVPixelBufferUnlockBaseAddress(pixelBuffer, []) }
        guard let baseAddress = CVPixelBufferGetBaseAddress(pixelBuffer),
              let context = CGContext(
                data: baseAddress,
                width: resolution.width,
                height: resolution.height,
                bitsPerComponent: 8,
                bytesPerRow: CVPixelBufferGetBytesPerRow(pixelBuffer),
                space: CGColorSpaceCreateDeviceRGB(),
                bitmapInfo: CGBitmapInfo.byteOrder32Little.rawValue
                    | CGImageAlphaInfo.noneSkipFirst.rawValue
              ) else {
            return
        }
        context.setFillColor(CGColor(red: 0.04, green: 0.16, blue: 0.32, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: resolution.width, height: resolution.height))
    }
}

private final class CameraStreamSource: NSObject, CMIOExtensionStreamSource {
    private(set) var stream: CMIOExtensionStream!
    let device: CMIOExtensionDevice
    private let streamFormats: [CMIOExtensionStreamFormat]

    init(
        localizedName: String,
        streamID: UUID,
        streamFormats: [CMIOExtensionStreamFormat],
        initialActiveFormatIndex: Int,
        device: CMIOExtensionDevice
    ) {
        self.device = device
        self.streamFormats = streamFormats
        activeFormatIndex = initialActiveFormatIndex
        super.init()
        stream = CMIOExtensionStream(
            localizedName: localizedName,
            streamID: streamID,
            direction: .source,
            clockType: .hostTime,
            source: self
        )
    }

    var formats: [CMIOExtensionStreamFormat] { streamFormats }
    private(set) var activeFormatIndex: Int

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
        if let index = streamProperties.activeFormatIndex {
            guard formats.indices.contains(index),
                  let source = device.source as? CameraDeviceSource else {
                throw CameraExtensionError.invalidFormatIndex
            }
            try source.configureOutputFormat(index: index)
        }
    }

    func updateActiveFormatIndex(_ index: Int) {
        guard activeFormatIndex != index else { return }
        activeFormatIndex = index
        stream.notifyPropertiesChanged([
            .streamActiveFormatIndex: CMIOExtensionPropertyState<AnyObject>(
                value: NSNumber(value: index)
            )
        ])
    }

    func authorizedToStartStream(for client: CMIOExtensionClient) -> Bool { true }

    func startStream() throws {
        os_log(.default, "CoreMediaIO stream source startStream callback")
        guard let source = device.source as? CameraDeviceSource else {
            os_log(.error, "Camera device source unavailable when starting stream")
            throw CameraExtensionError.invalidDeviceSource
        }
        source.startStreaming()
    }

    func stopStream() throws {
        os_log(.default, "CoreMediaIO stream source stopStream callback")
        guard let source = device.source as? CameraDeviceSource else {
            os_log(.error, "Camera device source unavailable when stopping stream")
            throw CameraExtensionError.invalidDeviceSource
        }
        source.stopStreaming()
    }
}

private final class CameraStreamSink: NSObject, CMIOExtensionStreamSource {
    private(set) var stream: CMIOExtensionStream!
    let device: CMIOExtensionDevice
    private let streamFormats: [CMIOExtensionStreamFormat]
    private var activeFormatIndex = 1
    private var client: CMIOExtensionClient?

    init(
        localizedName: String,
        streamID: UUID,
        streamFormats: [CMIOExtensionStreamFormat],
        device: CMIOExtensionDevice
    ) {
        self.device = device
        self.streamFormats = streamFormats
        super.init()
        stream = CMIOExtensionStream(
            localizedName: localizedName,
            streamID: streamID,
            direction: .sink,
            clockType: .hostTime,
            source: self
        )
    }

    var formats: [CMIOExtensionStreamFormat] { streamFormats }

    var availableProperties: Set<CMIOExtensionProperty> {
        [
            .streamActiveFormatIndex,
            .streamFrameDuration,
            .streamSinkBufferQueueSize,
            .streamSinkBuffersRequiredForStartup
        ]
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
        if properties.contains(.streamSinkBufferQueueSize) {
            result.sinkBufferQueueSize = 2
        }
        if properties.contains(.streamSinkBuffersRequiredForStartup) {
            result.sinkBuffersRequiredForStartup = 1
        }
        return result
    }

    func setStreamProperties(_ streamProperties: CMIOExtensionStreamProperties) throws {
        if let index = streamProperties.activeFormatIndex {
            guard formats.indices.contains(index),
                  let source = device.source as? CameraDeviceSource else {
                throw CameraExtensionError.invalidFormatIndex
            }
            activeFormatIndex = index
            try source.configureOutputFormat(index: index, selectedBySink: true)
        }
    }

    func authorizedToStartStream(for client: CMIOExtensionClient) -> Bool {
        self.client = client
        return true
    }

    func startStream() throws {
        guard let source = device.source as? CameraDeviceSource else {
            throw CameraExtensionError.invalidDeviceSource
        }
        if let client {
            source.startStreamingSink(client: client)
        }
    }

    func stopStream() throws {
        guard let source = device.source as? CameraDeviceSource else {
            throw CameraExtensionError.invalidDeviceSource
        }
        source.stopStreamingSink()
    }
}

private enum CameraExtensionError: Error {
    case invalidDeviceSource
    case invalidFormatIndex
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
