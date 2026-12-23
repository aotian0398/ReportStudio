using ReportStudio.Data;
using ReportStudio.Security;

namespace ReportStudio;

/// <summary>Owner-scoped diagnostics for active/recent DuckDB queries and explicit cancellation.</summary>
public static class DiagnosticsApi
{
    public static void MapDiagnosticsApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/diagnostics/queries", (HttpContext http, TenantContext context,
            RowSecurityContext security) =>
        {
            if (!TenantAccess.CanManage(http, security.Role))
                return Results.Json(new { error = "仅租户所有者或平台管理员可查看查询诊断" }, statusCode: 403);
            var tenantId = context.Tenant?.Id;
            if (string.IsNullOrWhiteSpace(tenantId))
                return Results.BadRequest(new { error = "当前请求未绑定租户" });
            return Results.Ok(new
            {
                active = DuckDbRuntime.ActiveQueries(tenantId),
                recent = DuckDbRuntime.RecentQueries(tenantId).Take(100).ToList(),
                slowThresholdMs = DuckDbRuntime.SlowQueryThresholdMs,
                memoryLimitMb = DuckDbRuntime.MemoryLimitMb,
                queryTimeoutSeconds = DuckDbRuntime.QueryTimeoutSeconds
            });
        });

        api.MapPost("/diagnostics/queries/{id:long}/cancel", (long id, HttpContext http,
            TenantContext context, RowSecurityContext security) =>
        {
            if (!TenantAccess.CanManage(http, security.Role))
                return Results.Json(new { error = "仅租户所有者或平台管理员可取消查询" }, statusCode: 403);
            var tenantId = context.Tenant?.Id;
            if (string.IsNullOrWhiteSpace(tenantId))
                return Results.BadRequest(new { error = "当前请求未绑定租户" });
            return DuckDbRuntime.CancelQuery(id, tenantId)
                ? Results.Ok(new { cancelled = true, id })
                : Results.NotFound(new { error = "查询不存在、已完成或已取消" });
        });
    }
}
