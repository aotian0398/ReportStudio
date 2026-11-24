using ClosedXML.Excel;
using ReportStudio.Models;
using ReportStudio.Storage;

namespace ReportStudio.Seed;

public static class SampleSeeder
{
    public static void Ensure(ReportStore store, AppPaths paths)
    {
        var xlsx = Path.Combine(paths.Root, "samples", "巡检明细.xlsx");
        if (!File.Exists(xlsx)) CreateWorkbook(xlsx);

        var dsPath = Path.Combine(paths.DataDir, "datasources.json");
        if (!File.Exists(dsPath))
        {
            store.DataSources.Add(new DataSourceDefinition
            {
                Id = "ds_devices",
                Name = "设备巡检明细",
                Project = "设备巡检",
                FilePath = "samples/巡检明细.xlsx",
                Sheet = "明细",
                HeaderRow = 1,
                HeaderRowCount = 1,
                Description = "内置示例：2026 年 1–10 月设备巡检记录"
            });
        }

        var metricPath = Path.Combine(paths.DataDir, "metrics.json");
        if (!File.Exists(metricPath))
        {
            var metrics = DefaultMetrics().ToList();
            foreach (var metric in metrics) metric.Project = "设备巡检";
            store.Metrics.AddRange(metrics);
        }

        var tablePath = Path.Combine(paths.DataDir, "tables.json");
        if (!File.Exists(tablePath))
        {
            store.Tables.Add(new TableDefinition
            {
                Id = "tbl_station",
                Name = "站点巡检汇总",
                Project = "设备巡检",
                SourceId = "ds_devices",
                GroupBy = "所属站点",
                Description = "内置示例：按站点汇总送检量、合格数与合格率",
                Columns =
                {
                    new TableColumn { Name = "送检数", Kind = "agg", Agg = "count" },
                    new TableColumn
                    {
                        Name = "合格数", Kind = "agg", Agg = "count",
                        Filters = { new FilterDefinition { Field = "检测结论", Operator = "=", Value = "合格" } }
                    },
                    new TableColumn
                    {
                        Name = "不合格数", Kind = "agg", Agg = "count",
                        Filters = { new FilterDefinition { Field = "检测结论", Operator = "=", Value = "不合格" } }
                    },
                    new TableColumn { Name = "缺陷数", Kind = "agg", Agg = "sum", Field = "缺陷数" },
                    new TableColumn
                    {
                        Name = "合格率", Kind = "expression", Expression = "[合格数] / [送检数]", Format = "0.00%"
                    }
                },
                OrderBy = "合格率",
                Descending = true
            });

            store.Tables.Add(new TableDefinition
            {
                Id = "tbl_monthly_sql",
                Name = "月度趋势（SQL）",
                Project = "设备巡检",
                Description = "内置示例：直接写 SQL 生成月度送检量与缺陷数",
                Sql = "SELECT 月份, COUNT(*) AS 送检数, SUM(缺陷数) AS 缺陷数\nFROM \"ds_devices\"\nGROUP BY 月份\nORDER BY 月份",
                SourceIds = { "ds_devices" },
                Columns =
                {
                    new TableColumn { Name = "送检数", Format = "#,##0" },
                    new TableColumn { Name = "缺陷数", Format = "#,##0" }
                }
            });
        }

        var templateSource = Path.Combine(paths.Root, "samples", "巡检报告模板.docx");
        var templatePath = Path.Combine(paths.TemplatesDir, "巡检报告模板.docx");
        if (store.Templates.Count == 0 && File.Exists(templateSource))
        {
            File.Copy(templateSource, templatePath, true);
            var info = new FileInfo(templatePath);
            store.Templates.Add(new TemplateDefinition
            {
                Id = "tpl_inspection",
                Name = "设备巡检报告",
                Project = "设备巡检",
                FileName = info.Name,
                Size = info.Length,
                Description = "内置示例模板：指标、明细表格、月度趋势与结论分布原生图表"
            });
        }

        store.SaveAll();
    }

    private static IEnumerable<MetricDefinition> DefaultMetrics()
    {
        yield return new MetricDefinition
        {
            Id = "m_total", Name = "送检总数", SourceId = "ds_devices", Agg = "count", Format = "#,##0", Unit = "台",
            Description = "本次统计范围内的设备总数"
        };
        yield return new MetricDefinition
        {
            Id = "m_pass", Name = "合格数", SourceId = "ds_devices", Agg = "count", Format = "#,##0", Unit = "台",
            Filters = { new FilterDefinition { Field = "检测结论", Operator = "=", Value = "合格" } }
        };
        yield return new MetricDefinition
        {
            Id = "m_fail", Name = "不合格数", SourceId = "ds_devices", Agg = "count", Format = "#,##0", Unit = "台",
            Filters = { new FilterDefinition { Field = "检测结论", Operator = "=", Value = "不合格" } }
        };
        yield return new MetricDefinition
        {
            Id = "m_review", Name = "复检数", SourceId = "ds_devices", Agg = "count", Format = "#,##0", Unit = "台",
            Filters = { new FilterDefinition { Field = "检测结论", Operator = "=", Value = "复检" } }
        };
        yield return new MetricDefinition
        {
            Id = "m_rate", Name = "合格率", Expression = "[m_pass] / [m_total]", Format = "0.00%",
            Description = "合格数 ÷ 送检总数"
        };
        yield return new MetricDefinition
        {
            Id = "m_defects", Name = "缺陷总数", SourceId = "ds_devices", Agg = "sum", Field = "缺陷数", Format = "#,##0", Unit = "项"
        };
        yield return new MetricDefinition
        {
            Id = "m_avg_defect", Name = "平均缺陷数", SourceId = "ds_devices", Agg = "avg", Field = "缺陷数", Format = "0.00", Unit = "项/台"
        };
        yield return new MetricDefinition
        {
            Id = "m_monthly", Name = "月度送检量", SourceId = "ds_devices", Agg = "count", GroupBy = "月份", Format = "#,##0"
        };
        yield return new MetricDefinition
        {
            Id = "m_results", Name = "结论分布", SourceId = "ds_devices", Agg = "count", GroupBy = "检测结论", Format = "#,##0"
        };
        yield return new MetricDefinition
        {
            Id = "m_stations", Name = "站点分布", SourceId = "ds_devices", Agg = "count", GroupBy = "所属站点", Format = "#,##0"
        };
        yield return new MetricDefinition
        {
            Id = "m_defect_monthly", Name = "月度缺陷数", SourceId = "ds_devices", Agg = "sum", Field = "缺陷数", GroupBy = "月份", Format = "#,##0"
        };
        yield return new MetricDefinition
        {
            Id = "m_fail_list", Name = "不合格设备清单", SourceId = "ds_devices", Agg = "concat", Field = "设备编号",
            Filters = { new FilterDefinition { Field = "检测结论", Operator = "=", Value = "不合格" } }
        };
    }

    private static void CreateWorkbook(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var rng = new Random(20261119);
        var devices = new[] { "馈线终端", "配电终端", "故障指示器", "环网柜", "电流互感器", "电压互感器" };
        var stations = new[] { "城南变", "城北变", "开发区变", "高新变", "滨江变" };
        var people = new[] { "张伟", "李娜", "王强", "刘洋", "陈静" };
        var months = Enumerable.Range(1, 10).Select(m => $"2026-{m:00}").ToArray();

        using var wb = new XLWorkbook();
        var ws = wb.AddWorksheet("明细");
        var headers = new[] { "设备编号", "设备名称", "所属站点", "月份", "检测日期", "检测结论", "缺陷数", "负责人" };
        for (var c = 0; c < headers.Length; c++)
        {
            var cell = ws.Cell(1, c + 1);
            cell.Value = headers[c];
            cell.Style.Font.Bold = true;
            cell.Style.Font.FontColor = XLColor.White;
            cell.Style.Fill.BackgroundColor = XLColor.FromHtml("#1F4E79");
            cell.Style.Alignment.Horizontal = XLAlignmentHorizontalValues.Center;
        }

        var row = 2;
        for (var i = 0; i < 186; i++)
        {
            var month = months[rng.Next(months.Length)];
            var year = 2026;
            var monthNo = int.Parse(month[5..]);
            var day = rng.Next(1, DateTime.DaysInMonth(year, monthNo) + 1);
            var roll = rng.Next(100);
            var result = roll < 82 ? "合格" : roll < 92 ? "不合格" : "复检";
            var defects = result switch
            {
                "合格" => 0,
                "复检" => rng.Next(1, 3),
                _ => rng.Next(1, 5)
            };

            ws.Cell(row, 1).Value = $"FTU-{year}-{i + 1:0000}";
            ws.Cell(row, 2).Value = devices[rng.Next(devices.Length)];
            ws.Cell(row, 3).Value = stations[rng.Next(stations.Length)];
            ws.Cell(row, 4).Value = month;
            ws.Cell(row, 5).Value = new DateTime(year, monthNo, day);
            ws.Cell(row, 5).Style.DateFormat.Format = "yyyy-mm-dd";
            ws.Cell(row, 6).Value = result;
            ws.Cell(row, 7).Value = defects;
            ws.Cell(row, 8).Value = people[rng.Next(people.Length)];
            row++;
        }

        ws.SheetView.FreezeRows(1);
        ws.RangeUsed()!.SetAutoFilter();
        ws.Columns().AdjustToContents();
        ws.Column(2).Width = 14;
        ws.Column(3).Width = 12;

        wb.SaveAs(path);
    }
}
