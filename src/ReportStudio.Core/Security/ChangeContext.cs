namespace ReportStudio.Security;

/// <summary>
/// Who is making the current definition change. Set by the request middleware from the
/// authenticated platform user (or left null for API-key / background system identities) and
/// read by the definition store when it writes history and audit entries.
/// </summary>
public sealed class ChangeContext
{
    private static readonly AsyncLocal<ChangeContext?> CurrentLocal = new();

    public static ChangeContext? Current => CurrentLocal.Value;

    public string? Actor { get; init; }

    public string? Role { get; init; }

    /// <summary>Replaces the ambient actor for the current async flow; dispose restores the previous one.</summary>
    public static IDisposable Begin(string? actor, string? role)
    {
        var previous = CurrentLocal.Value;
        CurrentLocal.Value = new ChangeContext { Actor = actor, Role = role };
        return new Scope(previous);
    }

    private sealed class Scope : IDisposable
    {
        private readonly ChangeContext? _previous;
        private bool _disposed;

        public Scope(ChangeContext? previous) => _previous = previous;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            CurrentLocal.Value = _previous;
        }
    }
}
