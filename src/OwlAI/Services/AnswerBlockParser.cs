using System.Text;

namespace OwlAI.Services;

public enum AnswerBlockKind
{
    Heading,
    Bullet,
    Code,
    Paragraph
}

public sealed record AnswerBlock(AnswerBlockKind Kind, string Text, string? Language = null);

public enum InlineSpanKind
{
    Normal,
    Bold,
    Code
}

public sealed record InlineSpan(InlineSpanKind Kind, string Text);

public static class AnswerBlockParser
{
    public static IReadOnlyList<AnswerBlock> Parse(string markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown))
            return [];

        var blocks = new List<AnswerBlock>();
        string[] lines = markdown.Replace("\r\n", "\n").Split('\n');

        bool inCode = false;
        string codeLang = string.Empty;
        var codeSb = new StringBuilder();
        var paraSb = new StringBuilder();

        void FlushParagraph()
        {
            if (paraSb.Length > 0)
            {
                blocks.Add(new AnswerBlock(AnswerBlockKind.Paragraph, paraSb.ToString().Trim()));
                paraSb.Clear();
            }
        }

        foreach (string rawLine in lines)
        {
            string trimmed = rawLine.Trim();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                if (!inCode)
                {
                    FlushParagraph();
                    inCode = true;
                    codeLang = trimmed[3..].Trim();
                    codeSb.Clear();
                }
                else
                {
                    blocks.Add(new AnswerBlock(AnswerBlockKind.Code, codeSb.ToString().TrimEnd(), codeLang));
                    inCode = false;
                    codeLang = string.Empty;
                    codeSb.Clear();
                }
                continue;
            }

            if (inCode)
            {
                codeSb.AppendLine(rawLine);
                continue;
            }

            if (string.IsNullOrWhiteSpace(trimmed))
            {
                FlushParagraph();
                continue;
            }

            if (trimmed.StartsWith("### ", StringComparison.Ordinal) ||
                trimmed.StartsWith("## ", StringComparison.Ordinal) ||
                trimmed.StartsWith("# ", StringComparison.Ordinal))
            {
                FlushParagraph();
                string headingText = trimmed.TrimStart('#', ' ');
                blocks.Add(new AnswerBlock(AnswerBlockKind.Heading, headingText));
                continue;
            }

            if (IsBulletLine(trimmed, out string bulletContent))
            {
                FlushParagraph();
                blocks.Add(new AnswerBlock(AnswerBlockKind.Bullet, bulletContent));
                continue;
            }

            if (paraSb.Length > 0)
                paraSb.Append(' ');
            paraSb.Append(trimmed);
        }

        if (inCode && codeSb.Length > 0)
        {
            // Streaming code block not yet closed
            blocks.Add(new AnswerBlock(AnswerBlockKind.Code, codeSb.ToString().TrimEnd(), codeLang));
        }

        FlushParagraph();
        return blocks;
    }

    public static IReadOnlyList<InlineSpan> ParseInlines(string text)
    {
        if (string.IsNullOrEmpty(text))
            return [];

        var spans = new List<InlineSpan>();
        int i = 0;
        var normal = new StringBuilder();

        void FlushNormal()
        {
            if (normal.Length > 0)
            {
                spans.Add(new InlineSpan(InlineSpanKind.Normal, normal.ToString()));
                normal.Clear();
            }
        }

        while (i < text.Length)
        {
            if (i + 1 < text.Length && text[i] == '*' && text[i + 1] == '*')
            {
                int close = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (close > i + 2)
                {
                    FlushNormal();
                    spans.Add(new InlineSpan(InlineSpanKind.Bold, text[(i + 2)..close]));
                    i = close + 2;
                    continue;
                }
            }

            if (text[i] == '`')
            {
                int close = text.IndexOf('`', i + 1);
                if (close > i + 1)
                {
                    FlushNormal();
                    spans.Add(new InlineSpan(InlineSpanKind.Code, text[(i + 1)..close]));
                    i = close + 1;
                    continue;
                }
            }

            normal.Append(text[i]);
            i++;
        }

        FlushNormal();
        return spans;
    }

    private static bool IsBulletLine(string trimmed, out string content)
    {
        if (trimmed.StartsWith("- ", StringComparison.Ordinal) ||
            trimmed.StartsWith("* ", StringComparison.Ordinal) ||
            trimmed.StartsWith("• ", StringComparison.Ordinal))
        {
            content = trimmed[2..].Trim();
            return true;
        }

        int dotIdx = trimmed.IndexOf(". ", StringComparison.Ordinal);
        if (dotIdx is >= 1 and <= 2 && int.TryParse(trimmed[..dotIdx], out _))
        {
            content = trimmed[(dotIdx + 2)..].Trim();
            return true;
        }

        content = string.Empty;
        return false;
    }
}

