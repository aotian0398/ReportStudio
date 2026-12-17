using System.Globalization;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Rendering;
using ReportStudio.Schedules;
using ReportStudio.Security;
using ReportStudio.Storage;
using ReportStudio.Tenancy;

namespace ReportStudio.Alerts;

/// <summary>Result of one alert evaluation: the metric value and whether the threshold was crossed.</summary>
public sealed record AlertOutcome(bool Firing, double? Value, string MetricName, string Message)
{
    public static AlertOutcome Failed(string message) => new(false, null, "", message);
}

/// <summary>
/// Evaluates a metric alert: read the metric, compare it with the threshold and build the message
/// used by the notifier. Kept free of HTTP / mail so it can be unit-tested and reused by the worker.
/// </summary>
public static class AlertEvaluator
{
    public static readonly string[] Operators = { ">", ">=", "<", "<=", "=", "!=" };

    public static string NormalizeOperator(string? op)
    {
        var text = (op ?? "").Trim();
        return Operators.Contains(text) ? text : ">";
    }

    public static bool Matches(double value, string? op, double threshold) =>
        NormalizeOperator(op) switch
        {
            ">" => value > threshold,
            ">=" => value >= threshold,
            "<" => value < threshold,
            "<=" => value <= threshold,
            "=" => Math.Abs(value - threshold) < 1e-9,
            _ => Math.Abs(value - threshold) >= 1e-9
        };

    public static string FormatValue(double value) =>
        value.ToString(Math.Abs(value - Math.Round(value)) < 1e-9 ? "0" : "0.###",
            CultureInfo.InvariantCulture);

    /// <summary>Parameters for the evaluation: the alert's own values plus the resolved period.</summary>
    public static Dictionary<string, string> Parameters(AlertDefinition alert, DateTime now)
    {
        var parameters = new Dictionary<string, string>(alert.Params, StringComparer.OrdinalIgnoreCase);
        if (ScheduleClock.PeriodKey(alert.PeriodMode, now) is { } period) parameters["period"] = period;
        return parameters;
    }

    public static AlertOutcome Evaluate(AlertDefinition alert, ReportStore store, XlsxService xlsx,
        MetricEngine metrics, DateTime now, SnapshotStore? snapshots = null)
    {
        var metric = store.Metrics.FirstOrDefault(item =>
            string.Equals(item.Id, alert.MetricId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Name, alert.MetricId, StringComparison.OrdinalIgnoreCase));
        if (metric is null) return AlertOutcome.Failed($"度量值不存在：{alert.MetricId}");

        try
        {
            using var db = new DuckDbSession();
            var result = metrics.Evaluate(metric.Id, db, Parameters(alert, now));
            if (result.IsSeries) return AlertOutcome.Failed($"度量值「{metric.Name}」是序列度量，告警只能监控标量指标。");

            var value = result.Value is { } raw ? Convert.ToDouble(raw, CultureInfo.InvariantCulture) : (double?)null;
            if (value is null) return AlertOutcome.Failed($"度量值「{metric.Name}」没有算出数值。");

            var op = NormalizeOperator(alert.Operator);
            var firing = Matches(value.Value, op, alert.Threshold);
            var threshold = FormatValue(alert.Threshold);
            var message = (firing
                    ? $"指标「{metric.Name}」当前值 {FormatValue(value.Value)}，条件 {op} {threshold} 成立"
                    : $"指标「{metric.Name}」当前值 {FormatValue(value.Value)}，条件 {op} {threshold} 未触发")
                + Compare(alert, metric.Id, value.Value, now, snapshots) + "。";

            return new AlertOutcome(firing, value, metric.Name, message);
        }
        catch (Exception ex)
        {
            return AlertOutcome.Failed($"度量值「{metric.Name}」计算失败：{ex.Message}");
        }
    }

    /// <summary>
    /// Whether this run should send a notification. In "notify on change" mode a firing alert is
    /// announced once, and a recovery is announced when the previous run was firing.
    /// </summary>
    public static bool ShouldNotify(AlertDefinition alert, AlertOutcome outcome, string? previousStatus)
    {
        if (!outcome.Firing && !string.Equals(previousStatus, "firing", StringComparison.OrdinalIgnoreCase))
            return false;
        if (!alert.NotifyOnChangeOnly) return true;
        return outcome.Firing
            ? !string.Equals(previousStatus, "firing", StringComparison.OrdinalIgnoreCase)
            : string.Equals(previousStatus, "firing", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Appends the previous / last-year value taken from the render snapshots (the same history the
    /// Word report uses). Returns "" when no comparison is configured, and a short note when the
    /// period is unknown or the snapshot has no value for this metric.
    /// </summary>
    private static string Compare(AlertDefinition alert, string metricId, double value, DateTime now,
        SnapshotStore? snapshots)
    {
        var mode = (alert.CompareMode ?? "none").Trim().ToLowerInvariant();
        if (mode is not ("prev" or "yoy")) return "";
        if (snapshots is null) return "";

        var parameters = Parameters(alert, now);
        if (!parameters.TryGetValue("period", out var periodKey) || string.IsNullOrWhiteSpace(periodKey))
            return "，未设置报告期，无法对比";

        var label = mode == "prev" ? "较上期" : "较去年同期";
        var period = PeriodParser.Parse(periodKey);
        var entries = snapshots.List()
            .Where(entry => RowSecurity.CanSeeScope(alert.RowSecurityRole, entry.RowSecurityRole))
            .ToList();
        var candidate = mode == "prev"
            ? SnapshotResolver.FindPrevious(entries, period)
            : SnapshotResolver.FindLastYear(entries, period);
        if (candidate is null) return $"，{label}无数据";

        var snapshot = snapshots.Get(candidate.Id);
        if (snapshot is null || !snapshot.Metrics.TryGetValue(metricId, out var stored))
            return $"，{label}无数据";

        if (ColorSpec.ToNumber(stored.Value) is not { } previous) return $"，{label}无数据";

        if (Math.Abs(previous) < 1e-12) return $"，{label} {FormatValue(0)}";

        var change = (value - previous) / Math.Abs(previous) * 100;
        var sign = change > 0 ? "+" : "";
        return $"，{label} {sign}{change.ToString("0.0", CultureInfo.InvariantCulture)}%（{FormatValue(previous)}）";
    }

    public static string Subject(AlertDefinition alert, AlertOutcome outcome) =>
        $"{(outcome.Firing ? "【告警】" : "【恢复】")}{alert.Name}";
}
