using System.Security.Claims;
using ReportStudio.Features;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Parameters;
using ReportStudio.Security;
using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;
using ReportStudio.Tables;
using ReportStudio.Tenancy;

namespace ReportStudio;

public sealed class ShareTokenRequest
{
    public string? Name { get; set; }
    public string? Kind { get; set; }
    public string? ResourceId { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public bool AllowEmbed { get; set; } = true;
    public bool AllowData { get; set; } = true;
}

public sealed class ShareDataRequest
{
    public string? CanvasId { get; set; }
    public List<string>? CardIds { get; set; }
    public string? CrossCardId { get; set; }
    public string? CrossField { get; set; }
    public string? CrossValue { get; set; }
    public List<string>? CrossValues { get; set; }
}

/// <summary>
/// Share / embed tokens. Authenticated members create read-only tokens for dashboards they can
/// access; anonymous callers use <c>/api/share/{token}</c>, which the tenant middleware resolves to
/// the owning tenant and the creator's row-security scope. Gated by the <c>embed.share</c> feature flag.
/// </summary>
public static class ShareApi
{
    public const string FeatureKey = "embed.share";

    public static void MapShareApi(this WebApplication app)
    {
        var tokens = app.MapGroup("/api/share-tokens");
        tokens.WithDefinitionConflicts();

        tokens.MapGet("", (TenantContext context, TenantRegistry tenants, TenantAuthorization auth) =>
        {
            var now = DateTime.Now;
            return Results.Ok(tenants.ShareTokensFor(context.Tenant!.Id)
                .Where(token => auth.CanAccessProject(token.Project))
                .OrderByDescending(token => token.CreatedAt)
                .Select(token => View(token, now)));
        });

        tokens.MapPost("", (ShareTokenRequest request, TenantContext context, TenantRegistry tenants,
            FeatureFlagService features, RowSecurityContext security, TenantAuthorization auth, HttpContext http) =>
        {
            if (!features.IsEnabled(FeatureKey)) return auth.Forbidden("嵌入与分享功能未开启。");
            var name = (request.Name ?? "").Trim();
            if (name.Length == 0) return Results.BadRequest(new { error = "请填写分享名称" });
            if (name.Length > 80) return Results.BadRequest(new { error = "分享名称最多 80 个字符" });

            var kind = (request.Kind ?? ShareTokenKinds.Dashboard).Trim().ToLowerInvariant();
            if (kind != ShareTokenKinds.Dashboard) return Results.BadRequest(new { error = "分享类型只支持 dashboard" });
            var resourceId = (request.ResourceId ?? "").Trim();
            if (resourceId.Length == 0) return Results.BadRequest(new { error = "请选择要分享的报告" });

            var dashboard = context.Store.FindDefinition(DefinitionKind.Dashboard, resourceId) as DashboardDefinition;
            if (dashboard is null) return Results.NotFound(new { error = "报告不存在" });
            if (auth.GuardDefinition(dashboard, "无权访问该项目或文件夹的内容。") is { } denied) return denied;

            DateTime? expiresAt = null;
            if (request.ExpiresAt is { } requested)
            {
                var local = requested.Kind == DateTimeKind.Utc ? requested.ToLocalTime() : requested;
                if (local <= DateTime.Now) return Results.BadRequest(new { error = "过期时间必须晚于当前时间" });
                expiresAt = local;
            }

            var (raw, hash, prefix) = ShareTokenKeys.CreateRaw();
            var actor = http.User?.Identity?.Name
                        ?? http.User?.FindFirst(ClaimTypes.NameIdentifier)?.Value;
            var saved = tenants.SaveShareToken(context.Tenant!.Id, new ShareToken
            {
                Name = name,
                TokenHash = hash,
                TokenPrefix = prefix,
                Kind = kind,
                ResourceId = dashboard.Id,
                Project = ProjectDefaults.Normalize(dashboard.Project),
                RowSecurityRole = security.IsRestricted ? security.Role : null,
                AllowEmbed = request.AllowEmbed,
                AllowData = request.AllowData,
                CreatedBy = actor,
                CreatedAt = DateTime.Now,
                ExpiresAt = expiresAt
            });
            if (saved is null) return Results.NotFound(new { error = "租户不存在" });

            context.Store.RecordAudit("share.token.create", saved.Id, saved.Name, saved.Project, DefinitionKind.Dashboard,
                new[] { new AuditChange("resourceId", null, saved.ResourceId) });
            return Results.Ok(new
            {
                token = raw,
                shareToken = View(saved, DateTime.Now),
                url = "/api/share/" + raw
            });
        });

        tokens.MapDelete("/{id}", (string id, TenantContext context, TenantRegistry tenants,
            TenantAuthorization auth) =>
        {
            var token = tenants.ShareTokensFor(context.Tenant!.Id).FirstOrDefault(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            if (token is null) return Results.NotFound(new { error = "分享令牌不存在" });
            var dashboard = context.Store.FindDefinition(DefinitionKind.Dashboard, token.ResourceId);
            if (dashboard is not null)
            {
                if (auth.GuardDefinition(dashboard, "无权访问该项目或文件夹的内容。") is { } denied) return denied;
            }
            else if (!auth.CanAccessProject(token.Project))
            {
                return auth.Forbidden("无权访问该项目或文件夹的内容。");
            }

            if (!tenants.RevokeShareToken(context.Tenant!.Id, token.Id))
                return Results.NotFound(new { error = "分享令牌不存在" });
            context.Store.RecordAudit("share.token.revoke", token.Id, token.Name, token.Project, DefinitionKind.Dashboard);
            return Results.NoContent();
        });

        var share = app.MapGroup("/api/share/{token}");

        share.MapGet("", (string token, TenantContext context, HttpContext http) =>
        {
            if (http.Items[TenantAuthMiddleware.ShareTokenItemKey] is not ShareToken shareToken)
                return InvalidShare();
            if (!shareToken.AllowEmbed)
                return Results.Json(new { error = "该分享未开启嵌入。" }, statusCode: StatusCodes.Status403Forbidden);
            var dashboard = context.Store.FindDefinition(DefinitionKind.Dashboard, shareToken.ResourceId) as DashboardDefinition;
            if (dashboard is null) return Results.NotFound(new { error = "报告不存在" });
            return Results.Ok(new
            {
                name = shareToken.Name,
                kind = shareToken.Kind,
                tenantName = context.Tenant?.Name,
                expiresAt = shareToken.ExpiresAt,
                allowEmbed = shareToken.AllowEmbed,
                allowData = shareToken.AllowData,
                resourceId = shareToken.ResourceId,
                dashboard
            });
        });

        share.MapPost("/data", (ShareDataRequest request, TenantContext context, MetricEngine metrics,
            TableEngine tables, ParameterOptionsResolver parameterOptions, HttpContext http) =>
        {
            if (http.Items[TenantAuthMiddleware.ShareTokenItemKey] is not ShareToken shareToken)
                return InvalidShare();
            if (!shareToken.AllowData)
                return Results.Json(new { error = "该分享未开启数据访问。" }, statusCode: StatusCodes.Status403Forbidden);
            var dashboard = context.Store.FindDefinition(DefinitionKind.Dashboard, shareToken.ResourceId) as DashboardDefinition;
            if (dashboard is null) return Results.NotFound(new { error = "报告不存在" });
            return DashboardApi.Evaluate(dashboard, request.CanvasId, context.Store, metrics, tables, parameterOptions,
                request.CardIds, refresh: false, cacheScope: "share:" + shareToken.Id,
                crossFilter: DashboardApi.ParseCrossFilter(request.CrossCardId, request.CrossField, request.CrossValue,
                    request.CrossValues));
        });
    }

    private static IResult InvalidShare() =>
        Results.Json(new { error = "分享链接无效或已过期" }, statusCode: StatusCodes.Status404NotFound);

    private static object View(ShareToken token, DateTime now) => new
    {
        token.Id,
        token.Name,
        token.Kind,
        token.ResourceId,
        token.Project,
        token.TokenPrefix,
        token.RowSecurityRole,
        token.AllowEmbed,
        token.AllowData,
        token.CreatedBy,
        token.CreatedAt,
        token.ExpiresAt,
        token.RevokedAt,
        active = token.IsActive(now)
    };
}
