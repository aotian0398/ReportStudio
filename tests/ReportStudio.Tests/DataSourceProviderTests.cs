using System.Data.Common;
using ReportStudio.Data;
using ReportStudio.Data.Providers;
using ReportStudio.Models;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// The provider / dialect layer: everything that used to be a scattered <c>if (type == "mysql")</c>
/// must now come from the registry, so a new database is one provider class plus one Register call.
/// </summary>
public class DataSourceProviderTests
{
    // ---------------------------------------------------------------- dialects

    [Fact]
    public void Each_dialect_quotes_identifiers_its_own_way()
    {
        Assert.Equal("\"company\"", new AnsiSqlDialect("postgres").QuoteIdentifier("company"));
        Assert.Equal("`company`", new MySqlDialect().QuoteIdentifier("company"));
        Assert.Equal("\"company\"", new SqliteDialect().QuoteIdentifier("company"));
    }

    [Fact]
    public void Embedded_quote_characters_are_escaped()
    {
        Assert.Equal("\"a\"\"b\"", new AnsiSqlDialect("postgres").QuoteIdentifier("a\"b"));
        Assert.Equal("`a``b`", new MySqlDialect().QuoteIdentifier("a`b"));
    }

    [Fact]
    public void Table_names_support_one_schema_level_and_reject_injection()
    {
        var postgres = new AnsiSqlDialect("postgres");

        Assert.Equal("\"public\".\"sales\"", postgres.QuoteTable("public.sales"));
        Assert.Equal("`shop`.`sales`", new MySqlDialect().QuoteTable("shop.sales"));

        Assert.Throws<InvalidOperationException>(() => postgres.QuoteTable("sales; drop table users"));
        Assert.Throws<InvalidOperationException>(() => postgres.QuoteTable("a.b.c"));
    }

    [Fact]
    public void Row_limits_wrap_the_query()
    {
        var sql = new AnsiSqlDialect("postgres").ApplyLimit("SELECT * FROM \"sales\"", 100);

        Assert.Equal("SELECT * FROM (SELECT * FROM \"sales\") AS __rs_limited LIMIT 100", sql);
    }

    [Fact]
    public void Table_catalog_queries_differ_per_dialect()
    {
        Assert.Contains("sqlite_master", new SqliteDialect().ListTablesSql);
        Assert.Equal("SHOW TABLES", new MySqlDialect().ListTablesSql);
        Assert.Contains("information_schema", new AnsiSqlDialect("postgres").ListTablesSql);
    }

    [Fact]
    public void Like_expressions_are_case_insensitive()
    {
        var dialect = new AnsiSqlDialect("postgres");

        Assert.Equal("LOWER(\"note\") LIKE LOWER('%网格%')",
            dialect.LikeExpression("\"note\"", "网格", LikeMode.Contains));
        Assert.Equal("LOWER(\"note\") NOT LIKE LOWER('%网格%')",
            dialect.LikeExpression("\"note\"", "网格", LikeMode.NotContains));
        Assert.Equal("LOWER(\"note\") LIKE LOWER('网格%')",
            dialect.LikeExpression("\"note\"", "网格", LikeMode.StartsWith));
    }

    // ---------------------------------------------------------------- registry

    [Fact]
    public void Aliases_normalize_to_the_canonical_id()
    {
        Assert.Equal("mysql", DataSourceProviders.Normalize("MariaDB"));
        Assert.Equal("postgres", DataSourceProviders.Normalize("postgresql"));
        Assert.Equal("postgres", DataSourceProviders.Normalize("pg"));
        Assert.Equal("sqlite", DataSourceProviders.Normalize("sqlite3"));
        Assert.Equal("derived", DataSourceProviders.Normalize("sqlscript"));
        Assert.Equal("inline", DataSourceProviders.Normalize("手填"));
        Assert.Equal("excel", DataSourceProviders.Normalize(""));
        Assert.Equal("excel", DataSourceProviders.Normalize("something-else"));
    }

    [Fact]
    public void The_builtin_providers_are_listed_with_their_kind()
    {
        var all = DataSourceProviders.All;
        var byId = all.ToDictionary(provider => provider.Id);

        Assert.Equal("file", byId["excel"].Kind);
        Assert.Equal("database", byId["sqlite"].Kind);
        Assert.Equal("database", byId["mysql"].Kind);
        Assert.Equal("database", byId["postgres"].Kind);
        Assert.Equal("computed", byId["derived"].Kind);
        Assert.Equal("computed", byId["inline"].Kind);

        Assert.Equal(new[]
            {
                "clickhouse", "dameng", "doris", "kingbase", "mysql", "oceanbase",
                "oracle", "postgres", "sqlite", "sqlserver", "starrocks"
            },
            DataSourceProviders.Databases.Select(provider => provider.Id).OrderBy(id => id, StringComparer.Ordinal));
        Assert.All(DataSourceProviders.All, provider => Assert.NotNull(provider.Capabilities));
        Assert.True(byId["sqlserver"].Capabilities!.Enterprise);
    }

    [Fact]
    public void Model_helpers_follow_the_registry()
    {
        Assert.True(new DataSourceDefinition { Type = "mariadb" }.IsMySql);
        Assert.True(new DataSourceDefinition { Type = "pgsql" }.IsPostgres);
        Assert.True(new DataSourceDefinition { Type = "sqlite3" }.IsSqlite);
        Assert.True(new DataSourceDefinition { Type = "postgres" }.IsDatabase);
        Assert.False(new DataSourceDefinition { Type = "excel" }.IsDatabase);

        Assert.Equal("mysql", new DataSourceDefinition { Type = "mariadb" }.Dialect.Id);
    }

    /// <summary>
    /// The point of the abstraction: a new database is a provider class + Register, with no change
    /// to the reader, the API or the model.
    /// </summary>
    private sealed class FakeProvider : IDatabaseProvider
    {
        private sealed class FakeDialect : AnsiSqlDialect
        {
            public FakeDialect() : base("fakedb")
            {
            }

            public override string QuoteIdentifier(string name) => "[" + name + "]";
        }

        public string Id => "fakedb";
        public string DisplayName => "假数据库";
        public string Kind => "database";
        public IReadOnlyList<string> Aliases { get; } = new[] { "fake" };
        public ISqlDialect Dialect { get; } = new FakeDialect();
        public string ConnectionHint => "请填写假数据库连接字符串。";

        public DbConnection CreateConnection(DataSourceDefinition source, Func<string, string> leaseFile) =>
            throw new NotSupportedException();
    }

    [Fact]
    public void A_registered_provider_becomes_available_everywhere()
    {
        DataSourceProviders.Register(new FakeProvider());
        try
        {
            Assert.Equal("fakedb", DataSourceProviders.Normalize("fake"));
            Assert.True(DataSourceProviders.IsDatabase("fakedb"));
            Assert.Equal("[company]", DataSourceProviders.DialectFor("fakedb").QuoteIdentifier("company"));
            Assert.True(new DataSourceDefinition { Type = "fakedb" }.IsDatabase);
            Assert.Contains(DataSourceProviders.All, provider => provider.Id == "fakedb");
        }
        finally
        {
            DataSourceProviders.Unregister("fakedb");
        }

        Assert.False(DataSourceProviders.IsDatabase("fakedb"));
    }
}
