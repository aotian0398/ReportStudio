using ReportStudio.Tenancy;

namespace ReportStudio.Storage.Persistence;

/// <summary>Persistence for one tenant's render job history.</summary>
public interface IJobRepository
{
    IReadOnlyList<RenderJob> Load();

    RenderJob? Get(string id);

    /// <summary>Inserts or updates one job (keyed by tenant + id).</summary>
    void Save(RenderJob job);

    void SaveAll(IReadOnlyList<RenderJob> jobs);

    /// <summary>Deletes finished jobs created before the cutoff; returns the number removed.</summary>
    int DeleteFinishedBefore(DateTime cutoff);
}

/// <summary>
/// Render jobs as <c>jobs.json</c> next to the tenant's data — the default backend.
/// The file is re-read on every call so a stale in-memory copy can never hide a job
/// another instance queued.
/// </summary>
public sealed class JsonJobRepository : IJobRepository
{
    public const int MaxJobs = 200;

    private readonly string _path;

    public JsonJobRepository(string dataDir) => _path = Path.Combine(dataDir, "jobs.json");

    public string FilePath => _path;

    public IReadOnlyList<RenderJob> Load() => Json.Read<List<RenderJob>>(_path) ?? new List<RenderJob>();

    public RenderJob? Get(string id) =>
        Load().FirstOrDefault(job => string.Equals(job.Id, id, StringComparison.OrdinalIgnoreCase));

    public void Save(RenderJob job)
    {
        var jobs = Load().ToList();
        var index = jobs.FindIndex(item => string.Equals(item.Id, job.Id, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) jobs[index] = job;
        else jobs.Insert(0, job);
        if (jobs.Count > MaxJobs) jobs.RemoveRange(MaxJobs, jobs.Count - MaxJobs);
        Write(jobs);
    }

    public void SaveAll(IReadOnlyList<RenderJob> jobs) => Write(jobs.OrderByDescending(j => j.CreatedAt).ToList());

    public int DeleteFinishedBefore(DateTime cutoff)
    {
        var jobs = Load().ToList();
        var removed = jobs.RemoveAll(job => job.CreatedAt < cutoff && job.IsFinished);
        if (removed > 0) Write(jobs);
        return removed;
    }

    private void Write(List<RenderJob> jobs)
    {
        try { Json.Write(_path, jobs); }
        catch { /* history is best-effort; never fail a render over it */ }
    }
}
