using System.Globalization;
using System.Text;
using System.Text.Json;
using ReportStudio.Dashboards;
using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Rendering;
using ReportStudio.Storage;

namespace ReportStudio.BiAgent;

public sealed class RenderedFile
{
    public string Kind { get; set; } = "";
    public string Format { get; set; } = "";
    public string Name { get; set; } = "";
    public string AbsolutePath { get; set; } = "";
    public string RelativePath { get; set; } = "";
    public long Size { get; set; }
}

public sealed class RenderOutcome
{
    public List<RenderedFile> Files { get; } = new();
    public List<string> Warnings { get; } = new();
}

/// <summary>
/// Renders saved ReportStudio templates and dashboards to files inside a workspace output folder,
/// using the same deterministic renderers as the web host (DocxRenderer, HtmlTemplateRenderer,
/// PptxRenderer, DashboardEvaluator + DashboardHtmlRenderer).
/// </summary>
public sealed class BiReportRenderer
{
    private readonly BiWorkspace _workspace;

    public BiReportRenderer(BiWorkspace workspace) => _workspace = workspace;

    public RenderOutcome RenderTemplate(TemplateDefinition template, IReadOnlyList<string> formats,
        IReadOnlyDictionary<string, string>? parameters, string outputDir, string baseName,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var outcome = new RenderOutcome();
        var type = string.IsNullOrWhiteSpace(template.Type) ? "docx" : template.Type.Trim().ToLowerInvariant();
        var templatePath = _workspace.Blobs.LocalPath(BlobArea.Template, template.FileName);
        if (!File.Exists(templatePath))
            throw new InvalidOperationException($"模板文件不存在：{template.FileName}。请重新生成模板草稿。");
        Directory.CreateDirectory(outputDir);

        var wanted = NormalizeFormats(formats);
        var effective = _workspace.Store.EffectiveParameters(template.Project, parameters);
        var warnings = new List<string>();
        var trace = new RenderTrace();

        if (type == "html")
        {
            if (wanted.Count == 0 || wanted.Contains("html") || wanted.Contains("pdf"))
            {
                var html = _workspace.Html.RenderFile(templatePath,
                    id => _workspace.Store.Metrics.FirstOrDefault(metric =>
                        string.Equals(metric.Id, id, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(metric.Name, id, StringComparison.OrdinalIgnoreCase)),
                    id => _workspace.Store.Tables.FirstOrDefault(table =>
                        string.Equals(table.Id, id, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(table.Name, id, StringComparison.OrdinalIgnoreCase)),
                    effective, warnings, trace);
                var htmlFile = WriteText(outcome, "template", "html", outputDir, baseName + ".html", html);
                if (wanted.Contains("pdf"))
                {
                    if (HtmlPdfConverter.Available)
                    {
                        var temp = Path.Combine(_workspace.TempDir, $"render_{Guid.NewGuid():N}.html");
                        try
                        {
                            File.WriteAllText(temp, html, new UTF8Encoding(false));
                            var bytes = HtmlPdfConverter.ToPdf(temp, 120, out var error);
                            if (bytes.Length > 0 && htmlFile is not null)
                                WriteBytes(outcome, "template", "pdf", outputDir, baseName + ".pdf", bytes);
                            else
                                warnings.Add("HTML 转 PDF 失败：" + (error ?? "未知错误"));
                        }
                        finally
                        {
                            try { File.Delete(temp); } catch { /* best effort */ }
                        }
                    }
                    else
                    {
                        warnings.Add("PDF 导出不可用：未找到 Chromium / Edge。可先用浏览器打开 HTML 后打印为 PDF。");
                    }
                }
            }
            foreach (var extra in wanted.Where(format => format is not ("html" or "pdf")))
                warnings.Add($"HTML 模板不支持输出 {extra.ToUpperInvariant()}，已跳过。");
        }
        else if (type == "pptx")
        {
            if (wanted.Count == 0) wanted = new List<string> { "pptx" };
            if (wanted.Contains("pptx"))
            {
                var outPath = Path.Combine(outputDir, baseName + ".pptx");
                _workspace.Pptx.Render(templatePath, outPath, FindMetric, FindTable, effective, warnings, trace);
                outcome.Files.Add(ToRendered("template", "pptx", outPath));
            }
            foreach (var extra in wanted.Where(format => format != "pptx"))
                warnings.Add($"PPTX 模板当前只支持输出 PPTX，已跳过 {extra.ToUpperInvariant()}。");
        }
        else
        {
            var wantsDocx = wanted.Count == 0 || wanted.Contains("docx");
            var wantsPdf = wanted.Contains("pdf");
            if (wantsDocx || wantsPdf)
            {
                var bytes = _workspace.Docx.Render(templatePath, effective, warnings, trace);
                string? docxPath = null;
                if (wantsDocx)
                {
                    docxPath = Path.Combine(outputDir, baseName + ".docx");
                    WriteBytes(outcome, "template", "docx", outputDir, baseName + ".docx", bytes);
                }
                if (wantsPdf)
                {
                    if (!PdfService.Available)
                    {
                        warnings.Add(OperatingSystem.IsWindows()
                            ? "PDF 导出不可用：未找到 Microsoft Word 或 LibreOffice。可改为输出 DOCX。"
                            : "PDF 导出不可用：未找到 LibreOffice。可改为输出 DOCX。");
                    }
                    else
                    {
                        docxPath ??= Path.Combine(_workspace.TempDir, $"render_{Guid.NewGuid():N}.docx");
                        try
                        {
                            if (!File.Exists(docxPath)) File.WriteAllBytes(docxPath, bytes);
                            var pdfService = new PdfService(_workspace.Paths, null, 120);
                            var pdf = pdfService.ToPdf(docxPath, out var error);
                            if (pdf.Length > 0) WriteBytes(outcome, "template", "pdf", outputDir, baseName + ".pdf", pdf);
                            else warnings.Add("PDF 转换失败：" + (error ?? "未知错误"));
                        }
                        finally
                        {
                            if (wantsDocx == false)
                            {
                                try { File.Delete(docxPath); } catch { /* best effort */ }
                            }
                        }
                    }
                }
            }
            foreach (var extra in wanted.Where(format => format is not ("docx" or "pdf")))
                warnings.Add($"DOCX 模板不支持直接输出 {extra.ToUpperInvariant()}，已跳过。");
        }

        outcome.Warnings.AddRange(warnings.Distinct());
        return outcome;
    }

    public RenderOutcome RenderDashboard(DashboardDefinition dashboard, IReadOnlyList<string> formats,
        IReadOnlyDictionary<string, string>? parameters, string outputDir, string baseName,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var outcome = new RenderOutcome();
        var warnings = new List<string>();
        Directory.CreateDirectory(outputDir);

        // Clone so caller parameters never mutate the saved dashboard definition.
        var copy = JsonSerializer.Deserialize<DashboardDefinition>(
            JsonSerializer.Serialize(dashboard, ReportStudio.Storage.Json.Options),
            ReportStudio.Storage.Json.Options) ?? dashboard;
        if (parameters is { Count: > 0 })
        {
            var merged = new Dictionary<string, string>(copy.Params ?? new Dictionary<string, string>(),
                StringComparer.OrdinalIgnoreCase);
            foreach (var pair in parameters) merged[pair.Key] = pair.Value ?? "";
            copy.Params = merged;
        }
        var canvases = (copy.Canvases ?? new List<DashboardCanvas>()).Where(canvas => canvas is not null).ToList();
        if (canvases.Count == 0)
            canvases.Add(new DashboardCanvas { Id = "empty", Name = "空白画布" });

        var evaluator = new DashboardEvaluator(_workspace.Store, _workspace.Metrics, _workspace.Tables);
        var data = new Dictionary<string, Dictionary<string, DashboardCardData>>(StringComparer.OrdinalIgnoreCase);
        using (var db = new DuckDbSession())
        {
            foreach (var canvas in canvases)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var cards = evaluator.Evaluate(copy, canvas, db, bypassCache: true);
                data[canvas.Id] = cards;
                foreach (var pair in cards.Where(pair => !string.IsNullOrWhiteSpace(pair.Value?.Error)))
                    warnings.Add("卡片「" + pair.Key + "」计算失败：" + pair.Value!.Error);
            }
        }

        var images = LoadImages(canvases);
        var html = DashboardHtmlRenderer.Render(copy, canvases,
            (canvas, card) => data.TryGetValue(canvas.Id, out var cards) && cards.TryGetValue(card.Id, out var cardData)
                ? cardData
                : null,
            images, navigation: canvases.Count > 1);

        var wanted = NormalizeFormats(formats);
        if (wanted.Count == 0 || wanted.Contains("html") || wanted.Contains("pdf"))
            WriteText(outcome, "dashboard", "html", outputDir, baseName + ".html", html);

        if (wanted.Contains("pdf"))
        {
            if (!HtmlPdfConverter.Available)
            {
                warnings.Add("PDF 导出不可用：未找到 Chromium / Edge。可先用浏览器打开 HTML 后打印为 PDF。");
            }
            else
            {
                var temp = Path.Combine(_workspace.TempDir, $"dash_{Guid.NewGuid():N}.html");
                try
                {
                    File.WriteAllText(temp, html, new UTF8Encoding(false));
                    var bytes = HtmlPdfConverter.ToPdf(temp, 120, out var error);
                    if (bytes.Length > 0) WriteBytes(outcome, "dashboard", "pdf", outputDir, baseName + ".pdf", bytes);
                    else warnings.Add("HTML 转 PDF 失败：" + (error ?? "未知错误"));
                }
                finally
                {
                    try { File.Delete(temp); } catch { /* best effort */ }
                }
            }
        }
        foreach (var extra in wanted.Where(format => format is not ("html" or "pdf")))
            warnings.Add($"看板报告只支持输出 HTML / PDF，已跳过 {extra.ToUpperInvariant()}。");

        outcome.Warnings.AddRange(warnings.Distinct());
        return outcome;
    }

    private MetricDefinition? FindMetric(string id) =>
        _workspace.Store.Metrics.FirstOrDefault(metric =>
            string.Equals(metric.Id, id, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(metric.Name, id, StringComparison.OrdinalIgnoreCase));

    private TableDefinition? FindTable(string id) =>
        _workspace.Store.Tables.FirstOrDefault(table =>
            string.Equals(table.Id, id, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(table.Name, id, StringComparison.OrdinalIgnoreCase));

    private Dictionary<string, string> LoadImages(IEnumerable<DashboardCanvas> canvases)
    {
        var images = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in canvases
                     .SelectMany(canvas => canvas.Cards ?? new List<DashboardCard>())
                     .Where(card => string.Equals(card.Type, "image", StringComparison.OrdinalIgnoreCase))
                     .Select(card => (card.ImageName ?? "").Trim())
                     .Where(name => name.Length > 0)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (name.Contains("..") || name.Contains('/') || name.Contains('\\')) continue;
            if (!_workspace.Blobs.Exists(BlobArea.Image, name)) continue;
            try
            {
                images[name] = $"data:{ImageContentType(name)};base64,{Convert.ToBase64String(_workspace.Blobs.ReadAll(BlobArea.Image, name))}";
            }
            catch
            {
                // Missing / unreadable images leave the card placeholder.
            }
        }
        return images;
    }

    private static string ImageContentType(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".webp" => "image/webp",
        ".svg" => "image/svg+xml",
        ".gif" => "image/gif",
        _ => "application/octet-stream"
    };

    private static List<string> NormalizeFormats(IReadOnlyList<string>? formats) =>
        (formats ?? Array.Empty<string>())
        .Select(format => (format ?? "").Trim().ToLowerInvariant())
        .Where(format => format.Length > 0)
        .Distinct()
        .ToList();

    private RenderedFile? WriteText(RenderOutcome outcome, string kind, string format, string outputDir, string name,
        string content) =>
        WriteBytes(outcome, kind, format, outputDir, name, new UTF8Encoding(false).GetBytes(content));

    private RenderedFile WriteBytes(RenderOutcome outcome, string kind, string format, string outputDir, string name,
        byte[] bytes)
    {
        var path = Path.Combine(outputDir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        var file = ToRendered(kind, format, path);
        outcome.Files.Add(file);
        return file;
    }

    private RenderedFile ToRendered(string kind, string format, string path)
    {
        var info = new FileInfo(path);
        return new RenderedFile
        {
            Kind = kind,
            Format = format,
            Name = info.Name,
            AbsolutePath = info.FullName,
            RelativePath = _workspace.RelativeToRoot(info.FullName),
            Size = info.Length
        };
    }
}
