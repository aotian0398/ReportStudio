using System.Text.RegularExpressions;
using ReportStudio.Notifications;
using ReportStudio.Storage.Persistence;
using ReportStudio.Tenancy;

namespace ReportStudio;

/// <summary>
/// Tenant notification subscriptions: channel catalog and CRUD. Members may list subscription
/// names / channels so they can attach them to schedules and alerts; secrets and URLs are only
/// visible to the tenant owner, who is the only one allowed to create, edit or delete them.
/// </summary>
public static class NotificationApiHub
{
    public const string FeatureKey = "notify.webhooks";
}

public static class NotificationApi
{
    private static readonly Regex IdPattern = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);
    private static readonly Regex HeaderNamePattern = new(@"^[A-Za-z0-9!#$%&'*+\-.^_`|~]+$", RegexOptions.Compiled);
    private static readonly HashSet<string> ForbiddenHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Host", "Content-Length", "Content-Type", "Transfer-Encoding", "Connection"
    };

    public static void MapNotificationApi(this WebApplication app)
    {
        var api = app.MapGroup("/api/notifications");
        api.WithDefinitionConflicts();

        api.MapGet("/channels", (ReportStudio.Features.FeatureFlagService features) =>
        {
            var webhooksEnabled = features.IsEnabled(NotificationApiHub.FeatureKey);
            return Results.Ok(new[]
            {
                new
                {
                    id = NotificationChannels.Email, name = "邮件", description = "SMTP 邮件，可携带报告附件",
                    supportsFiles = true, supportsSigning = false, enabled = true
                },
                new
                {
                    id = NotificationChannels.WeCom, name = "企业微信", description = "企业微信群机器人 Markdown 消息",
                    supportsFiles = false, supportsSigning = false, enabled = true
                },
                new
                {
                    id = NotificationChannels.DingTalk, name = "钉钉", description = "钉钉群机器人 Markdown 消息，支持加签",
                    supportsFiles = false, supportsSigning = true, enabled = webhooksEnabled
                },
                new
                {
                    id = NotificationChannels.Feishu, name = "飞书", description = "飞书 / Lark 群机器人卡片消息，支持签名校验",
                    supportsFiles = false, supportsSigning = true, enabled = webhooksEnabled
                },
                new
                {
                    id = NotificationChannels.Webhook, name = "通用 Webhook",
                    description = "POST JSON（event / subject / text / markdown / fields），支持自定义请求头、令牌与 HMAC 签名",
                    supportsFiles = false, supportsSigning = true, enabled = webhooksEnabled
                }
            });
        });

        api.MapGet("/subscriptions", (TenantContext context, TenantRegistry tenants, TenantAuthorization auth) =>
        {
            var list = tenants.NotificationSubscriptionsFor(context.Tenant!.Id);
            return Results.Ok(list.Select(item => View(item, auth.CanManageTenant)));
        });

        api.MapPost("/subscriptions", (NotificationSubscription input, TenantContext context,
            TenantRegistry tenants, TenantAuthorization auth, ReportStudio.Features.FeatureFlagService features) =>
        {
            if (!auth.CanManageTenant) return auth.Forbidden("只有租户所有者可以管理通知订阅。");
            var error = Validate(input, out var normalized);
            if (error is not null) return Results.BadRequest(new { error });
            if (normalized!.Channel is NotificationChannels.DingTalk or NotificationChannels.Feishu or NotificationChannels.Webhook &&
                !features.IsEnabled(NotificationApiHub.FeatureKey))
                return auth.Forbidden("通知 Webhook 渠道未开启。");

            var saved = tenants.SaveNotificationSubscription(context.Tenant!.Id, normalized!);
            if (saved is null) return Results.NotFound(new { error = "租户不存在" });
            context.Store.RecordAudit("notification.subscription.save", saved.Id, saved.Name, context.Tenant.Id,
                changes: new[]
                {
                    new AuditChange("channel", null, saved.Channel),
                    new AuditChange("enabled", null, saved.Enabled ? "true" : "false")
                });
            return Results.Ok(View(saved, true));
        });

        api.MapDelete("/subscriptions/{id}", (string id, TenantContext context, TenantRegistry tenants,
            TenantAuthorization auth) =>
        {
            if (!auth.CanManageTenant) return auth.Forbidden("只有租户所有者可以管理通知订阅。");
            var removed = tenants.DeleteNotificationSubscription(context.Tenant!.Id, id);
            if (!removed) return Results.NotFound(new { error = "通知订阅不存在" });
            context.Store.RecordAudit("notification.subscription.delete", id, id, context.Tenant.Id);
            return Results.NoContent();
        });
    }

    /// <summary>Normalizes subscription ids referenced by a schedule or alert and checks they exist.</summary>
    public static List<string> NormalizeSubscriptionIds(IEnumerable<string>? ids,
        IReadOnlyList<NotificationSubscription>? subscriptions, out string? error)
    {
        error = null;
        var normalized = (ids ?? Array.Empty<string>())
            .Select(id => (id ?? "").Trim())
            .Where(id => id.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(20)
            .ToList();
        var known = (subscriptions ?? Array.Empty<NotificationSubscription>())
            .Select(item => item.Id)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var id in normalized)
        {
            if (known.Contains(id)) continue;
            error = $"通知订阅不存在：{id}";
            break;
        }
        return normalized;
    }

    /// <summary>Validates and normalizes one subscription; sets <paramref name="normalized"/> on success.</summary>
    public static string? Validate(NotificationSubscription? input, out NotificationSubscription? normalized)
    {
        normalized = null;
        if (input is null) return "需要提供通知订阅定义";
        var channel = NotificationChannels.Normalize(input.Channel);
        if (channel.Length == 0) return "不支持的通知渠道";

        var id = (input.Id ?? "").Trim();
        if (id.Length > 0 && !IdPattern.IsMatch(id))
            return "通知订阅 ID 只能包含字母、数字、下划线和短横线（1-64 位）";
        var name = (input.Name ?? "").Trim();
        if (name.Length == 0) return "请填写通知订阅名称";
        if (name.Length > 80) return "通知订阅名称最多 80 个字符";

        var events = (input.Events ?? new List<string>())
            .Select(item => (item ?? "").Trim().ToLowerInvariant())
            .Where(item => item is "report" or "alert")
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var emails = new List<string>();
        string? url = null;
        string? secret = null;
        string? token = null;
        var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        if (channel == NotificationChannels.Email)
        {
            emails = (input.Emails ?? new List<string>())
                .Select(email => (email ?? "").Trim())
                .Where(email => email.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(20)
                .ToList();
            if (emails.Count == 0) return "请填写收件人邮箱";
            if (emails.Any(email => email.Length > 200 || !email.Contains('@'))) return "收件人邮箱格式不正确";
        }
        else
        {
            url = (input.WebhookUrl ?? "").Trim();
            if (NotificationChannelRules.ValidateUrl(channel, url) is { } urlError) return urlError;
            secret = string.IsNullOrWhiteSpace(input.Secret) ? null : input.Secret.Trim();
            if (secret is { Length: > 200 }) return "签名密钥最多 200 个字符";

            if (channel == NotificationChannels.Webhook)
            {
                token = string.IsNullOrWhiteSpace(input.Token) ? null : input.Token.Trim();
                if (token is { Length: > 500 }) return "访问令牌最多 500 个字符";
                foreach (var pair in input.Headers ?? new Dictionary<string, string>())
                {
                    var key = (pair.Key ?? "").Trim();
                    if (key.Length == 0) continue;
                    if (key.Length > 80 || !HeaderNamePattern.IsMatch(key)) return $"请求头名称不合法：{key}";
                    if (ForbiddenHeaders.Contains(key)) return $"不允许自定义请求头：{key}";
                    var value = pair.Value ?? "";
                    if (value.Length > 500 || value.Contains('\r') || value.Contains('\n'))
                        return $"请求头内容不合法：{key}";
                    if (headers.Count < 20) headers[key] = value;
                }
            }
        }

        normalized = new NotificationSubscription
        {
            Id = id,
            Name = name,
            Channel = channel,
            Enabled = input.Enabled,
            Emails = emails,
            WebhookUrl = url,
            Secret = secret,
            Token = token,
            Headers = headers,
            Events = events,
            UpdatedAt = DateTime.Now
        };
        return null;
    }

    private static object View(NotificationSubscription item, bool revealSecrets) => new
    {
        item.Id,
        item.Name,
        item.Channel,
        item.Enabled,
        item.Emails,
        webhookUrl = revealSecrets ? item.WebhookUrl : null,
        hasWebhookUrl = !string.IsNullOrWhiteSpace(item.WebhookUrl),
        secret = revealSecrets ? item.Secret : null,
        hasSecret = !string.IsNullOrWhiteSpace(item.Secret),
        token = revealSecrets ? item.Token : null,
        hasToken = !string.IsNullOrWhiteSpace(item.Token),
        headers = revealSecrets ? item.Headers : new Dictionary<string, string>(),
        item.Events,
        item.UpdatedAt
    };
}
