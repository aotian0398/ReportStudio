using ReportStudio.Localization;

namespace ReportStudio;

/// <summary>
/// Bounds concurrent heavy API work (previews, exports, ad-hoc table tests, dashboard data,
/// AI tool loops) per instance. Configure with <c>Limits:HeavyConcurrentRequests</c>
/// (0 disables) and <c>Limits:HeavyQueueSeconds</c>; requests wait briefly for a slot and
/// receive 429 instead of piling up unbounded memory/CPU work. Render jobs remain isolated
/// through the shared job queue and dedicated worker processes.
/// </summary>
public sealed class HeavyRequestGate
{
    private readonly SemaphoreSlim? _gate;
    private readonly TimeSpan _wait;

    public HeavyRequestGate(IConfiguration config)
    {
        var max = config.GetValue("Limits:HeavyConcurrentRequests", 0);
        _gate = max > 0 ? new SemaphoreSlim(max, max) : null;
        _wait = TimeSpan.FromSeconds(Math.Clamp(config.GetValue("Limits:HeavyQueueSeconds", 15), 0, 300));
    }

    public bool Enabled => _gate is not null;

    public async Task<bool> WaitAsync(CancellationToken cancellationToken)
    {
        if (_gate is null) return true;
        return await _gate.WaitAsync(_wait, cancellationToken);
    }

    public void Release() => _gate?.Release();

    public static bool IsHeavyPath(PathString path)
    {
        var value = (path.Value ?? "").TrimEnd('/').ToLowerInvariant();
        if (value is "/api/datasources/preview"
            or "/api/datasources/export"
            or "/api/datasources/db/inspect"
            or "/api/datasources/db/test"
            or "/api/tables/test"
            or "/api/tables/export"
            or "/api/table-layouts/preview"
            or "/api/dashboards/data"
            or "/api/agent/chat"
            or "/api/agent/export")
            return true;
        if (value.StartsWith("/api/datasources/", StringComparison.Ordinal) &&
            value.EndsWith("/preview", StringComparison.Ordinal)) return true;
        if (value.StartsWith("/api/table-layouts/", StringComparison.Ordinal) &&
            value.EndsWith("/export", StringComparison.Ordinal)) return true;
        if (value.StartsWith("/api/dashboards/", StringComparison.Ordinal) &&
            (value.EndsWith("/data", StringComparison.Ordinal) ||
             value.EndsWith("/export", StringComparison.Ordinal))) return true;
        return false;
    }
}

public sealed class HeavyRequestLimiter
{
    private readonly RequestDelegate _next;
    private readonly HeavyRequestGate _gate;

    public HeavyRequestLimiter(RequestDelegate next, HeavyRequestGate gate)
    {
        _next = next;
        _gate = gate;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        if (!_gate.Enabled || !HeavyRequestGate.IsHeavyPath(context.Request.Path))
        {
            await _next(context);
            return;
        }

        bool entered;
        try
        {
            entered = await _gate.WaitAsync(context.RequestAborted);
        }
        catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
        {
            if (!context.Response.HasStarted) context.Response.StatusCode = 499;
            return;
        }

        if (!entered)
        {
            context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            context.Response.Headers.RetryAfter = "5";
            await context.Response.WriteAsJsonAsync(new
            {
                error = Loc.T("系统繁忙：当前重任务并发已满，请稍后重试")
            });
            return;
        }

        try
        {
            await _next(context);
        }
        finally
        {
            _gate.Release();
        }
    }
}
