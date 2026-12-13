import Foundation

public enum SttProviderType: String, Codable, CaseIterable, Identifiable {
    case gemini = "Gemini"
    case groq = "Groq"
    case openAI = "OpenAI"
    case customWhisper = "CustomWhisper"

    public var id: String { rawValue }
}

public enum LlmProviderType: String, Codable, CaseIterable, Identifiable {
    case gemini = "Gemini"
    case groq = "Groq"
    case openAI = "OpenAI"
    case openRouter = "OpenRouter"
    case customOpenAI = "CustomOpenAI"

    public var id: String { rawValue }
}

public enum AnswerStyle: String, Codable, CaseIterable, Identifiable {
    case conciseBullets = "ConciseBullets"
    case interviewStar = "InterviewStar"
    case technicalDeepDive = "TechnicalDeepDive"
    case codingAndSystemDesign = "CodingAndSystemDesign"
    case meetingCopilot = "MeetingCopilot"

    public var id: String { rawValue }
}

public enum AutoAnswerMode: String, Codable, CaseIterable, Identifiable {
    case smartQuestions = "SmartQuestions"
    case allMeetingSpeech = "AllMeetingSpeech"

    public var id: String { rawValue }
}

public enum ScreenZone: Int, Codable, CaseIterable, Identifiable {
    case free = 0
    case topLeft = 1
    case topCenter = 2
    case topRight = 3
    case bottomLeft = 4
    case bottomCenter = 5
    case bottomRight = 6

    public var id: Int { rawValue }

    public var label: String {
        switch self {
        case .free: return "Free"
        case .topLeft: return "Top Left (1/6)"
        case .topCenter: return "Top Center (2/6)"
        case .topRight: return "Top Right (3/6)"
        case .bottomLeft: return "Bottom Left (4/6)"
        case .bottomCenter: return "Bottom Center (5/6)"
        case .bottomRight: return "Bottom Right (6/6)"
        }
    }
}

public struct AppSettings: Codable {
    public var excludeFromCapture: Bool = true
    public var hideFromDockAndSwitcher: Bool = true
    public var alwaysOnTop: Bool = true
    public var windowOpacity: Double = 0.92
    public var screenZone: ScreenZone = .free

    public var captureSystemAudio: Bool = true
    public var captureMicrophone: Bool = false
    public var vadThreshold: Double = 0.004
    public var silenceDurationMs: Int = 450
    public var maxChunkSeconds: Int = 7
    public var liveInterimTranscript: Bool = true
    public var fastLowLatencyMode: Bool = true

    public var sttProvider: SttProviderType = .gemini
    public var llmProvider: LlmProviderType = .gemini

    public var useManagedCloudAi: Bool = true
    public var cloudServerUrl: String = "http://localhost:4000"
    public var cloudPortalUrl: String = "http://localhost:5173"
    public var cloudAuthToken: String = ""
    public var cloudUserEmail: String = ""
    public var cloudPlanName: String = ""
    public var cloudSubscriptionStatus: String = ""

    public var geminiApiKey: String = ""
    public var geminiSttModel: String = "gemini-2.5-flash"
    public var geminiLlmModel: String = "gemini-2.5-flash"

    public var groqApiKey: String = ""
    public var groqSttModel: String = "whisper-large-v3-turbo"
    public var groqLlmModel: String = "llama-3.3-70b-versatile"

    public var openAiApiKey: String = ""
    public var openAiSttModel: String = "whisper-1"
    public var openAiLlmModel: String = "gpt-4o-mini"

    public var openRouterApiKey: String = ""
    public var openRouterModel: String = "openai/gpt-4o-mini"

    public var customSttUrl: String = "http://localhost:8000/v1"
    public var customSttApiKey: String = ""
    public var customSttModel: String = "whisper-1"

    public var customLlmUrl: String = "http://localhost:11434/v1"
    public var customLlmApiKey: String = ""
    public var customLlmModel: String = "llama3.2"

    public var autoAnswerEnabled: Bool = true
    public var autoAnswerMode: AutoAnswerMode = .smartQuestions
    public var autoAnswerOnMic: Bool = false
    public var autoAnswerCooldownMs: Int = 1500
    public var answerStyle: AnswerStyle = .conciseBullets
    public var meetingLanguage: String = "en"
    public var userContext: String = ""
    public var customSystemPrompt: String = ""

    public init() {}
}

public enum TranscriptSpeaker: String, Codable {
    case meeting = "Meeting"
    case you = "You"
    case system = "System"
}

public final class TranscriptEntry: ObservableObject, Identifiable {
    public let id = UUID()
    public let timestamp = Date()
    public let speaker: TranscriptSpeaker
    @Published public var text: String
    @Published public var isInterim: Bool
    @Published public var isQuestion: Bool

    public init(speaker: TranscriptSpeaker, text: String, isInterim: Bool = false, isQuestion: Bool = false) {
        self.speaker = speaker
        self.text = text
        self.isInterim = isInterim
        self.isQuestion = isQuestion
    }

    public var speakerLabel: String {
        switch speaker {
        case .meeting: return isInterim ? "Meeting (live...)" : "Meeting"
        case .you: return isInterim ? "You (live...)" : "You"
        case .system: return "System"
        }
    }

    public var timeLabel: String {
        let formatter = DateFormatter()
        formatter.dateFormat = "HH:mm:ss"
        return formatter.string(from: timestamp)
    }
}

public final class AiAnswerEntry: ObservableObject, Identifiable {
    public let id = UUID()
    public let timestamp = Date()
    public let questionContext: String
    public let modelName: String
    public let isScreenAnalysis: Bool
    public let capturedScreenPng: Data?

    @Published public var answer: String = ""
    @Published public var isStreaming: Bool = false
    @Published public var elapsedMs: Int = 0
    @Published public var statusBadge: String = "Thinking..."
    @Published public var isCollapsed: Bool = false
    @Published public var isPinned: Bool = false
    @Published public var isRawSelectMode: Bool = false

    public init(
        questionContext: String,
        modelName: String,
        isScreenAnalysis: Bool = false,
        capturedScreenPng: Data? = nil,
        isStreaming: Bool = true,
        statusBadge: String = "Streaming..."
    ) {
        self.questionContext = questionContext
        self.modelName = modelName
        self.isScreenAnalysis = isScreenAnalysis
        self.capturedScreenPng = capturedScreenPng
        self.isStreaming = isStreaming
        self.statusBadge = statusBadge
    }

    public var sourceTag: String { isScreenAnalysis ? "SCREEN" : "AUDIO" }

    public var metaLabel: String {
        if isStreaming { return "\(modelName) · streaming" }
        return "\(modelName) · \(elapsedMs)ms"
    }
}

public final class SettingsStore {
    private let fileURL: URL

    public init(customURL: URL? = nil) {
        if let customURL {
            self.fileURL = customURL
        } else {
            let appSupport = FileManager.default.urls(for: .applicationSupportDirectory, in: .userDomainMask).first!
            self.fileURL = appSupport.appendingPathComponent("OwlAI", isDirectory: true).appendingPathComponent("settings.json")
        }
    }

    public func load() -> AppSettings {
        var settings = AppSettings()
        if let data = try? Data(contentsOf: fileURL),
           let decoded = try? JSONDecoder().decode(AppSettings.self, from: data) {
            settings = decoded
        }
        let env = ProcessInfo.processInfo.environment
        if settings.geminiApiKey.isEmpty { settings.geminiApiKey = env["GEMINI_API_KEY"] ?? "" }
        if settings.groqApiKey.isEmpty { settings.groqApiKey = env["GROQ_API_KEY"] ?? "" }
        if settings.openAiApiKey.isEmpty { settings.openAiApiKey = env["OPENAI_API_KEY"] ?? "" }
        if settings.openRouterApiKey.isEmpty { settings.openRouterApiKey = env["OPENROUTER_API_KEY"] ?? "" }
        return settings
    }

    public func save(_ settings: AppSettings) {
        let dir = fileURL.deletingLastPathComponent()
        try? FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.prettyPrinted, .sortedKeys]
        if let data = try? encoder.encode(settings) {
            try? data.write(to: fileURL)
        }
    }
}

