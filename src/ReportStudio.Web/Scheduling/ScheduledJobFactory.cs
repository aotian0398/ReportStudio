using ReportStudio.Models;
using ReportStudio.Rendering;
using ReportStudio.Schedules;
using ReportStudio.Storage.Persistence;
using ReportStudio.Tenancy;

namespace ReportStudio.Scheduling;

/// <summary>Creates a render job from a schedule definition (shared by the worker and the “run now” action).</summary>
public static class ScheduledJobFactory
{
    public static readonly string[] Frequencies = { "daily", "weekly", "monthly" };

    public static readonly string[] PeriodModes =
    {
        "none", "current-day", "previous-day", "current-week", "previous-week", "current-month", "previous-month"
    };

    public static RenderJob Enqueue(TenantContext context, IJobQueue queue, ScheduleDefinition schedule, DateTime now,
        IConfiguration config)
    {
        var template = context.Store.Templates.FirstOrDefault(
                           item => string.Equals(item.Id, schedule.TemplateId, StringComparison.OrdinalIgnoreCase))
                       ?? throw new InvalidOperationException($"模板不存在：{schedule.TemplateId}");

        var formats = schedule.Formats
            .Select(format => (format ?? "").Trim().ToLowerInvariant())
            .Where(format => format is "docx" or "pdf" or "html" or "pptx")
            .Distinct()
            .ToList();
        if (formats.Count == 0) formats.Add("docx");

        // A missing PDF converter must not break a scheduled run: drop PDF and keep the rest.
        if (formats.Contains("pdf") && !PdfService.Available)
        {
            formats.Remove("pdf");
            if (formats.Count == 0) formats.Add("docx");
        }

        var parameters = new Dictionary<string, string>(schedule.Params, StringComparer.OrdinalIgnoreCase);
        var periodKey = ScheduleClock.PeriodKey(schedule.PeriodMode, now);
        if (periodKey is not null) parameters["period"] = periodKey;

        var job = new RenderJob
        {
            Id = "job_" + Guid.NewGuid().ToString("N")[..12],
            TenantId = context.Tenant!.Id,
            TemplateId = template.Id,
            TemplateName = template.Name,
            // Carried from the schedule so a role-scoped schedule keeps its filtered view when it runs.
            RowSecurityRole = schedule.RowSecurityRole,
            Params = parameters,
            Formats = formats,
            FileName = schedule.FileName,
            ScheduleId = schedule.Id,
            NotifyEmails = schedule.Emails.Where(email => !string.IsNullOrWhiteSpace(email)).Distinct().ToList(),
            NotifyWeCom = schedule.WeComWebhooks.Where(url => !string.IsNullOrWhiteSpace(url)).Distinct().ToList(),
            NotifySubscriptionIds = (schedule.SubscriptionIds ?? new List<string>())
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
            CreatedAt = now
        };

        context.Jobs.Add(job);
        queue.Enqueue(job.TenantId, job.Id);
        return job;
    }
}
