using System.Text.Json.Nodes;
using ReportStudio.Models;
using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;

namespace ReportStudio;

public sealed class RollbackRequest
{
    public int Version { get; set; }
}

/// <summary>
/// Governance endpoints: the tenant audit log, the version history of a definition and
/// rolling a definition back to an earlier saved version (which itself becomes a new version).
/// </summary>
public static class GovernanceApi
{
    public static void MapGovernanceApi(this WebApplication app)
    {
        var api = app.MapGroup("/api").WithDefinitionConflicts();

        // ---------------------------------------------------------------- audit log

        api.MapGet("/audit", (int? limit, string? kind, string? entityId, ReportStore store,
            TenantAuthorization auth) =>
        {
            if (!auth.CanManageTenant)
                return auth.Forbidden("只有租户所有者可以查看审计日志。");
            if (!TryParseKind(kind, out var parsedKind, allowEmpty: true))
                return Results.BadRequest(new { error = "未知的内容类型" });

            var take = Math.Clamp(limit ?? 100, 1, 500);
            IEnumerable<AuditEntry> entries = store.AuditLog(5000);
            if (parsedKind is not null)
                entries = entries.Where(entry => entry.Kind == parsedKind);
            if (!string.IsNullOrWhiteSpace(entityId))
                entries = entries.Where(entry =>
                    string.Equals(entry.EntityId, entityId.Trim(), StringComparison.OrdinalIgnoreCase));

            return Results.Ok(entries.Take(take).Select(entry => new
            {
                entry.Id,
                entry.At,
                entry.Actor,
                entry.ActorRole,
                entry.Action,
                kind = entry.Kind?.ToString(),
                entry.EntityId,
                entry.EntityName,
                entry.Project,
                entry.Changes
            }));
        });

        // ---------------------------------------------------------------- history

        api.MapGet("/definitions/{kind}/{id}/history", (string kind, string id, ReportStore store,
            IConfiguration config, TenantAuthorization auth) =>
        {
            if (!TryParseKind(kind, out var parsedKind, allowEmpty: false) || parsedKind is null)
                return Results.BadRequest(new { error = "未知的内容类型" });
            if (parsedKind.Value != DefinitionKind.Project && !CanAccessHistory(parsedKind.Value, id, store, auth))
                return auth.Forbidden("无权查看该项目或文件夹的历史版本。");
            var canSeeBody = auth.CanManageDatasources;
            var canRollback = CanRollback(parsedKind.Value, auth);
            var entries = store.History(parsedKind.Value, id);
            return Results.Ok(new
            {
                kind = parsedKind.Value.ToString(),
                id,
                canRollback,
                versions = entries.Select(entry => new
                {
                    entry.Version,
                    entry.SavedAt,
                    entry.Actor,
                    entry.Action,
                    body = canSeeBody ? (object)entry.Body : null
                })
            });
        });

        api.MapGet("/definitions/{kind}/{id}/history/{version:int}", (string kind, string id, int version,
            ReportStore store, TenantAuthorization auth) =>
        {
            if (!TryParseKind(kind, out var parsedKind, allowEmpty: false) || parsedKind is null)
                return Results.BadRequest(new { error = "未知的内容类型" });
            if (parsedKind.Value != DefinitionKind.Project && !CanAccessHistory(parsedKind.Value, id, store, auth))
                return auth.Forbidden("无权查看该项目或文件夹的历史版本。");
            var entry = store.History(parsedKind.Value, id).FirstOrDefault(item => item.Version == version);
            if (entry is null) return Results.NotFound(new { error = "历史版本不存在" });
            var canSeeBody = auth.CanManageDatasources;
            return Results.Ok(new
            {
                entry.Version,
                entry.SavedAt,
                entry.Actor,
                entry.Action,
                body = canSeeBody ? (object)entry.Body : null
            });
        });

        // ---------------------------------------------------------------- rollback

        api.MapPost("/definitions/{kind}/{id}/rollback", (string kind, string id, RollbackRequest request,
            ReportStore store, TenantAuthorization auth) =>
        {
            if (!TryParseKind(kind, out var parsedKind, allowEmpty: false) || parsedKind is null)
                return Results.BadRequest(new { error = "未知的内容类型" });
            if (request.Version <= 0)
                return Results.BadRequest(new { error = "请指定要回滚到的版本" });
            if (!CanRollback(parsedKind.Value, auth))
                return auth.Forbidden("只有租户所有者可以回滚数据源或连接配置。");

            var definition = parsedKind.Value == DefinitionKind.Project
                ? null
                : store.FindDefinition(parsedKind.Value, id);
            if (parsedKind.Value != DefinitionKind.Project && definition is null)
                return Results.NotFound(new { error = "内容不存在" });
            if (definition is not null && auth.GuardDefinition(definition) is { } denied) return denied;

            var target = store.History(parsedKind.Value, id)
                .FirstOrDefault(entry => entry.Version == request.Version);
            if (target is null) return Results.NotFound(new { error = "历史版本不存在" });
            if (auth.HasProjectRestrictions && parsedKind.Value != DefinitionKind.Project)
            {
                // Rolling back may restore an older Project / Folder; it must stay inside the caller's scopes.
                var (project, folder) = ReadScope(target.Body);
                if (auth.GuardAccess(project, folder) is { } targetDenied) return targetDenied;
            }

            try
            {
                var restored = store.Rollback(parsedKind.Value, id, request.Version);
                return restored is null
                    ? Results.NotFound(new { error = "历史版本不存在" })
                    : Results.Ok(restored);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ApiError.Safe(ex) });
            }
        });
    }

    private static bool CanRollback(DefinitionKind kind, TenantAuthorization auth) =>
        kind is DefinitionKind.DataSource or DefinitionKind.DatabaseConnection
            ? auth.CanManageTenant
            : !auth.IsRestricted || auth.CanManageTenant;

    private static bool CanAccessHistory(DefinitionKind kind, string id, ReportStore store, TenantAuthorization auth)
    {
        if (!auth.HasProjectRestrictions) return true;
        var definition = store.FindDefinition(kind, id);
        if (definition is not null) return auth.CanAccess(definition);
        // A deleted definition has no current scope: judge by the project / folder of its latest history.
        var latest = store.History(kind, id).FirstOrDefault();
        if (latest is null) return true;
        var (project, folder) = ReadScope(latest.Body);
        return auth.CanAccess(project, folder);
    }

    private static (string? Project, string? Folder) ReadScope(JsonNode? body)
    {
        if (body is not JsonObject obj) return (null, null);
        string? project = null, folder = null;
        try
        {
            if (obj["project"] is JsonValue projectValue) project = projectValue.GetValue<string>();
            if (obj["folder"] is JsonValue folderValue) folder = folderValue.GetValue<string>();
        }
        catch
        {
            // Non-string values fall back to the default project / root folder.
        }
        return (project, folder);
    }

    private static bool TryParseKind(string? kind, out DefinitionKind? parsed, bool allowEmpty)
    {
        parsed = null;
        var text = (kind ?? "").Trim().ToLowerInvariant();
        if (text.Length == 0) return allowEmpty;
        parsed = text switch
        {
            "datasource" or "datasources" or "source" or "sources" => DefinitionKind.DataSource,
            "metric" or "metrics" => DefinitionKind.Metric,
            "table" or "tables" => DefinitionKind.Table,
            "tablelayout" or "tablelayouts" or "table-layout" or "table-layouts" => DefinitionKind.TableLayout,
            "template" or "templates" => DefinitionKind.Template,
            "dashboard" or "dashboards" => DefinitionKind.Dashboard,
            "project" or "projects" => DefinitionKind.Project,
            "parameter" or "parameters" => DefinitionKind.Parameter,
            "schedule" or "schedules" => DefinitionKind.Schedule,
            "alert" or "alerts" => DefinitionKind.Alert,
            "connection" or "connections" or "databaseconnection" or "databaseconnections" => DefinitionKind.DatabaseConnection,
            _ => null
        };
        return parsed is not null;
    }
}
