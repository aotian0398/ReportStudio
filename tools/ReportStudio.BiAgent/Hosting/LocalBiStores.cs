using ReportStudio.Storage;

namespace ReportStudio.BiAgent;

/// <summary>Local JSON-file run store: one <c>{runId}.json</c> per run under <c>state/runs</c>.</summary>
public sealed class FileBiRunStore : IBiRunStore
{
    private readonly string _runsDir;
    private readonly object _writeLock = new();

    public FileBiRunStore(string runsDir)
    {
        _runsDir = Path.GetFullPath(runsDir);
        Directory.CreateDirectory(_runsDir);
    }

    public string RunsDirectory => _runsDir;

    public IReadOnlyList<BiRunRecord> Load()
    {
        var runs = new List<BiRunRecord>();
        if (!System.IO.Directory.Exists(_runsDir)) return runs;
        foreach (var file in System.IO.Directory.EnumerateFiles(_runsDir, "*.json"))
        {
            try
            {
                var record = Json.Read<BiRunRecord>(file);
                if (record is null || string.IsNullOrWhiteSpace(record.Id)) continue;
                if (!BiRunStatus.IsTerminal(record.Status))
                {
                    // The previous process stopped mid-run; in-flight runs cannot be resumed locally.
                    record.Status = BiRunStatus.Failed;
                    record.Error = "工作区服务重启，运行已中断。请重新发起任务。";
                    record.FinishedAt = DateTime.Now;
                    record.UpdatedAt = DateTime.Now;
                    try { Json.Write(file, record); } catch { /* best effort */ }
                }
                runs.Add(record);
            }
            catch
            {
                // A corrupt run file must not block startup.
            }
        }
        return runs;
    }

    public void Save(BiRunRecord record)
    {
        try
        {
            lock (_writeLock)
            {
                var path = Path.Combine(_runsDir, record.Id + ".json");
                var tmp = path + ".tmp";
                File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(record, Json.Options));
                File.Move(tmp, path, true);
            }
        }
        catch
        {
            // Run persistence is best-effort locally.
        }
    }
}

/// <summary>Local sessions file store: rewrites <c>state/sessions.json</c> on every save.</summary>
public sealed class FileBiSessionStore : IBiSessionStore
{
    private readonly string _path;

    public FileBiSessionStore(string sessionsPath) => _path = Path.GetFullPath(sessionsPath);

    public string FilePath => _path;

    public IReadOnlyList<BiSession> Load()
    {
        try
        {
            return Json.Read<List<BiSession>>(_path) ?? new List<BiSession>();
        }
        catch
        {
            return new List<BiSession>();
        }
    }

    public void Save(IReadOnlyList<BiSession> sessions)
    {
        try { Json.Write(_path, sessions); }
        catch { /* session persistence is best-effort */ }
    }
}
