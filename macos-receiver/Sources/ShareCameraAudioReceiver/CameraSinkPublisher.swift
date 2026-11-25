import AVFoundation
import CoreImage
import CoreMedia
import CoreMediaIO
import CoreMediaIO.CMIOSampleBuffer
import CoreVideo
import Foundation
import os.log

private struct CameraResolution: Equatable {
    let width: Int
    let height: Int

    static let hd720 = CameraResolution(width: 1280, height: 720)
    static let fullHD = CameraResolution(width: 1920, height: 1080)

    static func matching(sourceWidth: Int, sourceHeight: Int) -> CameraResolution {
        sourceWidth <= hd720.width && sourceHeight <= hd720.height ? .hd720 : .fullHD
    }
}

final class CameraSinkPublisher {
    private let deviceUID = "7E0420B0-AB15-4B47-AC24-71FD4A639F05"
    private let frameRate: Int32 = 60
    private let workQueue = DispatchQueue(label: "com.gdw.sharecameraaudio.camera-sink")
    private let imageContext = CIContext()
    private var mirrorHorizontally = false
    private var mirrorVertically = false
    private var resolution = CameraResolution.fullHD
    private var deviceID: CMIODeviceID = 0
    private var streamID: CMIOStreamID = 0
    private var bufferQueue: CMSimpleQueue?
    private var started = false
    private var sequence: Int64 = 0
    private var formatDescription: CMVideoFormatDescription?
    private var pixelBufferPool: CVPixelBufferPool?

    func setImageReflection(horizontal: Bool, vertical: Bool) {
        workQueue.sync {
            mirrorHorizontally = horizontal
            mirrorVertically = vertical
        }
    }

    func submit(_ image: CGImage) throws {
        try ensureCameraAccess()
        try workQueue.sync {
            let target = CameraResolution.matching(
                sourceWidth: image.width,
                sourceHeight: image.height
            )
            try ensureStarted(for: target)
            try enqueue(image, at: target)
        }
    }

    func submit(_ imageBuffer: CVPixelBuffer) throws {
        try ensureCameraAccess()
        try workQueue.sync {
            let sourceWidth = CVPixelBufferGetWidth(imageBuffer)
            let sourceHeight = CVPixelBufferGetHeight(imageBuffer)
            let target = CameraResolution.matching(
                sourceWidth: sourceWidth,
                sourceHeight: sourceHeight
            )
            try ensureStarted(for: target)
            if sourceWidth == target.width,
               sourceHeight == target.height,
               CVPixelBufferGetPixelFormatType(imageBuffer) == kCVPixelFormatType_32BGRA,
               !mirrorHorizontally,
               !mirrorVertically {
                try enqueue(imageBuffer, at: target)
            } else {
                let sourceImage = CIImage(cvPixelBuffer: imageBuffer)
                guard let image = imageContext.createCGImage(
                    sourceImage,
                    from: CGRect(x: 0, y: 0, width: sourceWidth, height: sourceHeight)
                ) else {
                    throw CameraSinkError.imageBufferConversionFailed
                }
                try enqueue(image, at: target)
            }
        }
    }

    func submitCameraOffPlaceholder() throws {
        try ensureCameraAccess()
        try workQueue.sync {
            let target = resolution
            try ensureStarted(for: target)
            try enqueue(
                Self.makeCameraOffImage(width: target.width, height: target.height),
                at: target
            )
        }
    }

    func stop() {
        workQueue.sync {
            guard started else { return }
            CMIODeviceStopStream(deviceID, streamID)
            started = false
            bufferQueue = nil
            deviceID = 0
            streamID = 0
        }
    }

    private func ensureStarted(for target: CameraResolution) throws {
        if started, bufferQueue != nil, resolution == target {
            return
        }
        if started {
            CMIODeviceStopStream(deviceID, streamID)
            started = false
            bufferQueue = nil
        }
        let device = try findDevice()
        let stream = try findSinkStream(on: device)
        let cameraStream = try findCameraStream(on: device)
        try setStreamFormat(stream, for: target)
        try setStreamFormat(cameraStream, for: target)
        try prepareBuffers(for: target)
        var queue: Unmanaged<CMSimpleQueue>?
        let queueStatus = CMIOStreamCopyBufferQueue(
            stream,
            { _, _, _ in },
            nil,
            &queue
        )
        guard queueStatus == noErr, let queue else {
            throw CameraSinkError.bufferQueueUnavailable(queueStatus)
        }
        let bufferQueue = queue.takeRetainedValue()
        let startStatus = CMIODeviceStartStream(device, stream)
        guard startStatus == noErr else {
            throw CameraSinkError.streamStartFailed(startStatus)
        }
        resolution = target
        deviceID = device
        streamID = stream
        self.bufferQueue = bufferQueue
        started = true
        os_log(.info, "Camera sink stream started for device %{public}@", deviceUID)
    }

    private func prepareBuffers(for resolution: CameraResolution) throws {
        var description: CMVideoFormatDescription?
        let formatStatus = CMVideoFormatDescriptionCreate(
            allocator: kCFAllocatorDefault,
            codecType: kCVPixelFormatType_32BGRA,
            width: Int32(resolution.width),
            height: Int32(resolution.height),
            extensions: nil,
            formatDescriptionOut: &description
        )
        guard formatStatus == noErr, let description else {
            throw CameraSinkError.bufferCreationFailed(formatStatus)
        }
        let attributes: NSDictionary = [
            kCVPixelBufferWidthKey: resolution.width,
            kCVPixelBufferHeightKey: resolution.height,
            kCVPixelBufferPixelFormatTypeKey: kCVPixelFormatType_32BGRA,
            kCVPixelBufferIOSurfacePropertiesKey: [:] as NSDictionary
        ]
        var pool: CVPixelBufferPool?
        let poolStatus = CVPixelBufferPoolCreate(kCFAllocatorDefault, nil, attributes, &pool)
        guard poolStatus == kCVReturnSuccess, let pool else {
            throw CameraSinkError.bufferCreationFailed(poolStatus)
        }
        formatDescription = description
        pixelBufferPool = pool
    }

    private func setStreamFormat(_ stream: CMIOStreamID, for resolution: CameraResolution) throws {
        var description: CMVideoFormatDescription?
        let status = CMVideoFormatDescriptionCreate(
            allocator: kCFAllocatorDefault,
            codecType: kCVPixelFormatType_32BGRA,
            width: Int32(resolution.width),
            height: Int32(resolution.height),
            extensions: nil,
            formatDescriptionOut: &description
        )
        guard status == noErr, let description else {
            throw CameraSinkError.bufferCreationFailed(status)
        }
        var formatDescription: CMFormatDescription = description
        var address = propertyAddress(
            CMIOObjectPropertySelector(kCMIOStreamPropertyFormatDescription)
        )
        let setStatus = withUnsafePointer(to: &formatDescription) {
            CMIOObjectSetPropertyData(
                stream,
                &address,
                0,
                nil,
                UInt32(MemoryLayout<CMFormatDescription>.size),
                $0
            )
        }
        guard setStatus == noErr else {
            throw CameraSinkError.formatChangeFailed(setStatus)
        }
    }

    private static func makeCameraOffImage(width: Int, height: Int) throws -> CGImage {
        guard let context = CGContext(
            data: nil,
            width: width,
            height: height,
            bitsPerComponent: 8,
            bytesPerRow: width * 4,
            space: CGColorSpaceCreateDeviceRGB(),
            bitmapInfo: CGImageAlphaInfo.premultipliedLast.rawValue
        ) else {
            throw CameraSinkError.cameraOffImageCreationFailed
        }

        context.setFillColor(CGColor(red: 0.08, green: 0.10, blue: 0.14, alpha: 1))
        context.fill(CGRect(x: 0, y: 0, width: width, height: height))

        let body = CGRect(
            x: CGFloat(width) * 0.36,
            y: CGFloat(height) * 0.35,
            width: CGFloat(width) * 0.22,
            height: CGFloat(height) * 0.30
        )
        context.setStrokeColor(CGColor(red: 0.88, green: 0.90, blue: 0.94, alpha: 1))
        context.setLineWidth(30)
        context.setLineCap(.round)
        context.setLineJoin(.round)
        context.addPath(CGPath(
            roundedRect: body,
            cornerWidth: 42,
            cornerHeight: 42,
            transform: nil
        ))
        context.strokePath()

        let lens = CGMutablePath()
        lens.move(to: CGPoint(x: body.maxX + 14, y: CGFloat(height) * 0.58))
        lens.addLine(to: CGPoint(x: CGFloat(width) * 0.68, y: CGFloat(height) * 0.68))
        lens.addLine(to: CGPoint(x: CGFloat(width) * 0.68, y: CGFloat(height) * 0.32))
        lens.addLine(to: CGPoint(x: body.maxX + 14, y: CGFloat(height) * 0.42))
        context.addPath(lens)
        context.strokePath()

        context.setStrokeColor(CGColor(red: 0.94, green: 0.27, blue: 0.27, alpha: 1))
        context.setLineWidth(38)
        context.move(to: CGPoint(x: CGFloat(width) * 0.34, y: CGFloat(height) * 0.28))
        context.addLine(to: CGPoint(x: CGFloat(width) * 0.68, y: CGFloat(height) * 0.72))
        context.strokePath()

        guard let image = context.makeImage() else {
            throw CameraSinkError.cameraOffImageCreationFailed
        }
        return image
    }

    private func enqueue(_ image: CGImage, at resolution: CameraResolution) throws {
        guard let pixelBufferPool else {
            throw CameraSinkError.notStarted
        }
        var pixelBuffer: CVPixelBuffer?
        let bufferStatus = CVPixelBufferPoolCreatePixelBuffer(
            kCFAllocatorDefault,
            pixelBufferPool,
            &pixelBuffer
        )
        guard bufferStatus == kCVReturnSuccess, let pixelBuffer else {
            throw CameraSinkError.bufferCreationFailed(bufferStatus)
        }
        try draw(image, into: pixelBuffer, at: resolution)
        try enqueue(pixelBuffer)
    }

    private func enqueue(_ imageBuffer: CVPixelBuffer, at resolution: CameraResolution) throws {
        guard let pixelBufferPool else {
            throw CameraSinkError.notStarted
        }
        var pixelBuffer: CVPixelBuffer?
        let bufferStatus = CVPixelBufferPoolCreatePixelBuffer(
            kCFAllocatorDefault,
            pixelBufferPool,
            &pixelBuffer
        )
        guard bufferStatus == kCVReturnSuccess, let pixelBuffer else {
            throw CameraSinkError.bufferCreationFailed(bufferStatus)
        }
        imageContext.render(
            CIImage(cvPixelBuffer: imageBuffer),
            to: pixelBuffer,
            bounds: CGRect(x: 0, y: 0, width: resolution.width, height: resolution.height),
            colorSpace: CGColorSpaceCreateDeviceRGB()
        )
        try enqueue(pixelBuffer)
    }

    private func enqueue(_ pixelBuffer: CVPixelBuffer) throws {
        guard let bufferQueue, let formatDescription else {
            throw CameraSinkError.notStarted
        }
        sequence += 1
        let timestamp = CMClockGetTime(CMClockGetHostTimeClock())
        var timing = CMSampleTimingInfo(
            duration: CMTime(value: 1, timescale: frameRate),
            presentationTimeStamp: timestamp,
            decodeTimeStamp: .invalid
        )
        var sampleBuffer: CMSampleBuffer?
        let sampleStatus = CMSampleBufferCreateForImageBuffer(
            allocator: kCFAllocatorDefault,
            imageBuffer: pixelBuffer,
            dataReady: true,
            makeDataReadyCallback: nil,
            refcon: nil,
            formatDescription: formatDescription,
            sampleTiming: &timing,
            sampleBufferOut: &sampleBuffer
        )
        guard sampleStatus == noErr, let sampleBuffer else {
            throw CameraSinkError.sampleBufferFailed(sampleStatus)
        }
        var sequenceNumber = sequence
        let sequenceValue = CFNumberCreate(kCFAllocatorDefault, .sInt64Type, &sequenceNumber)
        CMSetAttachment(
            sampleBuffer,
            key: "com.apple.cmio.buffer_attachment.sequence_number" as CFString,
            value: sequenceValue,
            attachmentMode: kCMAttachmentMode_ShouldPropagate
        )

        let capacity = CMSimpleQueueGetCapacity(bufferQueue)
        while capacity > 0, CMSimpleQueueGetCount(bufferQueue) >= capacity - 1 {
            if let dropped = CMSimpleQueueDequeue(bufferQueue) {
                Unmanaged<CMSampleBuffer>.fromOpaque(dropped).release()
            } else {
                break
            }
        }
        let element = Unmanaged.passRetained(sampleBuffer).toOpaque()
        let enqueueStatus = CMSimpleQueueEnqueue(bufferQueue, element: element)
        guard enqueueStatus == noErr else {
            Unmanaged<CMSampleBuffer>.fromOpaque(element).release()
            throw CameraSinkError.enqueueFailed(enqueueStatus)
        }
    }

    private func draw(
        _ image: CGImage,
        into pixelBuffer: CVPixelBuffer,
        at resolution: CameraResolution
    ) throws {
        let lockStatus = CVPixelBufferLockBaseAddress(pixelBuffer, [])
        guard lockStatus == kCVReturnSuccess else {
            throw CameraSinkError.bufferCreationFailed(lockStatus)
        }
        defer { CVPixelBufferUnlockBaseAddress(pixelBuffer, []) }
        guard let baseAddress = CVPixelBufferGetBaseAddress(pixelBuffer),
              let context = CGContext(
                data: baseAddress,
                width: resolution.width,
                height: resolution.height,
                bitsPerComponent: 8,
                bytesPerRow: CVPixelBufferGetBytesPerRow(pixelBuffer),
                space: CGColorSpaceCreateDeviceRGB(),
                bitmapInfo: CGImageAlphaInfo.noneSkipFirst.rawValue
                    | CGBitmapInfo.byteOrder32Little.rawValue
              ) else {
            throw CameraSinkError.bufferCreationFailed(kCVReturnError)
        }
        let bounds = CGRect(
            x: 0,
            y: 0,
            width: resolution.width,
            height: resolution.height
        )
        context.setFillColor(CGColor(gray: 0, alpha: 1))
        context.fill(bounds)
        context.interpolationQuality = .medium
        if mirrorHorizontally {
            context.translateBy(x: CGFloat(resolution.width), y: 0)
            context.scaleBy(x: -1, y: 1)
        }
        if mirrorVertically {
            context.translateBy(x: 0, y: CGFloat(resolution.height))
            context.scaleBy(x: 1, y: -1)
        }
        context.draw(image, in: bounds)
    }

    private func findDevice() throws -> CMIODeviceID {
        let devices = try objectIDs(
            of: CMIOObjectID(kCMIOObjectSystemObject),
            selector: CMIOObjectPropertySelector(kCMIOHardwarePropertyDevices)
        )
        if let match = devices.first(where: { device in
            stringProperty(device, selector: CMIOObjectPropertySelector(kCMIODevicePropertyDeviceUID))?
                .caseInsensitiveCompare(deviceUID) == .orderedSame
        }) {
            return match
        }
        if let match = devices.first(where: { device in
            stringProperty(device, selector: CMIOObjectPropertySelector(kCMIOObjectPropertyName)) == "GDW Virtual Camera"
        }) {
            return match
        }
        throw CameraSinkError.deviceUnavailable
    }

    private func findSinkStream(on device: CMIODeviceID) throws -> CMIOStreamID {
        let streams = try objectIDs(
            of: device,
            selector: CMIOObjectPropertySelector(kCMIODevicePropertyStreams)
        )
        if let sink = streams.first(where: { stream in
            integerProperty(stream, selector: CMIOObjectPropertySelector(kCMIOStreamPropertyDirection)) == 0
        }) {
            return sink
        }
        throw CameraSinkError.sinkUnavailable
    }

    private func findCameraStream(on device: CMIODeviceID) throws -> CMIOStreamID {
        let streams = try objectIDs(
            of: device,
            selector: CMIOObjectPropertySelector(kCMIODevicePropertyStreams)
        )
        if let source = streams.first(where: { stream in
            integerProperty(stream, selector: CMIOObjectPropertySelector(kCMIOStreamPropertyDirection)) == 1
        }) {
            return source
        }
        throw CameraSinkError.cameraStreamUnavailable
    }

    private func ensureCameraAccess() throws {
        switch AVCaptureDevice.authorizationStatus(for: .video) {
        case .authorized:
            return
        case .notDetermined:
            let box = CameraAccessBox()
            let semaphore = DispatchSemaphore(value: 0)
            AVCaptureDevice.requestAccess(for: .video) { allowed in
                box.granted = allowed
                semaphore.signal()
            }
            semaphore.wait()
            guard box.granted else { throw CameraSinkError.cameraPermissionDenied }
        case .denied, .restricted:
            throw CameraSinkError.cameraPermissionDenied
        @unknown default:
            throw CameraSinkError.cameraPermissionDenied
        }
    }

    private func objectIDs(
        of objectID: CMIOObjectID,
        selector: CMIOObjectPropertySelector
    ) throws -> [CMIOObjectID] {
        var address = propertyAddress(selector)
        var size: UInt32 = 0
        let sizeStatus = CMIOObjectGetPropertyDataSize(objectID, &address, 0, nil, &size)
        guard sizeStatus == noErr, size >= UInt32(MemoryLayout<CMIOObjectID>.size) else {
            throw CameraSinkError.propertyFailed(selector, sizeStatus)
        }
        let count = Int(size) / MemoryLayout<CMIOObjectID>.size
        var identifiers = [CMIOObjectID](repeating: 0, count: count)
        var used = size
        let status = identifiers.withUnsafeMutableBytes { raw in
            CMIOObjectGetPropertyData(objectID, &address, 0, nil, size, &used, raw.baseAddress!)
        }
        guard status == noErr else {
            throw CameraSinkError.propertyFailed(selector, status)
        }
        return identifiers
    }

    private func stringProperty(
        _ objectID: CMIOObjectID,
        selector: CMIOObjectPropertySelector
    ) -> String? {
        var address = propertyAddress(selector)
        var dataSize: UInt32 = 0
        guard CMIOObjectGetPropertyDataSize(objectID, &address, 0, nil, &dataSize) == noErr,
              dataSize > 0 else {
            return nil
        }
        var value: Unmanaged<CFString>?
        var used = dataSize
        let status = withUnsafeMutablePointer(to: &value) { pointer in
            CMIOObjectGetPropertyData(objectID, &address, 0, nil, dataSize, &used, pointer)
        }
        guard status == noErr, let value else { return nil }
        return value.takeRetainedValue() as String
    }

    private func integerProperty(
        _ objectID: CMIOObjectID,
        selector: CMIOObjectPropertySelector
    ) -> UInt32 {
        var address = propertyAddress(selector)
        var value: UInt32 = 0
        var size = UInt32(MemoryLayout<UInt32>.size)
        let status = CMIOObjectGetPropertyData(objectID, &address, 0, nil, size, &size, &value)
        return status == noErr ? value : 0
    }

    private func propertyAddress(_ selector: CMIOObjectPropertySelector) -> CMIOObjectPropertyAddress {
        CMIOObjectPropertyAddress(
            mSelector: selector,
            mScope: CMIOObjectPropertyScope(kCMIOObjectPropertyScopeGlobal),
            mElement: CMIOObjectPropertyElement(kCMIOObjectPropertyElementMain)
        )
    }
}

private final class CameraAccessBox: @unchecked Sendable {
    var granted = false
}

private enum CameraSinkError: LocalizedError {
    case deviceUnavailable
    case cameraPermissionDenied
    case sinkUnavailable
    case cameraStreamUnavailable
    case notStarted
    case formatChangeFailed(OSStatus)
    case cameraOffImageCreationFailed
    case streamStartFailed(OSStatus)
    case bufferQueueUnavailable(OSStatus)
    case bufferCreationFailed(OSStatus)
    case sampleBufferFailed(OSStatus)
    case imageBufferConversionFailed
    case enqueueFailed(OSStatus)
    case propertyFailed(CMIOObjectPropertySelector, OSStatus)

    var errorDescription: String? {
        switch self {
        case .deviceUnavailable:
            "GDW Virtual Camera todavía no está publicada. Activa la extensión y vuelve a intentarlo."
        case .cameraPermissionDenied:
            "GDW necesita permiso de cámara para enviar el video. Actívalo en Ajustes del Sistema > Privacidad y seguridad > Cámara."
        case .sinkUnavailable:
            "La cámara virtual no tiene el canal de entrada de video."
        case .cameraStreamUnavailable:
            "La cámara virtual no tiene el canal de salida de video."
        case .notStarted:
            "El canal de la cámara virtual no está iniciado."
        case .formatChangeFailed(let status):
            "No se pudo cambiar la resolución de la cámara virtual (\(status))."
        case .cameraOffImageCreationFailed:
            "No se pudo crear el indicador de cámara apagada."
        case .streamStartFailed(let status):
            "No se pudo iniciar el canal de la cámara virtual (\(status))."
        case .bufferQueueUnavailable(let status):
            "No se pudo abrir la cola de video de la cámara virtual (\(status))."
        case .bufferCreationFailed(let status):
            "No se pudo preparar el cuadro de video (\(status))."
        case .sampleBufferFailed(let status):
            "No se pudo crear el cuadro de video (\(status))."
        case .imageBufferConversionFailed:
            "No se pudo convertir el cuadro decodificado a la cámara virtual."
        case .enqueueFailed(let status):
            "No se pudo entregar el cuadro a la cámara virtual (\(status))."
        case .propertyFailed(_, let status):
            "No se pudo consultar la cámara virtual (\(status))."
        }
    }
}
