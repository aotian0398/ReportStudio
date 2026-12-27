using Npgsql;
using ReportStudio.Features;

namespace ReportStudio.Storage.Persistence.Postgres;

/// <summary>Feature flag overrides stored in the <c>feature_flag</c> table (multi-instance hosts).</summary>
public sealed class PostgresFeatureFlagRepository : IFeatureFlagRepository
{
    private readonly PostgresDatabase _database;

    public PostgresFeatureFlagRepository(PostgresDatabase database) => _database = database;

    public IReadOnlyDictionary<string, FeatureFlagOverride> Load()
    {
        var result = new Dictionary<string, FeatureFlagOverride>(StringComparer.OrdinalIgnoreCase);
        using var connection = _database.Open();
        using var command = new NpgsqlCommand("select key, enabled, updated_at, updated_by from feature_flag", connection);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            result[reader.GetString(0)] = new FeatureFlagOverride
            {
                Enabled = reader.GetBoolean(1),
                UpdatedAt = PostgresDatabase.FromDb(reader.GetDateTime(2)),
                UpdatedBy = reader.IsDBNull(3) ? null : reader.GetString(3)
            };
        }
        return result;
    }

    public void Save(string key, bool enabled, DateTime updatedAt, string? updatedBy)
    {
        using var connection = _database.Open();
        using var command = new NpgsqlCommand(
            "insert into feature_flag (key, enabled, updated_at, updated_by) " +
            "values (@key, @enabled, @updated_at, @updated_by) " +
            "on conflict (key) do update set enabled = excluded.enabled, " +
            "updated_at = excluded.updated_at, updated_by = excluded.updated_by", connection);
        command.Parameters.AddWithValue("@key", key);
        command.Parameters.AddWithValue("@enabled", enabled);
        command.Parameters.AddWithValue("@updated_at", PostgresDatabase.ToDb(updatedAt));
        command.Parameters.AddWithValue("@updated_by", (object?)updatedBy ?? DBNull.Value);
        command.ExecuteNonQuery();
    }
}
