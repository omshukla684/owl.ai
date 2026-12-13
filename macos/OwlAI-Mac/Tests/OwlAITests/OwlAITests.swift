import XCTest
@testable import OwlAI

final class OwlAITests: XCTestCase {
    func testWavEncoderAndResampler() {
        let rate: Double = 48_000
        let frames = 48_000
        let mono = (0..<frames).map { i in
            Float(0.5 * sin(2.0 * Double.pi * 440.0 * Double(i) / rate))
        }
        let pcm16 = WavEncoder.resampleTo16kPcm16(monoFloat: mono, sourceRate: rate)
        XCTAssertEqual(pcm16.count, 16_000)

        let wav = WavEncoder.encodePcm16Mono(pcm16)
        XCTAssertEqual(wav.count, 44 + 32_000)
        XCTAssertEqual(String(data: wav.prefix(4), encoding: .ascii), "RIFF")
    }

    func testVadIdleFlush() {
        let vad = VadSegmenter()
        vad.vadThreshold = 0.004
        vad.silenceDurationMs = 400
        var count = 0
        vad.onUtteranceReady = { _ in count += 1 }

        let speech = (0..<12_800).map { i in
            Int16(8000.0 * sin(2.0 * Double.pi * 300.0 * Double(i) / 16_000.0))
        }
        vad.pushSamples(speech)
        for _ in 0..<25 { vad.pushSilenceMs(20) }
        XCTAssertEqual(count, 1)
    }

    func testSixZoneMacLayout() {
        let frame = NSRect(x: 0, y: 0, width: 1920, height: 1050)
        let topL = ScreenLayoutHelper.calculateZoneFrame(visibleFrame: frame, zone: .topLeft)
        let topR = ScreenLayoutHelper.calculateZoneFrame(visibleFrame: frame, zone: .topRight)
        let botL = ScreenLayoutHelper.calculateZoneFrame(visibleFrame: frame, zone: .bottomLeft)

        XCTAssertLessThan(topL.minX, topR.minX)
        XCTAssertGreaterThan(topL.minY, botL.minY)
    }

    func testQuestionAndBlockParsing() {
        XCTAssertTrue(QuestionDetector.looksLikeQuestionOrPrompt("Tell us about your recent architecture"))
        XCTAssertFalse(QuestionDetector.looksLikeQuestionOrPrompt("Okay"))

        let blocks = AnswerBlockParser.parse("### Plan\n- Use **cache**\n```swift\nprint(1)\n```")
        XCTAssertEqual(blocks.count, 3)
        XCTAssertEqual(blocks[0].kind, .heading)
        XCTAssertEqual(blocks[1].kind, .bullet)
        XCTAssertEqual(blocks[2].kind, .code)
    }
}

