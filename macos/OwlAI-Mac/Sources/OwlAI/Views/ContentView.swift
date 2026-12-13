import SwiftUI

public struct ContentView: View {
    @ObservedObject public var vm: OwlAIViewModel
    @State private var manualPrompt = ""
    @State private var showGridPopover = false

    public var body: some View {
        VStack(spacing: 8) {
            // Top Stealth Header
            HStack(spacing: 6) {
                Text("OWL AI")
                    .font(.system(size: 12.5, weight: .bold))
                    .foregroundColor(Color(red: 0.22, green: 0.74, blue: 0.97))

                Button { vm.toggleStealth() } label: {
                    HStack(spacing: 5) {
                        Circle()
                            .fill(vm.isStealthActive ? Color.green : Color.orange)
                            .frame(width: 7, height: 7)
                        Text(vm.isStealthActive ? "STEALTH ON" : "VISIBLE")
                            .font(.system(size: 10.5, weight: .bold))
                            .foregroundColor(vm.isStealthActive ? .green : .orange)
                    }
                    .padding(.horizontal, 8)
                    .padding(.vertical, 4)
                    .background(Color.white.opacity(0.09))
                    .cornerRadius(7)
                }
                .buttonStyle(.plain)

                // Audio Level Meter
                ZStack(alignment: .leading) {
                    RoundedRectangle(cornerRadius: 4)
                        .fill(Color.black.opacity(0.5))
                        .frame(width: 44, height: 14)
                    RoundedRectangle(cornerRadius: 3)
                        .fill(Color(red: 0.22, green: 0.74, blue: 0.97))
                        .frame(width: max(3, CGFloat(vm.audioLevel) * 40), height: 10)
                        .padding(.leading, 2)
                }

                Spacer()

                headerButton(vm.isListening ? "Stop" : "Listen", tint: vm.isListening ? Color.red.opacity(0.45) : nil) {
                    vm.toggleListening()
                }
                headerButton(vm.settings.captureMicrophone ? "Mic: ON" : "Mic: OFF", textTint: vm.settings.captureMicrophone ? .green : .secondary) {
                    vm.toggleMic()
                }
                headerButton(vm.settings.autoAnswerEnabled ? "Auto: ON" : "Auto: OFF", textTint: vm.settings.autoAnswerEnabled ? .green : .secondary) {
                    vm.toggleAutoAnswer()
                }
                headerButton("Answer", tint: Color(red: 0.15, green: 0.39, blue: 0.92)) {
                    vm.triggerAnswer(explicitPrompt: nil, followUp: nil)
                }
                headerButton("Scan Screen", tint: Color(red: 0.49, green: 0.23, blue: 0.93)) {
                    vm.scanScreen(customInstruction: manualPrompt.isEmpty ? nil : manualPrompt)
                }

                Button { showGridPopover.toggle() } label: {
                    Text(vm.settings.screenZone == .free ? "Grid 6" : "Zone \(vm.settings.screenZone.rawValue)/6")
                        .font(.system(size: 11, weight: .semibold))
                        .padding(.horizontal, 8)
                        .padding(.vertical, 4)
                        .background(Color.white.opacity(0.1))
                        .cornerRadius(7)
                }
                .buttonStyle(.plain)
                .popover(isPresented: $showGridPopover, arrowEdge: .bottom) {
                    gridPickerPopover
                }

                headerButton(vm.isCompactMode ? "Expand" : "Compact") {
                    vm.isCompactMode.toggle()
                }
                headerButton("Ghost", tint: vm.isClickThrough ? Color.cyan.opacity(0.4) : nil) {
                    vm.toggleClickThrough()
                }

                Slider(
                    value: Binding(
                        get: { vm.settings.windowOpacity },
                        set: { vm.updateOpacity($0) }
                    ),
                    in: 0.45...1.0
                )
                .frame(width: 48)

                headerButton(accountBadgeText, textTint: vm.settings.cloudAuthToken.isEmpty ? .orange : .green) {
                    vm.showSettings = true
                }
                headerButton("Settings") { vm.showSettings = true }
                headerButton("_") { vm.toggleVisibility() }
                headerButton("X", textTint: .red) {
                    vm.cleanup()
                    NSApp.terminate(nil)
                }
            }
            .padding(8)
            .background(Color.white.opacity(0.08))
            .cornerRadius(10)

            // Main Split Workspace
            HStack(spacing: 8) {
                if !vm.isCompactMode {
                    VStack(alignment: .leading, spacing: 6) {
                        HStack {
                            Text("Live Transcript")
                                .font(.system(size: 11.5, weight: .semibold))
                                .foregroundColor(.secondary)
                            Spacer()
                            headerButton("Demo Q") { vm.triggerDemoQuestion() }
                            headerButton("Clear") { vm.clearTranscript() }
                        }

                        ScrollView {
                            LazyVStack(alignment: .leading, spacing: 6) {
                                ForEach(vm.transcript) { item in
                                    VStack(alignment: .leading, spacing: 3) {
                                        HStack {
                                            Text(item.speakerLabel)
                                                .font(.system(size: 10.5, weight: .bold))
                                                .foregroundColor(Color(red: 0.22, green: 0.74, blue: 0.97))
                                            Spacer()
                                            Text(item.timeLabel)
                                                .font(.system(size: 9.5))
                                                .foregroundColor(.secondary)
                                        }
                                        Text(item.text)
                                            .font(.system(size: 12))
                                            .foregroundColor(.white)
                                    }
                                    .padding(7)
                                    .background(Color.white.opacity(0.07))
                                    .cornerRadius(8)
                                    .onTapGesture(count: 2) {
                                        vm.triggerAnswer(explicitPrompt: item.text, followUp: nil)
                                    }
                                }
                            }
                        }
                    }
                    .padding(9)
                    .frame(minWidth: 160, maxWidth: 280)
                    .background(Color(red: 0.08, green: 0.11, blue: 0.16).opacity(0.85))
                    .cornerRadius(12)
                }

                // Right: Interactive AI Answers
                VStack(alignment: .leading, spacing: 6) {
                    HStack {
                        Text("Interactive AI Answers")
                            .font(.system(size: 11.5, weight: .semibold))
                            .foregroundColor(.secondary)
                        Spacer()
                        headerButton("Clear") { vm.clearUnpinnedAnswers() }
                    }

                    ScrollView {
                        LazyVStack(spacing: 8) {
                            ForEach(vm.answers) { entry in
                                AnswerCardView(entry: entry) { action, instr in
                                    vm.handleCardAction(entry: entry, action: action, instruction: instr)
                                }
                            }
                        }
                    }
                }
                .padding(9)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .background(Color(red: 0.08, green: 0.11, blue: 0.16).opacity(0.85))
                .cornerRadius(12)
            }

            // Bottom Ask Bar
            HStack(spacing: 8) {
                TextField("Ask Owl AI anything or guide screen analysis... (Enter)", text: $manualPrompt)
                    .textFieldStyle(.roundedBorder)
                    .onSubmit { sendManualPrompt() }

                Button("Ask AI") { sendManualPrompt() }
                    .buttonStyle(.borderedProminent)
            }

            // Footer
            HStack {
                Text(vm.statusText)
                    .font(.system(size: 10.5))
                    .foregroundColor(.secondary)
                    .lineLimit(1)
                Spacer()
                Text("Cmd+Shift+A Screen · Space Answer · L Listen · H Hide · Cmd+Opt+1..6 Grid")
                    .font(.system(size: 10))
                    .foregroundColor(.secondary.opacity(0.8))
            }
        }
        .padding(10)
        .background(Color(red: 0.05, green: 0.07, blue: 0.10).opacity(0.92))
        .overlay(RoundedRectangle(cornerRadius: 14).stroke(Color.cyan.opacity(0.35), lineWidth: 1.2))
        .cornerRadius(14)
        .preferredColorScheme(.dark)
        .sheet(isPresented: $vm.showSettings) {
            SettingsView(vm: vm)
        }
    }

    private var gridPickerPopover: some View {
        VStack(alignment: .leading, spacing: 8) {
            Text("Snap Window (6 Screen Zones)")
                .font(.system(size: 11.5, weight: .bold))
                .foregroundColor(.cyan)

            Grid(horizontalSpacing: 6, verticalSpacing: 6) {
                GridRow {
                    zoneBtn("1 · Top L", .topLeft)
                    zoneBtn("2 · Top C", .topCenter)
                    zoneBtn("3 · Top R", .topRight)
                }
                GridRow {
                    zoneBtn("4 · Bot L", .bottomLeft)
                    zoneBtn("5 · Bot C", .bottomCenter)
                    zoneBtn("6 · Bot R", .bottomRight)
                }
            }

            Button("Reset Free Size") {
                showGridPopover = false
                vm.snapToZone(.free)
            }
            .frame(maxWidth: .infinity)
        }
        .padding(12)
        .frame(width: 240)
    }

    private func zoneBtn(_ title: String, _ zone: ScreenZone) -> some View {
        Button {
            showGridPopover = false
            vm.snapToZone(zone)
        } label: {
            Text(title)
                .font(.system(size: 10.5, weight: .semibold))
                .frame(width: 66, height: 34)
                .background(vm.settings.screenZone == zone ? Color.blue.opacity(0.45) : Color.white.opacity(0.1))
                .cornerRadius(6)
        }
        .buttonStyle(.plain)
    }

    private func headerButton(_ title: String, tint: Color? = nil, textTint: Color = .white, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .font(.system(size: 11, weight: .semibold))
                .foregroundColor(textTint)
                .padding(.horizontal, 8)
                .padding(.vertical, 4)
                .background(tint ?? Color.white.opacity(0.1))
                .cornerRadius(7)
        }
        .buttonStyle(.plain)
    }

    private var accountBadgeText: String {
        if !vm.settings.useManagedCloudAi { return "BYOK" }
        if vm.settings.cloudAuthToken.isEmpty { return "Sign In" }
        return vm.settings.cloudPlanName.isEmpty ? "Subscribed" : vm.settings.cloudPlanName
    }

    private func sendManualPrompt() {
        let trimmed = manualPrompt.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        manualPrompt = ""
        vm.triggerAnswer(explicitPrompt: trimmed, followUp: nil)
    }
}

