using System.Globalization;
using ReportStudio.Data.Providers;
using ReportStudio.Metrics;
using ReportStudio.Models;

namespace ReportStudio.Data;

internal sealed record PushdownColumn(string Name, string Type, string? Format);

internal sealed class DatabaseTablePushdownResult
{
    public string Sql { get; init; } = "";
    public List<PushdownColumn> Columns { get; init; } = new();
}

/// <summary>
/// Builds a single-source structured table query (filter / GROUP BY / aggregate / ORDER BY /
/// LIMIT) for execution inside the source database. Anything that would need DuckDB's own
/// expression engine, joins or post-read datasource processing returns null so the regular
/// TableEngine path remains the single source of truth.
/// </summary>
internal static class DatabaseTablePushdown
{
    private static readonly HashSet<string> SimpleAggregates = new(StringComparer.OrdinalIgnoreCase)
    {
        "sum", "count", "countdistinct", "avg", "min", "max"
    };

    public static DatabaseTablePushdownResult? TryBuild(
        DataSourceDefinition source,
        TableDefinition definition,
        IReadOnlyDictionary<string, string>? parameters,
        IReadOnlyDictionary<string, string>? sourceTypes,
        IReadOnlySet<string>? sourceOptional,
        IReadOnlyDictionary<string, string>? tableTypes,
        IReadOnlySet<string>? tableOptional,
        IReadOnlyList<string>? rowSecurity)
    {
        if (!XlsxService.CanMaterializeDatabaseSource(source)) return null;
        if (definition.IsSql || (definition.Joins ?? new List<TableJoin>()).Any(join => join is not null && !string.IsNullOrWhiteSpace(join.SourceId)))
            return null;
        if (definition.CompareMode is not null && !string.IsNullOrWhiteSpace(definition.CompareMode)) return null;
        if (!DatabaseSourceReader.CanPushDownAllFilters(source, parameters, sourceTypes, sourceOptional)) return null;
        if (source.Columns is not { Count: > 0 }) return null;

        var known = source.Columns
            .Where(column => !string.IsNullOrWhiteSpace(column.Name))
            .GroupBy(column => column.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Type, StringComparer.OrdinalIgnoreCase);
        if (known.Count == 0) return null;

        var dialect = DataSourceProviders.DialectFor(source.Type);
        var tableColumns = definition.Columns ?? new List<TableColumn>();
        if (tableColumns.Count == 0) return null;
        if (!definition.IsGrouped && string.IsNullOrWhiteSpace(definition.OrderBy)) return null;

        var select = new List<string>();
        var columns = new List<PushdownColumn>();
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? groupName = null;
        if (definition.IsGrouped)
        {
            if (!TryResolveField(source, known, definition.GroupBy, out var groupField, out _)) return null;
            groupName = Leaf(definition.GroupBy);
            if (!usedNames.Add(groupName)) return null;
            select.Add($"CAST({AliasColumn(source, groupField)} AS {TextCast(dialect)}) AS {dialect.QuoteIdentifier(groupName)}");
            columns.Add(new PushdownColumn(groupName, "Text", null));
        }

        foreach (var column in tableColumns)
        {
            if (column is null) return null;
            var name = (column.Name ?? "").Trim();
            if (name.Length == 0 || !usedNames.Add(name)) return null;

            if (column.IsExpression) return null;
            if (column.IsField)
            {
                if (definition.IsGrouped) return null;
                if (!TryResolveField(source, known, column.Field, out var field, out var fieldType)) return null;
                select.Add($"{AliasColumn(source, field)} AS {dialect.QuoteIdentifier(name)}");
                columns.Add(new PushdownColumn(name, fieldType, column.Format));
                continue;
            }
            if (!column.IsAgg) return null;
            if (!definition.IsGrouped) return null;

            var agg = (column.Agg ?? "sum").Trim().ToLowerInvariant();
            if (!SimpleAggregates.Contains(agg)) return null;
            var fieldName = (column.Field ?? "").Trim();
            string? fieldTypeName = null;
            string? fieldSql = null;
            if (fieldName.Length > 0)
            {
                if (!TryResolveField(source, known, fieldName, out var resolvedField, out var resolvedType)) return null;
                fieldSql = AliasColumn(source, resolvedField);
                fieldTypeName = resolvedType;
            }
            else if (agg is not "count")
            {
                return null;
            }

            if (!TryConditions(column.Filters, source, known, parameters, tableTypes, tableOptional,
                    dialect, out var columnCondition)) return null;
            var core = AggregateSql(agg, fieldSql, columnCondition);
            if (core is null) return null;

            var type = AggType(agg, fieldTypeName ?? "Number");
            select.Add($"{core} AS {dialect.QuoteIdentifier(name)}");
            columns.Add(new PushdownColumn(name, type, column.Format));
        }

        if (select.Count == 0) return null;

        if (!TryConditions(definition.Filters, source, known, parameters, tableTypes, tableOptional,
                dialect, out var where)) return null;

        var sourceSql = DatabaseSourceReader.BuildReadSql(source, parameters, sourceTypes, sourceOptional, rowSecurity);
        var body = sourceSql.Trim().TrimEnd(';');
        var sql = new System.Text.StringBuilder();
        sql.Append("SELECT ").Append(string.Join(", ", select));
        sql.Append(" FROM (").Append(body).Append(") AS __rs_src");
        if (!string.IsNullOrWhiteSpace(where)) sql.Append(" WHERE ").Append(where);
        if (definition.IsGrouped)
            sql.Append(" GROUP BY ").Append(AliasColumn(source, TryResolveField(source, known, definition.GroupBy, out var gf, out _) ? gf : ""));
        if (!string.IsNullOrWhiteSpace(definition.OrderBy))
        {
            var orderName = (definition.OrderBy ?? "").Trim();
            var match = columns.FirstOrDefault(column => string.Equals(column.Name, orderName, StringComparison.OrdinalIgnoreCase));
            if (match is null)
            {
                // Ordering by a source field is not part of the output contract; fall back.
                if (definition.IsGrouped && string.Equals(orderName, groupName, StringComparison.OrdinalIgnoreCase))
                    orderName = groupName!;
                else
                    return null;
            }
            sql.Append(" ORDER BY ").Append(dialect.QuoteIdentifier(match?.Name ?? orderName))
                .Append(definition.Descending ? " DESC" : " ASC");
        }
        else if (definition.IsGrouped && groupName is not null)
        {
            sql.Append(" ORDER BY ").Append(dialect.QuoteIdentifier(groupName)).Append(" ASC");
        }
        if (definition.Limit is > 0) sql.Append(" LIMIT ").Append(definition.Limit.Value.ToString(CultureInfo.InvariantCulture));

        return new DatabaseTablePushdownResult { Sql = sql.ToString(), Columns = columns };
    }

    private static string Leaf(string? field)
    {
        var text = (field ?? "").Trim();
        var dot = text.LastIndexOf('.');
        return dot >= 0 ? text[(dot + 1)..].Trim() : text;
    }

    private static bool TryResolveField(DataSourceDefinition source, Dictionary<string, string> known,
        string? raw, out string field, out string type)
    {
        field = "";
        type = "Text";
        var text = (raw ?? "").Trim();
        if (text.Length == 0) return false;
        var dot = text.IndexOf('.');
        if (dot > 0)
        {
            var alias = text[..dot].Trim();
            if (!string.Equals(alias, source.Id, StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(alias, source.Name, StringComparison.OrdinalIgnoreCase))
                return false;
            text = text[(dot + 1)..].Trim();
        }
        if (!known.TryGetValue(text, out var knownType)) return false;
        field = text;
        type = string.IsNullOrWhiteSpace(knownType) ? "Text" : knownType;
        return true;
    }

    private static string AliasColumn(DataSourceDefinition source, string field) =>
        "__rs_src." + DataSourceProviders.DialectFor(source.Type).QuoteIdentifier(field);

    private static string TextCast(ISqlDialect dialect) =>
        string.Equals(dialect.Id, "mysql", StringComparison.OrdinalIgnoreCase) ? "CHAR" : "VARCHAR";

    private static string? AggregateSql(string agg, string? field, string? condition)
    {
        var target = string.IsNullOrWhiteSpace(condition)
            ? field
            : $"CASE WHEN {condition} THEN {(field ?? "1")} END";
        return agg switch
        {
            "sum" => $"COALESCE(SUM({target}), 0)",
            "count" => field is null && string.IsNullOrWhiteSpace(condition) ? "COUNT(*)" : $"COUNT({target})",
            "countdistinct" => field is null ? null : $"COUNT(DISTINCT {target})",
            "avg" => $"COALESCE(AVG({target}), 0)",
            "min" => field is null ? null : $"MIN({target})",
            "max" => field is null ? null : $"MAX({target})",
            _ => null
        };
    }

    private static string AggType(string agg, string fieldType) => agg switch
    {
        "count" or "countdistinct" or "sum" or "avg" => "Number",
        _ => fieldType
    };

    private static bool TryConditions(IEnumerable<FilterDefinition>? filters,
        DataSourceDefinition source, Dictionary<string, string> known,
        IReadOnlyDictionary<string, string>? parameters, IReadOnlyDictionary<string, string>? types,
        IReadOnlySet<string>? optional, ISqlDialect dialect, out string condition)
    {
        var clauses = new List<string>();
        condition = "";
        foreach (var filter in filters ?? Enumerable.Empty<FilterDefinition>())
        {
            if (filter is null || string.IsNullOrWhiteSpace(filter.Field)) continue;
            if (!TryResolveField(source, known, filter.Field, out var field, out var fieldType)) return false;
            var raw = filter.Value ?? "";
            if (IsDropped(raw, parameters, optional, types)) continue;

            var column = AliasColumn(source, field);
            var op = (filter.Operator ?? "=").Trim().ToLowerInvariant();
            string? clause;
            switch (op)
            {
                case "isnull":
                    clause = $"{column} IS NULL";
                    break;
                case "notnull":
                    clause = $"{column} IS NOT NULL";
                    break;
                case "contains":
                case "notcontains":
                case "startswith":
                {
                    if (!TryTextValue(raw, parameters, types, optional, out var text)) return false;
                    var pattern = op switch
                    {
                        "contains" => $"%{text}%",
                        "notcontains" => $"%{text}%",
                        _ => $"{text}%"
                    };
                    var quoted = "'" + pattern.Replace("'", "''") + "'";
                    clause = $"LOWER(CAST({column} AS {TextCast(dialect)})) " +
                             (op == "notcontains" ? "NOT LIKE" : "LIKE") + $" LOWER({quoted})";
                    break;
                }
                case "in":
                case "notin":
                {
                    if (!TryValues(raw, fieldType, parameters, types, optional, out var values)) return false;
                    if (values.Count == 0)
                    {
                        clause = "1 = 0";
                        break;
                    }
                    clause = $"{column} {(op == "in" ? "IN" : "NOT IN")} ({string.Join(", ", values)})";
                    break;
                }
                case "=":
                case "!=":
                case "<>":
                case ">":
                case ">=":
                case "<":
                case "<=":
                {
                    if (!TryLiteral(raw, fieldType, parameters, types, optional, out var literal)) return false;
                    clause = $"{column} {(op == "<>" ? "!=" : op)} {literal}";
                    break;
                }
                default:
                    return false;
            }
            clauses.Add("(" + clause + ")");
        }
        condition = string.Join(" AND ", clauses);
        return true;
    }

    private static bool IsDropped(string raw, IReadOnlyDictionary<string, string>? parameters,
        IReadOnlySet<string>? optional, IReadOnlyDictionary<string, string>? types)
    {
        if (string.IsNullOrWhiteSpace(raw)) return false;
        return SqlText.References(raw).Any(name => SqlText.IsUnsetOrAll(name, parameters, types, optional));
    }

    private static bool TryLiteral(string raw, string columnType,
        IReadOnlyDictionary<string, string>? parameters, IReadOnlyDictionary<string, string>? types,
        IReadOnlySet<string>? optional, out string literal)
    {
        literal = "";
        if (ReferencesMissing(raw, parameters, types, optional)) return false;
        var text = ValueFormatter.ApplyParams(raw, parameters).Trim();
        literal = Literal(text, columnType);
        return true;
    }

    private static bool TryTextValue(string raw, IReadOnlyDictionary<string, string>? parameters,
        IReadOnlyDictionary<string, string>? types, IReadOnlySet<string>? optional, out string value)
    {
        value = "";
        if (ReferencesMissing(raw, parameters, types, optional)) return false;
        value = ValueFormatter.ApplyParams(raw, parameters).Trim();
        return true;
    }

    private static bool TryValues(string raw, string columnType,
        IReadOnlyDictionary<string, string>? parameters, IReadOnlyDictionary<string, string>? types,
        IReadOnlySet<string>? optional, out List<string> values)
    {
        values = new List<string>();
        if (ReferencesMissing(raw, parameters, types, optional)) return false;
        var refs = SqlText.References(raw);
        string[] parts;
        if (refs.Count == 1 && raw.Trim().StartsWith("{{", StringComparison.Ordinal) &&
            parameters is not null && parameters.TryGetValue(refs[0], out var parameterValue) &&
            SqlText.IsMultiValue(parameterValue))
        {
            parts = SqlText.MultiValues(parameterValue).ToArray();
        }
        else
        {
            parts = ValueFormatter.ApplyParams(raw, parameters)
                .Split(new[] { ',', '，', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }
        foreach (var part in parts) values.Add(Literal(part, columnType));
        return true;
    }

    private static bool ReferencesMissing(string raw, IReadOnlyDictionary<string, string>? parameters,
        IReadOnlyDictionary<string, string>? types, IReadOnlySet<string>? optional)
    {
        foreach (var name in SqlText.References(raw))
        {
            if (parameters is not null && parameters.ContainsKey(name)) continue;
            if (SqlText.IsUnsetOrAll(name, parameters, types, optional)) continue;
            return true;
        }
        return false;
    }

    private static string Literal(string value, string columnType)
    {
        var text = (value ?? "").Trim();
        switch ((columnType ?? "").Trim().ToLowerInvariant())
        {
            case "number":
                return double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out var number)
                    ? number.ToString("R", CultureInfo.InvariantCulture)
                    : Quote(text);
            case "bool":
                return text.ToLowerInvariant() switch
                {
                    "true" or "1" or "y" or "yes" or "是" => "TRUE",
                    "false" or "0" or "n" or "no" or "否" or "" => "FALSE",
                    _ => Quote(text)
                };
            case "date":
            case "datetime":
            case "timestamp":
                if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    return "'" + date.ToString(text.Contains(':') ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd",
                        CultureInfo.InvariantCulture) + "'";
                return Quote(text);
            default:
                return Quote(text);
        }
    }

    private static string Quote(string text) => "'" + (text ?? "").Replace("'", "''") + "'";
}
