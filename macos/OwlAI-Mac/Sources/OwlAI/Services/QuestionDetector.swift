import Foundation

public enum QuestionDetector {
    private static let fillerUtterances: Set<String> = [
        "ok", "okay", "yeah", "yes", "no", "nope", "yep", "right", "sure",
        "uh huh", "mm hmm", "hmm", "mhm", "got it", "sounds good", "makes sense",
        "thank you", "thanks", "hi", "hello", "hey", "bye", "goodbye", "cool",
        "great", "awesome", "nice", "alright", "all right", "understood", "you"
    ]

    private static let interrogativePrefixes: [String] = [
        "what ", "whats ", "what's ",
        "how ", "hows ", "how's ", "how come",
        "why ", "whys ", "why's ",
        "when ", "where ", "who ", "which ",
        "can you", "can we", "could you", "could we", "would you", "will you",
        "do you", "did you", "have you", "had you", "are you", "were you",
        "is there", "are there", "is it", "does it", "would that", "could that", "should we",
        "tell me", "tell us", "walk me through", "walk us through",
        "explain ", "describe ", "elaborate ", "introduce ",
        "give me", "give an", "share ", "talk about", "discuss ", "let's discuss", "lets discuss",
        "compare ", "contrast ", "difference between", "pros and cons",
        "design ", "implement ", "build ", "write a", "solve ", "debug ", "fix ", "optimize ",
        "name a", "list ", "define ", "suggest ", "recommend ",
        "thoughts on", "opinion on", "what do you think", "how would you", "what if",
        "suppose ", "imagine ", "let's say", "lets say", "you mentioned"
    ]

    public static func sanitizeTranscript(_ raw: String) -> String {
        let cleaned = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        let upper = cleaned.uppercased()
        if cleaned.isEmpty || upper == "[BLANK_AUDIO]" || upper == "[SILENCE]" || upper == "(SILENCE)" || cleaned == "..." {
            return ""
        }
        return cleaned.replacingOccurrences(of: "\\s+", with: " ", options: .regularExpression)
            .trimmingCharacters(in: .whitespacesAndNewlines)
    }

    public static func isFillerOrNoise(_ text: String) -> Bool {
        let normalized = normalizeForMatch(text)
        if normalized.count < 4 { return true }
        return fillerUtterances.contains(normalized)
    }

    public static func shouldAutoAnswer(speaker: TranscriptSpeaker, text: String, settings: AppSettings) -> Bool {
        guard settings.autoAnswerEnabled, speaker != .system else { return false }

        let allowMic = settings.autoAnswerOnMic || !settings.captureSystemAudio
        if speaker == .you && !allowMic { return false }
        if isFillerOrNoise(text) { return false }

        if settings.autoAnswerMode == .allMeetingSpeech { return true }
        return looksLikeQuestionOrPrompt(text)
    }

    public static func looksLikeQuestionOrPrompt(_ text: String) -> Bool {
        if isFillerOrNoise(text) { return false }
        let trimmed = text.trimmingCharacters(in: .whitespacesAndNewlines)
        if trimmed.hasSuffix("?") { return true }

        let lower = normalizeForMatch(trimmed)
        for prefix in interrogativePrefixes {
            if lower.hasPrefix(prefix) || lower.contains(" \(prefix)") {
                return true
            }
        }

        let words = lower.split(separator: " ")
        return words.count >= 7
    }

    private static func normalizeForMatch(_ input: String) -> String {
        let lower = input.lowercased()
        let stripped = lower.replacingOccurrences(of: "[^\\w\\s']", with: " ", options: .regularExpression)
        return stripped.replacingOccurrences(of: "\\s+", with: " ", options: .regularExpression)
            .trimmingCharacters(in: .whitespacesAndNewlines)
    }
}

