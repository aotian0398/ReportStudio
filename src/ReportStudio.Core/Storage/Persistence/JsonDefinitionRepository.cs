using System.Text.Json;
using System.Text.Json.Nodes;
using ReportStudio.Models;

namespace ReportStudio.Storage.Persistence;

/// <summary>
/// Definitions persisted as one JSON array per kind (<c>datasources.json</c>, <c>metrics.json</c>,
/// <c>tables.json</c>, <c>templates.json</c>, <c>dashboards.json</c>) — the default, single-instance
/// backend. Files keep the historical layout plus a <c>version</c> / <c>schemaVersion</c> /
/// <c>updatedAt</c> field per item. Version history and the audit log live next to them in
/// <c>definition-history.json</c> and <c>audit-log.json</c>.
/// </summary>
public sealed class JsonDefinitionRepository : IDefinitionRepository
{
    private const int MaxHistoryPerDefinition = 50;
    private const int MaxAuditEntries = 5000;

    private static readonly DefinitionKind[] Kinds = Enum.GetValues<DefinitionKind>();

    private readonly string _dataDir;

    public JsonDefinitionRepository(string dataDir) => _dataDir = dataDir;

    public static string FileNameFor(DefinitionKind kind) => kind switch
    {
        DefinitionKind.DataSource => "datasources.json",
        DefinitionKind.Metric => "metrics.json",
        DefinitionKind.Table => "tables.json",
        DefinitionKind.TableLayout => "table-layouts.json",
        DefinitionKind.Template => "templates.json",
        DefinitionKind.Dashboard => "dashboards.json",
        DefinitionKind.Project => "projects.json",
        DefinitionKind.Parameter => "parameters.json",
        DefinitionKind.Schedule => "schedules.json",
        DefinitionKind.Alert => "alerts.json",
        DefinitionKind.MetricSnapshotSchedule => "metric-snapshot-schedules.json",
        DefinitionKind.DatabaseConnection => "connections.json",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
    };

    public IReadOnlyList<DefinitionDocument> LoadAll()
    {
        var documents = new List<DefinitionDocument>();
        foreach (var kind in Kinds) documents.AddRange(LoadKind(kind));
        return documents;
    }

    public void Save(DefinitionDocument document)
    {
        var objects = ReadObjects(document.Kind);
        var node = document.ToJsonObject();
        var index = objects.FindIndex(item => string.Equals(ReadString(item, "id"), document.Id, StringComparison.OrdinalIgnoreCase));
        if (index >= 0) objects[index] = node;
        else objects.Add(node);
        WriteObjects(document.Kind, objects);
    }

    public void Delete(DefinitionKind kind, string id)
    {
        var objects = ReadObjects(kind);
        var removed = objects.RemoveAll(item =>
            string.Equals(ReadString(item, "id"), id, StringComparison.OrdinalIgnoreCase));
        if (removed > 0) WriteObjects(kind, objects);
    }

    public void SaveAll(IReadOnlyList<DefinitionDocument> documents)
    {
        foreach (var group in documents.GroupBy(document => document.Kind))
        {
            var objects = ReadObjects(group.Key);
            foreach (var document in group)
            {
                var node = document.ToJsonObject();
                var index = objects.FindIndex(item =>
                    string.Equals(ReadString(item, "id"), document.Id, StringComparison.OrdinalIgnoreCase));
                if (index >= 0) objects[index] = node;
                else objects.Add(node);
            }
            WriteObjects(group.Key, objects);
        }
    }

    // ---------------------------------------------------------------- governance

    private string HistoryFile => Path.Combine(_dataDir, "definition-history.json");
    private string AuditFile => Path.Combine(_dataDir, "audit-log.json");

    public IReadOnlyList<DefinitionHistoryEntry> LoadHistory(DefinitionKind kind, string id)
    {
        var entries = ReadHistory();
        return entries
            .Where(entry => ParseKind(entry.Kind) == kind &&
                            string.Equals(entry.Id, id, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(entry => entry.Version)
            .Select(ToHistoryEntry)
            .ToList();
    }

    public void AppendHistory(DefinitionHistoryEntry entry)
    {
        var entries = ReadHistory();
        entries.RemoveAll(item => ParseKind(item.Kind) == entry.Kind &&
                                  string.Equals(item.Id, entry.Id, StringComparison.OrdinalIgnoreCase) &&
                                  item.Version == entry.Version);
        entries.Add(new HistoryFileEntry
        {
            Kind = entry.Kind.ToString(),
            Id = entry.Id,
            Version = entry.Version,
            SavedAt = entry.SavedAt,
            Actor = entry.Actor,
            Action = entry.Action,
            Body = entry.Body.DeepClone()
        });

        // Keep the newest versions per definition; older snapshots fall off the tail.
        var keep = new HashSet<HistoryFileEntry>();
        foreach (var group in entries.GroupBy(item => (Kind: item.Kind, Id: item.Id.ToLowerInvariant())))
        {
            foreach (var item in group.OrderByDescending(item => item.Version).Take(MaxHistoryPerDefinition))
                keep.Add(item);
        }
        entries = entries.Where(keep.Contains).ToList();
        Json.Write(HistoryFile, entries);
    }

    public IReadOnlyList<AuditEntry> LoadAudit(int limit)
    {
        var entries = ReadAudit();
        return entries
            .OrderByDescending(entry => entry.At)
            .ThenByDescending(entry => entry.Id, StringComparer.Ordinal)
            .Take(Math.Max(1, limit))
            .Select(ToAuditEntry)
            .ToList();
    }

    public void AppendAudit(AuditEntry entry)
    {
        var entries = ReadAudit();
        entries.Add(new AuditFileEntry
        {
            Id = entry.Id,
            At = entry.At,
            Actor = entry.Actor,
            ActorRole = entry.ActorRole,
            Action = entry.Action,
            Kind = entry.Kind?.ToString(),
            EntityId = entry.EntityId,
            EntityName = entry.EntityName,
            Project = entry.Project,
            Changes = entry.Changes.Select(change => change with { }).ToList()
        });
        if (entries.Count > MaxAuditEntries)
        {
            entries = entries
                .OrderByDescending(item => item.At)
                .ThenByDescending(item => item.Id, StringComparer.Ordinal)
                .Take(MaxAuditEntries)
                .OrderBy(item => item.At)
                .ToList();
        }
        Json.Write(AuditFile, entries);
    }

    // ---------------------------------------------------------------- internals

    private string FileFor(DefinitionKind kind) => Path.Combine(_dataDir, FileNameFor(kind));

    private List<DefinitionDocument> LoadKind(DefinitionKind kind)
    {
        var documents = new List<DefinitionDocument>();
        foreach (var node in ReadObjects(kind))
        {
            var id = ReadString(node, "id");
            if (string.IsNullOrWhiteSpace(id)) continue;
            var schemaVersion = ReadInt(node, "schemaVersion");
            documents.Add(new DefinitionDocument(
                kind,
                id.Trim(),
                ReadString(node, "name"),
                ReadString(node, "project"),
                ReadInt(node, "version"),
                schemaVersion < DefinitionSchema.InitialVersion ? DefinitionSchema.InitialVersion : schemaVersion,
                ReadDate(node, "updatedAt") ?? ReadDate(node, "uploadedAt") ?? DateTime.Now,
                node));
        }
        return documents;
    }

    private List<JsonObject> ReadObjects(DefinitionKind kind)
    {
        var path = FileFor(kind);
        if (!File.Exists(path)) return new List<JsonObject>();
        try
        {
            var array = JsonNode.Parse(File.ReadAllText(path)) as JsonArray;
            if (array is null) return new List<JsonObject>();
            return array.OfType<JsonObject>().ToList();
        }
        catch (Exception)
        {
            // A corrupt file must not take the whole tenant offline; treat it as empty.
            return new List<JsonObject>();
        }
    }

    private void WriteObjects(DefinitionKind kind, List<JsonObject> objects)
    {
        Directory.CreateDirectory(_dataDir);
        Json.Write(FileFor(kind), objects);
    }

    private List<HistoryFileEntry> ReadHistory()
    {
        if (!File.Exists(HistoryFile)) return new List<HistoryFileEntry>();
        try
        {
            return JsonSerializer.Deserialize<List<HistoryFileEntry>>(File.ReadAllText(HistoryFile), Json.Options)
                   ?? new List<HistoryFileEntry>();
        }
        catch (JsonException)
        {
            return new List<HistoryFileEntry>();
        }
    }

    private List<AuditFileEntry> ReadAudit()
    {
        if (!File.Exists(AuditFile)) return new List<AuditFileEntry>();
        try
        {
            return JsonSerializer.Deserialize<List<AuditFileEntry>>(File.ReadAllText(AuditFile), Json.Options)
                   ?? new List<AuditFileEntry>();
        }
        catch (JsonException)
        {
            return new List<AuditFileEntry>();
        }
    }

    private static DefinitionKind? ParseKind(string? kind) =>
        Enum.TryParse<DefinitionKind>(kind, ignoreCase: true, out var parsed) ? parsed : null;

    private static DefinitionHistoryEntry ToHistoryEntry(HistoryFileEntry entry) =>
        new(ParseKind(entry.Kind) ?? DefinitionKind.Metric,
            entry.Id,
            entry.Version,
            entry.SavedAt,
            entry.Actor,
            entry.Action,
            entry.Body ?? new JsonObject());

    private static AuditEntry ToAuditEntry(AuditFileEntry entry) =>
        new(entry.Id,
            entry.At,
            entry.Actor,
            entry.ActorRole,
            entry.Action,
            ParseKind(entry.Kind),
            entry.EntityId,
            entry.EntityName,
            entry.Project,
            entry.Changes ?? new List<AuditChange>());

    private static string ReadString(JsonObject node, string name) =>
        node.TryGetPropertyValue(name, out var value) && value is not null
            ? value.GetValueKind() == System.Text.Json.JsonValueKind.String ? value.GetValue<string>() : value.ToString()
            : "";

    private static int ReadInt(JsonObject node, string name)
    {
        if (!node.TryGetPropertyValue(name, out var value) || value is null) return 0;
        if (value.GetValueKind() == System.Text.Json.JsonValueKind.Number && value.AsValue().TryGetValue<int>(out var number))
            return number;
        return int.TryParse(value.ToString(), out var parsed) ? parsed : 0;
    }

    private static DateTime? ReadDate(JsonObject node, string name)
    {
        if (!node.TryGetPropertyValue(name, out var value) || value is null) return null;
        if (value.GetValueKind() == System.Text.Json.JsonValueKind.String &&
            DateTime.TryParse(value.GetValue<string>(), out var parsed))
            return parsed;
        return null;
    }

    private sealed class HistoryFileEntry
    {
        public string Kind { get; set; } = "";
        public string Id { get; set; } = "";
        public int Version { get; set; }
        public DateTime SavedAt { get; set; }
        public string? Actor { get; set; }
        public string Action { get; set; } = "";
        public JsonNode? Body { get; set; }
    }

    private sealed class AuditFileEntry
    {
        public string Id { get; set; } = "";
        public DateTime At { get; set; }
        public string? Actor { get; set; }
        public string? ActorRole { get; set; }
        public string Action { get; set; } = "";
        public string? Kind { get; set; }
        public string? EntityId { get; set; }
        public string? EntityName { get; set; }
        public string? Project { get; set; }
        public List<AuditChange>? Changes { get; set; }
    }
}
