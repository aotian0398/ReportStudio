using System.Data.Common;
using ClickHouse.Client.ADO;
using Microsoft.Data.SqlClient;
using MySqlConnector;
using Npgsql;
using ReportStudio.Models;

namespace ReportStudio.Data.Providers;

// ---------------------------------------------------------------- dialects

/// <summary>SQL Server: bracket identifiers, <c>TOP (n)</c>, <c>FLOAT</c> casts.</summary>
public sealed class SqlServerDialect : AnsiSqlDialect
{
    public SqlServerDialect() : base("sqlserver")
    {
    }

    public override string TextType => "VARCHAR";
    public override string DoubleType => "FLOAT";

    public override string QuoteIdentifier(string name) =>
        "[" + (name ?? "").Replace("]", "]]") + "]";

    public override string ApplyLimit(string sql, int limit) =>
        $"SELECT TOP ({limit}) * FROM ({sql}) AS __rs_limited";

    public override string ListTablesSql =>
        "SELECT table_name FROM INFORMATION_SCHEMA.TABLES " +
        "WHERE TABLE_TYPE IN ('BASE TABLE','VIEW') AND TABLE_SCHEMA = SCHEMA_NAME() ORDER BY table_name";
}

/// <summary>Oracle: derived tables cannot use <c>AS</c>, row limits use <c>ROWNUM</c>, floats are <c>BINARY_DOUBLE</c>.</summary>
public sealed class OracleDialect : AnsiSqlDialect
{
    public OracleDialect() : base("oracle")
    {
    }

    public override string TextType => "VARCHAR2(4000)";
    public override string DoubleType => "BINARY_DOUBLE";
    public override string TableAliasSeparator => " ";

    public override string ApplyLimit(string sql, int limit) =>
        $"SELECT * FROM ({sql}) __rs_limited WHERE ROWNUM <= {limit}";

    public override string ListTablesSql => "SELECT table_name FROM user_tables ORDER BY table_name";
}

/// <summary>Dameng (DM8): Oracle-style identifiers/aliases, <c>LIMIT</c>, user_tables catalog.</summary>
public sealed class DamengDialect : AnsiSqlDialect
{
    public DamengDialect() : base("dameng")
    {
    }

    public override string TableAliasSeparator => " ";

    public override string ApplyLimit(string sql, int limit) =>
        $"SELECT * FROM ({sql}) __rs_limited LIMIT {limit}";

    public override string ListTablesSql => "SELECT table_name FROM user_tables ORDER BY table_name";
}

/// <summary>KingbaseES: PostgreSQL wire protocol and catalog.</summary>
public sealed class KingbaseDialect : AnsiSqlDialect
{
    public KingbaseDialect() : base("kingbase")
    {
    }

    public override string DoubleType => "DOUBLE PRECISION";
}

/// <summary>OceanBase (MySQL mode): backtick identifiers and SHOW TABLES.</summary>
public sealed class OceanBaseDialect : MySqlDialect
{
    public OceanBaseDialect() : base("oceanbase")
    {
    }
}

/// <summary>Apache Doris: MySQL protocol (backticks, SHOW TABLES).</summary>
public sealed class DorisDialect : MySqlDialect
{
    public DorisDialect() : base("doris")
    {
    }
}

/// <summary>StarRocks: MySQL protocol (backticks, SHOW TABLES).</summary>
public sealed class StarRocksDialect : MySqlDialect
{
    public StarRocksDialect() : base("starrocks")
    {
    }
}

/// <summary>ClickHouse: <c>system.tables</c> catalog, <c>String</c>/<c>Float64</c> casts, LIKE stays in memory.</summary>
public sealed class ClickHouseDialect : AnsiSqlDialect
{
    public ClickHouseDialect() : base("clickhouse")
    {
    }

    public override string TextType => "String";
    public override string DoubleType => "Float64";

    public override string ListTablesSql =>
        "SELECT name FROM system.tables WHERE database = currentDatabase() ORDER BY name";

    public override string? LikeExpression(string quotedColumn, string value, LikeMode mode) => null;
}

// ---------------------------------------------------------------- providers

/// <summary>Microsoft SQL Server through Microsoft.Data.SqlClient (bundled).</summary>
public sealed class SqlServerProvider : IDatabaseProvider
{
    private readonly SqlServerDialect _dialect = new();

    public string Id => "sqlserver";
    public string DisplayName => "SQL Server";
    public string Kind => "database";
    public IReadOnlyList<string> Aliases { get; } = new[] { "mssql", "sql-server", "sqlserver2019" };
    public ISqlDialect Dialect => _dialect;
    public string ConnectionHint => "请填写 SQL Server 连接字符串。";
    public ConnectorCapabilities Capabilities { get; } = new()
    {
        Enterprise = true,
        DriverHint = "Microsoft.Data.SqlClient（已内置）"
    };

    public DbConnection CreateConnection(DataSourceDefinition source, Func<string, string> leaseFile)
    {
        if (string.IsNullOrWhiteSpace(source.ConnectionString)) throw new InvalidOperationException(ConnectionHint);
        return new SqlConnection(source.ConnectionString);
    }
}

/// <summary>ClickHouse through ClickHouse.Client (bundled, HTTP protocol).</summary>
public sealed class ClickHouseProvider : IDatabaseProvider
{
    private readonly ClickHouseDialect _dialect = new();

    public string Id => "clickhouse";
    public string DisplayName => "ClickHouse";
    public string Kind => "database";
    public IReadOnlyList<string> Aliases { get; } = new[] { "ch", "click-house" };
    public ISqlDialect Dialect => _dialect;
    public string ConnectionHint => "请填写 ClickHouse 连接字符串（如 Host=localhost;Port=8123;Database=default;Username=default;Password=）。";
    public ConnectorCapabilities Capabilities { get; } = new()
    {
        Enterprise = true,
        DriverHint = "ClickHouse.Client（已内置，HTTP 协议）"
    };

    public DbConnection CreateConnection(DataSourceDefinition source, Func<string, string> leaseFile)
    {
        if (string.IsNullOrWhiteSpace(source.ConnectionString)) throw new InvalidOperationException(ConnectionHint);
        return new ClickHouseConnection(source.ConnectionString);
    }
}

/// <summary>KingbaseES (人大金仓) over the PostgreSQL protocol via Npgsql.</summary>
public sealed class KingbaseProvider : IDatabaseProvider
{
    private readonly KingbaseDialect _dialect = new();

    public string Id => "kingbase";
    public string DisplayName => "人大金仓（KingbaseES）";
    public string Kind => "database";
    public IReadOnlyList<string> Aliases { get; } = new[] { "kingbasees", "kb", "kingbase8" };
    public ISqlDialect Dialect => _dialect;
    public string ConnectionHint => "请填写人大金仓连接字符串（PostgreSQL 协议，默认端口 54321）。";
    public ConnectorCapabilities Capabilities { get; } = new()
    {
        Enterprise = true,
        DriverHint = "PostgreSQL 协议（Npgsql，已内置）"
    };

    public DbConnection CreateConnection(DataSourceDefinition source, Func<string, string> leaseFile)
    {
        if (string.IsNullOrWhiteSpace(source.ConnectionString)) throw new InvalidOperationException(ConnectionHint);
        return new NpgsqlConnection(source.ConnectionString);
    }
}

/// <summary>OceanBase / Doris / StarRocks over the MySQL protocol via MySqlConnector.</summary>
public sealed class MySqlProtocolProvider : IDatabaseProvider
{
    public MySqlProtocolProvider(string id, string displayName, ISqlDialect dialect, string connectionHint,
        string driverHint, params string[] aliases)
    {
        Id = id;
        DisplayName = displayName;
        Dialect = dialect;
        ConnectionHint = connectionHint;
        Aliases = aliases;
        Capabilities = new ConnectorCapabilities { Enterprise = true, DriverHint = driverHint };
    }

    public string Id { get; }
    public string DisplayName { get; }
    public string Kind => "database";
    public IReadOnlyList<string> Aliases { get; }
    public ISqlDialect Dialect { get; }
    public string ConnectionHint { get; }
    public ConnectorCapabilities Capabilities { get; }

    public DbConnection CreateConnection(DataSourceDefinition source, Func<string, string> leaseFile)
    {
        if (string.IsNullOrWhiteSpace(source.ConnectionString)) throw new InvalidOperationException(ConnectionHint);
        return new MySqlConnection(source.ConnectionString);
    }
}

/// <summary>
/// Connectors that rely on a vendor ADO.NET driver resolved at runtime (the driver assembly is not
/// bundled, typically because of its license): Dameng (<c>Dm.DmConnection</c>) and Oracle
/// (<c>Oracle.ManagedDataAccess.Client.OracleConnection</c>). Deploy the driver assembly next to
/// the application and it is picked up automatically.
/// </summary>
public sealed class ExternalDriverProvider : IDatabaseProvider
{
    private readonly string[] _typeNames;

    public ExternalDriverProvider(string id, string displayName, ISqlDialect dialect, string connectionHint,
        ConnectorCapabilities capabilities, string[] typeNames, params string[] aliases)
    {
        Id = id;
        DisplayName = displayName;
        Dialect = dialect;
        ConnectionHint = connectionHint;
        Capabilities = capabilities;
        _typeNames = typeNames;
        Aliases = aliases;
    }

    public string Id { get; }
    public string DisplayName { get; }
    public string Kind => "database";
    public IReadOnlyList<string> Aliases { get; }
    public ISqlDialect Dialect { get; }
    public string ConnectionHint { get; }
    public ConnectorCapabilities Capabilities { get; }

    public DbConnection CreateConnection(DataSourceDefinition source, Func<string, string> leaseFile)
    {
        if (string.IsNullOrWhiteSpace(source.ConnectionString)) throw new InvalidOperationException(ConnectionHint);
        foreach (var typeName in _typeNames)
        {
            var type = Resolve(typeName);
            if (type is null) continue;
            if (Activator.CreateInstance(type, source.ConnectionString) is DbConnection connection) return connection;
            if (Activator.CreateInstance(type) is DbConnection empty)
            {
                empty.ConnectionString = source.ConnectionString;
                return empty;
            }
        }
        var names = string.Join(" / ", _typeNames.Select(name => name.Split(',')[0].Trim()));
        throw new InvalidOperationException(
            $"未找到{DisplayName}的 .NET 驱动，请将对应 ADO.NET 驱动（{names}）部署到应用目录后重试。");
    }

    private static Type? Resolve(string typeName)
    {
        var type = Type.GetType(typeName, throwOnError: false);
        if (type is not null) return type;
        var fullName = typeName.Split(',')[0].Trim();
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            try
            {
                type = assembly.GetType(fullName, throwOnError: false);
                if (type is not null) return type;
            }
            catch
            {
                // Dynamic / unloadable assemblies are skipped.
            }
        }
        return null;
    }
}

/// <summary>Built-in enterprise connector pack (gated by the <c>connectors.enterprise</c> feature flag).</summary>
public static class EnterpriseConnectors
{
    public static readonly string[] Ids =
    {
        "sqlserver", "oracle", "dameng", "kingbase", "oceanbase", "clickhouse", "doris", "starrocks"
    };

    public static IEnumerable<IDataSourceProvider> Create() => new IDataSourceProvider[]
    {
        new SqlServerProvider(),
        new KingbaseProvider(),
        new MySqlProtocolProvider("oceanbase", "OceanBase（MySQL 模式）", new OceanBaseDialect(),
            "请填写 OceanBase 连接字符串（MySQL 模式，默认端口 2881）。", "MySQL 协议（MySqlConnector，已内置）", "ob"),
        new MySqlProtocolProvider("doris", "Apache Doris", new DorisDialect(),
            "请填写 Doris 连接字符串（MySQL 协议，默认端口 9030）。", "MySQL 协议（MySqlConnector，已内置）", "apachedoris"),
        new MySqlProtocolProvider("starrocks", "StarRocks", new StarRocksDialect(),
            "请填写 StarRocks 连接字符串（MySQL 协议，默认端口 9030）。", "MySQL 协议（MySqlConnector，已内置）", "sr"),
        new ClickHouseProvider(),
        new ExternalDriverProvider(
            "dameng", "达梦数据库（DM）", new DamengDialect(),
            "请填写达梦连接字符串（如 Server=localhost;Port=5236;User Id=SYSDBA;Password=...;）。",
            new ConnectorCapabilities
            {
                Enterprise = true, ExternalDriver = true,
                DriverHint = "需要部署达梦官方 .NET 驱动（DmProvider / Dm.DmConnection）"
            },
            new[] { "Dm.DmConnection, DmProvider", "Dm.DmConnection, Dm" },
            "dm", "dm8", "damengdb"),
        new ExternalDriverProvider(
            "oracle", "Oracle", new OracleDialect(),
            "请填写 Oracle 连接字符串（如 User Id=system;Password=...;Data Source=localhost:1521/ORCL）。",
            new ConnectorCapabilities
            {
                Enterprise = true, ExternalDriver = true,
                DriverHint = "需要部署 Oracle 官方 .NET 驱动（Oracle.ManagedDataAccess.Client.OracleConnection）"
            },
            new[]
            {
                "Oracle.ManagedDataAccess.Client.OracleConnection, Oracle.ManagedDataAccess",
                "Oracle.ManagedDataAccess.Client.OracleConnection, Oracle.ManagedDataAccess.Core"
            },
            "ora")
    };
}
