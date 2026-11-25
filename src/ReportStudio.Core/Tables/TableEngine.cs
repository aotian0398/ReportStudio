using System.Globalization;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Rendering;
using ReportStudio.Storage;
using ReportStudio.Tenancy;

namespace ReportStudio.Tables;

/// <summary>
/// Builds the data behind a table tag. A <see cref="TableDefinition"/> is one of:
/// a filtered detail list, a grouped aggregation over one or more joined datasources,
/// or hand-written SQL. Expression columns are computed per row in C#.
/// </summary>
public sealed class TableEngine
{
    private readonly ReportStore _store;
    private readonly XlsxService _xlsx;

    public TableEngine(ReportStore store, XlsxService xlsx)
    {
        _store = store;
        _xlsx = xlsx;
    }

    private sealed record LoadedSource(string Alias, DataSourceDefinition Source, TableData Table);

    /// <summary>One snapshot table aligned onto the current result by a key column.</summary>
    private sealed class CompareSource
    {
        public SnapshotTable Table { get; init; } = new();
        public string KeyField { get; init; } = "";
        public int[] SnapshotColumnIndexes { get; init; } = Array.Empty<int>();
        public int[] TargetIndexes { get; init; } = Array.Empty<int>();
    }

    public TableData Build(string tableId, DuckDbSession db, IReadOnlyDictionary<string, string>? parameters,
        SnapshotContext? snapshots = null)
    {
        var definition = _store.Tables.FirstOrDefault(t =>
                             string.Equals(t.Id, tableId, StringComparison.OrdinalIgnoreCase) ||
                             string.Equals(t.Name, tableId, StringComparison.OrdinalIgnoreCase))
                         ?? throw new KeyNotFoundException($"表格不存在：{tableId}");
        return Build(definition, db, parameters, snapshots);
    }

    public TableData Build(TableDefinition definition, DuckDbSession db, IReadOnlyDictionary<string, string>? parameters,
        SnapshotContext? snapshots = null)
    {
        var result = definition.IsSql
            ? BuildSql(definition, db, parameters, snapshots)
            : BuildStructured(definition, db, parameters, snapshots);
        ApplyDefaultNumberFormat(result, definition);
        return result;
    }

    /// <summary>Table-level default format fills numeric columns that do not set their own.</summary>
    private static void ApplyDefaultNumberFormat(TableData result, TableDefinition definition)
    {
        if (string.IsNullOrWhiteSpace(definition.NumberFormat)) return;
        foreach (var column in result.Columns)
        {
            if (string.Equals(column.Type, "Number", StringComparison.OrdinalIgnoreCase) &&
                string.IsNullOrWhiteSpace(column.Format))
                column.Format = definition.NumberFormat!.Trim();
        }
    }

    // ---------------------------------------------------------------- hand-written SQL

    private TableData BuildSql(TableDefinition definition, DuckDbSession db, IReadOnlyDictionary<string, string>? parameters,
        SnapshotContext? snapshots)
    {
        var ids = (definition.SourceIds ?? new List<string>())
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (ids.Count == 0 && !string.IsNullOrWhiteSpace(definition.SourceId)) ids.Add(definition.SourceId);
        if (ids.Count == 0)
            throw new InvalidOperationException($"表格「{definition.Name}」的 SQL 需要选择至少一个数据源。");
        foreach (var id in ids) Load(RequireSource(id, definition.Name), db);

        var sql = SqlText.Substitute(SqlGuard.Validate(definition.Sql, $"表格「{definition.Name}」"), parameters);
        var compareRequested = HasCompare(definition);

        var outer = $"SELECT * FROM ({sql}) AS q";
        if (!compareRequested)
        {
            if (!string.IsNullOrWhiteSpace(definition.OrderBy))
                outer += $" ORDER BY {DuckDbSession.Q(definition.OrderBy.Trim())} {(definition.Descending ? "DESC" : "ASC")}";
            if (definition.Limit is > 0) outer += $" LIMIT {definition.Limit.Value}";
        }

        var (columns, rows) = db.Table(outer);
        var result = new TableData { Name = definition.Name };

        var overrides = (definition.Columns ?? new List<TableColumn>())
            .Where(c => !string.IsNullOrWhiteSpace(c.Name))
            .GroupBy(c => c.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

        // Hide the internal source-order column when the user writes SELECT *.
        var exposed = new List<(QueryColumn Column, int Index)>();
        for (var i = 0; i < columns.Count; i++)
        {
            if (string.Equals(columns[i].Name, DuckDbSession.RowColumn, StringComparison.OrdinalIgnoreCase)) continue;
            exposed.Add((columns[i], i));
        }

        foreach (var (column, _) in exposed)
        {
            overrides.TryGetValue(column.Name, out var configured);
            result.Columns.Add(new ColumnInfo
            {
                Name = column.Name,
                Type = column.Type,
                Format = configured?.Format
            });
        }

        foreach (var raw in rows)
        {
            var row = new object?[result.Columns.Count];
            for (var i = 0; i < exposed.Count; i++)
            {
                var sourceIndex = exposed[i].Index;
                row[i] = ConvertValue(sourceIndex < raw.Length ? raw[sourceIndex] : null, result.Columns[i].Type);
            }
            result.Rows.Add(row);
        }

        if (compareRequested)
        {
            var sources = AppendCompareColumns(result, definition, snapshots, out _);
            if (sources.Count > 0) ApplyCompareRows(result, sources, definition.CompareAppendMissing);

            var orderIndex = ResolveOrder(definition, result);
            if (orderIndex >= 0) SortInMemory(result, orderIndex, definition.Descending);
            TrimToLimit(result, definition.Limit);
        }

        if (result.Rows.Count == 0)
            result.Warnings.Add($"表格「{definition.Name}」没有匹配的数据行。");
        return result;
    }

    // ---------------------------------------------------------------- structured

    private TableData BuildStructured(TableDefinition definition, DuckDbSession db, IReadOnlyDictionary<string, string>? parameters,
        SnapshotContext? snapshots)
    {
        var scope = LoadScope(definition, db);
        var columns = definition.Columns ?? new List<TableColumn>();
        if (columns.Count == 0)
            throw new InvalidOperationException($"表格「{definition.Name}」没有配置列。");

        var result = new TableData { Name = definition.Name };
        var select = new List<string>();
        var args = new List<object?>();
        var expressionIndexes = new List<int>();
        var sqlIndexes = new List<int>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (definition.IsGrouped)
        {
            var groupExpression = definition.GroupBy!.Trim();
            var (groupSql, _, _) = ResolveField(scope, groupExpression);
            var groupName = groupExpression[(groupExpression.LastIndexOf('.') + 1)..].Trim();
            if (!seen.Add(groupName))
                throw new InvalidOperationException($"分组字段「{groupName}」与列名重复，请修改列名。");
            sqlIndexes.Add(result.Columns.Count);
            result.Columns.Add(new ColumnInfo { Name = groupName, Type = "Text" });
            select.Add($"CAST({groupSql} AS VARCHAR) AS {DuckDbSession.Q(groupName)}");
        }

        foreach (var column in columns)
        {
            var name = (column.Name ?? "").Trim();
            if (name.Length == 0)
                throw new InvalidOperationException($"表格「{definition.Name}」中有列未填写列名。");
            if (!seen.Add(name))
                throw new InvalidOperationException($"表格列名重复：{name}");

            var index = result.Columns.Count;
            if (column.IsExpression) AddExpressionColumn(result, name, column, expressionIndexes);
            else if (column.IsAgg) AddAggColumn(result, select, args, scope, definition, name, column, parameters);
            else AddFieldColumn(result, select, scope, definition, name, column);

            if (!column.IsExpression) sqlIndexes.Add(index);
        }

        if (select.Count == 0)
            throw new InvalidOperationException($"表格「{definition.Name}」至少需要一个明细列或聚合列。");

        // Snapshot columns are appended before ordering and expressions, so both can reference them.
        var compareSources = AppendCompareColumns(result, definition, snapshots, out var compareIndexes);

        var (where, whereArgs) = FilterBuilder.Build(definition.Filters ?? new List<FilterDefinition>(),
            field => ResolveField(scope, field), parameters);
        args.AddRange(whereArgs);

        var orderIndex = ResolveOrder(definition, result);
        var orderInMemory = orderIndex >= 0 &&
                            (expressionIndexes.Contains(orderIndex) || compareIndexes.Contains(orderIndex));
        var limitInSql = !orderInMemory && compareSources.Count == 0;

        var sql = $"SELECT {string.Join(", ", select)} FROM {FromClause(scope, definition)} {where} " +
                  $"{GroupClause(definition, scope)} {OrderClause(definition, result, orderIndex, orderInMemory, scope)}";
        if (limitInSql && definition.Limit is > 0) sql += $" LIMIT {definition.Limit.Value}";

        foreach (var raw in db.Query(sql.Trim(), args.ToArray()))
        {
            var row = new object?[result.Columns.Count];
            for (var i = 0; i < sqlIndexes.Count && i < raw.Length; i++)
            {
                var target = sqlIndexes[i];
                row[target] = ConvertValue(raw[i], result.Columns[target].Type);
            }
            result.Rows.Add(row);
        }

        if (compareSources.Count > 0)
            ApplyCompareRows(result, compareSources, definition.CompareAppendMissing);

        foreach (var index in expressionIndexes)
        {
            var column = columns.First(c => string.Equals(c.Name?.Trim(), result.Columns[index].Name, StringComparison.OrdinalIgnoreCase));
            FillExpression(result, index, column, expressionIndexes);
        }

        if (orderInMemory) SortInMemory(result, orderIndex, definition.Descending);
        if (!limitInSql) TrimToLimit(result, definition.Limit);

        if (result.Rows.Count == 0)
            result.Warnings.Add($"表格「{definition.Name}」没有匹配的数据行。");
        return result;
    }

    // ---------------------------------------------------------------- snapshot comparison

    private static bool HasCompare(TableDefinition definition)
    {
        var mode = (definition.CompareMode ?? "").Trim().ToLowerInvariant();
        return mode is "prev" or "yoy" or "both";
    }

    /// <summary>
    /// Appends "&lt;column&gt;_上期" / "_同比" columns from the previous snapshots.
    /// Rows are aligned later by the key column; only columns are added here.
    /// </summary>
    private static List<CompareSource> AppendCompareColumns(TableData result, TableDefinition definition,
        SnapshotContext? snapshots, out HashSet<int> addedIndexes)
    {
        var sources = new List<CompareSource>();
        var added = new HashSet<int>();
        addedIndexes = added;
        if (snapshots is null || !HasCompare(definition)) return sources;

        var mode = definition.CompareMode!.Trim().ToLowerInvariant();
        var keyField = (definition.CompareKey ?? "").Trim();
        if (keyField.Length == 0 && definition.IsGrouped)
            keyField = Leaf(definition.GroupBy!);
        if (keyField.Length == 0)
        {
            result.Warnings.Add($"表格「{definition.Name}」启用了快照对比，但没有指定对齐键。");
            return sources;
        }
        if (result.IndexOf(keyField) < 0)
        {
            result.Warnings.Add($"表格「{definition.Name}」的快照对齐键「{keyField}」不是表格列。");
            return sources;
        }

        void Add(ReportSnapshot? snapshot, string suffix, string label)
        {
            if (snapshot is null)
            {
                result.Warnings.Add($"表格「{definition.Name}」未找到{label}快照，对比列留空。");
                return;
            }
            if (!snapshot.Tables.TryGetValue(definition.Id, out var table) || table.Columns.Count == 0)
            {
                result.Warnings.Add($"表格「{definition.Name}」在{label}快照 {snapshot.Period.Key} 中没有数据。");
                return;
            }

            var previousKey = table.IndexOf(keyField);
            if (previousKey < 0)
            {
                result.Warnings.Add($"表格「{definition.Name}」的{label}快照中没有对齐键「{keyField}」。");
                return;
            }

            var snapshotIndexes = new List<int>();
            var targetIndexes = new List<int>();
            for (var i = 0; i < table.Columns.Count; i++)
            {
                if (i == previousKey) continue;
                var source = table.Columns[i];
                var name = (source.Name ?? "") + suffix;
                if (result.IndexOf(name) >= 0)
                {
                    result.Warnings.Add($"对比列「{name}」与已有列重名，已跳过。");
                    continue;
                }
                var target = result.Columns.Count;
                result.Columns.Add(new ColumnInfo { Name = name, Type = source.Type, Format = source.Format });
                added.Add(target);
                snapshotIndexes.Add(i);
                targetIndexes.Add(target);
            }

            if (targetIndexes.Count == 0) return;
            sources.Add(new CompareSource
            {
                Table = table,
                KeyField = keyField,
                SnapshotColumnIndexes = snapshotIndexes.ToArray(),
                TargetIndexes = targetIndexes.ToArray()
            });
        }

        if (mode is "prev" or "both")
            Add(snapshots.Previous, Suffix(definition.CompareSuffix, "_上期"), "上一期");
        if (mode is "yoy" or "both")
            Add(snapshots.LastYear, Suffix(definition.CompareYoySuffix, "_同比"), "去年同期");

        return sources;
    }

    private static string Suffix(string? configured, string fallback) =>
        string.IsNullOrWhiteSpace(configured) ? fallback : configured.Trim();

    private static string Leaf(string field)
    {
        var text = field.Trim();
        var dot = text.LastIndexOf('.');
        return dot >= 0 ? text[(dot + 1)..].Trim() : text;
    }

    private static void ApplyCompareRows(TableData result, List<CompareSource> sources, bool appendMissing)
    {
        var keyIndex = result.IndexOf(sources[0].KeyField);
        if (keyIndex < 0) return;

        foreach (var source in sources)
        {
            var previousKey = source.Table.IndexOf(source.KeyField);
            if (previousKey < 0) continue;

            var lookup = new Dictionary<string, object?[]>(StringComparer.OrdinalIgnoreCase);
            var duplicates = 0;
            foreach (var previousRow in source.Table.Rows)
            {
                var key = KeyOf(previousRow.Length > previousKey ? previousRow[previousKey] : null);
                if (key is null) continue;
                if (!lookup.TryAdd(key, previousRow)) duplicates++;
            }
            if (duplicates > 0)
                result.Warnings.Add($"{source.KeyField} 在对比快照中有 {duplicates} 行重复，已取第一行。");

            var matched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var r = 0; r < result.Rows.Count; r++)
            {
                var row = result.Rows[r];
                var key = KeyOf(row.Length > keyIndex ? row[keyIndex] : null);
                if (key is null || !lookup.TryGetValue(key, out var previous)) continue;
                matched.Add(key);
                FillFromPrevious(result, row, previous, source);
            }

            if (!appendMissing) continue;

            var appended = new List<object?[]>();
            foreach (var (key, previous) in lookup)
            {
                if (matched.Contains(key)) continue;
                var row = new object?[result.Columns.Count];
                row[keyIndex] = previous.Length > previousKey ? previous[previousKey] : key;
                FillFromPrevious(result, row, previous, source);
                appended.Add(row);
            }
            result.Rows.AddRange(appended);
        }
    }

    private static void FillFromPrevious(TableData result, object?[] row, object?[] previous, CompareSource source)
    {
        for (var i = 0; i < source.TargetIndexes.Length; i++)
        {
            var snapshotIndex = source.SnapshotColumnIndexes[i];
            var target = source.TargetIndexes[i];
            var value = snapshotIndex < previous.Length ? previous[snapshotIndex] : null;
            row[target] = ConvertValue(value, result.Columns[target].Type);
        }
    }

    private static string? KeyOf(object? value) => value switch
    {
        null => null,
        DateTime date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        DateOnly date => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        double number => number.ToString("R", CultureInfo.InvariantCulture),
        float number => number.ToString("R", CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim()
    };

    // ---------------------------------------------------------------- scope (joins)

    private List<LoadedSource> LoadScope(TableDefinition definition, DuckDbSession db)
    {
        var baseSource = RequireSource(definition.SourceId, definition.Name);
        var scope = new List<LoadedSource> { new(baseSource.Id, baseSource, Load(baseSource, db)) };

        foreach (var join in definition.Joins ?? new List<TableJoin>())
        {
            if (string.IsNullOrWhiteSpace(join.SourceId)) continue;
            var source = RequireSource(join.SourceId, definition.Name);
            var alias = string.IsNullOrWhiteSpace(join.Alias) ? source.Id : join.Alias.Trim();
            if (scope.Any(s => string.Equals(s.Alias, alias, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"关联数据源的别名重复：{alias}");
            scope.Add(new LoadedSource(alias, source, Load(source, db)));
        }
        return scope;
    }

    private string FromClause(List<LoadedSource> scope, TableDefinition definition)
    {
        var sql = $"{DuckDbSession.Q(scope[0].Source.Id)} AS {DuckDbSession.Q(scope[0].Alias)}";
        var joins = definition.Joins ?? new List<TableJoin>();
        for (var i = 1; i < scope.Count; i++)
        {
            var join = joins[i - 1];
            var on = join.On
                .Where(pair => !string.IsNullOrWhiteSpace(pair.Left) && !string.IsNullOrWhiteSpace(pair.Right))
                .Select(pair => $"{ResolveField(scope, pair.Left).Sql} = {ResolveField(scope, pair.Right).Sql}")
                .ToList();
            if (on.Count == 0)
                throw new InvalidOperationException($"关联「{scope[i].Alias}」需要至少一个关联条件。");

            var type = (join.Type ?? "inner").Trim().ToLowerInvariant() switch
            {
                "left" or "leftouter" => "LEFT JOIN",
                "right" or "rightouter" => "RIGHT JOIN",
                "full" or "fullouter" => "FULL OUTER JOIN",
                "inner" or "" => "INNER JOIN",
                _ => throw new InvalidOperationException($"不支持的关联方式：{join.Type}")
            };
            sql += $" {type} {DuckDbSession.Q(scope[i].Source.Id)} AS {DuckDbSession.Q(scope[i].Alias)} ON {string.Join(" AND ", on)}";
        }
        return sql;
    }

    private static (string Sql, string Type, object? Sample) ResolveField(List<LoadedSource> scope, string rawField)
    {
        var field = (rawField ?? "").Trim();
        if (field.Length == 0) throw new InvalidOperationException("字段名不能为空。");

        var dot = field.IndexOf('.');
        if (dot > 0)
        {
            var alias = field[..dot].Trim();
            var name = field[(dot + 1)..].Trim();
            var source = scope.FirstOrDefault(s => string.Equals(s.Alias, alias, StringComparison.OrdinalIgnoreCase))
                         ?? throw new InvalidOperationException(
                             $"未知的数据源别名：{alias}（可用：{string.Join("、", scope.Select(s => s.Alias))}）");
            return ResolveInSource(source, name);
        }

        var matches = scope.Select(s => new { Source = s, Index = s.Table.IndexOf(field) })
            .Where(m => m.Index >= 0)
            .ToList();
        if (matches.Count == 0) throw new InvalidOperationException($"不存在字段「{field}」。");
        if (matches.Count > 1)
            throw new InvalidOperationException(
                $"字段「{field}」在多个数据源中都存在，请写成 别名.字段（可用别名：{string.Join("、", matches.Select(m => m.Source.Alias))}）。");
        return ResolveInSource(matches[0].Source, field);
    }

    private static (string Sql, string Type, object? Sample) ResolveInSource(LoadedSource source, string field)
    {
        var index = source.Table.IndexOf(field);
        if (index < 0)
            throw new InvalidOperationException($"数据源「{source.Source.Name}」中不存在字段「{field}」。");
        var column = source.Table.Columns[index];
        return ($"{DuckDbSession.Q(source.Alias)}.{DuckDbSession.Q(column.Name)}", column.Type,
            FirstValue(source.Table, index));
    }

    // ---------------------------------------------------------------- columns

    private static void AddExpressionColumn(TableData result, string name, TableColumn column, List<int> expressionIndexes)
    {
        if (string.IsNullOrWhiteSpace(column.Expression))
            throw new InvalidOperationException($"列「{name}」是表达式列，但没有填写表达式。");
        expressionIndexes.Add(result.Columns.Count);
        result.Columns.Add(new ColumnInfo { Name = name, Type = "Number", Format = column.Format });
    }

    private static void AddAggColumn(TableData result, List<string> select, List<object?> args,
        List<LoadedSource> scope, TableDefinition definition, string name, TableColumn column,
        IReadOnlyDictionary<string, string>? parameters)
    {
        if (!definition.IsGrouped)
            throw new InvalidOperationException($"列「{name}」使用了聚合方式，但表格没有配置分组字段；明细表请使用明细列。");

        var agg = (column.Agg ?? "sum").Trim();
        var field = column.Field?.Trim();
        var isCount = agg.Equals("count", StringComparison.OrdinalIgnoreCase);
        if (!isCount && string.IsNullOrWhiteSpace(field))
            throw new InvalidOperationException($"聚合列「{name}」需要指定字段。");

        var type = "Number";
        if (!string.IsNullOrWhiteSpace(field))
        {
            var (_, fieldType, _) = ResolveField(scope, field);
            type = AggType(agg, fieldType);
        }

        var (condition, conditionArgs) = FilterBuilder.Condition(column.Filters ?? new List<FilterDefinition>(),
            f => ResolveField(scope, f), parameters);

        var fieldSql = string.IsNullOrWhiteSpace(field) ? null : ResolveField(scope, field).Sql;
        var rowOrder = $"{DuckDbSession.Q(scope[0].Alias)}.{DuckDbSession.Q(DuckDbSession.RowColumn)}";
        select.Add($"{AggSql(agg, fieldSql, condition.Length == 0 ? null : condition, rowOrder)} AS {DuckDbSession.Q(name)}");
        args.AddRange(conditionArgs);
        result.Columns.Add(new ColumnInfo { Name = name, Type = type, Format = column.Format });
    }

    private static void AddFieldColumn(TableData result, List<string> select,
        List<LoadedSource> scope, TableDefinition definition, string name, TableColumn column)
    {
        if (definition.IsGrouped)
            throw new InvalidOperationException($"分组汇总表的列「{name}」需要使用聚合方式；明细列只用于明细表。");

        var field = column.Field?.Trim();
        if (string.IsNullOrWhiteSpace(field))
            throw new InvalidOperationException($"列「{name}」需要指定字段。");

        var (sql, type, _) = ResolveField(scope, field);
        select.Add($"{sql} AS {DuckDbSession.Q(name)}");
        result.Columns.Add(new ColumnInfo { Name = name, Type = type, Format = column.Format });
    }

    private static string AggSql(string agg, string? fieldSql, string? filterCondition, string rowOrder)
    {
        var fn = agg.ToLowerInvariant();
        var core = fn switch
        {
            "sum" => $"SUM(CAST({fieldSql} AS DOUBLE))",
            "count" => fieldSql is null ? "COUNT(*)" : $"COUNT({fieldSql})",
            "countdistinct" => $"COUNT(DISTINCT {fieldSql})",
            "avg" => $"AVG(CAST({fieldSql} AS DOUBLE))",
            "min" => $"MIN({fieldSql})",
            "max" => $"MAX({fieldSql})",
            "concat" => $"string_agg(CAST({fieldSql} AS VARCHAR), '、' ORDER BY {rowOrder})",
            "concatdistinct" => $"string_agg(DISTINCT CAST({fieldSql} AS VARCHAR), '、')",
            "first" => $"arg_min({fieldSql}, {rowOrder})",
            "last" => $"arg_max({fieldSql}, {rowOrder})",
            _ => throw new InvalidOperationException($"不支持的聚合方式：{agg}")
        };
        if (!string.IsNullOrEmpty(filterCondition)) core += $" FILTER (WHERE {filterCondition})";
        return fn switch
        {
            "sum" or "avg" => $"COALESCE({core}, 0)",
            "concat" or "concatdistinct" => $"COALESCE({core}, '')",
            _ => core
        };
    }

    private static string AggType(string agg, string fieldType) => agg.ToLowerInvariant() switch
    {
        "concat" or "concatdistinct" => "Text",
        "count" or "countdistinct" or "sum" or "avg" => "Number",
        _ => fieldType
    };

    // ---------------------------------------------------------------- expressions

    private static void FillExpression(TableData result, int index, TableColumn column, List<int> expressionIndexes)
    {
        var expression = column.Expression!;
        var indexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < result.Columns.Count; i++) indexByName[result.Columns[i].Name] = i;

        foreach (var reference in ExpressionEvaluator.References(expression))
        {
            if (!indexByName.TryGetValue(reference, out var refIndex))
                throw new InvalidOperationException($"列「{column.Name}」的表达式引用了不存在的列：{reference}");
            if (refIndex > index && expressionIndexes.Contains(refIndex))
                throw new InvalidOperationException($"列「{column.Name}」只能引用它前面的表达式列：{reference}");
        }

        foreach (var row in result.Rows)
        {
            var evalResult = ExpressionEvaluator.Evaluate(expression, key =>
            {
                var cell = row[indexByName[key]];
                if (cell is null) return 0d;
                if (cell is double d) return d;
                if (cell is long l) return l;
                return double.TryParse(Convert.ToString(cell, CultureInfo.InvariantCulture), NumberStyles.Any,
                    CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : throw new InvalidOperationException($"列「{column.Name}」的表达式引用了非数值列：{key}");
            });
            if (evalResult is string s && double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var sv))
                row[index] = sv;
            else if (evalResult is string)
                throw new InvalidOperationException($"列「{column.Name}」的表达式结果必须是数值。");
            else
                row[index] = Convert.ToDouble(evalResult, CultureInfo.InvariantCulture);
        }
    }

    // ---------------------------------------------------------------- ordering

    private static string GroupClause(TableDefinition definition, List<LoadedSource> scope) =>
        definition.IsGrouped ? $"GROUP BY {ResolveField(scope, definition.GroupBy!.Trim()).Sql}" : "";

    private static int ResolveOrder(TableDefinition definition, TableData result)
    {
        var orderBy = definition.OrderBy?.Trim();
        if (string.IsNullOrWhiteSpace(orderBy)) return -1;
        var index = result.IndexOf(orderBy);
        if (index < 0)
            throw new InvalidOperationException($"排序列不存在：{orderBy}（可选：{string.Join("、", result.Columns.Select(c => c.Name))}）");
        return index;
    }

    private static string OrderClause(TableDefinition definition, TableData result, int orderIndex,
        bool orderInMemory, List<LoadedSource> scope)
    {
        var direction = definition.Descending ? "DESC" : "ASC";
        if (orderIndex >= 0 && !orderInMemory)
            return $"ORDER BY {DuckDbSession.Q(result.Columns[orderIndex].Name)} {direction}";
        if (definition.IsGrouped)
            return $"ORDER BY {DuckDbSession.Q(result.Columns[0].Name)} ASC";
        // Keep source order as the tie-breaker; qualify it because every joined table has __row.
        return $"ORDER BY {DuckDbSession.Q(scope[0].Alias)}.{DuckDbSession.Q(DuckDbSession.RowColumn)} ASC";
    }

    private static void SortInMemory(TableData result, int orderIndex, bool descending)
    {
        if (orderIndex < 0) return;
        var direction = descending ? -1 : 1;
        result.Rows.Sort((a, b) => direction * Compare(a[orderIndex], b[orderIndex]));
    }

    private static void TrimToLimit(TableData result, int? limit)
    {
        if (limit is not > 0) return;
        if (result.Rows.Count > limit.Value)
            result.Rows.RemoveRange(limit.Value, result.Rows.Count - limit.Value);
    }

    private static int Compare(object? a, object? b)
    {
        if (a is null && b is null) return 0;
        if (a is null) return -1;
        if (b is null) return 1;
        if (a is double da && b is double db) return da.CompareTo(db);
        return string.Compare(Convert.ToString(a, CultureInfo.InvariantCulture),
            Convert.ToString(b, CultureInfo.InvariantCulture), StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- helpers

    private DataSourceDefinition RequireSource(string id, string owner) =>
        _store.DataSources.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? throw new InvalidOperationException($"表格「{owner}」的数据源不存在：{id}");

    private TableData Load(DataSourceDefinition source, DuckDbSession db)
    {
        var table = _xlsx.Read(source);
        db.EnsureTable(source.Id, table);
        return table;
    }

    private static object? FirstValue(TableData table, int column)
    {
        foreach (var row in table.Rows)
            if (row[column] is not null) return row[column];
        return null;
    }

    private static object? ConvertValue(object? value, string type)
    {
        if (value is null || value is DBNull) return null;
        try
        {
            return type switch
            {
                "Number" => Convert.ToDouble(value, CultureInfo.InvariantCulture),
                "Date" => value switch
                {
                    DateTime dt => dt,
                    DateOnly date => date.ToDateTime(TimeOnly.MinValue),
                    _ => Convert.ToDateTime(value, CultureInfo.InvariantCulture)
                },
                "Bool" => Convert.ToBoolean(value, CultureInfo.InvariantCulture),
                _ => Convert.ToString(value, CultureInfo.InvariantCulture)
            };
        }
        catch
        {
            return type == "Text" ? Convert.ToString(value, CultureInfo.InvariantCulture) : null;
        }
    }
}
