using System.Data.Common;
using Microsoft.Data.Sqlite;
using MySqlConnector;
using Npgsql;
using ReportStudio.Models;

namespace ReportStudio.Data.Providers;

/// <summary>
/// The registry of datasource kinds. Everything that used to be a scattered
/// <c>if (type == "mysql")</c> goes through here, so supporting a new database is a new
/// <see cref="IDatabaseProvider"/> plus a <see cref="Register"/> call.
/// </summary>
public static class DataSourceProviders
{
    private static readonly object Gate = new();
    private static readonly List<IDataSourceProvider> Items = CreateItems();

    private static List<IDataSourceProvider> CreateItems()
    {
        var items = new List<IDataSourceProvider>
        {
            new SimpleProvider("excel", "Excel 工作簿", "file", "xlsx", "xlsm", "file", "upload"),
            new SqliteProvider(),
            new MySqlProvider(),
            new PostgresProvider()
        };
        items.AddRange(EnterpriseConnectors.Create());
        items.Add(new SimpleProvider("derived", "派生数据源（SQL）", "computed", "source", "datasource", "sqlscript"));
        items.Add(new SimpleProvider("inline", "手填表格", "computed", "manual", "handwritten", "rows", "手填"));
        return items;
    }

    /// <summary>Every known provider, in UI order.</summary>
    public static IReadOnlyList<IDataSourceProvider> All
    {
        get { lock (Gate) return Items.ToList(); }
    }

    public static IReadOnlyList<IDatabaseProvider> Databases =>
        All.OfType<IDatabaseProvider>().ToList();

    /// <summary>Adds or replaces a provider (plugins / tests).</summary>
    public static void Register(IDataSourceProvider provider)
    {
        if (provider is null) throw new ArgumentNullException(nameof(provider));
        lock (Gate)
        {
            Items.RemoveAll(item => string.Equals(item.Id, provider.Id, StringComparison.OrdinalIgnoreCase));
            Items.Add(provider);
        }
    }

    /// <summary>Removes a provider (used by tests and plugins that unload).</summary>
    public static void Unregister(string id)
    {
        lock (Gate) Items.RemoveAll(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The canonical type id for any accepted spelling; unknown types fall back to excel.</summary>
    public static string Normalize(string? type)
    {
        var key = (type ?? "").Trim().ToLowerInvariant();
        if (key.Length == 0) return "excel";
        lock (Gate)
        {
            foreach (var provider in Items)
            {
                if (string.Equals(provider.Id, key, StringComparison.OrdinalIgnoreCase)) return provider.Id;
                if (provider.Aliases.Any(alias => string.Equals(alias, key, StringComparison.OrdinalIgnoreCase)))
                    return provider.Id;
            }
        }
        return "excel";
    }

    public static IDataSourceProvider? Find(string? type)
    {
        var id = Normalize(type);
        lock (Gate)
            return Items.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The database provider for a type, or null when the type is not a database.</summary>
    public static IDatabaseProvider? FindDatabase(string? type) => Find(type) as IDatabaseProvider;

    public static bool IsDatabase(string? type) => FindDatabase(type) is not null;

    /// <summary>True when the type belongs to the enterprise connector pack (gated by connectors.enterprise).</summary>
    public static bool IsEnterprise(string? type) => FindDatabase(type)?.Capabilities.Enterprise == true;

    /// <summary>True when a canonical provider id is one of the built-in enterprise connectors.</summary>
    public static bool IsEnterpriseId(string? id) =>
        EnterpriseConnectors.Ids.Contains((id ?? "").Trim(), StringComparer.OrdinalIgnoreCase);

    /// <summary>Dialect of a type; ANSI when the type is not a database.</summary>
    public static ISqlDialect DialectFor(string? type) =>
        FindDatabase(type)?.Dialect ?? new AnsiSqlDialect("ansi");
}

/// <summary>SQLite database file (or a connection string pointing at one).</summary>
public sealed class SqliteProvider : IDatabaseProvider
{
    private readonly SqliteDialect _dialect = new();

    public string Id => "sqlite";
    public string DisplayName => "SQLite";
    public string Kind => "database";
    public IReadOnlyList<string> Aliases { get; } = new[] { "sqlite3", "db" };
    public ISqlDialect Dialect => _dialect;
    public string ConnectionHint => "请填写 SQLite 数据库文件路径。";

    public DbConnection CreateConnection(DataSourceDefinition source, Func<string, string> leaseFile)
    {
        var builder = new SqliteConnectionStringBuilder();
        if (!string.IsNullOrWhiteSpace(source.ConnectionString))
        {
            builder.ConnectionString = source.ConnectionString;
            if (!string.IsNullOrWhiteSpace(builder.DataSource) &&
                builder.DataSource != ":memory:" &&
                !Path.IsPathRooted(builder.DataSource))
                builder.DataSource = leaseFile(builder.DataSource);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(source.FilePath)) throw new InvalidOperationException(ConnectionHint);
            builder.DataSource = leaseFile(source.FilePath);
            builder.Mode = SqliteOpenMode.ReadOnly;
        }

        return new SqliteConnection(builder.ConnectionString);
    }
}

/// <summary>MySQL / MariaDB.</summary>
public sealed class MySqlProvider : IDatabaseProvider
{
    private readonly MySqlDialect _dialect = new();

    public string Id => "mysql";
    public string DisplayName => "MySQL / MariaDB";
    public string Kind => "database";
    public IReadOnlyList<string> Aliases { get; } = new[] { "mariadb" };
    public ISqlDialect Dialect => _dialect;
    public string ConnectionHint => "请填写 MySQL 连接字符串。";

    public DbConnection CreateConnection(DataSourceDefinition source, Func<string, string> leaseFile)
    {
        if (string.IsNullOrWhiteSpace(source.ConnectionString)) throw new InvalidOperationException(ConnectionHint);
        return new MySqlConnection(source.ConnectionString);
    }
}

/// <summary>PostgreSQL.</summary>
public sealed class PostgresProvider : IDatabaseProvider
{
    private readonly AnsiSqlDialect _dialect = new("postgres");

    public string Id => "postgres";
    public string DisplayName => "PostgreSQL";
    public string Kind => "database";
    public IReadOnlyList<string> Aliases { get; } = new[] { "postgresql", "pgsql", "pg" };
    public ISqlDialect Dialect => _dialect;
    public string ConnectionHint => "请填写 PostgreSQL 连接字符串。";

    public DbConnection CreateConnection(DataSourceDefinition source, Func<string, string> leaseFile)
    {
        if (string.IsNullOrWhiteSpace(source.ConnectionString)) throw new InvalidOperationException(ConnectionHint);
        return new NpgsqlConnection(source.ConnectionString);
    }
}
