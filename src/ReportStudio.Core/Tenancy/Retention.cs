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
    /// Names of the uploads the tenant's datasources still read (Excel <c>filePath</c> /
    /// <c>extraFiles</c> plus the database file of a SQLite source).
    /// </summary>
    public static HashSet<string> ReferencedUploads(ReportStore store, IDataFileStore files)
    {
        var keep = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in store.DataSources)
        {
            Keep(source.FilePath);
            foreach (var extra in source.ExtraFiles ?? new List<string>())
                Keep(extra);
            if (source.IsSqlite) Keep(SqliteFileOf(source.ConnectionString));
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
