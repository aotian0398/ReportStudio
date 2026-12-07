using System.Data.Common;
using ReportStudio.Models;

namespace ReportStudio.Data.Providers;

/// <summary>
/// One kind of datasource. Database providers also create the connection and expose their SQL
/// dialect; file / computed providers only describe themselves so the API and UI can list every
/// supported type from one place.
/// </summary>
public interface IDataSourceProvider
{
    /// <summary>Canonical type id stored in the definition, e.g. <c>postgres</c>.</summary>
    string Id { get; }

    string DisplayName { get; }

    /// <summary>file | database | computed</summary>
    string Kind { get; }

    /// <summary>Accepted spellings normalized to <see cref="Id"/> (mariadb, pg, sqlite3, …).</summary>
    IReadOnlyList<string> Aliases { get; }
}

/// <summary>A provider that opens an ADO.NET connection to a database.</summary>
public interface IDatabaseProvider : IDataSourceProvider
{
    ISqlDialect Dialect { get; }

    /// <summary>Message shown when the definition has no connection string.</summary>
    string ConnectionHint { get; }

    /// <summary>
    /// Opens a connection. <paramref name="leaseFile"/> resolves (and leases) a workspace-relative
    /// file for the lifetime of the connection — used by file-backed databases such as SQLite.
    /// </summary>
    DbConnection CreateConnection(DataSourceDefinition source, Func<string, string> leaseFile);
}

/// <summary>Datasource kinds without a database connection.</summary>
public sealed class SimpleProvider : IDataSourceProvider
{
    public SimpleProvider(string id, string displayName, string kind, params string[] aliases)
    {
        Id = id;
        DisplayName = displayName;
        Kind = kind;
        Aliases = aliases;
    }

    public string Id { get; }
    public string DisplayName { get; }
    public string Kind { get; }
    public IReadOnlyList<string> Aliases { get; }
}
