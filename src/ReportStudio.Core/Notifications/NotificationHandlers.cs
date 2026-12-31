using System.Net;
using System.Net.Http.Headers;
using System.Net.Mail;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace ReportStudio.Notifications;

/// <summary>URL rules per channel, shared by the API validation and the handlers.</summary>
public static class NotificationChannelRules
{
    public static string? ValidateUrl(string channel, string? url)
    {
        var value = (url ?? "").Trim();
        if (value.Length == 0) return "请填写 Webhook 地址";
        if (value.Length > 500) return "Webhook 地址最多 500 个字符";
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)) return "Webhook 地址格式不正确";
        if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
            return "Webhook 地址只支持 http / https";
        switch (channel)
        {
            case NotificationChannels.WeCom:
                if (uri.Scheme != Uri.UriSchemeHttps ||
                    !string.Equals(uri.Host, "qyapi.weixin.qq.com", StringComparison.OrdinalIgnoreCase))
                    return "企业微信 Webhook 必须是 qyapi.weixin.qq.com 的 https 地址";
                break;
            case NotificationChannels.DingTalk:
                if (uri.Scheme != Uri.UriSchemeHttps || !IsHostOrSubdomain(uri.Host, "dingtalk.com"))
                    return "钉钉 Webhook 必须是 dingtalk.com 的 https 地址";
                break;
            case NotificationChannels.Feishu:
                if (uri.Scheme != Uri.UriSchemeHttps ||
                    !(IsHostOrSubdomain(uri.Host, "feishu.cn") || IsHostOrSubdomain(uri.Host, "larksuite.com")))
                    return "飞书 Webhook 必须是 feishu.cn 或 larksuite.com 的 https 地址";
                break;
            case NotificationChannels.Webhook:
                if (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)
                    return "Webhook 地址只支持 http / https";
                break;
        }
        return null;
    }

    private static bool IsHostOrSubdomain(string host, string domain) =>
        string.Equals(host, domain, StringComparison.OrdinalIgnoreCase) ||
        host.EndsWith("." + domain, StringComparison.OrdinalIgnoreCase);
}

internal static class NotificationHttp
{
    public static async Task<(int Status, string Body)> PostAsync(NotificationSendContext context, string url,
        string json, Action<HttpRequestMessage>? configure, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
        configure?.Invoke(request);
        using var response = await context.Client.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        return ((int)response.StatusCode, body);
    }

    public static string? ReadError(string? body, params string[] numericFields)
    {
        if (string.IsNullOrWhiteSpace(body)) return null;
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.ValueKind != JsonValueKind.Object) return null;
            foreach (var field in numericFields)
            {
                if (!TryGetProperty(document.RootElement, field, out var value)) continue;
                if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var code) && code != 0)
                {
                    var message = TryGetProperty(document.RootElement, "errmsg", out var errmsg)
                        ? errmsg.GetString()
                        : TryGetProperty(document.RootElement, "msg", out var msg) ? msg.GetString()
                        : TryGetProperty(document.RootElement, "StatusMessage", out var status) ? status.GetString()
                        : null;
                    return $"{field}={code}" + (string.IsNullOrWhiteSpace(message) ? "" : $": {message}");
                }
            }
        }
        catch (JsonException)
        {
            // Non-JSON body with a 2xx status counts as delivered.
        }
        return null;
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }
        value = default;
        return false;
    }
}

/// <summary>SMTP email delivery; attachments come from the tenant's reports directory.</summary>
public sealed class EmailNotificationHandler : INotificationHandler
{
    private const long MaxAttachmentBytes = 20 * 1024 * 1024;

    public string Channel => NotificationChannels.Email;

    public async Task<NotificationDeliveryResult> SendAsync(NotificationPayload payload,
        NotificationSubscription subscription, NotificationSendContext context, CancellationToken cancellationToken = default)
    {
        var emails = (subscription.Emails ?? new List<string>())
            .Select(email => (email ?? "").Trim())
            .Where(email => email.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (emails.Count == 0)
            return Result(Ok: false, Skipped: true, Detail: "no-recipients");
        if (!context.Options.SmtpConfigured)
            return Result(Ok: false, Skipped: true, Detail: "smtp-not-configured");

        using var message = BuildMessage(payload, emails, context.Options, context.Paths);
        using var client = new SmtpClient(context.Options.Host!, context.Options.Port)
        {
            EnableSsl = context.Options.EnableSsl,
            DeliveryMethod = SmtpDeliveryMethod.Network
        };
        if (!string.IsNullOrWhiteSpace(context.Options.User))
            client.Credentials = new NetworkCredential(context.Options.User, context.Options.Password);
        await client.SendMailAsync(message, cancellationToken);
        return Result(Ok: true);
    }

    private static NotificationDeliveryResult Result(bool Ok, bool Skipped = false, string? Detail = null) => new()
    {
        Channel = NotificationChannels.Email, Ok = Ok, Skipped = Skipped, Detail = Detail
    };

    /// <summary>Builds the email (subject, plain-text body and attachments under the size cap).</summary>
    public static MailMessage BuildMessage(NotificationPayload payload, IReadOnlyList<string> recipients,
        NotifyOptions options, AppPaths paths)
    {
        var message = new MailMessage { From = new MailAddress(options.From!), Subject = payload.Subject };
        foreach (var email in recipients) message.To.Add(email);
        message.Body = payload.EffectiveText();

        long total = 0;
        foreach (var name in payload.Files ?? new List<string>())
        {
            var file = Path.GetFileName((name ?? "").Trim());
            if (file.Length == 0) continue;
            var path = Path.Combine(paths.ReportsDir, file);
            if (!File.Exists(path)) continue;
            var size = new FileInfo(path).Length;
            if (total + size > MaxAttachmentBytes) continue;   // keep messages under a typical SMTP limit
            message.Attachments.Add(new Attachment(path));
            total += size;
        }
        return message;
    }
}

/// <summary>WeCom (企业微信) group robot markdown message.</summary>
public sealed class WeComNotificationHandler : INotificationHandler
{
    public string Channel => NotificationChannels.WeCom;

    public async Task<NotificationDeliveryResult> SendAsync(NotificationPayload payload,
        NotificationSubscription subscription, NotificationSendContext context, CancellationToken cancellationToken = default)
    {
        var url = (subscription.WebhookUrl ?? "").Trim();
        if (NotificationChannelRules.ValidateUrl(Channel, url) is { } urlError)
            return Failure(urlError);

        var json = JsonSerializer.Serialize(new
        {
            msgtype = "markdown",
            markdown = new { content = payload.EffectiveMarkdown() }
        }, NotificationJson.Options);
        var (status, body) = await NotificationHttp.PostAsync(context, url, json, null, cancellationToken);
        if (status is < 200 or >= 300)
            return Failure($"企业微信返回 {status}", status);
        if (NotificationHttp.ReadError(body, "errcode") is { } error)
            return Failure($"企业微信返回错误 {error}", status);
        return new NotificationDeliveryResult { Channel = Channel, Ok = true, StatusCode = status };
    }

    private NotificationDeliveryResult Failure(string error, int? status = null) => new()
    {
        Channel = Channel, Ok = false, StatusCode = status, Error = error
    };
}

/// <summary>DingTalk (钉钉) group robot markdown message, with optional HMAC-SHA256 signing.</summary>
public sealed class DingTalkNotificationHandler : INotificationHandler
{
    public string Channel => NotificationChannels.DingTalk;

    public async Task<NotificationDeliveryResult> SendAsync(NotificationPayload payload,
        NotificationSubscription subscription, NotificationSendContext context, CancellationToken cancellationToken = default)
    {
        var url = (subscription.WebhookUrl ?? "").Trim();
        if (NotificationChannelRules.ValidateUrl(Channel, url) is { } urlError)
            return new NotificationDeliveryResult { Channel = Channel, Ok = false, Error = urlError };

        var secret = (subscription.Secret ?? "").Trim();
        if (secret.Length > 0)
        {
            var timestamp = new DateTimeOffset(DateTime.SpecifyKind(context.Clock(), DateTimeKind.Local)).ToUnixTimeMilliseconds();
            url = SignUrl(url, secret, timestamp);
        }

        var json = JsonSerializer.Serialize(new
        {
            msgtype = "markdown",
            markdown = new { title = payload.Subject, text = payload.EffectiveMarkdown() }
        }, NotificationJson.Options);
        var (status, body) = await NotificationHttp.PostAsync(context, url, json, null, cancellationToken);
        if (status is < 200 or >= 300)
            return new NotificationDeliveryResult { Channel = Channel, Ok = false, StatusCode = status, Error = $"钉钉返回 {status}" };
        if (NotificationHttp.ReadError(body, "errcode") is { } error)
            return new NotificationDeliveryResult { Channel = Channel, Ok = false, StatusCode = status, Error = $"钉钉返回错误 {error}" };
        return new NotificationDeliveryResult { Channel = Channel, Ok = true, StatusCode = status };
    }

    /// <summary>Appends timestamp and HMAC-SHA256 sign query parameters to a DingTalk robot URL.</summary>
    public static string SignUrl(string url, string secret, long timestampMs)
    {
        var stringToSign = $"{timestampMs}\n{secret}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var sign = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(stringToSign)));
        var separator = url.Contains('?') ? "&" : "?";
        return $"{url}{separator}timestamp={timestampMs}&sign={Uri.EscapeDataString(sign)}";
    }
}

/// <summary>Feishu / Lark custom bot interactive card, with optional HMAC signing.</summary>
public sealed class FeishuNotificationHandler : INotificationHandler
{
    public string Channel => NotificationChannels.Feishu;

    public async Task<NotificationDeliveryResult> SendAsync(NotificationPayload payload,
        NotificationSubscription subscription, NotificationSendContext context, CancellationToken cancellationToken = default)
    {
        var url = (subscription.WebhookUrl ?? "").Trim();
        if (NotificationChannelRules.ValidateUrl(Channel, url) is { } urlError)
            return new NotificationDeliveryResult { Channel = Channel, Ok = false, Error = urlError };

        var body = new Dictionary<string, object?>
        {
            ["msg_type"] = "interactive",
            ["card"] = new Dictionary<string, object?>
            {
                ["config"] = new { wide_screen_mode = true },
                ["header"] = new
                {
                    title = new { tag = "plain_text", content = payload.Subject },
                    template = "blue"
                },
                ["elements"] = new object[]
                {
                    new { tag = "markdown", content = payload.EffectiveMarkdown() }
                }
            }
        };

        var secret = (subscription.Secret ?? "").Trim();
        if (secret.Length > 0)
        {
            var timestamp = new DateTimeOffset(DateTime.SpecifyKind(context.Clock(), DateTimeKind.Local)).ToUnixTimeSeconds()
                .ToString(System.Globalization.CultureInfo.InvariantCulture);
            var stringToSign = $"{timestamp}\n{secret}";
            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(stringToSign));
            body["timestamp"] = timestamp;
            body["sign"] = Convert.ToBase64String(hmac.ComputeHash(Array.Empty<byte>()));
        }

        var json = JsonSerializer.Serialize(body, NotificationJson.Options);
        var (status, responseBody) = await NotificationHttp.PostAsync(context, url, json, null, cancellationToken);
        if (status is < 200 or >= 300)
            return new NotificationDeliveryResult { Channel = Channel, Ok = false, StatusCode = status, Error = $"飞书返回 {status}" };
        if (NotificationHttp.ReadError(responseBody, "code", "StatusCode") is { } error)
            return new NotificationDeliveryResult { Channel = Channel, Ok = false, StatusCode = status, Error = $"飞书返回错误 {error}" };
        return new NotificationDeliveryResult { Channel = Channel, Ok = true, StatusCode = status };
    }
}

/// <summary>
/// Generic JSON webhook: posts <c>{ event, subject, text, markdown, linkUrl, fields, files, at, source }</c>
/// with optional custom headers, bearer token and an <c>X-ReportStudio-Signature</c> HMAC header.
/// </summary>
public sealed class GenericWebhookNotificationHandler : INotificationHandler
{
    public string Channel => NotificationChannels.Webhook;

    public async Task<NotificationDeliveryResult> SendAsync(NotificationPayload payload,
        NotificationSubscription subscription, NotificationSendContext context, CancellationToken cancellationToken = default)
    {
        var url = (subscription.WebhookUrl ?? "").Trim();
        if (NotificationChannelRules.ValidateUrl(Channel, url) is { } urlError)
            return new NotificationDeliveryResult { Channel = Channel, Ok = false, Error = urlError };

        var json = JsonSerializer.Serialize(new
        {
            @event = payload.Event,
            subject = payload.Subject,
            text = payload.EffectiveText(),
            markdown = payload.EffectiveMarkdown(),
            linkUrl = payload.LinkUrl,
            fields = payload.Fields,
            files = payload.Files,
            at = payload.At,
            source = "ReportStudio"
        }, NotificationJson.Options);

        var secret = (subscription.Secret ?? "").Trim();
        string? signature = null;
        if (secret.Length > 0)
        {
            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
            signature = "sha256=" + Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(json))).ToLowerInvariant();
        }

        var (status, _) = await NotificationHttp.PostAsync(context, url, json, request =>
        {
            foreach (var pair in subscription.Headers ?? new Dictionary<string, string>())
            {
                if (string.IsNullOrWhiteSpace(pair.Key)) continue;
                if (string.Equals(pair.Key, "Content-Type", StringComparison.OrdinalIgnoreCase)) continue;
                request.Headers.TryAddWithoutValidation(pair.Key.Trim(), pair.Value ?? "");
            }
            if (!string.IsNullOrWhiteSpace(subscription.Token))
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", subscription.Token!.Trim());
            if (signature is not null)
                request.Headers.TryAddWithoutValidation("X-ReportStudio-Signature", signature);
        }, cancellationToken);

        if (status is < 200 or >= 300)
            return new NotificationDeliveryResult { Channel = Channel, Ok = false, StatusCode = status, Error = $"Webhook 返回 {status}" };
        return new NotificationDeliveryResult { Channel = Channel, Ok = true, StatusCode = status };
    }
}
