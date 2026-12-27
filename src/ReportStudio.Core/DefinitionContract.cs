namespace ReportStudio.Models;

/// <summary>
/// Version of the stored definition document format. Legacy documents (written before the field
/// existed) are treated as version 1; <see cref="Storage.Persistence.DefinitionMigrator"/>
/// upgrades them step by step on load and writes the upgraded document back.
/// </summary>
public static class DefinitionSchema
{
    public const int InitialVersion = 1;
    public const int CurrentVersion = 1;
}

/// <summary>
/// Common shape of every stored definition (datasource, metric, table, template, dashboard).
/// <see cref="Version"/> is the optimistic-concurrency token: the API returns it on read and
/// the client sends it back on write; a stale value produces a 409 instead of overwriting
/// someone else's edit. <see cref="SchemaVersion"/> is the document-format version, independent
/// of the optimistic-concurrency counter.
/// </summary>
public interface IDefinition
{
    string Id { get; set; }
    string Name { get; set; }
    string Project { get; set; }

    /// <summary>
    /// Optional folder inside the project (a grouping label, not a separate entity).
    /// Null / empty means "未分类".
    /// </summary>
    string? Folder { get; set; }

    int Version { get; set; }

    /// <summary>Document-format version used by the sequential definition migrator.</summary>
    int SchemaVersion { get; set; }

    DateTime UpdatedAt { get; set; }
}
