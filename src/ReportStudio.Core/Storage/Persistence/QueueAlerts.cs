namespace ReportStudio.Storage.Persistence;

/// <summary>
/// Decides when the render queue deserves an alert. Kept pure so the thresholds can be
/// tested without a database or a logger.
/// </summary>
public static class QueueAlertRules
{
    /// <summary>
    /// Returns a human-readable alert when the queue is backed up, otherwise null.
    /// A threshold of zero (or less) disables that rule.
    /// </summary>
    public static string? Evaluate(JobQueueDepth depth, int queuedThreshold, double oldestSecondsThreshold)
    {
        if (queuedThreshold > 0 && depth.Queued >= queuedThreshold)
            return $"渲染队列积压：{depth.Queued} 个任务在排队（阈值 {queuedThreshold}）";

        if (oldestSecondsThreshold > 0 && depth.OldestQueuedSeconds is { } oldest && oldest >= oldestSecondsThreshold)
            return $"渲染队列最老任务已等待 {oldest:0} 秒（阈值 {oldestSecondsThreshold:0} 秒）";

        return null;
    }
}
