using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Tenancy;

namespace ReportStudio.Rendering;

/// <summary>Previous periods exposed to the renderer so templates can compare against them.</summary>
public sealed class SnapshotContext
{
    public ReportSnapshot? Previous { get; init; }
    public ReportSnapshot? LastYear { get; init; }

    public bool HasAny => Previous is not null || LastYear is not null;

    public static SnapshotContext Empty { get; } = new();
}

/// <summary>Collects what a render actually evaluated, so the runner can store a snapshot.</summary>
public sealed class RenderTrace
{
    public Dictionary<string, MetricResult> Metrics { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, TabularTable> Tables { get; } = new(StringComparer.OrdinalIgnoreCase);

    public void Metric(MetricResult result) => Metrics[result.Id] = result;

    public void Table(string id, TableData data) => Tables[id] = data;
    public void Table(string id, ColumnarTable data) => Tables[id] = data;
    public void Table(string id, TabularTable data) => Tables[id] = data;
}
