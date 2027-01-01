using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using ReportStudio.Data;
using ReportStudio.Docx;
using ReportStudio.Localization;
using ReportStudio.Models;
using ReportStudio.Storage;

namespace ReportStudio.Agent;

/// <summary>One problem found while checking a template's placeholders against the workspace.</summary>
public sealed class TemplateIssue
{
    /// <summary>error | warning</summary>
    public string Severity { get; set; } = "error";
    public string Code { get; set; } = "";
    public string Message { get; set; } = "";
    public string? Raw { get; set; }
    public string? Location { get; set; }
    /// <summary>metric | table | datasource | field | layout | parameter | tag</summary>
    public string? TargetKind { get; set; }
    public string? TargetKey { get; set; }
    /// <summary>Canonical workspace key proposed as the replacement.</summary>
    public string? Suggestion { get; set; }
    public string? SuggestionLabel { get; set; }
    /// <summary>Full replacement tag, e.g. <c>{{m:m_total}}</c>.</summary>
    public string? SuggestedRaw { get; set; }
    public bool AutoFixable => !string.IsNullOrWhiteSpace(Raw) && !string.IsNullOrWhiteSpace(SuggestedRaw) &&
                               !string.Equals(Raw, SuggestedRaw, StringComparison.Ordinal);
}

/// <summary>Deterministic result of inspecting one template file.</summary>
public sealed class TemplateHealthReport
{
    public string TemplateId { get; set; } = "";
    public string TemplateName { get; set; } = "";
    public string TemplateType { get; set; } = "";
    public int Version { get; set; }
    public int TagCount { get; set; }
    public int ResolvedCount { get; set; }
    public int ErrorCount { get; set; }
    public int WarningCount { get; set; }
    public int ChartCount { get; set; }
    public List<TemplateIssue> Issues { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public List<TemplateTag> Tags { get; set; } = new();
    public int FixableCount => Issues.Count(issue => issue.AutoFixable);
    public bool CanAutoFix => FixableCount > 0;
    public TemplateDefinition? NewTemplate { get; set; }
    public List<string> AppliedFixes { get; set; } = new();
}

/// <summary>
/// "Template doctor": validates placeholders in DOCX / HTML / PPTX templates against the real
/// workspace definitions and can apply safe, suggestion-backed tag renames into a new template.
/// It never guesses silently: only a confident, unique-enough workspace match is proposed for
/// auto-fix, and the original template file is never modified.
/// </summary>
public sealed class TemplateDoctor
{
    private static readonly Regex HtmlTagRegex = new(@"\{\{\s*([^{}]+?)\s*\}\}", RegexOptions.Compiled);
    private static readonly Regex TagRegex = new(@"\{\{\s*([^{}]+?)\s*\}\}", RegexOptions.Compiled);

    private readonly ReportStore _store;
    private readonly XlsxService _xlsx;
    private readonly IBlobStore _blobs;
    private readonly TemplateScanner _scanner;

    public TemplateDoctor(ReportStore store, XlsxService xlsx, IBlobStore blobs)
    {
        _store = store;
        _xlsx = xlsx;
        _blobs = blobs;
        _scanner = new TemplateScanner(store, xlsx);
    }

    public TemplateHealthReport Inspect(TemplateDefinition template)
    {
        var type = (template.Type ?? "").Trim().TrimStart('.').ToLowerInvariant();
        var extension = Path.GetExtension(template.FileName).TrimStart('.').ToLowerInvariant();
        if (type.Length == 0) type = extension;
        var report = new TemplateHealthReport
        {
            TemplateId = template.Id,
            TemplateName = template.Name,
            TemplateType = type,
            Version = template.Version
        };

        var bytes = _blobs.ReadAll(BlobArea.Template, template.FileName);
        switch (type)
        {
            case "docx":
                InspectDocx(bytes, template, report);
                break;
            case "html":
            case "htm":
                InspectHtml(Encoding.UTF8.GetString(bytes), template, report);
                break;
            case "pptx":
                InspectPptx(bytes, template, report);
                break;
            default:
                report.Issues.Add(new TemplateIssue
                {
                    Severity = "warning",
                    Code = "unsupportedType",
                    Message = Loc.T("暂不支持检查该模板类型：{0}", type)
                });
                break;
        }

        report.ErrorCount = report.Issues.Count(issue => issue.Severity == "error");
        report.WarningCount = report.Issues.Count(issue => issue.Severity == "warning");
        return report;
    }

    /// <summary>
    /// Applies every suggestion-backed fix to a copy of the template and saves it as a NEW
    /// template. Returns null when there is nothing safe to fix. The source template is untouched.
    /// </summary>
    public TemplateHealthReport? Repair(TemplateDefinition template)
    {
        var report = Inspect(template);
        var fixes = report.Issues.Where(issue => issue.AutoFixable).ToList();
        if (fixes.Count == 0) return null;

        var replacementByRaw = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var issue in fixes)
        {
            if (issue.Raw is null || issue.SuggestedRaw is null) continue;
            replacementByRaw[issue.Raw] = issue.SuggestedRaw!;
        }
        if (replacementByRaw.Count == 0) return null;

        var type = (template.Type ?? "").Trim().TrimStart('.').ToLowerInvariant();
        var extension = Path.GetExtension(template.FileName).ToLowerInvariant();
        if (type.Length == 0) type = extension.TrimStart('.').ToLowerInvariant();
        var original = _blobs.ReadAll(BlobArea.Template, template.FileName);
        byte[] repaired;
        switch (type)
        {
            case "docx":
                repaired = RepairDocx(original, replacementByRaw);
                break;
            case "html":
            case "htm":
                repaired = Encoding.UTF8.GetBytes(RepairHtml(Encoding.UTF8.GetString(original), replacementByRaw));
                break;
            case "pptx":
                repaired = RepairPptx(original, replacementByRaw);
                break;
            default:
                return null;
        }

        var newId = "tpl_" + Guid.NewGuid().ToString("N")[..8];
        var newExtension = extension is ".docx" or ".pptx" or ".html" ? extension : "." + type;
        var fileName = newId + newExtension;
        _blobs.Write(BlobArea.Template, fileName, repaired);
        var newTemplate = new TemplateDefinition
        {
            Id = newId,
            Name = SafeName((template.Name ?? "未命名模板") + "（修复）"),
            Project = template.Project,
            Folder = template.Folder,
            FileName = fileName,
            Size = repaired.Length,
            Type = type,
            Description = Loc.T("由模板医生根据「{0}」自动修复生成", template.Name),
            Version = 0
        };
        _store.Save(newTemplate);
        report.NewTemplate = newTemplate;
        report.AppliedFixes = fixes
            .Where(issue => issue.Raw is not null && issue.SuggestedRaw is not null)
            .Select(issue => $"{issue.Raw} → {issue.SuggestedRaw}")
            .Distinct(StringComparer.Ordinal)
            .ToList();

        // Re-inspect the saved copy so callers can report what remains.
        var after = Inspect(newTemplate);
        after.NewTemplate = newTemplate;
        after.AppliedFixes = report.AppliedFixes;
        return after;
    }

    // ---------------------------------------------------------------- DOCX

    private void InspectDocx(byte[] bytes, TemplateDefinition template, TemplateHealthReport report)
    {
        var temp = Path.Combine(Path.GetTempPath(), "rs-doctor-" + Guid.NewGuid().ToString("N") + ".docx");
        try
        {
            File.WriteAllBytes(temp, bytes);
            var scan = _scanner.Scan(temp);
            report.Warnings.AddRange(scan.Warnings);
            report.ChartCount = scan.Charts.Count;
            report.Tags = scan.Tags;
            report.TagCount = scan.Tags.Count;
            report.ResolvedCount = scan.Tags.Count(tag => tag.Resolved);

            foreach (var tag in scan.Tags.Where(tag => !tag.Resolved))
            {
                var issue = DocxTagIssue(tag, template, report);
                if (issue is not null) report.Issues.Add(issue);
            }
        }
        catch (Exception ex)
        {
            report.Warnings.Add(Loc.T("模板解析失败：{0}", ex.Message));
            report.Issues.Add(new TemplateIssue
            {
                Severity = "error",
                Code = "parseError",
                Message = Loc.T("DOCX 解析失败：{0}", ex.Message)
            });
        }
        finally
        {
            try { File.Delete(temp); } catch { /* best effort */ }
        }
    }

    private TemplateIssue? DocxTagIssue(TemplateTag tag, TemplateDefinition template, TemplateHealthReport report)
    {
        var raw = tag.Raw;
        var issue = new TemplateIssue { Raw = raw, Location = tag.Location };
        switch ((tag.Kind ?? "").ToLowerInvariant())
        {
            case "metric":
            case "chart":
            {
                var candidates = MetricsFor(template.Project);
                var match = BestMatch(tag.Name, candidates, item => item.Id, item => item.Name);
                issue.Severity = "error";
                issue.Code = "missingMetric";
                issue.TargetKind = "metric";
                issue.TargetKey = tag.Name;
                issue.Message = Loc.T("引用的度量值不存在：{0}", tag.Name);
                if (match is not null)
                {
                    var suffix = ExtractFormatSuffix(raw);
                    var inner = (tag.Name.StartsWith("m:", StringComparison.OrdinalIgnoreCase)
                                    ? "m:" + match.Id
                                    : "m:" + match.Id) + (suffix is null ? "" : "|" + suffix);
                    issue.Suggestion = match.Id;
                    issue.SuggestionLabel = match.Name;
                    // Chart titles/series live inside embedded chart XML, not in paragraph runs;
                    // suggest the replacement but do not claim auto-fix can apply it.
                    if (!string.Equals(tag.Kind, "chart", StringComparison.OrdinalIgnoreCase))
                        issue.SuggestedRaw = "{{" + inner + "}}";
                }
                return issue;
            }
            case "table":
            {
                var key = tag.Dataset ?? tag.Name;
                var matches = TableCandidates(template.Project);
                var match = BestMatch(key, matches, item => item.Id, item => item.Name);
                issue.Severity = "error";
                issue.Code = "missingTable";
                issue.TargetKind = "table";
                issue.TargetKey = key;
                issue.Message = Loc.T("引用的数据源或表格不存在：{0}", key);
                if (match is not null)
                {
                    issue.Suggestion = match.Id;
                    issue.SuggestionLabel = match.Name;
                    issue.SuggestedRaw = "{{#t:" + match.Id + "}}";
                }
                return issue;
            }
            case "tablefield":
            {
                var ds = tag.Dataset ?? "";
                var field = tag.Field ?? "";
                var table = FindTable(ds);
                var source = table is null ? FindSource(ds) : null;
                issue.Severity = "error";
                issue.TargetKey = ds + "." + field;
                if (table is not null)
                {
                    var fields = TableFields(table);
                    var match = BestMatch(field, fields, value => value, value => value);
                    issue.Code = "missingField";
                    issue.TargetKind = "field";
                    issue.Message = Loc.T("表格「{0}」中不存在列：{1}", table.Name, field);
                    if (match is not null)
                    {
                        issue.Suggestion = match.Id;
                        issue.SuggestionLabel = match.Name;
                        issue.SuggestedRaw = "{{t:" + table.Id + "." + match.Id + "}}";
                    }
                    return issue;
                }
                if (source is not null)
                {
                    var fields = SourceFields(source);
                    var match = BestMatch(field, fields, value => value, value => value);
                    issue.Code = "missingField";
                    issue.TargetKind = "field";
                    issue.Message = Loc.T("数据源「{0}」中不存在字段：{1}", source.Name, field);
                    if (match is not null)
                    {
                        issue.Suggestion = match.Id;
                        issue.SuggestionLabel = match.Name;
                        issue.SuggestedRaw = "{{t:" + source.Id + "." + match.Id + "}}";
                    }
                    return issue;
                }

                // The dataset itself is missing: try to suggest a dataset while keeping the field.
                var datasetMatch = BestMatch(ds, TableCandidates(template.Project), item => item.Id, item => item.Name);
                issue.Code = "missingTable";
                issue.TargetKind = "table";
                issue.Message = Loc.T("引用的数据源或表格不存在：{0}", ds);
                if (datasetMatch is not null && !string.IsNullOrWhiteSpace(field))
                {
                    issue.Suggestion = datasetMatch.Id;
                    issue.SuggestionLabel = datasetMatch.Name;
                    issue.SuggestedRaw = "{{t:" + datasetMatch.Id + "." + field + "}}";
                }
                return issue;
            }
            case "unknown":
            {
                issue.Severity = "warning";
                issue.Code = "unknownTag";
                issue.TargetKind = "tag";
                issue.TargetKey = raw;
                issue.Message = Loc.T("未识别的标签：{0}", raw);
                return issue;
            }
            default:
                return null;
        }
    }

    private static byte[] RepairDocx(byte[] original, Dictionary<string, string> replacementByRaw)
    {
        var temp = Path.Combine(Path.GetTempPath(), "rs-doctor-" + Guid.NewGuid().ToString("N") + ".docx");
        try
        {
            File.WriteAllBytes(temp, original);
            using (var document = WordprocessingDocument.Open(temp, true))
            {
                var main = document.MainDocumentPart;
                if (main is null) return original;
                var paragraphs = new List<Paragraph>();
                if (main.Document.Body is not null) paragraphs.AddRange(main.Document.Body.Descendants<Paragraph>());
                foreach (var header in main.HeaderParts)
                    if (header.Header is not null) paragraphs.AddRange(header.Header.Descendants<Paragraph>());
                foreach (var footer in main.FooterParts)
                    if (footer.Footer is not null) paragraphs.AddRange(footer.Footer.Descendants<Paragraph>());

                foreach (var paragraph in paragraphs)
                {
                    TagText.Replace(paragraph, inner =>
                    {
                        if (replacementByRaw.TryGetValue("{{" + inner + "}}", out var replacement))
                            return replacement;
                        // The scanned tag may contain inner whitespace (e.g. "{{ m:x }}");
                        // fall back to a trimmed comparison.
                        foreach (var pair in replacementByRaw)
                        {
                            var innerText = pair.Key.Trim();
                            if (innerText.StartsWith("{{", StringComparison.Ordinal) &&
                                innerText.EndsWith("}}", StringComparison.Ordinal))
                                innerText = innerText[2..^2].Trim();
                            if (string.Equals(innerText, inner, StringComparison.Ordinal)) return pair.Value;
                        }
                        return null;
                    });
                }
                main.Document.Save();
            }
            return File.ReadAllBytes(temp);
        }
        finally
        {
            try { File.Delete(temp); } catch { /* best effort */ }
        }
    }

    // ---------------------------------------------------------------- HTML

    private void InspectHtml(string html, TemplateDefinition template, TemplateHealthReport report)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match match in HtmlTagRegex.Matches(html))
        {
            var raw = match.Value;
            var inner = match.Groups[1].Value.Trim();
            var location = LineLocation(html, match.Index);
            var tag = new TemplateTag
            {
                Raw = raw,
                Name = inner,
                Kind = "inline",
                Location = location,
                Resolved = true
            };
            var issue = HtmlTagIssue(inner, raw, location, template);
            if (issue is not null)
            {
                tag.Resolved = false;
                tag.Kind = issue.TargetKind ?? "inline";
                tag.Name = issue.TargetKey ?? inner;
                if (seen.Add(issue.Code + "|" + raw)) report.Issues.Add(issue);
            }
            else
            {
                var dot = inner.IndexOf('.');
                tag.Kind = dot > 0 ? inner[..dot] : "inline";
                tag.Name = dot > 0 ? inner[(dot + 1)..] : inner;
            }
            report.Tags.Add(tag);
        }
        report.TagCount = report.Tags.Count;
        report.ResolvedCount = report.Tags.Count(tag => tag.Resolved);
    }

    private TemplateIssue? HtmlTagIssue(string inner, string raw, string location, TemplateDefinition template)
    {
        var dot = inner.IndexOf('.');
        if (dot <= 0) return null;
        var prefix = inner[..dot].Trim().ToLowerInvariant();
        var key = inner[(dot + 1)..].Trim();
        if (key.Length == 0) return null;

        switch (prefix)
        {
            case "metric":
            {
                if (FindMetric(key) is not null) return null;
                var match = BestMatch(key, MetricsFor(template.Project), item => item.Id, item => item.Name);
                return new TemplateIssue
                {
                    Severity = "error",
                    Code = "missingMetric",
                    Message = Loc.T("HTML 模板中的度量不存在：{0}", key),
                    Raw = raw,
                    Location = location,
                    TargetKind = "metric",
                    TargetKey = key,
                    Suggestion = match?.Id,
                    SuggestionLabel = match?.Name,
                    SuggestedRaw = match is null ? null : "{{metric." + match.Id + "}}"
                };
            }
            case "table":
            {
                if (FindTable(key) is not null) return null;
                var match = BestMatch(key, _store.Tables, item => item.Id, item => item.Name);
                return new TemplateIssue
                {
                    Severity = "error",
                    Code = "missingTable",
                    Message = Loc.T("HTML 模板中的表格不存在：{0}", key),
                    Raw = raw,
                    Location = location,
                    TargetKind = "table",
                    TargetKey = key,
                    Suggestion = match?.Id,
                    SuggestionLabel = match?.Name,
                    SuggestedRaw = match is null ? null : "{{table." + match.Id + "}}"
                };
            }
            case "layout":
            {
                var layout = _store.TableLayouts.FirstOrDefault(item =>
                    string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase));
                if (layout is not null) return null;
                var match = BestMatch(key, _store.TableLayouts, item => item.Id, item => item.Name);
                return new TemplateIssue
                {
                    Severity = "error",
                    Code = "missingLayout",
                    Message = Loc.T("HTML 模板中的表格布局不存在：{0}", key),
                    Raw = raw,
                    Location = location,
                    TargetKind = "layout",
                    TargetKey = key,
                    Suggestion = match?.Id,
                    SuggestionLabel = match?.Name,
                    SuggestedRaw = match is null ? null : "{{layout." + match.Id + "}}"
                };
            }
            case "params":
            {
                var parameter = FindParameter(key);
                if (parameter is not null) return null;
                var match = BestMatch(key, _store.Parameters, item => item.Name, item => item.Id);
                return new TemplateIssue
                {
                    Severity = "error",
                    Code = "missingParameter",
                    Message = Loc.T("HTML 模板中的参数不存在：{0}", key),
                    Raw = raw,
                    Location = location,
                    TargetKind = "parameter",
                    TargetKey = key,
                    Suggestion = match?.Name,
                    SuggestionLabel = match?.Name,
                    SuggestedRaw = match is null ? null : "{{params." + match.Name + "}}"
                };
            }
            default:
                return new TemplateIssue
                {
                    Severity = "warning",
                    Code = "unknownTag",
                    Message = Loc.T("未识别的 HTML 模板占位符：{0}", raw),
                    Raw = raw,
                    Location = location,
                    TargetKind = "tag",
                    TargetKey = inner
                };
        }
    }

    private static string RepairHtml(string html, Dictionary<string, string> replacementByRaw) =>
        HtmlTagRegex.Replace(html, match =>
            replacementByRaw.TryGetValue(match.Value, out var replacement) ? replacement : match.Value);

    // ---------------------------------------------------------------- PPTX

    private void InspectPptx(byte[] bytes, TemplateDefinition template, TemplateHealthReport report)
    {
        var temp = Path.Combine(Path.GetTempPath(), "rs-doctor-" + Guid.NewGuid().ToString("N") + ".pptx");
        try
        {
            File.WriteAllBytes(temp, bytes);
            using var document = PresentationDocument.Open(temp, false);
            var part = document.PresentationPart;
            if (part is null) return;
            var slideIndex = 0;
            foreach (var slidePart in part.SlideParts)
            {
                slideIndex++;
                var locationPrefix = Loc.T("幻灯片 {0}", slideIndex);
                foreach (var text in slidePart.Slide.Descendants<DocumentFormat.OpenXml.Drawing.Text>())
                    InspectPptxText(text.Text ?? "", locationPrefix, template, report);
            }
            foreach (var slidePart in part.SlideParts)
            {
                if (slidePart.NotesSlidePart is not { NotesSlide: not null } notesPart) continue;
                foreach (var text in notesPart.NotesSlide.Descendants<DocumentFormat.OpenXml.Drawing.Text>())
                    InspectPptxText(text.Text ?? "", Loc.T("备注页"), template, report);
            }
        }
        catch (Exception ex)
        {
            report.Warnings.Add(Loc.T("模板解析失败：{0}", ex.Message));
            report.Issues.Add(new TemplateIssue
            {
                Severity = "error",
                Code = "parseError",
                Message = Loc.T("PPTX 解析失败：{0}", ex.Message)
            });
        }
        finally
        {
            try { File.Delete(temp); } catch { /* best effort */ }
        }
    }

    private void InspectPptxText(string text, string locationPrefix, TemplateDefinition template, TemplateHealthReport report)
    {
        foreach (Match match in TagRegex.Matches(text))
        {
            var raw = match.Value;
            var inner = match.Groups[1].Value.Trim();
            if (inner.Length == 0) continue;
            var tag = new TemplateTag { Raw = raw, Location = locationPrefix, Resolved = true };
            var issue = ValidatePptxTag(inner, raw, locationPrefix, template, tag);
            if (issue is not null)
            {
                tag.Resolved = false;
                tag.Kind = issue.TargetKind ?? "tag";
                tag.Name = issue.TargetKey ?? inner;
                report.Issues.Add(issue);
            }
            report.Tags.Add(tag);
        }
    }

    private TemplateIssue? ValidatePptxTag(string inner, string raw, string location, TemplateDefinition template, TemplateTag tag)
    {
        if (inner.StartsWith("m:", StringComparison.OrdinalIgnoreCase))
        {
            var (name, format) = TagText.SplitFormat(inner);
            var key = name[2..].Trim();
            tag.Kind = "metric";
            tag.Name = key;
            tag.Format = format;
            if (FindMetric(key) is not null) return null;
            var match = BestMatch(key, MetricsFor(template.Project), item => item.Id, item => item.Name);
            return new TemplateIssue
            {
                Severity = "error",
                Code = "missingMetric",
                Message = Loc.T("引用的度量值不存在：{0}", key),
                Raw = raw,
                Location = location,
                TargetKind = "metric",
                TargetKey = key,
                Suggestion = match?.Id,
                SuggestionLabel = match?.Name,
                SuggestedRaw = match is null ? null : "{{m:" + match.Id + (format is null ? "" : "|" + format) + "}}"
            };
        }
        if (inner.StartsWith("#t:", StringComparison.OrdinalIgnoreCase))
        {
            var key = inner[3..].Trim();
            tag.Kind = "table";
            tag.Name = key;
            tag.Dataset = key;
            if (FindTable(key) is not null || FindSource(key) is not null) return null;
            var match = BestMatch(key, TableCandidates(template.Project), item => item.Id, item => item.Name);
            return new TemplateIssue
            {
                Severity = "error",
                Code = "missingTable",
                Message = Loc.T("引用的数据源或表格不存在：{0}", key),
                Raw = raw,
                Location = location,
                TargetKind = "table",
                TargetKey = key,
                Suggestion = match?.Id,
                SuggestionLabel = match?.Name,
                SuggestedRaw = match is null ? null : "{{#t:" + match.Id + "}}"
            };
        }
        if (inner.StartsWith("t:", StringComparison.OrdinalIgnoreCase))
        {
            var reference = inner[2..].Trim();
            var dot = reference.IndexOf('.');
            if (dot <= 0) return null;
            var ds = reference[..dot].Trim();
            var field = reference[(dot + 1)..].Trim();
            tag.Kind = "tableField";
            tag.Name = reference;
            tag.Dataset = ds;
            tag.Field = field;
            var table = FindTable(ds);
            var source = table is null ? FindSource(ds) : null;
            if (table is not null)
            {
                if (TableFields(table).Contains(field, StringComparer.OrdinalIgnoreCase)) return null;
                var match = BestMatch(field, TableFields(table), value => value, value => value);
                return new TemplateIssue
                {
                    Severity = "error",
                    Code = "missingField",
                    Message = Loc.T("表格「{0}」中不存在列：{1}", table.Name, field),
                    Raw = raw,
                    Location = location,
                    TargetKind = "field",
                    TargetKey = ds + "." + field,
                    Suggestion = match?.Id,
                    SuggestionLabel = match?.Name,
                    SuggestedRaw = match is null ? null : "{{t:" + table.Id + "." + match.Id + "}}"
                };
            }
            if (source is not null)
            {
                var fields = SourceFields(source);
                if (fields.Contains(field, StringComparer.OrdinalIgnoreCase)) return null;
                var match = BestMatch(field, fields, value => value, value => value);
                return new TemplateIssue
                {
                    Severity = "error",
                    Code = "missingField",
                    Message = Loc.T("数据源「{0}」中不存在字段：{1}", source.Name, field),
                    Raw = raw,
                    Location = location,
                    TargetKind = "field",
                    TargetKey = ds + "." + field,
                    Suggestion = match?.Id,
                    SuggestionLabel = match?.Name,
                    SuggestedRaw = match is null ? null : "{{t:" + source.Id + "." + match.Id + "}}"
                };
            }
            var datasetMatch = BestMatch(ds, TableCandidates(template.Project), item => item.Id, item => item.Name);
            return new TemplateIssue
            {
                Severity = "error",
                Code = "missingTable",
                Message = Loc.T("引用的数据源或表格不存在：{0}", ds),
                Raw = raw,
                Location = location,
                TargetKind = "table",
                TargetKey = ds,
                Suggestion = datasetMatch?.Id,
                SuggestionLabel = datasetMatch?.Name,
                SuggestedRaw = datasetMatch is null ? null : "{{t:" + datasetMatch.Id + "." + field + "}}"
            };
        }
        if (inner.StartsWith("p:", StringComparison.OrdinalIgnoreCase))
        {
            var key = inner[2..].Trim();
            tag.Kind = "param";
            tag.Name = key;
            if (FindParameter(key) is not null) return null;
            var match = BestMatch(key, _store.Parameters, item => item.Name, item => item.Id);
            return new TemplateIssue
            {
                Severity = "error",
                Code = "missingParameter",
                Message = Loc.T("参数不存在：{0}", key),
                Raw = raw,
                Location = location,
                TargetKind = "parameter",
                TargetKey = key,
                Suggestion = match?.Name,
                SuggestionLabel = match?.Name,
                SuggestedRaw = match is null ? null : "{{p:" + match.Name + "}}"
            };
        }
        if (inner.Equals("now", StringComparison.OrdinalIgnoreCase))
        {
            tag.Kind = "function";
            tag.Name = "now";
            return null;
        }

        tag.Kind = "unknown";
        tag.Name = inner;
        return new TemplateIssue
        {
            Severity = "warning",
            Code = "unknownTag",
            Message = Loc.T("未识别的标签：{0}", raw),
            Raw = raw,
            Location = location,
            TargetKind = "tag",
            TargetKey = inner
        };
    }

    private static byte[] RepairPptx(byte[] original, Dictionary<string, string> replacementByRaw)
    {
        var temp = Path.Combine(Path.GetTempPath(), "rs-doctor-" + Guid.NewGuid().ToString("N") + ".pptx");
        try
        {
            File.WriteAllBytes(temp, original);
            using (var document = PresentationDocument.Open(temp, true))
            {
                var part = document.PresentationPart;
                if (part is null) return original;
                foreach (var slidePart in part.SlideParts)
                    ReplacePptxText(slidePart.Slide.Descendants<DocumentFormat.OpenXml.Drawing.Text>(), replacementByRaw);
                foreach (var slidePart in part.SlideParts)
                    if (slidePart.NotesSlidePart is { NotesSlide: not null } notesPart)
                        ReplacePptxText(notesPart.NotesSlide.Descendants<DocumentFormat.OpenXml.Drawing.Text>(), replacementByRaw);
                part.Presentation.Save();
            }
            return File.ReadAllBytes(temp);
        }
        finally
        {
            try { File.Delete(temp); } catch { /* best effort */ }
        }
    }

    private static void ReplacePptxText(IEnumerable<DocumentFormat.OpenXml.Drawing.Text> nodes,
        Dictionary<string, string> replacementByRaw)
    {
        foreach (var node in nodes)
        {
            var value = node.Text ?? "";
            if (value.IndexOf("{{", StringComparison.Ordinal) < 0) continue;
            var updated = TagRegex.Replace(value, match =>
                replacementByRaw.TryGetValue(match.Value, out var replacement) ? replacement : match.Value);
            if (!string.Equals(updated, value, StringComparison.Ordinal)) node.Text = updated;
        }
    }

    // ---------------------------------------------------------------- matching helpers

    private List<MetricDefinition> MetricsFor(string? project)
    {
        var normalized = ProjectDefaults.Normalize(project);
        var same = _store.Metrics
            .Where(item => string.Equals(ProjectDefaults.Normalize(item.Project), normalized, StringComparison.OrdinalIgnoreCase))
            .ToList();
        return same.Count > 0 ? same : _store.Metrics.ToList();
    }

    private List<(string Id, string Name)> TableCandidates(string? project)
    {
        var normalized = ProjectDefaults.Normalize(project);
        var tables = _store.Tables.Where(item =>
            string.Equals(ProjectDefaults.Normalize(item.Project), normalized, StringComparison.OrdinalIgnoreCase));
        var sources = _store.DataSources.Where(item =>
            string.Equals(ProjectDefaults.Normalize(item.Project), normalized, StringComparison.OrdinalIgnoreCase));
        var list = tables.Select(item => (item.Id, item.Name))
            .Concat(sources.Select(item => (item.Id, item.Name)))
            .ToList();
        if (list.Count > 0) return list;
        return _store.Tables.Select(item => (item.Id, item.Name))
            .Concat(_store.DataSources.Select(item => (item.Id, item.Name)))
            .ToList();
    }

    private MetricDefinition? FindMetric(string key) =>
        _store.Metrics.FirstOrDefault(item =>
            string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase));

    private TableDefinition? FindTable(string key) =>
        _store.Tables.FirstOrDefault(item =>
            string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase));

    private DataSourceDefinition? FindSource(string key) =>
        _store.DataSources.FirstOrDefault(item =>
            string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase));

    private ParameterDefinition? FindParameter(string key) =>
        _store.Parameters.FirstOrDefault(item =>
            string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase));

    private static List<string> TableFields(TableDefinition table)
    {
        var fields = new List<string>();
        if (!string.IsNullOrWhiteSpace(table.GroupBy)) fields.Add(table.GroupBy!.Trim());
        if (table.Columns is not null)
            foreach (var column in table.Columns)
                if (!string.IsNullOrWhiteSpace(column.Name)) fields.Add(column.Name.Trim());
        fields.Add("__index");
        return fields.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private List<string> SourceFields(DataSourceDefinition source)
    {
        var fields = new List<string>();
        if (source.Columns is not null)
            foreach (var column in source.Columns)
                if (!string.IsNullOrWhiteSpace(column.Name)) fields.Add(column.Name.Trim());
        if (fields.Count == 0)
        {
            try
            {
                var data = _xlsx.Read(source);
                fields.AddRange(data.Columns.Select(column => column.Name));
            }
            catch
            {
                // A broken datasource is reported elsewhere; the doctor just cannot suggest a field.
            }
        }
        return fields.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string? ExtractFormatSuffix(string raw)
    {
        var inner = raw.Trim();
        if (inner.StartsWith("{{", StringComparison.Ordinal) && inner.EndsWith("}}", StringComparison.Ordinal))
            inner = inner[2..^2].Trim();
        var pipe = inner.IndexOf('|');
        return pipe < 0 ? null : inner[(pipe + 1)..].Trim();
    }

    private static string LineLocation(string text, int index)
    {
        var line = 1;
        var end = Math.Min(index, text.Length);
        for (var i = 0; i < end; i++)
            if (text[i] == '\n') line++;
        return Loc.T("第 {0} 行", line);
    }

    /// <summary>
    /// Fuzzy-but-conservative match: exact id/name first, then a normalized edit-distance ratio.
    /// Returns null unless the closest candidate is clearly better than the runner-up.
    /// </summary>
    private sealed record CandidateMatch(string Id, string Name);

    private static CandidateMatch? BestMatch<T>(string key, IEnumerable<T> items,
        Func<T, string?> id, Func<T, string?> name)
    {
        var query = (key ?? "").Trim();
        if (query.Length == 0) return null;
        var candidates = new List<(string Id, string Name, string Text)>();
        foreach (var item in items)
        {
            var candidateId = (id(item) ?? "").Trim();
            var candidateName = (name(item) ?? "").Trim();
            if (candidateId.Length == 0) continue;
            if (string.Equals(candidateId, query, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(candidateName, query, StringComparison.OrdinalIgnoreCase))
                return new CandidateMatch(candidateId, candidateName.Length > 0 ? candidateName : candidateId);
            candidates.Add((candidateId, candidateName, Normalize(query)));
        }
        if (candidates.Count == 0) return null;

        var normalizedQuery = Normalize(query);
        var scored = new List<(string Id, string Name, double Score, double Distance)>();
        foreach (var candidate in candidates)
        {
            var score = Math.Max(Similarity(normalizedQuery, Normalize(candidate.Id)),
                Similarity(normalizedQuery, Normalize(candidate.Name)));
            var distance = 1.0 - score;
            scored.Add((candidate.Id, candidate.Name, score, distance));
        }
        var ordered = scored.OrderByDescending(item => item.Score).ToList();
        var best = ordered[0];
        if (best.Score < 0.6) return null;
        if (ordered.Count > 1 && best.Score - ordered[1].Score < 0.08 &&
            !string.Equals(best.Id, ordered[1].Id, StringComparison.OrdinalIgnoreCase))
            return null;
        return new CandidateMatch(best.Id, best.Name.Length > 0 ? best.Name : best.Id);
    }

    private static string Normalize(string value) =>
        new string((value ?? "").Trim().ToLowerInvariant()
            .Where(ch => char.IsLetterOrDigit(ch) || ch > 127).ToArray());

    private static double Similarity(string left, string right)
    {
        if (left.Length == 0 && right.Length == 0) return 1;
        if (left.Length == 0 || right.Length == 0) return 0;
        if (string.Equals(left, right, StringComparison.Ordinal)) return 1;
        if ((left.Contains(right, StringComparison.Ordinal) || right.Contains(left, StringComparison.Ordinal)) &&
            Math.Min(left.Length, right.Length) >= 3)
            return 0.86;
        var distance = Levenshtein(left, right);
        return 1.0 - (double)distance / Math.Max(left.Length, right.Length);
    }

    private static int Levenshtein(string left, string right)
    {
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
        return previous[right.Length];
    }

    private static string SafeName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string((name ?? "").Select(ch =>
            invalid.Contains(ch) || ch is '\r' or '\n' or '\t' ? '_' : ch).ToArray()).Trim();
        if (cleaned.Length == 0) cleaned = "模板";
        return cleaned.Length > 120 ? cleaned[..120] : cleaned;
    }
}
