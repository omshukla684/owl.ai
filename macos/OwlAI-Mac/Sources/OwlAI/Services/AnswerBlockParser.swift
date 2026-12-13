import Foundation

public enum AnswerBlockKind {
    case heading
    case bullet
    case code
    case paragraph
}

public struct AnswerBlock: Identifiable {
    public let id = UUID()
    public let kind: AnswerBlockKind
    public let text: String
    public let language: String?
}

public enum AnswerBlockParser {
    public static func parse(_ markdown: String) -> [AnswerBlock] {
        guard !markdown.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return [] }

        let lines = markdown.replacingOccurrences(of: "\r\n", with: "\n").components(separatedBy: "\n")
        var blocks: [AnswerBlock] = []
        var inCode = false
        var codeLang = ""
        var codeLines: [String] = []
        var paraLines: [String] = []

        func flushParagraph() {
            if !paraLines.isEmpty {
                blocks.append(AnswerBlock(kind: .paragraph, text: paraLines.joined(separator: " "), language: nil))
                paraLines.removeAll()
            }
        }

        for raw in lines {
            let trimmed = raw.trimmingCharacters(in: .whitespaces)
            if trimmed.hasPrefix("```") {
                if !inCode {
                    flushParagraph()
                    inCode = true
                    codeLang = String(trimmed.dropFirst(3)).trimmingCharacters(in: .whitespaces)
                    codeLines.removeAll()
                } else {
                    blocks.append(AnswerBlock(kind: .code, text: codeLines.joined(separator: "\n"), language: codeLang))
                    inCode = false
                    codeLang = ""
                    codeLines.removeAll()
                }
                continue
            }

            if inCode {
                codeLines.append(raw)
                continue
            }

            if trimmed.isEmpty {
                flushParagraph()
                continue
            }

            if trimmed.hasPrefix("### ") || trimmed.hasPrefix("## ") || trimmed.hasPrefix("# ") {
                flushParagraph()
                let title = trimmed.drop(while: { $0 == "#" || $0 == " " })
                blocks.append(AnswerBlock(kind: .heading, text: String(title), language: nil))
                continue
            }

            if let bullet = extractBullet(trimmed) {
                flushParagraph()
                blocks.append(AnswerBlock(kind: .bullet, text: bullet, language: nil))
                continue
            }

            paraLines.append(trimmed)
        }

        if inCode && !codeLines.isEmpty {
            blocks.append(AnswerBlock(kind: .code, text: codeLines.joined(separator: "\n"), language: codeLang))
        }
        flushParagraph()
        return blocks
    }

    private static func extractBullet(_ trimmed: String) -> String? {
        for prefix in ["- ", "* ", "• "] {
            if trimmed.hasPrefix(prefix) {
                return String(trimmed.dropFirst(prefix.count)).trimmingCharacters(in: .whitespaces)
            }
        }
        if let range = trimmed.range(of: #"^\d{1,2}\.\s+"#, options: .regularExpression) {
            return String(trimmed[range.upperBound...]).trimmingCharacters(in: .whitespaces)
        }
        return nil
    }
}

