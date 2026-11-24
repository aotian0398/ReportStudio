using System.Globalization;
using System.Text.RegularExpressions;

namespace ReportStudio.Tenancy;

/// <summary>Structured reporting period used to pair snapshots for comparisons.</summary>
public sealed class PeriodInfo
{
    public string Key { get; set; } = "";

    public DateTime? Start { get; set; }

    public DateTime? End { get; set; }

    /// <summary>day | week | month | quarter | year | custom</summary>
    public string Granularity { get; set; } = "custom";

    public bool HasDates => Start.HasValue && End.HasValue;

    public void Normalize()
    {
        if (Start.HasValue && End.HasValue && End < Start)
            (Start, End) = (End, Start);
        Start = Start?.Date;
        End = End?.Date;
    }

    public PeriodInfo Clone() => new()
    {
        Key = Key,
        Start = Start,
        End = End,
        Granularity = Granularity
    };
}

/// <summary>Builds the display label for a structured period.</summary>
public static class PeriodFormatter
{
    public static string Key(PeriodInfo period)
    {
        if (period.Start is null || period.End is null) return period.Key;

        var start = period.Start.Value;
        var end = period.End.Value;
        return (period.Granularity ?? "").Trim().ToLowerInvariant() switch
        {
            "day" => start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            "week" => $"{ISOWeek.GetYear(start)}-W{ISOWeek.GetWeekOfYear(start):00}",
            "month" => start.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            "quarter" => $"{start.Year}-Q{(start.Month - 1) / 3 + 1}",
            "year" => start.ToString("yyyy", CultureInfo.InvariantCulture),
            _ => $"{start:yyyy-MM-dd}~{end:yyyy-MM-dd}"
        };
    }
}

/// <summary>Best-effort parsing of the free-text period label written in templates.</summary>
public static class PeriodParser
{
    private static readonly Regex WeekTag = new(@"^(\d{4})\s*[-_]?\s*W(\d{1,2})$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex QuarterTag = new(@"^(\d{4})\s*[-_]?\s*Q([1-4])$", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex MonthCn = new(@"^(\d{4})\s*年\s*(\d{1,2})\s*月$", RegexOptions.Compiled);
    private static readonly Regex DayCn = new(@"^(\d{4})\s*年\s*(\d{1,2})\s*月\s*(\d{1,2})\s*日$", RegexOptions.Compiled);
    private static readonly Regex YearCn = new(@"^(\d{4})\s*年$", RegexOptions.Compiled);
    private static readonly Regex Range = new(
        @"^(\d{4}[-/]\d{1,2}[-/]\d{1,2})\s*(?:~|～|至|到|\s-\s)\s*(\d{4}[-/]\d{1,2}[-/]\d{1,2})$",
        RegexOptions.Compiled);

    public static PeriodInfo Parse(string? text)
    {
        var key = (text ?? "").Trim();
        var period = new PeriodInfo { Key = key };

        if (key.Length == 0) return period;

        var range = Range.Match(key);
        if (range.Success &&
            DateTime.TryParse(range.Groups[1].Value.Replace('/', '-'), CultureInfo.InvariantCulture, DateTimeStyles.None, out var rangeStart) &&
            DateTime.TryParse(range.Groups[2].Value.Replace('/', '-'), CultureInfo.InvariantCulture, DateTimeStyles.None, out var rangeEnd))
        {
            period.Start = rangeStart;
            period.End = rangeEnd;
            period.Granularity = "custom";
            period.Normalize();
            return period;
        }

        var week = WeekTag.Match(key);
        if (week.Success &&
            int.TryParse(week.Groups[1].Value, out var weekYear) &&
            int.TryParse(week.Groups[2].Value, out var weekNo) &&
            weekNo is >= 1 and <= 53)
        {
            try
            {
                var start = ISOWeek.ToDateTime(weekYear, weekNo, DayOfWeek.Monday);
                period.Start = start;
                period.End = start.AddDays(6);
                period.Granularity = "week";
                return period;
            }
            catch (ArgumentOutOfRangeException)
            {
                // Not a real ISO week; try other formats below.
            }
        }

        var quarter = QuarterTag.Match(key);
        if (quarter.Success && int.TryParse(quarter.Groups[1].Value, out var quarterYear) &&
            int.TryParse(quarter.Groups[2].Value, out var quarterNo))
        {
            var start = new DateTime(quarterYear, (quarterNo - 1) * 3 + 1, 1);
            period.Start = start;
            period.End = start.AddMonths(3).AddDays(-1);
            period.Granularity = "quarter";
            return period;
        }

        var dayCn = DayCn.Match(key);
        if (dayCn.Success &&
            int.TryParse(dayCn.Groups[1].Value, out var dayYearCn) &&
            int.TryParse(dayCn.Groups[2].Value, out var dayMonthCn) &&
            int.TryParse(dayCn.Groups[3].Value, out var dayDayCn) &&
            TryMakeDate(dayYearCn, dayMonthCn, dayDayCn, out var cnDate))
        {
            period.Start = cnDate;
            period.End = cnDate;
            period.Granularity = "day";
            return period;
        }

        var monthCn = MonthCn.Match(key);
        if (monthCn.Success &&
            int.TryParse(monthCn.Groups[1].Value, out var monthYearCn) &&
            int.TryParse(monthCn.Groups[2].Value, out var monthNoCn) &&
            monthNoCn is >= 1 and <= 12)
        {
            var start = new DateTime(monthYearCn, monthNoCn, 1);
            period.Start = start;
            period.End = start.AddMonths(1).AddDays(-1);
            period.Granularity = "month";
            return period;
        }

        var yearCn = YearCn.Match(key);
        if (yearCn.Success && int.TryParse(yearCn.Groups[1].Value, out var yearOnlyCn))
        {
            period.Start = new DateTime(yearOnlyCn, 1, 1);
            period.End = new DateTime(yearOnlyCn, 12, 31);
            period.Granularity = "year";
            return period;
        }

        // ISO-ish dates: 2026-11-23 / 2026/11/23 / 2026-11 / 2026
        var parts = key.Split(new[] { '-', '/', '.' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 3 &&
            int.TryParse(parts[0], out var y) && int.TryParse(parts[1], out var m) && int.TryParse(parts[2], out var d) &&
            TryMakeDate(y, m, d, out var day))
        {
            period.Start = day;
            period.End = day;
            period.Granularity = "day";
            return period;
        }

        if (parts.Length == 2 &&
            int.TryParse(parts[0], out var year) && int.TryParse(parts[1], out var month) &&
            month is >= 1 and <= 12)
        {
            var start = new DateTime(year, month, 1);
            period.Start = start;
            period.End = start.AddMonths(1).AddDays(-1);
            period.Granularity = "month";
            return period;
        }

        if (parts.Length == 1 && int.TryParse(parts[0], out var single) && single is >= 1900 and <= 2200)
        {
            period.Start = new DateTime(single, 1, 1);
            period.End = new DateTime(single, 12, 31);
            period.Granularity = "year";
            return period;
        }

        return period;
    }

    private static bool TryMakeDate(int year, int month, int day, out DateTime value)
    {
        value = default;
        if (year is < 1900 or > 2200 || month is < 1 or > 12 || day < 1) return false;
        if (day > DateTime.DaysInMonth(year, month)) return false;
        value = new DateTime(year, month, day);
        return true;
    }

    /// <summary>Half-window used when matching a snapshot "one year ago".</summary>
    public static TimeSpan YearOverYearTolerance(PeriodInfo period)    {
        if (period.HasDates)
        {
            var days = (period.End!.Value - period.Start!.Value).TotalDays + 1;
            return TimeSpan.FromDays(Math.Clamp(days, 1, 120));
        }

        return period.Granularity switch
        {
            "day" => TimeSpan.FromDays(1),
            "week" => TimeSpan.FromDays(7),
            "month" => TimeSpan.FromDays(31),
            "quarter" => TimeSpan.FromDays(92),
            "year" => TimeSpan.FromDays(366),
            _ => TimeSpan.FromDays(31)
        };
    }
}
