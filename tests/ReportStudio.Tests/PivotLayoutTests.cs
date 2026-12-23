using ReportStudio.Models;
using ReportStudio.Tables;
using Xunit;

namespace ReportStudio.Tests;

public class PivotLayoutTests
{
    private static TableData BuildTable(params object?[][] rows)
    {
        var table = new TableData { Name = "透视数据" };
        table.Columns.Add(new ColumnInfo { Name = "公司", Type = "Text" });
        table.Columns.Add(new ColumnInfo { Name = "月份", Type = "Text" });
        table.Columns.Add(new ColumnInfo { Name = "数量", Type = "Number" });
        table.Rows.AddRange(rows);
        return table;
    }

    private static TableData SampleTable() => BuildTable(
        new object?[] { "浦东", "1月", 10d },
        new object?[] { "浦东", "2月", 20d },
        new object?[] { "闵行", "1月", 5d },
        new object?[] { "闵行", "2月", 7d });

    [Fact]
    public void Pivot_generates_dynamic_columns_rows_and_totals()
    {
        var layout = new ReportTableLayout
        {
            Name = "月度透视",
            Pivot = new TableLayoutPivot
            {
                RowFields = { "公司" },
                ColumnField = "月份",
                Values = { new TableLayoutPivotValue { Field = "数量", Agg = "sum" } },
                ShowRowTotals = true,
                ShowColumnTotals = true
            }
        };

        var resolved = new ReportTableLayoutEngine().Resolve(layout, SampleTable());

        Assert.Empty(resolved.Warnings);
        Assert.Equal(4, resolved.Columns.Count);
        Assert.Equal(4, resolved.Rows.Count);
        Assert.Equal(new[] { "公司", "1月", "2月", "合计" }, resolved.Rows[0].Cells.Select(cell => cell.Text));
        Assert.Equal(new[] { "浦东", "10", "20", "30" }, resolved.Rows[1].Cells.Select(cell => cell.Text));
        Assert.Equal(new[] { "闵行", "5", "7", "12" }, resolved.Rows[2].Cells.Select(cell => cell.Text));
        Assert.Equal("summary", resolved.Rows[3].Kind);
        Assert.Equal(new[] { "合计", "15", "27", "42" }, resolved.Rows[3].Cells.Select(cell => cell.Text));
        Assert.True(resolved.Rows[3].Cells.All(cell => cell.Bold));
    }

    [Fact]
    public void Pivot_supports_multiple_values_with_grouped_headers()
    {
        var layout = new ReportTableLayout
        {
            Name = "多值透视",
            Pivot = new TableLayoutPivot
            {
                RowFields = { "公司" },
                ColumnField = "月份",
                Values =
                {
                    new TableLayoutPivotValue { Field = "数量", Agg = "sum", Label = "合计数量" },
                    new TableLayoutPivotValue { Field = "数量", Agg = "max", Label = "最大" }
                }
            }
        };

        var resolved = new ReportTableLayoutEngine().Resolve(layout, SampleTable());

        Assert.Equal(7, resolved.Columns.Count);
        Assert.Equal(5, resolved.Rows.Count);
        Assert.Equal("header", resolved.Rows[0].Kind);
        Assert.Equal("header", resolved.Rows[1].Kind);
        var top = resolved.Rows[0];
        Assert.Equal("公司", top.Cells[0].Text);
        Assert.Equal(2, top.Cells[0].RowSpan);
        Assert.Equal("1月", top.Cells[1].Text);
        Assert.Equal(2, top.Cells[1].ColSpan);
        Assert.Equal("2月", top.Cells[2].Text);
        Assert.Equal(2, top.Cells[2].ColSpan);
        Assert.Equal("合计", top.Cells[3].Text);
        Assert.Equal(2, top.Cells[3].ColSpan);

        var sub = resolved.Rows[1];
        Assert.Equal(new[] { "合计数量", "最大", "合计数量", "最大", "合计数量", "最大" },
            sub.Cells.Select(cell => cell.Text));
        Assert.Equal(new[] { 1, 2, 3, 4, 5, 6 }, sub.Cells.Select(cell => cell.Col));

        var pudong = resolved.Rows[2].Cells.Select(cell => cell.Text).ToArray();
        Assert.Equal(new[] { "浦东", "10", "10", "20", "20", "30", "20" }, pudong);
    }

    [Fact]
    public void Pivot_can_hide_row_and_column_totals()
    {
        var layout = new ReportTableLayout
        {
            Name = "无合计透视",
            Pivot = new TableLayoutPivot
            {
                RowFields = { "公司" },
                ColumnField = "月份",
                Values = { new TableLayoutPivotValue { Field = "数量", Agg = "sum" } },
                ShowRowTotals = false,
                ShowColumnTotals = false
            }
        };

        var resolved = new ReportTableLayoutEngine().Resolve(layout, SampleTable());

        Assert.Equal(3, resolved.Columns.Count);
        Assert.Equal(3, resolved.Rows.Count);
        Assert.Equal(new[] { "公司", "1月", "2月" }, resolved.Rows[0].Cells.Select(cell => cell.Text));
        Assert.DoesNotContain(resolved.Rows, row => row.Kind == "summary");
    }

    [Fact]
    public void Pivot_formats_null_dimension_values_and_reports_missing_fields()
    {
        var table = BuildTable(
            new object?[] { null, null, 3d },
            new object?[] { "浦东", "1月", 2d });
        var layout = new ReportTableLayout
        {
            Name = "空值透视",
            Pivot = new TableLayoutPivot
            {
                RowFields = { "公司" },
                ColumnField = "月份",
                Values = { new TableLayoutPivotValue { Field = "数量", Agg = "sum" } },
                NullLabel = "（空）"
            }
        };

        var resolved = new ReportTableLayoutEngine().Resolve(layout, table);
        Assert.Contains(resolved.Rows[0].Cells, cell => cell.Text == "（空）");
        Assert.Contains(resolved.Rows, row => row.Kind == "detail" &&
            row.Cells.Any(cell => cell.Text == "（空）"));

        var missing = new ReportTableLayout
        {
            Name = "缺失字段",
            Pivot = new TableLayoutPivot
            {
                RowFields = { "不存在" },
                ColumnField = "也不存在",
                Values = { new TableLayoutPivotValue { Field = "数量", Agg = "sum" } }
            }
        };
        var warnings = new List<string>();
        var bad = new ReportTableLayoutEngine().Resolve(missing, table, warnings: warnings);
        Assert.Empty(bad.Rows);
        Assert.Contains(warnings, warning => warning.Contains("透视列字段不存在"));
        Assert.Contains(warnings, warning => warning.Contains("透视行字段不存在"));
    }

    [Fact]
    public void Pivot_uses_source_summary_row_only_as_data_when_explicit_rows_provided()
    {
        var table = SampleTable();
        table.SummaryRowIndex = 3;
        var layout = new ReportTableLayout
        {
            Name = "忽略汇总行",
            Pivot = new TableLayoutPivot
            {
                RowFields = { "公司" },
                ColumnField = "月份",
                Values = { new TableLayoutPivotValue { Field = "数量", Agg = "sum" } }
            }
        };
        var fullData = table.Rows.Where((_, index) => index != table.SummaryRowIndex).ToList();
        var resolved = new ReportTableLayoutEngine().Resolve(layout, table,
            pageRows: table.Rows, summaryRowIndex: table.SummaryRowIndex, allDataRows: fullData);
        Assert.Equal(4, resolved.Rows.Count);
        Assert.Equal("35", resolved.Rows[3].Cells[^1].Text);
    }
}
