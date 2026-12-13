using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using OwlAI.Models;

namespace OwlAI.Services;

public sealed class AiService
{
    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        PooledConnectionIdleTimeout = TimeSpan.FromMinutes(5),
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate
    })
    {
        Timeout = TimeSpan.FromSeconds(90),
        DefaultRequestVersion = HttpVersion.Version20
    };

    public string GetActiveLlmModelDisplay(AppSettings settings)
    {
        if (settings.UseManagedCloudAi)
        {
            return string.IsNullOrWhiteSpace(settings.CloudPlanName)
                ? "Owl Cloud (Sign in)"
                : $"Owl Cloud ({settings.CloudPlanName})";
        }

        return settings.LlmProvider switch
        {
            LlmProviderType.Gemini => settings.GeminiLlmModel,
            LlmProviderType.Groq => settings.GroqLlmModel,
            LlmProviderType.OpenAI => settings.OpenAiLlmModel,
            LlmProviderType.OpenRouter => settings.OpenRouterModel,
            LlmProviderType.CustomOpenAI => settings.CustomLlmModel,
            _ => "unknown"
        };
    }

    public bool HasSttCredentials(AppSettings settings)
    {
        if (settings.UseManagedCloudAi)
            return !string.IsNullOrWhiteSpace(settings.CloudAuthToken);

        return settings.SttProvider switch
        {
            SttProviderType.Gemini => !string.IsNullOrWhiteSpace(settings.GeminiApiKey),
            SttProviderType.Groq => !string.IsNullOrWhiteSpace(settings.GroqApiKey),
            SttProviderType.OpenAI => !string.IsNullOrWhiteSpace(settings.OpenAiApiKey),
            SttProviderType.CustomWhisper => !string.IsNullOrWhiteSpace(settings.CustomSttUrl),
            _ => false
        };
    }

    public bool HasLlmCredentials(AppSettings settings)
    {
        if (settings.UseManagedCloudAi)
            return !string.IsNullOrWhiteSpace(settings.CloudAuthToken);

        return settings.LlmProvider switch
        {
            LlmProviderType.Gemini => !string.IsNullOrWhiteSpace(settings.GeminiApiKey),
            LlmProviderType.Groq => !string.IsNullOrWhiteSpace(settings.GroqApiKey),
            LlmProviderType.OpenAI => !string.IsNullOrWhiteSpace(settings.OpenAiApiKey),
            LlmProviderType.OpenRouter => !string.IsNullOrWhiteSpace(settings.OpenRouterApiKey),
            LlmProviderType.CustomOpenAI => !string.IsNullOrWhiteSpace(settings.CustomLlmUrl),
            _ => false
        };
    }

    public async Task<string> TranscribeAsync(byte[] wavBytes, AppSettings settings, CancellationToken ct)
    {
        if (wavBytes.Length <= 44) return string.Empty;

        if (settings.UseManagedCloudAi)
        {
            string cloudRaw = await TranscribeWithCloudAsync(wavBytes, settings, ct);
            return QuestionDetector.SanitizeTranscript(cloudRaw);
        }

        string raw = settings.SttProvider switch
        {
            SttProviderType.Gemini => await TranscribeWithGeminiAsync(wavBytes, settings, ct),
            SttProviderType.Groq => await TranscribeWithWhisperEndpointAsync(
                "https://api.groq.com/openai/v1/audio/transcriptions",
                settings.GroqApiKey,
                settings.GroqSttModel,
                settings.MeetingLanguage,
                wavBytes,
                ct),
            SttProviderType.OpenAI => await TranscribeWithWhisperEndpointAsync(
                "https://api.openai.com/v1/audio/transcriptions",
                settings.OpenAiApiKey,
                settings.OpenAiSttModel,
                settings.MeetingLanguage,
                wavBytes,
                ct),
            SttProviderType.CustomWhisper => await TranscribeWithWhisperEndpointAsync(
                $"{settings.CustomSttUrl.TrimEnd('/')}/audio/transcriptions",
                settings.CustomSttApiKey,
                settings.CustomSttModel,
                settings.MeetingLanguage,
                wavBytes,
                ct),
            _ => string.Empty
        };

        return QuestionDetector.SanitizeTranscript(raw);
    }

    public async Task StreamAnswerAsync(
        IReadOnlyList<TranscriptEntry> recentTranscript,
        string? explicitPrompt,
        string? followUpInstruction,
        AppSettings settings,
        Action<string> onDelta,
        CancellationToken ct)
    {
        string systemPrompt = BuildSystemPrompt(settings, followUpInstruction);
        string userPrompt = BuildUserPrompt(recentTranscript, explicitPrompt, followUpInstruction);

        if (settings.UseManagedCloudAi)
        {
            await StreamCloudSseAsync(
                $"{settings.CloudServerUrl.TrimEnd('/')}/api/ai/answer",
                settings.CloudAuthToken,
                new { systemPrompt, userPrompt, fastMode = settings.FastLowLatencyMode },
                onDelta,
                ct);
            return;
        }

        switch (settings.LlmProvider)
        {
            case LlmProviderType.Gemini:
                await StreamGeminiAsync(systemPrompt, userPrompt, null, settings, onDelta, ct);
                break;
            case LlmProviderType.Groq:
                await StreamOpenAiCompatibleAsync(
                    "https://api.groq.com/openai/v1/chat/completions",
                    settings.GroqApiKey,
                    settings.GroqLlmModel,
                    systemPrompt,
                    userPrompt,
                    null,
                    onDelta,
                    ct);
                break;
            case LlmProviderType.OpenAI:
                await StreamOpenAiCompatibleAsync(
                    "https://api.openai.com/v1/chat/completions",
                    settings.OpenAiApiKey,
                    settings.OpenAiLlmModel,
                    systemPrompt,
                    userPrompt,
                    null,
                    onDelta,
                    ct);
                break;
            case LlmProviderType.OpenRouter:
                await StreamOpenAiCompatibleAsync(
                    "https://openrouter.ai/api/v1/chat/completions",
                    settings.OpenRouterApiKey,
                    settings.OpenRouterModel,
                    systemPrompt,
                    userPrompt,
                    null,
                    onDelta,
                    ct);
                break;
            case LlmProviderType.CustomOpenAI:
                await StreamOpenAiCompatibleAsync(
                    $"{settings.CustomLlmUrl.TrimEnd('/')}/chat/completions",
                    settings.CustomLlmApiKey,
                    settings.CustomLlmModel,
                    systemPrompt,
                    userPrompt,
                    null,
                    onDelta,
                    ct);
                break;
        }
    }

    public async Task StreamScreenAnalysisAsync(
        byte[] pngBytes,
        IReadOnlyList<TranscriptEntry> recentTranscript,
        string? customInstruction,
        AppSettings settings,
        Action<string> onDelta,
        CancellationToken ct)
    {
        if (pngBytes.Length == 0)
            throw new InvalidOperationException("Captured screen image is empty.");

        string systemPrompt = BuildSystemPrompt(settings, customInstruction) +
            "\nYou are analyzing a live screenshot of the user's screen. " +
            "Identify any coding challenge, error, quiz/question, system design diagram, or document shown on screen and provide an accurate, directly usable answer. " +
            "If it is a coding problem, give the optimal approach, time/space complexity, and complete clean code in a fenced code block.";

        string userPrompt = BuildScreenUserPrompt(recentTranscript, customInstruction);

        if (settings.UseManagedCloudAi)
        {
            await StreamCloudSseAsync(
                $"{settings.CloudServerUrl.TrimEnd('/')}/api/ai/analyze-screen",
                settings.CloudAuthToken,
                new
                {
                    systemPrompt,
                    userPrompt,
                    imageBase64 = Convert.ToBase64String(pngBytes),
                    fastMode = settings.FastLowLatencyMode
                },
                onDelta,
                ct);
            return;
        }

        switch (settings.LlmProvider)
        {
            case LlmProviderType.Gemini:
                await StreamGeminiAsync(systemPrompt, userPrompt, pngBytes, settings, onDelta, ct);
                break;
            case LlmProviderType.Groq:
                await StreamOpenAiCompatibleAsync(
                    "https://api.groq.com/openai/v1/chat/completions",
                    settings.GroqApiKey,
                    settings.GroqLlmModel,
                    systemPrompt,
                    userPrompt,
                    pngBytes,
                    onDelta,
                    ct);
                break;
            case LlmProviderType.OpenAI:
                await StreamOpenAiCompatibleAsync(
                    "https://api.openai.com/v1/chat/completions",
                    settings.OpenAiApiKey,
                    settings.OpenAiLlmModel,
                    systemPrompt,
                    userPrompt,
                    pngBytes,
                    onDelta,
                    ct);
                break;
            case LlmProviderType.OpenRouter:
                await StreamOpenAiCompatibleAsync(
                    "https://openrouter.ai/api/v1/chat/completions",
                    settings.OpenRouterApiKey,
                    settings.OpenRouterModel,
                    systemPrompt,
                    userPrompt,
                    pngBytes,
                    onDelta,
                    ct);
                break;
            case LlmProviderType.CustomOpenAI:
                await StreamOpenAiCompatibleAsync(
                    $"{settings.CustomLlmUrl.TrimEnd('/')}/chat/completions",
                    settings.CustomLlmApiKey,
                    settings.CustomLlmModel,
                    systemPrompt,
                    userPrompt,
                    pngBytes,
                    onDelta,
                    ct);
                break;
        }
    }

    internal static string BuildScreenUserPrompt(IReadOnlyList<TranscriptEntry> recentTranscript, string? customInstruction)
    {
        var sb = new StringBuilder();
        if (recentTranscript.Count > 0)
        {
            sb.AppendLine("Recent meeting context:");
            int start = Math.Max(0, recentTranscript.Count - 6);
            for (int i = start; i < recentTranscript.Count; i++)
            {
                var entry = recentTranscript[i];
                sb.AppendLine($"[{entry.TimeLabel}] {entry.SpeakerLabel}: {entry.Text}");
            }
            sb.AppendLine();
        }

        sb.AppendLine(string.IsNullOrWhiteSpace(customInstruction)
            ? "Analyze what is visible on the attached screen screenshot and provide the best answer/solution."
            : $"Analyze the attached screen screenshot with this focus: {customInstruction.Trim()}");

        return sb.ToString().Trim();
    }

    public async Task<string> TestConnectionAsync(AppSettings settings, CancellationToken ct)
    {
        var buffer = new StringBuilder();
        await StreamAnswerAsync(
            [],
            "Reply with exactly: Owl AI connected and ready.",
            null,
            settings,
            delta => buffer.Append(delta),
            ct);
        return buffer.ToString().Trim();
    }

    internal static string BuildSystemPrompt(AppSettings settings, string? followUpInstruction)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You are Owl AI, a real-time stealth meeting and interview copilot.");
        sb.AppendLine("Your output is displayed in a compact live overlay during a live call, so clarity and speed of reading are critical.");

        string styleInstruction = settings.AnswerStyle switch
        {
            AnswerStyle.ConciseBullets =>
                "Format: Start with a 1-sentence direct answer, followed by 3-5 crisp bullet points the user can read aloud naturally. Keep under 140 words unless code is needed.",
            AnswerStyle.InterviewStar =>
                "Format: Structure behavioral answers using STAR (Situation, Task, Action, Result) with concise bullet points and measurable impact. Sound natural and first-person.",
            AnswerStyle.TechnicalDeepDive =>
                "Format: Give a clear architectural summary, trade-offs, edge cases, and concrete implementation details with short bullet points.",
            AnswerStyle.CodingAndSystemDesign =>
                "Format: Provide the optimal approach + time/space complexity first, then clean code or system components + bottlenecks.",
            AnswerStyle.MeetingCopilot =>
                "Format: Summarize key intent, recommended talking points, any risks/objections, and a suggested next question or reply.",
            _ => "Format: Direct answer followed by concise bullet points."
        };
        sb.AppendLine(styleInstruction);

        if (!string.IsNullOrWhiteSpace(settings.UserContext))
        {
            sb.AppendLine();
            sb.AppendLine("User background / resume / meeting context (tailor answers to this):");
            sb.AppendLine(settings.UserContext.Trim());
        }

        if (!string.IsNullOrWhiteSpace(settings.CustomSystemPrompt))
        {
            sb.AppendLine();
            sb.AppendLine("Additional user instructions:");
            sb.AppendLine(settings.CustomSystemPrompt.Trim());
        }

        if (!string.IsNullOrWhiteSpace(followUpInstruction))
        {
            sb.AppendLine();
            sb.AppendLine($"Refinement requested: {followUpInstruction}");
        }

        return sb.ToString().Trim();
    }

    internal static string BuildUserPrompt(
        IReadOnlyList<TranscriptEntry> recentTranscript,
        string? explicitPrompt,
        string? followUpInstruction)
    {
        var sb = new StringBuilder();

        if (recentTranscript.Count > 0)
        {
            sb.AppendLine("Recent live meeting transcript (newest at bottom):");
            int start = Math.Max(0, recentTranscript.Count - 14);
            for (int i = start; i < recentTranscript.Count; i++)
            {
                var entry = recentTranscript[i];
                sb.AppendLine($"[{entry.TimeLabel}] {entry.SpeakerLabel}: {entry.Text}");
            }
            sb.AppendLine();
        }

        if (!string.IsNullOrWhiteSpace(explicitPrompt))
        {
            sb.AppendLine($"Target prompt / question to answer:\n{explicitPrompt.Trim()}");
        }
        else if (!string.IsNullOrWhiteSpace(followUpInstruction))
        {
            sb.AppendLine($"Based on the meeting transcript above, apply this instruction: {followUpInstruction}");
        }
        else
        {
            sb.AppendLine("Answer the latest question or topic raised by the [Meeting] speaker above so the user can respond immediately.");
        }

        return sb.ToString().Trim();
    }

    internal static object BuildGeminiGenerationConfig(string model, double temperature, int maxOutputTokens, bool disableThinking)
    {
        bool supportsZeroBudget = model.Contains("2.5-flash", StringComparison.OrdinalIgnoreCase);
        if (disableThinking && supportsZeroBudget)
        {
            return new
            {
                temperature,
                maxOutputTokens,
                thinkingConfig = new { thinkingBudget = 0 }
            };
        }

        return new
        {
            temperature,
            maxOutputTokens
        };
    }

    private static async Task<string> TranscribeWithGeminiAsync(byte[] wavBytes, AppSettings settings, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.GeminiApiKey))
            throw new InvalidOperationException("Gemini API key is missing.");

        string url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(settings.GeminiSttModel)}:generateContent?key={Uri.EscapeDataString(settings.GeminiApiKey)}";

        var payload = new
        {
            contents = new[]
            {
                new
                {
                    parts = new object[]
                    {
                        new
                        {
                            text = $"Transcribe speech verbatim (lang: {settings.MeetingLanguage}). Output ONLY spoken words; empty if silence/noise."
                        },
                        new
                        {
                            inline_data = new
                            {
                                mime_type = "audio/wav",
                                data = Convert.ToBase64String(wavBytes)
                            }
                        }
                    }
                }
            },
            generationConfig = BuildGeminiGenerationConfig(settings.GeminiSttModel, 0.0, 256, disableThinking: true)
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

        using var resp = await Http.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Gemini STT ({(int)resp.StatusCode}): {ExtractErrorMessage(body)}");
        }

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0)
        {
            var candidate = candidates[0];
            if (candidate.TryGetProperty("content", out var content) &&
                content.TryGetProperty("parts", out var parts))
            {
                var sb = new StringBuilder();
                foreach (var part in parts.EnumerateArray())
                {
                    if (part.TryGetProperty("text", out var textEl))
                        sb.Append(textEl.GetString());
                }
                return sb.ToString();
            }
        }

        return string.Empty;
    }

    private static async Task<string> TranscribeWithWhisperEndpointAsync(
        string endpointUrl,
        string apiKey,
        string model,
        string language,
        byte[] wavBytes,
        CancellationToken ct)
    {
        using var form = new MultipartFormDataContent();
        var fileContent = new ByteArrayContent(wavBytes);
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
        form.Add(fileContent, "file", "meeting.wav");
        form.Add(new StringContent(model), "model");
        if (!string.IsNullOrWhiteSpace(language))
        {
            form.Add(new StringContent(language), "language");
        }

        using var req = new HttpRequestMessage(HttpMethod.Post, endpointUrl)
        {
            Content = form
        };

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        using var resp = await Http.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"STT ({(int)resp.StatusCode}): {ExtractErrorMessage(body)}");
        }

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.TryGetProperty("text", out var textEl)
            ? textEl.GetString() ?? string.Empty
            : string.Empty;
    }

    private static async Task StreamGeminiAsync(
        string systemPrompt,
        string userPrompt,
        byte[]? imagePngBytes,
        AppSettings settings,
        Action<string> onDelta,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.GeminiApiKey))
            throw new InvalidOperationException("Gemini API key is missing.");

        string url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(settings.GeminiLlmModel)}:streamGenerateContent?alt=sse&key={Uri.EscapeDataString(settings.GeminiApiKey)}";

        object[] requestParts = imagePngBytes is { Length: > 0 }
            ?
            [
                new { text = userPrompt },
                new { inline_data = new { mime_type = "image/png", data = Convert.ToBase64String(imagePngBytes) } }
            ]
            : [new { text = userPrompt }];

        var payload = new
        {
            system_instruction = new
            {
                parts = new[] { new { text = systemPrompt } }
            },
            contents = new[]
            {
                new
                {
                    role = "user",
                    parts = requestParts
                }
            },
            generationConfig = BuildGeminiGenerationConfig(
                settings.GeminiLlmModel,
                0.3,
                1400,
                disableThinking: settings.FastLowLatencyMode)
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode)
        {
            string err = await resp.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"Gemini LLM ({(int)resp.StatusCode}): {ExtractErrorMessage(err)}");
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        while (!ct.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(ct);
            if (line is null) break;
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

            string json = line["data:".Length..].Trim();
            if (string.IsNullOrEmpty(json) || json == "[DONE]") continue;

            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("candidates", out var candidates) && candidates.GetArrayLength() > 0)
            {
                var first = candidates[0];
                if (first.TryGetProperty("content", out var content) &&
                    content.TryGetProperty("parts", out var parts))
                {
                    foreach (var part in parts.EnumerateArray())
                    {
                        if (part.TryGetProperty("text", out var textEl))
                        {
                            string? delta = textEl.GetString();
                            if (!string.IsNullOrEmpty(delta))
                                onDelta(delta);
                        }
                    }
                }
            }
        }
    }

    private static async Task StreamOpenAiCompatibleAsync(
        string endpointUrl,
        string apiKey,
        string model,
        string systemPrompt,
        string userPrompt,
        byte[]? imagePngBytes,
        Action<string> onDelta,
        CancellationToken ct)
    {
        object userContent = imagePngBytes is { Length: > 0 }
            ? new object[]
            {
                new { type = "text", text = userPrompt },
                new { type = "image_url", image_url = new { url = $"data:image/png;base64,{Convert.ToBase64String(imagePngBytes)}" } }
            }
            : userPrompt;

        var payload = new
        {
            model,
            stream = true,
            temperature = 0.3,
            max_tokens = 1400,
            messages = new object[]
            {
                new { role = "system", content = systemPrompt },
                new { role = "user", content = userContent }
            }
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, endpointUrl)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        }

        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode)
        {
            string err = await resp.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"LLM ({(int)resp.StatusCode}): {ExtractErrorMessage(err)}");
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        while (!ct.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(ct);
            if (line is null) break;
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

            string json = line["data:".Length..].Trim();
            if (string.IsNullOrEmpty(json) || json == "[DONE]") continue;

            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("choices", out var choices) && choices.GetArrayLength() > 0)
            {
                var choice = choices[0];
                if (choice.TryGetProperty("delta", out var deltaObj) &&
                    deltaObj.TryGetProperty("content", out var contentEl))
                {
                    string? delta = contentEl.GetString();
                    if (!string.IsNullOrEmpty(delta))
                        onDelta(delta);
                }
            }
        }
    }

    private static string ExtractErrorMessage(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error", out var err))
            {
                if (err.ValueKind == JsonValueKind.Object && err.TryGetProperty("message", out var msg))
                    return msg.GetString() ?? body;
                if (err.ValueKind == JsonValueKind.String)
                    return err.GetString() ?? body;
            }
        }
        catch
        {
        }

        return body.Length > 240 ? body[..240] : body;
    }

    private static async Task<string> TranscribeWithCloudAsync(byte[] wavBytes, AppSettings settings, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(settings.CloudAuthToken))
            throw new InvalidOperationException("Please sign in to your Owl AI account in Settings -> Account & Subscription.");

        string url = $"{settings.CloudServerUrl.TrimEnd('/')}/api/ai/transcribe";
        var payload = new
        {
            audioBase64 = Convert.ToBase64String(wavBytes),
            language = settings.MeetingLanguage
        };

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.CloudAuthToken);

        using var resp = await Http.SendAsync(req, ct);
        string body = await resp.Content.ReadAsStringAsync(ct);
        if (!resp.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Owl Cloud ({(int)resp.StatusCode}): {ExtractErrorMessage(body)}");
        }

        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.TryGetProperty("text", out var textEl)
            ? textEl.GetString() ?? string.Empty
            : string.Empty;
    }

    private static async Task StreamCloudSseAsync(
        string endpointUrl,
        string token,
        object payload,
        Action<string> onDelta,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(token))
            throw new InvalidOperationException("Please sign in to your Owl AI account in Settings -> Account & Subscription.");

        using var req = new HttpRequestMessage(HttpMethod.Post, endpointUrl)
        {
            Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode)
        {
            string err = await resp.Content.ReadAsStringAsync(ct);
            throw new HttpRequestException($"Owl Cloud ({(int)resp.StatusCode}): {ExtractErrorMessage(err)}");
        }

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream);

        while (!ct.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(ct);
            if (line is null) break;
            if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;

            string json = line["data:".Length..].Trim();
            if (string.IsNullOrEmpty(json) || json == "[DONE]") continue;

            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("error", out var errEl))
            {
                throw new InvalidOperationException(errEl.GetString() ?? "Owl Cloud error");
            }
            if (doc.RootElement.TryGetProperty("delta", out var deltaEl))
            {
                string? delta = deltaEl.GetString();
                if (!string.IsNullOrEmpty(delta))
                    onDelta(delta);
            }
        }
    }
}

