using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Tables;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// String / date / null helpers borrowed from Lightdash's formula language (MIT).
/// Dates travel as ISO text so a table cell can display them directly; arithmetic on them
/// (DATE_DIFF / DATE_ADD) still yields numbers or ISO text.
/// </summary>
public class ExpressionFunctionTests
{
    private static object Eval(string expression) => ExpressionEvaluator.Evaluate(expression, _ => 0);

    private static double Num(string expression) => Convert.ToDouble(Eval(expression));

    private static string Text(string expression) => Convert.ToString(Eval(expression)) ?? "";

    // ---------------------------------------------------------------- strings

    [Fact]
    public void Length_and_case_helpers_work()
    {
        Assert.Equal(3d, Num("len(\"abc\")"));
        Assert.Equal(3d, Num("length('中文A')"));
        Assert.Equal("abc", Text("lower(\"ABC\")"));
        Assert.Equal("ABC", Text("upper(\"abc\")"));
        Assert.Equal("甲", Text("trim(\"  甲  \")"));
    }

    [Fact]
    public void Left_and_right_clamp_to_the_string()
    {
        Assert.Equal("abc", Text("left(\"abcdef\", 3)"));
        Assert.Equal("def", Text("right(\"abcdef\", 3)"));
        Assert.Equal("abcdef", Text("left(\"abcdef\", 99)"));
        Assert.Equal("", Text("left(\"abcdef\", 0)"));
    }

    [Fact]
    public void Replace_swaps_every_occurrence()
    {
        Assert.Equal("2026-01-02", Text("replace(\"2026/01/02\", \"/\", \"-\")"));
        Assert.Equal("abc", Text("replace(\"abc\", \"\", \"x\")"));
    }

    [Fact]
    public void Substring_is_one_based_like_sql()
    {
        Assert.Equal("bcd", Text("substring(\"abcdef\", 2, 3)"));
        Assert.Equal("bcdef", Text("substring(\"abcdef\", 2)"));
        Assert.Equal("abcdef", Text("substring(\"abcdef\", 0, 10)"));
        Assert.Equal("", Text("substring(\"abcdef\", 99, 2)"));
        Assert.Equal("", Text("substring(\"abcdef\", 2, 0)"));
    }

    [Fact]
    public void Split_part_is_one_based_and_empty_when_out_of_range()
    {
        Assert.Equal("example.com", Text("split_part(\"a@example.com\", \"@\", 2)"));
        Assert.Equal("a", Text("split_part(\"a@example.com\", \"@\", 1)"));
        Assert.Equal("", Text("split_part(\"a@example.com\", \"@\", 5)"));
    }

    [Fact]
    public void Strpos_is_one_based_and_zero_when_missing()
    {
        Assert.Equal(3d, Num("strpos(\"hello\", \"ll\")"));
        Assert.Equal(0d, Num("strpos(\"hello\", \"zz\")"));
    }

    [Fact]
    public void Starts_with_returns_one_or_zero()
    {
        Assert.Equal(1d, Num("starts_with(\"https://x\", \"https://\")"));
        Assert.Equal(0d, Num("starts_with(\"http://x\", \"https://\")"));
    }

    // ---------------------------------------------------------------- dates

    [Fact]
    public void Today_and_now_are_iso_text()
    {
        Assert.Equal(DateTime.Today.ToString("yyyy-MM-dd"), Text("today()"));
        Assert.StartsWith(DateTime.Now.ToString("yyyy-MM-dd"), Text("now()"));
    }

    [Fact]
    public void Year_month_day_extract_parts()
    {
        Assert.Equal(2026d, Num("year(\"2026-03-15\")"));
        Assert.Equal(3d, Num("month(\"2026-03-15\")"));
        Assert.Equal(15d, Num("day(\"2026-03-15\")"));
    }

    [Fact]
    public void Last_day_handles_month_length_and_leap_years()
    {
        Assert.Equal("2026-02-28", Text("last_day(\"2026-02-10\")"));
        Assert.Equal("2024-02-29", Text("last_day(\"2024-02-10\")"));
        Assert.Equal("2026-04-30", Text("last_day(\"2026-04-30\")"));
    }

    [Fact]
    public void Date_trunc_snaps_to_the_period_start()
    {
        Assert.Equal("2026-03-01", Text("date_trunc(\"month\", \"2026-03-15\")"));
        Assert.Equal("2026-01-01", Text("date_trunc(\"year\", \"2026-03-15\")"));
        Assert.Equal("2026-01-01", Text("date_trunc(\"quarter\", \"2026-02-15\")"));
        Assert.Equal("2026-03-09", Text("date_trunc(\"week\", \"2026-03-15\")"));   // Monday
    }

    [Fact]
    public void Date_add_and_sub_move_by_whole_units()
    {
        Assert.Equal("2026-06-15", Text("date_add(\"2026-03-15\", 3, \"month\")"));
        Assert.Equal("2026-03-14", Text("date_sub(\"2026-03-15\", 1, \"day\")"));
        Assert.Equal("2027-03-15", Text("date_add(\"2026-03-15\", 1, \"year\")"));
        Assert.Equal("2026-03-22", Text("date_add(\"2026-03-15\", 1, \"week\")"));
    }

    [Fact]
    public void Date_diff_counts_calendar_units_and_is_signed()
    {
        Assert.Equal(2d, Num("date_diff(\"2026-01-31\", \"2026-03-01\", \"month\")"));
        Assert.Equal(-2d, Num("date_diff(\"2026-03-01\", \"2026-01-31\", \"month\")"));
        Assert.Equal(10d, Num("date_diff(\"2026-03-01\", \"2026-03-11\", \"day\")"));
        // Calendar-boundary semantics: a whole year must be *crossed*.
        Assert.Equal(0d, Num("date_diff(\"2026-01-01\", \"2026-12-31\", \"year\")"));
        Assert.Equal(1d, Num("date_diff(\"2026-12-31\", \"2027-01-01\", \"year\")"));
    }

    [Fact]
    public void Dates_are_parsed_from_slash_and_chinese_text()
    {
        Assert.Equal(2026d, Num("year(\"2026/03/15\")"));
        Assert.Equal(3d, Num("month(\"2026年3月15日\")"));
    }

    [Fact]
    public void Unknown_units_and_bad_dates_are_reported()
    {
        var unit = Assert.Throws<FormatException>(() => Eval("date_add(\"2026-03-15\", 1, \"fortnight\")"));
        Assert.Contains("未知的时间单位", unit.Message);

        var date = Assert.Throws<FormatException>(() => Eval("year(\"不是日期\")"));
        Assert.Contains("无法把", date.Message);
    }

    // ---------------------------------------------------------------- null

    [Fact]
    public void Coalesce_skips_empty_values()
    {
        Assert.Equal("x", Text("coalesce(\"\", \"x\")"));
        Assert.Equal(5d, Num("coalesce(5, 6)"));
        Assert.Equal("", Text("coalesce(\"\")"));
    }

    [Fact]
    public void Isnull_reports_empty_text_and_zero_for_values()
    {
        Assert.Equal(1d, Num("isnull(\"\")"));
        Assert.Equal(0d, Num("isnull(5)"));
    }

    [Fact]
    public void Date_functions_work_in_a_table_expression_column()
    {
        using var env = new TestEnv();
        var definition = new TableDefinition
        {
            Id = "tbl_days",
            Name = "距今天数",
            SourceId = TestEnv.SourceId,
            OrderBy = "名称",
            Columns =
            {
                new TableColumn { Name = "名称", Kind = "field", Field = "名称" },
                new TableColumn { Name = "日期", Kind = "field", Field = "日期" },
                new TableColumn
                {
                    Name = "距今天数",
                    Kind = "expression",
                    Expression = "date_diff([日期], today(), \"day\")"
                }
            }
        };

        using var db = new DuckDbSession();
        var table = new TableEngine(env.Store, new XlsxService(env.Files)).Build(definition, db, null);

        Assert.Equal(3, table.Rows.Count);
        var expected = (DateTime.Today - new DateTime(2026, 1, 5)).Days;
        Assert.Equal((double)expected, Convert.ToDouble(table.Rows[0][2]));
    }
}
