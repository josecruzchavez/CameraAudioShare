import CoreMedia
import CoreVideo
import Foundation
import VideoToolbox

struct DecodedH264Frame {
    let pixelBuffer: CVPixelBuffer
    let presentationTimeStamp: CMTime
}

private final class H264DecodeResult: @unchecked Sendable {
    private let lock = NSLock()
    private var status: OSStatus = noErr
    private var pixelBuffer: CVPixelBuffer?

    func set(status: OSStatus, imageBuffer: CVImageBuffer?) {
        lock.lock()
        self.status = status
        pixelBuffer = imageBuffer
        lock.unlock()
    }

    func get() -> (status: OSStatus, pixelBuffer: CVPixelBuffer?) {
        lock.lock()
        defer { lock.unlock() }
        return (status, pixelBuffer)
    }
}

private let h264DecompressionOutputCallback: VTDecompressionOutputCallback = {
    _, sourceFrameRefCon, status, _, imageBuffer, _, _ in
    guard let sourceFrameRefCon else { return }
    let result = Unmanaged<H264DecodeResult>
        .fromOpaque(sourceFrameRefCon)
        .takeUnretainedValue()
    result.set(status: status, imageBuffer: imageBuffer)
}

final class H264VideoDecoder {
    private var sequenceParameterSet: Data?
    private var pictureParameterSet: Data?
    private var formatDescription: CMVideoFormatDescription?
    private var decompressionSession: VTDecompressionSession?
    private var previousPresentationTimeStamp: CMTime?

    deinit {
        invalidateSession()
    }

    func reset() {
        invalidateSession()
        sequenceParameterSet = nil
        pictureParameterSet = nil
        previousPresentationTimeStamp = nil
    }

    func decode(
        _ accessUnit: Data,
        timestampMicroseconds: Int64
    ) throws -> DecodedH264Frame? {
        let nalUnits = try Self.nalUnits(in: accessUnit)
        var parameterSetsChanged = false
        var containsPicture = false
        var pictureNals: [Data] = []

        for nalUnit in nalUnits {
            guard let firstByte = nalUnit.first else { continue }
            switch firstByte & 0x1F {
            case 1, 2, 3, 4, 5:
                containsPicture = true
                pictureNals.append(nalUnit)
            case 7:
                if sequenceParameterSet != nalUnit {
                    sequenceParameterSet = nalUnit
                    parameterSetsChanged = true
                }
            case 8:
                if pictureParameterSet != nalUnit {
                    pictureParameterSet = nalUnit
                    parameterSetsChanged = true
                }
            case 9:
                break
            default:
                pictureNals.append(nalUnit)
            }
        }

        guard sequenceParameterSet != nil, pictureParameterSet != nil else {
            throw H264VideoDecoderError.missingParameterSets
        }
        if decompressionSession == nil || parameterSetsChanged {
            try createDecompressionSession()
        }
        guard containsPicture else { return nil }
        guard let formatDescription, let decompressionSession else {
            throw H264VideoDecoderError.sessionUnavailable
        }

        let presentationTimeStamp = CMTime(
            value: timestampMicroseconds,
            timescale: 1_000_000
        )
        let duration: CMTime
        if let previousPresentationTimeStamp,
           CMTimeCompare(presentationTimeStamp, previousPresentationTimeStamp) > 0 {
            duration = CMTimeSubtract(presentationTimeStamp, previousPresentationTimeStamp)
        } else {
            duration = CMTime(value: 1, timescale: 60)
        }
        previousPresentationTimeStamp = presentationTimeStamp

        let sampleBuffer = try makeSampleBuffer(
            from: pictureNals,
            formatDescription: formatDescription,
            presentationTimeStamp: presentationTimeStamp,
            duration: duration
        )
        let result = H264DecodeResult()
        var infoFlags = VTDecodeInfoFlags()
        let decodeStatus = VTDecompressionSessionDecodeFrame(
            decompressionSession,
            sampleBuffer: sampleBuffer,
            flags: [],
            frameRefcon: Unmanaged.passUnretained(result).toOpaque(),
            infoFlagsOut: &infoFlags
        )
        guard decodeStatus == noErr else {
            throw H264VideoDecoderError.decompressionFailed(decodeStatus)
        }

        let decoded = result.get()
        guard decoded.status == noErr else {
            throw H264VideoDecoderError.decompressionFailed(decoded.status)
        }
        guard let pixelBuffer = decoded.pixelBuffer else { return nil }
        return DecodedH264Frame(
            pixelBuffer: pixelBuffer,
            presentationTimeStamp: presentationTimeStamp
        )
    }

    private func createDecompressionSession() throws {
        guard let sequenceParameterSet, let pictureParameterSet else {
            throw H264VideoDecoderError.missingParameterSets
        }
        invalidateSession()

        var newFormatDescription: CMVideoFormatDescription?
        let formatStatus = sequenceParameterSet.withUnsafeBytes { spsBytes -> OSStatus in
            guard let spsAddress = spsBytes.baseAddress?.assumingMemoryBound(to: UInt8.self) else {
                return kCMFormatDescriptionError_InvalidParameter
            }
            return pictureParameterSet.withUnsafeBytes { ppsBytes -> OSStatus in
                guard let ppsAddress = ppsBytes.baseAddress?.assumingMemoryBound(to: UInt8.self) else {
                    return kCMFormatDescriptionError_InvalidParameter
                }
                let pointers = [spsAddress, ppsAddress]
                let sizes = [sequenceParameterSet.count, pictureParameterSet.count]
                return pointers.withUnsafeBufferPointer { pointerBuffer in
                    sizes.withUnsafeBufferPointer { sizeBuffer in
                        CMVideoFormatDescriptionCreateFromH264ParameterSets(
                            allocator: kCFAllocatorDefault,
                            parameterSetCount: pointers.count,
                            parameterSetPointers: pointerBuffer.baseAddress!,
                            parameterSetSizes: sizeBuffer.baseAddress!,
                            nalUnitHeaderLength: 4,
                            formatDescriptionOut: &newFormatDescription
                        )
                    }
                }
            }
        }
        guard formatStatus == noErr, let newFormatDescription else {
            throw H264VideoDecoderError.formatDescriptionFailed(formatStatus)
        }

        let decoderSpecification: [CFString: Any] = [
            kVTVideoDecoderSpecification_EnableHardwareAcceleratedVideoDecoder: true
        ]
        let imageBufferAttributes: [CFString: Any] = [
            kCVPixelBufferPixelFormatTypeKey: kCVPixelFormatType_32BGRA,
            kCVPixelBufferIOSurfacePropertiesKey: [:] as NSDictionary
        ]
        var callbackRecord = VTDecompressionOutputCallbackRecord(
            decompressionOutputCallback: h264DecompressionOutputCallback,
            decompressionOutputRefCon: nil
        )
        var newSession: VTDecompressionSession?
        let sessionStatus = VTDecompressionSessionCreate(
            allocator: kCFAllocatorDefault,
            formatDescription: newFormatDescription,
            decoderSpecification: decoderSpecification as CFDictionary,
            imageBufferAttributes: imageBufferAttributes as CFDictionary,
            outputCallback: &callbackRecord,
            decompressionSessionOut: &newSession
        )
        guard sessionStatus == noErr, let newSession else {
            throw H264VideoDecoderError.sessionCreationFailed(sessionStatus)
        }
        formatDescription = newFormatDescription
        decompressionSession = newSession
    }

    private func makeSampleBuffer(
        from nalUnits: [Data],
        formatDescription: CMVideoFormatDescription,
        presentationTimeStamp: CMTime,
        duration: CMTime
    ) throws -> CMSampleBuffer {
        var avccData = Data()
        for nalUnit in nalUnits {
            guard !nalUnit.isEmpty, nalUnit.count <= Int(UInt32.max) else { continue }
            var nalUnitLength = UInt32(nalUnit.count).bigEndian
            withUnsafeBytes(of: &nalUnitLength) {
                avccData.append(contentsOf: $0)
            }
            avccData.append(nalUnit)
        }
        guard !avccData.isEmpty else {
            throw H264VideoDecoderError.emptyAccessUnit
        }

        var blockBuffer: CMBlockBuffer?
        let createBlockStatus = CMBlockBufferCreateWithMemoryBlock(
            allocator: kCFAllocatorDefault,
            memoryBlock: nil,
            blockLength: avccData.count,
            blockAllocator: kCFAllocatorDefault,
            customBlockSource: nil,
            offsetToData: 0,
            dataLength: avccData.count,
            flags: 0,
            blockBufferOut: &blockBuffer
        )
        guard createBlockStatus == noErr, let blockBuffer else {
            throw H264VideoDecoderError.blockBufferCreationFailed(createBlockStatus)
        }
        let copyStatus = avccData.withUnsafeBytes { bytes -> OSStatus in
            guard let baseAddress = bytes.baseAddress else {
                return kCMBlockBufferBadPointerParameterErr
            }
            return CMBlockBufferReplaceDataBytes(
                with: baseAddress,
                blockBuffer: blockBuffer,
                offsetIntoDestination: 0,
                dataLength: avccData.count
            )
        }
        guard copyStatus == kCMBlockBufferNoErr else {
            throw H264VideoDecoderError.blockBufferCopyFailed(copyStatus)
        }

        var timing = CMSampleTimingInfo(
            duration: duration,
            presentationTimeStamp: presentationTimeStamp,
            decodeTimeStamp: .invalid
        )
        var sampleSize = avccData.count
        var sampleBuffer: CMSampleBuffer?
        let sampleStatus = CMSampleBufferCreateReady(
            allocator: kCFAllocatorDefault,
            dataBuffer: blockBuffer,
            formatDescription: formatDescription,
            sampleCount: 1,
            sampleTimingEntryCount: 1,
            sampleTimingArray: &timing,
            sampleSizeEntryCount: 1,
            sampleSizeArray: &sampleSize,
            sampleBufferOut: &sampleBuffer
        )
        guard sampleStatus == noErr, let sampleBuffer else {
            throw H264VideoDecoderError.sampleBufferCreationFailed(sampleStatus)
        }
        return sampleBuffer
    }

    private func invalidateSession() {
        if let decompressionSession {
            VTDecompressionSessionInvalidate(decompressionSession)
        }
        decompressionSession = nil
        formatDescription = nil
    }

    private static func nalUnits(in accessUnit: Data) throws -> [Data] {
        let bytes = [UInt8](accessUnit)
        guard let firstStartCode = startCode(in: bytes, from: 0) else {
            throw H264VideoDecoderError.invalidAnnexBAccessUnit
        }

        var nalUnits: [Data] = []
        var nalStart = firstStartCode.offset + firstStartCode.length
        while nalStart < bytes.count {
            guard let nextStartCode = startCode(in: bytes, from: nalStart) else {
                var nalEnd = bytes.count
                while nalEnd > nalStart, bytes[nalEnd - 1] == 0 {
                    nalEnd -= 1
                }
                if nalEnd > nalStart {
                    nalUnits.append(Data(bytes[nalStart..<nalEnd]))
                }
                break
            }

            var nalEnd = nextStartCode.offset
            while nalEnd > nalStart, bytes[nalEnd - 1] == 0 {
                nalEnd -= 1
            }
            if nalEnd > nalStart {
                nalUnits.append(Data(bytes[nalStart..<nalEnd]))
            }
            nalStart = nextStartCode.offset + nextStartCode.length
        }
        guard !nalUnits.isEmpty else {
            throw H264VideoDecoderError.invalidAnnexBAccessUnit
        }
        return nalUnits
    }

    private static func startCode(
        in bytes: [UInt8],
        from start: Int
    ) -> (offset: Int, length: Int)? {
        guard bytes.count >= 3, start <= bytes.count - 3 else { return nil }
        for index in start...(bytes.count - 3) {
            if index + 3 < bytes.count,
               bytes[index] == 0,
               bytes[index + 1] == 0,
               bytes[index + 2] == 0,
               bytes[index + 3] == 1 {
                return (index, 4)
            }
            if bytes[index] == 0,
               bytes[index + 1] == 0,
               bytes[index + 2] == 1 {
                return (index, 3)
            }
        }
        return nil
    }
}

private enum H264VideoDecoderError: LocalizedError {
    case missingParameterSets
    case sessionUnavailable
    case decompressionFailed(OSStatus)
    case formatDescriptionFailed(OSStatus)
    case sessionCreationFailed(OSStatus)
    case emptyAccessUnit
    case invalidAnnexBAccessUnit
    case blockBufferCreationFailed(OSStatus)
    case blockBufferCopyFailed(OSStatus)
    case sampleBufferCreationFailed(OSStatus)

    var errorDescription: String? {
        switch self {
        case .missingParameterSets:
            "El flujo H.264 no contiene SPS y PPS."
        case .sessionUnavailable:
            "No se pudo preparar el decodificador H.264."
        case .decompressionFailed(let status):
            "VideoToolbox no pudo decodificar H.264 (\(status))."
        case .formatDescriptionFailed(let status):
            "No se pudo crear el formato H.264 (\(status))."
        case .sessionCreationFailed(let status):
            "No se pudo crear la sesión de decodificación H.264 (\(status))."
        case .emptyAccessUnit:
            "La unidad de acceso H.264 no contiene cuadros decodificables."
        case .invalidAnnexBAccessUnit:
            "La unidad H.264 no tiene formato Annex B válido."
        case .blockBufferCreationFailed(let status):
            "No se pudo crear el búfer H.264 (\(status))."
        case .blockBufferCopyFailed(let status):
            "No se pudo copiar la unidad H.264 al búfer (\(status))."
        case .sampleBufferCreationFailed(let status):
            "No se pudo crear el sample buffer H.264 (\(status))."
        }
    }
}
