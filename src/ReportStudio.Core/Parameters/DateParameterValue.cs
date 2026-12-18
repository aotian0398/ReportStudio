using System.Globalization;
using System.Text;
using ReportStudio.Models;

namespace ReportStudio.Parameters;

/// <summary>
/// Evaluates date/time default expressions such as <c>今天</c>, <c>昨天</c>, <c>本周</c>,
/// <c>上月</c>, <c>前7天</c>, <c>前2时</c>, <c>后30分钟</c> or <c>今天-7天</c>.
/// Literal dates return false from <see cref="TryEvaluate"/> and are handled by the caller.
/// </summary>
public static class DateParameterValue
{
    private enum UnitKind
    {
        Day,
        Week,
        Month,
        Year,
        Hour,
        Minute,
        Second,
    }

    private enum BaseKind
    {
        Now,
        Today,
        Yesterday,
        Tomorrow,
        ThisWeek,
        LastWeek,
        NextWeek,
        ThisMonth,
        LastMonth,
        NextMonth,
        ThisYear,
        LastYear,
        NextYear,
    }

    private static readonly (string Text, BaseKind Kind)[] Keywords =
        new (string Text, BaseKind Kind)[]
        {
            ("当前时间", BaseKind.Now),
            ("当前时刻", BaseKind.Now),
            ("thisweek", BaseKind.ThisWeek),
            ("lastweek", BaseKind.LastWeek),
            ("nextweek", BaseKind.NextWeek),
            ("thismonth", BaseKind.ThisMonth),
            ("lastmonth", BaseKind.LastMonth),
            ("nextmonth", BaseKind.NextMonth),
            ("thisyear", BaseKind.ThisYear),
            ("lastyear", BaseKind.LastYear),
            ("nextyear", BaseKind.NextYear),
            ("现在", BaseKind.Now),
            ("此刻", BaseKind.Now),
            ("今天", BaseKind.Today),
            ("今日", BaseKind.Today),
            ("本日", BaseKind.Today),
            ("昨天", BaseKind.Yesterday),
            ("昨日", BaseKind.Yesterday),
            ("明天", BaseKind.Tomorrow),
            ("明日", BaseKind.Tomorrow),
            ("本周", BaseKind.ThisWeek),
            ("这周", BaseKind.ThisWeek),
            ("本星期", BaseKind.ThisWeek),
            ("这星期", BaseKind.ThisWeek),
            ("上周", BaseKind.LastWeek),
            ("上星期", BaseKind.LastWeek),
            ("下周", BaseKind.NextWeek),
            ("下星期", BaseKind.NextWeek),
            ("本月", BaseKind.ThisMonth),
            ("这个月", BaseKind.ThisMonth),
            ("本月份", BaseKind.ThisMonth),
            ("上月", BaseKind.LastMonth),
            ("上个月", BaseKind.LastMonth),
            ("上月份", BaseKind.LastMonth),
            ("下月", BaseKind.NextMonth),
            ("下个月", BaseKind.NextMonth),
            ("今年", BaseKind.ThisYear),
            ("本年", BaseKind.ThisYear),
            ("本年度", BaseKind.ThisYear),
            ("去年", BaseKind.LastYear),
            ("上年", BaseKind.LastYear),
            ("明年", BaseKind.NextYear),
            ("today", BaseKind.Today),
            ("now", BaseKind.Now),
            ("yesterday", BaseKind.Yesterday),
            ("tomorrow", BaseKind.Tomorrow),
        }.OrderByDescending(item => item.Text.Length).ToArray();

    private static readonly (string Text, UnitKind Kind)[] Units =
        new (string Text, UnitKind Kind)[]
        {
            ("seconds", UnitKind.Second),
            ("minutes", UnitKind.Minute),
            ("个星期", UnitKind.Week),
            ("second", UnitKind.Second),
            ("months", UnitKind.Month),
            ("minute", UnitKind.Minute),
            ("星期", UnitKind.Week),
            ("小时", UnitKind.Hour),
            ("分钟", UnitKind.Minute),
            ("秒钟", UnitKind.Second),
            ("hours", UnitKind.Hour),
            ("month", UnitKind.Month),
            ("years", UnitKind.Year),
            ("weeks", UnitKind.Week),
            ("礼拜", UnitKind.Week),
            ("hour", UnitKind.Hour),
            ("week", UnitKind.Week),
            ("year", UnitKind.Year),
            ("secs", UnitKind.Second),
            ("days", UnitKind.Day),
            ("个月", UnitKind.Month),
            ("天", UnitKind.Day),
            ("日", UnitKind.Day),
            ("周", UnitKind.Week),
            ("月", UnitKind.Month),
            ("年", UnitKind.Year),
            ("时", UnitKind.Hour),
            ("分", UnitKind.Minute),
            ("秒", UnitKind.Second),
            ("day", UnitKind.Day),
            ("min", UnitKind.Minute),
            ("sec", UnitKind.Second),
            ("mo", UnitKind.Month),
            ("d", UnitKind.Day),
            ("w", UnitKind.Week),
            ("h", UnitKind.Hour),
            ("m", UnitKind.Minute),
            ("s", UnitKind.Second),
        }.OrderByDescending(item => item.Text.Length).ToArray();

    /// <summary>
    /// Try to evaluate a date/time expression. Returns false when the text is not an
    /// expression (for example a plain ISO date or an invalid variable).
    /// The optional period cycle controls day/week/month boundaries and the shared
    /// boundary time-of-day (e.g. day 07:00–07:00, week Thursday–Thursday, month 25th–25th).
    /// </summary>
    public static bool TryEvaluate(string? expression, DateTime now, out string value,
        PeriodCycleDefinition? cycle = null)
    {
        value = "";
        if (string.IsNullOrWhiteSpace(expression) || expression.Length > 120) return false;

        var text = Normalize(expression);
        if (text.Length == 0) return false;
        var settings = CycleSettings.From(cycle);

        try
        {
            var position = 0;
            DateTime current;
            bool hasTime;

            if (TryReadBase(text, ref position, now, settings, out current, out hasTime))
            {
                // Base keyword followed by zero or more signed offsets.
            }
            else if (TryReadPureRelative(text, ref position, now, settings, out current, out hasTime))
            {
                // 前7天 / 后2时 / -30m ...
            }
            else
            {
                return false;
            }

            while (position < text.Length)
            {
                if (!TryApplyOffset(text, ref position, ref current, ref hasTime)) return false;
            }

            value = hasTime
                ? current.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)
                : current.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            return true;
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }
        catch (OverflowException)
        {
            return false;
        }
    }

    /// <summary>Effective boundary settings for resolving day/week/month variables.</summary>
    private readonly record struct CycleSettings(TimeSpan DayTime, int WeekStartDay, TimeSpan WeekTime,
        int MonthStartDay, TimeSpan MonthTime)
    {
        public bool DayHasTime => DayTime != TimeSpan.Zero;
        public bool WeekHasTime => WeekTime != TimeSpan.Zero;
        public bool MonthHasTime => MonthTime != TimeSpan.Zero;

        public static CycleSettings From(PeriodCycleDefinition? cycle)
        {
            var normalized = PeriodCycleDefinition.Normalize(cycle);
            _ = PeriodCycleDefinition.TryParseBoundaryTime(normalized.DayBoundaryTime, out var dayTime, out _);
            _ = PeriodCycleDefinition.TryParseBoundaryTime(normalized.WeekBoundaryTime, out var weekTime, out _);
            _ = PeriodCycleDefinition.TryParseBoundaryTime(normalized.MonthBoundaryTime, out var monthTime, out _);
            return new CycleSettings(dayTime, normalized.WeekStartDay, weekTime,
                normalized.MonthStartDay, monthTime);
        }

        /// <summary>Start of the day cycle containing <paramref name="now"/>.</summary>
        public DateTime DayStartAt(DateTime now)
        {
            var boundary = now.Date + DayTime;
            return now >= boundary ? boundary : boundary.AddDays(-1);
        }

        /// <summary>Most recent week boundary (configured weekday at the week boundary time).</summary>
        public DateTime WeekStartAt(DateTime now)
        {
            var current = ((int)now.DayOfWeek + 6) % 7 + 1;
            var daysBack = (current - WeekStartDay + 7) % 7;
            var candidate = now.Date.AddDays(-daysBack) + WeekTime;
            return candidate > now ? candidate.AddDays(-7) : candidate;
        }

        public DateTime MonthAnchorFor(int year, int month)
        {
            var day = Math.Min(MonthStartDay, DateTime.DaysInMonth(year, month));
            return new DateTime(year, month, day) + MonthTime;
        }

        /// <summary>Most recent month boundary (configured day at the month boundary time).</summary>
        public DateTime MonthStartAt(DateTime now)
        {
            var candidate = MonthAnchorFor(now.Year, now.Month);
            if (candidate <= now) return candidate;
            var previous = new DateTime(now.Year, now.Month, 1).AddMonths(-1);
            return MonthAnchorFor(previous.Year, previous.Month);
        }

        public DateTime PreviousMonthStart(DateTime anchor)
        {
            var previous = new DateTime(anchor.Year, anchor.Month, 1).AddMonths(-1);
            return MonthAnchorFor(previous.Year, previous.Month);
        }

        public DateTime NextMonthStart(DateTime anchor)
        {
            var next = new DateTime(anchor.Year, anchor.Month, 1).AddMonths(1);
            return MonthAnchorFor(next.Year, next.Month);
        }
    }

    private static string Normalize(string expression)
    {
        var sb = new StringBuilder(expression.Length);
        foreach (var raw in expression)
        {
            if (char.IsWhiteSpace(raw)) continue;
            var ch = raw;
            if (ch >= '０' && ch <= '９') ch = (char)('0' + (ch - '０'));
            if (ch is '＋' or '加') ch = '+';
            else if (ch is '－' or '−' or '减') ch = '-';
            else if (ch == '：') ch = ':';
            sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    private static bool TryReadBase(string text, ref int position, DateTime now, CycleSettings settings,
        out DateTime current, out bool hasTime)
    {
        foreach (var item in Keywords)
        {
            if (!text.AsSpan(position).StartsWith(item.Text, StringComparison.Ordinal)) continue;
            position += item.Text.Length;
            (current, hasTime) = ResolveBase(item.Kind, now, settings);
            return true;
        }
        current = default;
        hasTime = false;
        return false;
    }

    private static (DateTime Current, bool HasTime) ResolveBase(BaseKind kind, DateTime now, CycleSettings settings)
    {
        var dayStart = settings.DayStartAt(now);
        var weekStart = settings.WeekStartAt(now);
        var monthStart = settings.MonthStartAt(now);
        var yearStart = new DateTime(now.Year, 1, 1);
        return kind switch
        {
            BaseKind.Now => (now, true),
            BaseKind.Today => (dayStart, settings.DayHasTime),
            BaseKind.Yesterday => (dayStart.AddDays(-1), settings.DayHasTime),
            BaseKind.Tomorrow => (dayStart.AddDays(1), settings.DayHasTime),
            BaseKind.ThisWeek => (weekStart, settings.WeekHasTime),
            BaseKind.LastWeek => (weekStart.AddDays(-7), settings.WeekHasTime),
            BaseKind.NextWeek => (weekStart.AddDays(7), settings.WeekHasTime),
            BaseKind.ThisMonth => (monthStart, settings.MonthHasTime),
            BaseKind.LastMonth => (settings.PreviousMonthStart(monthStart), settings.MonthHasTime),
            BaseKind.NextMonth => (settings.NextMonthStart(monthStart), settings.MonthHasTime),
            BaseKind.ThisYear => (yearStart, false),
            BaseKind.LastYear => (yearStart.AddYears(-1), false),
            BaseKind.NextYear => (yearStart.AddYears(1), false),
            _ => (dayStart, settings.DayHasTime),
        };
    }

    private static bool TryReadPureRelative(string text, ref int position, DateTime now, CycleSettings settings,
        out DateTime current, out bool hasTime)
    {
        current = default;
        hasTime = false;
        if (position >= text.Length) return false;
        if (!TryReadSign(text, ref position, out var sign)) return false;
        if (!TryReadNumber(text, ref position, out var amount)) return false;
        if (!TryReadUnit(text, ref position, out var unit)) return false;

        hasTime = IsTimeUnit(unit);
        current = hasTime ? now : settings.DayStartAt(now);
        if (!hasTime) hasTime = settings.DayHasTime;
        Apply(ref current, ref hasTime, sign, amount, unit);
        return true;
    }

    private static bool TryApplyOffset(string text, ref int position, ref DateTime current, ref bool hasTime)
    {
        if (position >= text.Length) return false;
        if (!TryReadSign(text, ref position, out var sign)) return false;
        if (!TryReadNumber(text, ref position, out var amount)) return false;
        if (!TryReadUnit(text, ref position, out var unit)) return false;
        Apply(ref current, ref hasTime, sign, amount, unit);
        return true;
    }

    private static bool TryReadSign(string text, ref int position, out int sign)
    {
        sign = 0;
        if (position >= text.Length) return false;
        switch (text[position])
        {
            case '+':
            case '后':
                sign = 1;
                break;
            case '-':
            case '前':
                sign = -1;
                break;
            default:
                return false;
        }
        position++;
        return true;
    }

    private static bool TryReadNumber(string text, ref int position, out int amount)
    {
        amount = 0;
        var start = position;
        long value = 0;
        while (position < text.Length && text[position] is >= '0' and <= '9')
        {
            value = value * 10 + (text[position] - '0');
            if (value > 1_000_000) return false;
            position++;
        }
        if (position == start) return false;
        amount = (int)value;
        return true;
    }

    private static bool TryReadUnit(string text, ref int position, out UnitKind unit)
    {
        foreach (var item in Units)
        {
            if (!text.AsSpan(position).StartsWith(item.Text, StringComparison.Ordinal)) continue;
            position += item.Text.Length;
            unit = item.Kind;
            return true;
        }
        unit = default;
        return false;
    }

    private static bool IsTimeUnit(UnitKind unit) =>
        unit is UnitKind.Hour or UnitKind.Minute or UnitKind.Second;

    private static void Apply(ref DateTime current, ref bool hasTime, int sign, int amount, UnitKind unit)
    {
        switch (unit)
        {
            case UnitKind.Day:
                current = current.AddDays(sign * amount);
                break;
            case UnitKind.Week:
                current = current.AddDays(sign * amount * 7);
                break;
            case UnitKind.Month:
                current = current.AddMonths(sign * amount);
                break;
            case UnitKind.Year:
                current = current.AddYears(sign * amount);
                break;
            case UnitKind.Hour:
                current = current.AddHours(sign * amount);
                hasTime = true;
                break;
            case UnitKind.Minute:
                current = current.AddMinutes(sign * amount);
                hasTime = true;
                break;
            case UnitKind.Second:
                current = current.AddSeconds(sign * amount);
                hasTime = true;
                break;
        }
    }
}
