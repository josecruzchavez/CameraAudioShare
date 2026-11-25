import CoreMedia
import CoreVideo
import Foundation
import VideoToolbox

struct DecodedAV1Frame {
    let pixelBuffer: CVPixelBuffer
    let presentationTimeStamp: CMTime
}

private struct AV1SequenceConfiguration: Equatable {
    let sequenceHeaderOBU: Data
    let width: Int
    let height: Int
    let av1CRecord: Data
}

private final class AV1DecodeResult: @unchecked Sendable {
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

private let av1DecompressionOutputCallback: VTDecompressionOutputCallback = {
    _, sourceFrameRefCon, status, _, imageBuffer, _, _ in
    guard let sourceFrameRefCon else { return }
    let result = Unmanaged<AV1DecodeResult>
        .fromOpaque(sourceFrameRefCon)
        .takeUnretainedValue()
    result.set(status: status, imageBuffer: imageBuffer)
}

final class AV1VideoDecoder {
    private var sequenceConfiguration: AV1SequenceConfiguration?
    private var formatDescription: CMVideoFormatDescription?
    private var decompressionSession: VTDecompressionSession?
    private var previousPresentationTimeStamp: CMTime?
    private var previousDecodedDimensions: (width: Int, height: Int)?

    deinit {
        invalidateSession()
    }

    func reset() {
        invalidateSession()
        sequenceConfiguration = nil
        previousPresentationTimeStamp = nil
        previousDecodedDimensions = nil
    }

    func decode(
        _ temporalUnit: Data,
        timestampMicroseconds: Int64
    ) throws -> DecodedAV1Frame? {
        let obus = try Self.parseOBUs(in: temporalUnit)
        var frameOBUs = Data()
        var containsFrame = false

        for obu in obus {
            if obu.type == 1 {
                let configuration = try Self.sequenceConfiguration(from: obu)
                if configuration != sequenceConfiguration {
                    sequenceConfiguration = configuration
                    invalidateSession()
                    previousPresentationTimeStamp = nil
                    previousDecodedDimensions = nil
                }
            } else if obu.type != 2 && obu.type != 15 {
                frameOBUs.append(obu.lowOverheadData)
                switch obu.type {
                case 3, 4, 6, 7, 8:
                    containsFrame = true
                default:
                    break
                }
            }
        }

        guard let sequenceConfiguration else {
            throw AV1VideoDecoderError.missingSequenceHeader
        }
        guard containsFrame else { return nil }
        guard !frameOBUs.isEmpty else {
            throw AV1VideoDecoderError.emptyTemporalUnit
        }

        if decompressionSession == nil {
            try createDecompressionSession(using: sequenceConfiguration)
        }
        guard let formatDescription, let decompressionSession else {
            throw AV1VideoDecoderError.sessionUnavailable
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
            from: frameOBUs,
            formatDescription: formatDescription,
            presentationTimeStamp: presentationTimeStamp,
            duration: duration
        )
        let result = AV1DecodeResult()
        var infoFlags = VTDecodeInfoFlags()
        let decodeStatus = VTDecompressionSessionDecodeFrame(
            decompressionSession,
            sampleBuffer: sampleBuffer,
            flags: [],
            frameRefcon: Unmanaged.passUnretained(result).toOpaque(),
            infoFlagsOut: &infoFlags
        )
        guard decodeStatus == noErr else {
            throw AV1VideoDecoderError.decompressionFailed(decodeStatus)
        }

        let decoded = result.get()
        guard decoded.status == noErr else {
            throw AV1VideoDecoderError.decompressionFailed(decoded.status)
        }
        guard let pixelBuffer = decoded.pixelBuffer else { return nil }

        let dimensions = (
            width: CVPixelBufferGetWidth(pixelBuffer),
            height: CVPixelBufferGetHeight(pixelBuffer)
        )
        if let previousDecodedDimensions,
           previousDecodedDimensions.width != dimensions.width
            || previousDecodedDimensions.height != dimensions.height {
            invalidateSession()
        }
        previousDecodedDimensions = dimensions

        return DecodedAV1Frame(
            pixelBuffer: pixelBuffer,
            presentationTimeStamp: presentationTimeStamp
        )
    }

    private func createDecompressionSession(
        using configuration: AV1SequenceConfiguration
    ) throws {
        guard VTIsHardwareDecodeSupported(kCMVideoCodecType_AV1) else {
            throw AV1VideoDecoderError.hardwareDecoderUnavailable
        }

        var newFormatDescription: CMVideoFormatDescription?
        let formatStatus = CMVideoFormatDescriptionCreate(
            allocator: kCFAllocatorDefault,
            codecType: kCMVideoCodecType_AV1,
            width: Int32(configuration.width),
            height: Int32(configuration.height),
            extensions: [
                kCMFormatDescriptionExtension_SampleDescriptionExtensionAtoms:
                    ["av1C": configuration.av1CRecord]
            ] as CFDictionary,
            formatDescriptionOut: &newFormatDescription
        )
        guard formatStatus == noErr, let newFormatDescription else {
            throw AV1VideoDecoderError.formatDescriptionFailed(formatStatus)
        }

        let decoderSpecification: [CFString: Any] = [
            kVTVideoDecoderSpecification_EnableHardwareAcceleratedVideoDecoder: true
        ]
        let imageBufferAttributes: [CFString: Any] = [
            kCVPixelBufferPixelFormatTypeKey: kCVPixelFormatType_32BGRA,
            kCVPixelBufferIOSurfacePropertiesKey: [:] as NSDictionary
        ]
        var callbackRecord = VTDecompressionOutputCallbackRecord(
            decompressionOutputCallback: av1DecompressionOutputCallback,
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
            throw AV1VideoDecoderError.sessionCreationFailed(sessionStatus)
        }
        formatDescription = newFormatDescription
        decompressionSession = newSession
    }

    private func makeSampleBuffer(
        from data: Data,
        formatDescription: CMVideoFormatDescription,
        presentationTimeStamp: CMTime,
        duration: CMTime
    ) throws -> CMSampleBuffer {
        var blockBuffer: CMBlockBuffer?
        let createBlockStatus = CMBlockBufferCreateWithMemoryBlock(
            allocator: kCFAllocatorDefault,
            memoryBlock: nil,
            blockLength: data.count,
            blockAllocator: kCFAllocatorDefault,
            customBlockSource: nil,
            offsetToData: 0,
            dataLength: data.count,
            flags: 0,
            blockBufferOut: &blockBuffer
        )
        guard createBlockStatus == noErr, let blockBuffer else {
            throw AV1VideoDecoderError.blockBufferCreationFailed(createBlockStatus)
        }
        let copyStatus = data.withUnsafeBytes { bytes -> OSStatus in
            guard let baseAddress = bytes.baseAddress else {
                return kCMBlockBufferBadPointerParameterErr
            }
            return CMBlockBufferReplaceDataBytes(
                with: baseAddress,
                blockBuffer: blockBuffer,
                offsetIntoDestination: 0,
                dataLength: data.count
            )
        }
        guard copyStatus == kCMBlockBufferNoErr else {
            throw AV1VideoDecoderError.blockBufferCopyFailed(copyStatus)
        }

        var timing = CMSampleTimingInfo(
            duration: duration,
            presentationTimeStamp: presentationTimeStamp,
            decodeTimeStamp: .invalid
        )
        var sampleSize = data.count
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
            throw AV1VideoDecoderError.sampleBufferCreationFailed(sampleStatus)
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

    private static func parseOBUs(in temporalUnit: Data) throws -> [AV1OBU] {
        let bytes = [UInt8](temporalUnit)
        var obus: [AV1OBU] = []
        var offset = 0

        while offset < bytes.count {
            let start = offset
            let header = bytes[offset]
            offset += 1
            guard header & 0x80 == 0, header & 0x01 == 0 else {
                throw AV1VideoDecoderError.invalidOBU
            }

            let type = Int((header >> 3) & 0x0F)
            let hasExtension = header & 0x04 != 0
            let hasSizeField = header & 0x02 != 0
            if hasExtension {
                guard offset < bytes.count, bytes[offset] & 0x07 == 0 else {
                    throw AV1VideoDecoderError.invalidOBU
                }
                offset += 1
            }

            let payloadLength: Int
            if hasSizeField {
                payloadLength = try readLEB128(bytes, offset: &offset)
            } else {
                payloadLength = bytes.count - offset
            }
            guard payloadLength >= 0,
                  payloadLength <= bytes.count - offset else {
                throw AV1VideoDecoderError.invalidOBU
            }

            let payloadEnd = offset + payloadLength
            let rawOBU = Data(bytes[start..<payloadEnd])
            let lowOverheadData: Data
            if hasSizeField {
                lowOverheadData = rawOBU
            } else {
                var normalized = Data([header | 0x02])
                if hasExtension {
                    normalized.append(bytes[start + 1])
                }
                normalized.append(contentsOf: encodeLEB128(payloadLength))
                normalized.append(contentsOf: bytes[offset..<payloadEnd])
                lowOverheadData = normalized
            }
            obus.append(
                AV1OBU(
                    type: type,
                    payload: Data(bytes[offset..<payloadEnd]),
                    lowOverheadData: lowOverheadData
                )
            )
            offset = payloadEnd
        }
        guard !obus.isEmpty else {
            throw AV1VideoDecoderError.invalidOBU
        }
        return obus
    }

    private static func sequenceConfiguration(
        from obu: AV1OBU
    ) throws -> AV1SequenceConfiguration {
        var reader = AV1BitReader(data: obu.payload)
        let profile = Int(try reader.readBits(3))
        _ = try reader.readBit()
        let reducedHeader = try reader.readBit()
        var level = 0
        var tier = 0

        if reducedHeader {
            level = Int(try reader.readBits(5))
        } else {
            let timingInfoPresent = try reader.readBit()
            var decoderModelInfoPresent = false
            var bufferDelayLength = 0
            if timingInfoPresent {
                try reader.skipBits(64)
                if try reader.readBit() {
                    _ = try reader.readUnsignedExpGolomb()
                }
                decoderModelInfoPresent = try reader.readBit()
                if decoderModelInfoPresent {
                    bufferDelayLength = Int(try reader.readBits(5)) + 1
                    try reader.skipBits(32 + 5 + 5)
                }
            }

            let initialDisplayDelayPresent = try reader.readBit()
            let operatingPointsCount = Int(try reader.readBits(5)) + 1
            for index in 0..<operatingPointsCount {
                try reader.skipBits(12)
                let operatingPointLevel = Int(try reader.readBits(5))
                var operatingPointTier = 0
                if operatingPointLevel > 7 {
                    operatingPointTier = Int(try reader.readBits(1))
                }
                if decoderModelInfoPresent, try reader.readBit() {
                    try reader.skipBits(bufferDelayLength * 2 + 1)
                }
                if initialDisplayDelayPresent, try reader.readBit() {
                    try reader.skipBits(4)
                }
                if index == 0 {
                    level = operatingPointLevel
                    tier = operatingPointTier
                }
            }
        }

        let widthBits = Int(try reader.readBits(4)) + 1
        let heightBits = Int(try reader.readBits(4)) + 1
        let width = Int(try reader.readBits(widthBits)) + 1
        let height = Int(try reader.readBits(heightBits)) + 1
        guard width <= 8192, height <= 8192 else {
            throw AV1VideoDecoderError.invalidSequenceHeader
        }

        if !reducedHeader {
            if try reader.readBit() {
                try reader.skipBits(4 + 3)
            }
        }
        try reader.skipBits(1 + 1 + 1)
        if !reducedHeader {
            try reader.skipBits(4)
            let enableOrderHint = try reader.readBit()
            if enableOrderHint {
                try reader.skipBits(2)
            }
            let chooseScreenContentTools = try reader.readBit()
            let forceScreenContentTools = chooseScreenContentTools
                ? 2
                : Int(try reader.readBits(1))
            if forceScreenContentTools > 0 {
                let chooseIntegerMV = try reader.readBit()
                if !chooseIntegerMV {
                    try reader.skipBits(1)
                }
            }
            if enableOrderHint {
                try reader.skipBits(3)
            }
        }
        try reader.skipBits(3)

        let highBitDepth = try reader.readBit()
        let twelveBit = profile == 2 && highBitDepth
            ? try reader.readBit()
            : false
        let bitDepthIsHigh = highBitDepth
        let monochrome = profile == 1 ? false : try reader.readBit()
        var colorPrimaries = 2
        var transferCharacteristics = 2
        var matrixCoefficients = 2
        if try reader.readBit() {
            colorPrimaries = Int(try reader.readBits(8))
            transferCharacteristics = Int(try reader.readBits(8))
            matrixCoefficients = Int(try reader.readBits(8))
        }

        var subsamplingX = 0
        var subsamplingY = 0
        var chromaSamplePosition = 0
        if monochrome {
            try reader.skipBits(1)
            subsamplingX = 1
            subsamplingY = 1
        } else if colorPrimaries == 1,
                  transferCharacteristics == 13,
                  matrixCoefficients == 0 {
        } else {
            try reader.skipBits(1)
            if profile == 0 {
                subsamplingX = 1
                subsamplingY = 1
            } else if profile == 2 {
                if twelveBit {
                    subsamplingX = Int(try reader.readBits(1))
                } else {
                    subsamplingX = 1
                }
                subsamplingY = subsamplingX == 1 ? 1 : 0
            }
            if subsamplingX == 1, subsamplingY == 1 {
                chromaSamplePosition = Int(try reader.readBits(2))
            }
        }
        try reader.skipBits(1)

        let normalizedSequenceHeader = obu.lowOverheadData
        var av1CRecord = Data([
            0x81,
            UInt8((profile << 5) | level),
            UInt8(
                (tier << 7)
                    | (bitDepthIsHigh ? 0x40 : 0)
                    | (twelveBit ? 0x20 : 0)
                    | (monochrome ? 0x10 : 0)
                    | (subsamplingX << 3)
                    | (subsamplingY << 2)
                    | chromaSamplePosition
            ),
            0x00
        ])
        av1CRecord.append(normalizedSequenceHeader)

        return AV1SequenceConfiguration(
            sequenceHeaderOBU: normalizedSequenceHeader,
            width: width,
            height: height,
            av1CRecord: av1CRecord
        )
    }

    private static func readLEB128(_ bytes: [UInt8], offset: inout Int) throws -> Int {
        var value: UInt64 = 0
        for index in 0..<8 {
            guard offset < bytes.count else {
                throw AV1VideoDecoderError.invalidOBU
            }
            let byte = bytes[offset]
            offset += 1
            value |= UInt64(byte & 0x7F) << (index * 7)
            if byte & 0x80 == 0 {
                guard value <= UInt64(Int.max) else {
                    throw AV1VideoDecoderError.invalidOBU
                }
                return Int(value)
            }
        }
        throw AV1VideoDecoderError.invalidOBU
    }

    private static func encodeLEB128(_ value: Int) -> [UInt8] {
        var value = UInt64(value)
        var bytes: [UInt8] = []
        repeat {
            var byte = UInt8(value & 0x7F)
            value >>= 7
            if value != 0 {
                byte |= 0x80
            }
            bytes.append(byte)
        } while value != 0
        return bytes
    }
}

private struct AV1OBU {
    let type: Int
    let payload: Data
    let lowOverheadData: Data
}

private struct AV1BitReader {
    private let bytes: [UInt8]
    private var bitOffset = 0

    init(data: Data) {
        bytes = [UInt8](data)
    }

    mutating func readBit() throws -> Bool {
        try readBits(1) == 1
    }

    mutating func readBits(_ count: Int) throws -> UInt32 {
        guard count >= 0, count <= 32, bitOffset + count <= bytes.count * 8 else {
            throw AV1VideoDecoderError.invalidSequenceHeader
        }
        var value: UInt32 = 0
        for _ in 0..<count {
            let byte = bytes[bitOffset / 8]
            let bit = (byte >> (7 - (bitOffset % 8))) & 1
            value = (value << 1) | UInt32(bit)
            bitOffset += 1
        }
        return value
    }

    mutating func skipBits(_ count: Int) throws {
        guard count >= 0, bitOffset + count <= bytes.count * 8 else {
            throw AV1VideoDecoderError.invalidSequenceHeader
        }
        bitOffset += count
    }

    mutating func readUnsignedExpGolomb() throws -> UInt32 {
        var leadingZeroBits = 0
        while try !readBit() {
            leadingZeroBits += 1
            guard leadingZeroBits < 32 else {
                throw AV1VideoDecoderError.invalidSequenceHeader
            }
        }
        let suffix = try readBits(leadingZeroBits)
        return ((1 << leadingZeroBits) - 1) + suffix
    }
}

private enum AV1VideoDecoderError: LocalizedError {
    case missingSequenceHeader
    case hardwareDecoderUnavailable
    case sessionUnavailable
    case invalidOBU
    case invalidSequenceHeader
    case emptyTemporalUnit
    case decompressionFailed(OSStatus)
    case formatDescriptionFailed(OSStatus)
    case sessionCreationFailed(OSStatus)
    case blockBufferCreationFailed(OSStatus)
    case blockBufferCopyFailed(OSStatus)
    case sampleBufferCreationFailed(OSStatus)

    var errorDescription: String? {
        switch self {
        case .missingSequenceHeader:
            "El flujo AV1 no contiene un sequence header."
        case .hardwareDecoderUnavailable:
            "VideoToolbox no ofrece decodificación AV1 por hardware en esta Mac."
        case .sessionUnavailable:
            "No se pudo preparar el decodificador AV1."
        case .invalidOBU:
            "La unidad AV1 contiene un OBU no válido."
        case .invalidSequenceHeader:
            "El sequence header AV1 está incompleto o no es válido."
        case .emptyTemporalUnit:
            "La unidad AV1 no contiene datos de cuadro decodificables."
        case .decompressionFailed(let status):
            "VideoToolbox no pudo decodificar AV1 (\(status))."
        case .formatDescriptionFailed(let status):
            "No se pudo crear el formato AV1 (\(status))."
        case .sessionCreationFailed(let status):
            "No se pudo crear la sesión de decodificación AV1 (\(status))."
        case .blockBufferCreationFailed(let status):
            "No se pudo crear el búfer AV1 (\(status))."
        case .blockBufferCopyFailed(let status):
            "No se pudo copiar la unidad AV1 al búfer (\(status))."
        case .sampleBufferCreationFailed(let status):
            "No se pudo crear el sample buffer AV1 (\(status))."
        }
    }
}
