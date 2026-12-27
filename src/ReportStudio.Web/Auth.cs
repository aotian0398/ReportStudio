using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Primitives;
using ReportStudio.Tenancy;

namespace ReportStudio;

/// <summary>
/// Resolves tenant for /api calls (except health, signed file downloads, admin, auth):
/// 1) If platform user cookie is authenticated and has tenant_id claim, bind it.
/// 2) Else require API key (Bearer/X-Api-Key).
/// </summary>
public sealed class TenantAuthMiddleware
{
    public const string TenantItemKey = "tenant_id";
    public const string ShareTokenItemKey = "share_token";

    private readonly RequestDelegate _next;
    private readonly ILogger<TenantAuthMiddleware> _logger;

    public TenantAuthMiddleware(RequestDelegate next, ILogger<TenantAuthMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task Invoke(HttpContext context)
    {
        var path = context.Request.Path;
        if (path.StartsWithSegments("/api/share"))
        {
            await HandleShareAsync(context, path);
            return;
        }

        if (!path.StartsWithSegments("/api") ||
            path.StartsWithSegments("/api/health") ||
            path.StartsWithSegments("/api/openapi.json") ||
            path.StartsWithSegments("/api/files") ||
            path.StartsWithSegments("/api/admin") ||
            path.StartsWithSegments("/api/auth"))
        {
            await _next(context);
            return;
        }

        var registry = context.RequestServices.GetRequiredService<TenantRegistry>();

        // 1) Platform user via cookie
        if (context.User?.Identity?.IsAuthenticated == true)
        {
            var tenantId = context.User.FindFirst("tenant_id")?.Value;
            if (!string.IsNullOrWhiteSpace(tenantId))
            {
                var t = registry.Tenants.FirstOrDefault(x => x.Id == tenantId && !x.Disabled);
                if (t != null)
                {
                    var userId = context.User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
                    if (string.IsNullOrWhiteSpace(userId) || registry.RoleOf(t.Id, userId) is null)
                    {
                        _logger.LogWarning("Rejected tenant access for user {User} on {TenantId}", userId, tenantId);
                        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                        await context.Response.WriteAsJsonAsync(new { error = "当前账号不属于该租户，请切换租户或联系管理员" });
                        return;
                    }

                    context.RequestServices.GetRequiredService<TenantContext>().Bind(t);
                    context.Items[TenantItemKey] = t.Id;

                    // Row-level security needs to know who is reading.
                    var security = context.RequestServices.GetRequiredService<ReportStudio.Security.RowSecurityContext>();
                    security.UserId = userId;
                    security.Role = registry.RoleOf(t.Id, userId);
                    using (_logger.BeginScope(new { TenantId = t.Id, User = context.User.Identity?.Name }))
                    using (ReportStudio.Data.DuckDbRuntime.BeginTenant(t.Id))
                    using (ReportStudio.Security.ChangeContext.Begin(
                               context.User.Identity?.Name ?? userId, security.Role))
                        await _next(context);
                    return;
                }
            }
        }

        // 2) API key
        var key = ReadKey(context.Request);
        var tenant = string.IsNullOrWhiteSpace(key) ? null : registry.Authenticate(key);
        if (tenant is null)
        {
            _logger.LogWarning("Rejected unauthenticated request {Method} {Path}", context.Request.Method, path);
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            await context.Response.WriteAsJsonAsync(new { error = "缺少或无效的 API Key（或请先登录）" });
            return;
        }

        context.RequestServices.GetRequiredService<TenantContext>().Bind(tenant);
        context.Items[TenantItemKey] = tenant.Id;

        // An API key is a system identity: role-scoped row security rules do not apply to it.
        var rowSecurity = context.RequestServices.GetRequiredService<ReportStudio.Security.RowSecurityContext>();
        rowSecurity.UserId = null;
        rowSecurity.Role = null;

        using (_logger.BeginScope(new { TenantId = tenant.Id }))
        using (ReportStudio.Data.DuckDbRuntime.BeginTenant(tenant.Id))
        using (ReportStudio.Security.ChangeContext.Begin(null, null))
            await _next(context);
    }

    /// <summary>
    /// Anonymous share / embed access: resolves <c>/api/share/{token}</c> to the owning tenant and
    /// runs the request read-only with the creator's row-security scope. Disabled by the
    /// <c>embed.share</c> feature flag; unknown, revoked or expired tokens get a 404.
    /// </summary>
    private async Task HandleShareAsync(HttpContext context, PathString path)
    {
        var segments = (path.Value ?? "").Split('/', StringSplitOptions.RemoveEmptyEntries);
        var raw = segments.Length >= 3 && string.Equals(segments[1], "share", StringComparison.OrdinalIgnoreCase)
            ? Uri.UnescapeDataString(segments[2])
            : null;
        var features = context.RequestServices.GetRequiredService<ReportStudio.Features.FeatureFlagService>();
        var registry = context.RequestServices.GetRequiredService<TenantRegistry>();
        var match = features.IsEnabled(ShareApi.FeatureKey) && raw is not null
            ? registry.ResolveShareToken(raw)
            : null;
        if (match is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            await context.Response.WriteAsJsonAsync(new { error = "分享链接无效或已过期" });
            return;
        }

        var (tenant, token) = match.Value;
        context.RequestServices.GetRequiredService<TenantContext>().Bind(tenant);
        context.Items[TenantItemKey] = tenant.Id;
        context.Items[ShareTokenItemKey] = token;
        var security = context.RequestServices.GetRequiredService<ReportStudio.Security.RowSecurityContext>();
        security.UserId = null;
        security.Role = token.RowSecurityRole;
        using (_logger.BeginScope(new { TenantId = tenant.Id, ShareToken = token.Id }))
        using (ReportStudio.Data.DuckDbRuntime.BeginTenant(tenant.Id))
        using (ReportStudio.Security.ChangeContext.Begin(null, null))
            await _next(context);
    }

    private static string? ReadKey(HttpRequest request)
    {
        StringValues authorization = request.Headers.Authorization;
        var header = authorization.ToString();
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return header[7..].Trim();

        var alt = request.Headers["X-Api-Key"].ToString();
        return string.IsNullOrWhiteSpace(alt) ? null : alt.Trim();
    }
}

public sealed class CreateTenantRequest
{
    public string? Name { get; set; }
    public bool Seed { get; set; }
    /// <summary>Existing platform account to add as the tenant owner (optional).</summary>
    public string? OwnerEmail { get; set; }
}

public sealed class ResetPasswordRequest
{
    public string? Password { get; set; }
}

/// <summary>Tenant administration, guarded by a separate admin token (config: Auth:AdminToken).</summary>
public static class AdminApi
{
    public static void MapAdminApi(this WebApplication app)
    {
        var group = app.MapGroup("/api/admin");

        group.AddEndpointFilter(async (invocation, next) =>
        {
            var context = invocation.HttpContext;
            var configured = context.RequestServices.GetRequiredService<IConfiguration>()["Auth:AdminToken"];

            // Allow platform admin via cookie
            if (context.User?.Identity?.IsAuthenticated == true &&
                string.Equals(context.User.FindFirst(System.Security.Claims.ClaimTypes.Role)?.Value, "PlatformAdmin", StringComparison.OrdinalIgnoreCase))
            {
                return await next(invocation);
            }

            if (string.IsNullOrWhiteSpace(configured))
                return Results.NotFound(new { error = "管理接口未启用（请配置 Auth:AdminToken 或使用平台管理员账号登录）" });

            var actual = context.Request.Headers["X-Admin-Token"].ToString();
            return ConstantEquals(actual, configured)
                ? await next(invocation)
                : Results.Json(new { error = "管理员令牌无效" }, statusCode: StatusCodes.Status401Unauthorized);
        });

        group.MapGet("/tenants", (TenantRegistry registry) =>
            Results.Ok(registry.Tenants.Select(Summary)));

        // ---- feature flags (lifecycle metadata comes from the code catalog) ----
        group.MapGet("/features", (ReportStudio.Features.FeatureFlagService features) =>
            Results.Ok(features.List()));

        group.MapPut("/features/{key}", (string key, FeatureToggleRequest? request,
            ReportStudio.Features.FeatureFlagService features, HttpContext http) =>
        {
            if (request is null) return Results.BadRequest(new { error = "需要提供开关状态。" });
            var actor = http.User?.Identity?.Name ?? http.User?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
            var updated = features.SetEnabled(key, request.Enabled, actor);
            return updated is null
                ? Results.NotFound(new { error = "功能开关不存在" })
                : Results.Ok(updated);
        });

        group.MapPost("/tenants", (CreateTenantRequest request, TenantRegistry registry, PlatformUserStore users) =>
        {
            PlatformUser? owner = null;
            if (!string.IsNullOrWhiteSpace(request.OwnerEmail))
            {
                owner = users.FindByEmail(request.OwnerEmail.Trim().ToLowerInvariant());
                if (owner is null)
                    return Results.BadRequest(new { error = "所有者邮箱还没有注册账号" });
            }

            var (tenant, key) = registry.Create(request.Name ?? "新租户", request.Seed);
            if (owner is not null)
            {
                registry.AddMember(tenant.Id, owner.Id, TenantRoles.Owner);
                if (string.IsNullOrWhiteSpace(owner.DefaultTenantId))
                {
                    users.SetDefaultTenant(owner.Id, tenant.Id);
                    owner.DefaultTenantId = tenant.Id;
                }
            }

            return Results.Ok(new
            {
                tenant = Summary(tenant),
                apiKey = key,
                ownerEmail = owner?.Email,
                note = "API Key 只返回这一次，请立即保存"
            });
        });

        group.MapPost("/tenants/{id}/rotate-key", (string id, TenantRegistry registry) =>
        {
            var key = registry.RotateKey(id);
            return key is null
                ? Results.NotFound(new { error = "租户不存在" })
                : Results.Ok(new { apiKey = key, note = "旧 Key 立即失效" });
        });

        group.MapPost("/tenants/{id}/disable", (string id, TenantRegistry registry) =>
            registry.SetDisabled(id, true) ? Results.Ok(new { disabled = true }) : Results.NotFound());

        group.MapPost("/tenants/{id}/enable", (string id, TenantRegistry registry) =>
            registry.SetDisabled(id, false) ? Results.Ok(new { disabled = false }) : Results.NotFound());

        // ---- platform users (admin) ----
        group.MapGet("/users", (PlatformUserStore users) =>
            Results.Ok(users.Users.Select(u => new
            {
                u.Id,
                u.Email,
                u.Role,
                u.IsDisabled,
                u.CreatedAt,
                u.DefaultTenantId
            })));

        group.MapPost("/users/{id}/disable", (string id, PlatformUserStore users) =>
            users.SetDisabled(id, true) ? Results.Ok(new { disabled = true }) : Results.NotFound(new { error = "用户不存在" }));

        group.MapPost("/users/{id}/enable", (string id, PlatformUserStore users) =>
            users.SetDisabled(id, false) ? Results.Ok(new { disabled = false }) : Results.NotFound(new { error = "用户不存在" }));

        group.MapPost("/users/{id}/reset-password", (string id, PlatformUserStore users, ResetPasswordRequest? req) =>
        {
            try
            {
                var newPwd = string.IsNullOrWhiteSpace(req?.Password) ? null : req!.Password;
                if (string.IsNullOrWhiteSpace(newPwd))
                {
                    // generate temp
                    newPwd = System.Security.Cryptography.RandomNumberGenerator.GetHexString(12).ToLowerInvariant();
                }
                users.SetPassword(id, newPwd);
                return Results.Ok(new { password = newPwd, note = "请将新密码告知用户并建议其尽快修改" });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });
    }

    private static object Summary(Tenant tenant) => new
    {
        tenant.Id,
        tenant.Name,
        keyPrefix = tenant.KeyPrefix,
        tenant.CreatedAt,
        tenant.Disabled,
        members = tenant.Members.Count
    };

    private static bool ConstantEquals(string? actual, string expected)
    {
        if (string.IsNullOrEmpty(actual)) return false;
        var a = Encoding.UTF8.GetBytes(actual);
        var b = Encoding.UTF8.GetBytes(expected);
        return a.Length == b.Length && CryptographicOperations.FixedTimeEquals(a, b);
    }
}
