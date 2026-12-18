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
    public void Custom_cycle_controls_day_week_and_month_boundaries()
    {
        // Day 07:00–07:00, week Thursday 00:00–Thursday 00:00, month 25th 00:00–25th 00:00.
        var cycle = new PeriodCycleDefinition
        {
            DayBoundaryTime = "07:00",
            WeekStartDay = 4,
            WeekBoundaryTime = "00:00",
            MonthStartDay = 25,
            MonthBoundaryTime = "00:00",
        };
        var now = new DateTime(2026, 12, 18, 15, 30, 0); // Friday afternoon

        Assert.Equal("2026-12-18 07:00:00", Evaluate("今天", now, cycle));
        Assert.Equal("2026-12-17 07:00:00", Evaluate("昨天", now, cycle));
        Assert.Equal("2026-12-19 07:00:00", Evaluate("明天", now, cycle));
        Assert.Equal("2026-12-17", Evaluate("本周", now, cycle));
        Assert.Equal("2026-12-10", Evaluate("上周", now, cycle));
        Assert.Equal("2026-12-24", Evaluate("下周", now, cycle));
        Assert.Equal("2026-11-25", Evaluate("本月", now, cycle));
        Assert.Equal("2026-10-25", Evaluate("上月", now, cycle));
        Assert.Equal("2026-12-25", Evaluate("下月", now, cycle));
        Assert.Equal("2026-12-11 07:00:00", Evaluate("前7天", now, cycle));
        Assert.Equal("2026-12-18 13:30:00", Evaluate("前2时", now, cycle));
        Assert.Equal("2026-12-17 07:00:00", Evaluate("今天-1天", now, cycle));
        Assert.Equal("2026-11-26", Evaluate("本月+1天", now, cycle));
        Assert.Equal("2026-12-17", Evaluate("This week", now, cycle));
    }

    [Fact]
    public void Week_and_month_can_use_their_own_boundary_times()
    {
        var cycle = new PeriodCycleDefinition
        {
            DayBoundaryTime = "07:00",
            WeekStartDay = 4,
            WeekBoundaryTime = "07:00",
            MonthStartDay = 25,
            MonthBoundaryTime = "07:00",
        };
        var now = new DateTime(2026, 12, 18, 15, 30, 0);
        Assert.Equal("2026-12-17 07:00:00", Evaluate("本周", now, cycle));
        Assert.Equal("2026-12-10 07:00:00", Evaluate("上周", now, cycle));
        Assert.Equal("2026-12-25 07:00:00", Evaluate("下月", now, cycle));

        // Before the week/month boundary time the previous cycle still applies.
        var before = new DateTime(2026, 12, 25, 6, 0, 0);
        Assert.Equal("2026-11-25 07:00:00", Evaluate("本月", before, cycle));
        Assert.Equal("2026-12-24 07:00:00", Evaluate("本周", before, cycle));
    }

    [Fact]
    public void Cycle_boundary_time_moves_today_and_month_to_previous_cycle_before_cutoff()
    {
        var cycle = new PeriodCycleDefinition
        {
            DayBoundaryTime = "07:00",
            WeekStartDay = 4,
            WeekBoundaryTime = "00:00",
            MonthStartDay = 25,
            MonthBoundaryTime = "00:00",
        };
        var beforeSeven = new DateTime(2026, 12, 18, 6, 30, 0); // Friday before the daily boundary
        Assert.Equal("2026-12-17 07:00:00", Evaluate("今天", beforeSeven, cycle));
        Assert.Equal("2026-12-16 07:00:00", Evaluate("昨天", beforeSeven, cycle));
        Assert.Equal("2026-12-17", Evaluate("本周", beforeSeven, cycle));
        Assert.Equal("2026-11-25", Evaluate("本月", beforeSeven, cycle));
        Assert.Equal("2026-12-18 06:30:00", Evaluate("现在", beforeSeven, cycle));

        var on25thBeforeSeven = new DateTime(2026, 12, 25, 6, 0, 0);
        Assert.Equal("2026-12-24 07:00:00", Evaluate("今天", on25thBeforeSeven, cycle));
        // Month boundary is 00:00, independently of the day boundary.
        Assert.Equal("2026-12-25", Evaluate("本月", on25thBeforeSeven, cycle));

        var on25thAfterSeven = new DateTime(2026, 12, 25, 7, 1, 0);
        Assert.Equal("2026-12-25 07:00:00", Evaluate("今天", on25thAfterSeven, cycle));
        Assert.Equal("2026-12-25", Evaluate("本月", on25thAfterSeven, cycle));
        Assert.Equal("2026-12-24", Evaluate("本周", on25thAfterSeven, cycle));
    }

    [Fact]
    public void Month_start_day_clamps_to_short_months()
    {
        var cycle = new PeriodCycleDefinition
        {
            DayBoundaryTime = "00:00",
            WeekStartDay = 4,
            WeekBoundaryTime = "00:00",
            MonthStartDay = 31,
            MonthBoundaryTime = "00:00",
        };
        Assert.Equal("2027-01-31", Evaluate("本月", new DateTime(2027, 2, 27, 10, 0, 0), cycle));
        Assert.Equal("2027-02-28", Evaluate("本月", new DateTime(2027, 2, 28, 10, 0, 0), cycle));
        Assert.Equal("2027-03-31", Evaluate("下月", new DateTime(2027, 2, 28, 10, 0, 0), cycle));
    }

    [Fact]
    public void Period_cycle_definition_validates_and_normalizes()
    {
        Assert.True(PeriodCycleDefinition.TryParseBoundaryTime("7:00", out var parsed, out var normalized));
        Assert.Equal(new TimeSpan(7, 0, 0), parsed);
        Assert.Equal("07:00", normalized);
        Assert.False(PeriodCycleDefinition.TryParseBoundaryTime("24:00", out _, out _));
        Assert.False(PeriodCycleDefinition.TryParseBoundaryTime("07:60", out _, out _));

        Assert.Equal("周期切分时刻格式应为 HH:mm（00:00–23:59）", PeriodCycleDefinition.Validate(
            new PeriodCycleDefinition { DayBoundaryTime = "25:00", WeekBoundaryTime = "00:00", MonthBoundaryTime = "00:00" }));
        Assert.Equal("周期切分时刻格式应为 HH:mm（00:00–23:59）", PeriodCycleDefinition.Validate(
            new PeriodCycleDefinition { DayBoundaryTime = "07:00", WeekBoundaryTime = "bad", MonthBoundaryTime = "00:00" }));
        Assert.Equal("周期切分时刻格式应为 HH:mm（00:00–23:59）", PeriodCycleDefinition.Validate(
            new PeriodCycleDefinition { DayBoundaryTime = "07:00", WeekBoundaryTime = "00:00", MonthBoundaryTime = "24:00" }));
        Assert.Equal("周周期起始日必须在 1–7 之间（1=周一，7=周日）", PeriodCycleDefinition.Validate(
            new PeriodCycleDefinition { WeekStartDay = 8 }));
        Assert.Equal("月周期起始日必须在 1–31 之间", PeriodCycleDefinition.Validate(
            new PeriodCycleDefinition { MonthStartDay = 32 }));
        Assert.Null(PeriodCycleDefinition.Validate(new PeriodCycleDefinition
        {
            DayBoundaryTime = "07:00",
            WeekStartDay = 4,
            WeekBoundaryTime = "00:00",
            MonthStartDay = 25,
            MonthBoundaryTime = "00:00",
        }));

        var normalizedCycle = PeriodCycleDefinition.Normalize(new PeriodCycleDefinition
        {
            DayBoundaryTime = "bad",
            WeekStartDay = 0,
            WeekBoundaryTime = "25:00",
            MonthStartDay = 99,
            MonthBoundaryTime = "7:5",
        });
        Assert.Equal("00:00", normalizedCycle.DayBoundaryTime);
        Assert.Equal(1, normalizedCycle.WeekStartDay);
        Assert.Equal("00:00", normalizedCycle.WeekBoundaryTime);
        Assert.Equal(31, normalizedCycle.MonthStartDay);
        Assert.Equal("00:00", normalizedCycle.MonthBoundaryTime);
    }

    private static string Evaluate(string expression, DateTime now, PeriodCycleDefinition? cycle)
    {
        Assert.True(DateParameterValue.TryEvaluate(expression, now, out var value, cycle));
        return value;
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

    [Fact]
    public void Project_period_cycle_is_saved_and_used_by_date_parameters()
    {
        using var env = new TestEnv();
        var saved = env.Store.SavePeriodCycle("默认项目", new PeriodCycleDefinition
        {
            DayBoundaryTime = "07:00",
            WeekStartDay = 4,
            WeekBoundaryTime = "07:00",
            MonthStartDay = 25,
            MonthBoundaryTime = "07:00",
        });
        Assert.Equal("07:00", saved.DayBoundaryTime);
        Assert.Equal(4, saved.WeekStartDay);
        Assert.Equal("07:00", saved.WeekBoundaryTime);
        Assert.Equal(25, saved.MonthStartDay);
        Assert.Equal("07:00", saved.MonthBoundaryTime);

        var cycle = env.Store.PeriodCycle("默认项目");
        Assert.Equal("07:00", cycle.DayBoundaryTime);
        Assert.Equal(4, cycle.WeekStartDay);
        Assert.Equal("07:00", cycle.WeekBoundaryTime);
        Assert.Equal(25, cycle.MonthStartDay);
        Assert.Equal("07:00", cycle.MonthBoundaryTime);

        env.Store.Save(new ParameterDefinition
        {
            Id = "p_cycle", Name = "周期日期", Project = "默认项目", Type = "date", DefaultValue = "本周"
        });
        var now = new DateTime(2026, 12, 18, 15, 30, 0);
        var defaults = env.Store.EffectiveParameters("默认项目", null, now);
        Assert.Equal("2026-12-17 07:00:00", defaults["周期日期"]);
        Assert.Equal("2026-12-17 07:00:00", env.Store.ResolvedParameterDefaults(now)["p_cycle"]);

        Assert.Throws<ArgumentException>(() => env.Store.SavePeriodCycle("默认项目",
            new PeriodCycleDefinition { DayBoundaryTime = "25:00" }));
        Assert.Equal("07:00", env.Store.PeriodCycle("默认项目").DayBoundaryTime);
    }
}
