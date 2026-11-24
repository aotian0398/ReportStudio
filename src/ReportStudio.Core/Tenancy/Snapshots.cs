using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ReportStudio.Models;
using ReportStudio.Storage;

namespace ReportStudio.Tenancy;

public sealed class SnapshotMetric
{
    public string Name { get; set; } = "";
    public object? Value { get; set; }
    public string Display { get; set; } = "";
    public string Format { get; set; } = "";
    public string? Unit { get; set; }
    public MetricSeries? Series { get; set; }
    public string? Error { get; set; }
}

public sealed class SnapshotTable
{
    public List<ColumnInfo> Columns { get; set; } = new();
    public List<object?[]> Rows { get; set; } = new();
    public bool Truncated { get; set; }

    public int IndexOf(string field) =>
        Columns.FindIndex(c => string.Equals(c.Name, field?.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>One rendered period: metric and table values captured when the report was generated.</summary>
public sealed class ReportSnapshot
{
    public string Id { get; set; } = "";
    public string TemplateId { get; set; } = "";
    public string TemplateName { get; set; } = "";
    public string? JobId { get; set; }
    public PeriodInfo Period { get; set; } = new();
    public Dictionary<string, string> Params { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Sources { get; set; } = new();
    public Dictionary<string, SnapshotMetric> Metrics { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, SnapshotTable> Tables { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public DateTime CreatedAt { get; set; } = DateTime.Now;
}

public sealed class SnapshotIndexEntry
{
    public string Id { get; set; } = "";
    public string TemplateId { get; set; } = "";
    public string TemplateName { get; set; } = "";
    public string PeriodKey { get; set; } = "";
    public DateTime? PeriodStart { get; set; }
    public DateTime? PeriodEnd { get; set; }
    public string Granularity { get; set; } = "custom";
    public DateTime CreatedAt { get; set; }
    public string? JobId { get; set; }
}

/// <summary>Per-tenant snapshot history: gzip JSON files plus a small index for period lookups.</summary>
public sealed class SnapshotStore
{
    private readonly object _gate = new();
    private readonly string _root;
    private readonly string _indexPath;
    private List<SnapshotIndexEntry> _index = new();

    public SnapshotStore(string dataDir)
    {
        _root = Path.Combine(dataDir, "snapshots");
        _indexPath = Path.Combine(_root, "index.json");
        Directory.CreateDirectory(_root);
        _index = Json.Read<List<SnapshotIndexEntry>>(_indexPath) ?? new List<SnapshotIndexEntry>();
    }

    public IReadOnlyList<SnapshotIndexEntry> List(string? templateId = null)
    {
        lock (_gate)
        {
            return _index
                .Where(e => templateId is null || string.Equals(e.TemplateId, templateId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(e => e.CreatedAt)
                .ToList();
        }
    }

    public ReportSnapshot? Get(string id)
    {
        SnapshotIndexEntry? entry;
        lock (_gate)
            entry = _index.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return null;

        var path = PathFor(entry);
        if (!File.Exists(path)) return null;

        using var file = File.OpenRead(path);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        var snapshot = JsonSerializer.Deserialize<ReportSnapshot>(reader.ReadToEnd(), Json.Options);
        if (snapshot is null) return null;
        Normalize(snapshot);
        return snapshot;
    }

    public ReportSnapshot Save(ReportSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot.Id))
            snapshot.Id = $"snap_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}";
        if (snapshot.CreatedAt == default) snapshot.CreatedAt = DateTime.Now;
        snapshot.Period.Normalize();

        var directory = Path.Combine(_root, SafeFolder(snapshot.TemplateId));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, snapshot.Id + ".json.gz");
        var temp = path + ".tmp";

        var json = JsonSerializer.Serialize(snapshot, Json.Options);
        using (var file = File.Create(temp))
        using (var gzip = new GZipStream(file, CompressionLevel.Optimal))
        using (var writer = new StreamWriter(gzip, new UTF8Encoding(false)))
        {
            writer.Write(json);
        }
        File.Move(temp, path, true);

        lock (_gate)
        {
            _index.RemoveAll(e => string.Equals(e.Id, snapshot.Id, StringComparison.OrdinalIgnoreCase));
            _index.Add(new SnapshotIndexEntry
            {
                Id = snapshot.Id,
                TemplateId = snapshot.TemplateId,
                TemplateName = snapshot.TemplateName,
                PeriodKey = snapshot.Period.Key,
                PeriodStart = snapshot.Period.Start,
                PeriodEnd = snapshot.Period.End,
                Granularity = snapshot.Period.Granularity,
                CreatedAt = snapshot.CreatedAt,
                JobId = snapshot.JobId
            });
            SaveIndexLocked();
        }
        return snapshot;
    }

    /// <summary>Drops snapshots beyond the per-template limit or outside the retention window.</summary>
    public int Trim(int keepPerTemplate, int keepMonths)
    {
        var removed = 0;
        lock (_gate)
        {
            var cutoff = DateTime.Now.AddMonths(-Math.Max(keepMonths, 1));
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var group in _index.GroupBy(e => e.TemplateId, StringComparer.OrdinalIgnoreCase))
            {
                foreach (var entry in group.OrderByDescending(e => e.CreatedAt).Take(Math.Max(keepPerTemplate, 1)))
                    keep.Add(entry.Id);
            }

            var drop = _index
                .Where(e => !keep.Contains(e.Id) || e.CreatedAt < cutoff)
                .ToList();

            foreach (var entry in drop)
            {
                try
                {
                    var path = PathFor(entry);
                    if (File.Exists(path)) File.Delete(path);
                }
                catch
                {
                    // Keep the entry when the file cannot be deleted yet.
                    continue;
                }
                _index.Remove(entry);
                removed++;
            }

            if (removed > 0) SaveIndexLocked();
        }
        return removed;
    }

    private string PathFor(SnapshotIndexEntry entry) =>
        Path.Combine(_root, SafeFolder(entry.TemplateId), entry.Id + ".json.gz");

    private void SaveIndexLocked() => Json.Write(_indexPath, _index);

    private static string SafeFolder(string templateId)
    {
        var text = string.IsNullOrWhiteSpace(templateId) ? "_" : templateId.Trim();
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
            sb.Append(char.IsLetterOrDigit(ch) || ch is '_' or '-' ? ch : '_');
        return sb.ToString();
    }

    private static void Normalize(ReportSnapshot snapshot)
    {
        snapshot.Metrics = new Dictionary<string, SnapshotMetric>(snapshot.Metrics, StringComparer.OrdinalIgnoreCase);
        snapshot.Tables = new Dictionary<string, SnapshotTable>(snapshot.Tables, StringComparer.OrdinalIgnoreCase);
        snapshot.Params = new Dictionary<string, string>(snapshot.Params, StringComparer.OrdinalIgnoreCase);

        foreach (var table in snapshot.Tables.Values)
        {
            for (var r = 0; r < table.Rows.Count; r++)
            {
                var row = table.Rows[r];
                for (var c = 0; c < row.Length; c++)
                {
                    var type = c < table.Columns.Count ? table.Columns[c].Type : "Text";
                    row[c] = Unwrap(row[c], type);
                }
            }
        }

        foreach (var metric in snapshot.Metrics.Values)
            metric.Value = Unwrap(metric.Value, null);
    }

    private static object? Unwrap(object? value, string? columnType)
    {
        if (value is not JsonElement element) return value;

        return element.ValueKind switch
        {
            JsonValueKind.Number => element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String => UnwrapString(element.GetString(), columnType),
            _ => element.ToString()
        };
    }

    private static object? UnwrapString(string? text, string? columnType)
    {
        if (text is null) return null;
        if (string.Equals(columnType, "Date", StringComparison.OrdinalIgnoreCase) &&
            DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date))
            return date;
        if (string.Equals(columnType, "Bool", StringComparison.OrdinalIgnoreCase) && bool.TryParse(text, out var flag))
            return flag;
        if (string.Equals(columnType, "Number", StringComparison.OrdinalIgnoreCase) &&
            double.TryParse(text, System.Globalization.NumberStyles.Any, System.Globalization.CultureInfo.InvariantCulture, out var number))
            return number;
        return text;
    }
}

/// <summary>Picks the snapshots used for period-over-period and year-over-year comparisons.</summary>
public static class SnapshotResolver
{
    public static SnapshotIndexEntry? FindPrevious(IReadOnlyList<SnapshotIndexEntry> entries, PeriodInfo current)
    {
        var candidates = entries.Where(e => !IsSamePeriod(e, current)).ToList();
        if (candidates.Count == 0) return null;

        if (!current.HasDates)
            return candidates.OrderByDescending(e => e.CreatedAt).FirstOrDefault();

        var start = current.Start!.Value;
        var ordered = candidates
            .Where(e => e.PeriodStart.HasValue)
            .Where(e => (e.PeriodEnd ?? e.PeriodStart!.Value) <= start)
            .OrderByDescending(e => e.PeriodStart)
            .ThenByDescending(e => e.CreatedAt)
            .ToList();

        return ordered.FirstOrDefault();
    }

    public static SnapshotIndexEntry? FindLastYear(IReadOnlyList<SnapshotIndexEntry> entries, PeriodInfo current)
    {
        if (!current.HasDates) return null;

        var target = current.Start!.Value.AddYears(-1);
        var tolerance = PeriodParser.YearOverYearTolerance(current);
        var granularity = (current.Granularity ?? "").ToLowerInvariant();

        return entries
            .Where(e => !IsSamePeriod(e, current))
            .Where(e => e.PeriodStart.HasValue)
            .Where(e => granularity is "" or "custom" ||
                        string.Equals((e.Granularity ?? "").ToLowerInvariant(), granularity, StringComparison.OrdinalIgnoreCase))
            .Select(e => new { Entry = e, Diff = (e.PeriodStart!.Value - target).Duration() })
            .Where(x => x.Diff <= tolerance)
            .OrderBy(x => x.Diff)
            .ThenByDescending(x => x.Entry.CreatedAt)
            .Select(x => x.Entry)
            .FirstOrDefault();
    }

    public static bool IsSamePeriod(SnapshotIndexEntry entry, PeriodInfo current)
    {
        if (current.HasDates && entry.PeriodStart.HasValue && entry.PeriodEnd.HasValue)
            return entry.PeriodStart.Value.Date == current.Start!.Value.Date &&
                   entry.PeriodEnd.Value.Date == current.End!.Value.Date;

        return current.Key.Length > 0 &&
               string.Equals(entry.PeriodKey, current.Key, StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>Maps rendered metric/table results into a snapshot (table rows are capped).</summary>
public static class SnapshotFactory
{
    public const int DefaultMaxTableRows = 20000;

    public static ReportSnapshot Create(
        string templateId,
        string templateName,
        string? jobId,
        PeriodInfo period,
        IReadOnlyDictionary<string, string>? parameters,
        IEnumerable<string>? sources,
        IReadOnlyDictionary<string, MetricResult> metrics,
        IReadOnlyDictionary<string, TableData> tables,
        int maxTableRows = DefaultMaxTableRows)
    {
        var snapshot = new ReportSnapshot
        {
            TemplateId = templateId,
            TemplateName = templateName,
            JobId = jobId,
            Period = period.Clone(),
            CreatedAt = DateTime.Now
        };

        if (parameters is not null)
            foreach (var (key, value) in parameters) snapshot.Params[key] = value;
        if (sources is not null)
            snapshot.Sources.AddRange(sources);

        foreach (var (id, result) in metrics)
        {
            snapshot.Metrics[id] = new SnapshotMetric
            {
                Name = result.Name,
                Value = result.Value,
                Display = result.Display,
                Series = result.Series is null
                    ? null
                    : new MetricSeries
                    {
                        Name = result.Series.Name,
                        Categories = result.Series.Categories.ToList(),
                        Values = result.Series.Values.ToList()
                    }
            };
        }

        foreach (var (id, table) in tables)
        {
            var rows = table.Rows.Count > maxTableRows ? table.Rows.Take(maxTableRows).ToList() : table.Rows.ToList();
            snapshot.Tables[id] = new SnapshotTable
            {
                Columns = table.Columns.Select(c => new ColumnInfo { Name = c.Name, Type = c.Type, Format = c.Format }).ToList(),
                Rows = rows,
                Truncated = table.Rows.Count > maxTableRows
            };
        }

        return snapshot;
    }
}
