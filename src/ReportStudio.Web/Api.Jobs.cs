using Microsoft.AspNetCore.RateLimiting;
using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;
using ReportStudio.Rendering;
using ReportStudio.Security;
using ReportStudio.Tenancy;

namespace ReportStudio;

public sealed class JobRequest
{
    public string TemplateId { get; set; } = "";
    public Dictionary<string, string>? Params { get; set; }
    public List<string>? Formats { get; set; }
    public string? FileName { get; set; }

    /// <summary>Structured reporting period (falls back to the "period" parameter).</summary>
    public PeriodRequest? Period { get; set; }

    /// <summary>Optional explicit snapshots for the previous-period / last-year comparisons.</summary>
    public string? ComparePrevId { get; set; }
    public string? CompareYoyId { get; set; }
}

public sealed class PeriodRequest
{
    public string? Key { get; set; }
    public DateTime? Start { get; set; }
    public DateTime? End { get; set; }
    public string? Granularity { get; set; }
}

/// <summary>Asynchronous report generation: submit a job, poll it, download via signed links.</summary>
public static class JobApi
{
    public static void MapJobApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapPost("/jobs", (JobRequest request, TenantContext context, IJobQueue queue,
            FileLinkService links, IConfiguration config, RowSecurityContext security, TenantAuthorization auth) =>
        {
            if (string.IsNullOrWhiteSpace(request.TemplateId))
                return Results.BadRequest(new { error = "请提供 templateId" });

            var template = context.Store.Templates.FirstOrDefault(t => t.Id == request.TemplateId);
            if (template is null) return Results.BadRequest(new { error = "模板不存在" });
            if (auth.GuardDefinition(template) is { } denied) return denied;

            var formats = (request.Formats ?? new List<string> { "docx" })
                .Select(format => (format ?? "").Trim().ToLowerInvariant())
                .Where(format => format is "docx" or "pdf" or "html" or "pptx")
                .Distinct()
                .ToList();
            if (formats.Count == 0)
                return Results.BadRequest(new { error = "输出格式只支持 docx / pdf / html / pptx" });
            if (formats.Contains("pdf") && !PdfService.Available)
                return Results.Json(new
                {
                    error = OperatingSystem.IsWindows()
                        ? "当前服务器没有可用的 PDF 转换器：请安装 Microsoft Word 或 LibreOffice。"
                        : "当前服务器没有可用的 PDF 转换器：请安装 LibreOffice（soffice）或配置 Pdf:LibreOfficePath。"
                }, statusCode: 503);

            var job = new RenderJob
            {
                Id = "job_" + Guid.NewGuid().ToString("N")[..12],
                TenantId = context.Tenant!.Id,
                TemplateId = template.Id,
                TemplateName = template.Name,
                Project = template.Project,
                // A tenant-defined role keeps filtering rows while the job runs in the background;
                // Owner / Member / API key jobs stay system renders (as before).
                RowSecurityRole = security.IsRestricted ? security.Role : null,
                Params = request.Params ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
                Formats = formats,
                FileName = request.FileName,
                Period = BuildPeriod(request.Period),
                ComparePrevId = string.IsNullOrWhiteSpace(request.ComparePrevId) ? null : request.ComparePrevId.Trim(),
                CompareYoyId = string.IsNullOrWhiteSpace(request.CompareYoyId) ? null : request.CompareYoyId.Trim(),
                CreatedAt = DateTime.Now
            };

            context.Jobs.Add(job);
            queue.Enqueue(job.TenantId, job.Id);

            return Results.Accepted($"/api/jobs/{job.Id}", View(job, context, links, config));
        }).RequireRateLimiting("jobs");

        api.MapGet("/jobs", (TenantContext context, FileLinkService links, IConfiguration config, int? limit,
            RowSecurityContext security, TenantAuthorization auth) =>
            Results.Ok(context.Jobs.List(200)
                .Where(job => security.CanSeeScope(job.RowSecurityRole))
                .Where(job => CanAccessJob(job, context.Store, auth))
                .Take(Math.Clamp(limit ?? 20, 1, 200))
                .Select(job => View(job, context, links, config))));

        api.MapGet("/jobs/{id}", (string id, TenantContext context, FileLinkService links, IConfiguration config,
            RowSecurityContext security, TenantAuthorization auth) =>
        {
            var job = context.Jobs.Get(id);
            if (job is null || !security.CanSeeScope(job.RowSecurityRole))
                return Results.NotFound(new { error = "作业不存在" });
            if (!CanAccessJob(job, context.Store, auth))
                return auth.Forbidden("无权访问该项目或文件夹的作业。");
            return Results.Ok(View(job, context, links, config));
        });

        api.MapGet("/snapshots", (TenantContext context, string? templateId, int? limit, RowSecurityContext security,
            TenantAuthorization auth) =>
        {
            // A restricted caller only sees snapshots of templates whose project/folder it can access.
            if (auth.HasProjectRestrictions && !string.IsNullOrWhiteSpace(templateId))
            {
                var requested = context.Store.FindDefinition(DefinitionKind.Template, templateId);
                if (requested is not null && auth.GuardDefinition(requested) is { } denied) return denied;
            }
            var entries = context.Snapshots.List(templateId)
                .Where(entry => security.CanSeeScope(entry.RowSecurityRole))
                .Where(entry => CanAccessSnapshotTemplate(entry.TemplateId, context.Store, auth))
                .Take(Math.Clamp(limit ?? 50, 1, 200));
            return Results.Ok(entries.Select(e => new
            {
                e.Id,
                e.TemplateId,
                e.TemplateName,
                e.PeriodKey,
                e.PeriodStart,
                e.PeriodEnd,
                e.Granularity,
                e.CreatedAt,
                e.JobId
            }));
        });

        // Signed download: the token itself grants access, so no API key is required here.
        api.MapGet("/files/{token}", (string token, FileLinkService links, TenantRegistry registry) =>
        {
            if (!links.TryResolve(token, out var link))
                return Results.NotFound(new { error = "链接无效或已过期" });

            var tenant = registry.Find(link.TenantId);
            if (tenant is null || tenant.Disabled) return Results.NotFound(new { error = "链接无效" });

            // The token carries the blob key (tenant | area | name); the store decides where it lives.
            var area = link.Kind switch
            {
                "reports" => BlobArea.Report,
                "uploads" => BlobArea.Upload,
                _ => (BlobArea?)null
            };
            if (area is null) return Results.NotFound(new { error = "链接无效" });

            var safe = Path.GetFileName(link.FileName);
            if (string.IsNullOrWhiteSpace(safe)) return Results.NotFound(new { error = "链接无效" });

            var blobs = registry.BlobsFor(tenant.Id);
            if (!blobs.Exists(area.Value, safe))
                return Results.NotFound(new { error = "文件不存在或已被清理" });

            string contentType;
            if (safe.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase))
                contentType = "application/pdf";
            else if (safe.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || safe.EndsWith(".htm", StringComparison.OrdinalIgnoreCase))
                contentType = "text/html; charset=utf-8";
            else if (safe.EndsWith(".pptx", StringComparison.OrdinalIgnoreCase))
                contentType = "application/vnd.openxmlformats-officedocument.presentationml.presentation";
            else
                contentType = "application/vnd.openxmlformats-officedocument.wordprocessingml.document";
            return Results.File(blobs.OpenRead(area.Value, safe), contentType, safe);
        });
    }

    /// <summary>
    /// File names of report outputs the caller may see. Unrestricted callers (Owner / Member / API
    /// key) get null = every file; a tenant-defined role only gets outputs of its own jobs, so raw
    /// report listings cannot be used to download another scope's unfiltered report.
    /// </summary>
    public static HashSet<string>? ReportFilesFor(RowSecurityContext security, JobStore jobs)
    {
        if (!security.IsRestricted) return null;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var job in jobs.List(200))
        {
            if (!security.CanSeeScope(job.RowSecurityRole)) continue;
            foreach (var file in new[] { job.DocxFile, job.PdfFile, job.HtmlFile, job.PptxFile })
                if (!string.IsNullOrWhiteSpace(file)) names.Add(file!);
        }
        return names;
    }

    public static bool CanAccessJob(RenderJob job, ReportStore store, TenantAuthorization auth)
    {
        if (!auth.HasProjectRestrictions) return true;
        var template = store.FindDefinition(DefinitionKind.Template, job.TemplateId);
        if (template is not null && template.Project is not null) return auth.CanAccess(template.Project, template.Folder);
        return job.Project is not null && auth.CanAccessProject(job.Project);
    }

    private static bool CanAccessSnapshotTemplate(string templateId, ReportStore store, TenantAuthorization auth)
    {
        if (!auth.HasProjectRestrictions) return true;
        var template = store.FindDefinition(DefinitionKind.Template, templateId);
        return template is not null && auth.CanAccess(template.Project, template.Folder);
    }

    private static object View(RenderJob job, TenantContext context, FileLinkService links, IConfiguration config)
    {
        var minutes = Math.Clamp(config.GetValue("Files:UrlTtlMinutes", 60), 1, 24 * 60);
        string? Url(string? file) =>
            file is null ? null : "/api/files/" + links.Create(context.Tenant!.Id, "reports", file, TimeSpan.FromMinutes(minutes));

        return new
        {
            job.Id,
            job.Status,
            job.ClaimedBy,
            job.TemplateId,
            job.TemplateName,
            job.Formats,
            job.FileName,
            job.Warnings,
            job.Error,
            job.Size,
            job.DurationMs,
            job.CreatedAt,
            job.StartedAt,
            job.FinishedAt,
            period = job.Period is null ? null : new
            {
                key = job.Period.Key,
                start = job.Period.Start,
                end = job.Period.End,
                granularity = job.Period.Granularity
            },
            job.SnapshotId,
            comparedPrev = job.PrevUsed,
            comparedYoy = job.YoyUsed,
            files = new { docx = Url(job.DocxFile), pdf = Url(job.PdfFile), html = Url(job.HtmlFile), pptx = Url(job.PptxFile) },
            urlsExpireInMinutes = minutes
        };
    }

    private static PeriodInfo? BuildPeriod(PeriodRequest? request)
    {
        if (request is null) return null;

        var period = new PeriodInfo
        {
            Key = (request.Key ?? "").Trim(),
            Start = request.Start,
            End = request.End,
            Granularity = string.IsNullOrWhiteSpace(request.Granularity) ? "custom" : request.Granularity.Trim().ToLowerInvariant()
        };

        if (!period.HasDates && period.Key.Length > 0)
            period = PeriodParser.Parse(period.Key);

        period.Normalize();
        if (period.HasDates && string.IsNullOrWhiteSpace(period.Key)) period.Key = PeriodFormatter.Key(period);
        return period.HasDates || period.Key.Length > 0 ? period : null;
    }
}
