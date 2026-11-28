using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ReportStudio.Models;
using ReportStudio.Storage;

namespace ReportStudio.Dashboards;

/// <summary>
/// Short-lived cache of evaluated dashboard cards. Two viewers opening the same board (or the same
/// viewer refreshing within the TTL) reuse the result instead of re-reading datasources. The key
/// contains the card definition and the effective parameter values, so any edit or parameter change
/// misses the cache; callers can also bypass it explicitly.
/// </summary>
public static class DashboardCardCache
{
    private sealed record Entry(DateTime At, DashboardCardData Data);

    private static readonly ConcurrentDictionary<string, Entry> Entries = new(StringComparer.Ordinal);
    private static readonly TimeSpan Ttl = TimeSpan.FromSeconds(10);
    private const int Limit = 500;

    public static string Key(string? scope, DashboardCard card,
        IReadOnlyDictionary<string, string>? parameters)
    {
        var ordered = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (parameters is not null)
            foreach (var pair in parameters) ordered[pair.Key] = pair.Value;
        var payload = JsonSerializer.Serialize(new { card, parameters = ordered });
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload)));
        return $"{scope ?? "-"}|{card.Id}|{hash}";
    }

    public static bool TryGet(string key, out DashboardCardData data)
    {
        data = null!;
        if (!Entries.TryGetValue(key, out var entry)) return false;
        if (DateTime.UtcNow - entry.At > Ttl)
        {
            Entries.TryRemove(key, out _);
            return false;
        }

        data = entry.Data;
        return true;
    }

    public static void Set(string key, DashboardCardData data)
    {
        Trim();
        Entries[key] = new Entry(DateTime.UtcNow, data);
    }

    public static void Clear() => Entries.Clear();

    private static void Trim()
    {
        if (Entries.Count <= Limit) return;

        foreach (var pair in Entries)
        {
            if (DateTime.UtcNow - pair.Value.At > Ttl) Entries.TryRemove(pair.Key, out _);
        }

        while (Entries.Count > Limit)
        {
            var oldest = Entries.OrderBy(pair => pair.Value.At).First().Key;
            Entries.TryRemove(oldest, out _);
        }
    }
}
