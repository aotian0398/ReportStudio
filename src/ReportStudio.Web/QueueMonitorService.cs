using ReportStudio.Storage.Persistence;

namespace ReportStudio;

/// <summary>
/// Watches the render queue and logs a warning when it backs up, a recovery line when it
/// drains. Thresholds come from <c>Queue:*</c> configuration; a threshold of 0 disables it.
/// Alerts are edge-triggered so a stuck queue does not fill the log every interval.
/// </summary>
public sealed class QueueMonitorService : BackgroundService
{
    private readonly IJobQueue _queue;
    private readonly IConfiguration _config;
    private readonly ILogger<QueueMonitorService> _logger;
    private readonly LeaderElection? _leader;

    public QueueMonitorService(IJobQueue queue, IConfiguration config, ILogger<QueueMonitorService> logger,
        LeaderElection? leader = null)
    {
        _queue = queue;
        _config = config;
        _logger = logger;
        _leader = leader;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_queue is not IJobQueueStats stats) return;
        if (!_config.GetValue("Queue:Enabled", true)) return;

        var interval = TimeSpan.FromSeconds(Math.Clamp(_config.GetValue("Queue:CheckSeconds", 60), 5, 3600));
        var queuedThreshold = _config.GetValue("Queue:AlertQueued", 20);
        var oldestSecondsThreshold = _config.GetValue("Queue:AlertOldestSeconds", 600d);
        var alerting = false;

        using var timer = new PeriodicTimer(interval);
        try
        {
            while (await timer.WaitForNextTickAsync(stoppingToken))
            {
                if (_leader?.IsLeader == false) continue;
                JobQueueDepth depth;
                try
                {
                    depth = stats.Depth();
                }
                catch (Exception ex)
                {
                    _logger.LogDebug(ex, "Reading the render queue depth failed");
                    continue;
                }

                var message = QueueAlertRules.Evaluate(depth, queuedThreshold, oldestSecondsThreshold);
                if (message is not null && !alerting)
                {
                    alerting = true;
                    _logger.LogWarning("渲染队列告警：{Message}（queued={Queued}, running={Running}）",
                        message, depth.Queued, depth.Running);
                }
                else if (message is null && alerting)
                {
                    alerting = false;
                    _logger.LogInformation("渲染队列已恢复：queued={Queued}, running={Running}",
                        depth.Queued, depth.Running);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Host is shutting down.
        }
    }
}
