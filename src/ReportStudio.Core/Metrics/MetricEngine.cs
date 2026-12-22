using System.Globalization;
using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Storage;

namespace ReportStudio.Metrics;

public sealed class MetricEngine
{
    private readonly ReportStore _store;
    private readonly XlsxService _xlsx;

    public MetricEngine(ReportStore store, XlsxService xlsx)
    {
        _store = store;
        _xlsx = xlsx;
    }

    public MetricResult Evaluate(string metricId, DuckDbSession db, IReadOnlyDictionary<string, string>? parameters)
    {
        var cache = new Dictionary<string, MetricResult>(StringComparer.OrdinalIgnoreCase);
        var stack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return EvalById(metricId, db, parameters, cache, stack);
    }

    /// <summary>Evaluate an unsaved metric definition (used by the metric designer).</summary>
    public MetricResult EvaluateDefinition(MetricDefinition metric, DuckDbSession db, IReadOnlyDictionary<string, string>? parameters)
    {
        var cache = new Dictionary<string, MetricResult>(StringComparer.OrdinalIgnoreCase);
        var stack = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return Eval(metric, db, parameters, cache, stack);
    }

    private MetricResult EvalById(string id, DuckDbSession db, IReadOnlyDictionary<string, string>? parameters,
        Dictionary<string, MetricResult> cache, HashSet<string> stack)
    {
        if (cache.TryGetValue(id, out var cached)) return cached;
        var metric = _store.Metrics.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase))
                     ?? throw new KeyNotFoundException($"度量值不存在：{id}");
        return Eval(metric, db, parameters, cache, stack);
    }

    private MetricResult Eval(MetricDefinition metric, DuckDbSession db, IReadOnlyDictionary<string, string>? parameters,
        Dictionary<string, MetricResult> cache, HashSet<string> stack)
    {
        if (!stack.Add(metric.Id))
            throw new InvalidOperationException($"度量值存在循环引用：{string.Join(" → ", stack)} → {metric.Id}");

        try
        {
            MetricResult result;
            if (metric.IsSql)
            {
                result = EvalSql(metric, db, parameters);
            }
            else if (metric.IsDerived)
            {
                var refs = ExpressionEvaluator.References(metric.Expression!).ToList();
                if (refs.Count == 0 && !string.IsNullOrWhiteSpace(metric.Expression) && double.TryParse(metric.Expression, out _))
                {
                    // constant expression
                }
                var values = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                foreach (var reference in refs)
                {
                    var dep = EvalById(reference, db, parameters, cache, stack);
                    values[reference] = ToNumber(dep.Value, reference);
                }
                var evalResult = ExpressionEvaluator.Evaluate(metric.Expression!, key =>
                    values.TryGetValue(key, out var v)
                        ? v
                        : throw new InvalidOperationException($"度量值「{metric.Name}」的表达式引用了未定义度量：{key}"));
                if (evalResult is string s)
                {
                    result = new MetricResult
                    {
                        Id = metric.Id,
                        Name = metric.Name,
                        Value = null,
                        Display = s
                    };
                }
                else
                {
                    var number = Convert.ToDouble(evalResult, CultureInfo.InvariantCulture);
                    result = new MetricResult
                    {
                        Id = metric.Id,
                        Name = metric.Name,
                        Value = number,
                        Display = ValueFormatter.Format(number, metric.Format)
                    };
                };
            }
            else
            {
                result = EvalBase(metric, db, parameters);
            }

            cache[metric.Id] = result;
            return result;
        }
        finally
        {
            stack.Remove(metric.Id);
        }
    }

    private MetricResult EvalSql(MetricDefinition metric, DuckDbSession db, IReadOnlyDictionary<string, string>? parameters)
    {
        var ids = (metric.SourceIds ?? new List<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (ids.Count == 0 && !string.IsNullOrWhiteSpace(metric.SourceId)) ids.Add(metric.SourceId);
        if (ids.Count == 0)
            throw new InvalidOperationException($"度量值「{metric.Name}」的 SQL 需要选择至少一个数据源。");
        foreach (var id in ids) EnsureSource(id, db, parameters);

        parameters = _store.EffectiveParameters(metric.Project, parameters);
        var sql = SqlText.Substitute(SqlGuard.Validate(metric.Sql, $"度量值「{metric.Name}」"), parameters,
            _store.ParameterTypes(metric.Project));
        var (columns, rows) = db.Table(sql);

        if (columns.Count >= 2)
        {
            var categories = rows.Select(row => row.Length > 0 && row[0] is not null
                ? Convert.ToString(row[0], CultureInfo.InvariantCulture) ?? ""
                : "").ToList();
            var values = rows.Select(row => ToNumber(row.Length > 1 ? row[1] : null, metric.Name)).ToList();
            return new MetricResult
            {
                Id = metric.Id,
                Name = metric.Name,
                IsSeries = true,
                Value = values.Count,
                Display = $"{values.Count} 个分类",
                Series = new MetricSeries { Name = metric.Name, Categories = categories, Values = values }
            };
        }

        if (columns.Count == 0)
            throw new InvalidOperationException($"度量值「{metric.Name}」的 SQL 没有返回任何列。");
        if (rows.Count > 1)
            throw new InvalidOperationException($"度量值「{metric.Name}」的 SQL 应返回一行一列（当前返回 {rows.Count} 行）。");

        var raw = rows.Count == 0 || rows[0].Length == 0 ? null : rows[0][0];
        if (raw is null) raw = 0d;
        return new MetricResult
        {
            Id = metric.Id,
            Name = metric.Name,
            Value = raw,
            Display = ValueFormatter.Format(raw, metric.Format)
        };
    }

    private void EnsureSource(string sourceId, DuckDbSession db, IReadOnlyDictionary<string, string>? parameters)
    {
        var source = _store.DataSources.FirstOrDefault(d => string.Equals(d.Id, sourceId, StringComparison.OrdinalIgnoreCase))
                     ?? throw new InvalidOperationException($"数据源不存在：{sourceId}");
        db.EnsureTable(source.Id, _xlsx.Read(source, parameters));
    }

    private MetricResult EvalBase(MetricDefinition metric, DuckDbSession db, IReadOnlyDictionary<string, string>? parameters)
    {
        if (string.IsNullOrWhiteSpace(metric.SourceId))
            throw new InvalidOperationException($"度量值「{metric.Name}」没有选择数据源。");
        var source = _store.DataSources.FirstOrDefault(d => d.Id == metric.SourceId)
                     ?? throw new InvalidOperationException($"数据源不存在：{metric.SourceId}");
        // Fast path: aggregate inside the database instead of materialising every row.
        if (TryPushed(metric, source, parameters, out var pushed)) return pushed;

        var table = _xlsx.Read(source, parameters);
        var tableName = db.EnsureTable(source.Id, table);

        var agg = (metric.Agg ?? "sum").Trim();
        var field = metric.Field?.Trim();
        if (agg is not ("count") && string.IsNullOrWhiteSpace(field))
            throw new InvalidOperationException($"度量值「{metric.Name}」需要指定字段。");
        if (!string.IsNullOrWhiteSpace(field) && table.IndexOf(field) < 0)
            throw new InvalidOperationException($"数据源「{source.Name}」中不存在字段「{field}」。");

        var (where, args) = FilterBuilder.Build(metric.Filters, table, parameters,
            _store.OptionalParameterNames(metric.Project), _store.ParameterTypes(metric.Project));

        if (metric.IsSeries)
        {
            var group = metric.GroupBy!.Trim();
            if (table.IndexOf(group) < 0)
                throw new InvalidOperationException($"数据源「{source.Name}」中不存在分组字段「{group}」。");
            var order = string.IsNullOrWhiteSpace(metric.OrderBy) ? DuckDbSession.Q(group) : $"MIN({DuckDbSession.Q(metric.OrderBy!.Trim())})";
            var dir = metric.Descending ? "DESC" : "ASC";
            var valueSql = ValueSql(agg, field);
            var sql = $"SELECT CAST({DuckDbSession.Q(group)} AS VARCHAR) AS cat, {valueSql} AS val FROM {DuckDbSession.Q(tableName)} {where} " +
                      $"GROUP BY {DuckDbSession.Q(group)} ORDER BY {order} {dir}";
            var series = db.Series(sql, args.ToArray());
            var values = series.Select(x => x.Value).ToList();
            return new MetricResult
            {
                Id = metric.Id,
                Name = metric.Name,
                IsSeries = true,
                Value = values.Count,
                Display = $"{series.Count} 个分类",
                Series = new MetricSeries { Name = metric.Name, Categories = series.Select(x => x.Category).ToList(), Values = values }
            };
        }

        var scalarSql = $"SELECT {WrapScalar(agg, ValueSql(agg, field))} FROM {DuckDbSession.Q(tableName)} {where}";
        var raw = db.Scalar(scalarSql, args.ToArray());
        if (raw is null) raw = agg is "concat" or "concatdistinct" ? "" : 0d;

        return new MetricResult
        {
            Id = metric.Id,
            Name = metric.Name,
            Value = raw,
            Display = ValueFormatter.Format(raw, metric.Format)
        };
    }

    /// <summary>
    /// Runs the aggregated query on the source database when the metric is simple enough; returns
    /// false (and the caller falls back to the in-memory aggregation) otherwise.
    /// </summary>
    private bool TryPushed(MetricDefinition metric, DataSourceDefinition source,
        IReadOnlyDictionary<string, string>? parameters, out MetricResult? result)
    {
        result = null;
        // Match the regular read path: parameter defaults and date-relative values must resolve
        // before they are rendered into the pushed-down SQL.
        var effective = _store.EffectiveParameters(metric.Project, parameters);
        var sql = MetricSqlPushdown.TryBuild(source, metric, effective, _store.ParameterTypes(metric.Project),
            _store.OptionalParameterNames(metric.Project), _xlsx.RowSecurityClauses(source), out _);
        if (sql is null) return false;

        var rows = _xlsx.QueryDatabase(source, sql);
        if (rows.Rows.Count == 0)
        {
            result = metric.IsSeries
                ? new MetricResult
                {
                    Id = metric.Id, Name = metric.Name, IsSeries = true, Value = 0,
                    Display = "0 个分类", Series = new MetricSeries { Name = metric.Name }
                }
                : new MetricResult
                {
                    Id = metric.Id, Name = metric.Name, Value = 0d,
                    Display = ValueFormatter.Format(0d, metric.Format)
                };
            return true;
        }

        if (metric.IsSeries)
        {
            var categories = rows.Rows.Select(row => Convert.ToString(row[0], CultureInfo.InvariantCulture) ?? "").ToList();
            var values = rows.Rows.Select(row => ToNumber(row[1], metric.Name)).ToList();
            result = new MetricResult
            {
                Id = metric.Id,
                Name = metric.Name,
                IsSeries = true,
                Value = values.Count,
                Display = $"{categories.Count} 个分类",
                Series = new MetricSeries { Name = metric.Name, Categories = categories, Values = values }
            };
            return true;
        }

        var scalar = rows.Rows[0][0];
        var number = scalar is null ? 0d : Convert.ToDouble(scalar, CultureInfo.InvariantCulture);
        result = new MetricResult
        {
            Id = metric.Id,
            Name = metric.Name,
            Value = number,
            Display = ValueFormatter.Format(number, metric.Format)
        };
        return true;
    }

    private static string ValueSql(string agg, string? field) => agg.ToLowerInvariant() switch
    {
        "sum" => $"SUM(CAST({DuckDbSession.Q(field!)} AS DOUBLE))",
        "count" => string.IsNullOrWhiteSpace(field) ? "COUNT(*)" : $"COUNT({DuckDbSession.Q(field!)})",
        "countdistinct" => $"COUNT(DISTINCT {DuckDbSession.Q(field!)})",
        "avg" => $"AVG(CAST({DuckDbSession.Q(field!)} AS DOUBLE))",
        "min" => $"MIN({DuckDbSession.Q(field!)})",
        "max" => $"MAX({DuckDbSession.Q(field!)})",
        "concat" => $"string_agg(CAST({DuckDbSession.Q(field!)} AS VARCHAR), '、' ORDER BY {DuckDbSession.Q(DuckDbSession.RowColumn)})",
        "concatdistinct" => $"string_agg(DISTINCT CAST({DuckDbSession.Q(field!)} AS VARCHAR), '、')",
        "first" => $"arg_min({DuckDbSession.Q(field!)}, {DuckDbSession.Q(DuckDbSession.RowColumn)})",
        "last" => $"arg_max({DuckDbSession.Q(field!)}, {DuckDbSession.Q(DuckDbSession.RowColumn)})",
        _ => throw new InvalidOperationException($"不支持的聚合方式：{agg}")
    };

    private static string WrapScalar(string agg, string valueSql) => agg.ToLowerInvariant() switch
    {
        "sum" or "avg" => $"COALESCE({valueSql}, 0)",
        "concat" or "concatdistinct" => $"COALESCE({valueSql}, '')",
        _ => valueSql
    };

    private static double ToNumber(object? value, string id)
    {
        if (value is null) return 0;
        if (value is double d) return d;
        if (value is int i) return i;
        if (value is long l) return l;
        return double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : throw new InvalidOperationException($"度量值「{id}」不是数值，无法参与计算。");
    }
}
