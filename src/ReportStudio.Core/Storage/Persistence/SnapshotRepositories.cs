using System.IO.Compression;
using System.Text;
using System.Text.Json;
using ReportStudio.Models;
using ReportStudio.Tenancy;

namespace ReportStudio.Storage.Persistence;

/// <summary>Persistence for one tenant's report snapshots (period-keyed metric/table captures).</summary>
public interface ISnapshotRepository
{
    IReadOnlyList<SnapshotIndexEntry> List(string? templateId);

    ReportSnapshot? Get(string id);

    void Save(ReportSnapshot snapshot);

    /// <summary>Drops snapshots beyond the per-template limit or outside the retention window.</summary>
    int Trim(int keepPerTemplate, int keepMonths);
}

/// <summary>
/// Snapshots as gzip JSON files plus a small <c>index.json</c> for period lookups — the
/// default backend, unchanged from the pre-tenancy layout.
/// </summary>
public sealed class JsonSnapshotRepository : ISnapshotRepository
{
    private readonly object _gate = new();
    private readonly string _root;
    private readonly string _indexPath;

    public JsonSnapshotRepository(string dataDir)
    {
        _root = Path.Combine(dataDir, "snapshots");
        _indexPath = Path.Combine(_root, "index.json");
    }

    public IReadOnlyList<SnapshotIndexEntry> List(string? templateId)
    {
        lock (_gate)
        {
            return ReadIndex()
                .Where(e => templateId is null || string.Equals(e.TemplateId, templateId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(e => e.CreatedAt)
                .ToList();
        }
    }

    public ReportSnapshot? Get(string id)
    {
        SnapshotIndexEntry? entry;
        lock (_gate)
            entry = ReadIndex().FirstOrDefault(e => string.Equals(e.Id, id, StringComparison.OrdinalIgnoreCase));
        if (entry is null) return null;

        var path = PathFor(entry);
        if (!File.Exists(path)) return null;

        try
        {
            using var file = File.OpenRead(path);
            using var gzip = new GZipStream(file, CompressionMode.Decompress);
            using var reader = new StreamReader(gzip, Encoding.UTF8);
            var snapshot = JsonSerializer.Deserialize<ReportSnapshot>(reader.ReadToEnd(), Json.Options);
            if (snapshot is null) return null;
            SnapshotNormalizer.Normalize(snapshot);
            return snapshot;
        }
        catch (Exception)
        {
            return null; // A corrupt snapshot must not break rendering.
        }
    }

    public void Save(ReportSnapshot snapshot)
    {
        SnapshotNormalizer.Prepare(snapshot);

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
            var index = ReadIndex();
            index.RemoveAll(e => string.Equals(e.Id, snapshot.Id, StringComparison.OrdinalIgnoreCase));
            index.Add(SnapshotNormalizer.ToEntry(snapshot));
            SaveIndexLocked(index);
        }
    }

    public int Trim(int keepPerTemplate, int keepMonths)
    {
        var removed = 0;
        lock (_gate)
        {
            var index = ReadIndex();
            var cutoff = DateTime.Now.AddMonths(-Math.Max(keepMonths, 1));
            var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var group in index.GroupBy(e => e.TemplateId, StringComparer.OrdinalIgnoreCase))
                foreach (var entry in group.OrderByDescending(e => e.CreatedAt).Take(Math.Max(keepPerTemplate, 1)))
                    keep.Add(entry.Id);

            foreach (var entry in index.Where(e => !keep.Contains(e.Id) || e.CreatedAt < cutoff).ToList())
            {
                try
                {
                    var path = PathFor(entry);
                    if (File.Exists(path)) File.Delete(path);
                }
                catch
                {
                    continue; // Keep the entry when the file cannot be deleted yet.
                }
                index.Remove(entry);
                removed++;
            }

            if (removed > 0) SaveIndexLocked(index);
        }
        return removed;
    }

    private List<SnapshotIndexEntry> ReadIndex() =>
        Json.Read<List<SnapshotIndexEntry>>(_indexPath) ?? new List<SnapshotIndexEntry>();

    private void SaveIndexLocked(List<SnapshotIndexEntry> index)
    {
        Directory.CreateDirectory(_root);
        Json.Write(_indexPath, index);
    }

    private string PathFor(SnapshotIndexEntry entry) =>
        Path.Combine(_root, SafeFolder(entry.TemplateId), entry.Id + ".json.gz");

    private static string SafeFolder(string templateId)
    {
        var text = string.IsNullOrWhiteSpace(templateId) ? "_" : templateId.Trim();
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
            sb.Append(char.IsLetterOrDigit(ch) || ch is '_' or '-' ? ch : '_');
        return sb.ToString();
    }
}

/// <summary>Shared snapshot plumbing: default id/timestamps, index entry and JSON round-trip fixes.</summary>
public static class SnapshotNormalizer
{
    public static void Prepare(ReportSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(snapshot.Id))
            snapshot.Id = $"snap_{DateTime.Now:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}";
        if (snapshot.CreatedAt == default) snapshot.CreatedAt = DateTime.Now;
        snapshot.Period ??= new PeriodInfo();
        snapshot.Period.Normalize();
    }

    public static SnapshotIndexEntry ToEntry(ReportSnapshot snapshot) => new()
    {
        Id = snapshot.Id,
        TemplateId = snapshot.TemplateId,
        TemplateName = snapshot.TemplateName,
        PeriodKey = snapshot.Period.Key,
        PeriodStart = snapshot.Period.Start,
        PeriodEnd = snapshot.Period.End,
        Granularity = snapshot.Period.Granularity,
        CreatedAt = snapshot.CreatedAt,
        JobId = snapshot.JobId,
        RowSecurityRole = snapshot.RowSecurityRole
    };

    public static void Normalize(ReportSnapshot snapshot)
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
            DateTime.TryParse(text, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.None, out var date))
            return date;
        if (string.Equals(columnType, "Bool", StringComparison.OrdinalIgnoreCase) && bool.TryParse(text, out var flag))
            return flag;
        if (string.Equals(columnType, "Number", StringComparison.OrdinalIgnoreCase) &&
            double.TryParse(text, System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out var number))
            return number;
        return text;
    }
}
