using System.Text.Json;
using System.Text.Json.Nodes;
using ReportStudio.Models;
using ReportStudio.Storage.Persistence;

namespace ReportStudio.Storage;

public static class Json
{
    public static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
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

/// <summary>
/// A tenant's five definition lists (datasources, metrics, tables, templates, dashboards),
/// kept in memory for the engines and written through <see cref="IDefinitionRepository"/>.
/// <para>
/// Writes are versioned: a save carries the version the client loaded, and a stale version
/// raises <see cref="DefinitionConflictException"/> instead of silently overwriting another
/// user's edit. <see cref="SaveAll"/> is the unversioned bulk path used for seeding,
/// migration and tests.
/// </para>
/// </summary>
public sealed class ReportStore
{
    private readonly AppPaths _paths;
    private readonly IDefinitionRepository _repository;
    private readonly object _gate = new();

    public ReportStore(AppPaths paths) : this(paths, new JsonDefinitionRepository(paths.DataDir))
    {
    }

    public ReportStore(AppPaths paths, IDefinitionRepository repository)
    {
        _paths = paths;
        _repository = repository;
        Reload();
    }

    public List<DataSourceDefinition> DataSources { get; private set; } = new();
    public List<MetricDefinition> Metrics { get; private set; } = new();
    public List<TableDefinition> Tables { get; private set; } = new();
    public List<TemplateDefinition> Templates { get; private set; } = new();
    public List<DashboardDefinition> Dashboards { get; private set; } = new();

    /// <summary>Reloads every definition from the repository, replacing the in-memory lists.</summary>
    public void Reload()
    {
        var documents = _repository.LoadAll();
        lock (_gate)
        {
            DataSources = Materialize<DataSourceDefinition>(documents, DefinitionKind.DataSource);
            Metrics = Materialize<MetricDefinition>(documents, DefinitionKind.Metric);
            Tables = Materialize<TableDefinition>(documents, DefinitionKind.Table);
            Templates = Materialize<TemplateDefinition>(documents, DefinitionKind.Template);
            Dashboards = Materialize<DashboardDefinition>(documents, DefinitionKind.Dashboard);
        }
    }

    // ---------------------------------------------------------------- writes

    public DataSourceDefinition Save(DataSourceDefinition definition) =>
        SaveCore(DefinitionKind.DataSource, definition, DataSources);

    public MetricDefinition Save(MetricDefinition definition) =>
        SaveCore(DefinitionKind.Metric, definition, Metrics);

    public TableDefinition Save(TableDefinition definition) =>
        SaveCore(DefinitionKind.Table, definition, Tables);

    public TemplateDefinition Save(TemplateDefinition definition) =>
        SaveCore(DefinitionKind.Template, definition, Templates);

    public DashboardDefinition Save(DashboardDefinition definition) =>
        SaveCore(DefinitionKind.Dashboard, definition, Dashboards);

    public bool DeleteDataSource(string id) => DeleteCore(DefinitionKind.DataSource, DataSources, id);

    public bool DeleteMetric(string id) => DeleteCore(DefinitionKind.Metric, Metrics, id);

    public bool DeleteTable(string id) => DeleteCore(DefinitionKind.Table, Tables, id);

    public bool DeleteTemplate(string id) => DeleteCore(DefinitionKind.Template, Templates, id);

    public bool DeleteDashboard(string id) => DeleteCore(DefinitionKind.Dashboard, Dashboards, id);

    /// <summary>Unversioned bulk write (seeding, migration, tests). Does not delete anything.</summary>
    public void SaveAll()
    {
        lock (_gate)
        {
            var documents = new List<DefinitionDocument>();
            AddDocuments(documents, DefinitionKind.DataSource, DataSources);
            AddDocuments(documents, DefinitionKind.Metric, Metrics);
            AddDocuments(documents, DefinitionKind.Table, Tables);
            AddDocuments(documents, DefinitionKind.Template, Templates);
            AddDocuments(documents, DefinitionKind.Dashboard, Dashboards);
            _repository.SaveAll(documents);
        }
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

    public string TemplatePath(TemplateDefinition t) => Path.Combine(_paths.TemplatesDir, t.FileName);

    // ---------------------------------------------------------------- internals

    private T SaveCore<T>(DefinitionKind kind, T definition, List<T> list) where T : class, IDefinition
    {
        lock (_gate)
        {
            var id = (definition.Id ?? "").Trim();
            if (id.Length == 0) throw new InvalidOperationException("ID 不能为空。");
            definition.Id = id;
            definition.Name = (definition.Name ?? "").Trim();
            definition.Project = ProjectDefaults.Normalize(definition.Project);

            var existingIndex = list.FindIndex(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            var currentVersion = existingIndex >= 0 ? list[existingIndex].Version : 0;

            // Version 0 means "the client did not send a version": keep the historical
            // unconditional write so older frontends keep working.
            if (definition.Version > 0 && definition.Version != currentVersion)
                throw new DefinitionConflictException(kind, id, currentVersion);

            definition.Version = currentVersion + 1;
            definition.UpdatedAt = DateTime.Now;

            _repository.Save(ToDocument(kind, definition));
            if (existingIndex >= 0) list[existingIndex] = definition;
            else list.Add(definition);
            return definition;
        }
    }

    private bool DeleteCore<T>(DefinitionKind kind, List<T> list, string id) where T : class, IDefinition
    {
        lock (_gate)
        {
            var removed = list.RemoveAll(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase)) > 0;
            if (removed) _repository.Delete(kind, id);
            return removed;
        }
    }

    private static List<T> Materialize<T>(IReadOnlyList<DefinitionDocument> documents, DefinitionKind kind)
        where T : class, IDefinition
    {
        var list = new List<T>();
        foreach (var document in documents)
        {
            if (document.Kind != kind) continue;
            T? item;
            try
            {
                item = document.Body.Deserialize<T>(Json.Options);
            }
            catch (JsonException)
            {
                continue; // Skip a document we cannot read instead of failing the tenant.
            }
            if (item is null) continue;

            // Envelope columns win: they are what versioning and the project filter operate on.
            item.Id = document.Id;
            item.Name = document.Name;
            item.Project = ProjectDefaults.Normalize(document.Project);
            item.Version = document.Version;
            if (item is TemplateDefinition template && template.UploadedAt == default)
                template.UploadedAt = document.UpdatedAt;
            item.UpdatedAt = document.UpdatedAt;
            list.Add(item);
        }
        return list;
    }

    private static DefinitionDocument ToDocument<T>(DefinitionKind kind, T definition) where T : class, IDefinition =>
        new(kind,
            definition.Id,
            definition.Name,
            ProjectDefaults.Normalize(definition.Project),
            definition.Version,
            definition.UpdatedAt,
            JsonSerializer.SerializeToNode(definition, Json.Options) ?? new JsonObject());

    private static void AddDocuments<T>(List<DefinitionDocument> documents, DefinitionKind kind, List<T> list)
        where T : class, IDefinition
    {
        foreach (var item in list)
        {
            if (item.Version <= 0) item.Version = 1;
            if (item.UpdatedAt == default) item.UpdatedAt = DateTime.Now;
            documents.Add(ToDocument(kind, item));
        }
    }
}
