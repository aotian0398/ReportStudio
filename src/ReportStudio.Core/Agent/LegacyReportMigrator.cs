using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ClosedXML.Excel;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using ReportStudio.Docx;
using ReportStudio.Localization;
using ReportStudio.Models;
using ReportStudio.Storage;

namespace ReportStudio.Agent;

public sealed class LegacyTokenMapping
{
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    /// <summary>metric | table | parameter</summary>
    public string Kind { get; set; } = "";
    public string TargetId { get; set; } = "";
    public string TargetName { get; set; } = "";
    public int Count { get; set; } = 1;
}

public sealed class LegacyMigrationIssue
{
    public string Severity { get; set; } = "error";
    public string Code { get; set; } = "";
    public string Message { get; set; } = "";
    public string? Token { get; set; }
    public string? Suggestion { get; set; }
    public string? Location { get; set; }
}

/// <summary>Result of migrating one legacy report/template file into a ReportStudio draft.</summary>
public sealed class LegacyMigrationResult
{
    public string SourceType { get; set; } = "";
    public string SourceName { get; set; } = "";
    public string Title { get; set; } = "";
    public string Project { get; set; } = "";
    /// <summary>docx | pptx | html | "" (empty when only a datasource draft was extracted).</summary>
    public string TemplateFormat { get; set; } = "";
    public string? TemplateContent { get; set; }
    public string? TemplateBase64 { get; set; }
    public string? Outline { get; set; }
    public int TagCount { get; set; }
    public int AppliedCount { get; set; }
    public List<LegacyTokenMapping> Mappings { get; set; } = new();
    public List<LegacyMigrationIssue> Issues { get; set; } = new();
    public List<string> Notes { get; set; } = new();
    /// <summary>Extracted inline datasource draft for legacy Excel reports.</summary>
    public JsonObject? DatasourceDraft { get; set; }
    public List<string> SheetNames { get; set; } = new();
}

/// <summary>
/// Legacy report/template migration: reads an uploaded DOCX / PPTX / HTML / XLSX file and
/// produces a reviewable ReportStudio draft. For templated documents with placeholders the
/// original layout is preserved and legacy tokens (${x}, [[x]], plain {{x}}) or broken
/// ReportStudio tags are mapped to real workspace ids. Static DOCX/PPTX files are converted to a
/// clean template outline. Legacy XLSX reports are extracted to an inline datasource draft.
/// Nothing is saved or modified in the workspace.
/// </summary>
public sealed class LegacyReportMigrator
{
    private static readonly Regex TokenRegex = new(@"\{\{[^{}]+\}\}|\$\{[^{}]+\}|\[\[[^\[\]]+\]\]", RegexOptions.Compiled);
    private readonly ReportStore _store;

    public LegacyReportMigrator(ReportStore store) => _store = store;

    public LegacyMigrationResult Migrate(byte[] bytes, string extension, string sourceName,
        string? project, string? targetFormat = null)
    {
        var ext = (extension ?? "").Trim().ToLowerInvariant();
        var normalizedProject = string.IsNullOrWhiteSpace(project) ? ProjectDefaults.DefaultName : ProjectDefaults.Normalize(project);
        var title = CleanTitle(Path.GetFileNameWithoutExtension(sourceName), ext);
        var result = new LegacyMigrationResult
        {
            SourceType = ext.TrimStart('.'),
            SourceName = sourceName,
            Title = title,
            Project = normalizedProject
        };
        switch (ext)
        {
            case ".docx":
                MigrateDocx(bytes, result);
                break;
            case ".pptx":
                MigratePptx(bytes, result);
                break;
            case ".html":
            case ".htm":
                MigrateHtml(Encoding.UTF8.GetString(bytes), result);
                break;
            case ".xlsx":
            case ".xlsm":
                MigrateXlsx(bytes, result);
                break;
            default:
                throw new InvalidOperationException(Loc.T("旧报表迁移暂不支持该文件类型：{0}", ext));
        }
        return result;
    }

    // ---------------------------------------------------------------- DOCX

    private void MigrateDocx(byte[] bytes, LegacyMigrationResult result)
    {
        var outline = ExtractDocxOutline(bytes);
        result.Outline = outline;
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var match in CollectTokens(outline))
            ResolveToken(match, html: false, result, map, seen, Loc.T("正文"));
        result.TagCount = seen.Count;

        if (map.Count > 0 || result.TagCount > 0)
        {
            var migrated = map.Count > 0 ? ReplaceDocxTokens(bytes, map) : bytes;
            result.TemplateFormat = "docx";
            result.TemplateBase64 = Convert.ToBase64String(migrated);
            result.Notes.Add(result.AppliedCount > 0
                ? Loc.T("已保留原 DOCX 版式，并将 {0} 个占位符迁移为 ReportStudio 语法。", result.AppliedCount)
                : Loc.T("已保留原 DOCX 版式；检测到的 ReportStudio 占位符均有效。"));
            return;
        }

        // No placeholders: rebuild a clean editable template outline from the legacy document.
        result.TemplateFormat = "docx";
        result.TemplateBase64 = Convert.ToBase64String(DocxDraftBuilder.Build(result.Title, outline, "default"));
        result.Notes.Add(Loc.T("原文档未检测到占位符，已按标题、段落和表格结构重建为 DOCX 模板初稿；请补充 ReportStudio 占位符后再使用。"));
    }

    private static string ExtractDocxOutline(byte[] bytes)
    {
        var temp = Path.Combine(Path.GetTempPath(), "rs-legacy-" + Guid.NewGuid().ToString("N") + ".docx");
        try
        {
            File.WriteAllBytes(temp, bytes);
            using var document = WordprocessingDocument.Open(temp, false);
            var main = document.MainDocumentPart;
            var body = main?.Document.Body;
            if (body is null) return "";
            var sb = new StringBuilder();
            foreach (var element in body.Elements())
            {
                if (element is Paragraph paragraph)
                {
                    var text = TagText.Text(paragraph).Trim();
                    if (text.Length == 0) continue;
                    var level = HeadingLevel(paragraph);
                    if (level > 0) sb.AppendLine(new string('#', Math.Clamp(level, 1, 4)) + " " + text);
                    else sb.AppendLine(text);
                    sb.AppendLine();
                }
                else if (element is Table table)
                {
                    var rows = table.Elements<TableRow>().Select(row =>
                        row.Elements<TableCell>().Select(cell => string.Join(" ",
                            cell.Descendants<Paragraph>().Select(TagText.Text).Where(text => !string.IsNullOrWhiteSpace(text)))
                            .Trim().Replace("|", "\\|")).ToList()).ToList();
                    if (rows.Count == 0) continue;
                    var width = rows.Max(row => row.Count);
                    for (var i = 0; i < rows.Count; i++)
                    {
                        var cells = rows[i];
                        while (cells.Count < width) cells.Add("");
                        sb.AppendLine("| " + string.Join(" | ", cells.Take(width)) + " |");
                        if (i == 0) sb.AppendLine("| " + string.Join(" | ", Enumerable.Repeat("---", width)) + " |");
                    }
                    sb.AppendLine();
                }
            }
            return sb.ToString().Trim();
        }
        finally
        {
            try { File.Delete(temp); } catch { /* best effort */ }
        }
    }

    private static int HeadingLevel(Paragraph paragraph)
    {
        var styleId = paragraph.ParagraphProperties?.ParagraphStyleId?.Val?.Value ?? "";
        var styleName = paragraph.ParagraphProperties?.ParagraphStyleId?.InnerText ?? "";
        var text = styleId + " " + styleName;
        if (text.Contains("Title", StringComparison.OrdinalIgnoreCase)) return 1;
        var match = Regex.Match(text, @"(?:Heading|标题)\s*(\d)", RegexOptions.IgnoreCase);
        if (match.Success && int.TryParse(match.Groups[1].Value, out var level) && level > 0) return level;
        return text.Contains("Heading", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }

    private static byte[] ReplaceDocxTokens(byte[] bytes, Dictionary<string, string> map)
    {
        var temp = Path.Combine(Path.GetTempPath(), "rs-legacy-" + Guid.NewGuid().ToString("N") + ".docx");
        try
        {
            File.WriteAllBytes(temp, bytes);
            using (var document = WordprocessingDocument.Open(temp, true))
            {
                var main = document.MainDocumentPart;
                if (main is null) return bytes;
                var paragraphs = new List<Paragraph>();
                if (main.Document.Body is not null) paragraphs.AddRange(main.Document.Body.Descendants<Paragraph>());
                foreach (var header in main.HeaderParts)
                    if (header.Header is not null) paragraphs.AddRange(header.Header.Descendants<Paragraph>());
                foreach (var footer in main.FooterParts)
                    if (footer.Footer is not null) paragraphs.AddRange(footer.Footer.Descendants<Paragraph>());
                foreach (var paragraph in paragraphs) ReplaceParagraphTokens(paragraph, map);
                main.Document.Save();
            }
            return File.ReadAllBytes(temp);
        }
        finally
        {
            try { File.Delete(temp); } catch { /* best effort */ }
        }
    }

    private static void ReplaceParagraphTokens(Paragraph paragraph, Dictionary<string, string> map)
    {
        for (var pass = 0; pass < 3; pass++)
        {
            var nodes = paragraph.Descendants<Text>().ToList();
            var full = string.Concat(nodes.Select(node => node.Text ?? ""));
            if (full.Length == 0) break;
            var matches = TokenRegex.Matches(full);
            if (matches.Count == 0) break;
            var changed = false;
            for (var i = matches.Count - 1; i >= 0; i--)
            {
                var match = matches[i];
                if (!map.TryGetValue(match.Value, out var replacement)) continue;
                if (ReplaceSpan(nodes, match.Index, match.Index + match.Length, replacement)) changed = true;
            }
            if (!changed) break;
        }
    }

    private static bool ReplaceSpan(List<Text> nodes, int start, int end, string replacement)
    {
        var startIndex = -1;
        var endIndex = -1;
        var cursor = 0;
        var startOffset = 0;
        var endOffset = 0;
        for (var i = 0; i < nodes.Count; i++)
        {
            var length = (nodes[i].Text ?? "").Length;
            if (startIndex < 0 && start < cursor + length) { startIndex = i; startOffset = start - cursor; }
            if (endIndex < 0 && end <= cursor + length) { endIndex = i; endOffset = end - cursor; }
            cursor += length;
        }
        if (startIndex < 0) return false;
        if (endIndex < 0) { endIndex = nodes.Count - 1; endOffset = (nodes[^1].Text ?? "").Length; }
        var texts = nodes.Select(node => node.Text ?? "").ToArray();
        if (startIndex == endIndex)
        {
            nodes[startIndex].Text = texts[startIndex][..startOffset] + replacement + texts[startIndex][endOffset..];
            Preserve(nodes[startIndex]);
            return true;
        }
        nodes[startIndex].Text = texts[startIndex][..startOffset] + replacement;
        Preserve(nodes[startIndex]);
        nodes[endIndex].Text = texts[endIndex][endOffset..];
        Preserve(nodes[endIndex]);
        for (var i = startIndex + 1; i < endIndex; i++) nodes[i].Text = "";
        return true;
    }

    private static void Preserve(Text node)
    {
        var value = node.Text ?? "";
        node.Space = value.Length > 0 && (char.IsWhiteSpace(value[0]) || char.IsWhiteSpace(value[^1]))
            ? DocumentFormat.OpenXml.SpaceProcessingModeValues.Preserve
            : null;
    }

    // ---------------------------------------------------------------- PPTX

    private void MigratePptx(byte[] bytes, LegacyMigrationResult result)
    {
        var outline = ExtractPptxOutline(bytes);
        result.Outline = outline;
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var match in CollectTokens(outline))
            ResolveToken(match, html: false, result, map, seen, Loc.T("幻灯片"), pptx: true);
        result.TagCount = seen.Count;
        if (map.Count > 0 || result.TagCount > 0)
        {
            result.TemplateFormat = "pptx";
            result.TemplateBase64 = Convert.ToBase64String(map.Count > 0 ? ReplacePptxTokens(bytes, map) : bytes);
            result.Notes.Add(result.AppliedCount > 0
                ? Loc.T("已保留原 PPTX 版式，并将 {0} 个占位符迁移为 ReportStudio 语法。", result.AppliedCount)
                : Loc.T("已保留原 PPTX 版式；检测到的 ReportStudio 占位符均有效。"));
            return;
        }
        result.TemplateFormat = "docx";
        result.TemplateBase64 = Convert.ToBase64String(DocxDraftBuilder.Build(result.Title, outline, "default"));
        result.Notes.Add(Loc.T("原 PPTX 未检测到占位符，已按幻灯片文本结构生成 DOCX 模板初稿；如需保留 PPTX 版式，请在幻灯片中补充占位符后重新上传。"));
    }

    private static string ExtractPptxOutline(byte[] bytes)
    {
        var temp = Path.Combine(Path.GetTempPath(), "rs-legacy-" + Guid.NewGuid().ToString("N") + ".pptx");
        try
        {
            File.WriteAllBytes(temp, bytes);
            using var document = PresentationDocument.Open(temp, false);
            var part = document.PresentationPart;
            if (part is null) return "";
            var sb = new StringBuilder();
            var index = 0;
            foreach (var slidePart in part.SlideParts)
            {
                index++;
                sb.AppendLine($"## {Loc.T("幻灯片 {0}", index)}");
                foreach (var paragraph in slidePart.Slide.Descendants<DocumentFormat.OpenXml.Drawing.Paragraph>())
                {
                    var text = string.Concat(paragraph.Descendants<DocumentFormat.OpenXml.Drawing.Text>()
                        .Select(node => node.Text ?? "")).Trim();
                    if (text.Length > 0) sb.AppendLine(text);
                }
                sb.AppendLine();
            }
            return sb.ToString().Trim();
        }
        finally
        {
            try { File.Delete(temp); } catch { /* best effort */ }
        }
    }

    private static byte[] ReplacePptxTokens(byte[] bytes, Dictionary<string, string> map)
    {
        var temp = Path.Combine(Path.GetTempPath(), "rs-legacy-" + Guid.NewGuid().ToString("N") + ".pptx");
        try
        {
            File.WriteAllBytes(temp, bytes);
            using (var document = PresentationDocument.Open(temp, true))
            {
                var part = document.PresentationPart;
                if (part is null) return bytes;
                foreach (var slidePart in part.SlideParts)
                    ReplacePptxNodes(slidePart.Slide.Descendants<DocumentFormat.OpenXml.Drawing.Text>(), map);
                foreach (var slidePart in part.SlideParts)
                    if (slidePart.NotesSlidePart is { NotesSlide: not null } notes)
                        ReplacePptxNodes(notes.NotesSlide.Descendants<DocumentFormat.OpenXml.Drawing.Text>(), map);
                part.Presentation.Save();
            }
            return File.ReadAllBytes(temp);
        }
        finally
        {
            try { File.Delete(temp); } catch { /* best effort */ }
        }
    }

    private static void ReplacePptxNodes(IEnumerable<DocumentFormat.OpenXml.Drawing.Text> nodes,
        Dictionary<string, string> map)
    {
        foreach (var node in nodes)
        {
            var value = node.Text ?? "";
            if (value.IndexOf("{{", StringComparison.Ordinal) < 0 &&
                value.IndexOf("${", StringComparison.Ordinal) < 0 &&
                value.IndexOf("[[", StringComparison.Ordinal) < 0) continue;
            var updated = TokenRegex.Replace(value, match => map.TryGetValue(match.Value, out var replacement) ? replacement : match.Value);
            if (!string.Equals(updated, value, StringComparison.Ordinal)) node.Text = updated;
        }
    }

    // ---------------------------------------------------------------- HTML

    private void MigrateHtml(string html, LegacyMigrationResult result)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in TokenRegex.Matches(html))
            ResolveToken(match.Value, html: true, result, map, seen, LineLocation(html, match.Index));
        result.TagCount = seen.Count;
        var migrated = TokenRegex.Replace(html, match => map.TryGetValue(match.Value, out var replacement) ? replacement : match.Value);
        result.TemplateFormat = "html";
        result.TemplateContent = migrated;
        result.Outline = TextPreview(html);
        result.Notes.Add(result.AppliedCount > 0
            ? Loc.T("已将 {0} 个占位符迁移为 ReportStudio HTML 模板语法，并生成 HTML 模板初稿。", result.AppliedCount)
            : Loc.T("未检测到旧占位符；已按原 HTML 结构生成模板初稿，请确认度量/表格占位符。"));
    }

    // ---------------------------------------------------------------- XLSX

    private void MigrateXlsx(byte[] bytes, LegacyMigrationResult result)
    {
        using var stream = new MemoryStream(bytes);
        using var workbook = new XLWorkbook(stream);
        result.SheetNames = workbook.Worksheets.Select(sheet => sheet.Name).ToList();
        var sheet = workbook.Worksheets.FirstOrDefault()
                    ?? throw new InvalidOperationException(Loc.T("工作簿中没有工作表。"));
        var range = sheet.RangeUsed();
        if (range is null) throw new InvalidOperationException(Loc.T("工作表「{0}」没有可读取的数据。", sheet.Name));
        var firstRow = range.FirstRowUsed()?.RowNumber() ?? 1;
        var firstColumn = range.FirstColumnUsed()?.ColumnNumber() ?? 1;
        var columnCount = Math.Min(range.ColumnCount(), 40);
        var rowCount = Math.Min(range.RowCount(), 201);
        var headers = new List<string>();
        for (var c = 0; c < columnCount; c++)
        {
            var value = CellText(sheet.Cell(firstRow, firstColumn + c)).Trim();
            if (value.Length == 0) value = "列" + (c + 1).ToString(CultureInfo.InvariantCulture);
            var unique = value;
            var suffix = 2;
            while (headers.Contains(unique, StringComparer.OrdinalIgnoreCase)) unique = value + "_" + suffix++;
            headers.Add(unique);
        }
        var rows = new List<List<string?>>();
        for (var r = 1; r < rowCount; r++)
        {
            var row = new List<string?>();
            var any = false;
            for (var c = 0; c < columnCount; c++)
            {
                var text = CellText(sheet.Cell(firstRow + r, firstColumn + c));
                if (text.Length > 0) any = true;
                row.Add(text.Length > 0 ? text : null);
            }
            if (any) rows.Add(row);
        }
        var columns = new List<InlineColumn>();
        for (var c = 0; c < columnCount; c++)
        {
            var values = rows.Select(row => row[c]).Where(value => !string.IsNullOrWhiteSpace(value)).ToList();
            var type = "Text";
            if (values.Count > 0 && values.All(value => double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out _))) type = "Number";
            else if (values.Count > 0 && values.All(value => DateTime.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.None, out _))) type = "Date";
            columns.Add(new InlineColumn { Name = headers[c], Type = type });
        }
        var datasource = new DataSourceDefinition
        {
            Id = "ds_legacy_" + Guid.NewGuid().ToString("N")[..8],
            Name = result.Title,
            Project = result.Project,
            Description = Loc.T("由 Excel 旧报表「{0}」提取的数据源草稿（{1} 行示例）", result.SourceName, rows.Count),
            Type = "inline",
            InlineColumns = columns,
            InlineRows = rows
        };
        result.DatasourceDraft = JsonSerializer.SerializeToNode(datasource, AgentJson.Options) as JsonObject;
        result.TemplateFormat = "";
        result.Outline = $"| {string.Join(" | ", headers)} |\n| {string.Join(" | ", Enumerable.Repeat("---", headers.Count))} |";
        result.Notes.Add(Loc.T("已从工作表「{0}」提取 {1} 列 × {2} 行示例，生成内联数据源草稿（最多 200 行）。", sheet.Name, columnCount, rows.Count));
        if (result.SheetNames.Count > 1)
            result.Notes.Add(Loc.T("工作簿还包含其他工作表：{0}；当前只提取了第一个工作表。", string.Join("、", result.SheetNames.Skip(1).Take(10))));
    }

    private static string CellText(IXLCell cell)
    {
        try { return cell.GetFormattedString().Trim(); }
        catch { return cell.Value.ToString().Trim(); }
    }

    // ---------------------------------------------------------------- token resolution

    private static IEnumerable<string> CollectTokens(string text) =>
        TokenRegex.Matches(text).Select(match => match.Value);

    private void ResolveToken(string raw, bool html, LegacyMigrationResult result,
        Dictionary<string, string> map, HashSet<string> seen, string location, bool pptx = false)
    {
        var inner = raw.StartsWith("{{", StringComparison.Ordinal) ? raw[2..^2].Trim()
            : raw.StartsWith("${", StringComparison.Ordinal) ? raw[2..^1].Trim()
            : raw.StartsWith("[[", StringComparison.Ordinal) ? raw[2..^2].Trim()
            : raw.Trim();
        if (inner.Length == 0) return;
        seen.Add(raw);

        // Existing ReportStudio directive/tag syntax.
        var isDocxTag = inner.StartsWith("m:", StringComparison.OrdinalIgnoreCase) ||
                        inner.StartsWith("#t:", StringComparison.OrdinalIgnoreCase) ||
                        inner.StartsWith("t:", StringComparison.OrdinalIgnoreCase) ||
                        inner.StartsWith("p:", StringComparison.OrdinalIgnoreCase) ||
                        inner.Equals("now", StringComparison.OrdinalIgnoreCase) ||
                        inner.StartsWith("chart:", StringComparison.OrdinalIgnoreCase);
        var isHtmlTag = inner.StartsWith("metric.", StringComparison.OrdinalIgnoreCase) ||
                        inner.StartsWith("table.", StringComparison.OrdinalIgnoreCase) ||
                        inner.StartsWith("layout.", StringComparison.OrdinalIgnoreCase) ||
                        inner.StartsWith("params.", StringComparison.OrdinalIgnoreCase);
        if (inner.StartsWith("chart:", StringComparison.OrdinalIgnoreCase) || inner.Equals("now", StringComparison.OrdinalIgnoreCase))
            return;

        // Table field references: validate datasource/table exists (field-level validation happens in template doctor).
        if (inner.StartsWith("t:", StringComparison.OrdinalIgnoreCase) && !inner.StartsWith("table.", StringComparison.OrdinalIgnoreCase))
        {
            var reference = inner[2..].Trim();
            var dot = reference.IndexOf('.');
            if (dot > 0)
            {
                var ds = reference[..dot].Trim();
                if (!ResolveTable(ds, out _))
                {
                    result.Issues.Add(new LegacyMigrationIssue
                    {
                        Severity = "error", Code = "missingTable", Token = raw, Location = location,
                        Message = Loc.T("引用的数据源或表格不存在：{0}", ds)
                    });
                }
                return;
            }
        }

        // Determine the lookup key and target kind.
        string kind = "";
        string key = inner;
        if (isDocxTag)
        {
            var (name, _) = TagText.SplitFormat(inner);
            if (name.StartsWith("m:", StringComparison.OrdinalIgnoreCase)) { kind = "metric"; key = name[2..].Trim(); }
            else if (name.StartsWith("#t:", StringComparison.OrdinalIgnoreCase)) { kind = "table"; key = name[3..].Trim(); }
            else if (name.StartsWith("p:", StringComparison.OrdinalIgnoreCase)) { kind = "parameter"; key = name[2..].Trim(); }
        }
        else if (isHtmlTag)
        {
            var dot = inner.IndexOf('.');
            if (dot > 0)
            {
                var prefix = inner[..dot].Trim().ToLowerInvariant();
                key = inner[(dot + 1)..].Trim();
                kind = prefix switch
                {
                    "metric" => "metric",
                    "table" => "table",
                    "layout" => "layout",
                    "params" => "parameter",
                    _ => ""
                };
            }
        }
        else
        {
            var lower = inner.ToLowerInvariant();
            foreach (var prefix in new[] { "metric:", "metric.", "指标:", "指标.", "指标" })
                if (lower.StartsWith(prefix, StringComparison.Ordinal)) { kind = "metric"; key = inner[prefix.Length..].Trim(); break; }
            if (kind.Length == 0)
                foreach (var prefix in new[] { "table:", "table.", "表格:", "表格.", "#t:" })
                    if (lower.StartsWith(prefix, StringComparison.Ordinal)) { kind = "table"; key = inner[prefix.Length..].Trim(); break; }
            if (kind.Length == 0)
                foreach (var prefix in new[] { "param:", "param.", "params.", "参数:", "参数.", "p:" })
                    if (lower.StartsWith(prefix, StringComparison.Ordinal)) { kind = "parameter"; key = inner[prefix.Length..].Trim(); break; }
            if (key.Length == 0) key = inner;
        }
        if (key.Length == 0) return;
        if (kind.Length == 0)
        {
            if (_store.Metrics.Any(item =>
                    string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase)))
                kind = "metric";
            else if (_store.Tables.Any(item =>
                         string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase)) ||
                     _store.DataSources.Any(item =>
                         string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase)))
                kind = "table";
            else if (_store.Parameters.Any(item =>
                         string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase)))
                kind = "parameter";
        }

        string? replacement = null;
        string targetId = "";
        string targetName = "";
        string mappingKind = kind;
        switch (kind)
        {
            case "metric":
                if (FindMetric(key, out var metric, out var fuzzyMetric))
                {
                    targetId = metric!.Id; targetName = metric.Name;
                    replacement = html ? "{{metric." + metric.Id + "}}" : "{{m:" + metric.Id + "}}";
                    if (fuzzyMetric && !string.Equals(key, metric.Id, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(key, metric.Name, StringComparison.OrdinalIgnoreCase))
                        result.Issues.Add(new LegacyMigrationIssue
                        {
                            Severity = "warning", Code = "fuzzyMapping", Token = raw, Location = location,
                            Suggestion = metric.Id,
                            Message = Loc.T("占位符 {0} 已按相似名称映射到度量值「{1}」（{2}），请确认。", raw, metric.Name, metric.Id)
                        });
                }
                else
                {
                    result.Issues.Add(new LegacyMigrationIssue
                    {
                        Severity = "error", Code = isDocxTag || isHtmlTag ? "missingMetric" : "unmappedToken",
                        Token = raw, Location = location,
                        Message = (isDocxTag || isHtmlTag ? Loc.T("引用的度量值不存在：{0}", key) : Loc.T("无法把旧占位符 {0} 匹配到工作区度量值。", raw))
                    });
                    return;
                }
                break;
            case "table":
                if (ResolveTable(key, out var table))
                {
                    targetId = table.Id; targetName = table.Name;
                    replacement = html ? "{{table." + table.Id + "}}" : "{{#t:" + table.Id + "}}";
                }
                else
                {
                    result.Issues.Add(new LegacyMigrationIssue
                    {
                        Severity = "error", Code = isDocxTag || isHtmlTag ? "missingTable" : "unmappedToken",
                        Token = raw, Location = location,
                        Message = isDocxTag || isHtmlTag ? Loc.T("引用的数据源或表格不存在：{0}", key) : Loc.T("无法把旧占位符 {0} 匹配到工作区表格或数据源。", raw)
                    });
                    return;
                }
                break;
            case "parameter":
                if (FindParameter(key, out var parameter))
                {
                    targetId = parameter.Id; targetName = parameter.Name;
                    replacement = html ? "{{params." + parameter.Name + "}}" : "{{p:" + parameter.Name + "}}";
                }
                else
                {
                    result.Issues.Add(new LegacyMigrationIssue
                    {
                        Severity = "error", Code = isDocxTag || isHtmlTag ? "missingParameter" : "unmappedToken",
                        Token = raw, Location = location,
                        Message = Loc.T("参数不存在：{0}", key)
                    });
                    return;
                }
                break;
            case "layout":
                if (_store.TableLayouts.Any(item =>
                        string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase))) return;
                result.Issues.Add(new LegacyMigrationIssue
                {
                    Severity = "error", Code = "missingLayout", Token = raw, Location = location,
                    Message = Loc.T("HTML 模板中的表格布局不存在：{0}", key)
                });
                return;
            default:
                result.Issues.Add(new LegacyMigrationIssue
                {
                    Severity = "warning", Code = "unmappedToken", Token = raw, Location = location,
                    Message = Loc.T("无法把旧占位符 {0} 匹配到工作区度量值、表格或参数。", raw)
                });
                return;
        }

        if (replacement is not null && !string.Equals(replacement, raw, StringComparison.Ordinal))
        {
            map[raw] = replacement;
            result.AppliedCount++;
            var existing = result.Mappings.FirstOrDefault(item =>
                string.Equals(item.From, raw, StringComparison.Ordinal) && string.Equals(item.To, replacement, StringComparison.Ordinal));
            if (existing is not null) existing.Count++;
            else result.Mappings.Add(new LegacyTokenMapping
            {
                From = raw, To = replacement, Kind = mappingKind, TargetId = targetId, TargetName = targetName
            });
        }
    }

    private bool FindMetric(string key, out MetricDefinition? metric, out bool fuzzy)
    {
        metric = _store.Metrics.FirstOrDefault(item =>
            string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase));
        fuzzy = false;
        if (metric is not null) return true;
        var match = BestMatch(key, _store.Metrics, item => item.Id, item => item.Name);
        metric = match;
        fuzzy = match is not null;
        return metric is not null;
    }

    private sealed record NameCandidate(string Id, string Name);

    private bool ResolveTable(string key, out (string Id, string Name) table)
    {
        var foundTable = _store.Tables.FirstOrDefault(item =>
            string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase));
        if (foundTable is not null) { table = (foundTable.Id, foundTable.Name); return true; }
        var source = _store.DataSources.FirstOrDefault(item =>
            string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase));
        if (source is not null) { table = (source.Id, source.Name); return true; }
        var candidates = _store.Tables.Select(item => new NameCandidate(item.Id, item.Name))
            .Concat(_store.DataSources.Select(item => new NameCandidate(item.Id, item.Name))).ToList();
        var match = BestMatch(key, candidates, item => item.Id, item => item.Name);
        if (match is not null) { table = (match.Id, match.Name); return true; }
        table = default;
        return false;
    }

    private bool FindParameter(string key, out ParameterDefinition? parameter)
    {
        parameter = _store.Parameters.FirstOrDefault(item =>
            string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase));
        if (parameter is not null) return true;
        parameter = BestMatch(key, _store.Parameters, item => item.Name, item => item.Id);
        return parameter is not null;
    }

    private static T? BestMatch<T>(string key, IEnumerable<T> items, Func<T, string?> id, Func<T, string?> name) where T : class
    {
        var query = Normalize(key);
        if (query.Length == 0) return null;
        var scored = new List<(T Item, double Score)>();
        foreach (var item in items)
        {
            var best = Math.Max(Similarity(query, Normalize(id(item) ?? "")), Similarity(query, Normalize(name(item) ?? "")));
            if (best > 0) scored.Add((item, best));
        }
        var ordered = scored.OrderByDescending(pair => pair.Score).ToList();
        if (ordered.Count == 0 || ordered[0].Score < 0.65) return null;
        if (ordered.Count > 1 && ordered[0].Score - ordered[1].Score < 0.08) return null;
        return ordered[0].Item;
    }

    private static string Normalize(string value) =>
        new string((value ?? "").Trim().ToLowerInvariant().Where(ch => char.IsLetterOrDigit(ch) || ch > 127).ToArray());

    private static double Similarity(string left, string right)
    {
        if (left.Length == 0 || right.Length == 0) return 0;
        if (left == right) return 1;
        if ((left.Contains(right, StringComparison.Ordinal) || right.Contains(left, StringComparison.Ordinal)) &&
            Math.Min(left.Length, right.Length) >= 3) return 0.86;
        var previous = new int[right.Length + 1];
        var current = new int[right.Length + 1];
        for (var j = 0; j <= right.Length; j++) previous[j] = j;
        for (var i = 1; i <= left.Length; i++)
        {
            current[0] = i;
            for (var j = 1; j <= right.Length; j++)
            {
                var cost = left[i - 1] == right[j - 1] ? 0 : 1;
                current[j] = Math.Min(Math.Min(current[j - 1] + 1, previous[j] + 1), previous[j - 1] + cost);
            }
            (previous, current) = (current, previous);
        }
        return 1.0 - (double)previous[right.Length] / Math.Max(left.Length, right.Length);
    }

    private static string CleanTitle(string name, string extension)
    {
        var title = (name ?? "").Trim();
        if (title.EndsWith(extension, StringComparison.OrdinalIgnoreCase)) title = title[..^extension.Length];
        if (title.Length == 0) title = "旧报表迁移";
        return title.Length > 80 ? title[..80] : title;
    }

    private static string LineLocation(string text, int index)
    {
        var line = 1;
        for (var i = 0; i < Math.Min(index, text.Length); i++)
            if (text[i] == '\n') line++;
        return Loc.T("第 {0} 行", line);
    }

    private static string TextPreview(string html)
    {
        var text = Regex.Replace(html, "<[^>]+>", " ");
        text = Regex.Replace(text, @"\s+", " ").Trim();
        return text.Length > 1000 ? text[..1000] + "…" : text;
    }
}
