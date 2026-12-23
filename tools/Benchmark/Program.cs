using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using ReportStudio.Dashboards;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Rendering;
using ReportStudio.Storage;
using ReportStudio.Tables;

namespace ReportStudio.Benchmark;

internal sealed record BenchResult(
    string Name, double MedianMs, double MeanMs, double MinMs, double MaxMs, int Iterations, string Detail);

internal sealed class Options
{
    public int Rows { get; set; } = 200_000;
    public int Iterations { get; set; } = 3;
    public int Warmup { get; set; } = 1;
    public string? Out { get; set; }
    public bool Rebuild { get; set; }
    public bool GenerateOnly { get; set; }
    public bool Help { get; set; }

    public static Options Parse(string[] args)
    {
        var options = new Options();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            string Next()
            {
                if (i + 1 >= args.Length) throw new ArgumentException($"缺少 {arg} 的参数");
                return args[++i];
            }
            switch (arg)
            {
                case "--rows": options.Rows = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--iterations": options.Iterations = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--warmup": options.Warmup = int.Parse(Next(), CultureInfo.InvariantCulture); break;
                case "--out": options.Out = Next(); break;
                case "--rebuild": options.Rebuild = true; break;
                case "--generate-only": options.GenerateOnly = true; break;
                case "--help" or "-h": options.Help = true; break;
                default: throw new ArgumentException($"未知参数：{arg}");
            }
        }
        options.Rows = Math.Clamp(options.Rows, 100, 5_000_000);
        options.Iterations = Math.Clamp(options.Iterations, 1, 20);
        options.Warmup = Math.Clamp(options.Warmup, 0, 5);
        return options;
    }
}

internal static class Program
{
    private const string Project = "Benchmark";
    private const string TableName = "sales_bench";

    private static readonly string[] Companies =
        Enumerable.Range(1, 24).Select(i => $"公司{i:00}").ToArray();

    private static readonly string[] Regions =
    {
        "华东", "华北", "华南", "华中", "西南", "西北", "东北", "海外"
    };

    private static readonly string[] Categories =
    {
        "抢修", "计划检修", "技改", "基建", "抢修备件", "运维耗材", "计量装置", "自动化", "信息化", "其他"
    };

    private static readonly string[] Channels = { "直营", "经销", "线上", "大客户" };
    private static readonly string[] Statuses = { "已完成", "处理中", "已取消" };
    private static readonly string[] Notes = { "常规订单", "重点客户", "加急", "合同订单", "年度框架" };

    public static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        Options options;
        try
        {
            options = Options.Parse(args);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            Console.Error.WriteLine("使用 --help 查看参数。");
            return 2;
        }
        if (options.Help)
        {
            Console.WriteLine("""
                ReportStudio Benchmark — 合成数据 + SQL 下推 / 复杂布局 / 导出性能测试

                用法：
                  dotnet run --project tools/Benchmark -c Release -- [options]

                选项：
                  --rows N           生成的数据行数（默认 200000，范围 100..5000000）
                  --iterations N     每个场景的测量次数（默认 3）
                  --warmup N         每个场景的预热次数（默认 1）
                  --out DIR          输出目录（默认 <repo>/benchmark/out）
                  --rebuild          强制重新生成 SQLite 数据文件
                  --generate-only    只生成测试数据，不运行性能测试
                  --help, -h         显示帮助
                """);
            return 0;
        }

        var repoRoot = FindRepoRoot();
        var outDir = Path.GetFullPath(options.Out ?? Path.Combine(repoRoot, "benchmark", "out"));
        Directory.CreateDirectory(outDir);
        var dbPath = Path.Combine(outDir, $"sales_{options.Rows}.sqlite");

        Console.WriteLine($"数据文件：{dbPath}");
        EnsureDatabase(dbPath, options.Rows, options.Rebuild);
        var dbSize = new FileInfo(dbPath).Length;
        Console.WriteLine($"数据行数：{options.Rows:N0}，SQLite：{dbSize / 1024.0 / 1024.0:F1} MB");
        if (options.GenerateOnly)
        {
            Console.WriteLine("仅生成数据，benchmark 未执行。");
            return 0;
        }

        return Run(options, outDir, dbPath, dbSize);
    }

    private static int Run(Options options, string outDir, string dbPath, long dbSize)
    {
        Console.WriteLine();
        Console.WriteLine($"开始 benchmark：{options.Iterations} 次测量 / {options.Warmup} 次预热");
        Console.WriteLine();

        var paths = new AppPaths(Path.Combine(outDir, "runtime-data"));
        var files = new LocalDataFileStore(paths);
        var store = new ReportStore(paths);
        var columns = BuildColumns();

        var sourceFull = NewSource("ds_bench_full", dbPath, columns);
        var sourceFiltered = NewSource("ds_bench_filtered", dbPath, columns);
        sourceFiltered.Filters.Add(new FilterDefinition { Field = "company", Operator = "=", Value = "{{p:company}}" });
        sourceFiltered.Filters.Add(new FilterDefinition { Field = "amount", Operator = ">=", Value = "{{p:minAmount}}" });

        var sourcePreagg = NewSource("ds_bench_preagg", dbPath, columns);
        sourcePreagg.GroupBy.AddRange(new[] { "company", "region", "category" });
        sourcePreagg.Aggregates.Add(new PreAggregateColumn { Function = "sum", Field = "amount", Alias = "金额" });
        sourcePreagg.Aggregates.Add(new PreAggregateColumn { Function = "sum", Field = "quantity", Alias = "数量" });

        var sourceFallback = NewSource("ds_bench_fallback", dbPath, columns);
        sourceFallback.ComputedColumns.Add(new ComputedColumn { Name = "amount_copy", Expression = "\"amount\"" });

        var sourceExtract = NewSource("ds_bench_extract", dbPath, columns);
        sourceExtract.Filters.Add(new FilterDefinition { Field = "company", Operator = "=", Value = "{{p:company}}" });

        store.DataSources.AddRange(new[] { sourceFull, sourceFiltered, sourcePreagg, sourceFallback, sourceExtract });
        store.Parameters.Add(new ParameterDefinition
        {
            Id = "p_bench_company", Name = "company", Project = Project, Type = "text", DefaultValue = Companies[0]
        });
        store.Parameters.Add(new ParameterDefinition
        {
            Id = "p_bench_min_amount", Name = "minAmount", Project = Project, Type = "number", DefaultValue = "500"
        });

        var metricCompany = new MetricDefinition
        {
            Id = "m_bench_company", Name = "指定公司金额", Project = Project,
            SourceId = sourceFull.Id, Agg = "sum", Field = "amount",
            Filters = { new FilterDefinition { Field = "company", Operator = "=", Value = "{{p:company}}" } }
        };
        var metricCompanyFallback = new MetricDefinition
        {
            Id = "m_bench_company_fallback", Name = "指定公司金额（回退）", Project = Project,
            SourceId = sourceFallback.Id, Agg = "sum", Field = "amount",
            Filters = { new FilterDefinition { Field = "company", Operator = "=", Value = "{{p:company}}" } }
        };
        var metricTotal = new MetricDefinition
        {
            Id = "m_bench_total", Name = "全量金额", Project = Project,
            SourceId = sourceFull.Id, Agg = "sum", Field = "amount"
        };
        var metricRegion = new MetricDefinition
        {
            Id = "m_bench_region", Name = "区域金额", Project = Project,
            SourceId = sourceFull.Id, Agg = "sum", Field = "amount", GroupBy = "region"
        };
        store.Metrics.AddRange(new[] { metricCompany, metricCompanyFallback, metricTotal, metricRegion });

        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["company"] = Companies[0],
            ["minAmount"] = "500"
        };
        var results = new List<BenchResult>();
        var expected = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        // 1) Full materialisation, no pushdown.
        var fullRows = 0;
        results.Add(Measure("① 全量读取数据源（无筛选）", options, () =>
        {
            var xlsx = new XlsxService(files, store);
            var table = xlsx.Read(sourceFull, parameters);
            fullRows = table.Rows.Count;
            return $"{table.Rows.Count:N0} 行 / {table.Columns.Count} 列";
        }));

        // 2) Row filter pushdown with typed parameters.
        var filteredRows = 0;
        results.Add(Measure("② 行筛选下推（company + amount 参数）", options, () =>
        {
            var xlsx = new XlsxService(files, store);
            var table = xlsx.Read(sourceFiltered, parameters);
            filteredRows = table.Rows.Count;
            return $"{table.Rows.Count:N0} 行";
        }));

        // 3) Pre-aggregation pushdown.
        var preaggRows = 0;
        results.Add(Measure("③ 预聚合下推（GROUP BY 公司/区域/类别）", options, () =>
        {
            var xlsx = new XlsxService(files, store);
            var table = xlsx.Read(sourcePreagg, parameters);
            preaggRows = table.Rows.Count;
            return $"{table.Rows.Count:N0} 行";
        }));

        // 4) Metric aggregate pushdown.
        results.Add(Measure("④ 指标聚合下推（带参数筛选）", options, () =>
        {
            using var db = new DuckDbSession();
            var engine = new MetricEngine(store, new XlsxService(files, store));
            var result = engine.Evaluate(metricCompany.Id, db, parameters);
            expected["pushed"] = Convert.ToDouble(result.Value ?? 0d, CultureInfo.InvariantCulture);
            return $"值 = {result.Display}";
        }));

        // 5) Metric fallback (full read + in-memory DuckDB aggregation).
        results.Add(Measure("⑤ 指标回退路径（全量读取 + 内存聚合）", options, () =>
        {
            using var db = new DuckDbSession();
            var engine = new MetricEngine(store, new XlsxService(files, store));
            var result = engine.Evaluate(metricCompanyFallback.Id, db, parameters);
            expected["fallback"] = Convert.ToDouble(result.Value ?? 0d, CultureInfo.InvariantCulture);
            return $"值 = {result.Display}";
        }));

        // 6) Grouped metric pushdown.
        results.Add(Measure("⑥ 分组指标下推（按区域）", options, () =>
        {
            using var db = new DuckDbSession();
            var engine = new MetricEngine(store, new XlsxService(files, store));
            var result = engine.Evaluate(metricRegion.Id, db, parameters);
            return $"{(result.Series?.Categories.Count ?? 0)} 个分类";
        }));

        // 7) Table engine pushdown: GROUP BY directly in the source database.
        var tablePushDefinition = new TableDefinition
        {
            Id = "tbl_bench_push",
            Name = "公司汇总下推",
            Project = Project,
            SourceId = sourceFull.Id,
            GroupBy = "company",
            OrderBy = "金额合计",
            Descending = true,
            Filters = { new FilterDefinition { Field = "amount", Operator = ">=", Value = "{{p:minAmount}}" } },
            Columns =
            {
                new TableColumn { Name = "金额合计", Kind = "agg", Agg = "sum", Field = "amount" },
                new TableColumn { Name = "笔数", Kind = "agg", Agg = "count" }
            }
        };
        TableData? pushedTable = null;
        results.Add(Measure("⑦ 表格引擎下推（GROUP BY 公司 + 过滤 + 参数）", options, () =>
        {
            using var db = new DuckDbSession();
            var xlsx = new XlsxService(files, store, null, paths);
            pushedTable = new TableEngine(store, xlsx).Build(tablePushDefinition, db, parameters);
            return $"{pushedTable.Rows.Count} 行 / 源库聚合";
        }));

        // 8) Same table over a source with a computed column, forcing the regular path.
        var tableFallbackDefinition = new TableDefinition
        {
            Id = "tbl_bench_fallback",
            Name = "公司汇总回退",
            Project = Project,
            SourceId = sourceFallback.Id,
            GroupBy = "company",
            OrderBy = "金额合计",
            Descending = true,
            Filters = { new FilterDefinition { Field = "amount", Operator = ">=", Value = "{{p:minAmount}}" } },
            Columns =
            {
                new TableColumn { Name = "金额合计", Kind = "agg", Agg = "sum", Field = "amount" },
                new TableColumn { Name = "笔数", Kind = "agg", Agg = "count" }
            }
        };
        TableData? fallbackTable = null;
        results.Add(Measure("⑧ 表格引擎回退（全量读取 + DuckDB 聚合）", options, () =>
        {
            using var db = new DuckDbSession();
            var xlsx = new XlsxService(files, store, null, paths);
            fallbackTable = new TableEngine(store, xlsx).Build(tableFallbackDefinition, db, parameters);
            return $"{fallbackTable.Rows.Count} 行 / 内存聚合";
        }));

        // 9) Cold streaming extraction to a persistent ZSTD Parquet extract.
        var coldSource = NewSource("ds_bench_cold_" + Guid.NewGuid().ToString("N")[..8], dbPath, columns);
        store.DataSources.Add(coldSource);
        ColumnarExtractInfo? coldExtract = null;
        var coldOptions = new Options { Iterations = 1, Warmup = 0 };
        results.Add(Measure("⑨ Parquet 列式抽取冷启动（流式写入）", coldOptions, () =>
        {
            var xlsx = new XlsxService(files, store, null, paths);
            coldExtract = xlsx.EnsureDatabaseExtract(coldSource, parameters);
            if (coldExtract is null) throw new InvalidOperationException("Parquet 抽取未启用或来源不满足条件");
            return $"{coldExtract.RowCount:N0} 行 / {coldExtract.Bytes / 1024.0 / 1024.0:F1} MB";
        }));

        // 10) Warm extract-backed table with an expression column.
        var tableExtractDefinition = new TableDefinition
        {
            Id = "tbl_bench_extract",
            Name = "Parquet 抽取表格",
            Project = Project,
            SourceId = sourceExtract.Id,
            GroupBy = "category",
            OrderBy = "金额合计",
            Descending = true,
            Columns =
            {
                new TableColumn { Name = "金额合计", Kind = "agg", Agg = "sum", Field = "amount" },
                new TableColumn { Name = "笔数", Kind = "agg", Agg = "count" },
                new TableColumn { Name = "双倍金额", Kind = "expression", Expression = "[金额合计] * 2" }
            }
        };
        TableData? extractTable = null;
        results.Add(Measure("⑩ Parquet 抽取复用 + 表达式表格", options, () =>
        {
            using var db = new DuckDbSession();
            var xlsx = new XlsxService(files, store, null, paths);
            extractTable = new TableEngine(store, xlsx).Build(tableExtractDefinition, db, parameters);
            return $"{extractTable.Rows.Count} 行 / 表达式列在 DuckDB 计算";
        }));

        // 11) Report designer dashboard evaluation + offline HTML.
        var dashboard = new DashboardDefinition
        {
            Id = "dash_bench", Name = "Benchmark 报告设计器", Project = Project, Width = 1280, Height = 800,
            Canvases =
            {
                new DashboardCanvas
                {
                    Id = "canvas_bench", Name = "总览", IsStart = true,
                    Cards =
                    {
                        new DashboardCard { Id = "card_total", Type = "metric", Title = "全量金额", MetricId = metricTotal.Id, X = 20, Y = 20, W = 300, H = 160, Z = 1 },
                        new DashboardCard { Id = "card_region", Type = "chart", Title = "区域金额", ChartType = "bar", MetricId = metricRegion.Id, X = 340, Y = 20, W = 900, H = 380, Z = 2 },
                        new DashboardCard { Id = "card_company", Type = "metric", Title = "指定公司金额", MetricId = metricCompany.Id, X = 20, Y = 200, W = 300, H = 160, Z = 3 }
                    }
                }
            }
        };
        results.Add(Measure("⑪ 报告设计器求值 + HTML 渲染（3 卡片）", options, () =>
        {
            using var db = new DuckDbSession();
            var xlsx = new XlsxService(files, store, null, paths);
            var evaluator = new DashboardEvaluator(store, new MetricEngine(store, xlsx), new TableEngine(store, xlsx));
            var cards = evaluator.Evaluate(dashboard, dashboard.Canvases[0], db, bypassCache: true);
            var html = DashboardHtmlRenderer.Render(dashboard, dashboard.Canvases,
                (_, card) => cards.TryGetValue(card.Id, out var data) ? data : null,
                new Dictionary<string, string>(), navigation: false);
            return $"{cards.Count} 卡片 / {html.Length:N0} 字符";
        }));

        // 8) Complex report table layout resolution.
        var preaggTable = new XlsxService(files, store, null, paths).Read(sourcePreagg, parameters);
        var layout = BuildLayout();
        TableLayoutResolved? resolved = null;
        results.Add(Measure("⑫ 中式复杂布局解析（多级表头/合并/小计/合计）", options, () =>
        {
            var fullData = preaggTable.Rows.Where((_, index) => index != preaggTable.SummaryRowIndex).ToList();
            resolved = new ReportTableLayoutEngine().Resolve(layout, preaggTable, preaggTable.Rows,
                preaggTable.SummaryRowIndex, fullData);
            return $"{preaggTable.Rows.Count:N0} 数据行 → {resolved.Rows.Count:N0} 渲染行 / {resolved.Warnings.Count} 警告";
        }));

        // 9) HTML / XLSX / DOCX exports of that layout.
        results.Add(Measure("⑬ 布局 HTML 渲染", options, () =>
        {
            var html = ReportTableHtmlRenderer.Render(resolved!);
            return $"{html.Length:N0} 字符";
        }));
        results.Add(Measure("⑭ 布局导出 XLSX（含合并单元格）", options, () =>
        {
            var bytes = TableLayoutExporter.ToXlsx(resolved!, "Benchmark");
            return $"{bytes.Length / 1024.0:N0} KB";
        }));
        results.Add(Measure("⑮ 布局导出 DOCX（含合并单元格）", options, () =>
        {
            var bytes = TableLayoutExporter.ToDocx(resolved!, "Benchmark 布局");
            return $"{bytes.Length / 1024.0:N0} KB";
        }));

        // Correctness checks that also make the output trustworthy.
        var problems = new List<string>();
        if (fullRows <= 0) problems.Add("全量读取没有返回数据");
        if (fullRows > 0 && filteredRows >= fullRows)
            problems.Add("行筛选没有减少返回行数");
        if (preaggRows <= 0) problems.Add("预聚合没有返回数据");
        if (expected.TryGetValue("pushed", out var pushed) && expected.TryGetValue("fallback", out var fallback) &&
            Math.Abs(pushed - fallback) > 0.01)
            problems.Add($"聚合下推结果与回退结果不一致：{pushed} vs {fallback}");
        if (resolved is null || !resolved.Rows.Any(row => row.Kind == "summary"))
            problems.Add("布局解析没有产生合计行");
        if (resolved is null || !resolved.Rows.Any(row => row.Kind == "footer"))
            problems.Add("布局解析没有产生表尾行");
        if (pushedTable is not null && fallbackTable is not null &&
            !SameTableResult(pushedTable, fallbackTable))
            problems.Add("表格引擎下推结果与回退路径不一致");
        if (extractTable is null || extractTable.Rows.Count == 0)
            problems.Add("Parquet 抽取表格没有返回数据");
        if (coldExtract is null || coldExtract.RowCount != options.Rows)
            problems.Add("Parquet 冷抽取行数不正确");

        var pushSql = DatabaseSourceReader.DescribePushDown(sourceFiltered, parameters,
            store.ParameterTypes(Project), store.OptionalParameterNames(Project));
        var metricSql = MetricSqlPushdown.TryBuild(sourceFull, metricCompany,
            store.EffectiveParameters(Project, parameters), store.ParameterTypes(Project),
            store.OptionalParameterNames(Project), null, out _) ?? "(未下推)";

        var environment = new
        {
            Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            Runtime = RuntimeInformation.FrameworkDescription,
            Os = RuntimeInformation.OSDescription,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            ProcessorCount = Environment.ProcessorCount,
            Rows = options.Rows,
            SqliteMb = Math.Round(dbSize / 1024.0 / 1024.0, 2),
            Iterations = options.Iterations,
            Warmup = options.Warmup
        };
        var markdownPath = Path.Combine(outDir, $"benchmark-{options.Rows}.md");
        var markdown = BuildMarkdown(environment, results, pushSql, metricSql, problems);
        File.WriteAllText(markdownPath, markdown, new UTF8Encoding(false));
        var jsonPath = Path.Combine(outDir, $"benchmark-{options.Rows}.json");
        File.WriteAllText(jsonPath, JsonSerializer.Serialize(new
        {
            environment,
            results,
            correctness = problems.Count == 0 ? "ok" : "failed",
            problems,
            pushdownSql = pushSql,
            metricPushdownSql = metricSql
        }, new JsonSerializerOptions { WriteIndented = true }), new UTF8Encoding(false));

        PrintResults(results, expected, resolved);
        Console.WriteLine();
        Console.WriteLine($"Markdown：{markdownPath}");
        Console.WriteLine($"JSON：{jsonPath}");
        if (problems.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine("正确性校验失败：");
            foreach (var problem in problems) Console.WriteLine(" - " + problem);
            return 1;
        }
        Console.WriteLine("正确性校验：通过");
        return 0;
    }

    private static bool SameTableResult(TableData left, TableData right)
    {
        if (left.Rows.Count != right.Rows.Count || left.Columns.Count != right.Columns.Count) return false;
        var rightByKey = new Dictionary<string, object?[]>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in right.Rows)
        {
            var key = row.Length > 0 ? Convert.ToString(row[0], CultureInfo.InvariantCulture) ?? "" : "";
            rightByKey[key] = row;
        }
        foreach (var row in left.Rows)
        {
            var key = row.Length > 0 ? Convert.ToString(row[0], CultureInfo.InvariantCulture) ?? "" : "";
            if (!rightByKey.TryGetValue(key, out var other)) return false;
            for (var c = 1; c < left.Columns.Count; c++)
            {
                var a = c < row.Length ? row[c] : null;
                var b = c < other.Length ? other[c] : null;
                if (a is null && b is null) continue;
                if (a is null || b is null) return false;
                if (double.TryParse(Convert.ToString(a, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out var da) &&
                    double.TryParse(Convert.ToString(b, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out var db))
                {
                    if (Math.Abs(da - db) > 0.01) return false;
                }
                else if (!string.Equals(Convert.ToString(a, CultureInfo.InvariantCulture),
                             Convert.ToString(b, CultureInfo.InvariantCulture), StringComparison.Ordinal))
                {
                    return false;
                }
            }
        }
        return true;
    }

    private static BenchResult Measure(string name, Options options, Func<string> action)
    {
        for (var i = 0; i < options.Warmup; i++) action();
        var times = new List<double>(options.Iterations);
        var detail = "";
        for (var i = 0; i < options.Iterations; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            var watch = Stopwatch.StartNew();
            detail = action();
            watch.Stop();
            times.Add(watch.Elapsed.TotalMilliseconds);
        }
        var sorted = times.OrderBy(value => value).ToList();
        var median = sorted.Count % 2 == 1
            ? sorted[sorted.Count / 2]
            : (sorted[sorted.Count / 2 - 1] + sorted[sorted.Count / 2]) / 2.0;
        return new BenchResult(name, Math.Round(median, 1), Math.Round(times.Average(), 1),
            Math.Round(sorted[0], 1), Math.Round(sorted[^1], 1), options.Iterations, detail);
    }

    private static void PrintResults(List<BenchResult> results, Dictionary<string, double> expected,
        TableLayoutResolved? resolved)
    {
        Console.WriteLine($"{"场景",-44} {"中位数",10} {"最小",10} {"平均",10} {"最大",10}  说明");
        Console.WriteLine(new string('-', 120));
        foreach (var result in results)
        {
            Console.WriteLine(
                $"{result.Name,-44} {result.MedianMs,8:F1}ms {result.MinMs,8:F1}ms {result.MeanMs,8:F1}ms {result.MaxMs,8:F1}ms  {result.Detail}");
        }
        if (expected.Count == 2)
            Console.WriteLine($"\n参数化指标校验：下推 = {expected.GetValueOrDefault("pushed"):0.##}，回退 = {expected.GetValueOrDefault("fallback"):0.##}");
        if (resolved is not null)
            Console.WriteLine($"布局校验：{resolved.Rows.Count:N0} 渲染行，合计行 = {resolved.Rows.Count(row => row.Kind == "summary")}，表尾行 = {resolved.Rows.Count(row => row.Kind == "footer")}");
    }

    private static string BuildMarkdown(object environment, List<BenchResult> results,
        string pushSql, string metricSql, List<string> problems)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# ReportStudio Benchmark 结果");
        sb.AppendLine();
        sb.AppendLine("> 数据由 `tools/Benchmark` 生成，SQLite 单文件，所有指标均为重复测量的中位数。不同机器 / 磁盘 / CPU 会得到不同绝对值，建议在同一台机器上比较场景之间的相对差异。");
        sb.AppendLine();
        sb.AppendLine("## 环境与数据");
        sb.AppendLine();
        var json = JsonSerializer.SerializeToElement(environment);
        foreach (var property in json.EnumerateObject())
        {
            var label = property.Name switch
            {
                "Timestamp" => "时间",
                "Runtime" => "运行时",
                "Os" => "操作系统",
                "Architecture" => "架构",
                "ProcessorCount" => "CPU 逻辑核数",
                "Rows" => "数据行数",
                "SqliteMb" => "SQLite 文件大小 (MB)",
                "Iterations" => "每个场景测量次数",
                "Warmup" => "预热次数",
                _ => property.Name
            };
            sb.AppendLine($"- **{label}**：{property.Value}");
        }
        sb.AppendLine();
        sb.AppendLine("## 结果");
        sb.AppendLine();
        sb.AppendLine("| 场景 | 中位数 (ms) | 最小 (ms) | 平均 (ms) | 最大 (ms) | 说明 |");
        sb.AppendLine("| --- | ---: | ---: | ---: | ---: | --- |");
        foreach (var result in results)
        {
            sb.AppendLine($"| {Escape(result.Name)} | {result.MedianMs:F1} | {result.MinMs:F1} | {result.MeanMs:F1} | {result.MaxMs:F1} | {Escape(result.Detail)} |");
        }
        sb.AppendLine();
        sb.AppendLine("## 下推 SQL 示例");
        sb.AppendLine();
        sb.AppendLine("```sql");
        sb.AppendLine(SqlTextBlock(pushSql));
        sb.AppendLine("```");
        sb.AppendLine();
        sb.AppendLine("参数化指标聚合下推：");
        sb.AppendLine();
        sb.AppendLine("```sql");
        sb.AppendLine(SqlTextBlock(metricSql));
        sb.AppendLine("```");
        sb.AppendLine();
        sb.AppendLine("## 正确性校验");
        sb.AppendLine();
        if (problems.Count == 0)
        {
            sb.AppendLine("- 全量读取、行筛选下推、预聚合下推、指标聚合下推与回退路径、指标分组下推、报告设计器与布局解析/导出均成功执行");
            sb.AppendLine("- 参数化指标聚合下推结果与回退路径结果一致");
            sb.AppendLine("- 表格引擎下推结果与回退路径一致；Parquet 冷抽取行数与数据行数一致，抽取复用表格返回数据");
            sb.AppendLine("- 复杂布局解析包含合计行与表尾行，合并表头/纵向合并/小计由布局引擎测试覆盖");
        }
        else
        {
            foreach (var problem in problems) sb.AppendLine("- **失败**：" + Escape(problem));
        }
        return sb.ToString();
    }

    private static string SqlTextBlock(string sql)
    {
        // Keep the markdown readable for large generated SQL while preserving the whole query in JSON.
        var normalized = Regex.Replace(sql.Trim(), @"\s+", " ");
        if (normalized.Length > 1600) normalized = normalized[..1600] + " ... (完整 SQL 见 JSON)";
        return normalized.Replace("```", "'''");
    }

    private static string Escape(string? text) => (text ?? "").Replace("|", "\\|").Replace("\n", " ");

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(Directory.GetCurrentDirectory());
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ReportStudio.slnx")) ||
                File.Exists(Path.Combine(dir.FullName, "ReportStudio.sln")))
                return dir.FullName;
            dir = dir.Parent;
        }
        return Directory.GetCurrentDirectory();
    }

    private static List<DataSourceColumn> BuildColumns() => new()
    {
        new DataSourceColumn { Name = "id", Type = "Number" },
        new DataSourceColumn { Name = "order_date", Type = "Text" },
        new DataSourceColumn { Name = "company", Type = "Text" },
        new DataSourceColumn { Name = "region", Type = "Text" },
        new DataSourceColumn { Name = "category", Type = "Text" },
        new DataSourceColumn { Name = "product", Type = "Text" },
        new DataSourceColumn { Name = "channel", Type = "Text" },
        new DataSourceColumn { Name = "status", Type = "Text" },
        new DataSourceColumn { Name = "quantity", Type = "Number" },
        new DataSourceColumn { Name = "amount", Type = "Number" },
        new DataSourceColumn { Name = "cost", Type = "Number" },
        new DataSourceColumn { Name = "note", Type = "Text" }
    };

    private static DataSourceDefinition NewSource(string id, string dbPath, List<DataSourceColumn> columns) => new()
    {
        Id = id,
        Name = id,
        Project = Project,
        Type = "sqlite",
        ConnectionString = $"Data Source={dbPath};Mode=ReadOnly;Pooling=False",
        Table = TableName,
        Columns = columns.Select(column => new DataSourceColumn { Name = column.Name, Type = column.Type }).ToList()
    };

    private static ReportTableLayout BuildLayout()
    {
        return new ReportTableLayout
        {
            Id = "layout_bench",
            Name = "Benchmark 复杂布局",
            Project = Project,
            TableId = "ds_bench_preagg",
            Columns =
            {
                new TableLayoutColumn { Id = "c1", Width = 130 },
                new TableLayoutColumn { Id = "c2", Width = 100 },
                new TableLayoutColumn { Id = "c3", Width = 120 },
                new TableLayoutColumn { Id = "c4", Width = 100 },
                new TableLayoutColumn { Id = "c5", Width = 120 }
            },
            Rows =
            {
                new TableLayoutRow
                {
                    Id = "r1", Kind = "header",
                    Cells =
                    {
                        new TableLayoutCell { Col = 0, RowSpan = 2, Text = "公司", Bold = true, Align = "center" },
                        new TableLayoutCell { Col = 1, RowSpan = 2, Text = "区域", Bold = true, Align = "center" },
                        new TableLayoutCell { Col = 2, RowSpan = 2, Text = "类别", Bold = true, Align = "center" },
                        new TableLayoutCell { Col = 3, ColSpan = 2, Text = "汇总", Bold = true, Align = "center" }
                    }
                },
                new TableLayoutRow
                {
                    Id = "r2", Kind = "header",
                    Cells =
                    {
                        new TableLayoutCell { Col = 3, Text = "数量", Bold = true, Align = "center" },
                        new TableLayoutCell { Col = 4, Text = "金额", Bold = true, Align = "center" }
                    }
                },
                new TableLayoutRow
                {
                    Id = "r3", Kind = "detail",
                    Cells =
                    {
                        new TableLayoutCell { Col = 0, Kind = "field", Field = "company", RowSpanGroup = "company" },
                        new TableLayoutCell { Col = 1, Kind = "field", Field = "region" },
                        new TableLayoutCell { Col = 2, Kind = "field", Field = "category" },
                        new TableLayoutCell { Col = 3, Kind = "field", Field = "数量", Align = "right" },
                        new TableLayoutCell { Col = 4, Kind = "field", Field = "金额", Align = "right" }
                    }
                },
                new TableLayoutRow
                {
                    Id = "r4", Kind = "subtotal", GroupBy = "company",
                    Cells =
                    {
                        new TableLayoutCell { Col = 0, Text = "小计", Bold = true },
                        new TableLayoutCell { Col = 1, Text = "" },
                        new TableLayoutCell { Col = 2, Text = "" },
                        new TableLayoutCell { Col = 3, Kind = "aggregate", Field = "数量", Agg = "sum", Align = "right" },
                        new TableLayoutCell { Col = 4, Kind = "aggregate", Field = "金额", Agg = "sum", Align = "right" }
                    }
                },
                new TableLayoutRow
                {
                    Id = "r5", Kind = "summary",
                    Cells =
                    {
                        new TableLayoutCell { Col = 0, Text = "合计", Bold = true },
                        new TableLayoutCell { Col = 1, Text = "" },
                        new TableLayoutCell { Col = 2, Text = "" },
                        new TableLayoutCell { Col = 3, Kind = "aggregate", Field = "数量", Agg = "sum", Align = "right", Bold = true },
                        new TableLayoutCell { Col = 4, Kind = "aggregate", Field = "金额", Agg = "sum", Align = "right", Bold = true }
                    }
                },
                new TableLayoutRow
                {
                    Id = "r6", Kind = "footer",
                    Cells = { new TableLayoutCell { Col = 0, ColSpan = 5, Text = "备注：合成数据，仅用于性能测试。" } }
                }
            }
        };
    }

    private static void EnsureDatabase(string path, int rows, bool rebuild)
    {
        if (!rebuild && File.Exists(path) && CountRows(path) == rows)
        {
            Console.WriteLine("复用已有数据文件（行数一致）；使用 --rebuild 可强制重建。");
            return;
        }

        if (File.Exists(path)) File.Delete(path);
        DeleteIfExists(path + "-wal");
        DeleteIfExists(path + "-shm");
        Console.WriteLine($"生成 {rows:N0} 行合成数据...");

        using var connection = new SqliteConnection($"Data Source={path};Pooling=False");
        connection.Open();
        Execute(connection, "PRAGMA journal_mode=OFF; PRAGMA synchronous=OFF; PRAGMA temp_store=MEMORY;");
        Execute(connection, $"""
            CREATE TABLE {TableName} (
                id INTEGER PRIMARY KEY,
                order_date TEXT NOT NULL,
                company TEXT NOT NULL,
                region TEXT NOT NULL,
                category TEXT NOT NULL,
                product TEXT NOT NULL,
                channel TEXT NOT NULL,
                status TEXT NOT NULL,
                quantity REAL NOT NULL,
                amount REAL NOT NULL,
                cost REAL NOT NULL,
                note TEXT
            );
            """);

        var random = new Random(20260101);
        var baseDate = new DateTime(2024, 1, 1);
        using var transaction = connection.BeginTransaction();
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = $"""
            INSERT INTO {TableName}
                (id, order_date, company, region, category, product, channel, status, quantity, amount, cost, note)
            VALUES
                ($id, $date, $company, $region, $category, $product, $channel, $status, $quantity, $amount, $cost, $note)
            """;
        var pId = insert.CreateParameter(); pId.ParameterName = "$id"; insert.Parameters.Add(pId);
        var pDate = insert.CreateParameter(); pDate.ParameterName = "$date"; insert.Parameters.Add(pDate);
        var pCompany = insert.CreateParameter(); pCompany.ParameterName = "$company"; insert.Parameters.Add(pCompany);
        var pRegion = insert.CreateParameter(); pRegion.ParameterName = "$region"; insert.Parameters.Add(pRegion);
        var pCategory = insert.CreateParameter(); pCategory.ParameterName = "$category"; insert.Parameters.Add(pCategory);
        var pProduct = insert.CreateParameter(); pProduct.ParameterName = "$product"; insert.Parameters.Add(pProduct);
        var pChannel = insert.CreateParameter(); pChannel.ParameterName = "$channel"; insert.Parameters.Add(pChannel);
        var pStatus = insert.CreateParameter(); pStatus.ParameterName = "$status"; insert.Parameters.Add(pStatus);
        var pQuantity = insert.CreateParameter(); pQuantity.ParameterName = "$quantity"; insert.Parameters.Add(pQuantity);
        var pAmount = insert.CreateParameter(); pAmount.ParameterName = "$amount"; insert.Parameters.Add(pAmount);
        var pCost = insert.CreateParameter(); pCost.ParameterName = "$cost"; insert.Parameters.Add(pCost);
        var pNote = insert.CreateParameter(); pNote.ParameterName = "$note"; insert.Parameters.Add(pNote);

        for (var i = 1; i <= rows; i++)
        {
            var company = Companies[random.Next(Companies.Length)];
            var region = Regions[random.Next(Regions.Length)];
            var category = Categories[random.Next(Categories.Length)];
            var channel = Channels[random.Next(Channels.Length)];
            var status = Statuses[random.Next(Statuses.Length)];
            var quantity = random.Next(1, 51);
            var price = 10 + random.Next(0, 500) + random.NextDouble();
            var amount = Math.Round(quantity * price, 2);
            var cost = Math.Round(amount * (0.32 + random.NextDouble() * 0.3), 2);
            pId.Value = i;
            pDate.Value = baseDate.AddDays(random.Next(0, 730)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            pCompany.Value = company;
            pRegion.Value = region;
            pCategory.Value = category;
            pProduct.Value = $"产品{random.Next(1, 81):00}";
            pChannel.Value = channel;
            pStatus.Value = status;
            pQuantity.Value = (double)quantity;
            pAmount.Value = amount;
            pCost.Value = cost;
            pNote.Value = Notes[random.Next(Notes.Length)];
            insert.ExecuteNonQuery();
            if (i % 100_000 == 0)
                Console.Write($"\r  已写入 {i:N0} / {rows:N0} 行");
        }
        transaction.Commit();
        if (rows >= 100_000) Console.WriteLine();

        Console.WriteLine("创建索引...");
        Execute(connection, $"""
            CREATE INDEX idx_bench_company_date ON {TableName}(company, order_date);
            CREATE INDEX idx_bench_region_category ON {TableName}(region, category);
            CREATE INDEX idx_bench_status ON {TableName}(status);
            ANALYZE;
            """);
        Execute(connection, "PRAGMA journal_mode=DELETE;");
        Console.WriteLine("数据生成完成。");
    }

    private static int CountRows(string path)
    {
        try
        {
            using var connection = new SqliteConnection($"Data Source={path};Mode=ReadOnly;Pooling=False");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"SELECT COUNT(*) FROM {TableName}";
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }
        catch
        {
            return -1;
        }
    }

    private static void Execute(SqliteConnection connection, string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path)) File.Delete(path);
    }
}
