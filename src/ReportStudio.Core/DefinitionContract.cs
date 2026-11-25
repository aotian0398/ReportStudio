namespace ReportStudio.Models;

/// <summary>
/// Common shape of every stored definition (datasource, metric, table, template, dashboard).
/// <see cref="Version"/> is the optimistic-concurrency token: the API returns it on read and
/// the client sends it back on write; a stale value produces a 409 instead of overwriting
/// someone else's edit.
/// </summary>
public interface IDefinition
{
    string Id { get; set; }
    string Name { get; set; }
    string Project { get; set; }
    int Version { get; set; }
    DateTime UpdatedAt { get; set; }
}
