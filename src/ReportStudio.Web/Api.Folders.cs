using ReportStudio.Models;
using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;

namespace ReportStudio;

public sealed class FolderMoveRequest
{
    /// <summary>datasource | metric | table | template | dashboard | parameter | schedule</summary>
    public string Kind { get; set; } = "";
    public string Id { get; set; } = "";
    public string? Folder { get; set; }
}

public sealed class FolderRenameRequest
{
    public string Kind { get; set; } = "";
    public string? Project { get; set; }
    public string From { get; set; } = "";
    public string? To { get; set; }
}

/// <summary>
/// Folders are grouping labels on definitions (project → kind → folder), not separate records:
/// moving a definition just rewrites its Folder, renaming rewrites them in bulk.
/// </summary>
public static class FolderApi
{
    public static void MapFolderApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/folders", (ReportStore store, TenantAuthorization auth) => Results.Ok(
            store.Folders()
                .Where(folder => auth.CanAccess(folder.Project, folder.Name))
                .OrderBy(folder => folder.Kind, StringComparer.Ordinal)
                .ThenBy(folder => folder.Project, StringComparer.CurrentCulture)
                .ThenBy(folder => folder.Name, StringComparer.CurrentCulture)
                .Select(folder => new
                {
                    folder.Kind,
                    folder.Project,
                    folder.Name,
                    folder.Count
                })));

        api.MapPost("/folders/move", (FolderMoveRequest request, ReportStore store, TenantAuthorization auth) =>
        {
            var kind = ParseKind(request.Kind);
            if (kind is null) return Results.BadRequest(new { error = "未知的内容类型" });
            if (string.IsNullOrWhiteSpace(request.Id)) return Results.BadRequest(new { error = "缺少 ID" });

            var existing = store.FindDefinition(kind.Value, request.Id.Trim());
            if (existing is null) return Results.NotFound(new { error = "内容不存在" });
            if (auth.GuardWrite(existing, existing.Project, request.Folder) is { } denied) return denied;

            return store.SetFolder(kind.Value, request.Id.Trim(), request.Folder)
                ? Results.Ok(new { moved = 1 })
                : Results.NotFound(new { error = "内容不存在" });
        });

        api.MapPost("/folders/rename", (FolderRenameRequest request, ReportStore store, TenantAuthorization auth) =>
        {
            var kind = ParseKind(request.Kind);
            if (kind is null) return Results.BadRequest(new { error = "未知的内容类型" });
            if (string.IsNullOrWhiteSpace(request.From)) return Results.BadRequest(new { error = "缺少原文件夹名" });

            if (auth.HasProjectRestrictions)
            {
                // A restricted member may only rename folders inside the project / folder scopes it
                // can access, and may not move them into a folder outside those scopes.
                if (string.IsNullOrWhiteSpace(request.Project))
                    return auth.Forbidden("请指定要重命名文件夹的项目。");
                var project = ProjectDefaults.Normalize(request.Project);
                if (auth.GuardAccess(project, request.From) is { } fromDenied) return fromDenied;
                if (auth.GuardAccess(project, request.To ?? "") is { } toDenied) return toDenied;
            }

            var moved = store.RenameFolder(kind.Value, request.Project, request.From, request.To ?? "");
            return Results.Ok(new { moved });
        });
    }

    /// <summary>Accepts both singular and plural spellings so the UI can pass its route names.</summary>
    private static DefinitionKind? ParseKind(string? kind) => (kind ?? "").Trim().ToLowerInvariant() switch
    {
        "datasource" or "datasources" or "source" or "sources" => DefinitionKind.DataSource,
        "metric" or "metrics" => DefinitionKind.Metric,
        "table" or "tables" => DefinitionKind.Table,
        "tablelayout" or "tablelayouts" or "table-layout" or "table-layouts" => DefinitionKind.TableLayout,
        "template" or "templates" => DefinitionKind.Template,
        "dashboard" or "dashboards" => DefinitionKind.Dashboard,
        "parameter" or "parameters" => DefinitionKind.Parameter,
        "schedule" or "schedules" => DefinitionKind.Schedule,
        "alert" or "alerts" => DefinitionKind.Alert,
        _ => null
    };
}
