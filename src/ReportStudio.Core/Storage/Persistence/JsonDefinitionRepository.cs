using System.Text.Json.Nodes;
using ReportStudio.Models;

namespace ReportStudio.Storage.Persistence;

/// <summary>
/// Definitions persisted as one JSON array per kind (<c>datasources.json</c>, <c>metrics.json</c>,
/// <c>tables.json</c>, <c>templates.json</c>, <c>dashboards.json</c>) — the default, single-instance
/// backend. Files keep the historical layout plus a <c>version</c> / <c>updatedAt</c> field per item.
/// </summary>
public sealed class JsonDefinitionRepository : IDefinitionRepository
{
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

    private string FileFor(DefinitionKind kind) => Path.Combine(_dataDir, FileNameFor(kind));

    private List<DefinitionDocument> LoadKind(DefinitionKind kind)
    {
        var documents = new List<DefinitionDocument>();
        foreach (var node in ReadObjects(kind))
        {
            var id = ReadString(node, "id");
            if (string.IsNullOrWhiteSpace(id)) continue;
            documents.Add(new DefinitionDocument(
                kind,
                id.Trim(),
                ReadString(node, "name"),
                ReadString(node, "project"),
                ReadInt(node, "version"),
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
}
