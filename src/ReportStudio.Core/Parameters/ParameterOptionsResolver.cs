using System.Globalization;
using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Storage;

namespace ReportStudio.Parameters;

/// <summary>
/// Resolves enum parameter options: either the manually entered list, or the distinct values of a
/// datasource column. Reads are cached for the lifetime of the request.
/// </summary>
public sealed class ParameterOptionsResolver
{
    // Cross-request cache: reading a workbook just to list options is expensive and the values
    // change rarely, so reuse a result for a short window instead of reading on every request.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, (DateTime At, List<string> Values)> Shared = new();
    private static readonly TimeSpan SharedTtl = TimeSpan.FromSeconds(30);

    private readonly ReportStore _store;
    private readonly XlsxService _xlsx;
    private readonly Dictionary<string, List<string>> _cache = new(StringComparer.OrdinalIgnoreCase);

    public ParameterOptionsResolver(ReportStore store, XlsxService xlsx)
    {
        _store = store;
        _xlsx = xlsx;
    }

    /// <summary>Resolved options for a parameter definition (manual or datasource-backed).</summary>
    public List<string> Resolve(ParameterDefinition parameter,
        IReadOnlyDictionary<string, string>? values = null)
    {
        if (!string.Equals(parameter.OptionsSource, "datasource", StringComparison.OrdinalIgnoreCase))
            return parameter.Options ?? new List<string>();

        return Resolve(parameter.OptionsSourceId, parameter.OptionsField, parameter.OptionsLimit,
            parameter.Project, values, parameter.OptionsFilterSql);
    }

    /// <summary>Distinct, sorted values of one datasource column, optionally filtered by a WHERE fragment.</summary>
    public List<string> Resolve(string? datasourceId, string? field, int limit, string? project,
        IReadOnlyDictionary<string, string>? values = null, string? filterSql = null)
    {
        var id = (datasourceId ?? "").Trim();
        var name = (field ?? "").Trim();
        if (id.Length == 0) throw new InvalidOperationException("请选择作为选项来源的数据源。");
        if (name.Length == 0) throw new InvalidOperationException("请选择作为选项来源的列。");

        var source = _store.DataSources.FirstOrDefault(d =>
                         string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(d.Name, id, StringComparison.OrdinalIgnoreCase))
                     ?? throw new InvalidOperationException($"数据源不存在：{id}");

        var effective = _store.EffectiveParameters(project ?? source.Project, values);
        var filter = (filterSql ?? "").Trim();
        var cacheKey = $"{source.Id}|{name}|{limit}|F:{filter}|{string.Join(";", effective
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => $"{pair.Key}={pair.Value}"))}";
        if (_cache.TryGetValue(cacheKey, out var cached)) return cached;

        var sharedKey = $"{System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(_store)}|{cacheKey}";
        if (Shared.TryGetValue(sharedKey, out var shared) && DateTime.UtcNow - shared.At < SharedTtl)
        {
            _cache[cacheKey] = shared.Values;
            return shared.Values;
        }

        var table = _xlsx.Read(source, effective);
        if (filter.Length > 0)
        {
            var types = _store.ParameterTypes(project ?? source.Project);
            var optional = _store.OptionalParameterNames(project ?? source.Project);
            var where = SqlText.WhereFragment(filter, effective, types, optional);
            if (!string.IsNullOrWhiteSpace(where))
            {
                try
                {
                    using var db = new DuckDbSession();
                    db.EnsureTable("__options_source", table);
                    var (columns, rows) = db.Table($"SELECT * FROM \"__options_source\" WHERE {where}");
                    table = new TableData
                    {
                        Name = table.Name,
                        Columns = columns.Select(column => new ColumnInfo { Name = column.Name, Type = column.Type }).ToList(),
                        Rows = rows.ToList(),
                        Warnings = table.Warnings
                    };
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"参数选项过滤条件执行失败：{ex.Message}", ex);
                }
            }
        }
        var index = table.IndexOf(name);
        if (index < 0) throw new InvalidOperationException($"数据源「{source.Name}」中不存在列「{name}」。");

        var valuesOut = table.Rows
            .Select(row => Stringify(index < row.Length ? row[index] : null))
            .Where(value => !string.IsNullOrWhiteSpace(value))
            .Select(value => value!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        valuesOut.Sort(Comparer<string>.Create(Compare));
        if (limit > 0) valuesOut = valuesOut.Take(limit).ToList();

        _cache[cacheKey] = valuesOut;
        Shared[sharedKey] = (DateTime.UtcNow, valuesOut);
        if (Shared.Count > 200)
        {
            foreach (var stale in Shared.Where(pair => DateTime.UtcNow - pair.Value.At > SharedTtl).Select(pair => pair.Key).ToList())
                Shared.TryRemove(stale, out _);
        }
        return valuesOut;
    }

    private static int Compare(string left, string right)
    {
        var leftIsNumber = double.TryParse(left, NumberStyles.Any, CultureInfo.InvariantCulture, out var l);
        var rightIsNumber = double.TryParse(right, NumberStyles.Any, CultureInfo.InvariantCulture, out var r);
        if (leftIsNumber && rightIsNumber) return l.CompareTo(r);
        return string.Compare(left, right, StringComparison.CurrentCulture);
    }

    private static string? Stringify(object? value) => value switch
    {
        null => null,
        DateTime date => date.TimeOfDay == TimeSpan.Zero
            ? date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : date.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
        TimeSpan time => time.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim()
    };
}
