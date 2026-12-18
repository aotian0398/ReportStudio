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

    [Theory]
    [InlineData("number", "12.5", "12.5")]
    [InlineData("bool", "true", "TRUE")]
    [InlineData("bool", "否", "FALSE")]
    [InlineData("date", "2026-10-05 13:00", "'2026-10-05 13:00:00'")]
    [InlineData("text", "O'Brien", "'O''Brien'")]
    [InlineData("enum", "甲", "'甲'")]
    public void Typed_parameters_render_as_sql_literals(string type, string value, string expected) =>
        Assert.Equal(expected, SqlText.Literal("p", value, type));

    [Theory]
    [InlineData("number", "abc")]
    [InlineData("bool", "maybe")]
    [InlineData("date", "not-a-date")]
    public void Invalid_typed_values_are_rejected(string type, string value) =>
        Assert.Throws<InvalidOperationException>(() => SqlText.Literal("p", value, type));

    [Fact]
    public void Substitute_uses_the_parameter_type_when_provided()
    {
        var values = new Dictionary<string, string> { ["min"] = "5", ["active"] = "true", ["name"] = "A" };
        var types = new Dictionary<string, string>
        {
            ["min"] = "number", ["active"] = "bool", ["name"] = "text"
        };

        var sql = SqlText.Substitute("SELECT * FROM t WHERE qty >= {{p:min}} AND on = {{p:active}} AND name = {{p:name}}",
            values, types);

        Assert.Equal("SELECT * FROM t WHERE qty >= 5 AND on = TRUE AND name = 'A'", sql);
    }

    [Fact]
    public void Optional_parameter_with_empty_value_drops_its_condition()
    {
        var optional = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "站点" };

        var all = SqlText.WhereFragment(
            "\"所属站点\" = {{p:站点}} AND 日期 >= {{p:start}}",
            new Dictionary<string, string> { ["站点"] = "", ["start"] = "2026-10-01" },
            new Dictionary<string, string> { ["站点"] = "text", ["start"] = "date" }, optional);

        Assert.Equal("日期 >= '2026-10-01'", all);

        var filtered = SqlText.WhereFragment(
            "\"所属站点\" = {{p:站点}} AND 日期 >= {{p:start}}",
            new Dictionary<string, string> { ["站点"] = "城北变", ["start"] = "2026-10-01" },
            new Dictionary<string, string> { ["站点"] = "text", ["start"] = "date" }, optional);

        Assert.Equal("\"所属站点\" = '城北变' AND 日期 >= '2026-10-01'", filtered);

        // A fragment that is only the optional condition becomes empty (no WHERE filter at all).
        Assert.Equal("", SqlText.WhereFragment("\"所属站点\" = '{{p:站点}}'",
            new Dictionary<string, string> { ["站点"] = "" }, null, optional));
    }

    [Fact]
    public void Enum_all_value_drops_its_condition_without_optional_flag()
    {
        var types = new Dictionary<string, string> { ["站点"] = "enum", ["start"] = "date" };

        var all = SqlText.WhereFragment(
            "\"所属站点\" = {{p:站点}} AND 日期 >= {{p:start}}",
            new Dictionary<string, string> { ["站点"] = "全部", ["start"] = "2026-10-01" },
            types, null);
        Assert.Equal("日期 >= '2026-10-01'", all);

        var filtered = SqlText.WhereFragment(
            "\"所属站点\" = {{p:站点}} AND 日期 >= {{p:start}}",
            new Dictionary<string, string> { ["站点"] = "城北变", ["start"] = "2026-10-01" },
            types, new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "站点" });
        Assert.Equal("\"所属站点\" = '城北变' AND 日期 >= '2026-10-01'", filtered);

        Assert.True(SqlText.IsEmptyValue("全部", "enum"));
        Assert.True(SqlText.IsEmptyValue("[\"全部\"]", "enum"));
        Assert.False(SqlText.IsEmptyValue("全部", "text"));
    }

    [Fact]
    public void Quoted_placeholders_do_not_double_quote()
    {
        var values = new Dictionary<string, string> { ["公司"] = "上海" };
        var types = new Dictionary<string, string> { ["公司"] = "text" };

        var sql = SqlText.Substitute("SELECT * FROM t WHERE 公司='{{p:公司}}'", values, types);

        Assert.Equal("SELECT * FROM t WHERE 公司='上海'", sql);
    }

    [Fact]
    public void References_are_extracted_for_validation()
    {
        var names = SqlText.References("SELECT * FROM t WHERE a = {{p:月份}} AND b = {{ p:site }} AND c = {{p:月份}}");
        Assert.Equal(new[] { "月份", "site" }, names);
    }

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

    [Fact]
    public void Multi_value_parameters_render_as_an_in_list()
    {
        var values = new Dictionary<string, string> { ["site"] = "[\"A\",\"B\"]" };
        var types = new Dictionary<string, string> { ["site"] = "enum" };

        Assert.Equal("SELECT * FROM t WHERE site IN ('A', 'B')",
            SqlText.Substitute("SELECT * FROM t WHERE site IN ({{p:site}})", values, types));
        Assert.Equal("A,B", SqlText.Expand("{{p:site}}", values));
        Assert.True(SqlText.IsMultiValue("[\"A\"]"));
        Assert.False(SqlText.IsMultiValue("A"));
    }

    [Fact]
    public void Bare_in_placeholder_is_parenthesized_for_single_and_multi_values()
    {
        var types = new Dictionary<string, string> { ["site"] = "enum" };
        Assert.Equal("SELECT * FROM t WHERE site in ('A', 'B')",
            SqlText.Substitute("SELECT * FROM t WHERE site in {{p:site}}",
                new Dictionary<string, string> { ["site"] = "[\"A\",\"B\"]" }, types));
        Assert.Equal("SELECT * FROM t WHERE site IN ('甲')",
            SqlText.Substitute("SELECT * FROM t WHERE site IN '{{p:site}}'",
                new Dictionary<string, string> { ["site"] = "甲" }, types));
        Assert.Equal("SELECT * FROM t WHERE site NOT IN ('A')",
            SqlText.Substitute("SELECT * FROM t WHERE site NOT IN {{p:site}}",
                new Dictionary<string, string> { ["site"] = "[\"A\"]" }, types));
    }

    [Fact]
    public void Empty_multi_select_counts_as_no_value()
    {
        Assert.True(SqlText.IsEmptyValue("[]"));
        Assert.True(SqlText.IsEmptyValue("[\"\"]"));
        Assert.True(SqlText.IsEmptyValue(""));
        Assert.False(SqlText.IsEmptyValue("[\"甲\"]"));
        Assert.False(SqlText.IsEmptyValue("甲"));

        var optional = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "cat" };
        var parameters = new Dictionary<string, string> { ["cat"] = "[]" };

        Assert.Equal("", SqlText.WhereFragment("\"类别\" = {{p:cat}}", parameters, null, optional));
        Assert.Equal("\"类别\" IN ('甲')",
            SqlText.WhereFragment("\"类别\" IN ({{p:cat}})",
                new Dictionary<string, string> { ["cat"] = "[\"甲\"]" }, null, optional));
    }
}
