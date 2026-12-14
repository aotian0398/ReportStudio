using System.Globalization;
using ReportStudio.Models;

namespace ReportStudio.Schedules;

/// <summary>
/// Computes when a scheduled report is due. Frequencies are intentionally simple (daily / weekly /
/// monthly at a local time) rather than cron, so the UI can express them without a parser.
/// </summary>
public static class ScheduleClock
{
    public static bool TryParseTime(string? text, out TimeSpan time) =>
        TimeSpan.TryParseExact((text ?? "").Trim(), @"hh\:mm", CultureInfo.InvariantCulture, out time);

    /// <summary>The scheduling fields shared by report schedules and metric alerts.</summary>
    public readonly record struct ScheduleTiming(string? Frequency, int DayOfWeek, int DayOfMonth, string? Time)
    {
        public static ScheduleTiming From(ScheduleDefinition schedule) =>
            new(schedule.Frequency, schedule.DayOfWeek, schedule.DayOfMonth, schedule.Time);

        public static ScheduleTiming From(Models.AlertDefinition alert) =>
            new(alert.Frequency, alert.DayOfWeek, alert.DayOfMonth, alert.Time);
    }

    /// <summary>The first occurrence strictly after <paramref name="after"/>.</summary>
    public static DateTime? NextRun(ScheduleTiming timing, DateTime after)
    {
        if (!TryParseTime(timing.Time, out var time)) return null;

        var frequency = (timing.Frequency ?? "").Trim().ToLowerInvariant();
        switch (frequency)
        {
            case "daily":
            {
                var candidate = after.Date + time;
                return candidate > after ? candidate : candidate.AddDays(1);
            }
            case "weekly":
            {
                var target = Math.Clamp(timing.DayOfWeek, 1, 7);
                var current = (int)after.DayOfWeek == 0 ? 7 : (int)after.DayOfWeek;
                var daysAhead = (target - current + 7) % 7;
                var candidate = after.Date.AddDays(daysAhead) + time;
                return candidate > after ? candidate : candidate.AddDays(7);
            }
            case "monthly":
            {
                var day = Math.Max(1, timing.DayOfMonth);
                var candidate = AtDay(after.Year, after.Month, day, time);
                if (candidate > after) return candidate;
                var next = after.AddMonths(1);
                return AtDay(next.Year, next.Month, day, time);
            }
            default:
                return null;
        }
    }

    /// <summary>True when enabled and the next occurrence is now or in the past.</summary>
    public static bool IsDue(ScheduleTiming timing, bool enabled, DateTime? lastRunAt, DateTime updatedAt,
        DateTime now)
    {
        if (!enabled) return false;
        var baseline = lastRunAt ?? updatedAt;
        if (baseline == default) baseline = now;
        var next = NextRun(timing, baseline);
        return next is not null && next <= now;
    }

    /// <summary>The first occurrence strictly after <paramref name="after"/>.</summary>
    public static DateTime? NextRun(ScheduleDefinition schedule, DateTime after) =>
        NextRun(ScheduleTiming.From(schedule), after);

    private static DateTime? NextRunLegacy(ScheduleDefinition schedule, DateTime after)
    {
        if (!TryParseTime(schedule.Time, out var time)) return null;

        var frequency = (schedule.Frequency ?? "").Trim().ToLowerInvariant();
        switch (frequency)
        {
            case "daily":
            {
                var candidate = after.Date + time;
                return candidate > after ? candidate : candidate.AddDays(1);
            }
            case "weekly":
            {
                var target = Math.Clamp(schedule.DayOfWeek, 1, 7);
                var current = (int)after.DayOfWeek == 0 ? 7 : (int)after.DayOfWeek;
                var daysAhead = (target - current + 7) % 7;
                var candidate = after.Date.AddDays(daysAhead) + time;
                return candidate > after ? candidate : candidate.AddDays(7);
            }
            case "monthly":
            {
                var day = Math.Max(1, schedule.DayOfMonth);
                var candidate = AtDay(after.Year, after.Month, day, time);
                if (candidate > after) return candidate;
                var next = after.AddMonths(1);
                return AtDay(next.Year, next.Month, day, time);
            }
            default:
                return null;
        }
    }

    /// <summary>True when the schedule is enabled and its next occurrence is now or in the past.</summary>
    public static bool IsDue(ScheduleDefinition schedule, DateTime now) =>
        IsDue(ScheduleTiming.From(schedule), schedule.Enabled, schedule.LastRunAt, schedule.UpdatedAt, now);

    /// <summary>Period key passed to the render job (null when the schedule does not set a period).</summary>
    public static string? PeriodKey(string? mode, DateTime now)
    {
        var value = (mode ?? "").Trim().ToLowerInvariant();
        if (value is "" or "none") return null;

        var previous = value.StartsWith("previous-", StringComparison.Ordinal);

        if (value is "current-day" or "previous-day")
        {
            var day = previous ? now.AddDays(-1) : now;
            return day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        }

        if (value is "current-week" or "previous-week")
        {
            var week = previous ? now.AddDays(-7) : now;
            return $"{ISOWeek.GetYear(week)}-W{ISOWeek.GetWeekOfYear(week):00}";
        }

        if (value is "current-month" or "previous-month")
        {
            var month = previous ? now.AddMonths(-1) : now;
            return month.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        }

        return null;
    }

    private static DateTime AtDay(int year, int month, int day, TimeSpan time)
    {
        var clamped = Math.Clamp(day, 1, DateTime.DaysInMonth(year, month));
        return new DateTime(year, month, clamped, 0, 0, 0, DateTimeKind.Unspecified) + time;
    }
}
