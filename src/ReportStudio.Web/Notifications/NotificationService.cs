using ReportStudio.Notifications;
using ReportStudio.Storage;
using ReportStudio.Tenancy;

namespace ReportStudio.Notifications;

public static class NotifyOptionsFactory
{
    public static NotifyOptions FromConfiguration(IConfiguration config) => new()
    {
        Enabled = config.GetValue("Notify:Enabled", true),
        Host = config["Notify:Smtp:Host"],
        Port = config.GetValue("Notify:Smtp:Port", 587),
        EnableSsl = config.GetValue("Notify:Smtp:EnableSsl", true),
        User = config["Notify:Smtp:User"],
        Password = config["Notify:Smtp:Password"],
        From = config["Notify:Smtp:From"],
        PublicBaseUrl = config["Notify:PublicBaseUrl"],
        TimeoutSeconds = config.GetValue("Notify:TimeoutSeconds", 15)
    };
}

/// <summary>
/// Builds channel-neutral payloads for finished reports and alerts, resolves the tenant's
/// subscriptions plus legacy email / WeCom fields, and hands them to <see cref="NotificationDispatcher"/>.
/// Delivery failures are logged and reported in the results; they never fail the render job or
/// bubble out of the alert loop.
/// </summary>
public sealed class NotificationService
{
    private readonly NotifyOptions _options;
    private readonly AppPaths _paths;
    private readonly ILogger<NotificationService> _logger;
    private readonly NotificationDispatcher _dispatcher;
    private readonly HttpClient _http;

    public NotificationService(IConfiguration config, AppPaths paths, ILogger<NotificationService> logger)
    {
        _options = NotifyOptionsFactory.FromConfiguration(config);
        _paths = paths;
        _logger = logger;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(Math.Clamp(_options.TimeoutSeconds, 3, 120)) };
        _dispatcher = new NotificationDispatcher(new INotificationHandler[]
        {
            new EmailNotificationHandler(),
            new WeComNotificationHandler(),
            new DingTalkNotificationHandler(),
            new FeishuNotificationHandler(),
            new GenericWebhookNotificationHandler()
        });
    }

    public NotifyOptions Options => _options;

    public IReadOnlyList<string> Channels => _dispatcher.Channels;

    /// <summary>Sends a finished report to matching subscriptions. Returns every delivery attempt.</summary>
    public async Task<IReadOnlyList<NotificationDeliveryResult>> SendAsync(RenderJob job,
        IReadOnlyList<NotificationSubscription>? configured = null, CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled) return Array.Empty<NotificationDeliveryResult>();

        var files = Outputs(job).Where(file => File.Exists(Path.Combine(_paths.ReportsDir, file.File))).ToList();
        var legacy = NotificationSubscriptions.FromLegacy(job.NotifyEmails, job.NotifyWeCom);
        var subscriptions = NotificationSubscriptions.Resolve(configured, job.NotifySubscriptionIds, legacy);
        if (subscriptions.Count == 0) return Array.Empty<NotificationDeliveryResult>();

        var payload = BuildReportPayload(job, files);
        var results = await _dispatcher.DispatchAsync(payload, subscriptions, CreateContext(), cancellationToken);
        Log(job.Id, results);
        return results;
    }

    /// <summary>
    /// Sends a plain alert message (no attachments) to the referenced subscriptions plus legacy
    /// email / WeCom fields. Returns every delivery attempt so the caller can record failures.
    /// </summary>
    public async Task<IReadOnlyList<NotificationDeliveryResult>> SendAlertAsync(string subject, string body,
        IReadOnlyList<NotificationSubscription>? configured, IEnumerable<string>? subscriptionIds,
        IReadOnlyList<string> emails, IReadOnlyList<string> webhooks, CancellationToken cancellationToken = default)
    {
        if (!_options.Enabled) return Array.Empty<NotificationDeliveryResult>();

        var legacy = NotificationSubscriptions.FromLegacy(emails, webhooks);
        var subscriptions = NotificationSubscriptions.Resolve(configured, subscriptionIds, legacy);
        if (subscriptions.Count == 0) return Array.Empty<NotificationDeliveryResult>();

        var payload = new NotificationPayload
        {
            Event = "alert",
            Subject = subject,
            Text = body,
            Markdown = $"**{subject}**\n> {body.Replace("\r\n", "\n").Replace("\n", "\n> ")}",
            LinkUrl = string.IsNullOrWhiteSpace(_options.PublicBaseUrl) ? null : _options.PublicBaseUrl!.TrimEnd('/'),
            Fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["event"] = "alert",
                ["subject"] = subject
            }
        };
        var results = await _dispatcher.DispatchAsync(payload, subscriptions, CreateContext(), cancellationToken);
        Log("alert:" + subject, results);
        return results;
    }

    private NotificationSendContext CreateContext() => new()
    {
        Options = _options,
        Paths = _paths,
        Http = _http
    };

    private NotificationPayload BuildReportPayload(RenderJob job, List<(string File, string Label)> files)
    {
        var period = string.IsNullOrWhiteSpace(job.Period?.Key) ? "" : job.Period!.Key;
        var link = string.IsNullOrWhiteSpace(_options.PublicBaseUrl) ? null : _options.PublicBaseUrl!.TrimEnd('/');
        var fileLabels = string.Join("、", files.Select(file => file.Label));
        var finishedAt = job.FinishedAt ?? DateTime.Now;
        var finishedText = finishedAt.ToString("yyyy-MM-dd HH:mm");

        var text = new System.Text.StringBuilder();
        text.AppendLine($"模板：{job.TemplateName}");
        if (period.Length > 0) text.AppendLine($"报告期：{period}");
        text.AppendLine($"生成时间：{finishedText}");
        text.AppendLine($"输出文件：{fileLabels}");
        if (job.Warnings.Count > 0) text.AppendLine($"提示：{job.Warnings.Count} 条（详见系统内作业记录）");
        if (link is not null) text.AppendLine($"打开报表系统：{link}");
        else text.AppendLine("请登录报表系统下载附件。");

        var markdown = $"**{job.TemplateName} 已生成**" +
                       (period.Length == 0 ? "" : $"\n> 报告期：{period}") +
                       $"\n> 生成时间：{finishedText}" +
                       $"\n> 输出文件：{fileLabels}\n" +
                       (link is null
                           ? "> 请登录报表系统下载附件。"
                           : $"> [打开报表系统]({link})");

        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["event"] = "report",
            ["template"] = job.TemplateName,
            ["templateId"] = job.TemplateId,
            ["jobId"] = job.Id,
            ["period"] = period,
            ["finishedAt"] = finishedText,
            ["files"] = fileLabels,
            ["warnings"] = job.Warnings.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)
        };

        return new NotificationPayload
        {
            Event = "report",
            Subject = Subject(job),
            Text = text.ToString().TrimEnd(),
            Markdown = markdown,
            LinkUrl = link,
            Fields = fields,
            Files = files.Select(file => file.File).ToList(),
            At = finishedAt
        };
    }

    private void Log(string scope, IReadOnlyList<NotificationDeliveryResult> results)
    {
        foreach (var result in results)
        {
            if (result.Ok)
            {
                _logger.LogInformation("{Scope}: notification delivered via {Channel} ({Subscription})",
                    scope, result.Channel, result.SubscriptionId);
            }
            else if (!result.Skipped)
            {
                _logger.LogWarning("{Scope}: notification via {Channel} ({Subscription}) failed: {Error}",
                    scope, result.Channel, result.SubscriptionId, result.Error);
            }
        }
    }

    private string Subject(RenderJob job)
    {
        var period = string.IsNullOrWhiteSpace(job.Period?.Key) ? DateTime.Now.ToString("yyyy-MM-dd") : job.Period!.Key;
        return $"{job.TemplateName} · {period}";
    }

    private static List<(string File, string Label)> Outputs(RenderJob job)
    {
        var files = new List<(string, string)>();
        if (!string.IsNullOrWhiteSpace(job.DocxFile)) files.Add((job.DocxFile!, "Word"));
        if (!string.IsNullOrWhiteSpace(job.PdfFile)) files.Add((job.PdfFile!, "PDF"));
        if (!string.IsNullOrWhiteSpace(job.PptxFile)) files.Add((job.PptxFile!, "PPTX"));
        if (!string.IsNullOrWhiteSpace(job.HtmlFile)) files.Add((job.HtmlFile!, "HTML"));
        return files;
    }
}
