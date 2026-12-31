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

    /// <summary>
    /// A source materialised inside the DuckDB session: <paramref name="SqlName"/> is the table
    /// (or view) name SQL refers to, <paramref name="Display"/> is what errors call it.
    /// </summary>
    private sealed record LoadedSource(string Alias, string SqlName, string Display, TableData Table);

    /// <summary>A join source resolved to either a datasource or another table definition.</summary>
    private sealed record ResolvedSource(string Kind, string Id, string Display,
        DataSourceDefinition? DataSource, TableDefinition? Table, string Owner);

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
        SnapshotContext? snapshots = null, HashSet<string>? tablePath = null)
    {
        parameters = _store.EffectiveParameters(definition.Project, parameters);
        var path = tablePath ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!path.Add(definition.Id))
            throw new InvalidOperationException(
                $"表格存在循环引用：{string.Join(" → ", path)} → {definition.Id}");

        try
        {
            IReadOnlyDictionary<string, double>? hiddenTotals = null;
            var result = definition.IsSql
                ? BuildSql(definition, db, parameters, snapshots)
                : BuildStructured(definition, db, parameters, snapshots, path, out hiddenTotals);
            ApplyDefaultNumberFormat(result, definition);
            ApplySummaryRow(result, definition, db, hiddenTotals);
            PinDetectedTotalRows(result);
            return result;
        }
        finally
        {
            path.Remove(definition.Id);
        }
    }

    private static readonly string[] DetectedTotalLabels =
    {
        "合计", "总计", "小计", "total", "grandtotal", "subtotal"
    };

    /// <summary>
    /// Some SQL tables build their totals row themselves (for example with GROUPING SETS and a
    /// label such as 合计) instead of configuring <see cref="TableDefinition.SummaryRow"/>. Those
    /// rows are ordinary query rows, so a plain ORDER BY or an unordered query can move them into
    /// the middle (and an unordered query can move them again on every refresh). Detect the last
    /// such row and pin it to the bottom as a summary row, so every consumer (preview, dashboard
    /// cards, exports and pagination) sees a stable totals row.
    /// </summary>
    private static void PinDetectedTotalRows(TableData result)
    {
        if (result.SummaryRowIndex >= 0 || result.Rows.Count <= 1) return;
        var match = -1;
        for (var i = 0; i < result.Rows.Count; i++)
        {
            if (LooksLikeDetectedTotal(result.Rows[i])) match = i;
        }
        if (match < 0) return;
        if (match != result.Rows.Count - 1)
        {
            var row = result.Rows[match];
            result.Rows.RemoveAt(match);
            result.Rows.Add(row);
        }
        result.SummaryRowIndex = result.Rows.Count - 1;
        result.SummaryRowBold = true;
    }

    private static bool LooksLikeDetectedTotal(object?[] row)
    {
        // Look only at the leading cells so a data value named 合计 elsewhere is unlikely to match.
        foreach (var cell in row.Take(4))
        {
            if (cell is not string text) continue;
            var normalized = new string(text.Where(ch => !char.IsWhiteSpace(ch)).ToArray()).ToLowerInvariant();
            if (normalized.Length == 0) continue;
            if (DetectedTotalLabels.Any(label => label.Equals(normalized, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    /// <summary>
    /// Returns the rows shown in a capped preview / dashboard table card while keeping the
    /// configured totals row pinned to its top / bottom position. The totals row never counts
    /// against <paramref name="maxRows"/> and is never sorted or dropped by a row cap.
    /// </summary>
    public static (List<object?[]> Rows, int SummaryRowIndex) TakeRowsPreservingSummary(
        TabularTable table, int maxRows, int startRow = 1)
    {
        var limit = Math.Max(0, maxRows);
        var startIndex = Math.Max(0, startRow - 1);
        var rows = new List<object?[]>();
        var summary = table.SummaryRowIndex;
        var hasSummary = summary >= 0 && summary < table.RowCount;
        if (hasSummary && summary == 0) rows.Add(table.GetRow(summary));

        var dataIndex = 0;
        var taken = 0;
        for (var i = 0; i < table.RowCount && taken < limit; i++)
        {
            if (i == summary) continue;
            if (dataIndex++ < startIndex) continue;
            rows.Add(table.GetRow(i));
            taken++;
        }

        var displaySummary = -1;
        if (hasSummary)
        {
            if (summary == 0)
            {
                displaySummary = 0;
            }
            else
            {
                displaySummary = rows.Count;
                rows.Add(table.GetRow(summary));
            }
        }
        return (rows, displaySummary);
    }

    public static (List<object?[]> Rows, int SummaryRowIndex) TakeRowsPreservingSummary(
        TableData table, int maxRows, int startRow = 1)
    {
        var limit = Math.Max(0, maxRows);
        var startIndex = Math.Max(0, startRow - 1);
        var rows = new List<object?[]>();
        var summary = table.SummaryRowIndex;
        var hasSummary = summary >= 0 && summary < table.Rows.Count;
        if (hasSummary && summary == 0) rows.Add(table.Rows[summary]);

        var dataIndex = 0;
        var taken = 0;
        for (var i = 0; i < table.Rows.Count && taken < limit; i++)
        {
            if (i == summary) continue;
            if (dataIndex++ < startIndex) continue;
            rows.Add(table.Rows[i]);
            taken++;
        }

        var displaySummary = -1;
        if (hasSummary)
        {
            if (summary == 0)
            {
                displaySummary = 0;
            }
            else
            {
                displaySummary = rows.Count;
                rows.Add(table.Rows[summary]);
            }
        }
        return (rows, displaySummary);
    }

    /// <summary>
    /// Adds the configured totals row. It is inserted after ordering and limiting — so it never
    /// competes with a data row for a slot — and its cells are aggregated in DuckDB over the
    /// finished result (which is exactly what grouped tables need for a grand total).
    /// </summary>
    private static void ApplySummaryRow(TableData result, TableDefinition definition, DuckDbSession db,
        IReadOnlyDictionary<string, double>? hiddenTotals = null)
    {
        var summary = definition.SummaryRow;
        if (summary is null || result.Columns.Count == 0 || result.Rows.Count == 0) return;

        var label = string.IsNullOrWhiteSpace(summary.Label) ? "合计" : summary.Label.Trim();
        var labelIndex = string.IsNullOrWhiteSpace(summary.LabelColumn)
            ? 0
            : result.IndexOf(summary.LabelColumn!);
        if (labelIndex < 0)
        {
            result.Warnings.Add($"汇总行：标签列「{summary.LabelColumn}」不存在，已使用第一列。");
            labelIndex = 0;
        }

        var configured = (summary.Columns ?? new List<SummaryColumn>())
            .Where(column => column is not null && !string.IsNullOrWhiteSpace(column.Name))
            .ToList();
        var cells = new object?[result.Columns.Count];
        cells[labelIndex] = label;

        // Expression columns are not summed: the same expression is re-evaluated over the column
        // totals (合格率 = 合格数合计 / 总数合计), which is what a totals row must show.
        var expressionColumns = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in definition.Columns ?? new List<TableColumn>())
        {
            if (column?.IsExpression == true && !string.IsNullOrWhiteSpace(column.Name) &&
                !string.IsNullOrWhiteSpace(column.Expression))
                expressionColumns[column.Name.Trim()] = column.Expression!.Trim();
        }

        var literals = new List<(int Index, string Text)>();
        var configuredSql = new Dictionary<int, (string Sql, string Column)>();
        var blank = new HashSet<int>();

        foreach (var config in configured)
        {
            var name = config.Name.Trim();
            var index = result.IndexOf(name);
            if (index < 0)
            {
                result.Warnings.Add($"汇总行：列「{name}」不在表格结果中，已忽略。");
                continue;
            }

            if (!string.IsNullOrWhiteSpace(config.Text))
            {
                literals.Add((index, config.Text!.Trim()));
                continue;
            }

            if (!string.IsNullOrWhiteSpace(config.Expression))
            {
                var expression = SqlGuard.ValidateExpression(config.Expression,
                    $"表格「{definition.Name}」汇总行列「{name}」");
                configuredSql[index] = (expression, name);
                continue;
            }

            var agg = (config.Agg ?? "").Trim().ToLowerInvariant();
            if (agg.Length == 0)
            {
                blank.Add(index);   // an empty agg means "leave this cell blank"
                continue;
            }
            configuredSql[index] = (SummaryAggregateSql(agg, result.Columns[index], definition.Name), name);
        }

        var numeric = Enumerable.Range(0, result.Columns.Count)
            .Where(index => string.Equals(result.Columns[index].Type, "Number", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var sums = new Dictionary<int, object?>();
        var configuredValues = new Dictionary<int, object?>();
        if (numeric.Count > 0 || configuredSql.Count > 0)
        {
            // A DuckDB session is shared by every table on a dashboard; a fixed name would make the
            // second table reuse the first table's columns and fail with a Binder Error.
            var summarySource = "__summary_src_" + Guid.NewGuid().ToString("N")[..8];
            db.EnsureTable(summarySource, result);
            var parts = new List<string>();
            foreach (var index in numeric)
                parts.Add($"SUM({DuckDbSession.Q(result.Columns[index].Name)}) AS s{index}");
            foreach (var (index, cell) in configuredSql)
                parts.Add($"{cell.Sql} AS c{index}");

            try
            {
                var (_, rows) = db.Table($"SELECT {string.Join(", ", parts)} FROM \"{summarySource}\"");
                if (rows.Count > 0)
                {
                    var row = rows[0];
                    for (var i = 0; i < numeric.Count; i++) sums[numeric[i]] = row[i];
                    var offset = numeric.Count;
                    foreach (var index in configuredSql.Keys)
                    {
                        configuredValues[index] = offset < row.Length ? row[offset] : null;
                        offset++;
                    }
                }
            }
            catch (Exception ex)
            {
                var targets = configuredSql.Values.Select(cell => cell.Column)
                    .Concat(expressionColumns.Keys)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
                if (targets.Count == 0)
                    targets = numeric.Select(index => result.Columns[index].Name).ToList();
                throw new InvalidOperationException(
                    $"表格「{definition.Name}」的汇总行计算失败（列：{string.Join("、", targets)}）：{DescribeError(ex)}",
                    ex);
            }
        }

        var memo = new Dictionary<int, double>();
        var visiting = new List<int>();

        // The value a column contributes to an expression: its configured total, else its SUM.
        double ColumnTotal(int index)
        {
            if (memo.TryGetValue(index, out var cached)) return cached;
            if (visiting.Contains(index))
            {
                var chain = string.Join(" → ", visiting.Select(item => result.Columns[item].Name)
                    .Append(result.Columns[index].Name));
                throw new InvalidOperationException($"列「{result.Columns[index].Name}」的表达式存在循环引用：{chain}");
            }
            visiting.Add(index);

            try
            {
                double value;
                if (expressionColumns.TryGetValue(result.Columns[index].Name, out var expression))
                {
                    var evaluated = ExpressionEvaluator.Evaluate(expression, name =>
                    {
                        if (hiddenTotals is not null && hiddenTotals.TryGetValue(name, out var hiddenTotal))
                            return hiddenTotal;
                        var target = result.IndexOf(name);
                        if (target < 0) target = result.IndexOf(Leaf(name));
                        if (target < 0)
                            throw new InvalidOperationException($"列「{name}」不在表格结果中");
                        return ColumnTotal(target);
                    });
                    value = Convert.ToDouble(evaluated, CultureInfo.InvariantCulture);
                }
                else if (configuredValues.TryGetValue(index, out var configuredValue) && configuredValue is not null)
                {
                    value = Convert.ToDouble(configuredValue, CultureInfo.InvariantCulture);
                }
                else if (sums.TryGetValue(index, out var sum) && sum is not null)
                {
                    value = Convert.ToDouble(sum, CultureInfo.InvariantCulture);
                }
                else
                {
                    throw new InvalidOperationException(
                        $"列「{result.Columns[index].Name}」不是数值列，不能参与汇总表达式");
                }

                memo[index] = value;
                return value;
            }
            finally
            {
                visiting.Remove(index);
            }
        }

        for (var c = 0; c < result.Columns.Count; c++)
        {
            if (c == labelIndex) continue;
            if (literals.Any(literal => literal.Index == c)) continue;

            if (configuredSql.TryGetValue(c, out var cell) && configuredValues.TryGetValue(c, out var value))
            {
                cells[c] = value;
                continue;
            }
            if (blank.Contains(c) || configuredSql.ContainsKey(c)) continue;

            if (expressionColumns.TryGetValue(result.Columns[c].Name, out var expression))
            {
                try
                {
                    cells[c] = ColumnTotal(c);
                }
                catch (Exception ex)
                {
                    result.Warnings.Add(
                        $"汇总行：列「{result.Columns[c].Name}」的表达式无法重算，已留空。" +
                        $"表达式：{expression}。错误：{DescribeError(ex)}");
                }
                continue;
            }

            if (sums.TryGetValue(c, out var total)) cells[c] = total;
        }

        foreach (var (index, text) in literals) cells[index] = text;

        var rowIndex = string.Equals((summary.Position ?? "").Trim(), "top", StringComparison.OrdinalIgnoreCase)
            ? 0
            : result.Rows.Count;
        result.Rows.Insert(rowIndex, cells);
        result.SummaryRowIndex = rowIndex;
        result.SummaryRowBold =
            !string.Equals((summary.Style ?? "").Trim(), "normal", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Full error chain (outer + inner exceptions) for previews and warnings.</summary>
    public static string DescribeError(Exception ex)
    {
        var parts = new List<string>();
        for (Exception? current = ex; current is not null; current = current.InnerException)
            parts.Add($"{current.GetType().Name}: {current.Message}");
        return string.Join(" ← ", parts);
    }

    private static string SummaryAggregateSql(string agg, ColumnInfo column, string tableName)
    {
        var q = DuckDbSession.Q(column.Name);
        return agg switch
        {
            "sum" => $"SUM(CAST({q} AS DOUBLE))",
            "avg" => $"AVG(CAST({q} AS DOUBLE))",
            "count" => $"COUNT({q})",
            "countdistinct" or "count_distinct" => $"COUNT(DISTINCT {q})",
            "min" => $"MIN({q})",
            "max" => $"MAX({q})",
            _ => throw new InvalidOperationException(
                $"表格「{tableName}」的汇总行不支持聚合方式：{agg}" +
                "（可用 sum / count / countDistinct / avg / min / max / 表达式 / 文本）")
        };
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
        foreach (var id in ids) Load(RequireSource(id, definition.Name), db, parameters);

        var sql = SqlText.Substitute(SqlGuard.Validate(definition.Sql, $"表格「{definition.Name}」"), parameters,
            _store.ParameterTypes(definition.Project));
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

    /// <summary>
    /// Columnar variant of <see cref="Build"/>. Simple direct-pushdown tables return columnar
    /// batches directly without a TableData conversion; more complex definitions are converted
    /// at this boundary until the remaining engine stages become columnar too.
    /// </summary>
    public ColumnarTable BuildColumnar(TableDefinition definition, DuckDbSession db,
        IReadOnlyDictionary<string, string>? parameters, SnapshotContext? snapshots = null)
    {
        parameters = _store.EffectiveParameters(definition.Project, parameters);
        if (!definition.IsSql && !IsTableKind(definition.SourceKind) && definition.SummaryRow is null &&
            string.IsNullOrWhiteSpace(definition.CompareMode) &&
            !(definition.Joins ?? new List<TableJoin>()).Any(join => join is not null && !string.IsNullOrWhiteSpace(join.SourceId)) &&
            !(definition.Columns ?? new List<TableColumn>()).Any(column => column is not null && column.IsExpression))
        {
            var source = _store.DataSources.FirstOrDefault(item =>
                string.Equals(item.Id, definition.SourceId, StringComparison.OrdinalIgnoreCase));
            // When a fresh DuckDB/Parquet extract already exists, serve the table from it instead
            // of going back to the source database (the regular path below prefers the cache).
            if (source is not null && source.IsDatabase &&
                _xlsx.TryGetFreshDatabaseExtract(source, parameters) is null)
            {
                var built = DatabaseTablePushdown.TryBuild(source, definition, parameters,
                    _store.ParameterTypes(source.Project), _store.OptionalParameterNames(source.Project),
                    _store.ParameterTypes(definition.Project), _store.OptionalParameterNames(definition.Project),
                    _xlsx.RowSecurityClauses(source));
                if (built is not null)
                {
                    var schema = built.Columns.Select(column =>
                    {
                        var format = column.Format;
                        if (string.IsNullOrWhiteSpace(format) &&
                            string.Equals(column.Type, "Number", StringComparison.OrdinalIgnoreCase) &&
                            !string.IsNullOrWhiteSpace(definition.NumberFormat))
                            format = definition.NumberFormat!.Trim();
                        return new ColumnInfo { Name = column.Name, Type = column.Type, Format = format };
                    }).ToList();
                    try
                    {
                        var columnar = _xlsx.QueryDatabaseColumnar(source, built.Sql, schema);
                        columnar.Name = definition.Name;
                        // The regular path pins query-produced totals rows (合计 / total ...).
                        // Preserve that behavior before exposing the columnar result.
                        if (HasDetectedTotalRow(columnar))
                        {
                            var table = columnar.ToTableData();
                            table.Name = definition.Name;
                            ApplyDefaultNumberFormat(table, definition);
                            PinDetectedTotalRows(table);
                            return ColumnarTable.FromTableData(table);
                        }
                        return columnar;
                    }
                    catch
                    {
                        // Fall through to the regular path for dialect / validation errors.
                    }
                }
            }
        }
        return ColumnarTable.FromTableData(Build(definition, db, parameters, snapshots));
    }

    private static bool HasDetectedTotalRow(ColumnarTable table)
    {
        foreach (var batch in table.Batches)
        {
            for (var r = 0; r < batch.RowCount; r++)
            {
                var columns = Math.Min(4, batch.Columns.Count);
                for (var c = 0; c < columns; c++)
                {
                    if (batch.Columns[c].GetValue(r) is not string text) continue;
                    var normalized = new string(text.Where(ch => !char.IsWhiteSpace(ch)).ToArray()).ToLowerInvariant();
                    if (DetectedTotalLabels.Contains(normalized)) return true;
                }
            }
        }
        return false;
    }

    /// <summary>
    /// Describes the expected execution path without executing any heavy query. Used by the
    /// table preview UI / diagnostics; it never creates extracts or reads source data.
    /// </summary>
    public TableExecutionPlan DescribePlan(TableDefinition definition,
        IReadOnlyDictionary<string, string>? parameters = null, SnapshotContext? snapshots = null)
    {
        parameters = _store.EffectiveParameters(definition.Project, parameters);
        var plan = new TableExecutionPlan();
        if (definition.IsSql)
        {
            plan.Summary = "手写 SQL 表格：在 DuckDB 会话中执行，不进入结构化下推";
            plan.Notes.Add("表格使用手写 SQL；SQL 仍受 SqlGuard 与会话外部访问限制。");
            return plan;
        }
        if (IsTableKind(definition.SourceKind))
        {
            plan.Summary = "主来源为表格：沿用原有递归加载路径";
            plan.Notes.Add("结构化下推目前只支持数据库数据源作为主来源。");
            return plan;
        }
        var source = _store.DataSources.FirstOrDefault(item =>
            string.Equals(item.Id, definition.SourceId, StringComparison.OrdinalIgnoreCase));
        if (source is null)
        {
            plan.Summary = "数据源不存在或无法识别";
            return plan;
        }
        plan.Sources.Add(source.Id);
        var joins = (definition.Joins ?? new List<TableJoin>())
            .Where(join => join is not null && !string.IsNullOrWhiteSpace(join.SourceId)).ToList();
        foreach (var join in joins)
            if (!string.IsNullOrWhiteSpace(join.SourceId)) plan.Sources.Add(join.SourceId.Trim());

        if (!source.IsDatabase)
        {
            plan.Summary = "非数据库来源：沿用原有内存读取路径";
            plan.Notes.Add("Excel / 派生 / 手填等来源不在 Parquet 抽取范围。");
            return plan;
        }

        var types = _store.ParameterTypes(source.Project);
        var optional = _store.OptionalParameterNames(source.Project);
        if (string.IsNullOrWhiteSpace(source.CustomSql) && joins.Count == 0 &&
            !DatabaseSourceReader.CanPushDownAllFilters(source, parameters, types, optional))
            plan.Notes.Add("数据源行筛选无法全部下推，无法使用源库 SQL 下推。");
        else if (string.IsNullOrWhiteSpace(source.CustomSql) && joins.Count == 0)
        {
            var built = DatabaseTablePushdown.TryBuild(source, definition, parameters,
                types, optional, _store.ParameterTypes(definition.Project),
                _store.OptionalParameterNames(definition.Project), _xlsx.RowSecurityClauses(source));
            if (built is not null)
            {
                plan.Mode = "source-sql";
                plan.Summary = "单数据库来源直接下推：WHERE / GROUP BY / 聚合 / ORDER BY / LIMIT 在源库执行";
                plan.Sql = built.Sql;
                return plan;
            }
            plan.Notes.Add("表格含关联 / 表达式列 / 快照对比，或当前筛选与聚合无法安全翻译成源库方言。");
        }
        else if (joins.Count > 0)
        {
            plan.Notes.Add("表格包含多来源 JOIN；每个数据库来源需要先生成 Parquet 抽取。");
        }
        if (joins.Count == 0 && !string.IsNullOrWhiteSpace(source.CustomSql))
            plan.Notes.Add("数据源含自定义 SQL：首次访问物化后处理结果并禁用会话外部文件访问后执行。");

        if (XlsxService.CanMaterializeDatabaseSource(source) &&
            (joins.Count == 0 || (string.IsNullOrWhiteSpace(source.CustomSql) &&
                joins.All(join => string.IsNullOrWhiteSpace(join.SourceId) ||
                    _store.DataSources.FirstOrDefault(item =>
                        string.Equals(item.Id, join.SourceId.Trim(), StringComparison.OrdinalIgnoreCase)) is { IsDatabase: true } joinSource &&
                    string.IsNullOrWhiteSpace(joinSource.CustomSql)))))
        {
            if (joins.Count == 0 && !DatabaseSourceReader.CanPushDownAllFilters(source, parameters, types, optional))
            {
                plan.Summary = "沿用原有内存读取路径（源筛选无法全部下推）";
                return plan;
            }
            var materializable = true;
            if (joins.Count > 0)
            {
                foreach (var join in joins)
                {
                    if (IsTableKind(join.Kind)) { materializable = false; break; }
                    var joinSource = _store.DataSources.FirstOrDefault(item =>
                        string.Equals(item.Id, join.SourceId.Trim(), StringComparison.OrdinalIgnoreCase));
                    if (joinSource is null || !joinSource.IsDatabase ||
                        !DatabaseSourceReader.CanPushDownAllFilters(joinSource, parameters,
                            _store.ParameterTypes(joinSource.Project), _store.OptionalParameterNames(joinSource.Project)))
                    {
                        materializable = false;
                        break;
                    }
                }
                if (!materializable)
                {
                    plan.Summary = "沿用原有内存读取路径（JOIN 来源或筛选不支持抽取）";
                    return plan;
                }
            }
            plan.Mode = "parquet-extract";
            plan.Summary = "Parquet 列式抽取 + 受控 DuckDB：首次访问按来源生成 ZSTD Parquet，后续复用";
            plan.Notes.Add("原始行不经过 C# TableData 全量加载；实际耗时取决于是否已存在抽取缓存。");
            if (!string.IsNullOrWhiteSpace(source.IncrementalColumn))
                plan.Notes.Add($"数据源配置了增量列「{source.IncrementalColumn.Trim()}”：首次抽取全量，后续仅追加水位以上的新行（不识别更新/删除）。");
            return plan;
        }

        plan.Summary = "沿用原有内存读取路径";
        plan.Notes.Add("数据源当前配置不满足抽取条件。");
        return plan;
    }

    private TableData BuildStructured(TableDefinition definition, DuckDbSession db, IReadOnlyDictionary<string, string>? parameters,
        SnapshotContext? snapshots, HashSet<string> tablePath, out IReadOnlyDictionary<string, double>? hiddenTotals)
    {
        hiddenTotals = null;
        // Cached parquet extracts are the first choice for large detail tables: the DuckDB view
        // runs filters / grouping / expressions / LIMIT without touching the source database.
        if (HasFreshPrimaryExtract(definition, parameters) &&
            TryExtractBackedStructured(definition, parameters, snapshots, tablePath, out var cached, out hiddenTotals))
            return cached;
        if (TryPushdownStructured(definition, parameters, out var pushed, out hiddenTotals))
            return pushed;
        if (TryExtractBackedStructured(definition, parameters, snapshots, tablePath, out pushed, out hiddenTotals))
            return pushed;
        return BuildStructuredCore(definition, db, parameters, snapshots, tablePath, out hiddenTotals);
    }

    private bool HasFreshPrimaryExtract(TableDefinition definition, IReadOnlyDictionary<string, string>? parameters)
    {
        if (definition.IsSql || IsTableKind(definition.SourceKind)) return false;
        var source = _store.DataSources.FirstOrDefault(item =>
            string.Equals(item.Id, definition.SourceId, StringComparison.OrdinalIgnoreCase));
        return source is { IsDatabase: true } &&
               _xlsx.TryGetFreshDatabaseExtract(source, parameters) is not null;
    }

    /// <summary>
    /// Structured table over one database source with no expression columns, no joins and no
    /// snapshot compare: build the filter / GROUP BY / aggregate / ORDER BY / LIMIT directly
    /// for the source database so it never materialises the raw rows in C# or DuckDB.
    /// </summary>
    private bool TryPushdownStructured(TableDefinition definition, IReadOnlyDictionary<string, string>? parameters,
        out TableData result, out IReadOnlyDictionary<string, double>? hiddenTotals)
    {
        result = null!;
        hiddenTotals = null;
        if (definition.IsSql || IsTableKind(definition.SourceKind)) return false;
        if ((definition.Joins ?? new List<TableJoin>()).Any(join => join is not null && !string.IsNullOrWhiteSpace(join.SourceId)))
            return false;
        var source = _store.DataSources.FirstOrDefault(item =>
            string.Equals(item.Id, definition.SourceId, StringComparison.OrdinalIgnoreCase));
        if (source is null || !source.IsDatabase) return false;
        var built = DatabaseTablePushdown.TryBuild(source, definition, parameters,
            _store.ParameterTypes(source.Project), _store.OptionalParameterNames(source.Project),
            _store.ParameterTypes(definition.Project), _store.OptionalParameterNames(definition.Project),
            _xlsx.RowSecurityClauses(source));
        if (built is null) return false;
        try
        {
            var schema = built.Columns.Select(column => new ColumnInfo
            {
                Name = column.Name, Type = column.Type, Format = column.Format
            }).ToList();
            var columnar = _xlsx.QueryDatabaseColumnar(source, built.Sql, schema);
            var table = columnar.ToTableData();
            table.Name = definition.Name;
            if (table.Rows.Count == 0)
                table.Warnings.Add($"表格「{definition.Name}」没有匹配的数据行。");
            result = table;
            return true;
        }
        catch
        {
            // Dialect nuance or an unexpected schema mismatch: use the regular path so the
            // user still gets the correct result (or the real validation error).
            return false;
        }
    }

    /// <summary>
    /// Structured table over one database source that cannot be answered directly (for example
    /// because it uses expression columns or snapshot comparison): create/reuse a persistent
    /// Parquet extract and run the existing DuckDB table pipeline over read_parquet, so the raw
    /// source rows still never pass through a C# TableData object.
    /// </summary>
    private bool TryExtractBackedStructured(TableDefinition definition, IReadOnlyDictionary<string, string>? parameters,
        SnapshotContext? snapshots, HashSet<string> tablePath, out TableData result,
        out IReadOnlyDictionary<string, double>? hiddenTotals)
    {
        result = null!;
        hiddenTotals = null;
        if (definition.IsSql || IsTableKind(definition.SourceKind)) return false;
        var source = _store.DataSources.FirstOrDefault(item =>
            string.Equals(item.Id, definition.SourceId, StringComparison.OrdinalIgnoreCase));
        if (source is null || !source.IsDatabase) return false;
        var joins = (definition.Joins ?? new List<TableJoin>())
            .Where(join => join is not null && !string.IsNullOrWhiteSpace(join.SourceId))
            .ToList();
        // A CustomSql source materialises its raw rows locally and then disables external file
        // access for the trusted session, so it cannot share that session with Parquet join views.
        if (!string.IsNullOrWhiteSpace(source.CustomSql) && joins.Count > 0) return false;

        DuckDbSession? trusted = null;
        try
        {
            var primaryExtract = _xlsx.EnsureDatabaseExtract(source, parameters);
            if (primaryExtract is null) return false;
            var tempDirectory = Path.Combine(Path.GetDirectoryName(primaryExtract.FilePath) ?? Path.GetTempPath(), ".duckdb-tmp");
            trusted = new DuckDbSession(allowExternalAccess: true, tempDirectory: tempDirectory);
            var scope = new List<LoadedSource>();
            var (primaryView, primarySchema) = _xlsx.BuildExtractSourceView(trusted, source, primaryExtract, parameters);
            scope.Add(new LoadedSource(source.Id, primaryView, $"数据源「{source.Name}」", primarySchema));

            foreach (var join in joins)
            {
                if (IsTableKind(join.Kind)) return false;
                var joinSource = _store.DataSources.FirstOrDefault(item =>
                    string.Equals(item.Id, join.SourceId.Trim(), StringComparison.OrdinalIgnoreCase));
                if (joinSource is null || !joinSource.IsDatabase) return false;
                if (!string.IsNullOrWhiteSpace(joinSource.CustomSql)) return false;
                var alias = string.IsNullOrWhiteSpace(join.Alias) ? joinSource.Id : join.Alias!.Trim();
                if (scope.Any(item => string.Equals(item.Alias, alias, StringComparison.OrdinalIgnoreCase))) return false;
                var extract = _xlsx.EnsureDatabaseExtract(joinSource, parameters);
                if (extract is null) return false;
                var (viewName, schema) = _xlsx.BuildExtractSourceView(trusted, joinSource, extract, parameters);
                scope.Add(new LoadedSource(alias, viewName, $"数据源「{joinSource.Name}」", schema));
            }

            result = BuildStructuredCore(definition, trusted, parameters, snapshots, tablePath,
                out hiddenTotals, scope);
            return true;
        }
        catch
        {
            result = null!;
            hiddenTotals = null;
            return false;
        }
        finally
        {
            trusted?.Dispose();
        }
    }

    private TableData BuildStructuredCore(TableDefinition definition, DuckDbSession db, IReadOnlyDictionary<string, string>? parameters,
        SnapshotContext? snapshots, HashSet<string> tablePath, out IReadOnlyDictionary<string, double>? hiddenTotals,
        List<LoadedSource>? scopeOverride = null)
    {
        hiddenTotals = null;
        var (scope, joinWarnings) = LoadScope(definition, db, parameters, snapshots, tablePath, scopeOverride);
        var columns = definition.Columns ?? new List<TableColumn>();
        if (columns.Count == 0)
            throw new InvalidOperationException($"表格「{definition.Name}」没有配置列。");

        var result = new TableData { Name = definition.Name };
        result.Warnings.AddRange(joinWarnings);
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
            else if (column.IsAgg)
                AddAggColumn(result, select, args, scope, definition, name, column, parameters,
                    _store.OptionalParameterNames(definition.Project), _store.ParameterTypes(definition.Project));
            else AddFieldColumn(result, select, scope, definition, name, column);

            if (!column.IsExpression) sqlIndexes.Add(index);
        }

        if (select.Count == 0)
            throw new InvalidOperationException($"表格「{definition.Name}」至少需要一个明细列或聚合列。");

        // Expression columns may read a joined source field as "alias.field" even when that field is
        // not an output column (e.g. 年网格 = 周网格 + ds_lastweek.年网格). Add those fields to the
        // query as hidden columns so the expressions can use them without polluting the output.
        var hiddenRefs = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var hiddenSelect = new List<string>();
        foreach (var column in columns.Where(c => c.IsExpression && !string.IsNullOrWhiteSpace(c.Expression)))
        {
            var current = result.IndexOf((column.Name ?? "").Trim());
            foreach (var reference in AliasReferences(column.Expression!))
            {
                if (hiddenRefs.ContainsKey(reference)) continue;
                var dot = reference.IndexOf('.');
                if (dot <= 0) continue;
                var alias = reference[..dot].Trim();
                var field = reference[(dot + 1)..].Trim();
                var source = scope.FirstOrDefault(s => string.Equals(s.Alias, alias, StringComparison.OrdinalIgnoreCase));
                if (source is null || source.Table.IndexOf(field) < 0) continue;

                var visible = result.IndexOf(Leaf(field));
                if (visible >= 0 && visible != current) continue;

                var hiddenName = $"__expr_hidden_{hiddenRefs.Count}";
                hiddenRefs[reference] = hiddenRefs.Count;
                var fieldSql = $"{DuckDbSession.Q(source.Alias)}.{DuckDbSession.Q(field)}";
                // Grouped tables need an aggregate around the joined field (the joined key is unique
                // per group in practice, so ANY_VALUE matches the row the table shows).
                if (definition.IsGrouped) fieldSql = $"ANY_VALUE({fieldSql})";
                hiddenSelect.Add($"{fieldSql} AS {DuckDbSession.Q(hiddenName)}");
            }
        }
        select.AddRange(hiddenSelect);

        // Snapshot columns are appended before ordering and expressions, so both can reference them.
        var compareSources = AppendCompareColumns(result, definition, snapshots, out var compareIndexes);

        var (where, whereArgs) = FilterBuilder.Build(definition.Filters ?? new List<FilterDefinition>(),
            field => ResolveField(scope, field), parameters,
            _store.OptionalParameterNames(definition.Project), _store.ParameterTypes(definition.Project));
        args.AddRange(whereArgs);

        var orderIndex = ResolveOrder(definition, result);
        var orderInMemory = orderIndex >= 0 &&
                            (expressionIndexes.Contains(orderIndex) || compareIndexes.Contains(orderIndex));
        var limitInSql = !orderInMemory && compareSources.Count == 0;

        var sql = $"SELECT {string.Join(", ", select)} FROM {FromClause(scope, definition)} {where} " +
                  $"{GroupClause(definition, scope)} {OrderClause(definition, result, orderIndex, orderInMemory, scope)}";
        if (limitInSql && definition.Limit is > 0) sql += $" LIMIT {definition.Limit.Value}";

        var hiddenRows = new List<object?[]>();
        foreach (var raw in db.Query(sql.Trim(), args.ToArray()))
        {
            var row = new object?[result.Columns.Count];
            for (var i = 0; i < sqlIndexes.Count && i < raw.Length; i++)
            {
                var target = sqlIndexes[i];
                row[target] = ConvertValue(raw[i], result.Columns[target].Type);
            }
            result.Rows.Add(row);

            var hidden = new object?[hiddenSelect.Count];
            for (var h = 0; h < hidden.Length; h++)
            {
                var offset = sqlIndexes.Count + h;
                hidden[h] = offset < raw.Length ? raw[offset] : null;
            }
            hiddenRows.Add(hidden);
        }

        if (compareSources.Count > 0)
            ApplyCompareRows(result, compareSources, definition.CompareAppendMissing);

        foreach (var index in expressionIndexes)
        {
            var column = columns.First(c => string.Equals(c.Name?.Trim(), result.Columns[index].Name, StringComparison.OrdinalIgnoreCase));
            FillExpression(result, index, column, expressionIndexes, hiddenRefs, hiddenRows);
        }

        var totals = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        foreach (var (reference, hiddenIndex) in hiddenRefs)
        {
            var total = 0d;
            foreach (var hidden in hiddenRows)
                total += ToNumberOrZero(hiddenIndex < hidden.Length ? hidden[hiddenIndex] : null);
            totals[reference] = total;
        }
        hiddenTotals = totals;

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

    private (List<LoadedSource> Scope, List<string> Warnings) LoadScope(TableDefinition definition, DuckDbSession db,
        IReadOnlyDictionary<string, string>? parameters, SnapshotContext? snapshots, HashSet<string> tablePath,
        List<LoadedSource>? scopeOverride = null)
    {
        var warnings = new List<string>();
        if (scopeOverride is not null) return (scopeOverride, warnings);
        var baseSource = ResolveSource(definition.SourceKind, definition.SourceId, definition.Name);
        var scope = new List<LoadedSource>
        {
            LoadResolved(baseSource, baseSource.Id, db, parameters, snapshots, tablePath)
        };

        foreach (var join in definition.Joins ?? new List<TableJoin>())
        {
            if (string.IsNullOrWhiteSpace(join.SourceId)) continue;
            var resolved = ResolveSource(join.Kind, join.SourceId, definition.Name);
            var alias = string.IsNullOrWhiteSpace(join.Alias) ? resolved.Id : join.Alias!.Trim();
            if (scope.Any(s => string.Equals(s.Alias, alias, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException($"关联来源的别名重复：{alias}");

            var loaded = LoadResolved(resolved, alias, db, parameters, snapshots, tablePath);
            warnings.AddRange(JoinKeyWarnings(join, loaded));
            scope.Add(loaded);
        }
        return (scope, warnings);
    }

    /// <summary>Resolves a source id to a datasource or a table definition, according to its kind.</summary>
    private ResolvedSource ResolveSource(string? kind, string id, string owner)
    {
        var key = (id ?? "").Trim();
        if (key.Length == 0)
            throw new InvalidOperationException($"表格「{owner}」需要选择主来源。");

        if (IsTableKind(kind))
        {
            var table = _store.Tables.FirstOrDefault(t =>
                            string.Equals(t.Id, key, StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(t.Name, key, StringComparison.OrdinalIgnoreCase))
                        ?? throw new InvalidOperationException($"表格「{owner}」关联的表格不存在：{key}");
            return new ResolvedSource("table", table.Id, $"表格「{table.Name}」", null, table, owner);
        }

        var datasource = _store.DataSources.FirstOrDefault(d => string.Equals(d.Id, key, StringComparison.OrdinalIgnoreCase))
                         ?? throw new InvalidOperationException($"表格「{owner}」的数据源不存在：{key}");
        return new ResolvedSource("datasource", datasource.Id, $"数据源「{datasource.Name}」", datasource, null, owner);
    }

    private static bool IsTableKind(string? kind)
    {
        var text = (kind ?? "").Trim();
        return string.Equals(text, "table", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(text, "tbl", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Materialises a source in the session; tables are built recursively and registered under the join key.</summary>
    private LoadedSource LoadResolved(ResolvedSource source, string alias, DuckDbSession db,
        IReadOnlyDictionary<string, string>? parameters, SnapshotContext? snapshots, HashSet<string> tablePath)
    {
        if (source.Table is null)
        {
            var data = _xlsx.Read(source.DataSource!, parameters);
            var name = db.EnsureTable(source.DataSource!.Id, data);
            return new LoadedSource(alias, name, source.Display, data);
        }

        var built = Build(source.Table, db, parameters, snapshots, tablePath);
        var sqlName = db.EnsureTable($"table:{source.Table.Id}:{alias}", built);
        return new LoadedSource(alias, sqlName, source.Display, built);
    }

    /// <summary>
    /// Warns when the joined source has duplicate keys, because every duplicate multiplies the
    /// rows of the result (a very common way to get inflated totals).
    /// </summary>
    private static IEnumerable<string> JoinKeyWarnings(TableJoin join, LoadedSource joined)
    {
        var keys = (join.On ?? new List<JoinField>())
            .Select(pair => StripAlias(pair.Right))
            .Where(field => field.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(field => (Field: field, Index: joined.Table.IndexOf(field)))
            .Where(pair => pair.Index >= 0)
            .ToList();
        if (keys.Count == 0 || joined.Table.Rows.Count < 2) yield break;

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var duplicates = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in joined.Table.Rows)
        {
            var key = string.Join('\u001f',
                keys.Select(pair => pair.Index < row.Length
                    ? Convert.ToString(row[pair.Index], CultureInfo.InvariantCulture) ?? ""
                    : ""));
            if (!seen.Add(key)) duplicates.Add(key);
        }
        if (duplicates.Count == 0) yield break;

        yield return $"{joined.Display}的关联键「{string.Join("、", keys.Select(pair => pair.Field))}」不唯一" +
                     $"（{duplicates.Count} 个键重复），结果行可能多于主表；建议先按该键聚合成一行，或改用唯一键关联。";
    }

    private static string StripAlias(string? field)
    {
        var text = (field ?? "").Trim();
        var dot = text.IndexOf('.');
        return dot > 0 ? text[(dot + 1)..].Trim() : text;
    }

    private string FromClause(List<LoadedSource> scope, TableDefinition definition)
    {
        var sql = $"{DuckDbSession.Q(scope[0].SqlName)} AS {DuckDbSession.Q(scope[0].Alias)}";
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
            sql += $" {type} {DuckDbSession.Q(scope[i].SqlName)} AS {DuckDbSession.Q(scope[i].Alias)} ON {string.Join(" AND ", on)}";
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
                $"字段「{field}」在多个来源中都存在，请写成 别名.字段（可用别名：{string.Join("、", matches.Select(m => m.Source.Alias))}）。");
        return ResolveInSource(matches[0].Source, field);
    }

    private static (string Sql, string Type, object? Sample) ResolveInSource(LoadedSource source, string field)
    {
        var index = source.Table.IndexOf(field);
        if (index < 0)
            throw new InvalidOperationException($"{source.Display}中不存在字段「{field}」。");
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
        IReadOnlyDictionary<string, string>? parameters, IReadOnlySet<string>? optional = null,
        IReadOnlyDictionary<string, string>? types = null)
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
            f => ResolveField(scope, f), parameters, optional, types);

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

    private static void FillExpression(TableData result, int index, TableColumn column, List<int> expressionIndexes,
        IReadOnlyDictionary<string, int>? hiddenRefs = null, IReadOnlyList<object?[]>? hiddenRows = null)
    {
        var expression = column.Expression!;
        var indexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var indexByLeaf = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < result.Columns.Count; i++)
        {
            var name = result.Columns[i].Name;
            indexByName[name] = i;
            // Expressions may reference a joined source's field as "alias.field"; the alias is not
            // part of the result, so fall back to the leaf column name.
            indexByLeaf.TryAdd(Leaf(name), i);
        }

        int ResolveVisible(string reference)
        {
            if (indexByName.TryGetValue(reference, out var exact)) return exact;
            if (indexByLeaf.TryGetValue(Leaf(reference), out var leaf) && leaf != index) return leaf;
            return -1;
        }

        int Resolve(string reference)
        {
            if (hiddenRefs is not null && hiddenRefs.TryGetValue(reference, out var hidden)) return -2 - hidden;
            return ResolveVisible(reference);
        }

        object? Cell(string reference, object?[] row, int rowIndex)
        {
            var resolved = Resolve(reference);
            if (resolved < 0)
            {
                var hidden = -resolved - 2;
                var hiddenRow = hiddenRows is not null && rowIndex < hiddenRows.Count ? hiddenRows[rowIndex] : null;
                return hiddenRow is not null && hidden < hiddenRow.Length ? hiddenRow[hidden] : null;
            }
            return row[resolved];
        }

        foreach (var reference in ExpressionEvaluator.References(expression))
        {
            var refIndex = Resolve(reference);
            var visible = refIndex >= 0 ? refIndex : -1;
            if (visible < 0 && hiddenRefs is null)
                throw new InvalidOperationException($"列「{column.Name}」的表达式引用了不存在的列：{reference}");
            if (visible >= 0 && visible > index && expressionIndexes.Contains(visible))
                throw new InvalidOperationException($"列「{column.Name}」只能引用它前面的表达式列：{reference}");
            if (visible < 0 && !(hiddenRefs?.ContainsKey(reference) ?? false))
                throw new InvalidOperationException($"列「{column.Name}」的表达式引用了不存在的列：{reference}");
        }

        for (var r = 0; r < result.Rows.Count; r++)
        {
            var row = result.Rows[r];
            var evalResult = ExpressionEvaluator.Evaluate(expression, key =>
            {
                var cell = Cell(key, row, r);
                // Null stays null: arithmetic treats it as 0 (as before), while ISNULL / COALESCE
                // and the date helpers can tell it apart from a real value.
                if (cell is null) return null;
                if (cell is double d) return d;
                if (cell is long l) return l;
                if (cell is DateTime date) return date;
                // Numbers stay numbers; text / dates stay as they are so the string and date
                // helpers can use them (arithmetic on them reports a clear type error).
                return double.TryParse(Convert.ToString(cell, CultureInfo.InvariantCulture), NumberStyles.Any,
                    CultureInfo.InvariantCulture, out var parsed)
                    ? parsed
                    : cell;
            });
            if (evalResult is string s && double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var sv))
                row[index] = sv;
            else if (evalResult is string text)
            {
                // A text / ISO-date result makes this a text column.
                row[index] = text;
                if (result.Columns[index].Type != "Text") result.Columns[index].Type = "Text";
            }
            else
                row[index] = Convert.ToDouble(evalResult, CultureInfo.InvariantCulture);
        }
    }

    /// <summary>Identifiers that look like "alias.field" in an expression (bracketed or bare).</summary>
    private static IEnumerable<string> AliasReferences(string expression)
    {
        var found = new List<string>();
        var i = 0;
        while (i < expression.Length)
        {
            var ch = expression[i];
            if (ch == '"' || ch == '\'')
            {
                var quote = ch;
                i++;
                while (i < expression.Length)
                {
                    if (expression[i] == '\\' && i + 1 < expression.Length) { i += 2; continue; }
                    if (expression[i] == quote) { i++; break; }
                    i++;
                }
                continue;
            }
            if (ch == '[')
            {
                var end = expression.IndexOf(']', i + 1);
                if (end < 0) break;
                var inner = expression[(i + 1)..end].Trim();
                if (inner.Contains('.')) found.Add(inner);
                i = end + 1;
                continue;
            }
            if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '.' || ch > 127)
            {
                var start = i;
                while (i < expression.Length &&
                       (char.IsLetterOrDigit(expression[i]) || expression[i] == '_' || expression[i] == '.' || expression[i] > 127))
                    i++;
                var token = expression[start..i];
                if (token.Contains('.') && !char.IsDigit(token[0])) found.Add(token);
                continue;
            }
            i++;
        }
        return found;
    }

    private static double ToNumberOrZero(object? value)
    {
        if (value is null) return 0d;
        if (value is double d) return d;
        if (value is long l) return l;
        if (value is bool b) return b ? 1d : 0d;
        return double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture), NumberStyles.Any,
            CultureInfo.InvariantCulture, out var parsed) ? parsed : 0d;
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

    private TableData Load(DataSourceDefinition source, DuckDbSession db,
        IReadOnlyDictionary<string, string>? parameters = null)
    {
        var table = _xlsx.Read(source, parameters);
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
