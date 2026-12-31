using ReportStudio.Models;
using ReportStudio.Storage.Persistence;

namespace ReportStudio.Tenancy;

/// <summary>One metric's captured result inside a <see cref="MetricSnapshot"/>.</summary>
public sealed class MetricSnapshotValue
{
    public string MetricId { get; set; } = "";
    public string Name { get; set; } = "";
    public bool IsSeries { get; set; }
    public object? Value { get; set; }
    public string Display { get; set; } = "";
    public string Format { get; set; } = "";
    public string? Unit { get; set; }
    public MetricSeries? Series { get; set; }

    /// <summary>Why the metric could not be evaluated at capture time; the value is empty in that case.</summary>
    public string? Error { get; set; }
}

/// <summary>
/// One point-in-time capture of a project's metric set. Unlike the report-render
/// <see cref="ReportSnapshot"/> (which is tied to a template and its reporting period), metric
/// snapshots are intentionally independent: a project, a business date, optional parameters and
/// the real evaluated values (scalars and series) of the selected metrics.
/// </summary>
public sealed class MetricSnapshot
{
    public string Id { get; set; } = "";
    public string Project { get; set; } = ProjectDefaults.DefaultName;
    public string Name { get; set; } = "";
    public string? Note { get; set; }

    /// <summary>Business date the snapshot represents (defaults to the capture date).</summary>
    public DateTime AsOf { get; set; } = DateTime.Today;

    /// <summary>manual | schedule</summary>
    public string Source { get; set; } = "manual";
    public string? ScheduleId { get; set; }
    public string? ScheduleName { get; set; }

    /// <summary>Effective parameter values used while evaluating the metrics.</summary>
    public Dictionary<string, string> Params { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Row-security scope the snapshot was produced under; null = system / unrestricted.</summary>
    public string? RowSecurityRole { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;

    public Dictionary<string, MetricSnapshotValue> Metrics { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>Lightweight list row for a metric snapshot (no metric payload).</summary>
public sealed class MetricSnapshotEntry
{
    public string Id { get; set; } = "";
    public string Project { get; set; } = ProjectDefaults.DefaultName;
    public string Name { get; set; } = "";
    public string? Note { get; set; }
    public DateTime AsOf { get; set; }
    public DateTime CreatedAt { get; set; }
    public string Source { get; set; } = "manual";
    public string? ScheduleId { get; set; }
    public string? ScheduleName { get; set; }
    public string? RowSecurityRole { get; set; }
    public int MetricCount { get; set; }
    public int ErrorCount { get; set; }
    public List<string> MetricIds { get; set; } = new();
}

/// <summary>
/// A tenant's metric-snapshot history. Persistence goes through
/// <see cref="IMetricSnapshotRepository"/> (gzip files + <c>index.json</c> by default,
/// PostgreSQL rows when <c>Storage:Provider=postgres</c>).
/// </summary>
public sealed class MetricSnapshotStore
{
    private readonly IMetricSnapshotRepository _repository;

    public MetricSnapshotStore(string dataDir) : this(new JsonMetricSnapshotRepository(dataDir))
    {
    }

    public MetricSnapshotStore(IMetricSnapshotRepository repository) => _repository = repository;

    public IReadOnlyList<MetricSnapshotEntry> List(string? project = null, string? metricId = null,
        DateTime? from = null, DateTime? to = null) =>
        _repository.List(project, metricId, from, to);

    public MetricSnapshot? Get(string id) => _repository.Get(id);

    public MetricSnapshot Save(MetricSnapshot snapshot)
    {
        MetricSnapshotNormalizer.Prepare(snapshot);
        _repository.Save(snapshot);
        return snapshot;
    }

    public bool Delete(string id) => _repository.Delete(id);
}
