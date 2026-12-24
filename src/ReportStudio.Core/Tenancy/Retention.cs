using Microsoft.Data.Sqlite;
using ReportStudio.Storage;

namespace ReportStudio.Tenancy;

/// <summary>Outcome of one retention sweep over a tenant folder.</summary>
public readonly record struct PurgeResult(int Removed, int Kept);

/// <summary>
/// Retention policy for a tenant's blobs and temp files.
/// <para>
/// Uploaded data files are datasource inputs, not scratch files: a datasource stores the
/// reference it was created from and metrics, tables and templates read through it. Deleting
/// such a file silently breaks the datasource, so the upload sweep only removes files that no
/// datasource references any more.
/// </para>
/// </summary>
public static class RetentionPolicy
{
    /// <summary>
    /// Names of the uploads the tenant's datasources / shared connection profiles still read
    /// (Excel <c>filePath</c> / <c>extraFiles</c> plus the database file of a SQLite source,
    /// including a SQLite file supplied by a reusable <see cref="DatabaseConnection"/>).
    /// </summary>
    public static HashSet<string> ReferencedUploads(ReportStore store, IDataFileStore files)
    {
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Shared database connection profiles own their SQLite file even before a datasource
        // references them; deleting it would break every datasource that selects the profile.
        foreach (var connection in store.DatabaseConnections ?? new List<Models.DatabaseConnection>())
        {
            Keep(connection.FilePath);
            if (string.Equals(connection.Type, "sqlite", StringComparison.OrdinalIgnoreCase))
                Keep(SqliteFileOf(connection.ConnectionString));
        }

        foreach (var source in store.DataSources)
        {
            // A datasource may take its database type / file / connection string from a shared
            // profile; inspect the effective definition, falling back to the raw fields when the
            // profile is missing (the caller will report that separately, not lose the file).
            var effective = source;
            if (!string.IsNullOrWhiteSpace(source.ConnectionId))
            {
                try { effective = store.ResolveDataSource(source); }
                catch (InvalidOperationException) { effective = source; }
            }

            Keep(effective.FilePath);
            foreach (var extra in effective.ExtraFiles ?? new List<string>())
                Keep(extra);
            if (effective.IsSqlite) Keep(SqliteFileOf(effective.ConnectionString));
        }
        return keep;

        void Keep(string? reference)
        {
            if (string.IsNullOrWhiteSpace(reference)) return;
            if (files.TryGetUploadName(reference, out var name)) keep.Add(name);
        }
    }

    /// <summary>
    /// Deletes blobs older than <paramref name="cutoff"/>, skipping the names in
    /// <paramref name="keep"/>. A blob that cannot be deleted is counted as kept.
    /// </summary>
    public static PurgeResult Purge(IBlobStore blobs, BlobArea area, DateTime cutoff, IReadOnlySet<string>? keep = null)
    {
        var removed = 0;
        var kept = 0;
        foreach (var blob in blobs.List(area))
        {
            if (keep is not null && keep.Contains(blob.Name))
            {
                kept++;
                continue;
            }
            if (blob.LastWriteTime >= cutoff) continue;

            blobs.Delete(area, blob.Name);
            if (blobs.Exists(area, blob.Name)) kept++;
            else removed++;
        }
        return new PurgeResult(removed, kept);
    }


    private static string? SqliteFileOf(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString)) return null;
        try
        {
            var builder = new SqliteConnectionStringBuilder(connectionString);
            var dataSource = builder.DataSource;
            return string.IsNullOrWhiteSpace(dataSource) || dataSource == ":memory:" ? null : dataSource;
        }
        catch
        {
            return null;
        }
    }
}
