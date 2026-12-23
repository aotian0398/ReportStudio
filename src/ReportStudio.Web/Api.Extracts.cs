using System.Text.Json;
using System.Text.RegularExpressions;
using ReportStudio.Data;
using ReportStudio.Models;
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

        api.MapGet("/extracts", (AppPaths paths, ReportStore store, ExtractStoreOptions options) =>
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
                        totalBytes += bytes;
                        var source = store.DataSources.FirstOrDefault(item =>
                            string.Equals(item.Id, info.SourceId, StringComparison.OrdinalIgnoreCase));
                        entries.Add((info.CreatedAt, new
                        {
                            key = info.Key,
                            sourceId = info.SourceId,
                            sourceName = info.SourceName,
                            project = source?.Project ?? info.Project,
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
            ReportStore store, XlsxService xlsx) =>
        {
            var source = store.DataSources.FirstOrDefault(item =>
                string.Equals(item.Id, sourceId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Name, sourceId, StringComparison.OrdinalIgnoreCase));
            if (source is null) return Results.NotFound(new { error = "数据源不存在" });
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
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapPost("/extracts/prewarm", (ExtractPrewarmRequest? request, ReportStore store, XlsxService xlsx) =>
        {
            var project = string.IsNullOrWhiteSpace(request?.Project) || request.Project == "全部项目"
                ? null
                : ProjectDefaults.Normalize(request.Project);
            var sources = store.DataSources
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
                        ? xlsx.RefreshDatabaseExtract(source, request.Params)
                        : xlsx.EnsureDatabaseExtract(source, request.Params);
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
                    errors.Add(new { sourceId = source.Id, sourceName = source.Name, error = ex.Message });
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

        api.MapDelete("/extracts/{key}", (string key, AppPaths paths) =>
        {
            if (!KeyPattern.IsMatch(key)) return Results.BadRequest(new { error = "非法的抽取缓存 key" });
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
