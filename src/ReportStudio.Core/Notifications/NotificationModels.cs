using System.Text;
using System.Text.Json;
using ReportStudio.Storage;

namespace ReportStudio.Notifications;

/// <summary>Delivery settings for scheduled reports and alerts.</summary>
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
    public int TimeoutSeconds { get; init; } = 15;

    public bool SmtpConfigured =>
        Enabled && !string.IsNullOrWhiteSpace(Host) && !string.IsNullOrWhiteSpace(From);
}

/// <summary>Supported notification channels.</summary>
public static class NotificationChannels
{
    public const string Email = "email";
    public const string WeCom = "wecom";
    public const string DingTalk = "dingtalk";
    public const string Feishu = "feishu";
    public const string Webhook = "webhook";

    public static readonly string[] All = { Email, WeCom, DingTalk, Feishu, Webhook };

    public static string Normalize(string? channel)
    {
        var key = (channel ?? "").Trim().ToLowerInvariant();
        return key switch
        {
            "email" or "mail" or "smtp" => Email,
            "wecom" or "weixin" or "qywx" or "wechat" => WeCom,
            "dingtalk" or "dingding" or "ding" => DingTalk,
            "feishu" or "lark" or "feishu-bot" or "lark-bot" => Feishu,
            "webhook" or "generic" or "generic-webhook" => Webhook,
            _ => ""
        };
    }
}

/// <summary>
/// A delivery target: one channel plus its destination configuration. Subscriptions are stored
/// per tenant and referenced by id from schedules / alerts; legacy <c>Emails</c> and
/// <c>WeComWebhooks</c> fields are converted to implicit subscriptions at send time.
/// </summary>
public sealed class NotificationSubscription
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    /// <summary>email | wecom | dingtalk | feishu | webhook</summary>
    public string Channel { get; set; } = NotificationChannels.Email;
    public bool Enabled { get; set; } = true;

    /// <summary>Recipients for the email channel.</summary>
    public List<string> Emails { get; set; } = new();
    /// <summary>Robot / webhook URL (wecom, dingtalk, feishu, webhook).</summary>
    public string? WebhookUrl { get; set; }
    /// <summary>Optional signing secret (DingTalk / Feishu robots, generic webhook HMAC signature).</summary>
    public string? Secret { get; set; }
    /// <summary>Optional bearer token sent in the Authorization header (generic webhook).</summary>
    public string? Token { get; set; }
    /// <summary>Optional extra HTTP headers (generic webhook).</summary>
    public Dictionary<string, string> Headers { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Event filter: empty = all events; otherwise subset of report / alert.</summary>
    public List<string> Events { get; set; } = new();
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

/// <summary>Channel-neutral notification content handed to every handler.</summary>
public sealed class NotificationPayload
{
    /// <summary>report | alert | test</summary>
    public string Event { get; set; } = "report";
    public string Subject { get; set; } = "";
    /// <summary>Plain-text body (email).</summary>
    public string Text { get; set; } = "";
    /// <summary>Markdown body for chat robots; falls back to Text.</summary>
    public string? Markdown { get; set; }
    public string? LinkUrl { get; set; }
    public Dictionary<string, string> Fields { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Output file names under the tenant's reports directory (email attachments).</summary>
    public List<string> Files { get; set; } = new();
    public DateTime At { get; set; } = DateTime.Now;

    /// <summary>Markdown with the subject header when the caller did not build one.</summary>
    public string EffectiveMarkdown()
    {
        if (!string.IsNullOrWhiteSpace(Markdown)) return Markdown!;
        var builder = new StringBuilder();
        builder.Append("**").Append(Subject).Append("**");
        if (!string.IsNullOrWhiteSpace(Text))
            builder.Append('\n').Append("> ").Append(Text.Replace("\r\n", "\n").Replace("\n", "\n> "));
        if (!string.IsNullOrWhiteSpace(LinkUrl))
            builder.Append("\n> [打开报表系统](").Append(LinkUrl).Append(')');
        return builder.ToString();
    }

    public string EffectiveText()
    {
        if (string.IsNullOrWhiteSpace(LinkUrl)) return Text;
        return Text + "\n" + LinkUrl;
    }
}

public sealed class NotificationDeliveryResult
{
    public string Channel { get; init; } = "";
    public string SubscriptionId { get; init; } = "";
    public string SubscriptionName { get; init; } = "";
    public bool Ok { get; init; }
    public bool Skipped { get; init; }
    public int? StatusCode { get; init; }
    public string? Error { get; init; }
    public string? Detail { get; init; }
}

/// <summary>Runtime dependencies shared by all handlers for one dispatch.</summary>
public sealed class NotificationSendContext
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(15) };

    public NotifyOptions Options { get; init; } = new();
    public AppPaths Paths { get; init; } = null!;
    public HttpClient? Http { get; init; }
    public Func<DateTime> Clock { get; init; } = () => DateTime.Now;

    public HttpClient Client => Http ?? SharedHttp;
}

public interface INotificationHandler
{
    string Channel { get; }
    Task<NotificationDeliveryResult> SendAsync(NotificationPayload payload, NotificationSubscription subscription,
        NotificationSendContext context, CancellationToken cancellationToken = default);
}

/// <summary>Legacy schedule / alert fields to implicit subscriptions, and subscription id lookup.</summary>
public static class NotificationSubscriptions
{
    public static List<NotificationSubscription> FromLegacy(IEnumerable<string>? emails,
        IEnumerable<string>? wecomWebhooks)
    {
        var list = new List<NotificationSubscription>();
        var mail = (emails ?? Array.Empty<string>())
            .Select(email => (email ?? "").Trim())
            .Where(email => email.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (mail.Count > 0)
        {
            list.Add(new NotificationSubscription
            {
                Id = "legacy:email",
                Name = "邮件",
                Channel = NotificationChannels.Email,
                Emails = mail
            });
        }

        var index = 0;
        foreach (var url in (wecomWebhooks ?? Array.Empty<string>())
                     .Select(url => (url ?? "").Trim())
                     .Where(url => url.Length > 0)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            list.Add(new NotificationSubscription
            {
                Id = $"legacy:wecom:{index++}",
                Name = "企业微信",
                Channel = NotificationChannels.WeCom,
                WebhookUrl = url
            });
        }
        return list;
    }

    /// <summary>
    /// Subscriptions referenced by id from the tenant's configured list, followed by any legacy
    /// implicit subscriptions. Unknown ids are ignored; disabled subscriptions are kept in the list
    /// and skipped by the dispatcher so the caller can report them.
    /// </summary>
    public static List<NotificationSubscription> Resolve(IEnumerable<NotificationSubscription>? configured,
        IEnumerable<string>? ids, IEnumerable<NotificationSubscription>? legacy = null)
    {
        var result = new List<NotificationSubscription>();
        var byId = (configured ?? Enumerable.Empty<NotificationSubscription>())
            .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Id))
            .GroupBy(item => item.Id.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var id in (ids ?? Enumerable.Empty<string>())
                     .Select(value => (value ?? "").Trim())
                     .Where(value => value.Length > 0)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (byId.TryGetValue(id, out var subscription)) result.Add(subscription);
        }
        if (legacy is not null) result.AddRange(legacy.Where(item => item is not null));
        return result;
    }
}

/// <summary>Routes a payload to every matching subscription through its channel handler.</summary>
public sealed class NotificationDispatcher
{
    private readonly Dictionary<string, INotificationHandler> _handlers = new(StringComparer.OrdinalIgnoreCase);

    public NotificationDispatcher(IEnumerable<INotificationHandler> handlers)
    {
        foreach (var handler in handlers)
        {
            if (handler is null) continue;
            _handlers[handler.Channel] = handler;
        }
    }

    public IReadOnlyList<string> Channels => _handlers.Keys.OrderBy(key => key, StringComparer.Ordinal).ToList();

    /// <summary>
    /// Sends one payload through each matching subscription. Handler failures are captured per
    /// subscription and never prevent the other subscriptions from being tried.
    /// </summary>
    public async Task<IReadOnlyList<NotificationDeliveryResult>> DispatchAsync(NotificationPayload payload,
        IEnumerable<NotificationSubscription> subscriptions, NotificationSendContext context,
        CancellationToken cancellationToken = default)
    {
        var results = new List<NotificationDeliveryResult>();
        foreach (var subscription in subscriptions.Where(item => item is not null))
        {
            var channel = NotificationChannels.Normalize(subscription.Channel);
            var name = string.IsNullOrWhiteSpace(subscription.Name) ? channel : subscription.Name;
            if (!subscription.Enabled)
            {
                results.Add(new NotificationDeliveryResult
                {
                    Channel = channel, SubscriptionId = subscription.Id, SubscriptionName = name,
                    Ok = false, Skipped = true, Detail = "disabled"
                });
                continue;
            }

            if (subscription.Events is { Count: > 0 } &&
                !subscription.Events.Any(item => string.Equals(item, payload.Event, StringComparison.OrdinalIgnoreCase)))
            {
                results.Add(new NotificationDeliveryResult
                {
                    Channel = channel, SubscriptionId = subscription.Id, SubscriptionName = name,
                    Ok = false, Skipped = true, Detail = "event-filter"
                });
                continue;
            }

            if (channel.Length == 0 || !_handlers.TryGetValue(channel, out var handler))
            {
                results.Add(new NotificationDeliveryResult
                {
                    Channel = channel, SubscriptionId = subscription.Id, SubscriptionName = name,
                    Ok = false, Error = $"不支持的通知渠道：{subscription.Channel}"
                });
                continue;
            }

            try
            {
                var result = await handler.SendAsync(payload, subscription, context, cancellationToken);
                results.Add(new NotificationDeliveryResult
                {
                    Channel = channel,
                    SubscriptionId = subscription.Id,
                    SubscriptionName = name,
                    Ok = result.Ok,
                    Skipped = result.Skipped,
                    StatusCode = result.StatusCode,
                    Error = result.Error,
                    Detail = result.Detail
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                results.Add(new NotificationDeliveryResult
                {
                    Channel = channel, SubscriptionId = subscription.Id, SubscriptionName = name,
                    Ok = false, Error = ex.Message
                });
            }
        }
        return results;
    }
}

internal static class NotificationJson
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
}
