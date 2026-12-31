using ReportStudio.Data.Providers;
using ReportStudio.Models;

namespace ReportStudio.Data;

/// <summary>
/// Pushes a metric's aggregation into the source database: instead of reading every row and
/// aggregating in DuckDB, the database returns one number (or one row per category).
///
/// Only the simple, provably equivalent cases take this path; anything the datasource does after
/// reading (computed columns, row-filter SQL, custom SQL, pre-aggregation) keeps the normal route.
/// </summary>
public static class MetricSqlPushdown
{
    private static readonly string[] SimpleAggregates = { "sum", "count", "countdistinct", "avg", "min", "max" };

    /// <summary>
    /// Returns the aggregate SQL, or null when the metric must use the regular path.
    /// </summary>
    public static string? TryBuild(DataSourceDefinition source, MetricDefinition metric,
        IReadOnlyDictionary<string, string>? parameters, IReadOnlyDictionary<string, string>? types,
        IReadOnlySet<string>? optional, IReadOnlyList<string>? rowSecurity, out List<object> arguments)
    {
        arguments = new List<object>();
        if (!source.IsDatabase) return null;

        var agg = (metric.Agg ?? "sum").Trim().ToLowerInvariant();
        if (!SimpleAggregates.Contains(agg)) return null;

        // Post-read processing cannot be reproduced in SQL.
        if (!string.IsNullOrWhiteSpace(source.CustomSql)) return null;
        if (!string.IsNullOrWhiteSpace(source.RowFilterSql)) return null;
        if ((source.ComputedColumns ?? new List<ComputedColumn>()).Any(column => !string.IsNullOrWhiteSpace(column.Expression)))
            return null;
        if ((source.GroupBy ?? new List<string>()).Count > 0 &&
            (source.Aggregates ?? new List<PreAggregateColumn>()).Count > 0)
            return null;

        var field = metric.Field?.Trim();
        if (agg != "count" && string.IsNullOrWhiteSpace(field)) return null;

        // Metric filters are merged into the datasource's own filter list so the existing (and
        // well tested) translation handles parameters, IN lists and optional "all" values.
        var merged = new DataSourceDefinition
        {
            Id = source.Id,
            Name = source.Name,
            Type = source.Type,
            Table = source.Table,
            DbSql = source.DbSql,
            FilePath = source.FilePath,
            ConnectionString = source.ConnectionString,
            Columns = source.Columns,
            Filters = (source.Filters ?? new List<FilterDefinition>())
                .Concat(metric.Filters ?? new List<FilterDefinition>())
                .ToList(),
            RowSecurity = source.RowSecurity,
            MaxRows = null
        };

        var dialect = DataSourceProviders.DialectFor(source.Type);
        var inner = DatabaseSourceReader.DescribePushDown(merged, parameters, types, optional, rowSecurity);
        var column = string.IsNullOrWhiteSpace(field) ? "*" : dialect.QuoteIdentifier(field);

        var doubleType = dialect.DoubleType;
        var value = agg switch
        {
            "sum" => $"SUM(CAST({column} AS {doubleType}))",
            "count" => string.IsNullOrWhiteSpace(field) ? "COUNT(*)" : $"COUNT({column})",
            "countdistinct" => $"COUNT(DISTINCT {column})",
            "avg" => $"AVG(CAST({column} AS {doubleType}))",
            "min" => $"MIN({column})",
            _ => $"MAX({column})"
        };

        if (metric.IsSeries)
        {
            var group = (metric.GroupBy ?? "").Trim();
            if (group.Length == 0) return null;
            // The in-memory path can order by any column; keep it there when a custom order is set.
            if (!string.IsNullOrWhiteSpace(metric.OrderBy)) return null;

            var dir = metric.Descending ? "DESC" : "ASC";
            return $"SELECT CAST({dialect.QuoteIdentifier(group)} AS {dialect.TextType}) AS cat, {value} AS val " +
                   $"FROM ({inner}){dialect.TableAliasSeparator}__rs_agg GROUP BY {dialect.QuoteIdentifier(group)} ORDER BY cat {dir}";
        }

        return $"SELECT {value} AS val FROM ({inner}){dialect.TableAliasSeparator}__rs_agg";
    }
}
