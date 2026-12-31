using System.Data.Common;
using ReportStudio.Models;

namespace ReportStudio.Data.Providers;

/// <summary>Capability declaration for a connector (consumed by the API and the datasource editor).</summary>
public sealed class ConnectorCapabilities
{
    public static readonly ConnectorCapabilities Default = new();

    /// <summary>Connector supports SQL pushdown (filters / aggregation generated in the source dialect).</summary>
    public bool SqlPushdown { get; init; } = true;
    /// <summary>Connector lists tables / columns through the catalog instead of a query.</summary>
    public bool CatalogListing { get; init; } = true;
    /// <summary>Connector is file-backed (SQLite).</summary>
    public bool FileBacked { get; init; }
    /// <summary>Connector ships in the enterprise connector pack and is gated by the connectors.enterprise flag.</summary>
    public bool Enterprise { get; init; }
    /// <summary>Connector needs an external ADO.NET driver assembly that is not bundled.</summary>
    public bool ExternalDriver { get; init; }
    /// <summary>Optional note about the driver / wire protocol (shown in the editor).</summary>
    public string? DriverHint { get; init; }
}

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

    /// <summary>Optional capability declaration; basic providers use the defaults.</summary>
    ConnectorCapabilities Capabilities => ConnectorCapabilities.Default;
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
