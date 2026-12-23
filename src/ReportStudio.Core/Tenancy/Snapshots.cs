using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Storage.Persistence;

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
    /// <summary>Row-security scope the snapshot was produced under; null = system / unrestricted.</summary>
    public string? RowSecurityRole { get; set; }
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
    /// <summary>Row-security scope the snapshot was produced under; null = system / unrestricted.</summary>
    public string? RowSecurityRole { get; set; }
}

/// <summary>
/// A tenant's snapshot history. Persistence goes through <see cref="ISnapshotRepository"/>
/// (gzip files + <c>index.json</c> by default, PostgreSQL rows when
/// <c>Storage:Provider=postgres</c>); period matching still runs in memory over the index.
/// </summary>
public sealed class SnapshotStore
{
    private readonly ISnapshotRepository _repository;

    /// <summary>File-backed history under <paramref name="dataDir"/> (default backend).</summary>
    public SnapshotStore(string dataDir) : this(new JsonSnapshotRepository(dataDir))
    {
    }

    public SnapshotStore(ISnapshotRepository repository) => _repository = repository;

    public IReadOnlyList<SnapshotIndexEntry> List(string? templateId = null) => _repository.List(templateId);

    public ReportSnapshot? Get(string id) => _repository.Get(id);

    public ReportSnapshot Save(ReportSnapshot snapshot)
    {
        SnapshotNormalizer.Prepare(snapshot);
        _repository.Save(snapshot);
        return snapshot;
    }

    /// <summary>Drops snapshots beyond the per-template limit or outside the retention window.</summary>
    public int Trim(int keepPerTemplate, int keepMonths) => _repository.Trim(keepPerTemplate, keepMonths);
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
        int maxTableRows = DefaultMaxTableRows) =>
        CreateCore(templateId, templateName, jobId, period, parameters, sources, metrics,
            tables.ToDictionary(pair => pair.Key, pair => (TabularTable)pair.Value), maxTableRows);

    public static ReportSnapshot Create(
        string templateId,
        string templateName,
        string? jobId,
        PeriodInfo period,
        IReadOnlyDictionary<string, string>? parameters,
        IEnumerable<string>? sources,
        IReadOnlyDictionary<string, MetricResult> metrics,
        IReadOnlyDictionary<string, TabularTable> tables,
        int maxTableRows = DefaultMaxTableRows) =>
        CreateCore(templateId, templateName, jobId, period, parameters, sources, metrics, tables, maxTableRows);

    private static ReportSnapshot CreateCore(
        string templateId,
        string templateName,
        string? jobId,
        PeriodInfo period,
        IReadOnlyDictionary<string, string>? parameters,
        IEnumerable<string>? sources,
        IReadOnlyDictionary<string, MetricResult> metrics,
        IReadOnlyDictionary<string, TabularTable> tables,
        int maxTableRows)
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
            var rows = table.EnumerateRows().Take(maxTableRows + 1).ToList();
            var truncated = rows.Count > maxTableRows;
            if (truncated) rows.RemoveAt(maxTableRows);
            snapshot.Tables[id] = new SnapshotTable
            {
                Columns = table.Columns.Select(c => new ColumnInfo { Name = c.Name, Type = c.Type, Format = c.Format }).ToList(),
                Rows = rows,
                Truncated = truncated
            };
        }

        return snapshot;
    }
}
