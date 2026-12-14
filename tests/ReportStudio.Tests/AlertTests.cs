using ReportStudio.Alerts;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Schedules;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>Metric threshold alerts: condition matching, evaluation and the notify-on-change rule.</summary>
public class AlertTests
{
    private static AlertDefinition Alert(string metricId, string op, double threshold,
        bool notifyOnChangeOnly = true) => new()
    {
        Id = "alt_test",
        Name = "测试告警",
        Project = "测试项目",
        MetricId = metricId,
        Operator = op,
        Threshold = threshold,
        NotifyOnChangeOnly = notifyOnChangeOnly,
        UpdatedAt = new DateTime(2026, 12, 1, 0, 0, 0)
    };

    private static (XlsxService Xlsx, MetricEngine Metrics) Services(TestEnv env)
    {
        var xlsx = new XlsxService(env.Files, env.Store);
        return (xlsx, new MetricEngine(env.Store, xlsx));
    }

    // ---------------------------------------------------------------- condition

    [Theory]
    [InlineData(">", 10, 10, false)]
    [InlineData(">", 11, 10, true)]
    [InlineData(">=", 10, 10, true)]
    [InlineData("<", 9, 10, true)]
    [InlineData("<=", 10, 10, true)]
    [InlineData("=", 10, 10, true)]
    [InlineData("=", 11, 10, false)]
    [InlineData("!=", 11, 10, true)]
    [InlineData("!=", 10, 10, false)]
    public void Operators_match_the_expected_side(string op, double value, double threshold, bool expected)
    {
        Assert.Equal(expected, AlertEvaluator.Matches(value, op, threshold));
    }

    [Fact]
    public void An_unknown_operator_falls_back_to_greater_than()
    {
        Assert.Equal(">", AlertEvaluator.NormalizeOperator("~"));
        Assert.True(AlertEvaluator.Matches(11, "~", 10));
    }

    // ---------------------------------------------------------------- evaluation

    [Fact]
    public void A_crossed_threshold_is_reported_as_firing()
    {
        using var env = new TestEnv();
        var (xlsx, metrics) = Services(env);

        var outcome = AlertEvaluator.Evaluate(Alert("m_count", ">", 2), env.Store, xlsx, metrics, DateTime.Now);

        Assert.True(outcome.Firing);
        Assert.Equal(3d, outcome.Value);
        Assert.Equal("记录数", outcome.MetricName);
        Assert.Contains("当前值 3", outcome.Message);
        Assert.Contains("条件 > 2 成立", outcome.Message);
    }

    [Fact]
    public void An_uncrossed_threshold_is_ok()
    {
        using var env = new TestEnv();
        var (xlsx, metrics) = Services(env);

        var outcome = AlertEvaluator.Evaluate(Alert("m_count", ">", 99), env.Store, xlsx, metrics, DateTime.Now);

        Assert.False(outcome.Firing);
        Assert.Equal(3d, outcome.Value);
        Assert.Contains("未触发", outcome.Message);
    }

    [Fact]
    public void A_series_metric_is_rejected_with_a_clear_message()
    {
        using var env = new TestEnv();
        var (xlsx, metrics) = Services(env);

        var outcome = AlertEvaluator.Evaluate(Alert("m_by_cat", ">", 0), env.Store, xlsx, metrics, DateTime.Now);

        Assert.Null(outcome.Value);
        Assert.Contains("序列度量", outcome.Message);
    }

    [Fact]
    public void A_missing_metric_reports_the_problem()
    {
        using var env = new TestEnv();
        var (xlsx, metrics) = Services(env);

        var outcome = AlertEvaluator.Evaluate(Alert("m_nope", ">", 0), env.Store, xlsx, metrics, DateTime.Now);

        Assert.Null(outcome.Value);
        Assert.Contains("度量值不存在", outcome.Message);
    }

    [Fact]
    public void The_period_mode_becomes_a_period_parameter()
    {
        var alert = Alert("m_count", ">", 0);
        alert.PeriodMode = "previous-week";

        var parameters = AlertEvaluator.Parameters(alert, new DateTime(2026, 12, 2, 9, 0, 0));

        Assert.Equal("2026-W48", parameters["period"]);
    }

    // ---------------------------------------------------------------- notification policy

    [Fact]
    public void Notify_on_change_fires_only_when_the_state_flips()
    {
        var alert = Alert("m_count", ">", 2);
        var firing = new AlertOutcome(true, 3, "记录数", "");
        var ok = new AlertOutcome(false, 3, "记录数", "");

        Assert.True(AlertEvaluator.ShouldNotify(alert, firing, null));       // ok → firing
        Assert.False(AlertEvaluator.ShouldNotify(alert, firing, "firing"));  // still firing
        Assert.True(AlertEvaluator.ShouldNotify(alert, ok, "firing"));       // firing → recovered
        Assert.False(AlertEvaluator.ShouldNotify(alert, ok, "ok"));          // still ok
    }

    [Fact]
    public void Notify_every_run_repeats_while_firing()
    {
        var alert = Alert("m_count", ">", 2, notifyOnChangeOnly: false);
        var firing = new AlertOutcome(true, 3, "记录数", "");

        Assert.True(AlertEvaluator.ShouldNotify(alert, firing, "firing"));
    }

    [Fact]
    public void The_subject_says_whether_it_is_an_alert_or_a_recovery()
    {
        var alert = Alert("m_count", ">", 2);

        Assert.StartsWith("【告警】", AlertEvaluator.Subject(alert, new AlertOutcome(true, 3, "记录数", "")));
        Assert.StartsWith("【恢复】", AlertEvaluator.Subject(alert, new AlertOutcome(false, 1, "记录数", "")));
    }

    // ---------------------------------------------------------------- comparison

    private static ReportStudio.Tenancy.SnapshotStore Snapshots(TestEnv env) =>
        new(env.Paths.DataDir);

    private static void SaveSnapshot(TestEnv env, string periodKey, DateTime start, DateTime end,
        string metricId, double value)
    {
        Snapshots(env).Save(new ReportStudio.Tenancy.ReportSnapshot
        {
            Id = "snap_" + Guid.NewGuid().ToString("N")[..8],
            TemplateId = "tpl_any",
            TemplateName = "任意模板",
            Period = new ReportStudio.Tenancy.PeriodInfo
            {
                Key = periodKey, Start = start, End = end, Granularity = "week"
            },
            Metrics = new Dictionary<string, ReportStudio.Tenancy.SnapshotMetric>(StringComparer.OrdinalIgnoreCase)
            {
                [metricId] = new() { Name = "记录数", Value = value, Display = value.ToString("0") }
            }
        });
    }

    [Fact]
    public void The_message_compares_with_the_previous_snapshot()
    {
        using var env = new TestEnv();
        var (xlsx, metrics) = Services(env);

        // The alert reports the previous week (2026-W48); the snapshot before it is 2026-W47.
        SaveSnapshot(env, "2026-W47", new DateTime(2026, 11, 16), new DateTime(2026, 11, 22), "m_count", 2);

        var alert = Alert("m_count", ">", 2);
        alert.PeriodMode = "previous-week";
        alert.CompareMode = "prev";

        var outcome = AlertEvaluator.Evaluate(alert, env.Store, xlsx, metrics,
            new DateTime(2026, 12, 2, 9, 0, 0), Snapshots(env));

        Assert.Contains("较上期 +50.0%（2）", outcome.Message);
    }

    [Fact]
    public void Without_a_snapshot_the_message_says_so()
    {
        using var env = new TestEnv();
        var (xlsx, metrics) = Services(env);

        var alert = Alert("m_count", ">", 2);
        alert.PeriodMode = "previous-week";
        alert.CompareMode = "prev";

        var outcome = AlertEvaluator.Evaluate(alert, env.Store, xlsx, metrics,
            new DateTime(2026, 12, 2, 9, 0, 0), Snapshots(env));

        Assert.Contains("较上期无数据", outcome.Message);
    }

    [Fact]
    public void Without_a_period_the_comparison_is_skipped_with_a_note()
    {
        using var env = new TestEnv();
        var (xlsx, metrics) = Services(env);

        var alert = Alert("m_count", ">", 2);
        alert.CompareMode = "prev";

        var outcome = AlertEvaluator.Evaluate(alert, env.Store, xlsx, metrics, DateTime.Now, Snapshots(env));

        Assert.Contains("未设置报告期", outcome.Message);
    }

    [Fact]
    public void No_comparison_configured_keeps_the_plain_message()
    {
        using var env = new TestEnv();
        var (xlsx, metrics) = Services(env);

        var outcome = AlertEvaluator.Evaluate(Alert("m_count", ">", 2), env.Store, xlsx, metrics, DateTime.Now);

        Assert.DoesNotContain("较", outcome.Message);
        Assert.EndsWith("成立。", outcome.Message);
    }

    [Fact]
    public void Year_over_year_reads_the_last_year_snapshot()
    {
        using var env = new TestEnv();
        var (xlsx, metrics) = Services(env);

        // Same week one year earlier.
        SaveSnapshot(env, "2025-W49", new DateTime(2025, 12, 1), new DateTime(2025, 12, 7), "m_count", 1);

        var alert = Alert("m_count", ">", 2);
        alert.PeriodMode = "current-week";
        alert.CompareMode = "yoy";

        var outcome = AlertEvaluator.Evaluate(alert, env.Store, xlsx, metrics,
            new DateTime(2026, 12, 2, 9, 0, 0), Snapshots(env));

        Assert.Contains("较去年同期 +200.0%（1）", outcome.Message);
    }

    // ---------------------------------------------------------------- storage

    [Fact]
    public void Alerts_are_saved_deleted_and_counted_per_project()
    {
        using var env = new TestEnv();
        var alert = Alert("m_count", ">", 2);
        env.Store.Save(alert);

        var project = env.Store.ProjectSummaries().Single(item => item.Id == "测试项目");
        Assert.Equal(1, project.Alerts);

        var folder = env.Store.Folders().Single(item =>
            item.Kind == "alert" && item.Project == "测试项目" && item.Name == "");
        Assert.Equal(1, folder.Count);

        Assert.True(env.Store.DeleteAlert(alert.Id));
        Assert.Empty(env.Store.Alerts);
    }

    [Fact]
    public void A_restart_keeps_the_alert_state()
    {
        using var env = new TestEnv();
        var alert = Alert("m_count", ">", 2);
        alert.LastStatus = "firing";
        alert.LastValue = 3;
        env.Store.Save(alert);

        var reopened = new ReportStudio.Storage.ReportStore(env.Paths);
        var restored = Assert.Single(reopened.Alerts);
        Assert.Equal("firing", restored.LastStatus);
        Assert.Equal(3d, restored.LastValue);
    }

    [Fact]
    public void Alerts_are_scheduled_like_reports()
    {
        var alert = Alert("m_count", ">", 2);
        alert.Frequency = "daily";
        alert.Time = "08:30";
        alert.LastRunAt = new DateTime(2026, 12, 1, 8, 30, 0);

        Assert.False(ScheduleClock.IsDue(ScheduleClock.ScheduleTiming.From(alert), true,
            alert.LastRunAt, alert.UpdatedAt, new DateTime(2026, 12, 2, 8, 0, 0)));
        Assert.True(ScheduleClock.IsDue(ScheduleClock.ScheduleTiming.From(alert), true,
            alert.LastRunAt, alert.UpdatedAt, new DateTime(2026, 12, 2, 8, 31, 0)));
    }
}
