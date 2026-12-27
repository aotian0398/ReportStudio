using System.Text.Json.Nodes;
using ReportStudio.Models;

namespace ReportStudio.Storage.Persistence;

/// <summary>
/// One step of the sequential definition schema migration chain. A null <see cref="Kind"/>
/// applies to every definition kind; otherwise only documents of that kind are upgraded.
/// </summary>
public sealed record DefinitionMigration(
    int FromVersion,
    int ToVersion,
    DefinitionKind? Kind,
    Func<JsonObject, JsonObject> Apply);

/// <summary>
/// Upgrades stored definition documents from their recorded <c>schemaVersion</c> to
/// <see cref="CurrentVersion"/> one step at a time. The chain is ordered and each step must move
/// a document forward; a missing step leaves the document at the last reached version (never
/// drops or corrupts it) so a future release can add the migration later.
/// </summary>
public sealed class DefinitionMigrator
{
    public static DefinitionMigrator Default { get; } =
        new(DefinitionSchema.CurrentVersion, Array.Empty<DefinitionMigration>());

    private readonly DefinitionMigration[] _migrations;

    public DefinitionMigrator(int currentVersion, IEnumerable<DefinitionMigration> migrations)
    {
        if (currentVersion < DefinitionSchema.InitialVersion)
            throw new ArgumentOutOfRangeException(nameof(currentVersion));
        CurrentVersion = currentVersion;
        _migrations = migrations.OrderBy(m => m.FromVersion).ToArray();
        foreach (var migration in _migrations)
        {
            if (migration.FromVersion < DefinitionSchema.InitialVersion || migration.ToVersion <= migration.FromVersion)
                throw new ArgumentException(
                    $"定义迁移步骤必须向前推进：{migration.FromVersion} → {migration.ToVersion}", nameof(migrations));
        }

        var duplicates = _migrations
            .GroupBy(m => (m.FromVersion, m.Kind))
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicates is not null)
            throw new ArgumentException(
                $"同一个起始版本存在重复的定义迁移：{duplicates.Key.FromVersion} / {duplicates.Key.Kind}", nameof(migrations));
    }

    public int CurrentVersion { get; }

    public IReadOnlyList<DefinitionMigration> Migrations => _migrations;

    /// <summary>
    /// Applies the chain to <paramref name="document"/>. Returns true when at least one step ran
    /// and <paramref name="migrated"/> carries the upgraded body and schema version.
    /// </summary>
    public bool TryMigrate(DefinitionDocument document, out DefinitionDocument migrated)
    {
        migrated = document;
        var version = document.SchemaVersion < DefinitionSchema.InitialVersion
            ? DefinitionSchema.InitialVersion
            : document.SchemaVersion;
        if (version >= CurrentVersion) return false;

        var body = document.Body.DeepClone() as JsonObject ?? new JsonObject();
        var changed = false;
        while (version < CurrentVersion)
        {
            var step = _migrations.FirstOrDefault(m =>
                m.FromVersion == version && (m.Kind is null || m.Kind == document.Kind));
            if (step is null) break;
            body = step.Apply(body) ?? body;
            version = step.ToVersion;
            changed = true;
        }

        if (!changed) return false;
        migrated = document with { SchemaVersion = version, Body = body };
        return true;
    }
}
