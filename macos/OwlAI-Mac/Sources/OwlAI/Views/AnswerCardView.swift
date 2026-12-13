import AppKit
import SwiftUI

public struct AnswerCardView: View {
    @ObservedObject public var entry: AiAnswerEntry
    public let onAction: (String, String?) -> Void

    @State private var copiedAll = false
    @State private var copiedCodeId: UUID?
    @State private var showFollowUp = false
    @State private var followUpText = ""

    public var body: some View {
        VStack(alignment: .leading, spacing: 8) {
            // Card Header
            HStack(spacing: 6) {
                Button {
                    entry.isCollapsed.toggle()
                } label: {
                    Text(entry.isCollapsed ? ">" : "v")
                        .font(.system(size: 10, weight: .bold))
                        .padding(.horizontal, 6)
                        .padding(.vertical, 2)
                        .background(Color.white.opacity(0.08))
                        .cornerRadius(5)
                }
                .buttonStyle(.plain)

                Text(entry.sourceTag)
                    .font(.system(size: 9.5, weight: .bold))
                    .foregroundColor(entry.isScreenAnalysis ? Color(red: 0.65, green: 0.55, blue: 0.98) : Color(red: 0.22, green: 0.74, blue: 0.97))
                    .padding(.horizontal, 6)
                    .padding(.vertical, 2)
                    .background((entry.isScreenAnalysis ? Color.purple : Color.cyan).opacity(0.18))
                    .cornerRadius(4)

                Text(entry.questionContext)
                    .font(.system(size: 12, weight: .semibold))
                    .foregroundColor(Color(red: 0.51, green: 0.55, blue: 0.97))
                    .lineLimit(entry.isCollapsed ? 1 : 3)
                    .onTapGesture { entry.isCollapsed.toggle() }

                Spacer()

                Button { onAction("Pin", nil) } label: {
                    Text(entry.isPinned ? "Pinned" : "Pin")
                        .font(.system(size: 10.5, weight: .semibold))
                        .foregroundColor(entry.isPinned ? .yellow : .white.opacity(0.8))
                        .padding(.horizontal, 6)
                        .padding(.vertical, 2)
                        .background(Color.white.opacity(0.08))
                        .cornerRadius(5)
                }
                .buttonStyle(.plain)

                Button { entry.isRawSelectMode.toggle() } label: {
                    Text(entry.isRawSelectMode ? "Rich" : "Select")
                        .font(.system(size: 10.5, weight: .semibold))
                        .padding(.horizontal, 6)
                        .padding(.vertical, 2)
                        .background(Color.white.opacity(0.08))
                        .cornerRadius(5)
                }
                .buttonStyle(.plain)

                Button { onAction("Dismiss", nil) } label: {
                    Text("x")
                        .font(.system(size: 11, weight: .bold))
                        .foregroundColor(.secondary)
                        .padding(.horizontal, 6)
                        .padding(.vertical, 2)
                        .background(Color.white.opacity(0.06))
                        .cornerRadius(5)
                }
                .buttonStyle(.plain)
            }

            if !entry.isCollapsed {
                if entry.isRawSelectMode {
                    Text(entry.answer)
                        .font(.system(size: 13))
                        .textSelection(.enabled)
                        .padding(8)
                        .frame(maxWidth: .infinity, alignment: .leading)
                        .background(Color.black.opacity(0.35))
                        .cornerRadius(8)
                } else if entry.answer.isEmpty {
                    Text(entry.isStreaming ? "Thinking..." : "")
                        .font(.system(size: 13))
                        .foregroundColor(.secondary)
                } else {
                    VStack(alignment: .leading, spacing: 6) {
                        ForEach(AnswerBlockParser.parse(entry.answer)) { block in
                            blockView(block)
                        }
                    }
                }

                // Card Actions & Meta
                HStack(spacing: 5) {
                    cardPill(copiedAll ? "Copied!" : "Copy") {
                        copyToClipboard(entry.answer)
                        copiedAll = true
                        DispatchQueue.main.asyncAfter(deadline: .now() + 1.4) { copiedAll = false }
                    }
                    cardPill("Shorter") { onAction("Refine", "Make this answer much shorter: 3 crisp bullet points for 15 seconds.") }
                    cardPill("Deeper") { onAction("Refine", "Go deeper technically with trade-offs and edge cases.") }
                    cardPill("Code") { onAction("Refine", "Provide complete clean code with time and space complexity.") }
                    cardPill("Retry") { onAction("Regenerate", nil) }
                    cardPill("Follow-up") { showFollowUp.toggle() }

                    Spacer()

                    Text(entry.statusBadge)
                        .font(.system(size: 10.5))
                        .foregroundColor(entry.statusBadge == "Error" ? .red : .green)
                    Text(entry.metaLabel)
                        .font(.system(size: 10.5))
                        .foregroundColor(.secondary)
                }

                if showFollowUp {
                    HStack(spacing: 6) {
                        TextField("Follow up on this answer...", text: $followUpText)
                            .textFieldStyle(.roundedBorder)
                            .onSubmit { submitFollowUp() }
                        Button("Send") { submitFollowUp() }
                            .buttonStyle(.borderedProminent)
                    }
                }
            }
        }
        .padding(11)
        .background(Color(red: 0.07, green: 0.09, blue: 0.15))
        .overlay(
            RoundedRectangle(cornerRadius: 10)
                .stroke(entry.isPinned ? Color.yellow.opacity(0.6) : Color.blue.opacity(0.25), lineWidth: 1)
        )
        .cornerRadius(10)
    }

    @ViewBuilder
    private func blockView(_ block: AnswerBlock) -> some View {
        switch block.kind {
        case .heading:
            Text(block.text)
                .font(.system(size: 13.5, weight: .bold))
                .foregroundColor(Color(red: 0.22, green: 0.74, blue: 0.97))
                .padding(.top, 2)
        case .bullet:
            HStack(alignment: .top, spacing: 6) {
                Text("•")
                    .font(.system(size: 14, weight: .bold))
                    .foregroundColor(Color(red: 0.22, green: 0.74, blue: 0.97))
                markdownText(block.text)
                    .font(.system(size: 13))
                    .textSelection(.enabled)
            }
            .contentShape(Rectangle())
            .onTapGesture { copyToClipboard(block.text) }
        case .code:
            VStack(alignment: .leading, spacing: 6) {
                HStack {
                    Text((block.language?.isEmpty == false ? block.language! : "code").uppercased())
                        .font(.system(size: 10, weight: .bold))
                        .foregroundColor(Color(red: 0.22, green: 0.74, blue: 0.97))
                    Spacer()
                    Button {
                        copyToClipboard(block.text)
                        copiedCodeId = block.id
                        DispatchQueue.main.asyncAfter(deadline: .now() + 1.4) { copiedCodeId = nil }
                    } label: {
                        Text(copiedCodeId == block.id ? "Copied!" : "Copy Code")
                            .font(.system(size: 10.5, weight: .semibold))
                            .padding(.horizontal, 8)
                            .padding(.vertical, 2)
                            .background(Color.white.opacity(0.1))
                            .cornerRadius(5)
                    }
                    .buttonStyle(.plain)
                }
                ScrollView(.horizontal, showsIndicators: true) {
                    Text(block.text)
                        .font(.system(size: 12, design: .monospaced))
                        .foregroundColor(Color(red: 0.89, green: 0.91, blue: 0.94))
                        .textSelection(.enabled)
                }
            }
            .padding(9)
            .background(Color(red: 0.035, green: 0.05, blue: 0.085))
            .overlay(RoundedRectangle(cornerRadius: 8).stroke(Color.gray.opacity(0.3), lineWidth: 1))
            .cornerRadius(8)
        case .paragraph:
            markdownText(block.text)
                .font(.system(size: 13))
                .textSelection(.enabled)
                .onTapGesture { copyToClipboard(block.text) }
        }
    }

    private func markdownText(_ text: String) -> Text {
        if let attr = try? AttributedString(markdown: text) {
            return Text(attr)
        }
        return Text(text)
    }

    private func cardPill(_ title: String, action: @escaping () -> Void) -> some View {
        Button(action: action) {
            Text(title)
                .font(.system(size: 10.5, weight: .semibold))
                .padding(.horizontal, 7)
                .padding(.vertical, 3)
                .background(Color.white.opacity(0.08))
                .cornerRadius(6)
        }
        .buttonStyle(.plain)
    }

    private func submitFollowUp() {
        let trimmed = followUpText.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !trimmed.isEmpty else { return }
        followUpText = ""
        showFollowUp = false
        onAction("FollowUp", trimmed)
    }

    private func copyToClipboard(_ value: String) {
        NSPasteboard.general.clearContents()
        NSPasteboard.general.setString(value, forType: .string)
    }
}

