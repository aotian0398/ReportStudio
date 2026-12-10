using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Wordprocessing;
using ReportStudio.Rendering;

namespace ReportStudio.Docx;

/// <summary>A replacement for one tag; <see cref="Color"/> is a hex RGB value (null keeps the run colour).</summary>
public readonly record struct TagReplacement(string Text, string? Color = null)
{
    public static implicit operator TagReplacement(string text) => new(text);
}

public static class TagText
{
    public static readonly Regex TagRegex = new(@"\{\{\s*([^{}]+?)\s*\}\}", RegexOptions.Compiled);

    public static string Text(Paragraph paragraph) =>
        string.Concat(paragraph.Descendants<Text>().Select(t => t.Text));

    /// <summary>Replaces tags in place; text-only variant of <see cref="ReplaceColored"/>.</summary>
    public static int Replace(Paragraph paragraph, Func<string, string?> resolve) =>
        ReplaceColored(paragraph, tag =>
        {
            var text = resolve(tag);
            return text is null ? (TagReplacement?)null : new TagReplacement(text);
        });

    /// <summary>
    /// Replaces tags, optionally colouring the produced text. A coloured replacement is split into
    /// its own run so neighbouring text keeps its formatting.
    /// </summary>
    public static int ReplaceColored(Paragraph paragraph, Func<string, TagReplacement?> resolve)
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
                if (replacement is not { } value) continue;
                ReplaceSpan(nodes, m.Index, m.Index + m.Length, value.Text,
                    string.IsNullOrWhiteSpace(value.Color) ? null : value.Color);
                changed = true;
                count++;
            }
            if (!changed) break;
        }
        return count;
    }

    private static void ReplaceSpan(List<Text> nodes, int start, int end, string replacement, string? color)
    {
        if (color is not null && TryReplaceColored(nodes, start, end, replacement, color)) return;
        ReplaceSpanPlain(nodes, start, end, replacement);
    }

    private static (int StartIndex, int EndIndex, int StartOffset, int EndOffset)? Locate(
        List<Text> nodes, int start, int end)
    {
        var startIndex = -1;
        var endIndex = -1;
        var cursor = 0;
        var startOffset = 0;
        var endOffset = 0;

        for (var i = 0; i < nodes.Count; i++)
        {
            var len = (nodes[i].Text ?? "").Length;
            if (startIndex < 0 && start < cursor + len) { startIndex = i; startOffset = start - cursor; }
            if (endIndex < 0 && end <= cursor + len) { endIndex = i; endOffset = end - cursor; }
            cursor += len;
        }
        if (startIndex < 0) return null;
        if (endIndex < 0)
        {
            endIndex = nodes.Count - 1;
            endOffset = (nodes[^1].Text ?? "").Length;
        }
        return (startIndex, endIndex, startOffset, endOffset);
    }

    /// <summary>
    /// Splits the span into prefix / coloured value / suffix runs. Returns false when the XML shape
    /// is unexpected, so the caller falls back to a plain replacement.
    /// </summary>
    private static bool TryReplaceColored(List<Text> nodes, int start, int end, string replacement, string color)
    {
        if (Locate(nodes, start, end) is not { } span) return false;

        var (startIndex, endIndex, startOffset, endOffset) = span;
        if (nodes[startIndex].Parent is not Run startRun || startRun.Parent is null) return false;
        if (nodes[endIndex].Parent is not Run endRun) return false;

        var prefix = (nodes[startIndex].Text ?? "")[..startOffset];
        var suffix = (nodes[endIndex].Text ?? "")[endOffset..];

        var valueRun = CloneRunShell(startRun, replacement);
        ColorSpec.ApplyColor(valueRun, color);

        nodes[startIndex].Text = prefix;
        Preserve(nodes[startIndex]);
        for (var i = startIndex + 1; i < endIndex; i++) nodes[i].Text = "";

        if (startIndex == endIndex)
        {
            startRun.InsertAfterSelf(valueRun);
            if (suffix.Length > 0)
            {
                var suffixRun = CloneRunShell(startRun, suffix);
                valueRun.InsertAfterSelf(suffixRun);
            }
            return true;
        }

        nodes[endIndex].Text = suffix;
        Preserve(nodes[endIndex]);
        startRun.InsertAfterSelf(valueRun);
        return true;
    }

    /// <summary>An empty copy of <paramref name="source"/> (same run properties) holding one text node.</summary>
    private static Run CloneRunShell(Run source, string text)
    {
        var clone = (Run)source.CloneNode(false);
        if (source.RunProperties is not null) clone.Append(source.RunProperties.CloneNode(true));

        var node = new Text(text);
        if (text.Length > 0 && (char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1])))
            node.Space = DocumentFormat.OpenXml.SpaceProcessingModeValues.Preserve;
        clone.Append(node);
        return clone;
    }

    private static void ReplaceSpanPlain(List<Text> nodes, int start, int end, string replacement)
    {
        if (Locate(nodes, start, end) is not { } span) return;

        var (startIndex, endIndex, startOffset, endOffset) = span;
        var texts = nodes.Select(n => n.Text ?? "").ToArray();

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
