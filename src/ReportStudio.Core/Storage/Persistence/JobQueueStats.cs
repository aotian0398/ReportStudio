namespace ReportStudio.Storage.Persistence;

/// <summary>Snapshot of the render queue, for the health endpoint and ops checks.</summary>
public readonly record struct JobQueueDepth(int Queued, int Running, DateTime? OldestQueuedAt)
{
    /// <summary>How long the oldest queued job has been waiting (null when the queue is empty).</summary>
    public double? OldestQueuedSeconds => OldestQueuedAt is null
        ? null
        : Math.Round((DateTime.Now - OldestQueuedAt.Value).TotalSeconds, 1);
}

/// <summary>Queues that can report their depth. Implemented by both backends.</summary>
public interface IJobQueueStats
{
    JobQueueDepth Depth();
}
