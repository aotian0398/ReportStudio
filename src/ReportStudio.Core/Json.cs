using System.Text.Json;
using System.Text.Json.Nodes;
using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Parameters;
using ReportStudio.Security;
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
    private readonly DefinitionMigrator _migrator;
    private readonly object _gate = new();
    // Last persisted JSON snapshot per (kind, id): the "before" image for audit diffs. Callers
    // often mutate the in-memory object in place before calling Save, so comparing against the
    // stored object at save time would already see the new values.
    private readonly Dictionary<string, string> _snapshots = new(StringComparer.Ordinal);

    public ReportStore(AppPaths paths) : this(paths, new JsonDefinitionRepository(paths.DataDir))
    {
    }

    public ReportStore(AppPaths paths, IDefinitionRepository repository, DefinitionMigrator? migrator = null)
    {
        _paths = paths;
        _repository = repository;
        _migrator = migrator ?? DefinitionMigrator.Default;
        Reload();
    }

    public IDefinitionRepository Repository => _repository;

    public List<DataSourceDefinition> DataSources { get; private set; } = new();
    public List<MetricDefinition> Metrics { get; private set; } = new();
    public List<TableDefinition> Tables { get; private set; } = new();
    public List<ReportTableLayout> TableLayouts { get; private set; } = new();
    public List<TemplateDefinition> Templates { get; private set; } = new();
    public List<DashboardDefinition> Dashboards { get; private set; } = new();
    public List<ProjectDefinition> Projects { get; private set; } = new();
    public List<ParameterDefinition> Parameters { get; private set; } = new();
    public List<ScheduleDefinition> Schedules { get; private set; } = new();
    public List<AlertDefinition> Alerts { get; private set; } = new();
    public List<MetricSnapshotSchedule> MetricSnapshotSchedules { get; private set; } = new();
    public List<DatabaseConnection> DatabaseConnections { get; private set; } = new();

    /// <summary>Reloads every definition from the repository, replacing the in-memory lists.</summary>
    public void Reload()
    {
        var loaded = new List<DefinitionDocument>();
        var migrated = new List<DefinitionDocument>();
        foreach (var document in _repository.LoadAll())
        {
            if (_migrator.TryMigrate(document, out var upgraded))
            {
                migrated.Add(upgraded);
                loaded.Add(upgraded);
            }
            else
            {
                loaded.Add(document);
            }
        }
        if (migrated.Count > 0)
        {
            try
            {
                // Persist the upgraded documents so the next start pays for the migration once.
                _repository.SaveAll(migrated);
            }
            catch (Exception)
            {
                // Keep serving the migrated in-memory copy; the next reload retries the write.
            }
        }

        var documents = loaded;
        lock (_gate)
        {
            DataSources = Materialize<DataSourceDefinition>(documents, DefinitionKind.DataSource);
            Metrics = Materialize<MetricDefinition>(documents, DefinitionKind.Metric);
            Tables = Materialize<TableDefinition>(documents, DefinitionKind.Table);
            TableLayouts = Materialize<ReportTableLayout>(documents, DefinitionKind.TableLayout);
            Templates = Materialize<TemplateDefinition>(documents, DefinitionKind.Template);
            Dashboards = Materialize<DashboardDefinition>(documents, DefinitionKind.Dashboard);
            Projects = Materialize<ProjectDefinition>(documents, DefinitionKind.Project);
            Parameters = Materialize<ParameterDefinition>(documents, DefinitionKind.Parameter);
            Schedules = Materialize<ScheduleDefinition>(documents, DefinitionKind.Schedule);
            Alerts = Materialize<AlertDefinition>(documents, DefinitionKind.Alert);
            MetricSnapshotSchedules = Materialize<MetricSnapshotSchedule>(documents, DefinitionKind.MetricSnapshotSchedule);
            DatabaseConnections = Materialize<DatabaseConnection>(documents, DefinitionKind.DatabaseConnection);

            // Existing data only carries a project *name*; register one project per name so the
            // sidebar can list them without rewriting any definition.
            EnsureProjects();
            SnapshotAll();
        }
    }

    private static string SnapshotKey(DefinitionKind kind, string id) =>
        ((int)kind).ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + id.ToLowerInvariant();

    private void SnapshotAll()
    {
        _snapshots.Clear();
        Snapshot(DefinitionKind.DataSource, DataSources);
        Snapshot(DefinitionKind.Metric, Metrics);
        Snapshot(DefinitionKind.Table, Tables);
        Snapshot(DefinitionKind.TableLayout, TableLayouts);
        Snapshot(DefinitionKind.Template, Templates);
        Snapshot(DefinitionKind.Dashboard, Dashboards);
        Snapshot(DefinitionKind.Project, Projects);
        Snapshot(DefinitionKind.Parameter, Parameters);
        Snapshot(DefinitionKind.Schedule, Schedules);
        Snapshot(DefinitionKind.Alert, Alerts);
        Snapshot(DefinitionKind.DatabaseConnection, DatabaseConnections);
    }

    private void Snapshot<T>(DefinitionKind kind, List<T> list) where T : class, IDefinition
    {
        foreach (var item in list)
        {
            var node = JsonSerializer.SerializeToNode(item, Json.Options);
            if (node is not null)
                _snapshots[SnapshotKey(kind, item.Id)] = node.ToJsonString();
        }
    }

    private JsonNode? PreviousSnapshot(DefinitionKind kind, string id, object? existing)
    {
        if (existing is null) return null;
        if (_snapshots.TryGetValue(SnapshotKey(kind, id), out var json))
        {
            try { return JsonNode.Parse(json); }
            catch (JsonException) { /* fall through to the in-memory object */ }
        }
        return JsonSerializer.SerializeToNode(existing, Json.Options);
    }

    // ---------------------------------------------------------------- writes

    // Writes use copy-on-write: a mutation publishes a *new* list instead of modifying the
    // list instance readers may still be enumerating (for example /api/metrics/values while a
    // metric is deleted). Without this, concurrent delete + read throws
    // "Collection was modified; enumeration operation may not execute".
    public DataSourceDefinition Save(DataSourceDefinition definition) =>
        SaveCore(DefinitionKind.DataSource, definition, () => DataSources, value => DataSources = value);

    public MetricDefinition Save(MetricDefinition definition) =>
        SaveCore(DefinitionKind.Metric, definition, () => Metrics, value => Metrics = value);

    public TableDefinition Save(TableDefinition definition) =>
        SaveCore(DefinitionKind.Table, definition, () => Tables, value => Tables = value);

    public ReportTableLayout Save(ReportTableLayout definition) =>
        SaveCore(DefinitionKind.TableLayout, definition, () => TableLayouts, value => TableLayouts = value);

    public TemplateDefinition Save(TemplateDefinition definition) =>
        SaveCore(DefinitionKind.Template, definition, () => Templates, value => Templates = value);

    public DashboardDefinition Save(DashboardDefinition definition) =>
        SaveCore(DefinitionKind.Dashboard, definition, () => Dashboards, value => Dashboards = value);

    public ParameterDefinition Save(ParameterDefinition definition) =>
        SaveCore(DefinitionKind.Parameter, definition, () => Parameters, value => Parameters = value);

    public bool DeleteParameter(string id) =>
        DeleteCore(DefinitionKind.Parameter, () => Parameters, value => Parameters = value, id);

    public ScheduleDefinition Save(ScheduleDefinition definition) =>
        SaveCore(DefinitionKind.Schedule, definition, () => Schedules, value => Schedules = value);

    public bool DeleteSchedule(string id) =>
        DeleteCore(DefinitionKind.Schedule, () => Schedules, value => Schedules = value, id);

    public AlertDefinition Save(AlertDefinition definition) =>
        SaveCore(DefinitionKind.Alert, definition, () => Alerts, value => Alerts = value);

    public bool DeleteAlert(string id) =>
        DeleteCore(DefinitionKind.Alert, () => Alerts, value => Alerts = value, id);

    public MetricSnapshotSchedule Save(MetricSnapshotSchedule definition) =>
        SaveCore(DefinitionKind.MetricSnapshotSchedule, definition, () => MetricSnapshotSchedules,
            value => MetricSnapshotSchedules = value);

    public bool DeleteMetricSnapshotSchedule(string id) =>
        DeleteCore(DefinitionKind.MetricSnapshotSchedule, () => MetricSnapshotSchedules,
            value => MetricSnapshotSchedules = value, id);

    public bool DeleteDataSource(string id) =>
        DeleteCore(DefinitionKind.DataSource, () => DataSources, value => DataSources = value, id);

    public bool DeleteMetric(string id) =>
        DeleteCore(DefinitionKind.Metric, () => Metrics, value => Metrics = value, id);

    public bool DeleteTable(string id) =>
        DeleteCore(DefinitionKind.Table, () => Tables, value => Tables = value, id);

    public bool DeleteTableLayout(string id) =>
        DeleteCore(DefinitionKind.TableLayout, () => TableLayouts, value => TableLayouts = value, id);

    public bool DeleteTemplate(string id) =>
        DeleteCore(DefinitionKind.Template, () => Templates, value => Templates = value, id);

    public bool DeleteDashboard(string id) =>
        DeleteCore(DefinitionKind.Dashboard, () => Dashboards, value => Dashboards = value, id);

    public DatabaseConnection Save(DatabaseConnection definition) =>
        SaveCore(DefinitionKind.DatabaseConnection, definition, () => DatabaseConnections, value => DatabaseConnections = value);

    public bool DeleteConnection(string id) =>
        DeleteCore(DefinitionKind.DatabaseConnection, () => DatabaseConnections, value => DatabaseConnections = value, id);

    /// <summary>Finds one stored definition by kind and id (case-insensitive), or null.</summary>
    public IDefinition? FindDefinition(DefinitionKind kind, string? id)
    {
        var key = (id ?? "").Trim();
        if (key.Length == 0) return null;
        lock (_gate)
        {
            return kind switch
            {
                DefinitionKind.DataSource => DataSources.FirstOrDefault(item => string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase)),
                DefinitionKind.Metric => Metrics.FirstOrDefault(item => string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase)),
                DefinitionKind.Table => Tables.FirstOrDefault(item => string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase)),
                DefinitionKind.TableLayout => TableLayouts.FirstOrDefault(item => string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase)),
                DefinitionKind.Template => Templates.FirstOrDefault(item => string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase)),
                DefinitionKind.Dashboard => Dashboards.FirstOrDefault(item => string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase)),
                DefinitionKind.Project => Projects.FirstOrDefault(item => string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase)),
                DefinitionKind.Parameter => Parameters.FirstOrDefault(item => string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase)),
                DefinitionKind.Schedule => Schedules.FirstOrDefault(item => string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase)),
                DefinitionKind.Alert => Alerts.FirstOrDefault(item => string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase)),
                DefinitionKind.DatabaseConnection => DatabaseConnections.FirstOrDefault(item => string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase)),
                _ => null
            };
        }
    }

    /// <summary>Returns a datasource with its shared connection profile applied (or itself when none).</summary>
    public DataSourceDefinition ResolveDataSource(DataSourceDefinition source)
    {
        if (string.IsNullOrWhiteSpace(source.ConnectionId)) return source;
        var id = source.ConnectionId.Trim();
        var connection = DatabaseConnections.FirstOrDefault(item =>
            string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
        if (connection is null)
            throw new InvalidOperationException($"数据库连接不存在：{id}");
        return source.WithConnection(connection);
    }

    /// <summary>Trims a folder label; null / empty means 未分类.</summary>
    public static string? NormalizeFolder(string? folder)
    {
        var text = (folder ?? "").Trim().Replace('/', '-').Replace('\\', '-');
        if (text.Length == 0) return null;
        return text.Length <= 40 ? text : text[..40];
    }

    /// <summary>Every folder that currently holds at least one definition.</summary>
    public List<FolderInfo> Folders()
    {
        var result = new List<FolderInfo>();
        void Collect<T>(string kind, IEnumerable<T> items) where T : IDefinition
        {
            foreach (var group in items.GroupBy(item => (Project: item.Project ?? "", Folder: item.Folder ?? "")))
                result.Add(new FolderInfo(kind, group.Key.Project, group.Key.Folder, group.Count()));
        }

        lock (_gate)
        {
            Collect("datasource", DataSources);
            Collect("metric", Metrics);
            Collect("table", Tables);
            Collect("tableLayout", TableLayouts);
            Collect("template", Templates);
            Collect("dashboard", Dashboards);
            Collect("parameter", Parameters);
            Collect("schedule", Schedules);
            Collect("alert", Alerts);
            Collect("connection", DatabaseConnections);
        }
        return result;
    }

    /// <summary>Moves one definition into a folder (null clears it). Returns false when not found.</summary>
    public bool SetFolder(DefinitionKind kind, string id, string? folder)
    {
        lock (_gate)
        {
            var target = NormalizeFolder(folder);
            switch (kind)
            {
                case DefinitionKind.DataSource:
                    return Move(DataSources, id, target, Save);
                case DefinitionKind.Metric:
                    return Move(Metrics, id, target, Save);
                case DefinitionKind.Table:
                    return Move(Tables, id, target, Save);
                case DefinitionKind.TableLayout:
                    return Move(TableLayouts, id, target, Save);
                case DefinitionKind.Template:
                    return Move(Templates, id, target, Save);
                case DefinitionKind.Dashboard:
                    return Move(Dashboards, id, target, Save);
                case DefinitionKind.Parameter:
                    return Move(Parameters, id, target, Save);
                case DefinitionKind.Schedule:
                    return Move(Schedules, id, target, Save);
                case DefinitionKind.Alert:
                    return Move(Alerts, id, target, Save);
                case DefinitionKind.DatabaseConnection:
                    return Move(DatabaseConnections, id, target, Save);
                default:
                    return false;
            }
        }

        static bool Move<T>(List<T> list, string id, string? folder, Func<T, T> save) where T : class, IDefinition
        {
            var item = list.FirstOrDefault(candidate =>
                string.Equals(candidate.Id, id, StringComparison.OrdinalIgnoreCase));
            if (item is null) return false;
            item.Folder = folder;
            save(item);
            return true;
        }
    }

    /// <summary>Renames (or merges) a folder; returns how many definitions moved.</summary>
    public int RenameFolder(DefinitionKind kind, string? project, string from, string to)
    {
        var source = NormalizeFolder(from);
        if (source is null) return 0;
        var target = NormalizeFolder(to);
        var owner = string.IsNullOrWhiteSpace(project) ? null : EnsureProjectName(project);

        lock (_gate)
        {
            return kind switch
            {
                DefinitionKind.DataSource => Rename(DataSources, Save),
                DefinitionKind.Metric => Rename(Metrics, Save),
                DefinitionKind.Table => Rename(Tables, Save),
                DefinitionKind.TableLayout => Rename(TableLayouts, Save),
                DefinitionKind.Template => Rename(Templates, Save),
                DefinitionKind.Dashboard => Rename(Dashboards, Save),
                DefinitionKind.Parameter => Rename(Parameters, Save),
                DefinitionKind.Schedule => Rename(Schedules, Save),
                DefinitionKind.Alert => Rename(Alerts, Save),
                DefinitionKind.DatabaseConnection => Rename(DatabaseConnections, Save),
                _ => 0
            };
        }

        int Rename<T>(List<T> list, Func<T, T> save) where T : class, IDefinition
        {
            var count = 0;
            foreach (var item in list.Where(item =>
                         string.Equals(NormalizeFolder(item.Folder), source, StringComparison.OrdinalIgnoreCase) &&
                         (owner is null || SameProject(item.Project, owner))).ToList())
            {
                item.Folder = target;
                save(item);
                count++;
            }
            return count;
        }
    }

    /// <summary>Unversioned bulk write (seeding, migration, tests). Does not delete anything.</summary>
    public void SaveAll()
    {
        lock (_gate)
        {
            var documents = new List<DefinitionDocument>();
            AddDocuments(documents, DefinitionKind.DataSource, DataSources);
            AddDocuments(documents, DefinitionKind.Metric, Metrics);
            AddDocuments(documents, DefinitionKind.Table, Tables);
            AddDocuments(documents, DefinitionKind.TableLayout, TableLayouts);
            AddDocuments(documents, DefinitionKind.Template, Templates);
            AddDocuments(documents, DefinitionKind.Dashboard, Dashboards);
            _repository.SaveAll(documents);

            // Bulk writes (seeding, migration) bypass SaveCore, so make sure their projects exist.
            EnsureProjects();
            SnapshotAll();
        }
    }

    public List<string> ProjectNames() => ProjectSummaries().Select(project => project.Name).ToList();

    /// <summary>Parameters of one project, ordered by name.</summary>
    public List<ParameterDefinition> ProjectParameters(string? project) =>
        Parameters.Where(item => SameProject(item.Project, ProjectDefaults.Normalize(project)))
            .OrderBy(item => item.Name, StringComparer.CurrentCulture)
            .ToList();

    /// <summary>
    /// Values merged with each parameter's default, so a preview / report without explicit values
    /// still resolves {{p:x}} when the definition declares a default.
    /// </summary>
    public Dictionary<string, string> EffectiveParameters(string? project,
        IReadOnlyDictionary<string, string>? values = null, DateTime? now = null)
    {
        var clock = now ?? DateTime.Now;
        var cycle = PeriodCycle(project);
        var definitions = ProjectParameters(project)
            .GroupBy(parameter => parameter.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (values is not null)
        {
            foreach (var pair in values)
            {
                var value = pair.Value ?? "";
                if (definitions.TryGetValue(pair.Key.Trim(), out var definition))
                    value = ResolveDateParameter(definition, value, clock, cycle);
                merged[pair.Key] = value;
            }
        }
        foreach (var parameter in ProjectParameters(project))
        {
            var name = parameter.Name.Trim();
            if (name.Length == 0 || merged.ContainsKey(name)) continue;
            var fallback = parameter.DefaultValue;
            if (string.IsNullOrWhiteSpace(fallback) &&
                string.Equals(parameter.Type, "enum", StringComparison.OrdinalIgnoreCase))
                fallback = SqlText.AllValue;
            if (!string.IsNullOrWhiteSpace(fallback))
                merged[name] = ResolveDateParameter(parameter, fallback!, clock, cycle);
        }
        return merged;
    }

    /// <summary>
    /// Resolved default values keyed by parameter id. Date defaults such as 今天 / 前7天 /
    /// 前2时 are evaluated against the server clock; other defaults are returned as-is.
    /// </summary>
    public Dictionary<string, string> ResolvedParameterDefaults(DateTime? now = null)
    {
        var clock = now ?? DateTime.Now;
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var parameter in Parameters)
        {
            var id = (parameter.Id ?? "").Trim();
            if (id.Length == 0) continue;
            var value = parameter.DefaultValue;
            if (string.IsNullOrWhiteSpace(value) &&
                string.Equals(parameter.Type, "enum", StringComparison.OrdinalIgnoreCase))
                value = SqlText.AllValue;
            if (string.IsNullOrWhiteSpace(value)) continue;
            result[id] = ResolveDateParameter(parameter, value!, clock, PeriodCycle(parameter.Project));
        }
        return result;
    }

    /// <summary>The project's effective period cycle (defaults: 00:00, Monday, 1st).</summary>
    public PeriodCycleDefinition PeriodCycle(string? project)
    {
        var name = ProjectDefaults.Normalize(project);
        var definition = Projects.FirstOrDefault(item =>
            string.Equals(item.Id, name, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
        return PeriodCycleDefinition.Normalize(definition?.PeriodCycle);
    }

    /// <summary>All projects' effective period cycles keyed by project id.</summary>
    public Dictionary<string, PeriodCycleDefinition> PeriodCycles()
    {
        var result = new Dictionary<string, PeriodCycleDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var project in Projects)
            result[project.Id] = PeriodCycleDefinition.Normalize(project.PeriodCycle);
        return result;
    }

    /// <summary>Updates a project's day / week / month cycle settings.</summary>
    public PeriodCycleDefinition SavePeriodCycle(string? project, PeriodCycleDefinition cycle)
    {
        var validationError = PeriodCycleDefinition.Validate(cycle);
        if (validationError is not null) throw new ArgumentException(validationError);
        var normalized = PeriodCycleDefinition.Normalize(cycle);
        var name = ProjectDefaults.Normalize(project);
        lock (_gate)
        {
            var existing = Projects.FirstOrDefault(item =>
                string.Equals(item.Id, name, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
            if (existing is null) throw new InvalidOperationException("项目不存在");
            existing.PeriodCycle = normalized;
            existing.Version++;
            existing.UpdatedAt = DateTime.Now;
            _repository.Save(ToDocument(DefinitionKind.Project, existing));
            return normalized;
        }
    }

    /// <summary>Evaluate a date parameter value for its project's period cycle.</summary>
    public string ResolveParameterDate(ParameterDefinition? definition, string? value, DateTime? now = null) =>
        ResolveDateParameter(definition, value, now, PeriodCycle(definition?.Project));

    /// <summary>Evaluate a date parameter value that uses a relative date expression.</summary>
    public static string ResolveDateParameter(ParameterDefinition? definition, string? value, DateTime? now = null,
        PeriodCycleDefinition? cycle = null)
    {
        var text = value ?? "";
        if (definition is null || !string.Equals(definition.Type, "date", StringComparison.OrdinalIgnoreCase))
            return text;
        if (string.IsNullOrWhiteSpace(text)) return text;
        return DateParameterValue.TryEvaluate(text, now ?? DateTime.Now, out var resolved, cycle) ? resolved : text;
    }

    /// <summary>Names of optional parameters (empty value = do not filter).</summary>
    public HashSet<string> OptionalParameterNames(string? project) =>
        ProjectParameters(project)
            .Where(parameter => parameter.Optional)
            .Select(parameter => parameter.Name.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Parameter name → type for one project (used to render values in SQL).</summary>
    public Dictionary<string, string> ParameterTypes(string? project) =>
        ProjectParameters(project)
            .GroupBy(item => item.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Type,
                StringComparer.OrdinalIgnoreCase);

    /// <summary>One project plus how much content it holds (used by the sidebar tree and the projects page).</summary>
    public sealed record ProjectSummary(
        string Id, string Name, string? Description, bool IsDefault, int Total,
        int Datasources, int Metrics, int Tables, int Templates, int Dashboards, int Parameters,
        int Schedules, int Alerts, PeriodCycleDefinition PeriodCycle, DateTime UpdatedAt,
        int TableLayouts = 0, int Connections = 0);

    public List<ProjectSummary> ProjectSummaries()
    {
        var summaries = new List<ProjectSummary>();
        foreach (var project in Projects)
        {
            var datasources = DataSources.Count(item => SameProject(item.Project, project.Id));
            var metrics = Metrics.Count(item => SameProject(item.Project, project.Id));
            var tables = Tables.Count(item => SameProject(item.Project, project.Id));
            var tableLayouts = TableLayouts.Count(item => SameProject(item.Project, project.Id));
            var templates = Templates.Count(item => SameProject(item.Project, project.Id));
            var dashboards = Dashboards.Count(item => SameProject(item.Project, project.Id));
            var parameters = Parameters.Count(item => SameProject(item.Project, project.Id));
            var schedules = Schedules.Count(item => SameProject(item.Project, project.Id));
            var alerts = Alerts.Count(item => SameProject(item.Project, project.Id));
            var connections = DatabaseConnections.Count(item => SameProject(item.Project, project.Id));
            summaries.Add(new ProjectSummary(
                project.Id, project.Name, project.Description,
                string.Equals(project.Id, ProjectDefaults.DefaultName, StringComparison.OrdinalIgnoreCase),
                // Total matches the content categories shown in the sidebar and project cards.
                // Shared connection profiles are a datasource-editor helper (Datasources page),
                // not a visible project-tree category; counting them here made the badge larger
                // than the sum of its children. Connections stays available as its own field.
                datasources + metrics + tables + templates + dashboards + parameters + schedules + alerts + tableLayouts,
                datasources, metrics, tables, templates, dashboards, parameters, schedules, alerts,
                PeriodCycleDefinition.Normalize(project.PeriodCycle), project.UpdatedAt, tableLayouts, connections));
        }
        return summaries
            .OrderByDescending(project => string.Equals(project.Id, ProjectDefaults.DefaultName, StringComparison.Ordinal))
            .ThenBy(project => project.Name, StringComparer.CurrentCulture)
            .ToList();
    }

    /// <summary>Creates or updates a project; a rename also moves its definitions to the new name.</summary>
    public ProjectDefinition Save(ProjectDefinition project)
    {
        lock (_gate)
        {
            var name = ProjectDefaults.Normalize(project.Name);
            var existing = Projects.FirstOrDefault(item =>
                string.Equals(item.Id, project.Id, StringComparison.OrdinalIgnoreCase));
            existing ??= Projects.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));

            if (Projects.Any(item => !ReferenceEquals(item, existing) &&
                                     string.Equals(item.Id, name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"项目「{name}」已存在。");

            if (existing is null)
            {
                var created = new ProjectDefinition
                {
                    Id = name, Name = name, Project = name,
                    Description = ProjectDescription(project.Description),
                    Version = 1, CreatedAt = DateTime.Now, UpdatedAt = DateTime.Now
                };
                AddProject(created);
                _repository.Save(ToDocument(DefinitionKind.Project, created));
                return created;
            }

            var previousName = existing.Id;
            if (!string.Equals(previousName, name, StringComparison.OrdinalIgnoreCase))
            {
                ReassignDefinitions(previousName, name);
                existing.Id = name;
            }

            existing.Name = name;
            existing.Project = name;
            existing.Description = ProjectDescription(project.Description);
            existing.Version++;
            existing.UpdatedAt = DateTime.Now;
            _repository.Save(ToDocument(DefinitionKind.Project, existing));
            if (!string.Equals(previousName, name, StringComparison.OrdinalIgnoreCase))
                _repository.Delete(DefinitionKind.Project, previousName);
            return existing;
        }
    }

    /// <summary>Deletes a project after moving its definitions to the default project.</summary>
    public bool DeleteProject(string id)
    {
        lock (_gate)
        {
            var project = Projects.FirstOrDefault(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            if (project is null) return false;
            if (string.Equals(project.Id, ProjectDefaults.DefaultName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("默认项目不能删除，可以把其它项目的内容移到这里。");

            ReassignDefinitions(project.Id, ProjectDefaults.DefaultName);
            RemoveProject(project);
            _repository.Delete(DefinitionKind.Project, project.Id);
            return true;
        }
    }

    public string TemplatePath(TemplateDefinition t) => Path.Combine(_paths.TemplatesDir, t.FileName);

    /// <summary>Maps a project name sent by a client to a registered project, creating it when new.</summary>
    private string EnsureProjectName(string? value)
    {
        var name = ProjectDefaults.Normalize(value);
        var project = Projects.FirstOrDefault(item => string.Equals(item.Id, name, StringComparison.OrdinalIgnoreCase))
                      ?? Projects.FirstOrDefault(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase));
        if (project is not null) return project.Id;

        var created = new ProjectDefinition
        {
            Id = name, Name = name, Project = name,
            Version = 1, CreatedAt = DateTime.Now, UpdatedAt = DateTime.Now
        };
        AddProject(created);
        _repository.Save(ToDocument(DefinitionKind.Project, created));
        return name;
    }

    /// <summary>Registers a project for every name already used by a definition (zero-rewrite migration).</summary>
    private void EnsureProjects()
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ProjectDefaults.DefaultName };
        foreach (var item in DataSources) names.Add(ProjectDefaults.Normalize(item.Project));
        foreach (var item in Metrics) names.Add(ProjectDefaults.Normalize(item.Project));
        foreach (var item in Tables) names.Add(ProjectDefaults.Normalize(item.Project));
        foreach (var item in TableLayouts) names.Add(ProjectDefaults.Normalize(item.Project));
        foreach (var item in Templates) names.Add(ProjectDefaults.Normalize(item.Project));
        foreach (var item in Dashboards) names.Add(ProjectDefaults.Normalize(item.Project));
        foreach (var item in MetricSnapshotSchedules) names.Add(ProjectDefaults.Normalize(item.Project));
        foreach (var name in names) EnsureProjectName(name);
    }

    /// <summary>Moves every definition of one project to another (rename / delete).</summary>
    private void ReassignDefinitions(string from, string to)
    {
        foreach (var item in DataSources.Where(item => SameProject(item.Project, from)))
            Reassign(DefinitionKind.DataSource, item, to);
        foreach (var item in Metrics.Where(item => SameProject(item.Project, from)))
            Reassign(DefinitionKind.Metric, item, to);
        foreach (var item in Tables.Where(item => SameProject(item.Project, from)))
            Reassign(DefinitionKind.Table, item, to);
        foreach (var item in TableLayouts.Where(item => SameProject(item.Project, from)))
            Reassign(DefinitionKind.TableLayout, item, to);
        foreach (var item in Templates.Where(item => SameProject(item.Project, from)))
            Reassign(DefinitionKind.Template, item, to);
        foreach (var item in Dashboards.Where(item => SameProject(item.Project, from)))
            Reassign(DefinitionKind.Dashboard, item, to);
        foreach (var item in Parameters.Where(item => SameProject(item.Project, from)))
            Reassign(DefinitionKind.Parameter, item, to);
        foreach (var item in Schedules.Where(item => SameProject(item.Project, from)))
            Reassign(DefinitionKind.Schedule, item, to);
        foreach (var item in Alerts.Where(item => SameProject(item.Project, from)))
            Reassign(DefinitionKind.Alert, item, to);
        foreach (var item in MetricSnapshotSchedules.Where(item => SameProject(item.Project, from)))
            Reassign(DefinitionKind.MetricSnapshotSchedule, item, to);
        foreach (var item in DatabaseConnections.Where(item => SameProject(item.Project, from)))
            Reassign(DefinitionKind.DatabaseConnection, item, to);
    }

    private void Reassign<T>(DefinitionKind kind, T definition, string project) where T : class, IDefinition
    {
        definition.Project = project;
        definition.Version++;
        definition.UpdatedAt = DateTime.Now;
        _repository.Save(ToDocument(kind, definition));
    }

    private static bool SameProject(string? value, string project) =>
        string.Equals(ProjectDefaults.Normalize(value), project, StringComparison.OrdinalIgnoreCase);

    private static string? ProjectDescription(string? value)
    {
        var text = (value ?? "").Trim();
        return text.Length == 0 ? null : text.Length > 200 ? text[..200] : text;
    }

    // ---------------------------------------------------------------- internals

    private T SaveCore<T>(DefinitionKind kind, T definition, Func<List<T>> getList,
        Action<List<T>> setList, string? action = null) where T : class, IDefinition
    {
        lock (_gate)
        {
            var list = getList();
            var id = (definition.Id ?? "").Trim();
            if (id.Length == 0) throw new InvalidOperationException("ID 不能为空。");
            definition.Id = id;
            definition.Name = (definition.Name ?? "").Trim();
            definition.Project = EnsureProjectName(definition.Project);
            definition.Folder = NormalizeFolder(definition.Folder);

            var existingIndex = list.FindIndex(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            var existing = existingIndex >= 0 ? list[existingIndex] : null;
            var currentVersion = existing?.Version ?? 0;

            // Version 0 means "the client did not send a version": keep the historical
            // unconditional write so older frontends keep working.
            if (definition.Version > 0 && definition.Version != currentVersion)
                throw new DefinitionConflictException(kind, id, currentVersion);

            var before = PreviousSnapshot(kind, id, existing);
            definition.Version = currentVersion + 1;
            definition.SchemaVersion = _migrator.CurrentVersion;
            definition.UpdatedAt = DateTime.Now;

            var document = ToDocument(kind, definition);
            _repository.Save(document);
            // Copy-on-write: publish a new list so concurrent readers never see a mutated collection.
            var updated = new List<T>(list);
            if (existingIndex >= 0) updated[existingIndex] = definition;
            else updated.Add(definition);
            setList(updated);

            var ctx = ChangeContext.Current;
            var effectiveAction = action ?? (existing is null ? "create" : "update");
            var after = document.ToJsonObject();
            _snapshots[SnapshotKey(kind, definition.Id)] = after.ToJsonString();
            try
            {
                _repository.AppendHistory(new DefinitionHistoryEntry(
                    kind, definition.Id, definition.Version, definition.UpdatedAt, ctx?.Actor, effectiveAction,
                    after.DeepClone()));
                _repository.AppendAudit(new AuditEntry(
                    NewAuditId(), definition.UpdatedAt, ctx?.Actor, ctx?.Role, effectiveAction,
                    kind, definition.Id, definition.Name, definition.Project,
                    DefinitionDiff.Compare(before, after)));
            }
            catch (Exception)
            {
                // History / audit are best-effort: a failure there must never lose the save.
            }
            return definition;
        }
    }

    private bool DeleteCore<T>(DefinitionKind kind, Func<List<T>> getList, Action<List<T>> setList,
        string id) where T : class, IDefinition
    {
        lock (_gate)
        {
            var list = getList();
            var existing = list.FirstOrDefault(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            if (existing is null) return false;
            var updated = new List<T>(list.Count);
            var removed = false;
            foreach (var item in list)
            {
                if (string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase))
                {
                    removed = true;
                    continue;
                }
                updated.Add(item);
            }
            if (!removed) return false;
            _repository.Delete(kind, id);
            setList(updated);

            try
            {
                var ctx = ChangeContext.Current;
                var before = PreviousSnapshot(kind, existing.Id, existing);
                _snapshots.Remove(SnapshotKey(kind, existing.Id));
                _repository.AppendAudit(new AuditEntry(
                    NewAuditId(), DateTime.Now, ctx?.Actor, ctx?.Role, "delete",
                    kind, existing.Id, existing.Name, ProjectDefaults.Normalize(existing.Project),
                    DefinitionDiff.Compare(before, null)));
            }
            catch (Exception)
            {
                // Audit is best-effort; the delete itself already succeeded.
            }
            return true;
        }
    }

    private void AddProject(ProjectDefinition project) =>
        Projects = new List<ProjectDefinition>(Projects) { project };

    private bool RemoveProject(ProjectDefinition project)
    {
        var updated = new List<ProjectDefinition>(Projects);
        if (!updated.Remove(project)) return false;
        Projects = updated;
        return true;
    }

    /// <summary>
    /// Restores the body of one history version as a new version (going through the normal
    /// version bump, history and audit path with action <c>rollback</c>). Returns null when the
    /// definition or the requested version does not exist.
    /// </summary>
    public object? Rollback(DefinitionKind kind, string id, int targetVersion)
    {
        lock (_gate)
        {
            DefinitionHistoryEntry? target;
            try
            {
                target = _repository.LoadHistory(kind, id)
                    .FirstOrDefault(entry => entry.Version == targetVersion);
            }
            catch (Exception)
            {
                target = null;
            }
            if (target is null) return null;

            return kind switch
            {
                DefinitionKind.DataSource => RollbackOne(kind, id, target, () => DataSources, value => DataSources = value),
                DefinitionKind.Metric => RollbackOne(kind, id, target, () => Metrics, value => Metrics = value),
                DefinitionKind.Table => RollbackOne(kind, id, target, () => Tables, value => Tables = value),
                DefinitionKind.TableLayout => RollbackOne(kind, id, target, () => TableLayouts, value => TableLayouts = value),
                DefinitionKind.Template => RollbackOne(kind, id, target, () => Templates, value => Templates = value),
                DefinitionKind.Dashboard => RollbackOne(kind, id, target, () => Dashboards, value => Dashboards = value),
                DefinitionKind.Parameter => RollbackOne(kind, id, target, () => Parameters, value => Parameters = value),
                DefinitionKind.Schedule => RollbackOne(kind, id, target, () => Schedules, value => Schedules = value),
                DefinitionKind.Alert => RollbackOne(kind, id, target, () => Alerts, value => Alerts = value),
                DefinitionKind.MetricSnapshotSchedule => RollbackOne(kind, id, target,
                    () => MetricSnapshotSchedules, value => MetricSnapshotSchedules = value),
                DefinitionKind.DatabaseConnection => RollbackOne(kind, id, target,
                    () => DatabaseConnections, value => DatabaseConnections = value),
                _ => null
            };
        }
    }

    private T RollbackOne<T>(DefinitionKind kind, string id, DefinitionHistoryEntry target,
        Func<List<T>> getList, Action<List<T>> setList)
        where T : class, IDefinition
    {
        var current = getList().FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
        if (current is null) throw new InvalidOperationException("内容不存在，无法回滚。");

        T? restored;
        try
        {
            restored = target.Body.Deserialize<T>(Json.Options);
        }
        catch (JsonException)
        {
            throw new InvalidOperationException("历史版本无法解析，不能回滚。");
        }
        if (restored is null) throw new InvalidOperationException("历史版本无法解析，不能回滚。");

        restored.Id = current.Id;
        restored.Version = current.Version; // passes the optimistic check; SaveCore bumps to current + 1
        restored.UpdatedAt = current.UpdatedAt;
        restored.SchemaVersion = _migrator.CurrentVersion;
        return SaveCore(kind, restored, getList, setList, "rollback");
    }

    /// <summary>History snapshots of one definition, newest version first (empty when unknown).</summary>
    public IReadOnlyList<DefinitionHistoryEntry> History(DefinitionKind kind, string id)
    {
        try
        {
            return _repository.LoadHistory(kind, id);
        }
        catch (Exception)
        {
            return Array.Empty<DefinitionHistoryEntry>();
        }
    }

    /// <summary>Recent audit entries, newest first.</summary>
    public IReadOnlyList<AuditEntry> AuditLog(int limit) => _repository.LoadAudit(limit);

    /// <summary>Appends a non-document audit entry (tenant profile, memberships, roles).</summary>
    public void RecordAudit(string action, string? entityId = null, string? entityName = null,
        string? project = null, DefinitionKind? kind = null, IReadOnlyList<AuditChange>? changes = null)
    {
        try
        {
            var ctx = ChangeContext.Current;
            _repository.AppendAudit(new AuditEntry(
                NewAuditId(), DateTime.Now, ctx?.Actor, ctx?.Role, action,
                kind, entityId, entityName, project, changes ?? Array.Empty<AuditChange>()));
        }
        catch (Exception)
        {
            // Audit is best-effort.
        }
    }

    private static string NewAuditId() => "a_" + Guid.NewGuid().ToString("N")[..12];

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
            item.SchemaVersion = document.SchemaVersion < DefinitionSchema.InitialVersion
                ? DefinitionSchema.InitialVersion
                : document.SchemaVersion;
            if (item is TemplateDefinition template && template.UploadedAt == default)
                template.UploadedAt = document.UpdatedAt;
            item.UpdatedAt = document.UpdatedAt;
            list.Add(item);
        }
        return list;
    }

    private DefinitionDocument ToDocument<T>(DefinitionKind kind, T definition) where T : class, IDefinition =>
        new(kind,
            definition.Id,
            definition.Name,
            ProjectDefaults.Normalize(definition.Project),
            definition.Version,
            definition.SchemaVersion <= 0 ? _migrator.CurrentVersion : definition.SchemaVersion,
            definition.UpdatedAt,
            JsonSerializer.SerializeToNode(definition, Json.Options) ?? new JsonObject());

    private void AddDocuments<T>(List<DefinitionDocument> documents, DefinitionKind kind, List<T> list)
        where T : class, IDefinition
    {
        foreach (var item in list)
        {
            if (item.Version <= 0) item.Version = 1;
            if (item.SchemaVersion <= 0) item.SchemaVersion = _migrator.CurrentVersion;
            if (item.UpdatedAt == default) item.UpdatedAt = DateTime.Now;
            documents.Add(ToDocument(kind, item));
        }
    }
}

/// <summary>One folder bucket: how many definitions of a kind sit in it (empty name = 未分类).</summary>
public sealed record FolderInfo(string Kind, string Project, string Name, int Count);
