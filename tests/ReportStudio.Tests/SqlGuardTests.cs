using ReportStudio.Data;
using Xunit;

namespace ReportStudio.Tests;

public class SqlGuardTests
{
    [Theory]
    [InlineData("SELECT 1")]
    [InlineData("  select * from \"ds_test\"  ")]
    [InlineData("WITH x AS (SELECT 1) SELECT * FROM x")]
    [InlineData("SELECT 1;")]
    public void Accepts_single_select_statements(string sql) =>
        Assert.False(string.IsNullOrWhiteSpace(SqlGuard.Validate(sql, "测试")));

    [Theory]
    [InlineData("SELECT 1; DROP TABLE t")]
    [InlineData("DELETE FROM t")]
    [InlineData("UPDATE t SET a = 1")]
    [InlineData("ATTACH 'x.db'")]
    [InlineData("")]
    public void Rejects_anything_else(string sql) =>
        Assert.Throws<InvalidOperationException>(() => SqlGuard.Validate(sql, "测试"));

    [Fact]
    public void Substitutes_numbers_raw_and_strings_quoted()
    {
        var parameters = new Dictionary<string, string>
        {
            ["min"] = "5",
            ["name"] = "O'Brien"
        };

        var sql = SqlText.Substitute("SELECT * FROM t WHERE qty >= {{p:min}} AND owner = {{p:name}}", parameters);

        Assert.Equal("SELECT * FROM t WHERE qty >= 5 AND owner = 'O''Brien'", sql);
    }

    [Fact]
    public void Leaves_sql_untouched_without_parameters() =>
        Assert.Equal("SELECT 1", SqlText.Substitute("SELECT 1", null));

    [Fact]
    public void Missing_parameter_is_reported() =>
        Assert.Throws<InvalidOperationException>(() =>
            SqlText.Substitute("SELECT {{p:missing}}", new Dictionary<string, string>()));

    // ------------------------------------------------------------ datasource scripts

    [Fact]
    public void Splits_a_script_only_on_separators_outside_quotes_and_comments()
    {
        var sql = """
            CREATE TEMP TABLE t AS SELECT 1 AS a;
            SELECT 'x;y' AS s, "列;名" FROM t; -- comment ; here
            SELECT /* ; */ 2
            """;

        var statements = SqlGuard.SplitStatements(sql);

        Assert.Equal(3, statements.Count);
        Assert.Contains("'x;y'", statements[1]);
        // A comment after the separator travels with the next statement; the validator strips
        // leading comments before reading the keyword.
        Assert.Contains("SELECT /* ; */ 2", statements[2]);
    }

    [Fact]
    public void Script_accepts_temp_tables_then_a_query()
    {
        var statements = SqlGuard.ValidateScript(
            "-- prepare\nCREATE TEMP TABLE t AS SELECT 1 AS a;\nSELECT * FROM t;", "测试");

        Assert.Equal(2, statements.Count);
    }

    [Fact]
    public void Script_allows_views_and_alter_view()
    {
        var statements = SqlGuard.ValidateScript(
            """
            CREATE OR REPLACE VIEW big AS SELECT 1 AS a;
            ALTER VIEW big RENAME TO bigger;
            SELECT * FROM bigger
            """,
            "测试");

        Assert.Equal(3, statements.Count);
    }

    [Fact]
    public void Script_allows_alter_update_and_insert()
    {
        var statements = SqlGuard.ValidateScript(
            """
            CREATE TABLE t (a INT);
            CREATE OR REPLACE TEMP TABLE t AS SELECT 1 AS a;
            ALTER TABLE t ADD COLUMN b VARCHAR;
            UPDATE t SET b = 'x';
            INSERT INTO t VALUES (2, 'y');
            SELECT a, b FROM t
            """,
            "测试");

        Assert.Equal(6, statements.Count);
    }

    [Theory]
    [InlineData("CREATE TEMP TABLE t AS SELECT 1 AS a")]  // last statement must return rows
    [InlineData("SELECT 1; DROP TABLE t")]                // DROP is forbidden anywhere
    [InlineData("DROP TABLE t; SELECT 1")]
    [InlineData("DROP VIEW v; SELECT 1")]
    [InlineData("DELETE FROM t; SELECT 1")]
    [InlineData("ALTER TABLE t DROP COLUMN a; SELECT 1")] // ALTER may not drop anything
    [InlineData("INSERT INTO t VALUES (1)")]
    [InlineData("ATTACH 'x.db'")]
    [InlineData("COPY t TO 'x.csv'")]
    public void Script_rejects_unsupported_statements(string sql) =>
        Assert.Throws<InvalidOperationException>(() => SqlGuard.ValidateScript(sql, "测试"));

    [Fact]
    public void Delete_and_drop_are_reported_explicitly()
    {
        var delete = Assert.Throws<InvalidOperationException>(() =>
            SqlGuard.ValidateScript("DELETE FROM t; SELECT 1", "测试"));
        Assert.Contains("禁止使用 DELETE / DROP", delete.Message);

        var drop = Assert.Throws<InvalidOperationException>(() =>
            SqlGuard.ValidateScript("DROP TABLE t; SELECT 1", "测试"));
        Assert.Contains("禁止使用 DELETE / DROP", drop.Message);
    }

    [Fact]
    public void Script_rejects_an_empty_script() =>
        Assert.Throws<InvalidOperationException>(() => SqlGuard.ValidateScript("  ;  ", "测试"));
}
