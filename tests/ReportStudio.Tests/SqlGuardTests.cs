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
}
