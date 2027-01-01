using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace ReportStudio.BiAgent;

/// <summary>
/// Turns workspace knowledge documents (Markdown, text, HTML, Word, Excel, PowerPoint, CSV) into
/// plain text for the knowledge index. PDF is intentionally not supported in v1 (no bundled parser).
/// </summary>
public static class KnowledgeExtractor
{
    public static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".markdown", ".txt", ".csv", ".html", ".htm", ".docx", ".xlsx", ".xlsm", ".pptx"
    };

    public const long MaxFileBytes = 30L * 1024 * 1024;

    private static readonly Regex ScriptStyle = new(
        @"<(script|style)\b[^>]*>.*?</\1>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex TitleTag = new(
        @"<title\b[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex Tags = new(@"<[^>]+>", RegexOptions.Compiled);

    private static readonly Regex BlankLines = new(@"\n{3,}", RegexOptions.Compiled);

    public static bool IsSupported(string path) => SupportedExtensions.Contains(Path.GetExtension(path));

    public static string TitleFromPath(string path) => Path.GetFileNameWithoutExtension(path);

    /// <summary>Extracts text from one document; throws with a readable message on unsupported or broken files.</summary>
    public static (string Title, string Text) Extract(string path)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        var fallbackTitle = TitleFromPath(path);
        return ext switch
        {
            ".md" or ".markdown" => ExtractMarkdown(path, fallbackTitle),
            ".txt" => (fallbackTitle, Normalize(File.ReadAllText(path))),
            ".csv" => (fallbackTitle, Normalize(File.ReadAllText(path))),
            ".html" or ".htm" => ExtractHtml(path, fallbackTitle),
            ".docx" => ExtractDocx(path, fallbackTitle),
            ".xlsx" or ".xlsm" => ExtractXlsx(path, fallbackTitle),
            ".pptx" => ExtractPptx(path, fallbackTitle),
            _ => throw new NotSupportedException($"不支持的知识库文件类型：{ext}")
        };
    }

    private static (string Title, string Text) ExtractMarkdown(string path, string fallbackTitle)
    {
        var text = Normalize(File.ReadAllText(path));
        var title = fallbackTitle;
        foreach (var line in text.Split('\n'))
        {
            var trimmed = line.TrimStart();
            if (trimmed.StartsWith("# ", StringComparison.Ordinal) && trimmed.Length > 2)
            {
                title = trimmed[2..].Trim();
                break;
            }
        }
        return (title, text);
    }

    private static (string Title, string Text) ExtractHtml(string path, string fallbackTitle)
    {
        var raw = File.ReadAllText(path);
        var title = fallbackTitle;
        var titleMatch = TitleTag.Match(raw);
        if (titleMatch.Success)
        {
            var decoded = WebUtility.HtmlDecode(titleMatch.Groups[1].Value).Trim();
            if (decoded.Length > 0) title = decoded;
        }
        var body = ScriptStyle.Replace(raw, " ");
        body = Regex.Replace(body, @"<\s*(br|/p|/div|/h[1-6]|/li|/tr|/section|/article)\b[^>]*>", "\n",
            RegexOptions.IgnoreCase);
        body = Tags.Replace(body, " ");
        body = WebUtility.HtmlDecode(body);
        return (title, CleanLines(body));
    }

    private static (string Title, string Text) ExtractDocx(string path, string fallbackTitle)
    {
        using var document = WordprocessingDocument.Open(path, false);
        var body = document.MainDocumentPart?.Document?.Body;
        if (body is null) return (fallbackTitle, "");
        var builder = new StringBuilder();
        var title = fallbackTitle;
        foreach (var element in body.Elements())
        {
            if (element is Paragraph paragraph)
            {
                var text = string.Concat(paragraph.Descendants<Text>().Select(node => node.Text)).Trim();
                if (text.Length == 0)
                {
                    builder.AppendLine();
                    continue;
                }
                var styleId = paragraph.ParagraphProperties?.ParagraphStyleId?.Val?.Value ?? "";
                var level = HeadingLevel(styleId);
                if (level > 0)
                {
                    if (title == fallbackTitle) title = text;
                    builder.Append('#', Math.Clamp(level, 1, 6)).Append(' ').AppendLine(text);
                }
                else
                {
                    builder.AppendLine(text);
                }
            }
            else if (element is Table table)
            {
                foreach (var row in table.Elements<TableRow>())
                {
                    var cells = row.Elements<TableCell>()
                        .Select(cell => string.Join(" ", cell.Descendants<Text>().Select(node => node.Text)).Trim())
                        .ToList();
                    if (cells.Any(cell => cell.Length > 0)) builder.AppendLine(string.Join(" | ", cells));
                }
                builder.AppendLine();
            }
        }
        return (title, CleanLines(builder.ToString()));
    }

    private static int HeadingLevel(string? styleId)
    {
        var id = (styleId ?? "").Trim();
        if (id.Length == 0) return 0;
        if (!id.StartsWith("Heading", StringComparison.OrdinalIgnoreCase) &&
            !id.StartsWith("标题", StringComparison.Ordinal) &&
            !id.StartsWith("berschrift", StringComparison.OrdinalIgnoreCase))
            return 0;
        var digits = new string(id.Reverse().TakeWhile(char.IsDigit).Reverse().ToArray());
        return int.TryParse(digits, out var level) ? Math.Clamp(level, 1, 6) : 1;
    }

    private static (string Title, string Text) ExtractXlsx(string path, string fallbackTitle)
    {
        using var workbook = new XLWorkbook(path);
        var builder = new StringBuilder();
        const int maxRowsPerSheet = 3000;
        foreach (var sheet in workbook.Worksheets)
        {
            var range = sheet.RangeUsed();
            if (range is null) continue;
            var firstColumn = range.FirstColumn().ColumnNumber();
            var lastColumn = range.LastColumn().ColumnNumber();
            builder.Append("## 工作表：").AppendLine(sheet.Name);
            var rows = 0;
            foreach (var row in range.RowsUsed())
            {
                if (rows >= maxRowsPerSheet)
                {
                    builder.AppendLine("…（仅索引前 3000 行）");
                    break;
                }
                var values = new List<string>();
                for (var column = firstColumn; column <= lastColumn; column++)
                    values.Add(CellText(row.Cell(column)));
                if (values.All(value => value.Length == 0)) continue;
                builder.AppendLine(string.Join(" | ", values));
                rows++;
            }
            builder.AppendLine();
        }
        return (fallbackTitle, CleanLines(builder.ToString()));
    }

    private static string CellText(IXLCell cell)
    {
        try
        {
            if (cell.IsEmpty()) return "";
            var formatted = cell.GetFormattedString();
            if (!string.IsNullOrWhiteSpace(formatted)) return formatted.Trim();
        }
        catch
        {
            // Formula cells without a cached value can throw; fall back to the raw value below.
        }
        try
        {
            return cell.CachedValue.ToString()?.Trim() ?? "";
        }
        catch
        {
            return "";
        }
    }

    private static (string Title, string Text) ExtractPptx(string path, string fallbackTitle)
    {
        using var document = PresentationDocument.Open(path, false);
        var builder = new StringBuilder();
        var slideNumber = 1;
        var slides = document.PresentationPart?.SlideParts ?? Enumerable.Empty<SlidePart>();
        foreach (var slide in slides)
        {
            builder.Append("## Slide ").AppendLine(slideNumber.ToString());
            if (slide.Slide is not null)
            {
                foreach (var paragraph in slide.Slide.Descendants<DocumentFormat.OpenXml.Drawing.Paragraph>())
                {
                    var text = paragraph.InnerText?.Trim() ?? "";
                    if (text.Length > 0) builder.AppendLine(text);
                }
            }
            builder.AppendLine();
            slideNumber++;
        }
        return (fallbackTitle, CleanLines(builder.ToString()));
    }

    private static string Normalize(string text) =>
        (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n');

    private static string CleanLines(string text)
    {
        var lines = Normalize(text).Split('\n').Select(line => line.TrimEnd()).ToList();
        return BlankLines.Replace(string.Join("\n", lines), "\n\n").Trim();
    }
}
