using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace ReportStudio.Data;

public sealed record DuckDbQueryTrace(
    DateTime At, string Sql, double ElapsedMs, int Rows, bool Failed, string? Error);

/// <summary>
/// Process-wide DuckDB execution diagnostics and limits. Configured once by the web host from
/// <c>DuckDb:*</c> settings; tests run with defaults (unlimited memory/timeout, no slow log file).
/// </summary>
public static class DuckDbRuntime
{
    private const int RecentLimit = 300;
    private static readonly ConcurrentQueue<DuckDbQueryTrace> Recent = new();
    private static readonly object LogGate = new();

    public static int MemoryLimitMb { get; set; }
    public static int QueryTimeoutSeconds { get; set; }
    public static int SlowQueryThresholdMs { get; set; }
    public static string? TempDirectory { get; set; }
    public static string? SlowLogPath { get; set; }

    public static int RecentQueryCount => Recent.Count;

    public static IReadOnlyList<DuckDbQueryTrace> RecentQueries()
    {
        var snapshots = Recent.ToArray();
        Array.Reverse(snapshots);
        return snapshots;
    }

    public static void Record(string? sql, Stopwatch watch, int rows, Exception? error)
    {
        try
        {
            var elapsed = watch.Elapsed.TotalMilliseconds;
            var trace = new DuckDbQueryTrace(
                DateTime.Now,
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
