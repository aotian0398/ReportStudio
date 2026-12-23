using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using DuckDB.NET.Data;

namespace ReportStudio.Data;

public sealed record DuckDbQueryTrace(
    DateTime At, string? TenantId, string Sql, double ElapsedMs, int Rows, bool Failed, string? Error);

public sealed record ActiveDuckDbQuery(
    long Id, string? TenantId, string Sql, DateTime StartedAt, double ElapsedMs, bool Canceled);

/// <summary>
/// Process-wide DuckDB execution diagnostics and limits. Configured once by the web host from
/// <c>DuckDb:*</c> settings; tests run with defaults (unlimited memory/timeout, no slow log file).
/// </summary>
public static class DuckDbRuntime
{
    private const int RecentLimit = 300;
    private static readonly ConcurrentQueue<DuckDbQueryTrace> Recent = new();
    private static readonly ConcurrentDictionary<long, ActiveEntry> Active = new();
    private static readonly object LogGate = new();
    private static readonly AsyncLocal<string?> TenantScope = new();
    private static long _nextActiveId;

    private sealed class ActiveEntry
    {
        public long Id { get; init; }
        public string? TenantId { get; init; }
        public string Sql { get; init; } = "";
        public DateTime StartedAt { get; init; }
        public DuckDBCommand Command { get; init; } = null!;
        public volatile bool Canceled;
    }

    private sealed class TenantScopeToken : IDisposable
    {
        private readonly string? _previous;
        public TenantScopeToken(string? previous) => _previous = previous;
        public void Dispose() => TenantScope.Value = _previous;
    }

    public static IDisposable BeginTenant(string? tenantId)
    {
        var previous = TenantScope.Value;
        TenantScope.Value = tenantId;
        return new TenantScopeToken(previous);
    }

    public static string? CurrentTenantId => TenantScope.Value;

    internal static long RegisterCommand(DuckDBCommand command, string? sql)
    {
        var id = Interlocked.Increment(ref _nextActiveId);
        Active[id] = new ActiveEntry
        {
            Id = id,
            TenantId = TenantScope.Value,
            Sql = NormalizeSql(sql),
            StartedAt = DateTime.Now,
            Command = command
        };
        return id;
    }

    internal static void UnregisterQuery(long id)
    {
        if (id > 0) Active.TryRemove(id, out _);
    }

    public static bool CancelQuery(long id, string? tenantId = null)
    {
        if (!Active.TryGetValue(id, out var entry)) return false;
        if (!string.IsNullOrWhiteSpace(tenantId) &&
            !string.Equals(entry.TenantId, tenantId, StringComparison.OrdinalIgnoreCase))
            return false;
        entry.Canceled = true;
        try
        {
            entry.Command.Cancel();
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static List<ActiveDuckDbQuery> ActiveQueries(string? tenantId = null)
    {
        var now = DateTime.Now;
        return Active.Values
            .Where(entry => string.IsNullOrWhiteSpace(tenantId) ||
                string.Equals(entry.TenantId, tenantId, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(entry => entry.StartedAt)
            .Select(entry => new ActiveDuckDbQuery(
                entry.Id, entry.TenantId, entry.Sql, entry.StartedAt,
                Math.Round((now - entry.StartedAt).TotalMilliseconds, 1), entry.Canceled))
            .ToList();
    }

    public static int MemoryLimitMb { get; set; }
    public static int QueryTimeoutSeconds { get; set; }
    public static int SlowQueryThresholdMs { get; set; }
    public static string? TempDirectory { get; set; }
    public static string? SlowLogPath { get; set; }

    public static int RecentQueryCount => Recent.Count;

    public static IReadOnlyList<DuckDbQueryTrace> RecentQueries(string? tenantId = null)
    {
        var snapshots = Recent.ToArray();
        Array.Reverse(snapshots);
        return string.IsNullOrWhiteSpace(tenantId)
            ? snapshots
            : snapshots.Where(trace => string.Equals(trace.TenantId, tenantId, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    public static void Record(string? sql, Stopwatch watch, int rows, Exception? error)
    {
        try
        {
            var elapsed = watch.Elapsed.TotalMilliseconds;
            var trace = new DuckDbQueryTrace(
                DateTime.Now,
                TenantScope.Value,
                NormalizeSql(sql),
                Math.Round(elapsed, 2),
                rows,
                error is not null,
                error is null ? null : error.Message);
            Recent.Enqueue(trace);
            while (Recent.Count > RecentLimit) Recent.TryDequeue(out _);

            if (SlowQueryThresholdMs > 0 && elapsed >= SlowQueryThresholdMs)
                WriteSlowLog(trace);
        }
        catch
        {
            // Diagnostics must never break the actual query.
        }
    }

    private static string NormalizeSql(string? sql)
    {
        var text = (sql ?? "").Trim();
        if (text.Length > 4000) return text[..4000] + "...";
        return text;
    }

    private static void WriteSlowLog(DuckDbQueryTrace trace)
    {
        var path = SlowLogPath;
        if (string.IsNullOrWhiteSpace(path)) return;
        lock (LogGate)
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            var line = JsonSerializer.Serialize(new
            {
                trace.At,
                trace.TenantId,
                trace.Sql,
                trace.ElapsedMs,
                trace.Rows,
                trace.Failed,
                trace.Error
            }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
            File.AppendAllText(path, line + "\n", new UTF8Encoding(false));
        }
    }
}
