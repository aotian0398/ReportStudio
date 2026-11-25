using ReportStudio.Storage.Persistence;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>Queue alert thresholds: what raises a warning, what stays quiet, what disables a rule.</summary>
public sealed class QueueAlertRuleTests
{
    private static readonly DateTime Now = DateTime.Now;

    [Fact]
    public void EmptyQueueDoesNotAlert()
    {
        var depth = new JobQueueDepth(0, 0, null);

        Assert.Null(QueueAlertRules.Evaluate(depth, queuedThreshold: 20, oldestSecondsThreshold: 600));
    }

    [Fact]
    public void QueueAtThresholdAlerts()
    {
        var depth = new JobQueueDepth(20, 1, Now);

        var message = QueueAlertRules.Evaluate(depth, queuedThreshold: 20, oldestSecondsThreshold: 600);

        Assert.NotNull(message);
        Assert.Contains("20 个任务在排队", message);
    }

    [Fact]
    public void WaitingTooLongAlertsEvenWhenTheCountIsLow()
    {
        var depth = new JobQueueDepth(2, 1, DateTime.Now.AddMinutes(-30));

        var message = QueueAlertRules.Evaluate(depth, queuedThreshold: 20, oldestSecondsThreshold: 600);

        Assert.NotNull(message);
        Assert.Contains("已等待", message);
    }

    [Fact]
    public void OldestWaitingIsNotReportedWhenNothingIsQueued()
    {
        // A stale OldestQueuedAt with an empty queue must not alert.
        var depth = new JobQueueDepth(0, 0, null);

        Assert.Null(QueueAlertRules.Evaluate(depth, queuedThreshold: 20, oldestSecondsThreshold: 1));
    }

    [Fact]
    public void ZeroThresholdsDisableTheRules()
    {
        var depth = new JobQueueDepth(1_000, 5, DateTime.Now.AddHours(-5));

        Assert.Null(QueueAlertRules.Evaluate(depth, queuedThreshold: 0, oldestSecondsThreshold: 0));
    }

    [Fact]
    public void QueueThresholdWinsOverTheAgeMessage()
    {
        var depth = new JobQueueDepth(50, 2, DateTime.Now.AddHours(-2));

        var message = QueueAlertRules.Evaluate(depth, queuedThreshold: 20, oldestSecondsThreshold: 600);

        Assert.NotNull(message);
        Assert.Contains("积压", message);
    }
}
