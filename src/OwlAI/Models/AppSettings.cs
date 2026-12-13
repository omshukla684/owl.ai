namespace OwlAI.Models;

public enum SttProviderType
{
    Gemini,
    Groq,
    OpenAI,
    CustomWhisper
}

public enum LlmProviderType
{
    Gemini,
    Groq,
    OpenAI,
    OpenRouter,
    CustomOpenAI
}

public enum AnswerStyle
{
    ConciseBullets,
    InterviewStar,
    TechnicalDeepDive,
    CodingAndSystemDesign,
    MeetingCopilot
}

public enum AutoAnswerMode
{
    SmartQuestions,
    AllMeetingSpeech
}

public enum ScreenZone
{
    Free = 0,
    TopLeft = 1,
    TopCenter = 2,
    TopRight = 3,
    BottomLeft = 4,
    BottomCenter = 5,
    BottomRight = 6
}

public sealed class AppSettings
{
    // Stealth & Window Behavior
    public bool ExcludeFromCapture { get; set; } = true;
    public bool HideFromTaskbarAndAltTab { get; set; } = true;
    public bool AlwaysOnTop { get; set; } = true;
    public double WindowOpacity { get; set; } = 0.92;
    public double WindowLeft { get; set; } = 80;
    public double WindowTop { get; set; } = 60;
    public double WindowWidth { get; set; } = 820;
    public double WindowHeight { get; set; } = 540;
    public ScreenZone ScreenZone { get; set; } = ScreenZone.Free;

    // Audio & VAD
    public bool CaptureSystemAudio { get; set; } = true;
    public bool CaptureMicrophone { get; set; } = false;
    public double VadThreshold { get; set; } = 0.004;
    public int SilenceDurationMs { get; set; } = 450;
    public int MaxChunkSeconds { get; set; } = 7;
    public bool LiveInterimTranscript { get; set; } = true;
    public bool FastLowLatencyMode { get; set; } = true;

    // Subscription & Managed Cloud AI
    public bool UseManagedCloudAi { get; set; } = true;
    public string CloudServerUrl { get; set; } = "http://localhost:4000";
    public string CloudPortalUrl { get; set; } = "http://localhost:5173";
    public string CloudAuthToken { get; set; } = string.Empty;
    public string CloudUserEmail { get; set; } = string.Empty;
    public string CloudPlanName { get; set; } = string.Empty;
    public string CloudSubscriptionStatus { get; set; } = string.Empty;

    // AI Providers & Keys (when UseManagedCloudAi is false / BYOK)
    public SttProviderType SttProvider { get; set; } = SttProviderType.Gemini;
    public LlmProviderType LlmProvider { get; set; } = LlmProviderType.Gemini;

    public string GeminiApiKey { get; set; } = string.Empty;
    public string GeminiSttModel { get; set; } = "gemini-2.5-flash";
    public string GeminiLlmModel { get; set; } = "gemini-2.5-flash";

    public string GroqApiKey { get; set; } = string.Empty;
    public string GroqSttModel { get; set; } = "whisper-large-v3-turbo";
    public string GroqLlmModel { get; set; } = "llama-3.3-70b-versatile";

    public string OpenAiApiKey { get; set; } = string.Empty;
    public string OpenAiSttModel { get; set; } = "whisper-1";
    public string OpenAiLlmModel { get; set; } = "gpt-4o-mini";

    public string OpenRouterApiKey { get; set; } = string.Empty;
    public string OpenRouterModel { get; set; } = "openai/gpt-4o-mini";

    public string CustomSttUrl { get; set; } = "http://localhost:8000/v1";
    public string CustomSttApiKey { get; set; } = string.Empty;
    public string CustomSttModel { get; set; } = "whisper-1";

    public string CustomLlmUrl { get; set; } = "http://localhost:11434/v1";
    public string CustomLlmApiKey { get; set; } = string.Empty;
    public string CustomLlmModel { get; set; } = "llama3.2";

    // Auto-Answer & Prompt Context
    public bool AutoAnswerEnabled { get; set; } = true;
    public AutoAnswerMode AutoAnswerMode { get; set; } = AutoAnswerMode.SmartQuestions;
    public bool AutoAnswerOnMic { get; set; } = false;
    public int AutoAnswerCooldownMs { get; set; } = 1500;
    public AnswerStyle AnswerStyle { get; set; } = AnswerStyle.ConciseBullets;
    public string MeetingLanguage { get; set; } = "en";
    public string UserContext { get; set; } = string.Empty;
    public string CustomSystemPrompt { get; set; } = string.Empty;
}
