using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ReportStudio.Models;
using ReportStudio.Tenancy;

namespace ReportStudio.Storage.Persistence;

/// <summary>Persistence for one tenant's metric snapshots (project-scoped metric captures).</summary>
public interface IMetricSnapshotRepository
{
    IReadOnlyList<MetricSnapshotEntry> List(string? project = null, string? metricId = null,
        DateTime? from = null, DateTime? to = null);

    MetricSnapshot? Get(string id);

    void Save(MetricSnapshot snapshot);

    bool Delete(string id);
}

/// <summary>
/// Metric snapshots as gzip JSON files plus a small <c>index.json</c> — the default backend.
/// Mirrors the report snapshot repository, but keyed by project and business date rather than
/// template and reporting period.
/// </summary>
public sealed class JsonMetricSnapshotRepository : IMetricSnapshotRepository
{
    private readonly object _gate = new();
    private readonly string _root;
    private readonly string _indexPath;

    public JsonMetricSnapshotRepository(string dataDir)
    {
        _root = Path.Combine(dataDir, "metric-snapshots");
        _indexPath = Path.Combine(_root, "index.json");
    }

    public IReadOnlyList<MetricSnapshotEntry> List(string? project = null, string? metricId = null,
        DateTime? from = null, DateTime? to = null)
    {
        lock (_gate)
        {
            return Filter(ReadIndex(), project, metricId, from, to);
        }
    }

    public MetricSnapshot? Get(string id)
    {
        lock (_gate)
        {
            var entry = ReadIndex().FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
            if (entry is null) return null;

            var path = Path.Combine(_root, entry.Id + ".json.gz");
            if (!File.Exists(path)) return null;

            try
            {
                using var file = File.OpenRead(path);
                using var gzip = new GZipStream(file, CompressionMode.Decompress);
                using var reader = new StreamReader(gzip, Encoding.UTF8);
                var snapshot = JsonSerializer.Deserialize<MetricSnapshot>(reader.ReadToEnd(), Json.Options);
                if (snapshot is null) return null;
                MetricSnapshotNormalizer.Normalize(snapshot);
                return snapshot;
            }
            catch (Exception)
            {
                return null; // A corrupt snapshot must not break history or the API.
            }
        }
    }

    public void Save(MetricSnapshot snapshot)
    {
        MetricSnapshotNormalizer.Prepare(snapshot);

        lock (_gate)
        {
            Directory.CreateDirectory(_root);
            var path = Path.Combine(_root, snapshot.Id + ".json.gz");
            var temp = path + ".tmp";

            var json = JsonSerializer.Serialize(snapshot, Json.Options);
            using (var file = File.Create(temp))
            using (var gzip = new GZipStream(file, CompressionLevel.Optimal))
            using (var writer = new StreamWriter(gzip, new UTF8Encoding(false)))
            {
                writer.Write(json);
            }
            File.Move(temp, path, true);

            var index = ReadIndex();
            index.RemoveAll(e => string.Equals(e.Id, snapshot.Id, StringComparison.OrdinalIgnoreCase));
            index.Add(MetricSnapshotNormalizer.ToEntry(snapshot));
            SaveIndexLocked(index);
        }
    }

    public bool Delete(string id)
    {
        lock (_gate)
        {
            var index = ReadIndex();
            var entry = index.FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
            if (entry is null) return false;

            var path = Path.Combine(_root, entry.Id + ".json.gz");
            try
            {
                if (File.Exists(path)) File.Delete(path);
            }
            catch (Exception)
            {
                return false; // Keep the index entry when the file cannot be deleted yet.
            }

            index.Remove(entry);
            SaveIndexLocked(index);
            return true;
        }
    }

    internal static List<MetricSnapshotEntry> Filter(IEnumerable<MetricSnapshotEntry> entries, string? project,
        string? metricId, DateTime? from, DateTime? to)
    {
        var projectText = (project ?? "").Trim();
        var metricText = (metricId ?? "").Trim();
        var start = from?.Date;
        var end = to?.Date;

        return entries
            .Where(entry => projectText.Length == 0 ||
                            string.Equals(ProjectDefaults.Normalize(entry.Project), ProjectDefaults.Normalize(projectText),
                                StringComparison.OrdinalIgnoreCase))
            .Where(entry => metricText.Length == 0 ||
                            entry.MetricIds.Any(id => string.Equals(id, metricText, StringComparison.OrdinalIgnoreCase)))
            .Where(entry => start is null || entry.AsOf.Date >= start.Value)
            .Where(entry => end is null || entry.AsOf.Date <= end.Value)
            .OrderByDescending(entry => entry.AsOf)
            .ThenByDescending(entry => entry.CreatedAt)
            .ToList();
    }

    private List<MetricSnapshotEntry> ReadIndex() =>
        Json.Read<List<MetricSnapshotEntry>>(_indexPath) ?? new List<MetricSnapshotEntry>();

    private void SaveIndexLocked(List<MetricSnapshotEntry> index) => Json.Write(_indexPath, index);
}

/// <summary>Shared plumbing for metric snapshots: ids, index entries and JSON round-trip fixes.</summary>
public static class MetricSnapshotNormalizer
{
    public static void Prepare(MetricSnapshot snapshot)
    {
        snapshot.Project = ProjectDefaults.Normalize(snapshot.Project);
        if (string.IsNullOrWhiteSpace(snapshot.Id))
            snapshot.Id = $"msnap_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}";
        if (snapshot.CreatedAt == default) snapshot.CreatedAt = DateTime.Now;
        if (snapshot.AsOf == default) snapshot.AsOf = snapshot.CreatedAt.Date;
        snapshot.AsOf = snapshot.AsOf.Date;
        if (string.IsNullOrWhiteSpace(snapshot.Name))
            snapshot.Name = $"{snapshot.AsOf:yyyy-MM-dd} 指标快照";
        snapshot.Name = snapshot.Name.Trim();
        snapshot.Note = string.IsNullOrWhiteSpace(snapshot.Note) ? null : snapshot.Note.Trim();
        snapshot.Source = string.Equals(snapshot.Source, "schedule", StringComparison.OrdinalIgnoreCase)
            ? "schedule"
            : "manual";
        snapshot.Metrics ??= new Dictionary<string, MetricSnapshotValue>(StringComparer.OrdinalIgnoreCase);
        snapshot.Params ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        snapshot.Metrics = new Dictionary<string, MetricSnapshotValue>(snapshot.Metrics, StringComparer.OrdinalIgnoreCase);
        snapshot.Params = new Dictionary<string, string>(snapshot.Params, StringComparer.OrdinalIgnoreCase);

        foreach (var (id, value) in snapshot.Metrics)
        {
            value.MetricId = string.IsNullOrWhiteSpace(value.MetricId) ? id : value.MetricId;
            value.Name ??= "";
            value.Display ??= "";
            value.Format ??= "";
            if (!string.IsNullOrWhiteSpace(value.Error))
            {
                value.Value = null;
                value.Series = null;
                value.IsSeries = false;
            }
        }
    }

    public static MetricSnapshotEntry ToEntry(MetricSnapshot snapshot)
    {
        var ids = snapshot.Metrics.Keys.OrderBy(id => id, StringComparer.OrdinalIgnoreCase).ToList();
        return new MetricSnapshotEntry
        {
            Id = snapshot.Id,
            Project = snapshot.Project,
            Name = snapshot.Name,
            Note = snapshot.Note,
            AsOf = snapshot.AsOf.Date,
            CreatedAt = snapshot.CreatedAt,
            Source = snapshot.Source,
            ScheduleId = snapshot.ScheduleId,
            ScheduleName = snapshot.ScheduleName,
            RowSecurityRole = snapshot.RowSecurityRole,
            MetricIds = ids,
            MetricCount = ids.Count,
            ErrorCount = snapshot.Metrics.Values.Count(value => !string.IsNullOrWhiteSpace(value.Error))
        };
    }

    public static void Normalize(MetricSnapshot snapshot)
    {
        snapshot.Metrics = new Dictionary<string, MetricSnapshotValue>(snapshot.Metrics ?? new(), StringComparer.OrdinalIgnoreCase);
        snapshot.Params = new Dictionary<string, string>(snapshot.Params ?? new(), StringComparer.OrdinalIgnoreCase);
        snapshot.AsOf = snapshot.AsOf.Date;
        snapshot.Project = ProjectDefaults.Normalize(snapshot.Project);
        foreach (var value in snapshot.Metrics.Values)
            value.Value = Unwrap(value.Value);
    }

    private static object? Unwrap(object? value)
    {
        if (value is not JsonElement element) return value;

        return element.ValueKind switch
        {
            JsonValueKind.Number => element.GetDouble(),
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String => element.GetString(),
            _ => element.ToString()
        };
    }
}
