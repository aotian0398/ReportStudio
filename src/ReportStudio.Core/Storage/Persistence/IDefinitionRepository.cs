using System.Text.Json;
using System.Text.Json.Nodes;

namespace ReportStudio.Storage.Persistence;

/// <summary>The five kinds of definition a tenant owns.</summary>
public enum DefinitionKind
{
    DataSource,
    Metric,
    Table,
    TableLayout,
    Template,
    Dashboard,
    Project,
    Parameter,
    Schedule,
    Alert,
    MetricSnapshotSchedule,
    DatabaseConnection
}

/// <summary>
/// One stored definition: the envelope (id / name / project / version / timestamp) plus the
/// original document body. The envelope columns are authoritative — the body of an older
/// document may not carry them, so writers stamp them back in.
/// </summary>
public sealed record DefinitionDocument(
    DefinitionKind Kind,
    string Id,
    string Name,
    string Project,
    int Version,
    DateTime UpdatedAt,
    JsonNode Body)
{
    /// <summary>Body as a JSON object with the envelope fields stamped in (deep-copied).</summary>
    public JsonObject ToJsonObject()
    {
        var node = Body.DeepClone() as JsonObject ?? new JsonObject();
        node["id"] = Id;
        node["name"] = Name;
        node["project"] = Project;
        node["version"] = Version;
        node["updatedAt"] = UpdatedAt;
        return node;
    }
}

/// <summary>Someone else saved this definition after the client loaded it.</summary>
public sealed class DefinitionConflictException : Exception
{
    public DefinitionConflictException(DefinitionKind kind, string id, int currentVersion)
        : base($"「{id}」已被其他人修改（当前版本 {currentVersion}），请刷新后重试。")
    {
        Kind = kind;
        Id = id;
        CurrentVersion = currentVersion;
    }

    public DefinitionKind Kind { get; }
    public string Id { get; }
    public int CurrentVersion { get; }
}

/// <summary>
/// Persistence for the five definition documents of one tenant. Implementations:
/// <see cref="JsonDefinitionRepository"/> (one JSON array per kind, default) and
/// <see cref="Postgres.PostgresDefinitionRepository"/> (rows in the <c>definition</c> table).
/// </summary>
public interface IDefinitionRepository
{
    IReadOnlyList<DefinitionDocument> LoadAll();

    /// <summary>Inserts or replaces one definition by (kind, id).</summary>
    void Save(DefinitionDocument document);

    void Delete(DefinitionKind kind, string id);

    /// <summary>
    /// Writes all supplied documents. It does not remove definitions that are absent from
    /// the list — deleting goes through <see cref="Delete"/>.
    /// </summary>
    void SaveAll(IReadOnlyList<DefinitionDocument> documents);
}
