import AppKit
import Foundation
import SwiftUI

@MainActor
public final class OwlAIViewModel: ObservableObject {
    @Published public var settings: AppSettings
    @Published public var transcript: [TranscriptEntry] = []
    @Published public var answers: [AiAnswerEntry] = []
    @Published public var isListening = false
    @Published public var isClickThrough = false
    @Published public var isCompactMode = false
    @Published public var isStealthActive = true
    @Published public var audioLevel: Double = 0
    @Published public var statusText = "Ready · Open Settings to configure an AI API key"
    @Published public var showSettings = false

    private let settingsStore = SettingsStore()
    private let aiService = AiService()
    private let audioService = MacAudioCaptureService()
    public let windowController = StealthWindowController()

    private var activeTask: Task<Void, Never>?
    private var activeInterimEntries: [TranscriptSpeaker: TranscriptEntry] = [:]
    private var interimTasks: [TranscriptSpeaker: Task<Void, Never>] = [:]
    private var lastAutoAnswerAt = Date.distantPast
    private var lastAutoAnsweredText = ""
    private var demoIndex = 0
    private var meetingLevel: Double = 0
    private var micLevel: Double = 0

    private let demoQuestions = [
        "Can you walk me through how you'd design a rate limiter for a distributed API gateway?",
        "Tell me about a time you resolved a tough production incident under tight time pressure.",
        "What is the difference between optimistic and pessimistic locking, and when would you pick each?"
    ]

    public init() {
        self.settings = settingsStore.load()
        wireAudioCallbacks()
        wireHotkeyCallbacks()
        addWelcomeCard()
    }

    public func attachWindow(_ window: NSWindow) {
        windowController.configure(window: window, settings: settings, clickThrough: isClickThrough)
        windowController.registerGlobalHotkeys()
        if settings.screenZone != .free {
            windowController.snapToZone(settings.screenZone)
        }
        refreshStealthStatus()
    }

    public func cleanup() {
        audioService.stop()
        activeTask?.cancel()
        windowController.unregisterGlobalHotkeys()
        settingsStore.save(settings)
    }

    public func applyAndSaveSettings(_ updated: AppSettings) {
        let prevZone = settings.screenZone
        settings = updated
        settingsStore.save(settings)
        windowController.applySettings(settings, clickThrough: isClickThrough)
        refreshStealthStatus()

        if settings.screenZone != prevZone && settings.screenZone != .free {
            snapToZone(settings.screenZone)
        }
        if isListening {
            stopListening()
            startListening()
        }
    }

    public func refreshStealthStatus() {
        let status = windowController.verifyCaptureExclusion()
        isStealthActive = status.isProtected
        statusText = "\(status.description) · Model: \(aiService.activeModelDisplay(settings))"
    }

    public func toggleStealth() {
        settings.excludeFromCapture.toggle()
        settingsStore.save(settings)
        windowController.applySettings(settings, clickThrough: isClickThrough)
        refreshStealthStatus()
    }

    public func toggleListening() {
        if isListening { stopListening() } else { startListening() }
    }

    public func startListening() {
        guard !isListening else { return }
        guard aiService.hasSttCredentials(settings) else {
            statusText = "Missing \(settings.sttProvider.rawValue) API key for speech-to-text."
            showSettings = true
            return
        }
        guard settings.captureSystemAudio || settings.captureMicrophone else {
            statusText = "Enable System Audio or Microphone in Settings."
            return
        }

        isListening = true
        statusText = "Listening (\(settings.captureSystemAudio ? "System Audio" : "")\(settings.captureSystemAudio && settings.captureMicrophone ? " + " : "")\(settings.captureMicrophone ? "Mic" : ""))..."
        Task {
            await audioService.start(
                captureSystem: settings.captureSystemAudio,
                captureMic: settings.captureMicrophone,
                settings: settings
            )
        }
    }

    public func stopListening() {
        guard isListening else { return }
        audioService.stop()
        isListening = false
        audioLevel = 0
        meetingLevel = 0
        micLevel = 0
        statusText = "Paused listening."
    }

    public func toggleMic() {
        settings.captureMicrophone.toggle()
        if settings.captureMicrophone { settings.autoAnswerOnMic = true }
        settingsStore.save(settings)
        if isListening {
            stopListening()
            startListening()
        } else {
            statusText = settings.captureMicrophone ? "Mic + auto-answer enabled." : "Mic disabled."
        }
    }

    public func toggleAutoAnswer() {
        settings.autoAnswerEnabled.toggle()
        settingsStore.save(settings)
    }

    public func toggleClickThrough() {
        isClickThrough.toggle()
        windowController.applySettings(settings, clickThrough: isClickThrough)
        statusText = isClickThrough ? "Ghost Click-Through ON (Cmd+Shift+T to restore)" : "Ghost Click-Through OFF"
    }

    public func toggleVisibility() {
        guard let window = windowController.window else { return }
        if window.isVisible {
            window.orderOut(nil)
        } else {
            window.makeKeyAndOrderFront(nil)
            windowController.applySettings(settings, clickThrough: isClickThrough)
        }
    }

    public func snapToZone(_ zone: ScreenZone) {
        settings.screenZone = zone
        windowController.snapToZone(zone)
        if zone != .free, let w = windowController.window?.frame.width, w < 500 {
            isCompactMode = true
        }
        settingsStore.save(settings)
        statusText = "Window snapped to \(zone.label)"
    }

    public func updateOpacity(_ value: Double) {
        settings.windowOpacity = value
        windowController.applySettings(settings, clickThrough: isClickThrough)
    }

    public func triggerDemoQuestion() {
        let q = demoQuestions[demoIndex % demoQuestions.count]
        demoIndex += 1
        let shouldAnswer = QuestionDetector.shouldAutoAnswer(speaker: .meeting, text: q, settings: settings)
        appendTranscript(speaker: .meeting, text: q, isQuestion: shouldAnswer)
        if shouldAnswer {
            triggerAnswer(explicitPrompt: q, followUp: nil)
        }
    }

    public func triggerAnswer(explicitPrompt: String?, followUp: String?, replaceTarget: AiAnswerEntry? = nil) {
        if isListening && explicitPrompt == nil && followUp == nil {
            audioService.flushNow()
        }
        guard aiService.hasLlmCredentials(settings) else {
            statusText = "Missing \(settings.llmProvider.rawValue) API key."
            showSettings = true
            return
        }

        activeTask?.cancel()
        let label = explicitPrompt?.trimmingCharacters(in: .whitespacesAndNewlines)
            ?? followUp.map { "Follow-up: \($0)" }
            ?? latestMeetingPrompt()

        let entry = replaceTarget ?? AiAnswerEntry(
            questionContext: label,
            modelName: aiService.activeModelDisplay(settings)
        )
        if replaceTarget == nil {
            insertRespectingPins(entry)
        } else {
            entry.answer = ""
            entry.isStreaming = true
            entry.statusBadge = "Updating..."
        }

        let snapshot = transcript.filter { $0.speaker != .system }.suffix(14).map { $0 }
        let currentSettings = settings
        let started = Date()

        activeTask = Task {
            do {
                try await aiService.streamAnswer(
                    recentTranscript: snapshot,
                    explicitPrompt: explicitPrompt,
                    followUpInstruction: followUp,
                    settings: currentSettings
                ) { delta in
                    Task { @MainActor in
                        entry.answer += delta
                    }
                }
                entry.elapsedMs = Int(Date().timeIntervalSince(started) * 1000)
                entry.isStreaming = false
                entry.statusBadge = entry.answer.isEmpty ? "Empty response" : "Ready"
                statusText = "Answered in \(entry.elapsedMs)ms."
            } catch is CancellationError {
                entry.elapsedMs = Int(Date().timeIntervalSince(started) * 1000)
                entry.isStreaming = false
                entry.statusBadge = "Superseded"
            } catch {
                entry.elapsedMs = Int(Date().timeIntervalSince(started) * 1000)
                entry.isStreaming = false
                entry.statusBadge = "Error"
                entry.answer = "Error: \(error.localizedDescription)"
                statusText = "AI error: \(error.localizedDescription)"
            }
        }
    }

    public func scanScreen(customInstruction: String? = nil, existingTarget: AiAnswerEntry? = nil) {
        guard aiService.hasLlmCredentials(settings) else {
            statusText = "Missing \(settings.llmProvider.rawValue) API key."
            showSettings = true
            return
        }

        statusText = "Capturing screen (Owl AI excluded)..."
        Task {
            do {
                let snap = try await ScreenCaptureService.capturePrimaryScreenPng(maxWidth: 1600)
                streamScreenSnapshot(pngData: snap.pngData, label: "Screen Analysis (\(snap.width)x\(snap.height))", customInstruction: customInstruction, existingTarget: existingTarget)
            } catch {
                statusText = "Screen capture failed: \(error.localizedDescription)"
            }
        }
    }

    private func streamScreenSnapshot(pngData: Data, label: String, customInstruction: String?, existingTarget: AiAnswerEntry?) {
        activeTask?.cancel()
        let entry = existingTarget ?? AiAnswerEntry(
            questionContext: customInstruction.map { "Screen: \($0)" } ?? label,
            modelName: aiService.activeModelDisplay(settings),
            isScreenAnalysis: true,
            capturedScreenPng: pngData,
            statusBadge: "Analyzing screen..."
        )
        if existingTarget == nil {
            insertRespectingPins(entry)
        } else {
            entry.answer = ""
            entry.isStreaming = true
            entry.statusBadge = "Re-analyzing screen..."
        }

        let context = transcript.filter { $0.speaker != .system }.suffix(6).map { $0 }
        let currentSettings = settings
        let started = Date()

        activeTask = Task {
            do {
                try await aiService.streamScreenAnalysis(
                    pngData: pngData,
                    recentTranscript: context,
                    customInstruction: customInstruction,
                    settings: currentSettings
                ) { delta in
                    Task { @MainActor in
                        entry.answer += delta
                    }
                }
                entry.elapsedMs = Int(Date().timeIntervalSince(started) * 1000)
                entry.isStreaming = false
                entry.statusBadge = entry.answer.isEmpty ? "Empty response" : "Ready"
                statusText = "Screen analyzed in \(entry.elapsedMs)ms."
            } catch is CancellationError {
                entry.elapsedMs = Int(Date().timeIntervalSince(started) * 1000)
                entry.isStreaming = false
                entry.statusBadge = "Superseded"
            } catch {
                entry.elapsedMs = Int(Date().timeIntervalSince(started) * 1000)
                entry.isStreaming = false
                entry.statusBadge = "Error"
                entry.answer = "Error: \(error.localizedDescription)"
            }
        }
    }

    public func handleCardAction(entry: AiAnswerEntry, action: String, instruction: String? = nil) {
        switch action {
        case "Dismiss":
            answers.removeAll { $0.id == entry.id }
        case "Pin":
            entry.isPinned.toggle()
            answers.removeAll { $0.id == entry.id }
            if entry.isPinned { answers.insert(entry, at: 0) } else { insertRespectingPins(entry) }
        case "Regenerate":
            if entry.isScreenAnalysis, let png = entry.capturedScreenPng {
                streamScreenSnapshot(pngData: png, label: entry.questionContext, customInstruction: nil, existingTarget: entry)
            } else {
                triggerAnswer(explicitPrompt: entry.questionContext, followUp: nil, replaceTarget: entry)
            }
        case "Refine":
            if entry.isScreenAnalysis, let png = entry.capturedScreenPng {
                streamScreenSnapshot(pngData: png, label: entry.questionContext, customInstruction: instruction, existingTarget: entry)
            } else {
                triggerAnswer(explicitPrompt: entry.questionContext, followUp: instruction, replaceTarget: entry)
            }
        case "FollowUp":
            let prompt = "Regarding:\n\(entry.questionContext)\n\nPrevious answer:\n\(entry.answer)\n\nFollow-up: \(instruction ?? "")"
            triggerAnswer(explicitPrompt: prompt, followUp: nil)
        default:
            break
        }
    }

    public func testConnection() async throws -> String {
        try await aiService.testConnection(settings)
    }

    public func clearTranscript() {
        activeInterimEntries.removeAll()
        transcript.removeAll()
    }

    public func clearUnpinnedAnswers() {
        answers.removeAll { !$0.isPinned }
    }

    private func insertRespectingPins(_ entry: AiAnswerEntry) {
        var idx = 0
        while idx < answers.count && answers[idx].isPinned { idx += 1 }
        answers.insert(entry, at: idx)
    }

    private func latestMeetingPrompt() -> String {
        transcript.last(where: { $0.speaker == .meeting })?.text
            ?? transcript.last(where: { $0.speaker != .system })?.text
            ?? "General assistance"
    }

    private func appendTranscript(speaker: TranscriptSpeaker, text: String, isQuestion: Bool) {
        transcript.append(TranscriptEntry(speaker: speaker, text: text, isQuestion: isQuestion))
        if transcript.count > 200 { transcript.removeFirst(transcript.count - 200) }
    }

    private func addWelcomeCard() {
        let card = AiAnswerEntry(
            questionContext: "Owl AI macOS Stealth Copilot Ready",
            modelName: aiService.activeModelDisplay(settings),
            isStreaming: false,
            statusBadge: "Stealth Active"
        )
        card.answer = """
        ### Quick Capabilities
        - **Screen-Share Stealth**: Uses `NSWindow.sharingType = .none` so Zoom, Meet, Teams, Discord, OBS, and Screenshot cannot capture Owl AI.
        - **Meeting Audio**: Click **Listen** (`Cmd+Shift+L`) to capture system meeting audio natively via macOS ScreenCaptureKit.
        - **Analyze Screen**: Click **Scan Screen** (`Cmd+Shift+A`) to solve coding challenges, quizzes, slides, or errors visible on your Mac.
        - **6-Zone Window Grid**: Click **Grid 6** or press `Cmd+Option+1..6` to snap Owl AI to any 1/6th sector of your screen.
        """
        answers.append(card)
    }

    private func wireAudioCallbacks() {
        audioService.onLevelUpdated = { [weak self] speaker, lvl in
            Task { @MainActor [weak self] in
                guard let self else { return }
                if speaker == .you { self.micLevel = lvl } else { self.meetingLevel = lvl }
                self.audioLevel = max(self.meetingLevel, self.micLevel)
            }
        }

        audioService.onSpeechStateChanged = { [weak self] speaker, speaking in
            Task { @MainActor [weak self] in
                guard let self, self.isListening else { return }
                self.statusText = speaking ? "Hearing \(speaker.rawValue) speech..." : "Listening for next question..."
            }
        }

        audioService.onCaptureError = { [weak self] msg in
            Task { @MainActor [weak self] in
                self?.appendTranscript(speaker: .system, text: msg, isQuestion: false)
                self?.statusText = msg
            }
        }

        audioService.onInterimCaptured = { [weak self] speaker, wav in
            Task { @MainActor [weak self] in
                guard let self, self.settings.liveInterimTranscript, self.isListening else { return }
                self.interimTasks[speaker]?.cancel()
                let cfg = self.settings
                self.interimTasks[speaker] = Task {
                    guard let partial = try? await self.aiService.transcribe(wavData: wav, settings: cfg),
                          !partial.isEmpty, !Task.isCancelled else { return }
                    if let existing = self.activeInterimEntries[speaker] {
                        existing.text = partial
                    } else {
                        let entry = TranscriptEntry(speaker: speaker, text: partial, isInterim: true)
                        self.activeInterimEntries[speaker] = entry
                        self.transcript.append(entry)
                    }
                }
            }
        }

        audioService.onUtteranceCaptured = { [weak self] speaker, wav in
            Task { @MainActor [weak self] in
                guard let self else { return }
                self.interimTasks[speaker]?.cancel()
                self.interimTasks[speaker] = nil
                self.statusText = "Transcribing \(speaker.rawValue) audio..."
                do {
                    let text = try await self.aiService.transcribe(wavData: wav, settings: self.settings)
                    guard !text.isEmpty else {
                        if let stale = self.activeInterimEntries.removeValue(forKey: speaker) {
                            self.transcript.removeAll { $0.id == stale.id }
                        }
                        if self.isListening { self.statusText = "Listening..." }
                        return
                    }

                    let shouldAnswer = QuestionDetector.shouldAutoAnswer(speaker: speaker, text: text, settings: self.settings)
                    if let interim = self.activeInterimEntries.removeValue(forKey: speaker) {
                        interim.text = text
                        interim.isInterim = false
                        interim.isQuestion = shouldAnswer
                    } else {
                        self.appendTranscript(speaker: speaker, text: text, isQuestion: shouldAnswer)
                    }

                    if shouldAnswer {
                        let now = Date()
                        let dup = text.caseInsensitiveCompare(self.lastAutoAnsweredText) == .orderedSame &&
                            now.timeIntervalSince(self.lastAutoAnswerAt) < 4.0
                        let cooldownOk = now.timeIntervalSince(self.lastAutoAnswerAt) * 1000 >= Double(self.settings.autoAnswerCooldownMs)
                        if !dup && cooldownOk {
                            self.lastAutoAnswerAt = now
                            self.lastAutoAnsweredText = text
                            self.triggerAnswer(explicitPrompt: text, followUp: nil)
                        }
                    }
                } catch {
                    self.appendTranscript(speaker: .system, text: "STT Error: \(error.localizedDescription)", isQuestion: false)
                    self.statusText = "Transcription error: \(error.localizedDescription)"
                }
            }
        }
    }

    private func wireHotkeyCallbacks() {
        windowController.onHotkey = { [weak self] action in
            guard let self else { return }
            switch action {
            case .toggleVisibility: self.toggleVisibility()
            case .answerNow: self.triggerAnswer(explicitPrompt: nil, followUp: nil)
            case .toggleListen: self.toggleListening()
            case .toggleClickThrough: self.toggleClickThrough()
            case .toggleStealth: self.toggleStealth()
            case .scanScreen: self.scanScreen()
            case .zone1: self.snapToZone(.topLeft)
            case .zone2: self.snapToZone(.topCenter)
            case .zone3: self.snapToZone(.topRight)
            case .zone4: self.snapToZone(.bottomLeft)
            case .zone5: self.snapToZone(.bottomCenter)
            case .zone6: self.snapToZone(.bottomRight)
            }
        }
    }
}

