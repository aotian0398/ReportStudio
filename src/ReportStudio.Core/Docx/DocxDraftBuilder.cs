using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace ReportStudio.Docx;

/// <summary>
/// Builds a clean starter Word document from a Markdown-style outline produced by the AI
/// assistant: headings, paragraphs, bullet/numbered lines and pipe tables become real Word
/// content. Placeholders such as {{m:id}} or {{#t:tableId}} are kept as literal text so the
/// document works as a ReportStudio template draft.
/// </summary>
public static class DocxDraftBuilder
{
    private static readonly Regex Heading = new(@"^(#{1,6})\s+(.*)$", RegexOptions.Compiled);
    private static readonly Regex Bullet = new(@"^\s*[-*+]\s+(.*)$", RegexOptions.Compiled);
    private static readonly Regex Numbered = new(@"^\s*(\d+)[.)]\s+(.*)$", RegexOptions.Compiled);
    private static readonly Regex TableSeparator = new(@"^\s*\|?\s*:?-{3,}:?\s*(\|\s*:?-{3,}:?\s*)+\|?\s*$", RegexOptions.Compiled);

    public static byte[] Build(string title, string markdown)
    {
        using var stream = new MemoryStream();
        using (var package = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document, true))
        {
            var main = package.AddMainDocumentPart();
            var body = new Body();
            main.Document = new Document(body);

            var lines = (markdown ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
            for (var i = 0; i < lines.Length;)
            {
                var line = lines[i];
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("```", StringComparison.Ordinal))
                {
                    i++;
                    continue;
                }

                if (trimmed.StartsWith('|') && i + 1 < lines.Length && TableSeparator.IsMatch(lines[i + 1]))
                {
                    var header = ParseRow(trimmed);
                    i += 2;
                    var rows = new List<List<string>>();
                    while (i < lines.Length && lines[i].Trim().StartsWith('|'))
                    {
                        rows.Add(ParseRow(lines[i].Trim()));
                        i++;
                    }
                    body.AppendChild(BuildTable(header, rows));
                    continue;
                }

                var heading = Heading.Match(trimmed);
                if (heading.Success)
                {
                    body.AppendChild(HeadingParagraph(heading.Groups[2].Value, heading.Groups[1].Value.Length));
                    i++;
                    continue;
                }

                var bullet = Bullet.Match(line);
                if (bullet.Success)
                {
                    var paragraph = new Paragraph();
                    AddInline(paragraph, "• " + bullet.Groups[1].Value.Trim());
                    body.AppendChild(paragraph);
                    i++;
                    continue;
                }

                var numbered = Numbered.Match(line);
                if (numbered.Success)
                {
                    var paragraph = new Paragraph();
                    AddInline(paragraph, numbered.Groups[1].Value + ". " + numbered.Groups[2].Value.Trim());
                    body.AppendChild(paragraph);
                    i++;
                    continue;
                }

                // A plain markdown paragraph: keep each source line as its own Word paragraph so a
                // template tag on its own line stays easy to find and edit in Word.
                var text = new Paragraph();
                AddInline(text, trimmed.TrimEnd('#').Trim());
                body.AppendChild(text);
                i++;
            }

            body.AppendChild(new SectionProperties(
                new PageSize { Width = 11906U, Height = 16838U },
                new PageMargin { Top = 1440, Right = 1440U, Bottom = 1440, Left = 1440U, Header = 720U, Footer = 720U, Gutter = 0U }));
            main.Document.Save();
        }
        return stream.ToArray();
    }

    private static Paragraph HeadingParagraph(string text, int level)
    {
        var size = level switch { 1 => "36", 2 => "30", 3 => "26", _ => "24" };
        var run = new Run(
            new RunProperties(new Bold(), new FontSize { Val = size }),
            new Text(text) { Space = SpaceProcessingModeValues.Preserve });
        return new Paragraph(run);
    }

    private static void AddInline(Paragraph paragraph, string text)
    {
        if (string.IsNullOrEmpty(text)) return;
        var parts = text.Split("**");
        for (var i = 0; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.Length == 0) continue;
            var run = new Run();
            if (i % 2 == 1) run.AppendChild(new RunProperties(new Bold()));
            run.AppendChild(new Text(part) { Space = SpaceProcessingModeValues.Preserve });
            paragraph.AppendChild(run);
        }
    }

    private static List<string> ParseRow(string line)
    {
        var text = line.Trim();
        if (text.StartsWith('|')) text = text[1..];
        if (text.EndsWith('|')) text = text[..^1];
        return text.Split('|').Select(cell => cell.Trim()).ToList();
    }

    private static Table BuildTable(List<string> header, List<List<string>> rows)
    {
        var columnCount = Math.Max(header.Count, rows.Count == 0 ? 0 : rows.Max(row => row.Count));
        if (columnCount == 0) columnCount = 1;

        var table = new Table(
            new TableProperties(
                new TableWidth { Width = "5000", Type = TableWidthUnitValues.Pct },
                new TableBorders(
                    new TopBorder { Val = BorderValues.Single, Size = 4, Color = "auto" },
                    new BottomBorder { Val = BorderValues.Single, Size = 4, Color = "auto" },
                    new LeftBorder { Val = BorderValues.Single, Size = 4, Color = "auto" },
                    new RightBorder { Val = BorderValues.Single, Size = 4, Color = "auto" },
                    new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4, Color = "auto" },
                    new InsideVerticalBorder { Val = BorderValues.Single, Size = 4, Color = "auto" })),
            new TableGrid(Enumerable.Range(0, columnCount).Select(_ => new GridColumn())));

        table.AppendChild(BuildRow(header, columnCount, bold: true));
        foreach (var row in rows) table.AppendChild(BuildRow(row, columnCount, bold: false));
        return table;
    }

    private static TableRow BuildRow(List<string> cells, int columnCount, bool bold)
    {
        var row = new TableRow();
        for (var i = 0; i < columnCount; i++)
        {
            var text = i < cells.Count ? cells[i] : "";
            var paragraph = new Paragraph();
            if (bold)
            {
                var run = new Run(
                    new RunProperties(new Bold()),
                    new Text(text) { Space = SpaceProcessingModeValues.Preserve });
                paragraph.AppendChild(run);
            }
            else
            {
                AddInline(paragraph, text);
            }
            row.AppendChild(new TableCell(paragraph));
        }
        return row;
    }
}
