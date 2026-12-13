import Foundation

public final class AiService {
    private let session: URLSession

    public init() {
        let cfg = URLSessionConfiguration.default
        cfg.timeoutIntervalForRequest = 90
        cfg.timeoutIntervalForResource = 120
        cfg.httpMaximumConnectionsPerHost = 4
        self.session = URLSession(configuration: cfg)
    }

    public func activeModelDisplay(_ settings: AppSettings) -> String {
        if settings.useManagedCloudAi {
            return settings.cloudPlanName.isEmpty ? "Owl Cloud (Sign in)" : "Owl Cloud (\(settings.cloudPlanName))"
        }
        switch settings.llmProvider {
        case .gemini: return settings.geminiLlmModel
        case .groq: return settings.groqLlmModel
        case .openAI: return settings.openAiLlmModel
        case .openRouter: return settings.openRouterModel
        case .customOpenAI: return settings.customLlmModel
        }
    }

    public func hasSttCredentials(_ settings: AppSettings) -> Bool {
        if settings.useManagedCloudAi { return !settings.cloudAuthToken.isEmpty }
        switch settings.sttProvider {
        case .gemini: return !settings.geminiApiKey.isEmpty
        case .groq: return !settings.groqApiKey.isEmpty
        case .openAI: return !settings.openAiApiKey.isEmpty
        case .customWhisper: return !settings.customSttUrl.isEmpty
        }
    }

    public func hasLlmCredentials(_ settings: AppSettings) -> Bool {
        if settings.useManagedCloudAi { return !settings.cloudAuthToken.isEmpty }
        switch settings.llmProvider {
        case .gemini: return !settings.geminiApiKey.isEmpty
        case .groq: return !settings.groqApiKey.isEmpty
        case .openAI: return !settings.openAiApiKey.isEmpty
        case .openRouter: return !settings.openRouterApiKey.isEmpty
        case .customOpenAI: return !settings.customLlmUrl.isEmpty
        }
    }

    public func transcribe(wavData: Data, settings: AppSettings) async throws -> String {
        guard wavData.count > 44 else { return "" }
        if settings.useManagedCloudAi {
            let raw = try await transcribeWithCloud(wavData: wavData, settings: settings)
            return QuestionDetector.sanitizeTranscript(raw)
        }
        let raw: String
        switch settings.sttProvider {
        case .gemini:
            raw = try await transcribeWithGemini(wavData: wavData, settings: settings)
        case .groq:
            raw = try await transcribeWithWhisper(
                endpoint: "https://api.groq.com/openai/v1/audio/transcriptions",
                apiKey: settings.groqApiKey,
                model: settings.groqSttModel,
                language: settings.meetingLanguage,
                wavData: wavData
            )
        case .openAI:
            raw = try await transcribeWithWhisper(
                endpoint: "https://api.openai.com/v1/audio/transcriptions",
                apiKey: settings.openAiApiKey,
                model: settings.openAiSttModel,
                language: settings.meetingLanguage,
                wavData: wavData
            )
        case .customWhisper:
            raw = try await transcribeWithWhisper(
                endpoint: "\(settings.customSttUrl.trimmingCharacters(in: CharacterSet(charactersIn: "/")))/audio/transcriptions",
                apiKey: settings.customSttApiKey,
                model: settings.customSttModel,
                language: settings.meetingLanguage,
                wavData: wavData
            )
        }
        return QuestionDetector.sanitizeTranscript(raw)
    }

    public func streamAnswer(
        recentTranscript: [TranscriptEntry],
        explicitPrompt: String?,
        followUpInstruction: String?,
        settings: AppSettings,
        onDelta: @escaping @Sendable (String) -> Void
    ) async throws {
        let sys = buildSystemPrompt(settings: settings, followUp: followUpInstruction)
        let usr = buildUserPrompt(recentTranscript: recentTranscript, explicitPrompt: explicitPrompt, followUp: followUpInstruction)
        try await dispatchLlmStream(systemPrompt: sys, userPrompt: usr, pngData: nil, settings: settings, onDelta: onDelta)
    }

    public func streamScreenAnalysis(
        pngData: Data,
        recentTranscript: [TranscriptEntry],
        customInstruction: String?,
        settings: AppSettings,
        onDelta: @escaping @Sendable (String) -> Void
    ) async throws {
        let sys = buildSystemPrompt(settings: settings, followUp: customInstruction) +
            "\nYou are analyzing a live screenshot of the user's macOS screen. Identify any coding challenge, quiz, diagram, error, or question visible and provide a clear, actionable answer."
        let usr = buildScreenPrompt(recentTranscript: recentTranscript, customInstruction: customInstruction)
        try await dispatchLlmStream(systemPrompt: sys, userPrompt: usr, pngData: pngData, settings: settings, onDelta: onDelta)
    }

    public func testConnection(_ settings: AppSettings) async throws -> String {
        var acc = ""
        try await streamAnswer(
            recentTranscript: [],
            explicitPrompt: "Reply with exactly: Owl AI connected and ready.",
            followUpInstruction: nil,
            settings: settings,
            onDelta: { acc += $0 }
        )
        return acc.trimmingCharacters(in: .whitespacesAndNewlines)
    }

    public func buildSystemPrompt(settings: AppSettings, followUp: String?) -> String {
        var lines: [String] = [
            "You are Owl AI, a real-time stealth meeting and interview copilot.",
            "Keep answers scannable, concise, and easy to read during a live call."
        ]

        switch settings.answerStyle {
        case .conciseBullets:
            lines.append("Format: Start with a 1-sentence direct answer, followed by 3-5 crisp bullet points.")
        case .interviewStar:
            lines.append("Format: Structure behavioral answers using STAR (Situation, Task, Action, Result) with concise bullets.")
        case .technicalDeepDive:
            lines.append("Format: Provide architecture summary, trade-offs, edge cases, and concrete details.")
        case .codingAndSystemDesign:
            lines.append("Format: Give optimal approach + time/space complexity first, then clean code in a fenced code block.")
        case .meetingCopilot:
            lines.append("Format: Summarize intent, recommended talking points, and suggested next response.")
        }

        if !settings.userContext.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            lines.append("\nUser background / resume / meeting context:\n\(settings.userContext.trimmingCharacters(in: .whitespacesAndNewlines))")
        }
        if !settings.customSystemPrompt.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            lines.append("\nAdditional instructions:\n\(settings.customSystemPrompt.trimmingCharacters(in: .whitespacesAndNewlines))")
        }
        if let followUp, !followUp.isEmpty {
            lines.append("\nRefinement requested: \(followUp)")
        }
        return lines.joined(separator: "\n")
    }

    private func buildUserPrompt(recentTranscript: [TranscriptEntry], explicitPrompt: String?, followUp: String?) -> String {
        var parts: [String] = []
        if !recentTranscript.isEmpty {
            let slice = recentTranscript.suffix(14).map { "[\($0.timeLabel)] \($0.speakerLabel): \($0.text)" }.joined(separator: "\n")
            parts.append("Recent live meeting transcript:\n\(slice)")
        }
        if let explicitPrompt, !explicitPrompt.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            parts.append("Target prompt / question:\n\(explicitPrompt.trimmingCharacters(in: .whitespacesAndNewlines))")
        } else if let followUp, !followUp.isEmpty {
            parts.append("Apply this instruction to the meeting context above: \(followUp)")
        } else {
            parts.append("Answer the latest question or topic raised by [Meeting] above.")
        }
        return parts.joined(separator: "\n\n")
    }

    private func buildScreenPrompt(recentTranscript: [TranscriptEntry], customInstruction: String?) -> String {
        var parts: [String] = []
        if !recentTranscript.isEmpty {
            let slice = recentTranscript.suffix(6).map { "[\($0.timeLabel)] \($0.speakerLabel): \($0.text)" }.joined(separator: "\n")
            parts.append("Recent meeting context:\n\(slice)")
        }
        if let customInstruction, !customInstruction.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty {
            parts.append("Analyze the attached screen screenshot with focus: \(customInstruction)")
        } else {
            parts.append("Analyze what is visible on the attached screen screenshot and provide the best solution/answer.")
        }
        return parts.joined(separator: "\n\n")
    }

    private func dispatchLlmStream(
        systemPrompt: String,
        userPrompt: String,
        pngData: Data?,
        settings: AppSettings,
        onDelta: @escaping @Sendable (String) -> Void
    ) async throws {
        if settings.useManagedCloudAi {
            let base = settings.cloudServerUrl.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
            if let pngData, !pngData.isEmpty {
                try await streamCloudSse(
                    endpoint: "\(base)/api/ai/analyze-screen",
                    token: settings.cloudAuthToken,
                    payload: [
                        "systemPrompt": systemPrompt,
                        "userPrompt": userPrompt,
                        "imageBase64": pngData.base64EncodedString(),
                        "fastMode": settings.fastLowLatencyMode
                    ],
                    onDelta: onDelta
                )
            } else {
                try await streamCloudSse(
                    endpoint: "\(base)/api/ai/answer",
                    token: settings.cloudAuthToken,
                    payload: [
                        "systemPrompt": systemPrompt,
                        "userPrompt": userPrompt,
                        "fastMode": settings.fastLowLatencyMode
                    ],
                    onDelta: onDelta
                )
            }
            return
        }

        switch settings.llmProvider {
        case .gemini:
            try await streamGemini(systemPrompt: systemPrompt, userPrompt: userPrompt, pngData: pngData, settings: settings, onDelta: onDelta)
        case .groq:
            try await streamOpenAICompatible(
                endpoint: "https://api.groq.com/openai/v1/chat/completions",
                apiKey: settings.groqApiKey,
                model: settings.groqLlmModel,
                systemPrompt: systemPrompt,
                userPrompt: userPrompt,
                pngData: pngData,
                onDelta: onDelta
            )
        case .openAI:
            try await streamOpenAICompatible(
                endpoint: "https://api.openai.com/v1/chat/completions",
                apiKey: settings.openAiApiKey,
                model: settings.openAiLlmModel,
                systemPrompt: systemPrompt,
                userPrompt: userPrompt,
                pngData: pngData,
                onDelta: onDelta
            )
        case .openRouter:
            try await streamOpenAICompatible(
                endpoint: "https://openrouter.ai/api/v1/chat/completions",
                apiKey: settings.openRouterApiKey,
                model: settings.openRouterModel,
                systemPrompt: systemPrompt,
                userPrompt: userPrompt,
                pngData: pngData,
                onDelta: onDelta
            )
        case .customOpenAI:
            try await streamOpenAICompatible(
                endpoint: "\(settings.customLlmUrl.trimmingCharacters(in: CharacterSet(charactersIn: "/")))/chat/completions",
                apiKey: settings.customLlmApiKey,
                model: settings.customLlmModel,
                systemPrompt: systemPrompt,
                userPrompt: userPrompt,
                pngData: pngData,
                onDelta: onDelta
            )
        }
    }

    private func geminiGenerationConfig(model: String, temperature: Double, maxTokens: Int, disableThinking: Bool) -> [String: Any] {
        var cfg: [String: Any] = [
            "temperature": temperature,
            "maxOutputTokens": maxTokens
        ]
        if disableThinking && model.lowercased().contains("2.5-flash") {
            cfg["thinkingConfig"] = ["thinkingBudget": 0]
        }
        return cfg
    }

    private func transcribeWithGemini(wavData: Data, settings: AppSettings) async throws -> String {
        guard !settings.geminiApiKey.isEmpty else { throw apiError("Gemini API key is missing.") }
        let model = settings.geminiSttModel.addingPercentEncoding(withAllowedCharacters: .urlPathAllowed) ?? settings.geminiSttModel
        let key = settings.geminiApiKey.addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed) ?? settings.geminiApiKey
        let url = URL(string: "https://generativelanguage.googleapis.com/v1beta/models/\(model):generateContent?key=\(key)")!

        let body: [String: Any] = [
            "contents": [[
                "parts": [
                    ["text": "Transcribe speech verbatim (lang: \(settings.meetingLanguage)). Output ONLY spoken words; empty if silence/noise."],
                    ["inline_data": ["mime_type": "audio/wav", "data": wavData.base64EncodedString()]]
                ]
            ]],
            "generationConfig": geminiGenerationConfig(model: settings.geminiSttModel, temperature: 0.0, maxTokens: 256, disableThinking: true)
        ]

        var req = URLRequest(url: url)
        req.httpMethod = "POST"
        req.setValue("application/json", forHTTPHeaderField: "Content-Type")
        req.httpBody = try JSONSerialization.data(withJSONObject: body)

        let (data, resp) = try await session.data(for: req)
        try validateHttp(resp: resp, data: data)

        guard let json = try JSONSerialization.jsonObject(with: data) as? [String: Any],
              let candidates = json["candidates"] as? [[String: Any]],
              let first = candidates.first,
              let content = first["content"] as? [String: Any],
              let parts = content["parts"] as? [[String: Any]] else {
            return ""
        }
        return parts.compactMap { $0["text"] as? String }.joined()
    }

    private func transcribeWithWhisper(endpoint: String, apiKey: String, model: String, language: String, wavData: Data) async throws -> String {
        guard let url = URL(string: endpoint) else { throw apiError("Invalid STT URL.") }
        let boundary = "Boundary-\(UUID().uuidString)"
        var body = Data()

        func addField(_ name: String, _ value: String) {
            body.append("--\(boundary)\r\n".data(using: .utf8)!)
            body.append("Content-Disposition: form-data; name=\"\(name)\"\r\n\r\n".data(using: .utf8)!)
            body.append("\(value)\r\n".data(using: .utf8)!)
        }

        body.append("--\(boundary)\r\n".data(using: .utf8)!)
        body.append("Content-Disposition: form-data; name=\"file\"; filename=\"meeting.wav\"\r\n".data(using: .utf8)!)
        body.append("Content-Type: audio/wav\r\n\r\n".data(using: .utf8)!)
        body.append(wavData)
        body.append("\r\n".data(using: .utf8)!)
        addField("model", model)
        if !language.isEmpty { addField("language", language) }
        body.append("--\(boundary)--\r\n".data(using: .utf8)!)

        var req = URLRequest(url: url)
        req.httpMethod = "POST"
        req.setValue("multipart/form-data; boundary=\(boundary)", forHTTPHeaderField: "Content-Type")
        if !apiKey.isEmpty { req.setValue("Bearer \(apiKey)", forHTTPHeaderField: "Authorization") }
        req.httpBody = body

        let (data, resp) = try await session.data(for: req)
        try validateHttp(resp: resp, data: data)

        let json = try JSONSerialization.jsonObject(with: data) as? [String: Any]
        return (json?["text"] as? String) ?? ""
    }

    private func streamGemini(
        systemPrompt: String,
        userPrompt: String,
        pngData: Data?,
        settings: AppSettings,
        onDelta: @escaping @Sendable (String) -> Void
    ) async throws {
        guard !settings.geminiApiKey.isEmpty else { throw apiError("Gemini API key is missing.") }
        let model = settings.geminiLlmModel.addingPercentEncoding(withAllowedCharacters: .urlPathAllowed) ?? settings.geminiLlmModel
        let key = settings.geminiApiKey.addingPercentEncoding(withAllowedCharacters: .urlQueryAllowed) ?? settings.geminiApiKey
        let url = URL(string: "https://generativelanguage.googleapis.com/v1beta/models/\(model):streamGenerateContent?alt=sse&key=\(key)")!

        var userParts: [[String: Any]] = [["text": userPrompt]]
        if let pngData, !pngData.isEmpty {
            userParts.append(["inline_data": ["mime_type": "image/png", "data": pngData.base64EncodedString()]])
        }

        let payload: [String: Any] = [
            "system_instruction": ["parts": [["text": systemPrompt]]],
            "contents": [["role": "user", "parts": userParts]],
            "generationConfig": geminiGenerationConfig(
                model: settings.geminiLlmModel,
                temperature: 0.3,
                maxTokens: 1400,
                disableThinking: settings.fastLowLatencyMode
            )
        ]

        var req = URLRequest(url: url)
        req.httpMethod = "POST"
        req.setValue("application/json", forHTTPHeaderField: "Content-Type")
        req.httpBody = try JSONSerialization.data(withJSONObject: payload)

        let (bytes, resp) = try await session.bytes(for: req)
        try await validateStreamHttp(resp: resp, bytes: bytes)

        for try await line in bytes.lines {
            guard line.hasPrefix("data:") else { continue }
            let jsonStr = String(line.dropFirst(5)).trimmingCharacters(in: .whitespaces)
            guard !jsonStr.isEmpty, jsonStr != "[DONE]",
                  let data = jsonStr.data(using: .utf8),
                  let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                  let candidates = obj["candidates"] as? [[String: Any]],
                  let first = candidates.first,
                  let content = first["content"] as? [String: Any],
                  let parts = content["parts"] as? [[String: Any]] else { continue }

            for part in parts {
                if let text = part["text"] as? String, !text.isEmpty {
                    onDelta(text)
                }
            }
        }
    }

    private func streamOpenAICompatible(
        endpoint: String,
        apiKey: String,
        model: String,
        systemPrompt: String,
        userPrompt: String,
        pngData: Data?,
        onDelta: @escaping @Sendable (String) -> Void
    ) async throws {
        guard let url = URL(string: endpoint) else { throw apiError("Invalid LLM URL.") }

        let userContent: Any
        if let pngData, !pngData.isEmpty {
            userContent = [
                ["type": "text", "text": userPrompt],
                ["type": "image_url", "image_url": ["url": "data:image/png;base64,\(pngData.base64EncodedString())"]]
            ]
        } else {
            userContent = userPrompt
        }

        let payload: [String: Any] = [
            "model": model,
            "stream": true,
            "temperature": 0.3,
            "max_tokens": 1400,
            "messages": [
                ["role": "system", "content": systemPrompt],
                ["role": "user", "content": userContent]
            ]
        ]

        var req = URLRequest(url: url)
        req.httpMethod = "POST"
        req.setValue("application/json", forHTTPHeaderField: "Content-Type")
        if !apiKey.isEmpty { req.setValue("Bearer \(apiKey)", forHTTPHeaderField: "Authorization") }
        req.httpBody = try JSONSerialization.data(withJSONObject: payload)

        let (bytes, resp) = try await session.bytes(for: req)
        try await validateStreamHttp(resp: resp, bytes: bytes)

        for try await line in bytes.lines {
            guard line.hasPrefix("data:") else { continue }
            let jsonStr = String(line.dropFirst(5)).trimmingCharacters(in: .whitespaces)
            guard !jsonStr.isEmpty, jsonStr != "[DONE]",
                  let data = jsonStr.data(using: .utf8),
                  let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any],
                  let choices = obj["choices"] as? [[String: Any]],
                  let delta = choices.first?["delta"] as? [String: Any],
                  let content = delta["content"] as? String, !content.isEmpty else { continue }
            onDelta(content)
        }
    }

    private func validateHttp(resp: URLResponse, data: Data) throws {
        guard let http = resp as? HTTPURLResponse else { return }
        guard (200..<300).contains(http.statusCode) else {
            let msg = String(data: data, encoding: .utf8) ?? "HTTP \(http.statusCode)"
            throw apiError("HTTP \(http.statusCode): \(String(msg.prefix(240)))")
        }
    }

    private func validateStreamHttp(resp: URLResponse, bytes: URLSession.AsyncBytes) async throws {
        guard let http = resp as? HTTPURLResponse, !(200..<300).contains(http.statusCode) else { return }
        var errText = ""
        for try await line in bytes.lines {
            errText += line
            if errText.count > 260 { break }
        }
        throw apiError("HTTP \(http.statusCode): \(errText)")
    }

    private func apiError(_ message: String) -> NSError {
        NSError(domain: "OwlAI", code: -1, userInfo: [NSLocalizedDescriptionKey: message])
    }

    private func transcribeWithCloud(wavData: Data, settings: AppSettings) async throws -> String {
        guard !settings.cloudAuthToken.isEmpty else {
            throw apiError("Please sign in to your Owl AI account in Settings -> Account & Subscription.")
        }
        let base = settings.cloudServerUrl.trimmingCharacters(in: CharacterSet(charactersIn: "/"))
        guard let url = URL(string: "\(base)/api/ai/transcribe") else { throw apiError("Invalid Cloud Server URL.") }

        var req = URLRequest(url: url)
        req.httpMethod = "POST"
        req.setValue("application/json", forHTTPHeaderField: "Content-Type")
        req.setValue("Bearer \(settings.cloudAuthToken)", forHTTPHeaderField: "Authorization")
        req.httpBody = try JSONSerialization.data(withJSONObject: [
            "audioBase64": wavData.base64EncodedString(),
            "language": settings.meetingLanguage
        ])

        let (data, resp) = try await session.data(for: req)
        try validateHttp(resp: resp, data: data)
        let json = try JSONSerialization.jsonObject(with: data) as? [String: Any]
        return (json?["text"] as? String) ?? ""
    }

    private func streamCloudSse(
        endpoint: String,
        token: String,
        payload: [String: Any],
        onDelta: @escaping @Sendable (String) -> Void
    ) async throws {
        guard !token.isEmpty else {
            throw apiError("Please sign in to your Owl AI account in Settings -> Account & Subscription.")
        }
        guard let url = URL(string: endpoint) else { throw apiError("Invalid Cloud Server URL.") }

        var req = URLRequest(url: url)
        req.httpMethod = "POST"
        req.setValue("application/json", forHTTPHeaderField: "Content-Type")
        req.setValue("Bearer \(token)", forHTTPHeaderField: "Authorization")
        req.httpBody = try JSONSerialization.data(withJSONObject: payload)

        let (bytes, resp) = try await session.bytes(for: req)
        try await validateStreamHttp(resp: resp, bytes: bytes)

        for try await line in bytes.lines {
            guard line.hasPrefix("data:") else { continue }
            let jsonStr = String(line.dropFirst(5)).trimmingCharacters(in: .whitespaces)
            guard !jsonStr.isEmpty, jsonStr != "[DONE]",
                  let data = jsonStr.data(using: .utf8),
                  let obj = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else { continue }
            if let err = obj["error"] as? String { throw apiError(err) }
            if let delta = obj["delta"] as? String, !delta.isEmpty { onDelta(delta) }
        }
    }
}

