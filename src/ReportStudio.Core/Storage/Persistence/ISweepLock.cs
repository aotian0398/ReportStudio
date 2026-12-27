namespace ReportStudio.Storage.Persistence;

/// <summary>
/// Cross-instance mutual exclusion for the periodic sweeps (schedules, alerts). Without it every
/// instance enqueues the same occurrence and sends the same notification.
/// </summary>
public interface ISweepLock
{
    /// <summary>
    /// Tries to take the lock for <paramref name="scope"/>. Returns a disposable that releases it,
    /// or <c>null</c> when another instance already holds it.
    /// </summary>
    IDisposable? TryAcquire(string scope);
}

/// <summary>Single-instance deployments (JSON storage): the lock is always free.</summary>
public sealed class NullSweepLock : ISweepLock
{
    public IDisposable? TryAcquire(string scope) => NoOp.Instance;

    private sealed class NoOp : IDisposable
    {
        public static readonly NoOp Instance = new();
        public void Dispose()
        {
        }
    }
}
