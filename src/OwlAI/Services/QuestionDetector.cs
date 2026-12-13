using System.Text.RegularExpressions;
using OwlAI.Models;

namespace OwlAI.Services;

public static partial class QuestionDetector
{
    private static readonly HashSet<string> FillerUtterances = new(StringComparer.OrdinalIgnoreCase)
    {
        "ok", "okay", "yeah", "yes", "no", "nope", "yep", "right", "sure",
        "uh huh", "mm hmm", "hmm", "mhm", "got it", "sounds good", "makes sense",
        "thank you", "thanks", "hi", "hello", "hey", "bye", "goodbye", "cool",
        "great", "awesome", "nice", "alright", "all right", "understood", "you"
    };

    private static readonly string[] InterrogativePrefixes =
    [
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
    ];

    public static bool IsFillerOrNoise(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return true;
        string normalized = NormalizeForMatch(text);
        if (normalized.Length < 4) return true;
        return FillerUtterances.Contains(normalized);
    }

    public static bool ShouldAutoAnswer(TranscriptSpeaker speaker, string text, AppSettings settings)
    {
        if (!settings.AutoAnswerEnabled) return false;
        if (speaker == TranscriptSpeaker.System) return false;

        // If user is testing solo with only microphone enabled, allow Mic to auto-trigger too.
        bool allowMic = settings.AutoAnswerOnMic || !settings.CaptureSystemAudio;
        if (speaker == TranscriptSpeaker.You && !allowMic)
            return false;

        if (IsFillerOrNoise(text))
            return false;

        if (settings.AutoAnswerMode == AutoAnswerMode.AllMeetingSpeech)
            return true;

        return LooksLikeQuestionOrPrompt(text);
    }

    public static bool LooksLikeQuestionOrPrompt(string text)
    {
        if (IsFillerOrNoise(text)) return false;

        string trimmed = text.Trim();
        if (trimmed.EndsWith('?'))
            return true;

        string lower = NormalizeForMatch(trimmed);
        foreach (string prefix in InterrogativePrefixes)
        {
            if (lower.StartsWith(prefix, StringComparison.Ordinal) ||
                lower.Contains($" {prefix}", StringComparison.Ordinal))
            {
                return true;
            }
        }

        // Substantive meeting statements (>= 7 words) usually carry an actionable topic or question
        // even when speech-to-text omits punctuation.
        int wordCount = lower.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        return wordCount >= 7;
    }

    public static string SanitizeTranscript(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;

        string cleaned = raw.Trim();
        if (cleaned.Equals("[BLANK_AUDIO]", StringComparison.OrdinalIgnoreCase) ||
            cleaned.Equals("[SILENCE]", StringComparison.OrdinalIgnoreCase) ||
            cleaned.Equals("(silence)", StringComparison.OrdinalIgnoreCase) ||
            cleaned.Equals("...", StringComparison.Ordinal))
        {
            return string.Empty;
        }

        return MultiWhitespaceRegex().Replace(cleaned, " ").Trim();
    }

    private static string NormalizeForMatch(string input)
    {
        string lower = input.ToLowerInvariant();
        string stripped = PunctuationRegex().Replace(lower, " ");
        return MultiWhitespaceRegex().Replace(stripped, " ").Trim();
    }

    [GeneratedRegex(@"[^\w\s']")]
    private static partial Regex PunctuationRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiWhitespaceRegex();
}
