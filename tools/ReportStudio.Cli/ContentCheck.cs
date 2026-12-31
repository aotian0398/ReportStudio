using System.Text.RegularExpressions;
using ReportStudio.Charts;
using ReportStudio.Data;
using ReportStudio.Data.Providers;
using ReportStudio.Models;
using ReportStudio.Notifications;
using ReportStudio.Schedules;
using ReportStudio.Security;

namespace ReportStudio.Cli;

public sealed class ContentIssue
{
    public string Severity { get; init; } = "error"; // error | warning
    public string Code { get; init; } = "";
    public string Kind { get; init; } = "";
    public string Id { get; init; } = "";
    public string Message { get; init; } = "";
    public string? File { get; init; }

    public override string ToString()
    {
        var location = string.IsNullOrWhiteSpace(File) ? "" : $" ({File})";
        var entity = string.IsNullOrWhiteSpace(Id) ? Kind : $"{Kind}/{Id}";
        return $"[{Severity}] {Code} {entity}: {Message}{location}";
    }
}

public sealed class ContentCheckResult
{
    public List<ContentIssue> Issues { get; } = new();
    public IEnumerable<ContentIssue> Errors => Issues.Where(issue => issue.Severity == "error");
    public IEnumerable<ContentIssue> Warnings => Issues.Where(issue => issue.Severity == "warning");
    public bool HasErrors => Issues.Any(issue => issue.Severity == "error");

    public void Error(ContentBundle bundle, string code, string kind, string? id, string message) =>
        Issues.Add(new ContentIssue
        {
            Severity = "error", Code = code, Kind = kind, Id = id ?? "", Message = message,
            File = SourceFile(bundle, kind, id)
        });

    public void Warning(ContentBundle bundle, string code, string kind, string? id, string message) =>
        Issues.Add(new ContentIssue
        {
            Severity = "warning", Code = code, Kind = kind, Id = id ?? "", Message = message,
            File = SourceFile(bundle, kind, id)
        });

    private static string? SourceFile(ContentBundle bundle, string kind, string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return null;
        return bundle.SourceFiles.TryGetValue(kind + "|" + id.Trim(), out var file) ? file : null;
    }
}

/// <summary>Structural and referential validation of a content bundle (must pass before deploy).</summary>
public static class ContentValidator
{
    private static readonly Regex IdPattern = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);
    private static readonly HashSet<string> MetricAggregates = new(StringComparer.OrdinalIgnoreCase)
    {
        "sum", "avg", "count", "countdistinct", "min", "max", "first", "last"
    };
    private static readonly HashSet<string> CardTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "metric", "chart", "table", "text", "image", "param"
    };
    private static readonly HashSet<string> TableColumnKinds = new(StringComparer.OrdinalIgnoreCase)
    {
        "field", "agg", "expression"
    };

    public static ContentCheckResult Validate(ContentBundle bundle)
    {
        var result = new ContentCheckResult();
        var datasources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var metrics = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tables = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var connections = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parameters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var layouts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        CheckIds(result, bundle, "parameter", bundle.Parameters.Select(item => (item.Id, item.Name)));
        CheckIds(result, bundle, "connection", bundle.Connections.Select(item => (item.Id, item.Name)));
        CheckIds(result, bundle, "datasource", bundle.Datasources.Select(item => (item.Id, item.Name)));
        CheckIds(result, bundle, "metric", bundle.Metrics.Select(item => (item.Id, item.Name)));
        CheckIds(result, bundle, "table", bundle.Tables.Select(item => (item.Id, item.Name)));
        CheckIds(result, bundle, "tableLayout", bundle.TableLayouts.Select(item => (item.Id, item.Name)));
        CheckIds(result, bundle, "dashboard", bundle.Dashboards.Select(item => (item.Id, item.Name)));
        CheckIds(result, bundle, "alert", bundle.Alerts.Select(item => (item.Id, item.Name)));
        CheckIds(result, bundle, "schedule", bundle.Schedules.Select(item => (item.Id, item.Name)));

        foreach (var item in bundle.Parameters) { item.Project = ProjectDefaults.Normalize(item.Project); parameters.Add(item.Id ?? ""); }
        foreach (var item in bundle.Connections) { item.Project = ProjectDefaults.Normalize(item.Project); connections.Add(item.Id ?? ""); }
        foreach (var item in bundle.Datasources) { item.Project = ProjectDefaults.Normalize(item.Project); datasources.Add(item.Id ?? ""); }
        foreach (var item in bundle.Metrics) { item.Project = ProjectDefaults.Normalize(item.Project); metrics.Add(item.Id ?? ""); }
        foreach (var item in bundle.Tables) { item.Project = ProjectDefaults.Normalize(item.Project); tables.Add(item.Id ?? ""); }
        foreach (var item in bundle.TableLayouts) { item.Project = ProjectDefaults.Normalize(item.Project); layouts.Add(item.Id ?? ""); }
        foreach (var item in bundle.Dashboards) item.Project = ProjectDefaults.Normalize(item.Project);
        foreach (var item in bundle.Alerts) item.Project = ProjectDefaults.Normalize(item.Project);
        foreach (var item in bundle.Schedules) item.Project = ProjectDefaults.Normalize(item.Project);

        // ------------------------------------------------------------ connections
        foreach (var connection in bundle.Connections)
        {
            var rawType = (connection.Type ?? "").Trim();
            if (!IsKnownType(rawType, out var provider))
            {
                result.Error(bundle, "unknown-type", "connection", connection.Id, $"未知的连接类型：{rawType}");
            }
            else if (provider is not null && provider.Id == "sqlite")
            {
                if (string.IsNullOrWhiteSpace(connection.ConnectionString) && string.IsNullOrWhiteSpace(connection.FilePath))
                    result.Error(bundle, "missing-connection", "connection", connection.Id, "SQLite 连接需要 filePath 或 connectionString");
            }
            else if (provider is not null && string.IsNullOrWhiteSpace(connection.ConnectionString))
            {
                result.Error(bundle, "missing-connection", "connection", connection.Id, $"{provider.DisplayName} 连接需要 connectionString");
            }
        }

        // ------------------------------------------------------------ datasources
        foreach (var source in bundle.Datasources)
        {
            var rawType = (source.Type ?? "").Trim();
            if (!IsKnownType(rawType, out var provider))
            {
                result.Error(bundle, "unknown-type", "datasource", source.Id, $"未知的数据源类型：{rawType}");
                continue;
            }
            var type = provider?.Id ?? "excel";
            source.Type = type;
            if (provider is IDatabaseProvider)
            {
                if (!string.IsNullOrWhiteSpace(source.ConnectionId) && !connections.Contains(source.ConnectionId!))
                    result.Warning(bundle, "external-ref", "datasource", source.Id, $"引用的连接配置不在包内：{source.ConnectionId}");
                if (type == "sqlite")
                {
                    if (string.IsNullOrWhiteSpace(source.ConnectionString) &&
                        string.IsNullOrWhiteSpace(source.FilePath) &&
                        string.IsNullOrWhiteSpace(source.ConnectionId))
                        result.Error(bundle, "missing-connection", "datasource", source.Id, "SQLite 数据源需要 filePath 或 connectionString");
                }
                else if (string.IsNullOrWhiteSpace(source.ConnectionString) &&
                         string.IsNullOrWhiteSpace(source.ConnectionId))
                {
                    result.Error(bundle, "missing-connection", "datasource", source.Id, $"{provider!.DisplayName} 数据源需要 connectionString 或 connectionId");
                }
                if (string.IsNullOrWhiteSpace(source.Table) && string.IsNullOrWhiteSpace(source.DbSql))
                    result.Warning(bundle, "missing-table", "datasource", source.Id, "数据库数据源未指定表或查询 SQL");
                if (!string.IsNullOrWhiteSpace(source.DbSql))
                    GuardSql(result, bundle, "datasource", source.Id, source.DbSql!, script: false);
            }
            else if (type == "derived")
            {
                source.SourceIds = source.SourceIds ?? new List<string>();
                if (source.SourceIds.Count == 0)
                    result.Error(bundle, "missing-source", "datasource", source.Id, "派生数据源需要至少选择一个依赖数据源");
                if (string.IsNullOrWhiteSpace(source.CustomSql))
                    result.Error(bundle, "missing-sql", "datasource", source.Id, "派生数据源需要填写 customSql");
                else
                    GuardSql(result, bundle, "datasource", source.Id, source.CustomSql!, script: true);
                foreach (var id in source.SourceIds)
                {
                    if (!string.IsNullOrWhiteSpace(id) && !datasources.Contains(id))
                        result.Warning(bundle, "external-ref", "datasource", source.Id, $"依赖的数据源不在包内：{id}");
                }
            }
            else if (type == "inline")
            {
                var hasSql = !string.IsNullOrWhiteSpace(source.CustomSql);
                if (!hasSql && (source.InlineColumns is null || source.InlineColumns.Count == 0))
                    result.Error(bundle, "missing-columns", "datasource", source.Id, "手填表格至少需要一列（或填写 customSql）");
                if (hasSql) GuardSql(result, bundle, "datasource", source.Id, source.CustomSql!, script: true);
                foreach (var column in source.InlineColumns ?? new List<InlineColumn>())
                {
                    if (string.IsNullOrWhiteSpace(column.Name))
                        result.Error(bundle, "column-name", "datasource", source.Id, "手填表格的列名不能为空");
                }
            }
            else
            {
                if (string.IsNullOrWhiteSpace(source.FilePath))
                    result.Error(bundle, "missing-file", "datasource", source.Id, "Excel 数据源需要 filePath");
            }

            foreach (var column in source.ComputedColumns ?? new List<ComputedColumn>())
            {
                if (string.IsNullOrWhiteSpace(column.Name) || string.IsNullOrWhiteSpace(column.Expression))
                {
                    result.Error(bundle, "computed-column", "datasource", source.Id, "计算列需要名称与表达式");
                    continue;
                }
                try { SqlGuard.ValidateExpression(column.Expression, $"计算列「{column.Name}」"); }
                catch (Exception ex) { result.Error(bundle, "sql", "datasource", source.Id, ex.Message); }
            }
            foreach (var rule in source.RowSecurity ?? new List<RowSecurityRule>())
            {
                if (string.IsNullOrWhiteSpace(rule.Clause))
                {
                    result.Error(bundle, "rls", "datasource", source.Id, "行级安全规则的条件不能为空");
                    continue;
                }
                if (RowSecurity.ValidateClause(rule.Clause) is { } clauseError)
                    result.Error(bundle, "rls", "datasource", source.Id, $"行级安全条件不合法（{rule.Name}）：{clauseError}");
            }
        }

        // ------------------------------------------------------------ metrics
        foreach (var metric in bundle.Metrics)
        {
            if (metric.IsSql)
            {
                if (string.IsNullOrWhiteSpace(metric.Sql))
                    result.Error(bundle, "missing-sql", "metric", metric.Id, "SQL 度量值需要填写 sql");
                else
                    GuardSql(result, bundle, "metric", metric.Id, metric.Sql!, script: false);
                metric.SourceIds = (metric.SourceIds ?? new List<string>())
                    .Concat(string.IsNullOrWhiteSpace(metric.SourceId) ? Array.Empty<string>() : new[] { metric.SourceId })
                    .Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (metric.SourceIds.Count == 0)
                    result.Error(bundle, "missing-source", "metric", metric.Id, "SQL 度量值需要至少选择一个数据源");
                foreach (var id in metric.SourceIds)
                    if (!datasources.Contains(id))
                        result.Warning(bundle, "external-ref", "metric", metric.Id, $"引用的数据源不在包内：{id}");
            }
            else if (metric.IsDerived)
            {
                if (string.IsNullOrWhiteSpace(metric.Expression))
                    result.Error(bundle, "missing-expression", "metric", metric.Id, "派生度量值需要填写 expression");
            }
            else
            {
                if (string.IsNullOrWhiteSpace(metric.SourceId))
                    result.Error(bundle, "missing-source", "metric", metric.Id, "请选择数据源");
                else if (!datasources.Contains(metric.SourceId) && !tables.Contains(metric.SourceId))
                    result.Warning(bundle, "external-ref", "metric", metric.Id, $"引用的数据源不在包内：{metric.SourceId}");
                if (string.IsNullOrWhiteSpace(metric.Agg))
                    result.Error(bundle, "missing-agg", "metric", metric.Id, "请选择聚合方式");
                else if (!MetricAggregates.Contains(metric.Agg))
                    result.Error(bundle, "unknown-agg", "metric", metric.Id, $"不支持的聚合方式：{metric.Agg}");
                if (!string.IsNullOrWhiteSpace(metric.Agg) && !metric.Agg!.Equals("count", StringComparison.OrdinalIgnoreCase) &&
                    string.IsNullOrWhiteSpace(metric.Field))
                    result.Error(bundle, "missing-field", "metric", metric.Id, $"聚合方式 {metric.Agg} 需要指定字段");
            }
        }

        // ------------------------------------------------------------ tables
        foreach (var table in bundle.Tables)
        {
            table.SourceIds = table.SourceIds ?? new List<string>();
            if (table.IsSql)
            {
                if (string.IsNullOrWhiteSpace(table.Sql))
                    result.Error(bundle, "missing-sql", "table", table.Id, "SQL 表格需要填写 sql");
                else
                    GuardSql(result, bundle, "table", table.Id, table.Sql!, script: false);
                if (table.SourceIds.Count == 0)
                    result.Error(bundle, "missing-source", "table", table.Id, "SQL 表格需要至少选择一个数据源");
                foreach (var id in table.SourceIds)
                    if (!datasources.Contains(id))
                        result.Warning(bundle, "external-ref", "table", table.Id, $"引用的数据源不在包内：{id}");
            }
            else
            {
                if (string.IsNullOrWhiteSpace(table.SourceId))
                    result.Error(bundle, "missing-source", "table", table.Id, "表格需要指定主来源");
                else
                {
                    var isTableKind = string.Equals(table.SourceKind, "table", StringComparison.OrdinalIgnoreCase);
                    var known = isTableKind ? tables.Contains(table.SourceId) : datasources.Contains(table.SourceId);
                    if (!known)
                        result.Warning(bundle, "external-ref", "table", table.Id, $"引用的{(isTableKind ? "表格" : "数据源")}不在包内：{table.SourceId}");
                }
                foreach (var join in table.Joins ?? new List<TableJoin>())
                {
                    if (string.IsNullOrWhiteSpace(join.SourceId))
                    {
                        result.Error(bundle, "missing-source", "table", table.Id, "关联来源需要填写 sourceId");
                        continue;
                    }
                    if ((join.On?.Count ?? 0) == 0)
                        result.Error(bundle, "missing-join", "table", table.Id, $"关联「{join.Alias ?? join.SourceId}」需要至少一个关联字段");
                    var isTableKind = string.Equals(join.Kind, "table", StringComparison.OrdinalIgnoreCase);
                    var known = isTableKind ? tables.Contains(join.SourceId) : datasources.Contains(join.SourceId);
                    if (!known)
                        result.Warning(bundle, "external-ref", "table", table.Id, $"关联的{(isTableKind ? "表格" : "数据源")}不在包内：{join.SourceId}");
                }
            }

            if (table.Columns is null || table.Columns.Count == 0)
                result.Error(bundle, "missing-columns", "table", table.Id, "请至少配置一列");
            var columnNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var column in table.Columns ?? new List<TableColumn>())
            {
                if (string.IsNullOrWhiteSpace(column.Name))
                {
                    result.Error(bundle, "column-name", "table", table.Id, "列名不能为空");
                    continue;
                }
                if (!columnNames.Add(column.Name.Trim()))
                    result.Error(bundle, "duplicate-column", "table", table.Id, $"列名重复：{column.Name}");
                var kind = (column.Kind ?? "field").Trim().ToLowerInvariant();
                if (!TableColumnKinds.Contains(kind))
                    result.Error(bundle, "column-kind", "table", table.Id, $"列「{column.Name}」的类型只能是 field / agg / expression");
                else if (kind == "expression" && string.IsNullOrWhiteSpace(column.Expression))
                    result.Error(bundle, "missing-expression", "table", table.Id, $"列「{column.Name}」需要填写 expression");
                else if (kind != "expression" && string.IsNullOrWhiteSpace(column.Field))
                    result.Error(bundle, "missing-field", "table", table.Id, $"列「{column.Name}」需要指定字段");
                else if (kind == "agg" && string.IsNullOrWhiteSpace(column.Agg))
                    result.Error(bundle, "missing-agg", "table", table.Id, $"列「{column.Name}」需要指定聚合方式");
            }
        }

        // ------------------------------------------------------------ layouts
        foreach (var layout in bundle.TableLayouts)
        {
            if (layout.Columns is null || layout.Columns.Count == 0)
                result.Error(bundle, "missing-columns", "tableLayout", layout.Id, "表格布局至少需要 1 列");
            if (!string.IsNullOrWhiteSpace(layout.TableId) && !tables.Contains(layout.TableId!) && !tables.Contains(layout.TableId!.Trim()))
                result.Warning(bundle, "external-ref", "tableLayout", layout.Id, $"绑定的表格不在包内：{layout.TableId}");
        }

        // ------------------------------------------------------------ dashboards
        foreach (var dashboard in bundle.Dashboards)
        {
            foreach (var card in (dashboard.Canvases ?? new List<DashboardCanvas>())
                         .SelectMany(canvas => canvas.Cards ?? new List<DashboardCard>()))
            {
                if (string.IsNullOrWhiteSpace(card.ChartType)) continue;
                if (ChartRegistry.Find(card.ChartType) is null)
                    result.Warning(bundle, "chart-type-fallback", "dashboard", dashboard.Id,
                        $"卡片「{card.Id}」的图表类型 {card.ChartType} 不受支持，将回退为柱状图");
            }
            ChartConfigCompat.NormalizeDashboard(dashboard);
            var cardIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (dashboard.Canvases is null || dashboard.Canvases.Count == 0)
                result.Warning(bundle, "empty-dashboard", "dashboard", dashboard.Id, "报告没有任何画布");
            foreach (var canvas in dashboard.Canvases ?? new List<DashboardCanvas>())
            {
                foreach (var card in canvas.Cards ?? new List<DashboardCard>())
                {
                    if (string.IsNullOrWhiteSpace(card.Id))
                        result.Error(bundle, "card-id", "dashboard", dashboard.Id, "卡片缺少 id");
                    else if (!cardIds.Add(card.Id))
                        result.Error(bundle, "duplicate-card", "dashboard", dashboard.Id, $"卡片 ID 重复：{card.Id}");
                    var type = (card.Type ?? "metric").Trim().ToLowerInvariant();
                    if (!CardTypes.Contains(type))
                        result.Error(bundle, "card-type", "dashboard", dashboard.Id, $"卡片「{card.Id}」类型不支持：{card.Type}");
                    foreach (var metricId in (card.MetricIds ?? new List<string>())
                                 .Concat(string.IsNullOrWhiteSpace(card.MetricId) ? Array.Empty<string>() : new[] { card.MetricId! })
                                 .Concat((card.Placeholders ?? new List<DashboardTextPlaceholder>()).Select(item => item.MetricId ?? "")))
                    {
                        if (!string.IsNullOrWhiteSpace(metricId) && !metrics.Contains(metricId))
                            result.Warning(bundle, "external-ref", "dashboard", dashboard.Id, $"卡片「{card.Id}」引用的度量值不在包内：{metricId}");
                    }
                    if (!string.IsNullOrWhiteSpace(card.TableId) && !tables.Contains(card.TableId!))
                        result.Warning(bundle, "external-ref", "dashboard", dashboard.Id, $"卡片「{card.Id}」引用的表格不在包内：{card.TableId}");
                    if (!string.IsNullOrWhiteSpace(card.TableLayoutId) && !layouts.Contains(card.TableLayoutId!))
                        result.Warning(bundle, "external-ref", "dashboard", dashboard.Id, $"卡片「{card.Id}」引用的表格布局不在包内：{card.TableLayoutId}");
                    if (type == "param" && string.IsNullOrWhiteSpace(card.ParamName))
                        result.Error(bundle, "missing-param", "dashboard", dashboard.Id, $"参数卡片「{card.Id}」需要填写 paramName");
                    if (type == "image" && string.IsNullOrWhiteSpace(card.ImageName))
                        result.Error(bundle, "missing-image", "dashboard", dashboard.Id, $"图片卡片「{card.Id}」需要填写 imageName");
                }
            }
        }

        // ------------------------------------------------------------ alerts
        foreach (var alert in bundle.Alerts)
        {
            if (string.IsNullOrWhiteSpace(alert.MetricId))
                result.Error(bundle, "missing-metric", "alert", alert.Id, "请选择要监控的度量值");
            else if (!metrics.Contains(alert.MetricId))
                result.Warning(bundle, "external-ref", "alert", alert.Id, $"引用的度量值不在包内：{alert.MetricId}");
            if ((alert.Frequency ?? "").Trim().ToLowerInvariant() is not ("daily" or "weekly" or "monthly"))
                result.Error(bundle, "frequency", "alert", alert.Id, "频率只支持 daily / weekly / monthly");
            if (!ScheduleClock.TryParseTime(alert.Time, out _))
                result.Error(bundle, "time", "alert", alert.Id, "执行时间格式应为 HH:mm");
            CheckChannels(result, bundle, "alert", alert.Id, alert.Emails, alert.WeComWebhooks);
        }

        // ------------------------------------------------------------ schedules
        foreach (var schedule in bundle.Schedules)
        {
            if (string.IsNullOrWhiteSpace(schedule.TemplateId))
                result.Error(bundle, "missing-template", "schedule", schedule.Id, "请选择模板");
            if ((schedule.Frequency ?? "").Trim().ToLowerInvariant() is not ("daily" or "weekly" or "monthly"))
                result.Error(bundle, "frequency", "schedule", schedule.Id, "频率只支持 daily / weekly / monthly");
            if (!ScheduleClock.TryParseTime(schedule.Time, out _))
                result.Error(bundle, "time", "schedule", schedule.Id, "执行时间格式应为 HH:mm");
            foreach (var format in schedule.Formats ?? new List<string>())
            {
                if ((format ?? "").Trim().ToLowerInvariant() is not ("docx" or "pdf" or "html" or "pptx"))
                    result.Error(bundle, "format", "schedule", schedule.Id, $"输出格式只支持 docx / pdf / html / pptx：{format}");
            }
            CheckChannels(result, bundle, "schedule", schedule.Id, schedule.Emails, schedule.WeComWebhooks);
        }

        return result;
    }

    private static void CheckChannels(ContentCheckResult result, ContentBundle bundle, string kind, string? id,
        List<string>? emails, List<string>? wecom)
    {
        foreach (var email in emails ?? new List<string>())
        {
            if (email.Length > 200 || !email.Contains('@'))
                result.Error(bundle, "email", kind, id, $"收件人邮箱格式不正确：{email}");
        }
        foreach (var url in wecom ?? new List<string>())
        {
            if (NotificationChannelRules.ValidateUrl(NotificationChannels.WeCom, url) is { } error)
                result.Error(bundle, "webhook", kind, id, error);
        }
    }

    private static void GuardSql(ContentCheckResult result, ContentBundle bundle, string kind, string? id, string sql,
        bool script)
    {
        try
        {
            if (script) SqlGuard.ValidateScript(sql, "数据源自定义SQL");
            else SqlGuard.Validate(sql, "查询 SQL");
        }
        catch (Exception ex)
        {
            result.Error(bundle, "sql", kind, id, ex.Message);
        }
    }

    private static bool IsKnownType(string? rawType, out IDataSourceProvider? provider)
    {
        provider = null;
        var raw = (rawType ?? "").Trim();
        if (raw.Length == 0) return false;
        provider = DataSourceProviders.Find(raw);
        if (provider is null) return false;
        return string.Equals(provider.Id, raw, StringComparison.OrdinalIgnoreCase) ||
               provider.Aliases.Any(alias => string.Equals(alias, raw, StringComparison.OrdinalIgnoreCase));
    }

    private static void CheckIds(ContentCheckResult result, ContentBundle bundle, string kind,
        IEnumerable<(string? Id, string? Name)> items)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (id, name) in items)
        {
            var trimmed = (id ?? "").Trim();
            if (trimmed.Length == 0)
            {
                result.Error(bundle, "missing-id", kind, null, "缺少 id");
                continue;
            }
            if (!IdPattern.IsMatch(trimmed))
                result.Error(bundle, "invalid-id", kind, trimmed, "ID 只能包含字母、数字、下划线和短横线（1-64 位）");
            if (!seen.Add(trimmed))
                result.Error(bundle, "duplicate-id", kind, trimmed, $"ID 重复：{trimmed}");
            if (string.IsNullOrWhiteSpace(name))
                result.Error(bundle, "missing-name", kind, trimmed, "名称不能为空");
        }
    }
}

/// <summary>Advisory content lint rules (never fail validate; --strict turns warnings into failures).</summary>
public static class ContentLinter
{
    public static ContentCheckResult Lint(ContentBundle bundle)
    {
        var result = new ContentCheckResult();
        var datasourceIds = bundle.Datasources.Select(item => item.Id).Where(id => !string.IsNullOrWhiteSpace(id))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var metricIds = bundle.Metrics.Select(item => item.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Descriptions.
        foreach (var item in bundle.Datasources.Where(item => string.IsNullOrWhiteSpace(item.Description)))
            result.Warning(bundle, "missing-description", "datasource", item.Id, "建议补充 description，便于团队理解口径");
        foreach (var item in bundle.Metrics.Where(item => string.IsNullOrWhiteSpace(item.Description)))
            result.Warning(bundle, "missing-description", "metric", item.Id, "建议补充 description，便于团队理解口径");
        foreach (var item in bundle.Dashboards.Where(item => string.IsNullOrWhiteSpace(item.Description)))
            result.Warning(bundle, "missing-description", "dashboard", item.Id, "建议补充 description");

        // Duplicate names within a project.
        CheckDuplicateNames(result, bundle, "datasource", bundle.Datasources.Select(item => (item.Project, item.Id, item.Name)));
        CheckDuplicateNames(result, bundle, "metric", bundle.Metrics.Select(item => (item.Project, item.Id, item.Name)));
        CheckDuplicateNames(result, bundle, "dashboard", bundle.Dashboards.Select(item => (item.Project, item.Id, item.Name)));
        CheckDuplicateNames(result, bundle, "table", bundle.Tables.Select(item => (item.Project, item.Id, item.Name)));

        // Inline credentials.
        foreach (var source in bundle.Datasources.Where(source =>
                     !string.IsNullOrWhiteSpace(source.ConnectionString) &&
                     string.IsNullOrWhiteSpace(source.ConnectionId) &&
                     DataSourceProviders.IsDatabase(source.Type)))
            result.Warning(bundle, "embedded-credentials", "datasource", source.Id,
                "连接串明文写在数据源里，建议改用 connections + connectionId 统一管理");

        // Unused datasources.
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var metric in bundle.Metrics)
        {
            if (!string.IsNullOrWhiteSpace(metric.SourceId)) used.Add(metric.SourceId);
            foreach (var id in metric.SourceIds ?? new List<string>()) used.Add(id);
        }
        foreach (var table in bundle.Tables)
        {
            if (!string.Equals(table.SourceKind, "table", StringComparison.OrdinalIgnoreCase) &&
                !string.IsNullOrWhiteSpace(table.SourceId)) used.Add(table.SourceId);
            foreach (var id in table.SourceIds ?? new List<string>()) used.Add(id);
            foreach (var join in table.Joins ?? new List<TableJoin>())
                if (!string.Equals(join.Kind, "table", StringComparison.OrdinalIgnoreCase)) used.Add(join.SourceId);
        }
        foreach (var source in bundle.Datasources)
        {
            if (!string.Equals(source.Type, "derived", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var id in source.SourceIds ?? new List<string>()) used.Add(id);
        }
        foreach (var id in datasourceIds.Where(id => !used.Contains(id)))
            result.Warning(bundle, "unused-datasource", "datasource", id, "没有度量值 / 表格 / 派生数据源引用该数据源");

        // Unused metrics (templates are not part of the bundle, so this is advisory).
        var usedMetrics = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var dashboard in bundle.Dashboards)
        foreach (var canvas in dashboard.Canvases ?? new List<DashboardCanvas>())
        foreach (var card in canvas.Cards ?? new List<DashboardCard>())
        {
            if (!string.IsNullOrWhiteSpace(card.MetricId)) usedMetrics.Add(card.MetricId);
            foreach (var id in card.MetricIds ?? new List<string>()) usedMetrics.Add(id);
            foreach (var placeholder in card.Placeholders ?? new List<DashboardTextPlaceholder>())
                if (!string.IsNullOrWhiteSpace(placeholder.MetricId)) usedMetrics.Add(placeholder.MetricId);
        }
        foreach (var alert in bundle.Alerts)
            if (!string.IsNullOrWhiteSpace(alert.MetricId)) usedMetrics.Add(alert.MetricId);
        foreach (var id in metricIds.Where(id => !usedMetrics.Contains(id)))
            result.Warning(bundle, "unused-metric", "metric", id, "报告 / 告警未引用该度量值（模板标签引用除外）");

        // Chart capability and layout checks.
        foreach (var dashboard in bundle.Dashboards)
        foreach (var canvas in dashboard.Canvases ?? new List<DashboardCanvas>())
        {
            var cards = canvas.Cards ?? new List<DashboardCard>();
            foreach (var card in cards)
            {
                if (!string.Equals((card.Type ?? "").Trim(), "chart", StringComparison.OrdinalIgnoreCase)) continue;
                var original = card.ChartType;
                var definition = ChartRegistry.Find(original);
                if (definition is null && !string.IsNullOrWhiteSpace(original) && !ChartRegistry.Normalize(original).Equals(original, StringComparison.OrdinalIgnoreCase))
                    result.Warning(bundle, "chart-type-fallback", "dashboard", dashboard.Id,
                        $"卡片「{card.Id}」的图表类型 {original} 不受支持，将回退为柱状图");
                var caps = definition?.Capabilities ?? ChartRegistry.CapabilitiesFor(card.ChartType);
                var bindingCount = (string.IsNullOrWhiteSpace(card.MetricId) ? 0 : 1) +
                                   (card.MetricIds?.Count(id => !string.IsNullOrWhiteSpace(id)) ?? 0);
                bindingCount = Math.Max(bindingCount, card.ValueColumns?.Count(id => !string.IsNullOrWhiteSpace(id)) ?? 0);
                if (!caps.MultiSeries && bindingCount > 1)
                    result.Warning(bundle, "chart-capability", "dashboard", dashboard.Id,
                        $"卡片「{card.Id}」的图表类型 {definition?.Id ?? card.ChartType} 不支持多系列，只会使用首个系列");
                if (definition?.DataShape is "points" or "matrix" && string.IsNullOrWhiteSpace(card.TableId))
                    result.Warning(bundle, "chart-capability", "dashboard", dashboard.Id,
                        $"卡片「{card.Id}」的图表类型 {definition.Id} 需要绑定表格（tableId）");
                if (card.X < 0 || card.Y < 0 || card.X + card.W > dashboard.Width + 0.5 || card.Y + card.H > dashboard.Height + 0.5)
                    result.Warning(bundle, "card-out-of-bounds", "dashboard", dashboard.Id,
                        $"卡片「{card.Id}」超出画布范围（{dashboard.Width}×{dashboard.Height}）");
            }
            for (var i = 0; i < cards.Count; i++)
            for (var j = i + 1; j < cards.Count; j++)
            {
                var a = cards[i];
                var b = cards[j];
                var overlapX = Math.Min(a.X + a.W, b.X + b.W) - Math.Max(a.X, b.X);
                var overlapY = Math.Min(a.Y + a.H, b.Y + b.H) - Math.Max(a.Y, b.Y);
                if (overlapX > 4 && overlapY > 4)
                    result.Warning(bundle, "card-overlap", "dashboard", dashboard.Id,
                        $"卡片「{a.Id}」与「{b.Id}」在画布「{canvas.Name}」上重叠");
            }
        }

        return result;
    }

    private static void CheckDuplicateNames(ContentCheckResult result, ContentBundle bundle, string kind,
        IEnumerable<(string Project, string Id, string Name)> items)
    {
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (project, id, name) in items)
        {
            var key = ProjectDefaults.Normalize(project) + "|" + (name ?? "").Trim();
            if (string.IsNullOrWhiteSpace(name)) continue;
            if (seen.TryGetValue(key, out var first))
                result.Warning(bundle, "duplicate-name", kind, id, $"与 {first} 在项目「{ProjectDefaults.Normalize(project)}」中同名：{name}");
            else
                seen[key] = id;
        }
    }
}
