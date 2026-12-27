using System.Text.Json;
using System.Text.RegularExpressions;
using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Security;
using ReportStudio.Storage;

namespace ReportStudio;

public sealed class ExtractRefreshRequest
{
    public Dictionary<string, string>? Params { get; set; }
}

public sealed class ExtractPrewarmRequest
{
    public string? Project { get; set; }
    public Dictionary<string, string>? Params { get; set; }
    public bool Refresh { get; set; }
}

public static class ExtractApi
{
    private static readonly Regex KeyPattern = new("^ext_[a-f0-9]{8,64}$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void MapExtractApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/extracts", (AppPaths paths, ReportStore store, ExtractStoreOptions options,
            TenantAuthorization auth) =>
        {
            var directory = paths.ExtractsDir;
            var entries = new List<(DateTime CreatedAt, object Item)>();
            long totalBytes = 0;
            if (Directory.Exists(directory))
            {
                foreach (var metaPath in Directory.EnumerateFiles(directory, "*.json"))
                {
                    try
                    {
                        var info = JsonSerializer.Deserialize<ColumnarExtractInfo>(
                            File.ReadAllText(metaPath), JsonOptions);
                        if (info is null || string.IsNullOrWhiteSpace(info.Key)) continue;
                        long bytes = 0;
                        if (!string.IsNullOrWhiteSpace(info.IncrementalColumn))
                        {
                            var partDirectory = Path.Combine(directory, info.Key + "-parts");
                            var parts = info.Parts ?? new List<string>();
                            if (parts.Count == 0 || !Directory.Exists(partDirectory)) continue;
                            var missing = false;
                            foreach (var part in parts)
                            {
                                var partPath = Path.Combine(partDirectory, part);
                                if (!File.Exists(partPath)) { missing = true; break; }
                                bytes += new FileInfo(partPath).Length;
                            }
                            if (missing) continue;
                        }
                        else
                        {
                            var parquetPath = Path.Combine(directory, info.Key + ".parquet");
                            if (!File.Exists(parquetPath)) continue;
                            bytes = new FileInfo(parquetPath).Length;
                        }
                        var source = store.DataSources.FirstOrDefault(item =>
                            string.Equals(item.Id, info.SourceId, StringComparison.OrdinalIgnoreCase));
                        var project = source?.Project ?? info.Project;
                        if (source is not null ? !auth.CanAccess(source) : !auth.CanAccessProject(project))
                            continue;
                        totalBytes += bytes;
                        entries.Add((info.CreatedAt, new
                        {
                            key = info.Key,
                            sourceId = info.SourceId,
                            sourceName = info.SourceName,
                            project,
                            sourceExists = source is not null,
                            sourceSupported = source is not null && XlsxService.CanMaterializeDatabaseSource(source),
                            rowCount = info.RowCount,
                            bytes,
                            incrementalColumn = info.IncrementalColumn,
                            watermark = info.Watermark,
                            parts = info.Parts?.Count ?? 0,
                            createdAt = info.CreatedAt,
                            columns = info.Columns.Select(column => new { name = column.Name, type = column.Type })
                        }));
                    }
                    catch
                    {
                        // Ignore malformed/orphaned metadata; the extract is not usable.
                    }
                }
            }
            return Results.Ok(new
            {
                items = entries.OrderByDescending(entry => entry.CreatedAt).Select(entry => entry.Item).ToList(),
                totalBytes,
                quotaBytes = Math.Max(0, options.MaxBytesPerTenant)
            });
        });

        api.MapPost("/extracts/refresh/{sourceId}", (string sourceId, ExtractRefreshRequest? request,
            ReportStore store, XlsxService xlsx, TenantAuthorization auth) =>
        {
            // Rebuilding an extract drops every role's cached copy, so it follows datasource management.
            if (!auth.CanManageDatasources)
                return auth.Forbidden("只有租户所有者可以刷新抽取缓存。");
            var source = store.DataSources.FirstOrDefault(item =>
                string.Equals(item.Id, sourceId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Name, sourceId, StringComparison.OrdinalIgnoreCase));
            if (source is null) return Results.NotFound(new { error = "数据源不存在" });
            if (auth.GuardDefinition(source) is { } denied) return denied;
            if (!XlsxService.CanMaterializeDatabaseSource(source))
                return Results.BadRequest(new { error = "该数据源不支持列式抽取" });
            try
            {
                var info = xlsx.RefreshDatabaseExtract(source, request?.Params);
                if (info is null) return Results.BadRequest(new { error = "该数据源不支持列式抽取" });
                return Results.Ok(new
                {
                    key = info.Key,
                    sourceId = info.SourceId,
                    sourceName = info.SourceName,
                    rowCount = info.RowCount,
                    bytes = info.Bytes,
                    createdAt = info.CreatedAt
                });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ApiError.Safe(ex) });
            }
        });

        api.MapPost("/extracts/prewarm", (ExtractPrewarmRequest? request, ReportStore store, XlsxService xlsx,
            TenantAuthorization auth) =>
        {
            if (!auth.CanManageDatasources)
                return auth.Forbidden("只有租户所有者可以预热抽取缓存。");
            var project = string.IsNullOrWhiteSpace(request?.Project) || request.Project == "全部项目"
                ? null
                : ProjectDefaults.Normalize(request.Project);
            var sources = store.DataSources
                .Where(auth.CanAccess)
                .Where(source => source.IsDatabase && XlsxService.CanMaterializeDatabaseSource(source))
                .Where(source => project is null ||
                    string.Equals(ProjectDefaults.Normalize(source.Project), project, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var created = 0;
            var refreshed = 0;
            var skipped = 0;
            var errors = new List<object>();
            foreach (var source in sources)
            {
                try
                {
                    var info = request?.Refresh == true
                        ? xlsx.RefreshDatabaseExtract(source, request?.Params)
                        : xlsx.EnsureDatabaseExtract(source, request?.Params);
                    if (info is null)
                    {
                        skipped++;
                        continue;
                    }
                    if (request?.Refresh == true) refreshed++;
                    else created++;
                }
                catch (Exception ex)
                {
                    errors.Add(new { sourceId = source.Id, sourceName = source.Name, error = ApiError.Safe(ex) });
                }
            }
            return Results.Ok(new
            {
                total = sources.Count,
                succeeded = created + refreshed,
                created,
                refreshed,
                skipped,
                failed = errors.Count,
                errors
            });
        });

        api.MapDelete("/extracts/{key}", (string key, AppPaths paths, ReportStore store,
            TenantAuthorization auth) =>
        {
            if (!auth.CanManageDatasources)
                return auth.Forbidden("只有租户所有者可以删除抽取缓存。");
            if (!KeyPattern.IsMatch(key)) return Results.BadRequest(new { error = "非法的抽取缓存 key" });
            if (auth.HasProjectRestrictions)
            {
                // A project-scoped member may only delete extracts of datasources it can access.
                ColumnarExtractInfo? info = null;
                try
                {
                    var metaPath = Path.Combine(paths.ExtractsDir, key + ".json");
                    if (File.Exists(metaPath))
                        info = JsonSerializer.Deserialize<ColumnarExtractInfo>(File.ReadAllText(metaPath), JsonOptions);
                }
                catch
                {
                    // Unreadable metadata is treated as an extract outside the member's scopes.
                }
                var source = info is null
                    ? null
                    : store.DataSources.FirstOrDefault(item =>
                        string.Equals(item.Id, info.SourceId, StringComparison.OrdinalIgnoreCase));
                var allowed = source is not null ? auth.CanAccess(source) : info is not null && auth.CanAccessProject(info.Project);
                if (!allowed) return auth.Forbidden("无权删除该项目或文件夹的抽取缓存。");
            }
            var removed = false;
            foreach (var extension in new[] { ".parquet", ".json" })
            {
                var path = Path.Combine(paths.ExtractsDir, key + extension);
                if (!File.Exists(path)) continue;
                File.Delete(path);
                removed = true;
            }
            var partDirectory = Path.Combine(paths.ExtractsDir, key + "-parts");
            if (Directory.Exists(partDirectory))
            {
                Directory.Delete(partDirectory, recursive: true);
                removed = true;
            }
            return removed ? Results.Ok(new { removed = 1 }) : Results.NotFound();
        });
    }
}
