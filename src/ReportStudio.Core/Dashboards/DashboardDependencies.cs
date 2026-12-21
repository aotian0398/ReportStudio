using ReportStudio.Data;
using ReportStudio.Storage;
using ReportStudio.Models;

namespace ReportStudio.Dashboards;

/// <summary>
/// Works out which parameters each dashboard card's data actually depends on, so the designer can
/// refresh only the cards affected by a parameter change instead of the whole canvas.
/// </summary>
public static class DashboardDependencies
{
    public static Dictionary<string, List<string>> Build(ReportStore store, DashboardDefinition dashboard)
    {
        var result = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var project = dashboard.Project;

        foreach (var canvas in dashboard.Canvases ?? new List<DashboardCanvas>())
        {
            foreach (var card in canvas.Cards ?? new List<DashboardCard>())
                result[card.Id] = ForCard(store, card, project);
        }

        return result;
    }

    private static List<string> ForCard(ReportStore store, DashboardCard card, string? project)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var type = (card.Type ?? "metric").Trim().ToLowerInvariant();

        switch (type)
        {
            case "param":
                if (!string.IsNullOrWhiteSpace(card.ParamName))
                {
                    var paramName = card.ParamName!.Trim();
                    names.Add(paramName);
                    var definition = store.ProjectParameters(project)
                        .FirstOrDefault(parameter =>
                            string.Equals(parameter.Name, paramName, StringComparison.OrdinalIgnoreCase));
                    if (definition is not null) AddFragments(names, definition.OptionsFilterSql);
                }
                break;
            case "metric":
                AddMetric(store, names, card.MetricId, project, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                break;
            case "chart":
                AddMetric(store, names, card.MetricId, project, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                foreach (var metricId in card.MetricIds ?? new List<string>())
                    AddMetric(store, names, metricId, project, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                AddTable(store, names, card.TableId, project, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                break;
            case "table":
                AddTable(store, names, card.TableId, project, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                break;
            case "text":
                foreach (var placeholder in card.Placeholders ?? new List<DashboardTextPlaceholder>())
                    AddMetric(store, names, placeholder.MetricId, project,
                        new HashSet<string>(StringComparer.OrdinalIgnoreCase));
                break;
        }

        return names.OrderBy(name => name, StringComparer.CurrentCulture).ToList();
    }

    private static void AddMetric(ReportStore store, HashSet<string> names, string? metricId, string? project,
        HashSet<string> visited)
    {
        var id = (metricId ?? "").Trim();
        if (id.Length == 0 || !visited.Add("m:" + id)) return;

        var metric = store.Metrics.FirstOrDefault(item => Matches(item.Id, item.Name, id));
        if (metric is null) return;

        AddFragments(names, metric.Sql, metric.Expression);
        AddFilterValues(names, metric.Filters);

        if (!string.IsNullOrWhiteSpace(metric.SourceId))
            AddDatasource(store, names, metric.SourceId, project, visited);

        // A metric built from another metric carries that metric's parameters too.
        foreach (var reference in MetricReferences(metric))
            AddMetric(store, names, reference, project, visited);
    }

    private static IEnumerable<string> MetricReferences(MetricDefinition metric)
    {
        if (string.IsNullOrWhiteSpace(metric.Expression)) yield break;
        foreach (var reference in ExpressionReferences(metric.Expression!)) yield return reference;
    }

    private static IEnumerable<string> ExpressionReferences(string expression)
    {
        // Metric expressions reference other metrics as [id]; datasource references are not parameters.
        var start = 0;
        while (true)
        {
            var open = expression.IndexOf('[', start);
            if (open < 0) yield break;
            var close = expression.IndexOf(']', open + 1);
            if (close < 0) yield break;
            var inner = expression[(open + 1)..close].Trim();
            start = close + 1;
            if (inner.Length > 0) yield return inner;
        }
    }

    private static void AddTable(ReportStore store, HashSet<string> names, string? tableId, string? project,
        HashSet<string> visited)
    {
        var id = (tableId ?? "").Trim();
        if (id.Length == 0 || !visited.Add("t:" + id)) return;

        var table = store.Tables.FirstOrDefault(item => Matches(item.Id, item.Name, id));
        if (table is null) return;

        AddFragments(names, table.Sql);
        AddFilterValues(names, table.Filters);

        foreach (var sourceId in table.SourceIds)
            if (!string.IsNullOrWhiteSpace(sourceId)) AddDatasource(store, names, sourceId, project, visited);

        if (!string.IsNullOrWhiteSpace(table.SourceId))
        {
            if (string.Equals(table.SourceKind, "table", StringComparison.OrdinalIgnoreCase))
                AddTable(store, names, table.SourceId, project, visited);
            else
                AddDatasource(store, names, table.SourceId, project, visited);
        }

        foreach (var join in table.Joins)
        {
            if (string.Equals(join.Kind, "table", StringComparison.OrdinalIgnoreCase))
                AddTable(store, names, join.SourceId, project, visited);
            else
                AddDatasource(store, names, join.SourceId, project, visited);
        }
    }

    private static void AddDatasource(ReportStore store, HashSet<string> names, string? sourceId, string? project,
        HashSet<string> visited)
    {
        var id = (sourceId ?? "").Trim();
        if (id.Length == 0 || !visited.Add("d:" + id)) return;

        var source = store.DataSources.FirstOrDefault(item => Matches(item.Id, item.Name, id));
        if (source is null) return;

        AddFragments(names, source.CustomSql, source.RowFilterSql, source.DbSql);
        AddFilterValues(names, source.Filters);
        foreach (var column in source.ComputedColumns ?? new List<ComputedColumn>())
            AddFragments(names, column.Expression);

        // Derived datasources run over their dependencies, so their parameters matter too.
        foreach (var dependency in source.SourceIds ?? new List<string>())
            AddDatasource(store, names, dependency, project, visited);
    }

    private static void AddFilterValues(HashSet<string> names, IEnumerable<FilterDefinition>? filters)
    {
        foreach (var filter in filters ?? Enumerable.Empty<FilterDefinition>())
            AddFragments(names, filter.Value);
    }

    private static void AddFragments(HashSet<string> names, params string?[] fragments)
    {
        foreach (var fragment in fragments)
            foreach (var name in SqlText.References(fragment))
                names.Add(name);
    }

    private static bool Matches(string id, string name, string value) =>
        string.Equals(id, value, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(name, value, StringComparison.OrdinalIgnoreCase);
}
