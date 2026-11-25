using System.Threading.Channels;

namespace ReportStudio.Storage.Persistence;

/// <summary>A claimed job: the worker must render exactly this (tenant, job) pair.</summary>
public readonly record struct QueuedJob(string TenantId, string JobId);

/// <summary>
/// Hands queued render jobs to workers. The in-process implementation is a channel; the
/// PostgreSQL implementation claims rows so several instances can share one queue.
/// </summary>
public interface IJobQueue
{
    /// <summary>Signals that a job is ready. The job itself is already persisted by the caller.</summary>
    void Enqueue(string tenantId, string jobId);

    /// <summary>
    /// Waits for and claims the next job. Returns null only when the wait is cancelled;
    /// throws <see cref="OperationCanceledException"/> when <paramref name="ct"/> fires.
    /// </summary>
    Task<QueuedJob?> DequeueAsync(CancellationToken ct);
}

/// <summary>Single-instance queue: an unbounded in-memory channel (the historical behaviour).</summary>
public sealed class ChannelJobQueue : IJobQueue, IJobQueueStats
{
    private readonly Channel<(string TenantId, string JobId)> _channel =
        Channel.CreateUnbounded<(string, string)>(new UnboundedChannelOptions { SingleReader = false });

    public void Enqueue(string tenantId, string jobId) => _channel.Writer.TryWrite((tenantId, jobId));

    public async Task<QueuedJob?> DequeueAsync(CancellationToken ct)
    {
        var (tenantId, jobId) = await _channel.Reader.ReadAsync(ct);
        return new QueuedJob(tenantId, jobId);
    }

    /// <summary>Queued items are visible; a single instance claims one at a time, so running is unknown.</summary>
    public JobQueueDepth Depth() => new(_channel.Reader.Count, 0, null);
}
