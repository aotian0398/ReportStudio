using ReportStudio.Storage.Persistence;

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

    /// <summary>Project of the template when the job was submitted (used for project-scope authorization).</summary>
    public string? Project { get; set; }

    /// <summary>
    /// Tenant-defined row-security role of the user who submitted the job. Null means the job runs
    /// as a system identity (Owner / Member submissions, API keys, schedules created by them).
    /// </summary>
    public string? RowSecurityRole { get; set; }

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

    /// <summary>Instance that claimed the job (PostgreSQL queue only; null on the file backend).</summary>
    public string? ClaimedBy { get; set; }
    public string? Error { get; set; }
    public List<string> Warnings { get; set; } = new();

    /// <summary>Set when the job was created by a schedule.</summary>
    public string? ScheduleId { get; set; }
    public List<string> NotifyEmails { get; set; } = new();
    public List<string> NotifyWeCom { get; set; } = new();
    /// <summary>Tenant notification subscription ids captured from the schedule when the job was created.</summary>
    public List<string> NotifySubscriptionIds { get; set; } = new();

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

/// <summary>
/// A tenant's render job history. Persistence goes through <see cref="IJobRepository"/>
/// (<c>jobs.json</c> by default, PostgreSQL when <c>Storage:Provider=postgres</c>); the
/// repository is consulted on every read so a job queued by another instance is visible.
/// </summary>
public sealed class JobStore
{
    private const int MaxJobs = 200;

    private readonly IJobRepository _repository;

    /// <summary>JSON-backed history under <paramref name="dataDir"/> (default backend).</summary>
    public JobStore(string dataDir) : this(new JsonJobRepository(dataDir))
    {
    }

    public JobStore(IJobRepository repository) => _repository = repository;

    public IReadOnlyList<RenderJob> List(int limit = 50) =>
        _repository.Load()
            .OrderByDescending(job => job.CreatedAt)
            .Take(Math.Clamp(limit, 1, MaxJobs))
            .ToList();

    public RenderJob? Get(string id) => _repository.Get(id);

    public void Add(RenderJob job) => _repository.Save(job);

    public bool Update(string id, Action<RenderJob> mutate)
    {
        var job = _repository.Get(id);
        if (job is null) return false;
        mutate(job);
        _repository.Save(job);
        return true;
    }

    public int RemoveOlderThan(DateTime cutoff) => _repository.DeleteFinishedBefore(cutoff);
}
