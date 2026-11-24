using System.Text.Encodings.Web;
using System.Text.Json;
using ReportStudio.Models;

namespace ReportStudio.Storage;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static T? Read<T>(string path) where T : class
    {
        if (!File.Exists(path)) return null;
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options);
    }

    public static void Write<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Options));
        File.Move(tmp, path, true);
    }
}

public sealed class ReportStore
{
    private readonly AppPaths _paths;
    private readonly SemaphoreSlim _lock = new(1, 1);
    public List<DataSourceDefinition> DataSources { get; private set; } = new();
    public List<MetricDefinition> Metrics { get; private set; } = new();
    public List<TableDefinition> Tables { get; private set; } = new();
    public List<TemplateDefinition> Templates { get; private set; } = new();
    public List<DashboardDefinition> Dashboards { get; private set; } = new();

    public ReportStore(AppPaths paths)
    {
        _paths = paths;
        Reload();
    }

    public void Reload()
    {
        DataSources = Json.Read<List<DataSourceDefinition>>(Path.Combine(_paths.DataDir, "datasources.json")) ?? new();
        Metrics = Json.Read<List<MetricDefinition>>(Path.Combine(_paths.DataDir, "metrics.json")) ?? new();
        Tables = Json.Read<List<TableDefinition>>(Path.Combine(_paths.DataDir, "tables.json")) ?? new();
        Templates = Json.Read<List<TemplateDefinition>>(Path.Combine(_paths.DataDir, "templates.json")) ?? new();
        Dashboards = Json.Read<List<DashboardDefinition>>(Path.Combine(_paths.DataDir, "dashboards.json")) ?? new();

        var changed = false;
        foreach (var source in DataSources)
        {
            var project = ProjectDefaults.Normalize(source.Project);
            if (project != source.Project) { source.Project = project; changed = true; }
        }
        foreach (var metric in Metrics)
        {
            var project = ProjectDefaults.Normalize(metric.Project);
            if (project != metric.Project) { metric.Project = project; changed = true; }
        }
        foreach (var table in Tables)
        {
            var project = ProjectDefaults.Normalize(table.Project);
            if (project != table.Project) { table.Project = project; changed = true; }
        }
        foreach (var template in Templates)
        {
            var project = ProjectDefaults.Normalize(template.Project);
            if (project != template.Project) { template.Project = project; changed = true; }
        }
        foreach (var dashboard in Dashboards)
        {
            var project = ProjectDefaults.Normalize(dashboard.Project);
            if (project != dashboard.Project) { dashboard.Project = project; changed = true; }
        }
        if (changed) SaveAll();
    }

    public List<string> ProjectNames()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in DataSources) names.Add(ProjectDefaults.Normalize(source.Project));
        foreach (var metric in Metrics) names.Add(ProjectDefaults.Normalize(metric.Project));
        foreach (var table in Tables) names.Add(ProjectDefaults.Normalize(table.Project));
        foreach (var template in Templates) names.Add(ProjectDefaults.Normalize(template.Project));
        foreach (var dashboard in Dashboards) names.Add(ProjectDefaults.Normalize(dashboard.Project));
        return names
            .OrderByDescending(name => string.Equals(name, ProjectDefaults.DefaultName, StringComparison.Ordinal))
            .ThenBy(name => name, StringComparer.CurrentCulture)
            .ToList();
    }

    public async Task MutateAsync(Action action)
    {
        await _lock.WaitAsync();
        try
        {
            action();
            SaveAll();
        }
        finally { _lock.Release(); }
    }

    public void SaveAll()
    {
        Json.Write(Path.Combine(_paths.DataDir, "datasources.json"), DataSources);
        Json.Write(Path.Combine(_paths.DataDir, "metrics.json"), Metrics);
        Json.Write(Path.Combine(_paths.DataDir, "tables.json"), Tables);
        Json.Write(Path.Combine(_paths.DataDir, "templates.json"), Templates);
        Json.Write(Path.Combine(_paths.DataDir, "dashboards.json"), Dashboards);
    }

    public string TemplatePath(TemplateDefinition t) => Path.Combine(_paths.TemplatesDir, t.FileName);
}
