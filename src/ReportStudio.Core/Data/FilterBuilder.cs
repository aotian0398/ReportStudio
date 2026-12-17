using ReportStudio.Metrics;
using ReportStudio.Models;

namespace ReportStudio.Data;

/// <summary>Resolves a field name to a qualified SQL identifier plus its type/sample value.</summary>
public delegate (string Sql, string Type, object? Sample) FieldResolver(string field);

/// <summary>Turns saved filter definitions into a parameterized WHERE clause.</summary>
public static class FilterBuilder
{
    public static (string Where, List<object?> Args) Build(IEnumerable<FilterDefinition> filters, TableData table,
        IReadOnlyDictionary<string, string>? parameters, IReadOnlySet<string>? optional = null,
        IReadOnlyDictionary<string, string>? types = null) =>
        Build(filters, ForTable(table), parameters, optional, types);

    public static (string Where, List<object?> Args) Build(IEnumerable<FilterDefinition> filters, FieldResolver resolve,
        IReadOnlyDictionary<string, string>? parameters, IReadOnlySet<string>? optional = null,
        IReadOnlyDictionary<string, string>? types = null)
    {
        var (condition, args) = Condition(filters, resolve, parameters, optional, types);
        return (condition.Length == 0 ? "" : "WHERE " + condition, args);
    }

    public static (string Condition, List<object?> Args) Condition(IEnumerable<FilterDefinition> filters, TableData table,
        IReadOnlyDictionary<string, string>? parameters, IReadOnlySet<string>? optional = null,
        IReadOnlyDictionary<string, string>? types = null) =>
        Condition(filters, ForTable(table), parameters, optional, types);

    /// <summary>Builds only the boolean expression (no WHERE keyword), for aggregate FILTER clauses.</summary>
    public static (string Condition, List<object?> Args) Condition(IEnumerable<FilterDefinition> filters, FieldResolver resolve,
        IReadOnlyDictionary<string, string>? parameters, IReadOnlySet<string>? optional = null,
        IReadOnlyDictionary<string, string>? types = null)
    {
        var clauses = new List<string>();
        var args = new List<object?>();
        foreach (var filter in filters)
        {
            if (string.IsNullOrWhiteSpace(filter.Field)) continue;
            // 可选参数为空或枚举参数为「全部」时，不加这个条件
            if (UsesEmptyOptional(filter.Value, parameters, optional, types)) continue;
            var (q, _, sample) = resolve(filter.Field);
            var op = (filter.Operator ?? "=").Trim();
            var rawValue = ValueFormatter.ApplyParams(filter.Value ?? "", parameters).Trim();

            switch (op.ToLowerInvariant())
            {
                case "isnull":
                    clauses.Add($"{q} IS NULL");
                    break;
                case "notnull":
                    clauses.Add($"{q} IS NOT NULL");
                    break;
                case "contains":
                    clauses.Add($"CAST({q} AS VARCHAR) LIKE ?");
                    args.Add($"%{rawValue}%");
                    break;
                case "notcontains":
                    clauses.Add($"CAST({q} AS VARCHAR) NOT LIKE ?");
                    args.Add($"%{rawValue}%");
                    break;
                case "startswith":
                    clauses.Add($"CAST({q} AS VARCHAR) LIKE ?");
                    args.Add($"{rawValue}%");
                    break;
                case "in":
                case "notin":
                {
                    var values = rawValue.Split(new[] { ',', '，' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
                    if (values.Length == 0) { clauses.Add("1 = 0"); break; }
                    clauses.Add($"{q} {(op.Equals("in", StringComparison.OrdinalIgnoreCase) ? "IN" : "NOT IN")} ({string.Join(", ", values.Select(_ => "?"))})");
                    foreach (var v in values) args.Add(ValueFormatter.Coerce(sample, v));
                    break;
                }
                case ">":
                case ">=":
                case "<":
                case "<=":
                case "=":
                case "!=":
                case "<>":
                    clauses.Add($"{q} {(op == "<>" ? "!=" : op)} ?");
                    args.Add(ValueFormatter.Coerce(sample, rawValue));
                    break;
                default:
                    throw new InvalidOperationException($"不支持的过滤运算符：{filter.Operator}");
            }
        }
        return (string.Join(" AND ", clauses), args);
    }

    /// <summary>True when the filter only references optional/empty or enum-all parameters.</summary>
    private static bool UsesEmptyOptional(string? value, IReadOnlyDictionary<string, string>? parameters,
        IReadOnlySet<string>? optional, IReadOnlyDictionary<string, string>? types)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        foreach (var name in SqlText.References(value))
            if (SqlText.IsUnsetOrAll(name, parameters, types, optional)) return true;
        return false;
    }

    public static FieldResolver ForTable(TableData table) => field =>
    {
        var idx = table.IndexOf(field);
        if (idx < 0)
            throw new InvalidOperationException($"过滤条件中的字段不存在：{field}");
        return (DuckDbSession.Q(table.Columns[idx].Name), table.Columns[idx].Type, SampleValue(table, idx));
    };

    private static object? SampleValue(TableData table, int col)
    {
        foreach (var row in table.Rows)
            if (row[col] is not null) return row[col];
        return null;
    }
}
