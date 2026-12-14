using System.Net;
using System.Net.Mail;
using System.Text;
using System.Text.Json;
using ReportStudio.Storage;
using ReportStudio.Tenancy;

namespace ReportStudio.Notifications;

/// <summary>Delivery settings for scheduled reports (SMTP email and WeCom group robots).</summary>
public sealed class NotifyOptions
{
    public bool Enabled { get; init; } = true;
    public string? Host { get; init; }
    public int Port { get; init; } = 587;
    public bool EnableSsl { get; init; } = true;
    public string? User { get; init; }
    public string? Password { get; init; }
    public string? From { get; init; }
    public string? PublicBaseUrl { get; init; }

    public bool SmtpConfigured =>
        Enabled && !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(From);

    public static NotifyOptions FromConfiguration(IConfiguration config) => new()
    {
        Enabled = config.GetValue("Notify:Enabled", true),
        Host = config["Notify:Smtp:Host"],
        Port = config.GetValue("Notify:Smtp:Port", 587),
        EnableSsl = config.GetValue("Notify:Smtp:EnableSsl", true),
        User = config["Notify:Smtp:User"],
        Password = config["Notify:Smtp:Password"],
        From = config["Notify:Smtp:From"],
        PublicBaseUrl = config["Notify:PublicBaseUrl"]
    };
}

/// <summary>
/// Sends a finished scheduled report: email with attachments, plus markdown messages to the
/// configured WeCom group robots. Failures never fail the render job.
/// </summary>
public sealed class NotificationService
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    private readonly NotifyOptions _options;
    private readonly AppPaths _paths;
    private readonly ILogger<NotificationService> _logger;

    public NotificationService(IConfiguration config, AppPaths paths, ILogger<NotificationService> logger)
    {
        _options = NotifyOptions.FromConfiguration(config);
        _paths = paths;
        _logger = logger;
    }

    public NotifyOptions Options => _options;

    public async Task SendAsync(RenderJob job)
    {
        if (!_options.Enabled) return;

        var files = Outputs(job).Where(file => File.Exists(Path.Combine(_paths.ReportsDir, file.File))).ToList();
        if (job.NotifyEmails.Count > 0 && _options.SmtpConfigured)
        {
            try { await SendEmailAsync(job, files); }
            catch (Exception ex) { _logger.LogWarning(ex, "Scheduled report {JobId}: email delivery failed", job.Id); }
        }

        foreach (var webhook in job.NotifyWeCom)
        {
            try { await SendWeComAsync(job, webhook, files); }
            catch (Exception ex) { _logger.LogWarning(ex, "Scheduled report {JobId}: WeCom delivery failed", job.Id); }
        }
    }

    /// <summary>
    /// Sends a plain alert message (no attachments) through every configured channel.
    /// Failures are logged and never bubble up: a broken mailbox must not stop the alert loop.
    /// </summary>
    public async Task SendAlertAsync(string subject, string body, IReadOnlyList<string> emails,
        IReadOnlyList<string> webhooks)
    {
        if (!_options.Enabled) return;

        if (emails.Count > 0 && _options.SmtpConfigured)
        {
            try
            {
                using var message = new MailMessage { From = new MailAddress(_options.From!), Subject = subject };
                foreach (var email in emails) message.To.Add(email);
                message.Body = body;

                using var client = new SmtpClient(_options.Host!, _options.Port)
                {
                    EnableSsl = _options.EnableSsl,
                    DeliveryMethod = SmtpDeliveryMethod.Network
                };
                if (!string.IsNullOrWhiteSpace(_options.User))
                    client.Credentials = new NetworkCredential(_options.User, _options.Password);
                await client.SendMailAsync(message);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Alert mail delivery failed: {Subject}", subject);
            }
        }

        foreach (var webhook in webhooks)
        {
            try
            {
                var content = $"**{subject}**\n> {body.Replace("\n", "\n> ")}";
                var payload = JsonSerializer.Serialize(new { msgtype = "markdown", markdown = new { content } });
                using var response = await Http.PostAsync(webhook,
                    new StringContent(payload, Encoding.UTF8, "application/json"));
                if (!response.IsSuccessStatusCode)
                    _logger.LogWarning("Alert WeCom delivery failed: {Status}", (int)response.StatusCode);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Alert WeCom delivery failed");
            }
        }
    }

    private async Task SendEmailAsync(RenderJob job, List<(string File, string Label)> files)
    {
        using var message = new MailMessage { From = new MailAddress(_options.From!), Subject = Subject(job) };
        foreach (var email in job.NotifyEmails) message.To.Add(email);

        var body = new StringBuilder();
        body.AppendLine($"模板：{job.TemplateName}");
        if (!string.IsNullOrWhiteSpace(job.Period?.Key)) body.AppendLine($"报告期：{job.Period.Key}");
        body.AppendLine($"生成时间：{job.FinishedAt:yyyy-MM-dd HH:mm}");
        body.AppendLine($"输出文件：{string.Join("、", files.Select(file => file.Label))}");
        if (job.Warnings.Count > 0) body.AppendLine($"提示：{job.Warnings.Count} 条（详见系统内作业记录）");
        message.Body = body.ToString();

        long total = 0;
        foreach (var (file, _) in files)
        {
            var path = Path.Combine(_paths.ReportsDir, file);
            var size = new FileInfo(path).Length;
            if (total + size > 20 * 1024 * 1024) continue;   // keep messages under a typical SMTP limit
            message.Attachments.Add(new Attachment(path));
            total += size;
        }

        using var client = new SmtpClient(_options.Host!, _options.Port)
        {
            EnableSsl = _options.EnableSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network
        };
        if (!string.IsNullOrWhiteSpace(_options.User))
            client.Credentials = new NetworkCredential(_options.User, _options.Password);
        await client.SendMailAsync(message);
    }

    private async Task SendWeComAsync(RenderJob job, string webhook, List<(string File, string Label)> files)
    {
        var period = string.IsNullOrWhiteSpace(job.Period?.Key) ? "" : $"\n> 报告期：{job.Period!.Key}";
        var content = $"**{job.TemplateName} 已生成**{period}\n" +
                      $"> 生成时间：{job.FinishedAt:yyyy-MM-dd HH:mm}\n" +
                      $"> 输出文件：{string.Join("、", files.Select(file => file.Label))}\n" +
                      (string.IsNullOrWhiteSpace(_options.PublicBaseUrl)
                          ? "> 请登录报表系统下载附件。"
                          : $"> [打开报表系统]({_options.PublicBaseUrl.TrimEnd('/')})");

        var payload = JsonSerializer.Serialize(new { msgtype = "markdown", markdown = new { content } });
        using var response = await Http.PostAsync(webhook,
            new StringContent(payload, Encoding.UTF8, "application/json"));
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"企业微信返回 {(int)response.StatusCode}");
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
