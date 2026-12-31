using System.Text;
using ReportStudio.Data;
using ReportStudio.Docx;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Rendering;
using ReportStudio.Security;
using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;
using ReportStudio.Storage.Persistence.Postgres;
using ReportStudio.Tenancy;

namespace ReportStudio;

/// <summary>
/// Runs queued render jobs. The queue decides which job this worker gets: the in-process
/// channel for a single instance, <c>FOR UPDATE SKIP LOCKED</c> claiming across instances
/// when PostgreSQL is the backend. PDF conversion stays serialized per process.
/// </summary>
public sealed class RenderWorker : BackgroundService
{
    private readonly IJobQueue _queue;
    private readonly IServiceScopeFactory _scopes;
    private readonly TenantRegistry _registry;
    private readonly ILogger<RenderWorker> _logger;
    private readonly TimeSpan _renderGrace;
    private readonly CancellationTokenSource _renderCts = new();

    public RenderWorker(IJobQueue queue, IServiceScopeFactory scopes, TenantRegistry registry,
        IConfiguration config, ILogger<RenderWorker> logger)
    {
        _queue = queue;
        _scopes = scopes;
        _registry = registry;
        _logger = logger;
        _renderGrace = TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Shutdown:JobGraceSeconds", 25), 0, 600));
    }

    /// <summary>Identifies this process in logs and /api/health.</summary>
    public string WorkerId => _queue is PostgresJobQueue postgres
        ? postgres.WorkerId
        : $"{Environment.MachineName}/{Environment.ProcessId}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // On shutdown nobody claims new work; an in-flight render gets a grace period to finish
        // (cancelling it half way would leave a partial report and a stuck snapshot).
        using var shutdown = stoppingToken.Register(() =>
        {
            if (_renderGrace > TimeSpan.Zero)
                _renderCts.CancelAfter(_renderGrace);
            else
                _renderCts.Cancel();
        });

        // A previous process may have died mid-render; put those jobs back in the queue.
        if (_queue is PostgresJobQueue postgres)
        {
            try
            {
                var recovered = postgres.RecoverStale(TimeSpan.FromMinutes(30));
                if (recovered > 0)
                    _logger.LogWarning("Re-queued {Count} render jobs left running by a previous process", recovered);
                _logger.LogInformation("Render worker {WorkerId} is claiming jobs from the shared queue", postgres.WorkerId);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Recovering stale render jobs failed");
            }
        }

        var failures = 0;
        while (!stoppingToken.IsCancellationRequested)
        {
            QueuedJob? claim;
            try
            {
                claim = await _queue.DequeueAsync(stoppingToken);
                failures = 0;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                // A transient storage error (for example a PostgreSQL timeout) must never fault
                // this BackgroundService: the default host behaviour would stop the whole web app.
                failures++;
                var delay = TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, Math.Min(failures, 5))));
                _logger.LogWarning(ex, "Claiming the next render job failed; retrying in {Delay}s", delay.TotalSeconds);
                try { await Task.Delay(delay, stoppingToken); }
                catch (OperationCanceledException) { break; }
                continue;
            }

            if (claim is not { } job)
            {
                try { await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken); }
                catch (OperationCanceledException) { break; }
                continue;
            }

            try
            {
                var tenant = _registry.Find(job.TenantId);
                if (tenant is null || tenant.Disabled)
                {
                    _logger.LogWarning("Skipping job {JobId}: tenant {TenantId} is unavailable", job.JobId, job.TenantId);
                    continue;
                }

                using var scope = _scopes.CreateScope();
                scope.ServiceProvider.GetRequiredService<TenantContext>().Bind(tenant);
                using var _ = _logger.BeginScope(new { TenantId = tenant.Id, JobId = job.JobId });

                var runner = scope.ServiceProvider.GetRequiredService<ReportRunner>();
                await runner.RunAsync(job.JobId, _renderCts.Token);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Job {JobId} for tenant {TenantId} failed outside the renderer", job.JobId, job.TenantId);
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
    private readonly IBlobStore _blobs;
    private readonly IConfiguration _config;
    private readonly ReportStudio.Notifications.NotificationService _notify;
    private readonly RowSecurityContext _security;
    private readonly ILogger<ReportRunner> _logger;

    public ReportRunner(TenantContext context, DocxRenderer docx, PdfService pdf,
        HtmlTemplateRenderer html, PptxRenderer pptx, MetricEngine metrics, XlsxService xlsx,
        IBlobStore blobs, IConfiguration config, ReportStudio.Notifications.NotificationService notify,
        RowSecurityContext security,
        ILogger<ReportRunner> logger)
    {
        _context = context;
        _docx = docx;
        _pdf = pdf;
        _html = html;
        _pptx = pptx;
        _metrics = metrics;
        _xlsx = xlsx;
        _blobs = blobs;
        _config = config;
        _notify = notify;
        _security = security;
        _logger = logger;
    }

    public async Task RunAsync(string jobId, CancellationToken ct)
    {
        var jobs = _context.Jobs;
        var job = jobs.Get(jobId);
        if (job is null) return;

        // The submitting user's tenant-defined role travels with the job, so background rendering
        // reads the same rows the user could see in previews (null = system / unrestricted).
        _security.Role = job.RowSecurityRole;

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
            var templatePath = _blobs.LocalPath(BlobArea.Template, template.FileName);

            var renderParams = _context.Store.EffectiveParameters(template.Project, job.Params);
            var period = ResolvePeriod(job, renderParams);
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
                var html = _html.RenderFile(templatePath, FindMetric, FindTable, renderParams, warnings, trace);
                htmlName = $"{baseName}_{stamp}_{suffix}.html";
                WriteText(htmlName, html);
            }
            else if (templateType == "pptx")
            {
                if (job.Formats.Contains("pptx", StringComparer.OrdinalIgnoreCase))
                {
                    pptxName = $"{baseName}_{stamp}_{suffix}.pptx";
                    _pptx.Render(templatePath, _blobs.LocalPath(BlobArea.Report, pptxName),
                        FindMetric, FindTable, renderParams, warnings, trace);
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
                    docxBytes = _docx.Render(templatePath, renderParams, warnings, trace, snapshots);
                    docxName = $"{baseName}_{stamp}_{suffix}.docx";
                    _blobs.Write(BlobArea.Report, docxName, docxBytes);
                }

                if (job.Formats.Contains("pdf", StringComparer.OrdinalIgnoreCase))
                {
                    if (!PdfService.Available)
                        throw new InvalidOperationException(OperatingSystem.IsWindows()
                            ? "服务器没有可用的 PDF 转换器：请安装 Microsoft Word 或 LibreOffice；也可改为只生成 DOCX。"
                            : "服务器没有可用的 PDF 转换器：请安装 LibreOffice（soffice）或配置 Pdf:LibreOfficePath；也可改为只生成 DOCX。");

                    docxBytes ??= _docx.Render(templatePath, renderParams, warnings, trace, snapshots);
                    var tempName = $"job_{job.Id}.docx";
                    _blobs.Write(BlobArea.Temp, tempName, docxBytes);
                    try
                    {
                        var pdfBytes = _pdf.ToPdf(_blobs.LocalPath(BlobArea.Temp, tempName), out var error);
                        if (pdfBytes.Length == 0) throw new InvalidOperationException(error ?? "PDF 转换失败。");
                        pdfName = Path.ChangeExtension(docxName ?? $"{baseName}_{stamp}_{suffix}.docx", ".pdf");
                        _blobs.Write(BlobArea.Report, pdfName, pdfBytes);
                    }
                    finally
                    {
                        _blobs.Delete(BlobArea.Temp, tempName);
                    }
                }

                if (job.Formats.Contains("html", StringComparer.OrdinalIgnoreCase))
                {
                    htmlName = $"{baseName}_{stamp}_{suffix}.html";
                    var summary = HtmlTemplateRenderer.BuildSummary(template.Name, renderParams, warnings);
                    WriteText(htmlName, summary);
                }
            }

            var snapshot = SaveSnapshot(job, template, period, trace, warnings, renderParams);

            var duration = (long)(DateTime.Now - started).TotalMilliseconds;
            var size = docxBytes?.Length ?? ReportSize(pptxName) ?? ReportSize(htmlName) ?? 0;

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

            UpdateScheduleStatus(job.ScheduleId, RenderJob.Succeeded, null);

            // Scheduled jobs push the finished files by email / WeCom; delivery never fails the job.
            var finished = jobs.Get(jobId);
            if (finished is not null && (finished.NotifyEmails.Count > 0 || finished.NotifyWeCom.Count > 0 ||
                                         finished.NotifySubscriptionIds.Count > 0))
            {
                try { await _notify.SendAsync(finished, _context.Tenant?.NotificationSubscriptions); }
                catch (Exception notifyError)
                {
                    _logger.LogWarning(notifyError, "Job {JobId}: notification failed", jobId);
                }
            }
        }
        catch (Exception ex)
        {
            jobs.Update(jobId, j =>
            {
                j.Status = RenderJob.Failed;
                j.Error = ex.Message;
                j.FinishedAt = DateTime.Now;
            });
            UpdateScheduleStatus(job.ScheduleId, RenderJob.Failed, ex.Message);
            _logger.LogError(ex, "Render job {JobId} failed", jobId);
        }
    }

    /// <summary>Reflects the job result on the schedule so the list shows 成功 / 失败.</summary>
    private void UpdateScheduleStatus(string? scheduleId, string status, string? message)
    {
        if (string.IsNullOrWhiteSpace(scheduleId)) return;
        try
        {
            var schedule = _context.Store.Schedules.FirstOrDefault(item => item.Id == scheduleId);
            if (schedule is null) return;
            schedule.LastStatus = status;
            schedule.LastMessage = message;
            _context.Store.Save(schedule);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Updating schedule {ScheduleId} status failed", scheduleId);
        }
    }

    // ---------------------------------------------------------------- snapshots

    private ReportSnapshot? SaveSnapshot(RenderJob job, TemplateDefinition template, PeriodInfo period,
        RenderTrace trace, List<string> warnings, IReadOnlyDictionary<string, string> renderParams)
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
                    try { metrics[metric.Id] = _metrics.Evaluate(metric.Id, db, renderParams); }
                    catch (Exception ex) { warnings.Add($"快照：度量值「{metric.Name}」计算失败：{ex.Message}"); }
                }
            }

            var maxRows = _config.GetValue("Snapshots:MaxTableRows", SnapshotFactory.DefaultMaxTableRows);
            var snapshot = SnapshotFactory.Create(job.TemplateId, template.Name, job.Id, period, renderParams,
                _xlsx.LoadedFiles, metrics, trace.Tables, maxRows);
            snapshot.RowSecurityRole = job.RowSecurityRole;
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

    private static PeriodInfo ResolvePeriod(RenderJob job, IReadOnlyDictionary<string, string> parameters)
    {
        if (job.Period is not null)
        {
            var period = job.Period.Clone();
            period.Normalize();
            if (period.HasDates && string.IsNullOrWhiteSpace(period.Key)) period.Key = PeriodFormatter.Key(period);
            return period;
        }

        var text = parameters.TryGetValue("period", out var value) ? value : null;
        var parsed = PeriodParser.Parse(text);
        if (string.IsNullOrWhiteSpace(parsed.Key) && parsed.HasDates) parsed.Key = PeriodFormatter.Key(parsed);
        if (string.IsNullOrWhiteSpace(parsed.Key)) parsed.Key = DateTime.Now.ToString("yyyy-MM-dd");
        return parsed;
    }

    private (ReportSnapshot? Previous, ReportSnapshot? LastYear) ResolveComparisons(
        RenderJob job, PeriodInfo period, List<string> warnings)
    {
        var store = _context.Snapshots;
        // Restricted roles only compare against snapshots produced under their own role.
        var entries = store.List(job.TemplateId)
            .Where(entry => _security.CanSeeScope(entry.RowSecurityRole))
            .ToList();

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

    private void WriteText(string? name, string text)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        _blobs.WriteText(BlobArea.Report, name, text);
    }

    private long? ReportSize(string? name) =>
        string.IsNullOrWhiteSpace(name) ? null : _blobs.Size(BlobArea.Report, name);
}
