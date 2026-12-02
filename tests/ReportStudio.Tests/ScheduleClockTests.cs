using ReportStudio.Models;
using ReportStudio.Schedules;
using Xunit;

namespace ReportStudio.Tests;

public class ScheduleClockTests
{
    private static ScheduleDefinition Schedule(string frequency, string time = "08:30",
        int dayOfWeek = 1, int dayOfMonth = 1, string periodMode = "none") => new()
    {
        Id = "sch_test",
        Name = "测试",
        Frequency = frequency,
        Time = time,
        DayOfWeek = dayOfWeek,
        DayOfMonth = dayOfMonth,
        PeriodMode = periodMode,
        Enabled = true,
        UpdatedAt = new DateTime(2026, 12, 1, 0, 0, 0)
    };

    [Fact]
    public void Daily_next_run_is_today_or_tomorrow()
    {
        var schedule = Schedule("daily");

        Assert.Equal(new DateTime(2026, 12, 2, 8, 30, 0), ScheduleClock.NextRun(schedule, new DateTime(2026, 12, 2, 7, 0, 0)));
        Assert.Equal(new DateTime(2026, 12, 3, 8, 30, 0), ScheduleClock.NextRun(schedule, new DateTime(2026, 12, 2, 9, 0, 0)));
    }

    [Fact]
    public void Weekly_next_run_lands_on_the_configured_weekday()
    {
        var monday = Schedule("weekly", dayOfWeek: 1);

        // 2026-12-02 is a Wednesday → next Monday is the 7th.
        Assert.Equal(new DateTime(2026, 12, 7, 8, 30, 0), ScheduleClock.NextRun(monday, new DateTime(2026, 12, 2, 10, 0, 0)));
        // Monday before the time still runs today.
        Assert.Equal(new DateTime(2026, 12, 7, 8, 30, 0), ScheduleClock.NextRun(monday, new DateTime(2026, 12, 7, 7, 0, 0)));
        // Monday after the time rolls a week.
        Assert.Equal(new DateTime(2026, 12, 14, 8, 30, 0), ScheduleClock.NextRun(monday, new DateTime(2026, 12, 7, 9, 0, 0)));

        var sunday = Schedule("weekly", dayOfWeek: 7);
        Assert.Equal(new DateTime(2026, 12, 6, 8, 30, 0), ScheduleClock.NextRun(sunday, new DateTime(2026, 12, 2, 10, 0, 0)));
    }

    [Fact]
    public void Monthly_next_run_clamps_the_day_to_the_month_length()
    {
        var schedule = Schedule("monthly", dayOfMonth: 31);

        Assert.Equal(new DateTime(2026, 12, 31, 8, 30, 0), ScheduleClock.NextRun(schedule, new DateTime(2026, 12, 2, 0, 0, 0)));
        // 2027-01-31 is the next one, and February clamps to the 28th.
        Assert.Equal(new DateTime(2027, 2, 28, 8, 30, 0), ScheduleClock.NextRun(schedule, new DateTime(2027, 1, 31, 9, 0, 0)));
        Assert.Equal(new DateTime(2027, 2, 28, 8, 30, 0), ScheduleClock.NextRun(schedule, new DateTime(2027, 2, 1, 0, 0, 0)));
    }

    [Fact]
    public void Invalid_time_or_frequency_never_runs()
    {
        var badTime = Schedule("daily", time: "8点半");
        Assert.Null(ScheduleClock.NextRun(badTime, DateTime.Now));
        Assert.False(ScheduleClock.IsDue(badTime, DateTime.Now));

        var badFrequency = Schedule("hourly");
        Assert.Null(ScheduleClock.NextRun(badFrequency, DateTime.Now));
    }

    [Fact]
    public void Due_only_after_the_next_occurrence_and_when_enabled()
    {
        var schedule = Schedule("daily");
        schedule.LastRunAt = new DateTime(2026, 12, 1, 8, 30, 0);

        Assert.False(ScheduleClock.IsDue(schedule, new DateTime(2026, 12, 2, 8, 0, 0)));
        Assert.True(ScheduleClock.IsDue(schedule, new DateTime(2026, 12, 2, 8, 31, 0)));

        schedule.Enabled = false;
        Assert.False(ScheduleClock.IsDue(schedule, new DateTime(2026, 12, 2, 8, 31, 0)));
    }

    [Fact]
    public void Period_keys_cover_day_week_and_month()
    {
        var now = new DateTime(2026, 12, 2, 9, 0, 0);

        Assert.Null(ScheduleClock.PeriodKey("none", now));
        Assert.Equal("2026-12-02", ScheduleClock.PeriodKey("current-day", now));
        Assert.Equal("2026-12-01", ScheduleClock.PeriodKey("previous-day", now));
        Assert.Equal("2026-W49", ScheduleClock.PeriodKey("current-week", now));
        Assert.Equal("2026-W48", ScheduleClock.PeriodKey("previous-week", now));
        Assert.Equal("2026-12", ScheduleClock.PeriodKey("current-month", now));
        Assert.Equal("2026-11", ScheduleClock.PeriodKey("previous-month", now));
    }
}
