using System.Globalization;
using ReportStudio.Models;
using ReportStudio.Tenancy;
using Xunit;

namespace ReportStudio.Tests;

public class SnapshotTests
{
    private static ReportSnapshot Snapshot(string id, string key, DateTime start, DateTime end, string granularity = "week")
    {
        var period = new PeriodInfo { Key = key, Start = start, End = end, Granularity = granularity };
        return new ReportSnapshot
        {
            Id = id,
            TemplateId = "tpl",
            Period = period,
            CreatedAt = start.AddDays(3)
        };
    }

    private static SnapshotIndexEntry Entry(ReportSnapshot snapshot) => new()
    {
        Id = snapshot.Id,
        TemplateId = snapshot.TemplateId,
        PeriodKey = snapshot.Period.Key,
        PeriodStart = snapshot.Period.Start,
        PeriodEnd = snapshot.Period.End,
        Granularity = snapshot.Period.Granularity,
        CreatedAt = snapshot.CreatedAt
    };

    // ------------------------------------------------------------ parsing

    [Theory]
    [InlineData("2026-11", "month", "2026-11-01", "2026-11-30")]
    [InlineData("2026-11-23", "day", "2026-11-23", "2026-11-23")]
    [InlineData("2026Q4", "quarter", "2026-10-01", "2026-12-31")]
    [InlineData("2026", "year", "2026-01-01", "2026-12-31")]
    [InlineData("2026年11月", "month", "2026-11-01", "2026-11-30")]
    [InlineData("2026-11-18~2026-11-24", "custom", "2026-11-18", "2026-11-24")]
    public void Parses_common_period_labels(string text, string granularity, string start, string end)
    {
        var period = PeriodParser.Parse(text);

        Assert.Equal(granularity, period.Granularity);
        Assert.Equal(DateTime.Parse(start, CultureInfo.InvariantCulture), period.Start);
        Assert.Equal(DateTime.Parse(end, CultureInfo.InvariantCulture), period.End);
    }

    [Fact]
    public void Parses_iso_weeks()
    {
        var period = PeriodParser.Parse("2026-W46");
        var expectedStart = ISOWeek.ToDateTime(2026, 46, DayOfWeek.Monday);

        Assert.Equal("week", period.Granularity);
        Assert.Equal(expectedStart, period.Start);
        Assert.Equal(expectedStart.AddDays(6), period.End);
    }

    [Fact]
    public void Unparseable_label_keeps_the_key_only()
    {
        var period = PeriodParser.Parse("第46周（自定义）");

        Assert.False(period.HasDates);
        Assert.Equal("第46周（自定义）", period.Key);
    }

    [Theory]
    [InlineData("day", "2026-11-23")]
    [InlineData("month", "2026-11")]
    [InlineData("quarter", "2026-Q4")]
    [InlineData("year", "2026")]
    [InlineData("custom", "2026-11-18~2026-11-24")]
    public void Formats_period_keys(string granularity, string expected)
    {
        var period = PeriodParser.Parse(expected);
        period.Granularity = granularity;
        Assert.Equal(expected, PeriodFormatter.Key(period));
    }

    // ------------------------------------------------------------ resolution

    private static DateTime WeekStart(int year, int week) =>
        ISOWeek.ToDateTime(year, week, DayOfWeek.Monday).Date;

    [Fact]
    public void Previous_is_the_latest_period_that_ended_before_this_one()
    {
        var w44 = Snapshot("s44", "2026-W44", WeekStart(2026, 44), WeekStart(2026, 44).AddDays(6));
        var w45a = Snapshot("s45a", "2026-W45", WeekStart(2026, 45), WeekStart(2026, 45).AddDays(6));
        var w45b = Snapshot("s45b", "2026-W45", WeekStart(2026, 45), WeekStart(2026, 45).AddDays(6));
        w45b.CreatedAt = w45a.CreatedAt.AddDays(1);
        var entries = new[] { Entry(w44), Entry(w45a), Entry(w45b) };

        var previous = SnapshotResolver.FindPrevious(entries, PeriodParser.Parse("2026-W46"));

        Assert.NotNull(previous);
        Assert.Equal("s45b", previous!.Id);
    }

    [Fact]
    public void Rerunning_the_same_period_does_not_compare_with_itself()
    {
        var w44 = Snapshot("s44", "2026-W44", WeekStart(2026, 44), WeekStart(2026, 44).AddDays(6));
        var w45 = Snapshot("s45", "2026-W45", WeekStart(2026, 45), WeekStart(2026, 45).AddDays(6));
        var entries = new[] { Entry(w44), Entry(w45) };

        var previous = SnapshotResolver.FindPrevious(entries, PeriodParser.Parse("2026-W45"));

        Assert.NotNull(previous);
        Assert.Equal("s44", previous!.Id);
    }

    [Fact]
    public void Last_year_matches_the_same_week_of_the_previous_year()
    {
        var lastYear = Snapshot("s2025w46", "2025-W46",
            ISOWeek.ToDateTime(2025, 46, DayOfWeek.Monday),
            ISOWeek.ToDateTime(2025, 46, DayOfWeek.Monday).AddDays(6));
        var other = Snapshot("s2025w20", "2025-W20", new DateTime(2025, 5, 12), new DateTime(2025, 5, 18));
        var entries = new[] { Entry(lastYear), Entry(other) };

        var match = SnapshotResolver.FindLastYear(entries, PeriodParser.Parse("2026-W46"));

        Assert.NotNull(match);
        Assert.Equal("s2025w46", match!.Id);
    }

    [Fact]
    public void Last_year_is_ignored_when_too_far_away()
    {
        var entries = new[] { Entry(Snapshot("far", "2024-W01", new DateTime(2024, 1, 1), new DateTime(2024, 1, 7))) };

        Assert.Null(SnapshotResolver.FindLastYear(entries, PeriodParser.Parse("2026-W46")));
    }

    // ------------------------------------------------------------ store

    [Fact]
    public void Store_round_trips_typed_values()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "snapshots", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new SnapshotStore(dir);
            var table = new TableData { Name = "对比" };
            table.Columns.Add(new ColumnInfo { Name = "名称", Type = "Text" });
            table.Columns.Add(new ColumnInfo { Name = "数量", Type = "Number" });
            table.Columns.Add(new ColumnInfo { Name = "日期", Type = "Date" });
            table.Rows.Add(new object?[] { "A", 1.5d, new DateTime(2026, 1, 5) });

            var metrics = new Dictionary<string, MetricResult>
            {
                ["m_total"] = new() { Id = "m_total", Name = "总数", Value = 3d, Display = "3" },
                ["m_rate"] = new() { Id = "m_rate", Name = "比率", Value = 0.5d, Display = "50.00%" }
            };
            var tables = new Dictionary<string, TableData> { ["tbl_cmp"] = table };

            var snapshot = SnapshotFactory.Create("tpl", "模板", "job1", PeriodParser.Parse("2026-W46"),
                new Dictionary<string, string> { ["period"] = "2026-W46" }, new[] { "samples/a.xlsx" },
                metrics, tables, maxTableRows: 10);
            store.Save(snapshot);

            Assert.Single(store.List("tpl"));
            var loaded = store.Get(snapshot.Id);

            Assert.NotNull(loaded);
            Assert.Equal(3d, loaded!.Metrics["m_total"].Value);
            Assert.Equal(0.5d, loaded.Metrics["m_rate"].Value);
            Assert.Equal("A", loaded.Tables["tbl_cmp"].Rows[0][0]);
            Assert.Equal(1.5d, loaded.Tables["tbl_cmp"].Rows[0][1]);
            Assert.IsType<DateTime>(loaded.Tables["tbl_cmp"].Rows[0][2]);
            Assert.Contains("samples/a.xlsx", loaded.Sources);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Factory_caps_table_rows()
    {
        var table = new TableData { Name = "大表" };
        table.Columns.Add(new ColumnInfo { Name = "值", Type = "Number" });
        for (var i = 0; i < 5; i++) table.Rows.Add(new object?[] { (double)i });

        var snapshot = SnapshotFactory.Create("tpl", "模板", null, PersistPeriod(),
            null, null, new Dictionary<string, MetricResult>(), new Dictionary<string, TableData> { ["t"] = table }, maxTableRows: 2);

        Assert.Equal(2, snapshot.Tables["t"].Rows.Count);
        Assert.True(snapshot.Tables["t"].Truncated);
    }

    private static PeriodInfo PersistPeriod() => new()
    {
        Key = "2026-W46",
        Start = new DateTime(2026, 11, 9),
        End = new DateTime(2026, 11, 15),
        Granularity = "week"
    };
}
