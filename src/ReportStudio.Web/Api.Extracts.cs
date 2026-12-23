using System.Text.Json;
using System.Text.RegularExpressions;
using ReportStudio.Data;

namespace ReportStudio;

public static class ExtractApi
{
    private static readonly Regex KeyPattern = new("^ext_[a-f0-9]{8,64}$", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void MapExtractApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/extracts", (AppPaths paths) =>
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
                        var parquetPath = Path.Combine(directory, info.Key + ".parquet");
                        if (!File.Exists(parquetPath)) continue;
                        var bytes = new FileInfo(parquetPath).Length;
                        totalBytes += bytes;
                        entries.Add((info.CreatedAt, new
                        {
                            key = info.Key,
                            sourceId = info.SourceId,
                            sourceName = info.SourceName,
                            rowCount = info.RowCount,
                            bytes,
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
                totalBytes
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
            return removed ? Results.Ok(new { removed = 1 }) : Results.NotFound();
        });
    }
}
