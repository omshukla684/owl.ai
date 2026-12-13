import AppKit
import SwiftUI

public struct SettingsView: View {
    @ObservedObject public var vm: OwlAIViewModel
    @Environment(\.dismiss) private var dismiss

    @State private var draft: AppSettings
    @State private var password = ""
    @State private var licenseKey = ""
    @State private var accountSummary = ""
    @State private var cloudStatus = ""
    @State private var testStatus = ""
    @State private var stealthStatus = ""
    private let cloudAuth = CloudAuthService()

    public init(vm: OwlAIViewModel) {
        self.vm = vm
        _draft = State(initialValue: vm.settings)
    }

    public var body: some View {
        VStack(spacing: 12) {
            HStack {
                Text("Owl AI — macOS Configuration & Stealth")
                    .font(.headline)
                Spacer()
                Button("Close") { dismiss() }
            }

            TabView {
                // Tab 0: Account & Subscription
                ScrollView {
                    VStack(alignment: .leading, spacing: 10) {
                        Toggle("Use Owl AI Managed Cloud (Subscription — no personal AI keys needed)", isOn: $draft.useManagedCloudAi)
                        TextField("Cloud Backend URL", text: $draft.cloudServerUrl).textFieldStyle(.roundedBorder)
                        TextField("Web Portal URL", text: $draft.cloudPortalUrl).textFieldStyle(.roundedBorder)

                        Divider()
                        HStack {
                            Text(draft.cloudAuthToken.isEmpty ? "Not signed in" : "\(draft.cloudPlanName) (\(draft.cloudSubscriptionStatus))")
                                .font(.subheadline.bold())
                                .foregroundColor(draft.cloudAuthToken.isEmpty ? .orange : .green)
                            Spacer()
                            Button("Open Web Portal") {
                                if let url = URL(string: draft.cloudPortalUrl) { NSWorkspace.shared.open(url) }
                            }
                        }
                        if !accountSummary.isEmpty {
                            Text(accountSummary).font(.caption).foregroundColor(.secondary)
                        }

                        TextField("Email", text: $draft.cloudUserEmail).textFieldStyle(.roundedBorder)
                        SecureField("Password", text: $password).textFieldStyle(.roundedBorder)

                        HStack {
                            Button("Sign In") { signIn() }.buttonStyle(.borderedProminent)
                            Button("Create Free Trial") { register() }
                            Button("Refresh Quota") { refreshQuota() }
                            Button("Sign Out") {
                                draft.cloudAuthToken = ""
                                draft.cloudPlanName = ""
                                draft.cloudSubscriptionStatus = ""
                                password = ""
                                accountSummary = ""
                                cloudStatus = "Signed out."
                            }
                        }

                        Divider()
                        HStack {
                            TextField("License Key (OWL-PRO-...)", text: $licenseKey).textFieldStyle(.roundedBorder)
                            Button("Redeem Key") { redeem() }.buttonStyle(.borderedProminent)
                        }
                        if !cloudStatus.isEmpty {
                            Text(cloudStatus).font(.caption).foregroundColor(.secondary)
                        }
                    }
                    .padding()
                }
                .tabItem { Text("Account & Subscription") }

                // Tab 1: AI Models & Keys
                ScrollView {
                    VStack(alignment: .leading, spacing: 10) {
                        Picker("Speech-to-Text Provider", selection: $draft.sttProvider) {
                            ForEach(SttProviderType.allCases) { p in Text(p.rawValue).tag(p) }
                        }
                        Picker("Answer / Vision AI Provider", selection: $draft.llmProvider) {
                            ForEach(LlmProviderType.allCases) { p in Text(p.rawValue).tag(p) }
                        }

                        Divider()
                        fieldRow("Gemini Key / Model", key: $draft.geminiApiKey, model: $draft.geminiLlmModel)
                        fieldRow("Groq Key / LLM", key: $draft.groqApiKey, model: $draft.groqLlmModel)
                        TextField("Groq Whisper Model", text: $draft.groqSttModel).textFieldStyle(.roundedBorder)
                        fieldRow("OpenAI Key / LLM", key: $draft.openAiApiKey, model: $draft.openAiLlmModel)
                        TextField("OpenAI STT Model", text: $draft.openAiSttModel).textFieldStyle(.roundedBorder)
                        fieldRow("OpenRouter Key / Model", key: $draft.openRouterApiKey, model: $draft.openRouterModel)
                        fieldRow("Ollama / Custom URL", key: $draft.customLlmUrl, model: $draft.customLlmModel)

                        HStack {
                            Button("Test AI Connection") {
                                vm.settings = draft
                                testStatus = "Testing..."
                                Task {
                                    do {
                                        testStatus = try await vm.testConnection()
                                    } catch {
                                        testStatus = error.localizedDescription
                                    }
                                }
                            }
                            Text(testStatus).font(.caption).foregroundColor(.secondary)
                        }
                    }
                    .padding()
                }
                .tabItem { Text("AI Models & Keys") }

                // Tab 2: Audio & Auto-Answer
                ScrollView {
                    VStack(alignment: .leading, spacing: 10) {
                        Toggle("Capture System Meeting Audio (ScreenCaptureKit)", isOn: $draft.captureSystemAudio)
                        Toggle("Capture Microphone ([You])", isOn: $draft.captureMicrophone)
                        Toggle("Trigger Auto-Answer on Microphone too", isOn: $draft.autoAnswerOnMic)
                        Toggle("Live interim transcript preview", isOn: $draft.liveInterimTranscript)
                        Toggle("Ultra-fast low-latency mode (disables Gemini 2.5 thinking)", isOn: $draft.fastLowLatencyMode)

                        HStack {
                            Text("VAD Threshold: \(String(format: "%.3f", draft.vadThreshold))")
                            Slider(value: $draft.vadThreshold, in: 0.001...0.050)
                        }
                        HStack {
                            Text("Pause to End Utterance: \(draft.silenceDurationMs) ms")
                            Slider(value: Binding(
                                get: { Double(draft.silenceDurationMs) },
                                set: { draft.silenceDurationMs = Int($0) }
                            ), in: 250...1800, step: 50)
                        }

                        TextField("Language Code (e.g. en)", text: $draft.meetingLanguage).textFieldStyle(.roundedBorder)
                        Divider()
                        Toggle("Auto-Answer detected questions", isOn: $draft.autoAnswerEnabled)
                        Picker("Auto-Answer Trigger Mode", selection: $draft.autoAnswerMode) {
                            ForEach(AutoAnswerMode.allCases) { m in Text(m.rawValue).tag(m) }
                        }
                        Picker("Answer Style", selection: $draft.answerStyle) {
                            ForEach(AnswerStyle.allCases) { s in Text(s.rawValue).tag(s) }
                        }
                    }
                    .padding()
                }
                .tabItem { Text("Audio & Auto-Answer") }

                // Tab 3: Context & Resume
                VStack(alignment: .leading, spacing: 8) {
                    Text("Resume / Role / Meeting Context")
                        .font(.subheadline.bold())
                    TextEditor(text: $draft.userContext)
                        .frame(minHeight: 140)
                        .overlay(RoundedRectangle(cornerRadius: 6).stroke(Color.gray.opacity(0.3)))

                    Text("Custom System Prompt (optional)")
                        .font(.subheadline.bold())
                    TextEditor(text: $draft.customSystemPrompt)
                        .frame(minHeight: 80)
                        .overlay(RoundedRectangle(cornerRadius: 6).stroke(Color.gray.opacity(0.3)))
                }
                .padding()
                .tabItem { Text("Context & Resume") }

                // Tab 4: Stealth & Grid
                VStack(alignment: .leading, spacing: 10) {
                    Toggle("Hide from Screen Sharing (NSWindow.sharingType = .none)", isOn: $draft.excludeFromCapture)
                    Toggle("Hide from Dock & Cmd+Tab Switcher", isOn: $draft.hideFromDockAndSwitcher)
                    Toggle("Always On Top", isOn: $draft.alwaysOnTop)

                    Picker("6-Zone Screen Position", selection: $draft.screenZone) {
                        ForEach(ScreenZone.allCases) { z in Text(z.label).tag(z) }
                    }

                    HStack {
                        Button("Verify Capture Protection") {
                            let res = vm.windowController.verifyCaptureExclusion()
                            stealthStatus = res.description
                        }
                        Text(stealthStatus).font(.caption).foregroundColor(.green)
                    }

                    Divider()
                    Text("Global Hotkeys: Cmd+Shift+A Scan Screen · Cmd+Shift+Space Answer · Cmd+Shift+L Listen · Cmd+Shift+H Hide · Cmd+Shift+T Ghost · Cmd+Option+1..6 Grid")
                        .font(.caption)
                        .foregroundColor(.secondary)
                    Spacer()
                }
                .padding()
                .tabItem { Text("Stealth & Hotkeys") }
            }

            HStack {
                Spacer()
                Button("Cancel") { dismiss() }
                Button("Save & Apply") {
                    draft.geminiSttModel = draft.geminiLlmModel
                    vm.applyAndSaveSettings(draft)
                    dismiss()
                }
                .buttonStyle(.borderedProminent)
            }
        }
        .padding(16)
        .frame(width: 640, height: 520)
        .preferredColorScheme(.dark)
    }

    private func fieldRow(_ label: String, key: Binding<String>, model: Binding<String>) -> some View {
        HStack {
            Text(label).frame(width: 150, alignment: .leading).font(.caption)
            TextField("API Key / URL", text: key).textFieldStyle(.roundedBorder)
            TextField("Model", text: model).textFieldStyle(.roundedBorder).frame(width: 170)
        }
    }

    private func applyAccount(_ info: CloudAccountInfo) {
        draft.cloudAuthToken = info.token
        draft.cloudUserEmail = info.email
        draft.cloudPlanName = info.planName
        draft.cloudSubscriptionStatus = info.status
        let aLim = info.audioMinutesLimit < 0 ? "Unlimited" : "\(info.audioMinutesLimit)m"
        let aiLim = info.aiRequestsLimit < 0 ? "Unlimited" : "\(info.aiRequestsLimit)"
        let scLim = info.screenScansLimit < 0 ? "Unlimited" : "\(info.screenScansLimit)"
        accountSummary = "\(info.email) · Audio: \(info.audioSecondsUsed / 60)m/\(aLim) · AI: \(info.aiRequestsUsed)/\(aiLim) · Scans: \(info.screenScansUsed)/\(scLim)"
    }

    private func signIn() {
        cloudStatus = "Signing in..."
        Task {
            do {
                let info = try await cloudAuth.login(serverUrl: draft.cloudServerUrl, email: draft.cloudUserEmail, password: password)
                applyAccount(info)
                cloudStatus = "Signed in to \(info.planName). Click Save & Apply."
            } catch {
                cloudStatus = error.localizedDescription
            }
        }
    }

    private func register() {
        cloudStatus = "Creating 14-day trial..."
        Task {
            do {
                let name = draft.cloudUserEmail.split(separator: "@").first.map(String.init) ?? "User"
                let info = try await cloudAuth.register(serverUrl: draft.cloudServerUrl, email: draft.cloudUserEmail, name: name, password: password)
                applyAccount(info)
                cloudStatus = "Trial created! Click Save & Apply."
            } catch {
                cloudStatus = error.localizedDescription
            }
        }
    }

    private func refreshQuota() {
        guard !draft.cloudAuthToken.isEmpty else { cloudStatus = "Sign in first."; return }
        Task {
            do {
                let info = try await cloudAuth.getAccount(serverUrl: draft.cloudServerUrl, token: draft.cloudAuthToken)
                applyAccount(info)
                cloudStatus = "Subscription refreshed."
            } catch {
                cloudStatus = error.localizedDescription
            }
        }
    }

    private func redeem() {
        guard !draft.cloudAuthToken.isEmpty else { cloudStatus = "Sign in first."; return }
        Task {
            do {
                let info = try await cloudAuth.redeemLicense(serverUrl: draft.cloudServerUrl, token: draft.cloudAuthToken, licenseKey: licenseKey)
                applyAccount(info)
                licenseKey = ""
                cloudStatus = "License activated! Plan: \(info.planName)."
            } catch {
                cloudStatus = error.localizedDescription
            }
        }
    }
}

