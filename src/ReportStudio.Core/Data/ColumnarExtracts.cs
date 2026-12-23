using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ReportStudio.Models;

namespace ReportStudio.Data;

/// <summary>Tenant-level extract cache limits (populated from configuration by the host).</summary>
public sealed class ExtractStoreOptions
{
    /// <summary>0 or negative disables the disk quota.</summary>
    public long MaxBytesPerTenant { get; set; }
}

/// <summary>Metadata for one persisted columnar extract (a ZSTD-compressed Parquet file).</summary>
public sealed class ColumnarExtractInfo
{
    public string Key { get; set; } = "";
    public string? SourceId { get; set; }
    public string? SourceName { get; set; }
    public string? Project { get; set; }
    public string FilePath { get; set; } = "";
    public int RowCount { get; set; }
    public long Bytes { get; set; }
    public DateTime CreatedAt { get; set; }
    public List<ColumnInfo> Columns { get; set; } = new();
}

/// <summary>
/// Persistent Parquet extracts under the tenant's <c>data/extracts</c> directory.
/// Callers stream source rows straight into a temporary DuckDB database and COPY the result
/// as ZSTD Parquet; the finished file is reused across requests. All members are safe to call
/// from concurrent requests: creation of the same key is serialised and written atomically.
/// </summary>
public sealed class ColumnarExtractStore
{
    private static readonly ConcurrentDictionary<string, object> Gates = new(StringComparer.OrdinalIgnoreCase);
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false
    };

    private readonly string? _directory;
    private readonly long _maxBytes;

    public ColumnarExtractStore(string? directory, long maxBytes = 0)
    {
        _directory = string.IsNullOrWhiteSpace(directory) ? null : Path.GetFullPath(directory);
        _maxBytes = Math.Max(0, maxBytes);
    }

    public long MaxBytes => _maxBytes;

    public bool Enabled => _directory is not null;
    public string? DirectoryPath => _directory;
    public string TempDirectory => Path.Combine(_directory!, ".tmp");

    public ColumnarExtractInfo? TryGet(string key)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(key)) return null;
        try
        {
            var metaPath = Path.Combine(_directory!, key + ".json");
            var filePath = Path.Combine(_directory!, key + ".parquet");
            if (!File.Exists(metaPath) || !File.Exists(filePath)) return null;
            var info = JsonSerializer.Deserialize<ColumnarExtractInfo>(File.ReadAllText(metaPath), JsonOptions);
            if (info is null || !string.Equals(info.Key, key, StringComparison.OrdinalIgnoreCase) ||
                info.Columns.Count == 0) return null;
            info.FilePath = filePath;
            info.Bytes = new FileInfo(filePath).Length;
            return info;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Returns a cached extract, or streams one to a temporary Parquet file and publishes it.</summary>
    public long TotalBytes()
    {
        if (!Enabled || !Directory.Exists(_directory!)) return 0;
        long total = 0;
        foreach (var file in Directory.EnumerateFiles(_directory!, "*.parquet"))
        {
            try { total += new FileInfo(file).Length; } catch { /* ignore disappearing files */ }
        }
        return total;
    }

    public bool Remove(string key)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(key)) return false;
        var removed = false;
        foreach (var extension in new[] { ".parquet", ".json" })
        {
            var path = Path.Combine(_directory!, key + extension);
            try
            {
                if (!File.Exists(path)) continue;
                File.Delete(path);
                removed = true;
            }
            catch
            {
                // Keep the metadata if the parquet file is in use; the caller can retry.
            }
        }
        return removed;
    }

    public ColumnarExtractInfo GetOrCreate(string key, Func<string, (List<ColumnInfo> Columns, int RowCount)> write,
        string? sourceId = null, string? sourceName = null, string? project = null)
    {
        if (!Enabled) throw new InvalidOperationException("列式抽取目录未配置。");
        Directory.CreateDirectory(_directory!);
        var tempDir = TempDirectory;
        Directory.CreateDirectory(tempDir);
        var gate = Gates.GetOrAdd(Path.Combine(_directory!, key), _ => new object());
        lock (gate)
        {
            var existing = TryGet(key);
            if (existing is not null) return existing;

            var tempParquet = Path.Combine(tempDir, $"{key}-{Guid.NewGuid():N}.parquet");
            try
            {
                var (columns, rowCount) = write(tempParquet);
                if (!File.Exists(tempParquet))
                    throw new InvalidOperationException("列式抽取未生成 Parquet 文件。");
                if (_maxBytes > 0)
                {
                    var projected = TotalBytes() + new FileInfo(tempParquet).Length;
                    var existingTarget = Path.Combine(_directory!, key + ".parquet");
                    if (File.Exists(existingTarget))
                    {
                        try { projected -= new FileInfo(existingTarget).Length; } catch { /* ignore */ }
                    }
                    if (projected > _maxBytes)
                        throw new InvalidOperationException(
                            $"列式抽取缓存已超过当前租户配额（{_maxBytes} 字节）；请清理抽取缓存或调大 Extracts:MaxBytesPerTenant。");
                }
                var finalParquet = Path.Combine(_directory!, key + ".parquet");
                File.Move(tempParquet, finalParquet, overwrite: true);

                var info = new ColumnarExtractInfo
                {
                    Key = key,
                    SourceId = sourceId,
                    SourceName = sourceName,
                    Project = project,
                    FilePath = finalParquet,
                    RowCount = rowCount,
                    Bytes = new FileInfo(finalParquet).Length,
                    CreatedAt = DateTime.Now,
                    Columns = columns.Select(column => new ColumnInfo
                    {
                        Name = column.Name,
                        Type = column.Type,
                        Format = column.Format
                    }).ToList()
                };
                var metaPath = Path.Combine(_directory!, key + ".json");
                var tempMeta = Path.Combine(tempDir, $"{key}-{Guid.NewGuid():N}.json");
                File.WriteAllText(tempMeta, JsonSerializer.Serialize(info, JsonOptions), new UTF8Encoding(false));
                File.Move(tempMeta, metaPath, overwrite: true);
                return info;
            }
            finally
            {
                TryDelete(tempParquet);
                TryDelete(tempParquet + ".wal");
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch
        {
            // A leftover temporary file is harmless; the next successful extraction replaces the target.
        }
    }

    public static string HashKey(string payload)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(payload));
        return "ext_" + Convert.ToHexString(bytes).ToLowerInvariant()[..40];
    }
}
