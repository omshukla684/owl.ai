import AVFoundation
import CoreMedia
import Foundation
import ScreenCaptureKit

public enum WavEncoder {
    public static let targetSampleRate: Int = 16_000

    public static func encodePcm16Mono(_ samples: [Int16], sampleRate: Int = targetSampleRate) -> Data {
        var data = Data(capacity: 44 + samples.count * 2)
        let dataSize = UInt32(samples.count * 2)
        let riffSize = UInt32(36) + dataSize
        let byteRate = UInt32(sampleRate * 2)

        data.append(contentsOf: "RIFF".utf8)
        appendLE(riffSize, to: &data)
        data.append(contentsOf: "WAVE".utf8)
        data.append(contentsOf: "fmt ".utf8)
        appendLE(UInt32(16), to: &data)
        appendLE(UInt16(1), to: &data) // PCM
        appendLE(UInt16(1), to: &data) // Mono
        appendLE(UInt32(sampleRate), to: &data)
        appendLE(byteRate, to: &data)
        appendLE(UInt16(2), to: &data) // BlockAlign
        appendLE(UInt16(16), to: &data) // BitsPerSample
        data.append(contentsOf: "data".utf8)
        appendLE(dataSize, to: &data)

        samples.withUnsafeBytes { ptr in
            if let base = ptr.baseAddress {
                data.append(base.assumingMemoryBound(to: UInt8.self), count: samples.count * 2)
            }
        }
        return data
    }

    public static func resampleTo16kPcm16(monoFloat: [Float], sourceRate: Double) -> [Int16] {
        guard !monoFloat.isEmpty, sourceRate > 0 else { return [] }
        let target = Double(targetSampleRate)
        if abs(sourceRate - target) < 1.0 {
            return monoFloat.map { floatToInt16($0) }
        }

        let ratio = sourceRate / target
        let outCount = max(1, Int(floor(Double(monoFloat.count) / ratio)))
        var out = [Int16](repeating: 0, count: outCount)
        for i in 0..<outCount {
            let srcPos = Double(i) * ratio
            let idx0 = Int(srcPos)
            let idx1 = min(idx0 + 1, monoFloat.count - 1)
            let frac = Float(srcPos - Double(idx0))
            let val = monoFloat[idx0] + (monoFloat[idx1] - monoFloat[idx0]) * frac
            out[i] = floatToInt16(val)
        }
        return out
    }

    public static func computeRms(_ samples: [Int16]) -> Double {
        guard !samples.isEmpty else { return 0 }
        var sumSq: Double = 0
        for s in samples {
            let norm = Double(s) / 32768.0
            sumSq += norm * norm
        }
        return sqrt(sumSq / Double(samples.count))
    }

    private static func floatToInt16(_ s: Float) -> Int16 {
        let clamped = max(-1.0, min(1.0, s))
        return Int16(round(clamped * 32767.0))
    }

    private static func appendLE<T: FixedWidthInteger>(_ value: T, to data: inout Data) {
        var le = value.littleEndian
        withUnsafeBytes(of: &le) { data.append(contentsOf: $0) }
    }
}

public final class VadSegmenter {
    private let sampleRate = WavEncoder.targetSampleRate
    private let preRollMax: Int
    private let minSpeechSamples: Int

    private var preRoll: [Int16] = []
    private var utterance: [Int16] = []
    private var inSpeech = false
    private var silenceSamples = 0
    private var speechSamples = 0
    private var samplesSinceInterim = 0

    public var vadThreshold: Double = 0.004
    public var silenceDurationMs: Int = 450
    public var maxChunkSeconds: Int = 7
    public var interimIntervalMs: Int = 1500
    public var emitInterimSnapshots: Bool = true

    public var onUtteranceReady: ((Data) -> Void)?
    public var onInterimReady: ((Data) -> Void)?
    public var onAudioLevel: ((Double) -> Void)?
    public var onSpeechStateChanged: ((Bool) -> Void)?

    public init() {
        self.preRollMax = sampleRate * 300 / 1000
        self.minSpeechSamples = sampleRate * 320 / 1000
    }

    public func pushSamples(_ samples: [Int16]) {
        guard !samples.isEmpty else { return }
        let rms = WavEncoder.computeRms(samples)
        onAudioLevel?(min(1.0, max(0.0, rms * 10.0)))

        let isSpeech = rms >= vadThreshold

        if !inSpeech {
            if isSpeech {
                inSpeech = true
                silenceSamples = 0
                speechSamples = samples.count
                samplesSinceInterim = samples.count
                onSpeechStateChanged?(true)

                utterance.append(contentsOf: preRoll)
                preRoll.removeAll(keepingCapacity: true)
                utterance.append(contentsOf: samples)
            } else {
                preRoll.append(contentsOf: samples)
                if preRoll.count > preRollMax {
                    preRoll.removeFirst(preRoll.count - preRollMax)
                }
                return
            }
        } else {
            utterance.append(contentsOf: samples)
            samplesSinceInterim += samples.count

            if isSpeech {
                silenceSamples = 0
                speechSamples += samples.count
            } else {
                silenceSamples += samples.count
            }
        }

        let maxSilence = sampleRate * max(250, silenceDurationMs) / 1000
        let maxTotal = sampleRate * max(3, maxChunkSeconds)

        if silenceSamples >= maxSilence || utterance.count >= maxTotal {
            flush()
            return
        }

        if emitInterimSnapshots, let onInterimReady {
            let interimThreshold = sampleRate * max(800, interimIntervalMs) / 1000
            if samplesSinceInterim >= interimThreshold && speechSamples >= minSpeechSamples {
                samplesSinceInterim = 0
                onInterimReady(WavEncoder.encodePcm16Mono(utterance))
            }
        }
    }

    public func pushSilenceMs(_ elapsedMs: Int) {
        guard elapsedMs > 0 else { return }
        let count = min(sampleRate, elapsedMs * sampleRate / 1000)
        guard count > 0 else { return }

        onAudioLevel?(0)
        guard inSpeech else { return }

        silenceSamples += count
        let maxSilence = sampleRate * max(250, silenceDurationMs) / 1000
        if silenceSamples >= maxSilence {
            flush()
        }
    }

    public func flush() {
        let wasSpeaking = inSpeech
        if inSpeech && speechSamples >= minSpeechSamples && !utterance.isEmpty {
            onUtteranceReady?(WavEncoder.encodePcm16Mono(utterance))
        }
        utterance.removeAll(keepingCapacity: true)
        preRoll.removeAll(keepingCapacity: true)
        inSpeech = false
        silenceSamples = 0
        speechSamples = 0
        samplesSinceInterim = 0
        if wasSpeaking {
            onSpeechStateChanged?(false)
        }
    }
}

public final class MacAudioCaptureService: NSObject, SCStreamOutput, SCStreamDelegate {
    private let vadLock = NSLock()
    private let systemVad = VadSegmenter()
    private let micVad = VadSegmenter()

    private var stream: SCStream?
    private var audioEngine: AVAudioEngine?
    private var idleTimer: DispatchSourceTimer?
    private var lastSystemAudioTime = Date()

    public var onUtteranceCaptured: ((TranscriptSpeaker, Data) -> Void)?
    public var onInterimCaptured: ((TranscriptSpeaker, Data) -> Void)?
    public var onLevelUpdated: ((TranscriptSpeaker, Double) -> Void)?
    public var onSpeechStateChanged: ((TranscriptSpeaker, Bool) -> Void)?
    public var onCaptureError: ((String) -> Void)?

    public override init() {
        super.init()

        systemVad.onUtteranceReady = { [weak self] wav in self?.onUtteranceCaptured?(.meeting, wav) }
        systemVad.onInterimReady = { [weak self] wav in self?.onInterimCaptured?(.meeting, wav) }
        systemVad.onAudioLevel = { [weak self] lvl in self?.onLevelUpdated?(.meeting, lvl) }
        systemVad.onSpeechStateChanged = { [weak self] spk in self?.onSpeechStateChanged?(.meeting, spk) }

        micVad.onUtteranceReady = { [weak self] wav in self?.onUtteranceCaptured?(.you, wav) }
        micVad.onInterimReady = { [weak self] wav in self?.onInterimCaptured?(.you, wav) }
        micVad.onAudioLevel = { [weak self] lvl in self?.onLevelUpdated?(.you, lvl) }
        micVad.onSpeechStateChanged = { [weak self] spk in self?.onSpeechStateChanged?(.you, spk) }
    }

    public func updateSettings(_ settings: AppSettings) {
        vadLock.lock()
        defer { vadLock.unlock() }
        for vad in [systemVad, micVad] {
            vad.vadThreshold = settings.vadThreshold
            vad.silenceDurationMs = settings.silenceDurationMs
            vad.maxChunkSeconds = settings.maxChunkSeconds
            vad.emitInterimSnapshots = settings.liveInterimTranscript
        }
    }

    public func flushNow() {
        vadLock.lock()
        systemVad.flush()
        micVad.flush()
        vadLock.unlock()
    }

    public func start(captureSystem: Bool, captureMic: Bool, settings: AppSettings) async {
        updateSettings(settings)

        if captureSystem {
            await startSystemAudioCapture()
        }
        if captureMic {
            startMicrophoneCapture()
        }
        startIdleTimer()
    }

    public func stop() {
        idleTimer?.cancel()
        idleTimer = nil

        if let stream {
            Task { try? await stream.stopCapture() }
            self.stream = nil
        }

        if let audioEngine {
            audioEngine.inputNode.removeTap(onBus: 0)
            audioEngine.stop()
            self.audioEngine = nil
        }

        flushNow()
        onLevelUpdated?(.meeting, 0)
        onLevelUpdated?(.you, 0)
    }

    private func startSystemAudioCapture() async {
        do {
            let content = try await SCShareableContent.excludingDesktopWindows(false, onScreenWindowsOnly: false)
            guard let display = content.displays.first else {
                onCaptureError?("No macOS display found for ScreenCaptureKit audio.")
                return
            }

            let filter = SCContentFilter(display: display, excludingApplications: [], exceptingWindows: [])
            let config = SCStreamConfiguration()
            config.capturesAudio = true
            config.excludesCurrentProcessAudio = true
            config.sampleRate = WavEncoder.targetSampleRate
            config.channelCount = 1
            config.width = 2
            config.height = 2
            config.minimumFrameInterval = CMTime(value: 1, timescale: 2)

            let scStream = SCStream(filter: filter, configuration: config, delegate: self)
            let queue = DispatchQueue(label: "com.owlai.scstream.audio", qos: .userInteractive)
            try scStream.addStreamOutput(self, type: .audio, sampleHandlerQueue: queue)
            try await scStream.startCapture()
            self.stream = scStream
        } catch {
            onCaptureError?("macOS System Audio (ScreenCaptureKit) error: \(error.localizedDescription). Grant Screen Recording permission in System Settings → Privacy & Security.")
        }
    }

    private func startMicrophoneCapture() {
        let engine = AVAudioEngine()
        let input = engine.inputNode
        let format = input.outputFormat(forBus: 0)

        input.installTap(onBus: 0, bufferSize: 1024, format: format) { [weak self] buffer, _ in
            guard let self, let channelData = buffer.floatChannelData else { return }
            let frameCount = Int(buffer.frameLength)
            let channels = Int(format.channelCount)
            guard frameCount > 0, channels > 0 else { return }

            var mono = [Float](repeating: 0, count: frameCount)
            for f in 0..<frameCount {
                var sum: Float = 0
                for c in 0..<channels {
                    sum += channelData[c][f]
                }
                mono[f] = max(-1.0, min(1.0, sum / Float(channels)))
            }

            let pcm16 = WavEncoder.resampleTo16kPcm16(monoFloat: mono, sourceRate: format.sampleRate)
            self.vadLock.lock()
            self.micVad.pushSamples(pcm16)
            self.vadLock.unlock()
        }

        do {
            try engine.start()
            self.audioEngine = engine
        } catch {
            onCaptureError?("Microphone capture error: \(error.localizedDescription)")
        }
    }

    private func startIdleTimer() {
        let timer = DispatchSource.makeTimerSource(queue: DispatchQueue.global(qos: .userInteractive))
        timer.schedule(deadline: .now() + .milliseconds(25), repeating: .milliseconds(25))
        timer.setEventHandler { [weak self] in
            guard let self else { return }
            let elapsed = Date().timeIntervalSince(self.lastSystemAudioTime)
            if elapsed >= 0.025 {
                self.vadLock.lock()
                self.systemVad.pushSilenceMs(25)
                self.vadLock.unlock()
            }
        }
        timer.resume()
        self.idleTimer = timer
    }

    public func stream(_ stream: SCStream, didOutputSampleBuffer sampleBuffer: CMSampleBuffer, of type: SCStreamOutputType) {
        guard type == .audio, sampleBuffer.isValid else { return }
        lastSystemAudioTime = Date()

        guard let formatDesc = CMSampleBufferGetFormatDescription(sampleBuffer),
              let asbdPtr = CMAudioFormatDescriptionGetStreamBasicDescription(formatDesc) else { return }
        let asbd = asbdPtr.pointee

        guard let blockBuffer = CMSampleBufferGetDataBuffer(sampleBuffer) else { return }
        var totalLen = 0
        var dataPtr: UnsafeMutablePointer<Int8>?
        let status = CMBlockBufferGetDataPointer(blockBuffer, atOffset: 0, lengthAtOffsetOut: nil, totalLengthOut: &totalLen, dataPointerOut: &dataPtr)
        guard status == kCMBlockBufferNoErr, let dataPtr, totalLen > 0 else { return }

        let channels = max(1, Int(asbd.mChannelsPerFrame))
        let isFloat = (asbd.mFormatFlags & kAudioFormatFlagIsFloat) != 0
        let bits = Int(asbd.mBitsPerChannel)
        let bytesPerSample = max(1, bits / 8)
        let isNonInterleaved = (asbd.mFormatFlags & kAudioFormatFlagIsNonInterleaved) != 0

        let frameCount: Int = isNonInterleaved
            ? totalLen / bytesPerSample
            : totalLen / (bytesPerSample * channels)
        guard frameCount > 0 else { return }

        var mono = [Float](repeating: 0, count: frameCount)
        let raw = UnsafeRawPointer(dataPtr)

        if isFloat && bits == 32 {
            let floats = raw.assumingMemoryBound(to: Float.self)
            for f in 0..<frameCount {
                if isNonInterleaved {
                    mono[f] = max(-1, min(1, floats[f]))
                } else {
                    var sum: Float = 0
                    for c in 0..<channels { sum += floats[f * channels + c] }
                    mono[f] = max(-1, min(1, sum / Float(channels)))
                }
            }
        } else if !isFloat && bits == 16 {
            let ints = raw.assumingMemoryBound(to: Int16.self)
            for f in 0..<frameCount {
                if isNonInterleaved {
                    mono[f] = Float(ints[f]) / 32768.0
                } else {
                    var sum: Float = 0
                    for c in 0..<channels { sum += Float(ints[f * channels + c]) / 32768.0 }
                    mono[f] = max(-1, min(1, sum / Float(channels)))
                }
            }
        } else {
            return
        }

        let resampled = WavEncoder.resampleTo16kPcm16(monoFloat: mono, sourceRate: asbd.mSampleRate)
        vadLock.lock()
        systemVad.pushSamples(resampled)
        vadLock.unlock()
    }

    public func stream(_ stream: SCStream, didStopWithError error: Error) {
        onCaptureError?("System audio stream stopped: \(error.localizedDescription)")
    }
}

