using System.Text;
using System.Threading.Channels;
using ReportStudio.Data;
using ReportStudio.Docx;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Rendering;
using ReportStudio.Tenancy;

namespace ReportStudio;

public sealed class RenderQueue
{
    private readonly Channel<(string TenantId, string JobId)> _channel =
        Channel.CreateUnbounded<(string, string)>(new UnboundedChannelOptions { SingleReader = false });

    public void Enqueue(string tenantId, string jobId) => _channel.Writer.TryWrite((tenantId, jobId));

    public IAsyncEnumerable<(string TenantId, string JobId)> ReadAll(CancellationToken ct) =>
        _channel.Reader.ReadAllAsync(ct);
}

/// <summary>Runs queued render jobs. Several workers can share the queue; PDF conversion stays serialized.</summary>
public sealed class RenderWorker : BackgroundService
{
    private readonly RenderQueue _queue;
    private readonly IServiceScopeFactory _scopes;
    private readonly TenantRegistry _registry;
    private readonly ILogger<RenderWorker> _logger;

    public RenderWorker(RenderQueue queue, IServiceScopeFactory scopes, TenantRegistry registry, ILogger<RenderWorker> logger)
    {
        _queue = queue;
        _scopes = scopes;
        _registry = registry;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await foreach (var (tenantId, jobId) in _queue.ReadAll(stoppingToken))
        {
            try
            {
                var tenant = _registry.Find(tenantId);
                if (tenant is null || tenant.Disabled)
                {
                    _logger.LogWarning("Skipping job {JobId}: tenant {TenantId} is unavailable", jobId, tenantId);
                    continue;
                }

                using var scope = _scopes.CreateScope();
                scope.ServiceProvider.GetRequiredService<TenantContext>().Bind(tenant);
                using var logScope = _logger.BeginScope(new { TenantId = tenant.Id, JobId = jobId });

                var runner = scope.ServiceProvider.GetRequiredService<ReportRunner>();
                await runner.RunAsync(jobId, stoppingToken);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Job {JobId} for tenant {TenantId} failed outside the renderer", jobId, tenantId);
            }
        }
    }
}

/// <summary>
/// Renders one job (DOCX/PDF, HTML or PPTX), then captures a period snapshot so later
/// reports can compare against this period's metric and table values.
/// </summary>
public sealed class ReportRunner
{
    private readonly TenantContext _context;
    private readonly DocxRenderer _docx;
    private readonly PdfService _pdf;
    private readonly HtmlTemplateRenderer _html;
    private readonly PptxRenderer _pptx;
    private readonly MetricEngine _metrics;
    private readonly XlsxService _xlsx;
    private readonly IConfiguration _config;
    private readonly ILogger<ReportRunner> _logger;

    public ReportRunner(TenantContext context, DocxRenderer docx, PdfService pdf,
        HtmlTemplateRenderer html, PptxRenderer pptx, MetricEngine metrics, XlsxService xlsx,
        IConfiguration config, ILogger<ReportRunner> logger)
    {
        _context = context;
        _docx = docx;
        _pdf = pdf;
        _html = html;
        _pptx = pptx;
        _metrics = metrics;
        _xlsx = xlsx;
        _config = config;
        _logger = logger;
    }

    public async Task RunAsync(string jobId, CancellationToken ct)
    {
        var jobs = _context.Jobs;
        var paths = _context.Paths;
        var job = jobs.Get(jobId);
        if (job is null) return;

        jobs.Update(jobId, j => { j.Status = RenderJob.Running; j.StartedAt = DateTime.Now; });

        try
        {
            var template = _context.Store.Templates.FirstOrDefault(t => t.Id == job.TemplateId)
                           ?? throw new InvalidOperationException($"模板不存在：{job.TemplateId}");

            var templateType = string.IsNullOrWhiteSpace(template.Type) ? "docx" : template.Type.ToLowerInvariant();
            var warnings = new List<string>();
            var started = DateTime.Now;
            var baseName = ApiEndpoints.SafeFileName(string.IsNullOrWhiteSpace(job.FileName) ? template.Name : job.FileName);
            var stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            var suffix = job.Id.Length >= 6 ? job.Id[^6..] : job.Id;
            var templatePath = paths.TemplatePath(template);

            var period = ResolvePeriod(job);
            var (previous, lastYear) = ResolveComparisons(job, period, warnings);
            var snapshots = new SnapshotContext { Previous = previous, LastYear = lastYear };
            var trace = new RenderTrace();

            string? docxName = null;
            string? pdfName = null;
            string? htmlName = null;
            string? pptxName = null;
            byte[]? docxBytes = null;

            if (templateType == "html")
            {
                var html = _html.RenderFile(templatePath, FindMetric, FindTable, job.Params, warnings, trace);
                htmlName = $"{baseName}_{stamp}_{suffix}.html";
                await File.WriteAllTextAsync(Path.Combine(paths.ReportsDir, htmlName), html, Encoding.UTF8, ct);
            }
            else if (templateType == "pptx")
            {
                if (job.Formats.Contains("pptx", StringComparer.OrdinalIgnoreCase))
                {
                    pptxName = $"{baseName}_{stamp}_{suffix}.pptx";
                    _pptx.Render(templatePath, Path.Combine(paths.ReportsDir, pptxName),
                        FindMetric, FindTable, job.Params, warnings, trace);
                }
                else
                {
                    warnings.Add("PPTX模板当前仅支持输出 pptx 格式。");
                }
            }
            else
            {
                var needsDocument = job.Formats.Contains("docx", StringComparer.OrdinalIgnoreCase) ||
                                    job.Formats.Contains("pdf", StringComparer.OrdinalIgnoreCase);
                if (needsDocument)
                {
                    docxBytes = _docx.Render(templatePath, job.Params, warnings, trace, snapshots);
                    docxName = $"{baseName}_{stamp}_{suffix}.docx";
                    await File.WriteAllBytesAsync(Path.Combine(paths.ReportsDir, docxName), docxBytes, ct);
                }

                if (job.Formats.Contains("pdf", StringComparer.OrdinalIgnoreCase))
                {
                    if (!PdfService.Available)
                        throw new InvalidOperationException(OperatingSystem.IsWindows()
                            ? "服务器没有可用的 PDF 转换器：请安装 Microsoft Word 或 LibreOffice；也可改为只生成 DOCX。"
                            : "服务器没有可用的 PDF 转换器：请安装 LibreOffice（soffice）或配置 Pdf:LibreOfficePath；也可改为只生成 DOCX。");

                    docxBytes ??= _docx.Render(templatePath, job.Params, warnings, trace, snapshots);
                    var temp = Path.Combine(paths.TempDir, $"job_{job.Id}.docx");
                    await File.WriteAllBytesAsync(temp, docxBytes, ct);
                    try
                    {
                        var pdfBytes = _pdf.ToPdf(temp, out var error);
                        if (pdfBytes.Length == 0) throw new InvalidOperationException(error ?? "PDF 转换失败。");
                        pdfName = Path.ChangeExtension(docxName ?? $"{baseName}_{stamp}_{suffix}.docx", ".pdf");
                        await File.WriteAllBytesAsync(Path.Combine(paths.ReportsDir, pdfName), pdfBytes, ct);
                    }
                    finally
                    {
                        try { File.Delete(temp); } catch { /* best effort */ }
                    }
                }

                if (job.Formats.Contains("html", StringComparer.OrdinalIgnoreCase))
                {
                    htmlName = $"{baseName}_{stamp}_{suffix}.html";
                    var summary = HtmlTemplateRenderer.BuildSummary(template.Name, job.Params, warnings);
                    await File.WriteAllTextAsync(Path.Combine(paths.ReportsDir, htmlName), summary, Encoding.UTF8, ct);
                }
            }

            var snapshot = SaveSnapshot(job, template, period, trace, warnings);

            var duration = (long)(DateTime.Now - started).TotalMilliseconds;
            var size = docxBytes?.Length ?? ReadSize(paths.ReportsDir, pptxName) ?? ReadSize(paths.ReportsDir, htmlName) ?? 0;

            jobs.Update(jobId, j =>
            {
                j.Status = RenderJob.Succeeded;
                j.DocxFile = docxName;
                j.PdfFile = pdfName;
                j.HtmlFile = htmlName;
                j.PptxFile = pptxName;
                j.Warnings = warnings.Distinct().ToList();
                j.Size = size;
                j.DurationMs = duration;
                j.FinishedAt = DateTime.Now;
                j.Error = null;
                j.Period = period;
                j.SnapshotId = snapshot?.Id;
                j.PrevUsed = ToRef(previous);
                j.YoyUsed = ToRef(lastYear);
            });
            _logger.LogInformation("Rendered outputs for job {JobId} in {Duration} ms", jobId, duration);
        }
        catch (Exception ex)
        {
            jobs.Update(jobId, j =>
            {
                j.Status = RenderJob.Failed;
                j.Error = ex.Message;
                j.FinishedAt = DateTime.Now;
            });
            _logger.LogError(ex, "Render job {JobId} failed", jobId);
        }
    }

    // ---------------------------------------------------------------- snapshots

    private ReportSnapshot? SaveSnapshot(RenderJob job, TemplateDefinition template, PeriodInfo period,
        RenderTrace trace, List<string> warnings)
    {
        if (!_config.GetValue("Snapshots:Enabled", true)) return null;

        try
        {
            var metrics = new Dictionary<string, MetricResult>(trace.Metrics, StringComparer.OrdinalIgnoreCase);
            if (_config.GetValue("Snapshots:CaptureAllMetrics", false))
            {
                using var db = new DuckDbSession();
                foreach (var metric in _context.Store.Metrics)
                {
                    if (metrics.ContainsKey(metric.Id)) continue;
                    try { metrics[metric.Id] = _metrics.Evaluate(metric.Id, db, job.Params); }
                    catch (Exception ex) { warnings.Add($"快照：度量值「{metric.Name}」计算失败：{ex.Message}"); }
                }
            }

            var maxRows = _config.GetValue("Snapshots:MaxTableRows", SnapshotFactory.DefaultMaxTableRows);
            var snapshot = SnapshotFactory.Create(job.TemplateId, template.Name, job.Id, period, job.Params,
                _xlsx.LoadedFiles, metrics, trace.Tables, maxRows);
            _context.Snapshots.Save(snapshot);
            return snapshot;
        }
        catch (Exception ex)
        {
            warnings.Add($"快照保存失败：{ex.Message}");
            _logger.LogError(ex, "Saving snapshot for job {JobId} failed", job.Id);
            return null;
        }
    }

    private static PeriodInfo ResolvePeriod(RenderJob job)
    {
        if (job.Period is not null)
        {
            var period = job.Period.Clone();
            period.Normalize();
            if (period.HasDates && string.IsNullOrWhiteSpace(period.Key)) period.Key = PeriodFormatter.Key(period);
            return period;
        }

        var text = job.Params.TryGetValue("period", out var value) ? value : null;
        var parsed = PeriodParser.Parse(text);
        if (string.IsNullOrWhiteSpace(parsed.Key) && parsed.HasDates) parsed.Key = PeriodFormatter.Key(parsed);
        if (string.IsNullOrWhiteSpace(parsed.Key)) parsed.Key = DateTime.Now.ToString("yyyy-MM-dd");
        return parsed;
    }

    private (ReportSnapshot? Previous, ReportSnapshot? LastYear) ResolveComparisons(
        RenderJob job, PeriodInfo period, List<string> warnings)
    {
        var store = _context.Snapshots;
        var entries = store.List(job.TemplateId);

        SnapshotIndexEntry? previous = null;
        if (!string.IsNullOrWhiteSpace(job.ComparePrevId))
        {
            previous = entries.FirstOrDefault(e => string.Equals(e.Id, job.ComparePrevId, StringComparison.OrdinalIgnoreCase));
            if (previous is null) warnings.Add($"指定的环比快照不存在：{job.ComparePrevId}，已改为自动匹配。");
        }
        previous ??= SnapshotResolver.FindPrevious(entries, period);

        SnapshotIndexEntry? lastYear = null;
        if (!string.IsNullOrWhiteSpace(job.CompareYoyId))
        {
            lastYear = entries.FirstOrDefault(e => string.Equals(e.Id, job.CompareYoyId, StringComparison.OrdinalIgnoreCase));
            if (lastYear is null) warnings.Add($"指定的同比快照不存在：{job.CompareYoyId}，已改为自动匹配。");
        }
        lastYear ??= SnapshotResolver.FindLastYear(entries, period);

        return (previous is null ? null : store.Get(previous.Id),
                lastYear is null ? null : store.Get(lastYear.Id));
    }

    private static SnapshotRef? ToRef(ReportSnapshot? snapshot) => snapshot is null
        ? null
        : new SnapshotRef { Id = snapshot.Id, PeriodKey = snapshot.Period.Key, CreatedAt = snapshot.CreatedAt };

    private MetricDefinition? FindMetric(string id) =>
        _context.Store.Metrics.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

    private TableDefinition? FindTable(string id) =>
        _context.Store.Tables.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));

    private static long? ReadSize(string directory, string? fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName)) return null;
        var file = Path.Combine(directory, fileName);
        return File.Exists(file) ? new FileInfo(file).Length : null;
    }
}
