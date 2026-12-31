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

    /// <summary>0 or negative means extracts never expire; otherwise older extracts are stale.</summary>
    public int TtlMinutes { get; set; }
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
    /// <summary>Last time rows were written (incremental appends update this, CreatedAt stays).</summary>
    public DateTime UpdatedAt { get; set; }
    public List<ColumnInfo> Columns { get; set; } = new();

    /// <summary>When non-empty this extract is append-only incremental, partitioned into multiple Parquet parts.</summary>
    public string? IncrementalColumn { get; set; }
    /// <summary>Last non-null incremental-column value already imported (serialized representatively).</summary>
    public string? Watermark { get; set; }
    /// <summary>Relative file names inside the <c>&lt;key&gt;-parts</c> directory (incremental extracts only).</summary>
    public List<string>? Parts { get; set; }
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
    private readonly TimeSpan? _ttl;

    public ColumnarExtractStore(string? directory, long maxBytes = 0, int ttlMinutes = 0)
    {
        _directory = string.IsNullOrWhiteSpace(directory) ? null : Path.GetFullPath(directory);
        _maxBytes = Math.Max(0, maxBytes);
        _ttl = ttlMinutes > 0 ? TimeSpan.FromMinutes(ttlMinutes) : null;
    }

    public long MaxBytes => _maxBytes;

    public TimeSpan? TimeToLive => _ttl;

    /// <summary>Whether the extract is still within its configured TTL (no TTL means always fresh).</summary>
    public bool IsFresh(ColumnarExtractInfo? info)
    {
        if (info is null) return false;
        if (_ttl is null) return true;
        var updated = info.UpdatedAt == default ? info.CreatedAt : info.UpdatedAt;
        return DateTime.Now - updated <= _ttl.Value;
    }

    /// <summary>When the extract was last written (uses CreatedAt for metadata written before UpdatedAt existed).</summary>
    public static DateTime LastUpdated(ColumnarExtractInfo info) =>
        info.UpdatedAt == default ? info.CreatedAt : info.UpdatedAt;

    public bool Enabled => _directory is not null;
    public string? DirectoryPath => _directory;
    public string TempDirectory => Path.Combine(_directory!, ".tmp");

    public ColumnarExtractInfo? TryGet(string key)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(key)) return null;
        try
        {
            var metaPath = Path.Combine(_directory!, key + ".json");
            if (!File.Exists(metaPath)) return null;
            var info = JsonSerializer.Deserialize<ColumnarExtractInfo>(File.ReadAllText(metaPath), JsonOptions);
            if (info is null || !string.Equals(info.Key, key, StringComparison.OrdinalIgnoreCase) ||
                info.Columns.Count == 0) return null;
            if (!string.IsNullOrWhiteSpace(info.IncrementalColumn))
            {
                var partDirectory = PartDirectory(key);
                var parts = info.Parts ?? new List<string>();
                if (!Directory.Exists(partDirectory) || parts.Count == 0) return null;
                long bytes = 0;
                foreach (var part in parts)
                {
                    var file = Path.Combine(partDirectory, part);
                    if (!File.Exists(file)) return null;
                    bytes += new FileInfo(file).Length;
                }
                info.FilePath = Path.Combine(partDirectory, "part-*.parquet");
                info.Bytes = bytes;
                return info;
            }
            var filePath = Path.Combine(_directory!, key + ".parquet");
            if (!File.Exists(filePath)) return null;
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
        foreach (var file in Directory.EnumerateFiles(_directory!, "*.parquet", SearchOption.TopDirectoryOnly))
        {
            try { total += new FileInfo(file).Length; } catch { /* ignore disappearing files */ }
        }
        foreach (var directory in Directory.EnumerateDirectories(_directory!, "*-parts"))
        {
            foreach (var file in Directory.EnumerateFiles(directory, "*.parquet", SearchOption.TopDirectoryOnly))
            {
                try { total += new FileInfo(file).Length; } catch { /* ignore disappearing files */ }
            }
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
        try
        {
            var partDirectory = PartDirectory(key);
            if (Directory.Exists(partDirectory))
            {
                Directory.Delete(partDirectory, recursive: true);
                removed = true;
            }
        }
        catch
        {
            // A locked part file stays; a later refresh can retry.
        }
        return removed;
    }

    public ColumnarExtractInfo GetOrCreate(string key, Func<string, (List<ColumnInfo> Columns, int RowCount)> write,
        string? sourceId = null, string? sourceName = null, string? project = null, bool force = false)
    {
        if (!Enabled) throw new InvalidOperationException("列式抽取目录未配置。");
        Directory.CreateDirectory(_directory!);
        var tempDir = TempDirectory;
        Directory.CreateDirectory(tempDir);
        var gate = Gates.GetOrAdd(Path.Combine(_directory!, key), _ => new object());
        lock (gate)
        {
            var existing = force ? null : TryGet(key);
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

                var now = DateTime.Now;
                var info = new ColumnarExtractInfo
                {
                    Key = key,
                    SourceId = sourceId,
                    SourceName = sourceName,
                    Project = project,
                    FilePath = finalParquet,
                    RowCount = rowCount,
                    Bytes = new FileInfo(finalParquet).Length,
                    CreatedAt = now,
                    UpdatedAt = now,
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

    /// <summary>
    /// Creates or advances an append-only partitioned extract. The callback receives the current
    /// watermark (null = extract the full source) and writes one Parquet part file to the supplied
    /// path; it returns the part's schema, row count and maximum incremental-column value.
    /// </summary>
    public ColumnarExtractInfo GetOrCreateIncremental(string key, string incrementalColumn,
        Func<string?, List<ColumnInfo>?, string, (List<ColumnInfo> Columns, int RowCount, string? MaxValue)> write,
        string? sourceId = null, string? sourceName = null, string? project = null)
    {
        if (!Enabled) throw new InvalidOperationException("列式抽取目录未配置。");
        if (string.IsNullOrWhiteSpace(incrementalColumn))
            throw new ArgumentException("缺少增量列。", nameof(incrementalColumn));
        Directory.CreateDirectory(_directory!);
        var tempDir = TempDirectory;
        Directory.CreateDirectory(tempDir);
        var gate = Gates.GetOrAdd(Path.Combine(_directory!, key), _ => new object());
        lock (gate)
        {
            var existing = TryGet(key);
            if (existing is not null &&
                !string.Equals(existing.IncrementalColumn, incrementalColumn, StringComparison.OrdinalIgnoreCase))
            {
                Remove(key);
                existing = null;
            }

            var tempParquet = Path.Combine(tempDir, $"{key}-{Guid.NewGuid():N}.parquet");
            try
            {
                var (columns, rowCount, maxValue) = write(existing?.Watermark, existing?.Columns, tempParquet);
                if (!File.Exists(tempParquet))
                    throw new InvalidOperationException("列式抽取未生成 Parquet 文件。");
                var newBytes = new FileInfo(tempParquet).Length;

                if (existing is not null)
                {
                    if (rowCount == 0) return existing;
                    ValidateIncrementalSchema(existing.Columns, columns);
                    if (string.IsNullOrWhiteSpace(maxValue))
                        throw new InvalidOperationException(
                            $"增量抽取未得到增量列「{incrementalColumn}」的水位值；请检查该列是否存在且有非空值。");
                    EnsureQuota(newBytes);
                    var partDirectory = PartDirectory(key);
                    Directory.CreateDirectory(partDirectory);
                    var partName = NextPartName(partDirectory, existing.Parts?.Count ?? 0);
                    var finalPart = Path.Combine(partDirectory, partName);
                    File.Move(tempParquet, finalPart, overwrite: true);
                    var updated = new ColumnarExtractInfo
                    {
                        Key = key,
                        SourceId = existing.SourceId,
                        SourceName = existing.SourceName,
                        Project = existing.Project,
                        FilePath = Path.Combine(partDirectory, "part-*.parquet"),
                        RowCount = existing.RowCount + rowCount,
                        Bytes = existing.Bytes + new FileInfo(finalPart).Length,
                        CreatedAt = existing.CreatedAt,
                        UpdatedAt = DateTime.Now,
                        Columns = existing.Columns,
                        IncrementalColumn = incrementalColumn,
                        Watermark = maxValue,
                        Parts = (existing.Parts ?? new List<string>()).Append(partName).ToList()
                    };
                    WriteMeta(updated, tempDir);
                    return updated;
                }

                if (rowCount > 0 && string.IsNullOrWhiteSpace(maxValue))
                    throw new InvalidOperationException(
                        $"增量抽取未得到增量列「{incrementalColumn}」的水位值；请检查该列是否存在且有非空值。");
                EnsureQuota(newBytes);
                var directory = PartDirectory(key);
                Directory.CreateDirectory(directory);
                var firstPart = "part-000001.parquet";
                File.Move(tempParquet, Path.Combine(directory, firstPart), overwrite: true);
                var now = DateTime.Now;
                var info = new ColumnarExtractInfo
                {
                    Key = key,
                    SourceId = sourceId,
                    SourceName = sourceName,
                    Project = project,
                    FilePath = Path.Combine(directory, "part-*.parquet"),
                    RowCount = rowCount,
                    Bytes = new FileInfo(Path.Combine(directory, firstPart)).Length,
                    CreatedAt = now,
                    UpdatedAt = now,
                    Columns = columns.Select(column => new ColumnInfo
                    {
                        Name = column.Name,
                        Type = column.Type,
                        Format = column.Format
                    }).ToList(),
                    IncrementalColumn = incrementalColumn,
                    Watermark = maxValue,
                    Parts = new List<string> { firstPart }
                };
                WriteMeta(info, tempDir);
                return info;
            }
            finally
            {
                TryDelete(tempParquet);
                TryDelete(tempParquet + ".wal");
            }
        }
    }

    private string PartDirectory(string key) => Path.Combine(_directory!, key + "-parts");

    private static void ValidateIncrementalSchema(List<ColumnInfo> expected, List<ColumnInfo> actual)
    {
        if (expected.Count != actual.Count ||
            expected.Zip(actual).Any(pair =>
                !string.Equals(pair.First.Name, pair.Second.Name, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("增量抽取的列结构发生变化，请刷新或删除该抽取缓存后重试。");
    }

    private void EnsureQuota(long additionalBytes)
    {
        if (_maxBytes > 0 && TotalBytes() + additionalBytes > _maxBytes)
            throw new InvalidOperationException(
                $"列式抽取缓存已超过当前租户配额（{_maxBytes} 字节）；请清理抽取缓存或调大 Extracts:MaxBytesPerTenant。");
    }

    private static string NextPartName(string directory, int previousCount)
    {
        for (var index = previousCount + 1; ; index++)
        {
            var candidate = $"part-{index:000000}.parquet";
            if (!File.Exists(Path.Combine(directory, candidate))) return candidate;
        }
    }

    private void WriteMeta(ColumnarExtractInfo info, string tempDir)
    {
        var metaPath = Path.Combine(_directory!, info.Key + ".json");
        var tempMeta = Path.Combine(tempDir, $"{info.Key}-{Guid.NewGuid():N}.json");
        File.WriteAllText(tempMeta, JsonSerializer.Serialize(info, JsonOptions), new UTF8Encoding(false));
        File.Move(tempMeta, metaPath, overwrite: true);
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
