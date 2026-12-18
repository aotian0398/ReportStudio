using Xunit;
using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Parameters;

namespace ReportStudio.Tests;

public class DateParameterValueTests
{
    private static readonly DateTime Now = new(2026, 12, 18, 14, 35, 20);

    [Theory]
    [InlineData("现在", "2026-12-18 14:35:20")]
    [InlineData("今天", "2026-12-18")]
    [InlineData("昨天", "2026-12-17")]
    [InlineData("明天", "2026-12-19")]
    [InlineData("本周", "2026-12-14")]
    [InlineData("上周", "2026-12-07")]
    [InlineData("本月", "2026-12-01")]
    [InlineData("上月", "2026-11-01")]
    [InlineData("今年", "2026-01-01")]
    [InlineData("去年", "2025-01-01")]
    [InlineData("前7天", "2026-12-11")]
    [InlineData("后7天", "2026-12-25")]
    [InlineData("前2时", "2026-12-18 12:35:20")]
    [InlineData("后2时", "2026-12-18 16:35:20")]
    [InlineData("前30分钟", "2026-12-18 14:05:20")]
    [InlineData("后30分", "2026-12-18 15:05:20")]
    [InlineData("今天-7天", "2026-12-11")]
    [InlineData("今天 + 7 天", "2026-12-25")]
    [InlineData("现在+2时", "2026-12-18 16:35:20")]
    [InlineData("本月-1天", "2026-11-30")]
    [InlineData("上月+1月", "2026-12-01")]
    [InlineData("今天前1天", "2026-12-17")]
    [InlineData("Today-7d", "2026-12-11")]
    [InlineData("Now+2h", "2026-12-18 16:35:20")]
    [InlineData("-30m", "2026-12-18 14:05:20")]
    [InlineData("thisweek", "2026-12-14")]
    public void Evaluates_date_and_time_expressions(string expression, string expected)
    {
        Assert.True(DateParameterValue.TryEvaluate(expression, Now, out var value));
        Assert.Equal(expected, value);
    }

    [Theory]
    [InlineData("")]
    [InlineData("2026-12-18")]
    [InlineData("今天x")]
    [InlineData("前x天")]
    [InlineData("本月-")]
    [InlineData("abc")]
    [InlineData("今天+1光年")]
    public void Leaves_literals_and_invalid_expressions_unevaluated(string expression)
    {
        if (expression == "2026-12-18")
        {
            // A plain date is not a relative expression; the date literal handles it.
            Assert.False(DateParameterValue.TryEvaluate(expression, Now, out _));
            return;
        }
        Assert.False(DateParameterValue.TryEvaluate(expression, Now, out _));
    }

    [Fact]
    public void Sql_literal_expands_date_expressions_and_keeps_time_parts()
    {
        Assert.Equal("'2026-12-18'", SqlText.Literal("d", "今天", "date", Now));
        Assert.Equal("'2026-12-18 12:35:20'", SqlText.Literal("d", "前2时", "date", Now));
        Assert.Equal("'2026-12-18'", SqlText.Literal("d", "2026-12-18", "date", Now));
        Assert.Equal("'2026-12-18 14:30:00'", SqlText.Literal("d", "2026-12-18 14:30", "date", Now));
        Assert.Equal("'2026-12-18'", SqlText.Literal("d", "Today", "date", Now));
    }

    [Fact]
    public void Effective_parameters_resolve_defaults_and_provided_date_expressions()
    {
        using var env = new TestEnv();
        env.Store.Save(new ParameterDefinition
        {
            Id = "p_start", Name = "起始日期", Project = "默认项目", Type = "date", DefaultValue = "今天"
        });
        env.Store.Save(new ParameterDefinition
        {
            Id = "p_time", Name = "截止时间", Project = "默认项目", Type = "date", DefaultValue = "现在"
        });
        env.Store.Save(new ParameterDefinition
        {
            Id = "p_opt", Name = "可选日期", Project = "默认项目", Type = "date", Optional = true
        });

        var defaults = env.Store.EffectiveParameters("默认项目", null, Now);
        Assert.Equal("2026-12-18", defaults["起始日期"]);
        Assert.Equal("2026-12-18 14:35:20", defaults["截止时间"]);
        Assert.False(defaults.ContainsKey("可选日期"));

        var resolved = env.Store.ResolvedParameterDefaults(Now);
        Assert.Equal("2026-12-18", resolved["p_start"]);
        Assert.Equal("2026-12-18 14:35:20", resolved["p_time"]);

        var provided = env.Store.EffectiveParameters("默认项目", new Dictionary<string, string>
        {
            ["起始日期"] = "昨天",
            ["截止时间"] = "前2时",
            ["可选日期"] = ""
        }, Now);
        Assert.Equal("2026-12-17", provided["起始日期"]);
        Assert.Equal("2026-12-18 12:35:20", provided["截止时间"]);
        Assert.Equal("", provided["可选日期"]);
    }
}
