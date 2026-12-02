using ReportStudio.Models;
using ReportStudio.Notifications;
using ReportStudio.Schedules;
using ReportStudio.Scheduling;
using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;
using ReportStudio.Tenancy;

namespace ReportStudio;

public sealed class ScheduleToggleRequest
{
    public bool Enabled { get; set; }
}

/// <summary>CRUD, manual run and delivery status for scheduled reports.</summary>
public static class ScheduleApi
{
    public static void MapScheduleApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/schedules", (TenantContext context) => Results.Ok(context.Store.Schedules
            .OrderBy(schedule => schedule.Name, StringComparer.CurrentCulture)
            .Select(schedule => View(schedule, context.Store, DateTime.Now))));

        api.MapPost("/schedules", (ScheduleDefinition input, TenantContext context) =>
        {
            var error = Validate(input, context.Store);
            if (error is not null) return Results.BadRequest(new { error });

            input.Id = string.IsNullOrWhiteSpace(input.Id)
                ? "sch_" + Guid.NewGuid().ToString("N")[..10]
                : input.Id.Trim();
            input.Project = ProjectDefaults.Normalize(input.Project);
            try { return Results.Ok(View(context.Store.Save(input), context.Store, DateTime.Now)); }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        api.MapDelete("/schedules/{id}", (string id, TenantContext context) =>
            context.Store.DeleteSchedule(id)
                ? Results.NoContent()
                : Results.NotFound(new { error = "定时任务不存在" }));

        api.MapPost("/schedules/{id}/toggle", (string id, ScheduleToggleRequest request, TenantContext context) =>
        {
            var schedule = context.Store.Schedules.FirstOrDefault(item => item.Id == id);
            if (schedule is null) return Results.NotFound(new { error = "定时任务不存在" });
            schedule.Enabled = request.Enabled;
            return Results.Ok(View(context.Store.Save(schedule), context.Store, DateTime.Now));
        });

        api.MapPost("/schedules/{id}/run", (string id, TenantContext context, IJobQueue queue,
            IConfiguration config) =>
        {
            var schedule = context.Store.Schedules.FirstOrDefault(item => item.Id == id);
            if (schedule is null) return Results.NotFound(new { error = "定时任务不存在" });

            try
            {
                var job = ScheduledJobFactory.Enqueue(context, queue, schedule, DateTime.Now, config);
                schedule.LastRunAt = DateTime.Now;
                schedule.LastStatus = "queued";
                schedule.LastJobId = job.Id;
                schedule.LastMessage = "手动触发";
                context.Store.Save(schedule);
                return Results.Accepted($"/api/jobs/{job.Id}", new { jobId = job.Id });
            }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        api.MapGet("/schedules/status", (IConfiguration config) =>
        {
            var options = NotifyOptions.FromConfiguration(config);
            return Results.Ok(new
            {
                smtpConfigured = options.SmtpConfigured,
                smtpFrom = config["Notify:Smtp:From"],
                smtpHost = config["Notify:Smtp:Host"],
                publicBaseUrl = config["Notify:PublicBaseUrl"],
                workerEnabled = config.GetValue("Schedules:WorkerEnabled", true)
            });
        });
    }

    private static string? Validate(ScheduleDefinition input, ReportStore store)
    {
        if (string.IsNullOrWhiteSpace(input.Name)) return "请填写任务名称";
        if (input.Name.Length > 60) return "任务名称最多 60 个字符";

        var templateId = (input.TemplateId ?? "").Trim();
        if (templateId.Length == 0) return "请选择模板";
        if (!store.Templates.Any(template => string.Equals(template.Id, templateId, StringComparison.OrdinalIgnoreCase)))
            return $"模板不存在：{templateId}";
        input.TemplateId = templateId;

        input.Formats = (input.Formats ?? new List<string>())
            .Select(format => (format ?? "").Trim().ToLowerInvariant())
            .Where(format => format is "docx" or "pdf" or "html" or "pptx")
            .Distinct()
            .ToList();
        if (input.Formats.Count == 0) input.Formats.Add("docx");

        input.Frequency = (input.Frequency ?? "").Trim().ToLowerInvariant();
        if (!ScheduledJobFactory.Frequencies.Contains(input.Frequency))
            return "频率只支持 daily / weekly / monthly";

        if (!ScheduleClock.TryParseTime(input.Time, out _)) return "执行时间格式应为 HH:mm";
        input.Time = (input.Time ?? "").Trim();
        input.DayOfWeek = Math.Clamp(input.DayOfWeek, 1, 7);
        input.DayOfMonth = Math.Clamp(input.DayOfMonth, 1, 31);

        input.PeriodMode = (input.PeriodMode ?? "").Trim().ToLowerInvariant();
        if (!ScheduledJobFactory.PeriodModes.Contains(input.PeriodMode)) input.PeriodMode = "none";

        input.Emails = (input.Emails ?? new List<string>())
            .Select(email => (email ?? "").Trim())
            .Where(email => email.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(20)
            .ToList();
        if (input.Emails.Any(email => email.Length > 200 || !email.Contains('@')))
            return "收件人邮箱格式不正确";

        input.WeComWebhooks = (input.WeComWebhooks ?? new List<string>())
            .Select(url => (url ?? "").Trim())
            .Where(url => url.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(10)
            .ToList();
        if (input.WeComWebhooks.Any(url => url.Length > 500 ||
                                           !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                                           !url.Contains("qyapi.weixin.qq.com", StringComparison.OrdinalIgnoreCase)))
            return "企业微信 Webhook 必须是 qyapi.weixin.qq.com 的 https 地址";

        input.Params = (input.Params ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase))
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key))
            .Take(50)
            .ToDictionary(pair => pair.Key.Trim(), pair => pair.Value ?? "",
                StringComparer.OrdinalIgnoreCase);

        return null;
    }

    private static object View(ScheduleDefinition schedule, ReportStore store, DateTime now) => new
    {
        schedule.Id,
        schedule.Name,
        schedule.Project,
        schedule.TemplateId,
        templateName = store.Templates.FirstOrDefault(template =>
            string.Equals(template.Id, schedule.TemplateId, StringComparison.OrdinalIgnoreCase))?.Name,
        schedule.Formats,
        schedule.Params,
        schedule.FileName,
        schedule.Frequency,
        schedule.DayOfWeek,
        schedule.DayOfMonth,
        schedule.Time,
        schedule.PeriodMode,
        schedule.Emails,
        schedule.WeComWebhooks,
        schedule.Enabled,
        schedule.LastRunAt,
        schedule.LastStatus,
        schedule.LastMessage,
        schedule.LastJobId,
        nextRunAt = ScheduleClock.NextRun(schedule, schedule.LastRunAt ?? schedule.UpdatedAt),
        schedule.Version,
        schedule.UpdatedAt
    };
}
