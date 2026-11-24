using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Wordprocessing;

namespace ReportStudio.Docx;

public static class TagText
{
    public static readonly Regex TagRegex = new(@"\{\{\s*([^{}]+?)\s*\}\}", RegexOptions.Compiled);

    public static string Text(Paragraph paragraph) =>
        string.Concat(paragraph.Descendants<Text>().Select(t => t.Text));

    public static int Replace(Paragraph paragraph, Func<string, string?> resolve)
    {
        var count = 0;
        // Repeat until stable: replacements can join previously split text.
        for (var pass = 0; pass < 3; pass++)
        {
            var nodes = paragraph.Descendants<Text>().ToList();
            var full = string.Concat(nodes.Select(n => n.Text));
            if (full.Length == 0) break;
            var matches = TagRegex.Matches(full);
            if (matches.Count == 0) break;

            var changed = false;
            for (var i = matches.Count - 1; i >= 0; i--)
            {
                var m = matches[i];
                var replacement = resolve(m.Groups[1].Value.Trim());
                if (replacement is null) continue;
                ReplaceSpan(nodes, m.Index, m.Index + m.Length, replacement);
                changed = true;
                count++;
            }
            if (!changed) break;
        }
        return count;
    }

    private static void ReplaceSpan(List<Text> nodes, int start, int end, string replacement)
    {
        var texts = nodes.Select(n => n.Text ?? "").ToArray();
        var startIndex = -1;
        var endIndex = -1;
        var cursor = 0;
        var startOffset = 0;
        var endOffset = 0;

        for (var i = 0; i < nodes.Count; i++)
        {
            var len = texts[i].Length;
            if (startIndex < 0 && start < cursor + len) { startIndex = i; startOffset = start - cursor; }
            if (endIndex < 0 && end <= cursor + len) { endIndex = i; endOffset = end - cursor; }
            cursor += len;
        }
        if (startIndex < 0) return;
        if (endIndex < 0) { endIndex = nodes.Count - 1; endOffset = texts[^1].Length; }

        if (startIndex == endIndex)
        {
            nodes[startIndex].Text = texts[startIndex][..startOffset] + replacement + texts[startIndex][endOffset..];
            Preserve(nodes[startIndex]);
            return;
        }

        nodes[startIndex].Text = texts[startIndex][..startOffset] + replacement;
        Preserve(nodes[startIndex]);
        nodes[endIndex].Text = texts[endIndex][endOffset..];
        Preserve(nodes[endIndex]);
        for (var i = startIndex + 1; i < endIndex; i++)
            nodes[i].Text = "";
    }

    private static void Preserve(Text node)
    {
        var value = node.Text ?? "";
        node.Space = value.Length > 0 && (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]))
            ? DocumentFormat.OpenXml.SpaceProcessingModeValues.Preserve
            : null;
    }

    public static (string Name, string? Format) SplitFormat(string tag)
    {
        var idx = tag.IndexOf('|');
        return idx < 0 ? (tag.Trim(), null) : (tag[..idx].Trim(), tag[(idx + 1)..].Trim());
    }

    public static string Snippet(string text, int max = 60)
    {
        var t = text.Replace("\r", " ").Replace("\n", " ").Trim();
        return t.Length <= max ? t : t[..max] + "…";
    }

    public static string NormalizeText(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            if (ch is '\r' or '\n' or '\t') sb.Append(' ');
            else sb.Append(ch);
        }
        return sb.ToString();
    }
}
