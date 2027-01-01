using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using ReportStudio.Models;
using ReportStudio.Storage;

namespace ReportStudio.BiAgent;

/// <summary>
/// Renders saved metric / table / datasource definitions into read-only Markdown mirrors under
/// <c>knowledge/notes/definitions/</c> so the knowledge base can retrieve business calibers
/// semantically across sessions. The definition store stays the single source of truth: mirrors are
/// rewritten after each save and reconciled (orphans removed) before every knowledge sync.
/// Credentials (connection strings, passwords, file paths) are never rendered.
/// </summary>
public sealed class DefinitionNoteMirror
{
    public const string ManagedRoot = "notes/definitions";
    public const string ManagedPrefix = ManagedRoot + "/";

    private static readonly Regex MetricReference = new(@"\[([^\[\]]+)\]", RegexOptions.Compiled);

    private readonly ReportStore _store;
    private readonly string _knowledgeDir;

    public DefinitionNoteMirror(ReportStore store, string knowledgeDir)
    {
        _store = store;
        _knowledgeDir = Path.GetFullPath(knowledgeDir);
    }

    public static bool IsMirroredKind(string? kind) =>
        kind is "metric" or "table" or "datasource";

    public static bool IsMirrorPath(string? path) =>
        !string.IsNullOrEmpty(path) && path.StartsWith(ManagedPrefix, StringComparison.OrdinalIgnoreCase);

    public static string RelativePath(string folder, string id) =>
        $"{ManagedRoot}/{folder}/{SafeFileId(id)}.md";

    /// <summary>Writes or updates the mirror of one saved definition. Returns true when the file changed.</summary>
    public bool SyncOne(string kind, string id)
    {
        id = (id ?? "").Trim();
        if (id.Length == 0) return false;
        switch ((kind ?? "").Trim().ToLowerInvariant())
        {
            case "metric":
            {
                var metric = _store.Metrics.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
                return metric is null
                    ? DeletePath(RelativePath("metrics", id))
                    : WriteIfChanged(RelativePath("metrics", metric.Id), RenderMetric(metric));
            }
            case "table":
            {
                var table = _store.Tables.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
                return table is null
                    ? DeletePath(RelativePath("tables", id))
                    : WriteIfChanged(RelativePath("tables", table.Id), RenderTable(table));
            }
            case "datasource":
            {
                var datasource = _store.DataSources.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
                return datasource is null
                    ? DeletePath(RelativePath("datasources", id))
                    : WriteIfChanged(RelativePath("datasources", datasource.Id), RenderDatasource(datasource));
            }
            default:
                return false;
        }
    }

    /// <summary>
    /// Regenerates every definition mirror from the definition store and removes stale files inside
    /// the managed folder. Files outside <c>knowledge/notes/definitions/</c> are never touched.
    /// </summary>
    public int ReconcileAll()
    {
        var desired = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var metric in _store.Metrics.Where(item => !string.IsNullOrWhiteSpace(item.Id)).ToList())
            desired[RelativePath("metrics", metric.Id)] = RenderMetric(metric);
        foreach (var table in _store.Tables.Where(item => !string.IsNullOrWhiteSpace(item.Id)).ToList())
            desired[RelativePath("tables", table.Id)] = RenderTable(table);
        foreach (var datasource in _store.DataSources.Where(item => !string.IsNullOrWhiteSpace(item.Id)).ToList())
            desired[RelativePath("datasources", datasource.Id)] = RenderDatasource(datasource);

        var changed = 0;
        foreach (var pair in desired)
        {
            if (WriteIfChanged(pair.Key, pair.Value)) changed++;
        }

        var root = FullPath(ManagedRoot);
        if (Directory.Exists(root))
        {
            foreach (var file in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).ToList())
            {
                var relative = Path.GetRelativePath(_knowledgeDir, file).Replace(Path.DirectorySeparatorChar, '/');
                if (desired.ContainsKey(relative)) continue;
                try
                {
                    File.Delete(file);
                    changed++;
                }
                catch
                {
                    // Best effort: a locked stale file is removed on the next reconcile.
                }
            }
            CleanupEmptyDirectories(root);
        }
        return changed;
    }

    // ------------------------------------------------------------------ rendering

    private string RenderMetric(MetricDefinition metric)
    {
        var sb = new StringBuilder();
        AppendHeader(sb, "metric", metric.Id, "度量：" + Preferred(metric.Name, metric.Id));
        sb.AppendLine("## 基本信息");
        AppendField(sb, "名称", metric.Name);
        AppendField(sb, "ID", Code(metric.Id));
        AppendField(sb, "项目", metric.Project);
        AppendField(sb, "文件夹", metric.Folder);
        AppendField(sb, "描述", metric.Description);
        sb.AppendLine();
        sb.AppendLine("## 口径");
        if (metric.IsSql)
        {
            sb.AppendLine("- 口径类型：SQL 度量");
            AppendSources(sb, metric.SourceIds, metric.SourceId);
            sb.AppendLine();
            sb.AppendLine("```sql");
            sb.AppendLine((metric.Sql ?? "").Trim());
            sb.AppendLine("```");
        }
        else if (metric.IsDerived)
        {
            sb.AppendLine("- 口径类型：派生度量（基于其它度量）");
            AppendField(sb, "公式", Code(metric.Expression));
            var references = ResolveMetricReferences(metric.Expression);
            if (references.Count > 0) AppendField(sb, "引用度量", string.Join("、", references));
        }
        else
        {
            sb.AppendLine("- 口径类型：基础聚合度量");
            AppendField(sb, "聚合方式", Aggregation(metric.Agg, metric.Field));
            AppendField(sb, "数据源", SourceLabel(metric.SourceId));
        }
        if (!string.IsNullOrWhiteSpace(metric.GroupBy))
        {
            AppendField(sb, "分组字段", Code(metric.GroupBy));
            sb.AppendLine("- 说明：按分组字段返回多行序列，用于图表与分组分析。");
        }
        AppendFilters(sb, "过滤条件", metric.Filters);
        if (!string.IsNullOrWhiteSpace(metric.OrderBy))
            AppendField(sb, "排序", Code(metric.OrderBy) + (metric.Descending ? " 降序" : " 升序"));
        AppendField(sb, "显示格式", metric.Format);
        AppendField(sb, "单位", metric.Unit);
        return sb.ToString();
    }

    private string RenderTable(TableDefinition table)
    {
        var sb = new StringBuilder();
        AppendHeader(sb, "table", table.Id, "表格：" + Preferred(table.Name, table.Id));
        sb.AppendLine("## 基本信息");
        AppendField(sb, "名称", table.Name);
        AppendField(sb, "ID", Code(table.Id));
        AppendField(sb, "项目", table.Project);
        AppendField(sb, "文件夹", table.Folder);
        AppendField(sb, "描述", table.Description);
        sb.AppendLine();
        sb.AppendLine("## 结构");
        if (table.IsSql)
        {
            sb.AppendLine("- 类型：SQL 表格");
            AppendSources(sb, table.SourceIds, table.SourceId);
            sb.AppendLine();
            sb.AppendLine("```sql");
            sb.AppendLine((table.Sql ?? "").Trim());
            sb.AppendLine("```");
        }
        else
        {
            sb.AppendLine("- 类型：结构化表格");
            AppendField(sb, "来源", SourceLabel(table.SourceId, table.SourceKind));
            AppendField(sb, "分组字段", string.IsNullOrWhiteSpace(table.GroupBy) ? "" : Code(table.GroupBy));
        }
        if (table.Columns.Count > 0)
        {
            sb.AppendLine("- 列：");
            foreach (var column in table.Columns)
            {
                if (string.IsNullOrWhiteSpace(column.Name)) continue;
                string spec;
                if (column.IsExpression) spec = "表达式 " + Code(column.Expression);
                else if (column.IsAgg) spec = "聚合 " + Aggregation(column.Agg, column.Field);
                else spec = "字段 " + Code(column.Field);
                var extra = new List<string>();
                if (!string.IsNullOrWhiteSpace(column.Format)) extra.Add("格式 " + column.Format.Trim());
                if (column.Filters.Count > 0) extra.Add("条件 " + string.Join("；", column.Filters.Select(FormatFilter)));
                sb.Append("  - ").Append(column.Name.Trim()).Append("：").Append(spec);
                if (extra.Count > 0) sb.Append("（").Append(string.Join("，", extra)).Append("）");
                sb.AppendLine();
            }
        }
        AppendFilters(sb, "过滤条件", table.Filters);
        if (!string.IsNullOrWhiteSpace(table.OrderBy))
            AppendField(sb, "排序", Code(table.OrderBy) + (table.Descending ? " 降序" : " 升序"));
        if (table.Limit is > 0) AppendField(sb, "行数上限", table.Limit.Value.ToString());
        if (table.Joins.Count > 0)
        {
            sb.AppendLine("- 关联：");
            foreach (var join in table.Joins)
            {
                if (string.IsNullOrWhiteSpace(join.SourceId)) continue;
                var on = join.On.Count == 0
                    ? ""
                    : " ON " + string.Join(" AND ", join.On.Select(pair => $"{pair.Left} = {pair.Right}"));
                sb.Append("  - ").Append(string.IsNullOrWhiteSpace(join.Type) ? "inner" : join.Type).Append(" join ")
                    .Append(SourceLabel(join.SourceId, join.Kind)).Append(on).AppendLine();
            }
        }
        AppendField(sb, "数字格式", table.NumberFormat);
        return sb.ToString();
    }

    private string RenderDatasource(DataSourceDefinition datasource)
    {
        var sb = new StringBuilder();
        AppendHeader(sb, "datasource", datasource.Id, "数据源：" + Preferred(datasource.Name, datasource.Id));
        sb.AppendLine("## 基本信息");
        AppendField(sb, "名称", datasource.Name);
        AppendField(sb, "ID", Code(datasource.Id));
        AppendField(sb, "项目", datasource.Project);
        AppendField(sb, "文件夹", datasource.Folder);
        AppendField(sb, "描述", datasource.Description);
        AppendField(sb, "类型", datasource.Type);
        sb.AppendLine();
        sb.AppendLine("## 数据范围");
        AppendField(sb, "所属连接", ConnectionLabel(datasource.ConnectionId));
        if (datasource.SourceIds.Count > 0) AppendSources(sb, datasource.SourceIds, null);
        AppendField(sb, "数据表", Code(datasource.Table));
        AppendField(sb, "工作表", datasource.Sheet);
        if (datasource.Columns.Count > 0)
            AppendField(sb, "列", string.Join("、", datasource.Columns
                .Where(column => !string.IsNullOrWhiteSpace(column.Name))
                .Select(column => string.IsNullOrWhiteSpace(column.Type) ? column.Name : $"{column.Name}（{column.Type}）")));
        if (datasource.SelectedColumns.Count > 0)
            AppendField(sb, "保留列", string.Join("、", datasource.SelectedColumns));
        if (datasource.GroupBy.Count > 0)
            AppendField(sb, "预聚合分组", string.Join("、", datasource.GroupBy));
        if (datasource.Aggregates.Count > 0)
            AppendField(sb, "预聚合列", string.Join("、", datasource.Aggregates.Select(agg =>
                Aggregation(agg.Function, agg.Field) + (string.IsNullOrWhiteSpace(agg.Alias) ? "" : " AS " + agg.Alias))));
        AppendFilters(sb, "过滤条件", datasource.Filters);
        if (datasource.MaxRows is > 0) AppendField(sb, "行数上限", datasource.MaxRows.Value.ToString());
        var sql = !string.IsNullOrWhiteSpace(datasource.DbSql) ? datasource.DbSql : datasource.CustomSql;
        if (!string.IsNullOrWhiteSpace(sql))
        {
            sb.AppendLine();
            sb.AppendLine("```sql");
            sb.AppendLine(sql.Trim());
            sb.AppendLine("```");
        }
        return sb.ToString();
    }

    private void AppendHeader(StringBuilder sb, string kind, string id, string title)
    {
        sb.Append("<!-- biagent:definition kind=").Append(kind).Append(" id=").Append(CommentSafe(id)).AppendLine(" -->");
        sb.Append("# ").AppendLine(title);
        sb.AppendLine();
        sb.AppendLine("> 本文件由 BI Agent 根据工作区已保存的定义自动生成，仅作知识库检索镜像，请勿手工修改；最新口径以定义本身为准。");
        sb.AppendLine();
    }

    private static void AppendField(StringBuilder sb, string label, string? value)
    {
        var text = OneLine(value);
        if (text.Length == 0) return;
        sb.Append("- ").Append(label).Append("：").AppendLine(text);
    }

    private static void AppendFilters(StringBuilder sb, string label, List<FilterDefinition>? filters)
    {
        if (filters is not { Count: > 0 }) return;
        var text = string.Join("；", filters.Select(FormatFilter).Where(item => item.Length > 0));
        if (text.Length > 0) sb.Append("- ").Append(label).Append("：").AppendLine(text);
    }

    private static string FormatFilter(FilterDefinition filter)
    {
        var field = (filter.Field ?? "").Trim();
        if (field.Length == 0) return "";
        var op = (filter.Operator ?? "").Trim();
        var value = OneLine(filter.Value);
        return (op.Length == 0 ? field : $"{field} {op}") + (value.Length == 0 ? "" : " " + value);
    }

    private void AppendSources(StringBuilder sb, IEnumerable<string>? sourceIds, string? primary)
    {
        var ids = new List<string>();
        if (!string.IsNullOrWhiteSpace(primary)) ids.Add(primary.Trim());
        if (sourceIds is not null)
            ids.AddRange(sourceIds.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()));
        ids = ids.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ids.Count == 0) return;
        AppendField(sb, "数据源", string.Join("、", ids.Select(id => SourceLabel(id))));
    }

    private string SourceLabel(string? id, string? kind = null)
    {
        var key = (id ?? "").Trim();
        if (key.Length == 0) return "";
        if (!string.Equals(kind, "table", StringComparison.OrdinalIgnoreCase))
        {
            var datasource = _store.DataSources.FirstOrDefault(item => string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase));
            if (datasource is not null) return Named(datasource.Name, datasource.Id);
        }
        var table = _store.Tables.FirstOrDefault(item => string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase));
        if (table is not null && string.Equals(kind, "table", StringComparison.OrdinalIgnoreCase))
            return Named(table.Name, table.Id);
        return Code(key);
    }

    private string ConnectionLabel(string? connectionId)
    {
        var key = (connectionId ?? "").Trim();
        if (key.Length == 0) return "";
        var connection = _store.DatabaseConnections.FirstOrDefault(item =>
            string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase));
        return connection is null ? Code(key) : Named(connection.Name, connection.Id);
    }

    private List<string> ResolveMetricReferences(string? expression)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(expression)) return result;
        foreach (Match match in MetricReference.Matches(expression))
        {
            var id = match.Groups[1].Value.Trim();
            if (id.Length == 0) continue;
            var metric = _store.Metrics.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            var label = metric is null ? IdLabel(id) : Named(metric.Name, metric.Id);
            if (!result.Contains(label, StringComparer.OrdinalIgnoreCase)) result.Add(label);
        }
        return result;
    }

    private static string Aggregation(string? agg, string? field)
    {
        var function = (agg ?? "").Trim();
        if (function.Length == 0) return "";
        var column = string.IsNullOrWhiteSpace(field) ? "*" : field.Trim();
        return $"{function}({column})";
    }

    private static string Preferred(string? name, string id)
    {
        var text = OneLine(name);
        return text.Length > 0 ? text : (string.IsNullOrWhiteSpace(id) ? "未命名" : id.Trim());
    }

    private static string Named(string? name, string id)
    {
        var label = OneLine(name);
        return label.Length == 0 ? IdLabel(id) : $"{label}（{Code(id)}）";
    }

    private static string IdLabel(string id) => Code(id);

    private static string Code(string? value)
    {
        var text = OneLine(value);
        return text.Length == 0 ? "" : "`" + text.Replace("`", "'") + "`";
    }

    private static string OneLine(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var text = value.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();
        while (text.Contains("  ", StringComparison.Ordinal)) text = text.Replace("  ", " ", StringComparison.Ordinal);
        return text;
    }

    private static string CommentSafe(string? id) =>
        (id ?? "").Replace("--", "-").Replace(">", "").Replace("\n", " ").Replace("\r", " ").Trim();

    // ------------------------------------------------------------------ files

    private string FullPath(string relative) =>
        Path.Combine(_knowledgeDir, relative.Replace('/', Path.DirectorySeparatorChar));

    private bool WriteIfChanged(string relative, string content)
    {
        var full = FullPath(relative);
        if (File.Exists(full))
        {
            try
            {
                if (string.Equals(File.ReadAllText(full), content, StringComparison.Ordinal)) return false;
            }
            catch
            {
                // Unreadable mirror: overwrite it below.
            }
        }
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content, new UTF8Encoding(false));
        return true;
    }

    private bool DeletePath(string relative)
    {
        var full = FullPath(relative);
        if (!File.Exists(full)) return false;
        try
        {
            File.Delete(full);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static void CleanupEmptyDirectories(string root)
    {
        try
        {
            foreach (var directory in Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)
                         .OrderByDescending(path => path.Length).ToList())
            {
                if (Directory.EnumerateFileSystemEntries(directory).Any()) continue;
                Directory.Delete(directory);
            }
        }
        catch
        {
            // Leaving an empty folder is harmless.
        }
    }

    /// <summary>File-name-safe id that stays stable for normal ids and disambiguates sanitised ones.</summary>
    public static string SafeFileId(string? id)
    {
        var raw = (id ?? "").Trim();
        var builder = new StringBuilder();
        foreach (var ch in raw)
        {
            if (char.IsLetterOrDigit(ch) || ch is '_' or '-' or '.') builder.Append(ch);
            else builder.Append('_');
        }
        var cleaned = builder.ToString().Trim('.');
        if (cleaned.Length == 0) cleaned = "unnamed";
        if (cleaned.Length > 80) cleaned = cleaned[..80];
        if (!string.Equals(cleaned, raw, StringComparison.Ordinal))
        {
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
            cleaned += "-" + hash[..6];
        }
        return cleaned;
    }
}
