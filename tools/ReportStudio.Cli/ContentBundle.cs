using System.Text.Json;
using ReportStudio.Models;

namespace ReportStudio.Cli;

/// <summary>
/// Content-as-code bundle: parameters, connections, datasources, metrics, tables, table layouts,
/// dashboards, alerts and schedules loaded from one JSON file or a directory tree. Directory
/// layouts can combine a <c>content.json</c> manifest with per-kind subfolders
/// (<c>datasources/*.json</c>, <c>metrics/*.json</c>, …) whose files hold one definition, an array
/// of definitions, or <c>{ "kind": "metric", ... }</c> single-definition documents.
/// </summary>
public sealed class ContentBundle
{
    public string? Name { get; set; }
    public string? Description { get; set; }
    public string SourcePath { get; set; } = "";
    public List<ParameterDefinition> Parameters { get; set; } = new();
    public List<DatabaseConnection> Connections { get; set; } = new();
    public List<DataSourceDefinition> Datasources { get; set; } = new();
    public List<MetricDefinition> Metrics { get; set; } = new();
    public List<TableDefinition> Tables { get; set; } = new();
    public List<ReportTableLayout> TableLayouts { get; set; } = new();
    public List<DashboardDefinition> Dashboards { get; set; } = new();
    public List<AlertDefinition> Alerts { get; set; } = new();
    public List<ScheduleDefinition> Schedules { get; set; } = new();

    /// <summary>Source file per <c>kind|id</c> (for validation messages).</summary>
    public Dictionary<string, string> SourceFiles { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true
    };

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        CommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly Dictionary<string, string> FolderKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["parameters"] = "parameter",
        ["connections"] = "connection",
        ["datasources"] = "datasource",
        ["metrics"] = "metric",
        ["tables"] = "table",
        ["table-layouts"] = "tableLayout",
        ["tablelayouts"] = "tableLayout",
        ["dashboards"] = "dashboard",
        ["alerts"] = "alert",
        ["schedules"] = "schedule"
    };

    private static readonly Dictionary<string, string> SectionKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["parameters"] = "parameter",
        ["connections"] = "connection",
        ["datasources"] = "datasource",
        ["metrics"] = "metric",
        ["tables"] = "table",
        ["tableLayouts"] = "tableLayout",
        ["table-layouts"] = "tableLayout",
        ["dashboards"] = "dashboard",
        ["alerts"] = "alert",
        ["schedules"] = "schedule"
    };

    private static readonly Dictionary<string, string> DefinitionKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        ["parameter"] = "parameter",
        ["connection"] = "connection",
        ["databaseconnection"] = "connection",
        ["datasource"] = "datasource",
        ["metric"] = "metric",
        ["table"] = "table",
        ["tablelayout"] = "tableLayout",
        ["table-layout"] = "tableLayout",
        ["dashboard"] = "dashboard",
        ["report"] = "dashboard",
        ["alert"] = "alert",
        ["schedule"] = "schedule"
    };

    public static ContentBundle Load(string path)
    {
        var full = Path.GetFullPath(path);
        if (Directory.Exists(full)) return LoadDirectory(full);
        if (File.Exists(full)) return LoadBundleFile(full);
        throw new FileNotFoundException($"内容包不存在：{path}", path);
    }

    private static ContentBundle LoadBundleFile(string file)
    {
        var bundle = new ContentBundle { SourcePath = Path.GetDirectoryName(file) ?? "" };
        using var document = JsonDocument.Parse(File.ReadAllText(file), DocumentOptions);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"内容包必须是 JSON 对象：{file}");

        var hasSection = false;
        foreach (var property in root.EnumerateObject())
        {
            if (!SectionKinds.TryGetValue(property.Name, out var kind)) continue;
            if (property.Value.ValueKind != JsonValueKind.Array)
                throw new InvalidDataException($"内容包字段「{property.Name}」必须是数组：{file}");
            hasSection = true;
            foreach (var item in property.Value.EnumerateArray())
                AddElement(bundle, kind, file, item);
        }

        if (!hasSection)
        {
            // Single-definition document identified by its "kind" property.
            if (!TryKindOf(root, out var kind))
                throw new InvalidDataException($"内容包缺少已知的定义分组（datasources / metrics / tables / dashboards …）：{file}");
            AddElement(bundle, kind, file, root);
        }

        FillMetadata(bundle, root, file);
        return bundle;
    }

    private static ContentBundle LoadDirectory(string directory)
    {
        var bundle = new ContentBundle { SourcePath = directory };
        var manifest = Path.Combine(directory, "content.json");
        if (File.Exists(manifest))
        {
            var loaded = LoadBundleFile(manifest);
            Merge(bundle, loaded);
        }

        var files = Directory.EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly)
            .Where(file => !string.Equals(Path.GetFileName(file), "content.json", StringComparison.OrdinalIgnoreCase))
            .OrderBy(file => file, StringComparer.OrdinalIgnoreCase)
            .ToList();
        foreach (var file in files)
        {
            using var document = JsonDocument.Parse(File.ReadAllText(file), DocumentOptions);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && TryKindOf(root, out var kind))
            {
                if (root.TryGetProperty("kind", out _)) AddElement(bundle, kind, file, root);
            }
        }

        foreach (var sub in Directory.EnumerateDirectories(directory).OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
        {
            var folder = Path.GetFileName(sub);
            if (!FolderKinds.TryGetValue(folder, out var kind)) continue;
            foreach (var file in Directory.EnumerateFiles(sub, "*.json", SearchOption.AllDirectories)
                         .OrderBy(name => name, StringComparer.OrdinalIgnoreCase))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(file), DocumentOptions);
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in root.EnumerateArray()) AddElement(bundle, kind, file, item);
                }
                else if (root.ValueKind == JsonValueKind.Object)
                {
                    AddElement(bundle, kind, file, root);
                }
            }
        }

        return bundle;
    }

    private static void Merge(ContentBundle target, ContentBundle source)
    {
        target.Parameters.AddRange(source.Parameters);
        target.Connections.AddRange(source.Connections);
        target.Datasources.AddRange(source.Datasources);
        target.Metrics.AddRange(source.Metrics);
        target.Tables.AddRange(source.Tables);
        target.TableLayouts.AddRange(source.TableLayouts);
        target.Dashboards.AddRange(source.Dashboards);
        target.Alerts.AddRange(source.Alerts);
        target.Schedules.AddRange(source.Schedules);
        foreach (var pair in source.SourceFiles) target.SourceFiles[pair.Key] = pair.Value;
        target.Name ??= source.Name;
        target.Description ??= source.Description;
    }

    private static void FillMetadata(ContentBundle bundle, JsonElement root, string file)
    {
        if (root.TryGetProperty("name", out var name) && name.ValueKind == JsonValueKind.String)
            bundle.Name = name.GetString();
        if (root.TryGetProperty("description", out var description) && description.ValueKind == JsonValueKind.String)
            bundle.Description = description.GetString();
    }

    private static bool TryKindOf(JsonElement root, out string kind)
    {
        kind = "";
        if (root.ValueKind != JsonValueKind.Object) return false;
        foreach (var property in root.EnumerateObject())
        {
            if (!string.Equals(property.Name, "kind", StringComparison.OrdinalIgnoreCase)) continue;
            if (property.Value.ValueKind != JsonValueKind.String) return false;
            var raw = (property.Value.GetString() ?? "").Trim();
            if (DefinitionKinds.TryGetValue(raw, out var mapped))
            {
                kind = mapped;
                return true;
            }
            return false;
        }
        return false;
    }

    private static void AddElement(ContentBundle bundle, string kind, string file, JsonElement element)
    {
        if (element.ValueKind != JsonValueKind.Object)
            throw new InvalidDataException($"定义必须是 JSON 对象：{file}");
        var copy = element.Clone();
        switch (kind)
        {
            case "parameter":
                var parameter = copy.Deserialize<ParameterDefinition>(JsonOptions);
                if (parameter is null) return;
                bundle.Parameters.Add(parameter);
                Remember(bundle, kind, parameter.Id, file);
                break;
            case "connection":
                var connection = copy.Deserialize<DatabaseConnection>(JsonOptions);
                if (connection is null) return;
                bundle.Connections.Add(connection);
                Remember(bundle, kind, connection.Id, file);
                break;
            case "datasource":
                var datasource = copy.Deserialize<DataSourceDefinition>(JsonOptions);
                if (datasource is null) return;
                bundle.Datasources.Add(datasource);
                Remember(bundle, kind, datasource.Id, file);
                break;
            case "metric":
                var metric = copy.Deserialize<MetricDefinition>(JsonOptions);
                if (metric is null) return;
                bundle.Metrics.Add(metric);
                Remember(bundle, kind, metric.Id, file);
                break;
            case "table":
                var table = copy.Deserialize<TableDefinition>(JsonOptions);
                if (table is null) return;
                bundle.Tables.Add(table);
                Remember(bundle, kind, table.Id, file);
                break;
            case "tableLayout":
                var layout = copy.Deserialize<ReportTableLayout>(JsonOptions);
                if (layout is null) return;
                bundle.TableLayouts.Add(layout);
                Remember(bundle, kind, layout.Id, file);
                break;
            case "dashboard":
                var dashboard = copy.Deserialize<DashboardDefinition>(JsonOptions);
                if (dashboard is null) return;
                bundle.Dashboards.Add(dashboard);
                Remember(bundle, kind, dashboard.Id, file);
                break;
            case "alert":
                var alert = copy.Deserialize<AlertDefinition>(JsonOptions);
                if (alert is null) return;
                bundle.Alerts.Add(alert);
                Remember(bundle, kind, alert.Id, file);
                break;
            case "schedule":
                var schedule = copy.Deserialize<ScheduleDefinition>(JsonOptions);
                if (schedule is null) return;
                bundle.Schedules.Add(schedule);
                Remember(bundle, kind, schedule.Id, file);
                break;
        }
    }

    private static void Remember(ContentBundle bundle, string kind, string? id, string file)
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        bundle.SourceFiles[kind + "|" + id.Trim()] = file;
    }

    public int Count =>
        Parameters.Count + Connections.Count + Datasources.Count + Metrics.Count + Tables.Count +
        TableLayouts.Count + Dashboards.Count + Alerts.Count + Schedules.Count;
}
