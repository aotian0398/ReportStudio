using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Security;
using ReportStudio.Storage;
using ReportStudio.Tenancy;
using Xunit;

namespace ReportStudio.Tests;

public class MetricSnapshotTests
{
    private static (MetricSnapshotStore Snapshots, MetricSnapshotService Service, MetricEngine Metrics) Create(TestEnv env,
        string? role = null)
    {
        var security = new RowSecurityContext { Role = role };
        var xlsx = new XlsxService(env.Files, env.Store, security);
        var metrics = new MetricEngine(env.Store, xlsx);
        var snapshots = new MetricSnapshotStore(Path.Combine(env.Root, "metric-snapshots"));
        return (snapshots, new MetricSnapshotService(env.Store, metrics, snapshots), metrics);
    }

    private static MetricSnapshot Snapshot(string id, DateTime asOf, double? value, string? project = "默认项目",
        string? name = null, string? role = null)
    {
        var snapshot = new MetricSnapshot
        {
            Id = id,
            Project = project ?? "默认项目",
            Name = name ?? asOf.ToString("yyyy-MM-dd"),
            AsOf = asOf,
            CreatedAt = asOf.AddHours(9),
            RowSecurityRole = role
        };
        if (value is not null)
        {
            snapshot.Metrics["m_count"] = new MetricSnapshotValue
            {
                MetricId = "m_count",
                Name = "记录数",
                Value = value.Value,
                Display = value.Value.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture)
            };
        }
        return snapshot;
    }

    // ------------------------------------------------------------ capture

    [Fact]
    public void Capture_saves_all_project_metrics_including_series_and_partial_failures()
    {
        using var env = new TestEnv();
        var (snapshots, service, _) = Create(env);
        var now = new DateTime(2026, 2, 2, 9, 30, 0);

        var snapshot = service.Capture(new MetricSnapshotCaptureRequest
        {
            Project = "默认项目",
            AsOf = new DateTime(2026, 1, 31),
            Name = "  1 月快照  ",
            Note = "  月结  ",
            Now = now
        });

        Assert.Equal("默认项目", snapshot.Project);
        Assert.Equal("1 月快照", snapshot.Name);
        Assert.Equal("月结", snapshot.Note);
        Assert.Equal(new DateTime(2026, 1, 31), snapshot.AsOf);
        Assert.Equal(now, snapshot.CreatedAt);
        Assert.Equal("manual", snapshot.Source);

        var expected = env.Store.Metrics.Count(metric => metric.Project == "默认项目");
        Assert.Equal(expected, snapshot.Metrics.Count);
        Assert.Equal(3d, Convert.ToDouble(snapshot.Metrics["m_count"].Value));
        Assert.Equal("3", snapshot.Metrics["m_count"].Display);
        Assert.Equal("记录数", snapshot.Metrics["m_count"].Name);

        var series = snapshot.Metrics["m_by_cat"];
        Assert.True(series.IsSeries);
        Assert.NotNull(series.Series);
        Assert.Equal(new[] { "甲", "乙" }.OrderBy(item => item), series.Series!.Categories.OrderBy(item => item));
        Assert.False(string.IsNullOrWhiteSpace(snapshot.Metrics["m_first"].Display)); // text metric stays readable
        // The two cyclic metrics fail to evaluate; they are recorded with an error, never as zero.
        Assert.False(string.IsNullOrWhiteSpace(snapshot.Metrics["m_cycle_a"].Error));
        Assert.Null(snapshot.Metrics["m_cycle_a"].Value);

        var loaded = snapshots.Get(snapshot.Id);
        Assert.NotNull(loaded);
        Assert.Equal(3d, loaded!.Metrics["m_count"].Value);
        Assert.NotNull(loaded.Metrics["m_by_cat"].Series);
        // Effective project parameters (defaults included) are stored for comparability.
        Assert.NotNull(loaded.Params);
        Assert.Single(snapshots.List("默认项目"));
        Assert.Equal("1 月快照", snapshots.List("默认项目")[0].Name);
    }

    [Fact]
    public void Capture_accepts_an_explicit_metric_subset_and_rejects_foreign_metrics()
    {
        using var env = new TestEnv();
        var (snapshots, service, _) = Create(env);
        env.Store.Save(new MetricDefinition
        {
            Id = "m_other", Name = "别的项目的度量", Project = "别的项目", SourceId = TestEnv.SourceId, Agg = "count"
        });

        var snapshot = service.Capture(new MetricSnapshotCaptureRequest
        {
            Project = "默认项目",
            AsOf = new DateTime(2026, 1, 31),
            MetricIds = new List<string> { "m_count", "数量合计", "m_count" }
        });

        Assert.Equal(2, snapshot.Metrics.Count);
        Assert.True(snapshot.Metrics.ContainsKey("m_count"));
        Assert.True(snapshot.Metrics.ContainsKey("m_qty"));
        Assert.Equal("2026-01-31 指标快照", snapshot.Name);

        var foreign = Assert.Throws<InvalidOperationException>(() => service.Capture(new MetricSnapshotCaptureRequest
        {
            Project = "默认项目",
            MetricIds = new List<string> { "m_other" }
        }));
        Assert.Contains("不属于当前项目", foreign.Message);

        var missing = Assert.Throws<InvalidOperationException>(() => service.Capture(new MetricSnapshotCaptureRequest
        {
            Project = "默认项目",
            MetricIds = new List<string> { "m_nope" }
        }));
        Assert.Contains("度量值不存在", missing.Message);
        Assert.Single(snapshots.List());
    }

    [Fact]
    public void Capture_resolves_parameters_at_capture_time_and_records_them()
    {
        using var env = new TestEnv();
        env.Store.Save(new ParameterDefinition
        {
            Id = "p_qty", Name = "qty", Project = "默认项目", Type = "number", DefaultValue = "2"
        });
        var (snapshots, service, _) = Create(env);

        var snapshot = service.Capture(new MetricSnapshotCaptureRequest
        {
            Project = "默认项目",
            MetricIds = new List<string> { "m_qty_gte" },
            Parameters = new Dictionary<string, string> { ["qty"] = "1" },
            Now = new DateTime(2026, 1, 31, 8, 0, 0)
        });

        Assert.Equal("1", snapshot.Params["qty"]);
        Assert.Equal(3d, Convert.ToDouble(snapshot.Metrics["m_qty_gte"].Value));
        Assert.Equal("1", snapshots.Get(snapshot.Id)!.Params["qty"]);
    }

    // ------------------------------------------------------------ store

    [Fact]
    public void Store_round_trips_typed_values_and_filters_by_project_metric_and_date()
    {
        using var env = new TestEnv();
        var store = new MetricSnapshotStore(Path.Combine(env.Root, "metric-snapshots"));
        var january = Snapshot("ms_jan", new DateTime(2026, 1, 31), 10d);
        january.Metrics["m_by_cat"] = new MetricSnapshotValue
        {
            MetricId = "m_by_cat", Name = "按类别计数", IsSeries = true,
            Series = new MetricSeries { Categories = { "甲", "乙" }, Values = { 2, 1 } }
        };
        var february = Snapshot("ms_feb", new DateTime(2026, 2, 28), 12d);
        var other = Snapshot("ms_other", new DateTime(2026, 1, 31), 99d, project: "别的项目");
        store.Save(january);
        store.Save(february);
        store.Save(other);

        var loaded = store.Get("ms_jan");
        Assert.NotNull(loaded);
        Assert.Equal(10d, loaded!.Metrics["m_count"].Value);
        Assert.IsType<double>(loaded.Metrics["m_count"].Value);
        Assert.Equal(new[] { 2d, 1d }, loaded.Metrics["m_by_cat"].Series!.Values);

        Assert.Equal(2, store.List("默认项目").Count);
        Assert.Single(store.List(metricId: "m_count", project: "默认项目", from: new DateTime(2026, 2, 1)));
        Assert.Equal("ms_feb", store.List(metricId: "m_count", from: new DateTime(2026, 2, 1)).Single().Id);
        Assert.Equal("ms_jan", store.List(metricId: "m_by_cat").Single().Id);
        Assert.Single(store.List("默认项目", to: new DateTime(2026, 1, 31)));
        Assert.Equal(new[] { "ms_feb", "ms_jan" }, store.List("默认项目").Select(entry => entry.Id));

        Assert.True(store.Delete("ms_feb"));
        Assert.Null(store.Get("ms_feb"));
        Assert.False(store.Delete("ms_feb"));
        Assert.Single(store.List("默认项目"));
    }

    // ------------------------------------------------------------ history

    [Fact]
    public void History_computes_deltas_extrema_runs_and_linear_trend()
    {
        var snapshots = new List<MetricSnapshot>
        {
            Snapshot("s1", new DateTime(2026, 1, 31), 100d),
            Snapshot("s2", new DateTime(2026, 2, 28), 120d),
            Snapshot("s3", new DateTime(2026, 3, 31), 90d),
            Snapshot("s4", new DateTime(2026, 4, 30), 150d),
            // A snapshot that did not capture this metric is counted as missing, not as zero.
            new() { Id = "s5", Project = "默认项目", Name = "五月", AsOf = new DateTime(2026, 5, 31), CreatedAt = new DateTime(2026, 5, 31, 9, 0, 0) }
        };

        var history = MetricHistoryBuilder.Build(snapshots, "m_count");

        Assert.Equal("记录数", history.MetricName);
        Assert.Equal(5, history.Quality.SnapshotCount);
        Assert.Equal(4, history.Quality.PresentCount);
        Assert.Equal(1, history.Quality.MissingCount);
        Assert.Equal(4, history.Points.Count);
        Assert.Equal(20d, history.Points[1].Delta);
        Assert.Equal(20d, history.Points[1].DeltaPct);
        Assert.Equal(-30d, history.Points[2].Delta);
        Assert.Null(history.Points.First().Delta);

        var summary = history.Summary;
        Assert.Equal(4, summary.ValidPoints);
        Assert.Equal(100d, summary.FirstValue);
        Assert.Equal(150d, summary.LastValue);
        Assert.Equal(50d, summary.Delta);
        Assert.Equal(50d, summary.DeltaPct);
        Assert.Equal(90d, summary.MinValue);
        Assert.Equal("2026-03-31", summary.MinSnapshotName);
        Assert.Equal(150d, summary.MaxValue);
        Assert.Equal(115d, summary.Average);
        Assert.Equal(2, summary.UpCount);
        Assert.Equal(1, summary.DownCount);
        Assert.Equal(0, summary.FlatCount);
        Assert.Equal(1, summary.LongestUp);
        Assert.Equal(1, summary.LongestDown);
        Assert.Equal(60d, summary.MaxRise!.Delta);
        Assert.Equal("s3", summary.MaxRise.FromSnapshotId);
        Assert.Equal("s4", summary.MaxRise.ToSnapshotId);
        Assert.Equal(-30d, summary.MaxDrop!.Delta);
        Assert.Equal("s2", summary.MaxDrop.FromSnapshotId);
        Assert.NotNull(summary.SlopePer30Days);
        Assert.True(summary.SlopePer30Days > 0);
        Assert.Equal("up", summary.TrendDirection);
        Assert.InRange(summary.R2!.Value, 0, 1);
        Assert.Contains(history.Quality.Warnings, warning => warning.Contains("未捕获"));
    }

    [Fact]
    public void History_flags_too_few_points_and_excludes_errors_from_statistics()
    {
        var snapshots = new List<MetricSnapshot>
        {
            Snapshot("s1", new DateTime(2026, 1, 31), 10d),
            Snapshot("s2", new DateTime(2026, 2, 28), 14d)
        };
        snapshots.Add(new MetricSnapshot
        {
            Id = "s3", Project = "默认项目", Name = "三月", AsOf = new DateTime(2026, 3, 31), CreatedAt = new DateTime(2026, 3, 31, 9, 0, 0),
            Metrics = { ["m_count"] = new MetricSnapshotValue { MetricId = "m_count", Name = "记录数", Error = "列不存在" } }
        });

        var history = MetricHistoryBuilder.Build(snapshots, "m_count");

        Assert.Equal(2, history.Summary.ValidPoints);
        Assert.Equal(1, history.Quality.ErrorCount);
        Assert.Null(history.Summary.SlopePer30Days);
        Assert.Null(history.Summary.R2);
        Assert.Equal("insufficient", history.Summary.TrendDirection);
        Assert.Equal(3, history.Points.Count); // the failed capture is shown with its error
        Assert.Equal("列不存在", history.Points[^1].Error);
        Assert.Null(history.Points[^1].Numeric);
        Assert.Contains(history.Quality.Warnings, warning => warning.Contains("计算失败"));
        Assert.Contains(history.Quality.Warnings, warning => warning.Contains("少于 3"));
    }

    [Fact]
    public void History_marks_parameter_changes_duplicate_dates_and_text_metrics()
    {
        var january = Snapshot("s1", new DateTime(2026, 1, 31), 10d);
        january.Params["region"] = "华东";
        var februaryA = Snapshot("s2a", new DateTime(2026, 2, 28), 11d);
        februaryA.Params["region"] = "华南";
        var februaryB = Snapshot("s2b", new DateTime(2026, 2, 28), 12d, name: "二月补录");
        februaryB.Params["region"] = "华南";

        var history = MetricHistoryBuilder.Build(new[] { january, februaryA, februaryB }, "m_count");

        Assert.True(history.Quality.ParamChanged);
        var variation = history.Quality.ParamVariations.Single();
        Assert.Equal("region", variation.Name);
        Assert.Equal(new[] { "华东", "华南" }, variation.Values.ToArray());
        Assert.Equal(new[] { "2026-02-28" }, history.Quality.DuplicateDates.ToArray());
        Assert.Contains(history.Quality.Warnings, warning => warning.Contains("参数值不一致"));
        Assert.Contains(history.Quality.Warnings, warning => warning.Contains("同一业务日期"));
        // Both same-day captures are kept; the summary keeps both as real points.
        Assert.Equal(3, history.Summary.ValidPoints);

        var textSnapshot = Snapshot("s3", new DateTime(2026, 3, 31), null, name: "文本");
        textSnapshot.Metrics["m_count"] = new MetricSnapshotValue
        {
            MetricId = "m_count", Name = "记录数", Value = "正常", Display = "正常"
        };
        var textHistory = MetricHistoryBuilder.Build(new[] { textSnapshot }, "m_count");
        Assert.Equal(0, textHistory.Summary.ValidPoints);
        Assert.Contains(textHistory.Quality.Warnings, warning => warning.Contains("不是数值型"));
    }

    [Fact]
    public void History_for_series_metrics_tracks_each_category_and_category_changes()
    {
        var january = new MetricSnapshot
        {
            Id = "s1", Project = "默认项目", Name = "1 月", AsOf = new DateTime(2026, 1, 31), CreatedAt = new DateTime(2026, 1, 31, 9, 0, 0),
            Metrics =
            {
                ["m_by_cat"] = new MetricSnapshotValue
                {
                    MetricId = "m_by_cat", Name = "按类别计数", IsSeries = true,
                    Series = new MetricSeries { Categories = { "甲", "乙" }, Values = { 1, 2 } }
                }
            }
        };
        var february = new MetricSnapshot
        {
            Id = "s2", Project = "默认项目", Name = "2 月", AsOf = new DateTime(2026, 2, 28), CreatedAt = new DateTime(2026, 2, 28, 9, 0, 0),
            Metrics =
            {
                ["m_by_cat"] = new MetricSnapshotValue
                {
                    MetricId = "m_by_cat", Name = "按类别计数", IsSeries = true,
                    Series = new MetricSeries { Categories = { "甲", "丙" }, Values = { 3, 5 } }
                }
            }
        };

        var history = MetricHistoryBuilder.Build(new[] { january, february }, "m_by_cat");

        Assert.True(history.IsSeries);
        Assert.Equal(0, history.Summary.ValidPoints); // no bogus scalar sum
        Assert.Equal(new[] { "甲", "乙", "丙" }, history.Series.Select(item => item.Category).ToArray());
        var jia = history.Series.Single(item => item.Category == "甲");
        Assert.Equal(1d, jia.FirstValue);
        Assert.Equal(3d, jia.LastValue);
        Assert.Equal(2d, jia.Delta);
        Assert.Equal(200d, jia.DeltaPct);
        Assert.Equal(2, jia.PointCount);
        var yi = history.Series.Single(item => item.Category == "乙");
        Assert.Equal(1, yi.PointCount);
        Assert.Equal(0d, yi.Delta);
        Assert.Equal(1, yi.MissingCount);
        Assert.Contains(history.Quality.CategoryChanges, change => change.Contains("新增类别「丙」"));
        Assert.Contains(history.Quality.CategoryChanges, change => change.Contains("类别「乙」消失"));
    }

    // ------------------------------------------------------------ schedule runner

    [Fact]
    public void Schedule_runner_captures_all_metrics_or_the_selected_subset_and_updates_status()
    {
        using var env = new TestEnv();
        var (snapshots, service, _) = Create(env);
        var now = new DateTime(2026, 3, 1, 8, 30, 0);
        var all = new MetricSnapshotSchedule
        {
            Id = "mss_all", Name = "每日快照", Project = "默认项目", Enabled = true
        };

        var first = MetricSnapshotScheduleRunner.Run(all, service, now);

        Assert.Equal("schedule", first.Source);
        Assert.Equal("mss_all", first.ScheduleId);
        Assert.Equal("每日快照", first.ScheduleName);
        Assert.StartsWith("每日快照 · 2026-03-01", first.Name);
        Assert.Equal(now.Date, first.AsOf);
        Assert.Equal(env.Store.Metrics.Count(metric => metric.Project == "默认项目"), first.Metrics.Count);
        Assert.Equal("ok", all.LastStatus);
        Assert.Equal(now, all.LastRunAt);
        Assert.Equal(first.Id, all.LastSnapshotId);

        var subset = new MetricSnapshotSchedule
        {
            Id = "mss_subset", Name = "核心指标", Project = "默认项目", MetricIds = new List<string> { "m_count" }
        };
        var second = MetricSnapshotScheduleRunner.Run(subset, service, now.AddDays(1));
        Assert.Single(second.Metrics);
        Assert.True(second.Metrics.ContainsKey("m_count"));
        Assert.Equal(2, snapshots.List("默认项目").Count);
    }

    [Fact]
    public void Schedule_runner_marks_all_failed_captures_as_failed_but_keeps_the_record()
    {
        using var env = new TestEnv();
        var (snapshots, service, _) = Create(env);
        env.Store.Save(new MetricDefinition
        {
            Id = "m_broken", Name = "坏度量", Project = "默认项目", Sql = "select * from missing_table", SourceIds = { TestEnv.SourceId }
        });
        var schedule = new MetricSnapshotSchedule
        {
            Id = "mss_bad", Name = "坏快照", Project = "默认项目", MetricIds = new List<string> { "m_broken" }
        };

        var snapshot = MetricSnapshotScheduleRunner.Run(schedule, service, new DateTime(2026, 3, 1, 8, 30, 0));

        Assert.Single(snapshot.Metrics);
        Assert.False(string.IsNullOrWhiteSpace(snapshot.Metrics["m_broken"].Error));
        Assert.Equal("failed", schedule.LastStatus);
        Assert.Equal(snapshot.Id, schedule.LastSnapshotId);
        Assert.Single(snapshots.List("默认项目"));
    }
}
