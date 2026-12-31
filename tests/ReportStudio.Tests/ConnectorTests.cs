using System.Data.Common;
using ReportStudio.Data;
using ReportStudio.Data.Providers;
using ReportStudio.Models;
using Xunit;

namespace ReportStudio.Tests;

public sealed class ConnectorTests
{
    [Fact]
    public void Enterprise_connectors_are_registered_with_aliases_and_capabilities()
    {
        var ids = EnterpriseConnectors.Ids;
        Assert.Equal(8, ids.Length);
        foreach (var id in ids)
        {
            var provider = DataSourceProviders.FindDatabase(id);
            Assert.NotNull(provider);
            Assert.Equal(id, provider!.Id);
            Assert.Equal("database", provider.Kind);
            Assert.True(provider.Capabilities.Enterprise);
            Assert.False(string.IsNullOrWhiteSpace(provider.ConnectionHint));
            Assert.NotNull(provider.Dialect);
        }

        Assert.Equal("sqlserver", DataSourceProviders.Normalize("mssql"));
        Assert.Equal("dameng", DataSourceProviders.Normalize("dm8"));
        Assert.Equal("kingbase", DataSourceProviders.Normalize("kingbasees"));
        Assert.Equal("oceanbase", DataSourceProviders.Normalize("ob"));
        Assert.Equal("clickhouse", DataSourceProviders.Normalize("ch"));
        Assert.Equal("doris", DataSourceProviders.Normalize("apachedoris"));
        Assert.Equal("starrocks", DataSourceProviders.Normalize("sr"));
        Assert.Equal("oracle", DataSourceProviders.Normalize("ora"));

        Assert.True(DataSourceProviders.IsEnterprise("oracle"));
        Assert.True(DataSourceProviders.IsEnterpriseId("clickhouse"));
        Assert.False(DataSourceProviders.IsEnterprise("mysql"));
        Assert.False(DataSourceProviders.IsEnterpriseId("postgres"));
        Assert.False(DataSourceProviders.FindDatabase("mysql")!.Capabilities.Enterprise);
    }

    [Fact]
    public void Provider_dialects_declare_quoting_limits_and_types()
    {
        var sqlServer = new SqlServerDialect();
        Assert.Equal("[a]]b]", sqlServer.QuoteIdentifier("a]b"));
        Assert.Equal("SELECT TOP (5) * FROM (select 1) AS __rs_limited", sqlServer.ApplyLimit("select 1", 5));
        Assert.Contains("INFORMATION_SCHEMA.TABLES", sqlServer.ListTablesSql);
        Assert.Equal("FLOAT", sqlServer.DoubleType);
        Assert.Equal("[dbo].[orders]", sqlServer.QuoteTable("dbo.orders"));

        var oracle = new OracleDialect();
        Assert.Equal("SELECT * FROM (select 1) __rs_limited WHERE ROWNUM <= 10", oracle.ApplyLimit("select 1", 10));
        Assert.Equal(" ", oracle.TableAliasSeparator);
        Assert.Equal("VARCHAR2(4000)", oracle.TextType);
        Assert.Equal("BINARY_DOUBLE", oracle.DoubleType);
        Assert.Contains("user_tables", oracle.ListTablesSql);

        var clickHouse = new ClickHouseDialect();
        Assert.Equal("SELECT * FROM (select 1) AS __rs_limited LIMIT 3", clickHouse.ApplyLimit("select 1", 3));
        Assert.Equal("String", clickHouse.TextType);
        Assert.Equal("Float64", clickHouse.DoubleType);
        Assert.Null(clickHouse.LikeExpression("\"name\"", "x", LikeMode.Contains));
        Assert.Contains("system.tables", clickHouse.ListTablesSql);

        foreach (var mysqlLike in new ISqlDialect[] { new OceanBaseDialect(), new DorisDialect(), new StarRocksDialect() })
        {
            Assert.Equal("`a``b`", mysqlLike.QuoteIdentifier("a`b"));
            Assert.Equal("SHOW TABLES", mysqlLike.ListTablesSql);
            Assert.Equal("CHAR", mysqlLike.TextType);
            Assert.Equal("DOUBLE", mysqlLike.DoubleType);
        }
        Assert.Equal("mysql", new MySqlDialect().Id);
        Assert.Equal("oceanbase", new OceanBaseDialect().Id);
        Assert.Equal("DOUBLE PRECISION", new KingbaseDialect().DoubleType);

        var dameng = new DamengDialect();
        Assert.Equal("SELECT * FROM (select 1) __rs_limited LIMIT 2", dameng.ApplyLimit("select 1", 2));
        Assert.Equal(" ", dameng.TableAliasSeparator);
        Assert.Contains("user_tables", dameng.ListTablesSql);
    }

    [Fact]
    public void Pushdown_sql_uses_the_dialect_cast_types_and_alias_style()
    {
        static DataSourceDefinition Source(string type) => new()
        {
            Id = "ds_" + type,
            Name = "外部库",
            Type = type,
            ConnectionString = "Server=example;Database=db;",
            Table = "orders",
            Columns = new List<DataSourceColumn> { new() { Name = "amount", Type = "Number" } }
        };
        MetricDefinition Metric() => new()
        {
            Id = "m_total",
            Name = "总额",
            SourceId = "ds_sqlserver",
            Agg = "sum",
            Field = "amount"
        };

        var sqlServer = MetricSqlPushdown.TryBuild(Source("sqlserver"), Metric(), null, null, null, null, out _);
        Assert.NotNull(sqlServer);
        Assert.Contains("CAST([amount] AS FLOAT)", sqlServer);
        Assert.Contains("[orders]", sqlServer);

        var oracle = MetricSqlPushdown.TryBuild(Source("oracle"), Metric(), null, null, null, null, out _);
        Assert.NotNull(oracle);
        Assert.Contains("CAST(\"amount\" AS BINARY_DOUBLE)", oracle);
        Assert.Contains(") __rs_agg", oracle);
        Assert.DoesNotContain(") AS __rs_agg", oracle);

        var clickHouse = MetricSqlPushdown.TryBuild(Source("clickhouse"), Metric(), null, null, null, null, out _);
        Assert.NotNull(clickHouse);
        Assert.Contains("CAST(\"amount\" AS Float64)", clickHouse);
    }

    [Fact]
    public void External_driver_connectors_report_a_helpful_error_when_the_driver_is_missing()
    {
        foreach (var id in new[] { "dameng", "oracle" })
        {
            var provider = DataSourceProviders.FindDatabase(id)!;
            Assert.True(provider.Capabilities.ExternalDriver);
            var source = new DataSourceDefinition { Id = "ds_" + id, Name = id, Type = id, ConnectionString = "Server=example;" };
            try
            {
                using var connection = provider.CreateConnection(source, path => path);
                Assert.NotNull(connection);
            }
            catch (InvalidOperationException ex)
            {
                Assert.Contains("驱动", ex.Message);
            }
        }
    }

    [Fact]
    public void Builtin_connectors_create_connections_from_connection_strings()
    {
        var source = new DataSourceDefinition { Id = "ds_ms", Name = "SQL Server", Type = "sqlserver", ConnectionString = "Server=127.0.0.1,1433;Database=report;User Id=sa;Password=x;TrustServerCertificate=True" };
        using (var connection = DataSourceProviders.FindDatabase("sqlserver")!.CreateConnection(source, path => path))
            Assert.IsAssignableFrom<DbConnection>(connection);
        using (var connection = DataSourceProviders.FindDatabase("clickhouse")!.CreateConnection(
                   new DataSourceDefinition { ConnectionString = "Host=localhost;Port=8123;Database=default;Username=default;Password=" },
                   path => path))
            Assert.IsAssignableFrom<DbConnection>(connection);
        using (var connection = DataSourceProviders.FindDatabase("kingbase")!.CreateConnection(
                   new DataSourceDefinition { ConnectionString = "Host=localhost;Port=54321;Database=test;Username=system;Password=x" },
                   path => path))
            Assert.IsAssignableFrom<DbConnection>(connection);
        using (var connection = DataSourceProviders.FindDatabase("oceanbase")!.CreateConnection(
                   new DataSourceDefinition { ConnectionString = "Server=localhost;Port=2881;Database=test;Uid=root;Pwd=x" },
                   path => path))
            Assert.IsAssignableFrom<DbConnection>(connection);
    }
}
