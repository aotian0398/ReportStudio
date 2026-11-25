using ClosedXML.Excel;
using ReportStudio.Models;
using ReportStudio.Storage;

namespace ReportStudio.Tests;

/// <summary>
/// Isolated temp workspace for one test: a sample workbook plus the datasource and
/// metric definitions the engines need. Everything lives under a unique temp folder.
/// </summary>
public sealed class TestEnv : IDisposable
{
    public const string SourceId = "ds_test";
    public const string MapSourceId = "ds_map";

    public TestEnv()
    {
        Root = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(Root, "samples"));
        Paths = new AppPaths(Path.Combine(Root, "data"));

        WriteWorkbook(WorkbookPath);
        WriteMap(Path.Combine(Root, "samples", "映射表.xlsx"));

        Files = new LocalDataFileStore(Paths);
        Store = new ReportStore(Paths);
        Store.DataSources.Add(new DataSourceDefinition
        {
            Id = SourceId,
            Name = "测试明细",
            Project = "测试项目",
            FilePath = "samples/测试明细.xlsx",
            Sheet = "明细",
            HeaderRow = 1
        });
        Store.DataSources.Add(new DataSourceDefinition
        {
            Id = MapSourceId,
            Name = "类别负责人",
            Project = "测试项目",
            FilePath = "samples/映射表.xlsx",
            Sheet = "映射",
            HeaderRow = 1
        });
        Store.Metrics.AddRange(DefaultMetrics());
        Store.SaveAll();
    }

    /// <summary>Temp workspace root (the parent of the data directory).</summary>
    public string Root { get; }

    public AppPaths Paths { get; }

    /// <summary>Datasource file access for the temp workspace (what the services consume).</summary>
    public IDataFileStore Files { get; }

    public ReportStore Store { get; }

    public string WorkbookPath => Path.Combine(Root, "samples", "测试明细.xlsx");

    public string PathOf(string name) => Path.Combine(Root, name);

    /// <summary>3 data rows (A/甲/1, B/乙/2, C/甲/3) followed by a 合计 row.</summary>
    private static void WriteWorkbook(string path)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("明细");
        string[] headers = { "名称", "类别", "数量", "日期" };
        for (var c = 0; c < headers.Length; c++) ws.Cell(1, c + 1).Value = headers[c];

        ws.Cell(2, 1).Value = "A"; ws.Cell(2, 2).Value = "甲"; ws.Cell(2, 3).Value = 1; ws.Cell(2, 4).Value = new DateTime(2026, 1, 5);
        ws.Cell(3, 1).Value = "B"; ws.Cell(3, 2).Value = "乙"; ws.Cell(3, 3).Value = 2; ws.Cell(3, 4).Value = new DateTime(2026, 2, 6);
        ws.Cell(4, 1).Value = "C"; ws.Cell(4, 2).Value = "甲"; ws.Cell(4, 3).Value = 3; ws.Cell(4, 4).Value = new DateTime(2026, 3, 7);

        // Total row: reading must stop before it.
        ws.Cell(5, 1).Value = "合计";
        ws.Cell(5, 3).Value = 6;

        wb.SaveAs(path);
    }

    /// <summary>Only 甲 has an owner, so LEFT JOIN behaviour is observable.</summary>
    private static void WriteMap(string path)
    {
        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("映射");
        ws.Cell(1, 1).Value = "类别";
        ws.Cell(1, 2).Value = "负责人";
        ws.Cell(2, 1).Value = "甲";
        ws.Cell(2, 2).Value = "张三";
        wb.SaveAs(path);
    }

    private static IEnumerable<MetricDefinition> DefaultMetrics()
    {
        yield return new MetricDefinition { Id = "m_count", Name = "记录数", SourceId = SourceId, Agg = "count", Format = "#,##0" };
        yield return new MetricDefinition { Id = "m_qty", Name = "数量合计", SourceId = SourceId, Agg = "sum", Field = "数量", Format = "#,##0" };
        yield return new MetricDefinition
        {
            Id = "m_jia", Name = "甲类数", SourceId = SourceId, Agg = "count", Format = "#,##0",
            Filters = { new FilterDefinition { Field = "类别", Operator = "=", Value = "甲" } }
        };
        yield return new MetricDefinition { Id = "m_rate", Name = "甲类占比", Expression = "[m_jia] / [m_count]", Format = "0.00%" };
        yield return new MetricDefinition { Id = "m_by_cat", Name = "按类别计数", SourceId = SourceId, Agg = "count", GroupBy = "类别", Format = "#,##0" };
        yield return new MetricDefinition { Id = "m_cat_plain", Name = "类别（无格式）", SourceId = SourceId, Agg = "count", GroupBy = "类别" };
        yield return new MetricDefinition { Id = "m_first", Name = "首条名称", SourceId = SourceId, Agg = "first", Field = "名称" };
        yield return new MetricDefinition
        {
            Id = "m_qty_gte", Name = "数量大于等于参数", SourceId = SourceId, Agg = "count", Format = "#,##0",
            Filters = { new FilterDefinition { Field = "数量", Operator = ">=", Value = "{{p:qty}}" } }
        };
        yield return new MetricDefinition { Id = "m_cycle_a", Name = "循环A", Expression = "[m_cycle_b] + 1" };
        yield return new MetricDefinition { Id = "m_cycle_b", Name = "循环B", Expression = "[m_cycle_a] + 1" };
    }

    public void Dispose()
    {
        try { Directory.Delete(Root, true); } catch { /* temp files may still be mapped */ }
    }
}
