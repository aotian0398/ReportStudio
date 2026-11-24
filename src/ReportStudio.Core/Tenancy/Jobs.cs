using ReportStudio.Storage;

namespace ReportStudio.Tenancy;

/// <summary>One render job and its result, including the snapshot it produced and the periods it compared against.</summary>
public sealed class RenderJob
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";

    public string Id { get; set; } = "";
    public string TenantId { get; set; } = "";
    public string TemplateId { get; set; } = "";
    public string? TemplateName { get; set; }
    public Dictionary<string, string> Params { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Formats { get; set; } = new() { "docx" };
    public string? FileName { get; set; }

    /// <summary>Reporting period used for snapshots and comparisons.</summary>
    public PeriodInfo? Period { get; set; }

    /// <summary>Optional explicit snapshots to compare against (otherwise resolved automatically).</summary>
    public string? ComparePrevId { get; set; }
    public string? CompareYoyId { get; set; }

    /// <summary>Snapshot written for this job.</summary>
    public string? SnapshotId { get; set; }

    /// <summary>The snapshots actually used for the comparisons.</summary>
    public SnapshotRef? PrevUsed { get; set; }
    public SnapshotRef? YoyUsed { get; set; }

    public string Status { get; set; } = Queued;
    public string? Error { get; set; }
    public List<string> Warnings { get; set; } = new();

    public string? DocxFile { get; set; }
    public string? PdfFile { get; set; }
    public string? HtmlFile { get; set; }
    public string? PptxFile { get; set; }
    public long Size { get; set; }
    public long DurationMs { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.Now;
    public DateTime? StartedAt { get; set; }
    public DateTime? FinishedAt { get; set; }

    public bool IsFinished => Status is Succeeded or Failed;
}

public sealed class SnapshotRef
{
    public string Id { get; set; } = "";
    public string PeriodKey { get; set; } = "";
    public DateTime CreatedAt { get; set; }
}

/// <summary>Per-tenant job history, persisted as jobs.json next to the tenant's data.</summary>
public sealed class JobStore
{
    private const int MaxJobs = 200;

    private readonly object _gate = new();
    private readonly string _path;
    private readonly List<RenderJob> _jobs = new();

    public JobStore(string dataDir)
    {
        _path = Path.Combine(dataDir, "jobs.json");
        var loaded = Json.Read<List<RenderJob>>(_path);
        if (loaded is not null) _jobs.AddRange(loaded);
    }

    public IReadOnlyList<RenderJob> List(int limit = 50)
    {
        lock (_gate) return _jobs.OrderByDescending(j => j.CreatedAt).Take(Math.Clamp(limit, 1, MaxJobs)).ToList();
    }

    public RenderJob? Get(string id)
    {
        lock (_gate) return _jobs.FirstOrDefault(j => string.Equals(j.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    public void Add(RenderJob job)
    {
        lock (_gate)
        {
            _jobs.Insert(0, job);
            if (_jobs.Count > MaxJobs) _jobs.RemoveRange(MaxJobs, _jobs.Count - MaxJobs);
            SaveLocked();
        }
    }

    public bool Update(string id, Action<RenderJob> mutate)
    {
        lock (_gate)
        {
            var job = _jobs.FirstOrDefault(j => string.Equals(j.Id, id, StringComparison.OrdinalIgnoreCase));
            if (job is null) return false;
            mutate(job);
            SaveLocked();
            return true;
        }
    }

    public int RemoveOlderThan(DateTime cutoff)
    {
        lock (_gate)
        {
            var removed = _jobs.RemoveAll(j => j.CreatedAt < cutoff && j.IsFinished);
            if (removed > 0) SaveLocked();
            return removed;
        }
    }

    private void SaveLocked()
    {
        try { Json.Write(_path, _jobs); }
        catch { /* history is best-effort; never fail a request over it */ }
    }
}
