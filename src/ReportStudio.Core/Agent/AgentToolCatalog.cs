using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ReportStudio.Data;
using ReportStudio.Docx;
using ReportStudio.Localization;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Storage;
using ReportStudio.Tables;

namespace ReportStudio.Agent;

/// <summary>
/// Tools available to the AI assistant. Every data-reading tool calls the same scoped
/// ReportStudio services as the REST API, so tenant isolation, row-level security and the
/// deterministic engines apply automatically; nothing is computed by the model itself.
/// </summary>
public sealed class AgentToolCatalog
{
    private readonly ReportStore _store;
    private readonly XlsxService _xlsx;
    private readonly MetricEngine _metrics;
    private readonly TableEngine _tables;
    private readonly List<AgentTool> _tools;
    private readonly Dictionary<string, AgentTool> _byName;
    private readonly List<AgentToolSpec> _specs;

    public AgentToolCatalog(ReportStore store, XlsxService xlsx, MetricEngine metrics, TableEngine tables)
    {
        _store = store;
        _xlsx = xlsx;
        _metrics = metrics;
        _tables = tables;
        _tools = BuildTools();
        _byName = _tools.ToDictionary(tool => tool.Name, StringComparer.OrdinalIgnoreCase);
        _specs = _tools.Select(tool => tool.ToSpec()).ToList();
    }

    public IReadOnlyList<AgentTool> Tools => _tools;
    public IReadOnlyList<AgentToolSpec> Specs => _specs;

    public AgentTool? Find(string name) =>
        _byName.TryGetValue(name, out var tool) ? tool : null;

    private List<AgentTool> BuildTools() => new()
    {
        new AgentTool
        {
            Name = "list_definitions",
            Title = "查看工作区定义",
            Description = "List the workspace's definitions (datasources, metrics, tables, templates, dashboards, parameters, projects and shared database connections) with ids, names, projects and brief metadata. Use this first to discover ids and available datasources/metrics.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "kind": {"type": "string", "enum": ["all", "datasource", "metric", "table", "template", "dashboard", "parameter", "project", "connection"], "description": "Definition kind to list; default all."},
                "project": {"type": "string", "description": "Optional exact project name filter."},
                "search": {"type": "string", "description": "Optional case-insensitive substring filter on id/name/description."}
              }
            }
            """,
            Execute = (args, _) => Task.FromResult(ListDefinitions(args))
        },
        new AgentTool
        {
            Name = "get_definition",
            Title = "读取定义详情",
            Description = "Read one definition by id (or exact name) for detailed modeling or report/dashboard analysis. Datasource results include columns and SQL but never connection strings or inline rows. Dashboard results are a compact summary (cards and bindings).",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "kind": {"type": "string", "enum": ["datasource", "metric", "table", "template", "dashboard", "parameter", "project", "connection"], "description": "Definition kind."},
                "id": {"type": "string", "description": "Definition id (or exact name)."}
              },
              "required": ["kind", "id"]
            }
            """,
            Execute = (args, _) => Task.FromResult(GetDefinition(args))
        },
        new AgentTool
        {
            Name = "preview_datasource",
            Title = "预览数据源",
            Description = "Read up to `limit` rows from a datasource through ReportStudio's data engine with the caller's row-level security applied. Returns actual column names/types, rows and total row count. Prefer this (or run_query) over guessing column names.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "id": {"type": "string", "description": "Datasource id or exact name."},
                "parameters": {"type": "object", "description": "Optional report parameter values (values are strings)."},
                "limit": {"type": "integer", "description": "Rows to return, 1-50 (default 20)."}
              },
              "required": ["id"]
            }
            """,
            Execute = (args, _) => Task.FromResult(PreviewDatasource(args))
        },
        new AgentTool
        {
            Name = "evaluate_metric",
            Title = "计算度量值",
            Description = "Evaluate a stored metric using ReportStudio's metric engine (parameters, filters, SQL/derived expressions and RLS included). Returns the deterministic value/display and, for series metrics, categories and values.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "id": {"type": "string", "description": "Metric id or exact name."},
                "parameters": {"type": "object", "description": "Optional report parameter values."}
              },
              "required": ["id"]
            }
            """,
            Execute = (args, _) => Task.FromResult(EvaluateMetric(args))
        },
        new AgentTool
        {
            Name = "preview_table",
            Title = "预览表格",
            Description = "Build a stored ReportStudio table (detail, grouped summary or SQL table) with the caller's RLS applied and return columns plus a row preview. Use it to verify the numbers behind a report/dashboard answer.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "id": {"type": "string", "description": "Table id or exact name."},
                "parameters": {"type": "object", "description": "Optional report parameter values."},
                "limit": {"type": "integer", "description": "Rows to return, 1-50 (default 20)."}
              },
              "required": ["id"]
            }
            """,
            Execute = (args, _) => Task.FromResult(PreviewTable(args))
        },
        new AgentTool
        {
            Name = "run_query",
            Title = "执行只读查询",
            Description = "Ad-hoc deterministic data question: loads the given datasources into a fresh read-only DuckDB session (RLS-filtered per datasource) and runs one SELECT/WITH query. Reference each datasource as a view named exactly by its id (quote it), e.g. FROM \"ds_devices\". External files are disabled. Results are limited to `limit` rows (max 100); aggregate or filter instead of selecting everything. Raw SQL placeholders like {{p:Name}} are not substituted here — write literal values.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "sourceIds": {"type": "array", "items": {"type": "string"}, "description": "Datasource ids (or names) to load, max 8. Views are named by datasource id."},
                "sql": {"type": "string", "description": "One read-only DuckDB SELECT or WITH statement. Reference loaded datasources by quoted id."},
                "parameters": {"type": "object", "description": "Optional datasource parameter values (strings) used while loading the sources."},
                "limit": {"type": "integer", "description": "Max rows to return, 1-100 (default 30)."}
              },
              "required": ["sourceIds", "sql"]
            }
            """,
            Execute = (args, _) => Task.FromResult(RunQuery(args))
        },
        new AgentTool
        {
            Name = "test_definition",
            Title = "校验建模草稿",
            Description = "Evaluate an unsaved MetricDefinition or TableDefinition against the real engines (RLS applied) without saving it. Use this to check field names, formulas and output shape before calling draft_definition.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "kind": {"type": "string", "enum": ["metric", "table"], "description": "Draft kind."},
                "definition": {"type": "object", "description": "MetricDefinition or TableDefinition JSON object."},
                "parameters": {"type": "object", "description": "Optional report parameter values."},
                "limit": {"type": "integer", "description": "For tables: preview rows, 1-30 (default 10)."}
              },
              "required": ["kind", "definition"]
            }
            """,
            Execute = (args, _) => Task.FromResult(TestDefinition(args))
        },
        new AgentTool
        {
            Name = "draft_definition",
            Title = "生成建模草稿",
            Description = "Create a reviewable definition draft artifact (metric, table, datasource or dashboard) for the user to confirm and save in the UI. This does NOT save anything. The definition must contain at least id and name; include version when updating an existing definition. Call test_definition first for metric/table drafts.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "kind": {"type": "string", "enum": ["metric", "table", "datasource", "dashboard"], "description": "Definition kind."},
                "definition": {"type": "object", "description": "Complete definition JSON object matching ReportStudio's schema."},
                "summary": {"type": "string", "description": "Short explanation shown on the draft card."}
              },
              "required": ["kind", "definition"]
            }
            """,
            Execute = (args, _) => Task.FromResult(DraftDefinition(args))
        },
        new AgentTool
        {
            Name = "create_template_draft",
            Title = "生成模板初稿",
            Description = "Generate a downloadable HTML or DOCX template draft artifact (not saved yet; the user can save it as a template). For html pass complete self-contained HTML with ReportStudio placeholders. For docx pass a Markdown outline (headings, paragraphs, '- ' bullets, pipe tables); the server converts it to a real .docx and preserves literal tags like {{m:id}} / {{#t:tableId}}.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "title": {"type": "string", "description": "Template title (used as the file name and suggested template name)."},
                "format": {"type": "string", "enum": ["html", "docx"], "description": "Template draft format."},
                "content": {"type": "string", "description": "HTML source for html; Markdown outline for docx."},
                "project": {"type": "string", "description": "Optional project name; defaults to the default project."},
                "summary": {"type": "string", "description": "Optional short description shown on the draft card."}
              },
              "required": ["title", "format", "content"]
            }
            """,
            Execute = (args, _) => Task.FromResult(CreateTemplateDraft(args))
        }
    };

    // ---------------------------------------------------------------- catalog

    private AgentToolResult ListDefinitions(JsonElement args)
    {
        var kind = (ArgString(args, "kind") ?? "all").Trim().ToLowerInvariant();
        if (kind.Length == 0) kind = "all";
        if (kind is not ("all" or "datasource" or "metric" or "table" or "template" or "dashboard" or "parameter" or "project" or "connection"))
            throw new InvalidOperationException(Loc.T("不支持的查询类型：{0}", kind));
        var project = (ArgString(args, "project") ?? "").Trim();
        var search = (ArgString(args, "search") ?? "").Trim();
        bool Has(string value) => kind == "all" || kind == value;
        bool ProjectOk(string? value) => project.Length == 0 || string.Equals((value ?? "").Trim(), project, StringComparison.OrdinalIgnoreCase);
        bool SearchOk(params string?[] values) =>
            search.Length == 0 || values.Any(value => !string.IsNullOrWhiteSpace(value) && value.Contains(search, StringComparison.OrdinalIgnoreCase));

        var result = new Dictionary<string, object?>();
        if (Has("datasource"))
        {
            result["datasources"] = _store.DataSources
                .Where(item => ProjectOk(item.Project) && SearchOk(item.Id, item.Name, item.Description))
                .Select(item => new
                {
                    id = item.Id,
                    name = item.Name,
                    project = item.Project,
                    type = item.Type,
                    description = item.Description,
                    columns = (item.Columns ?? new List<DataSourceColumn>())
                        .Where(column => !string.IsNullOrWhiteSpace(column.Name))
                        .Select(column => new { name = column.Name, type = column.Type })
                        .ToList()
                }).ToList();
        }
        if (Has("metric"))
        {
            result["metrics"] = _store.Metrics
                .Where(item => ProjectOk(item.Project) && SearchOk(item.Id, item.Name, item.Description))
                .Select(item => new
                {
                    id = item.Id,
                    name = item.Name,
                    project = item.Project,
                    description = item.Description,
                    kind = item.IsSql ? "sql" : item.IsDerived ? "derived" : item.IsSeries ? "series" : "aggregate",
                    sourceId = item.SourceId,
                    agg = item.Agg,
                    field = item.Field,
                    groupBy = item.GroupBy,
                    format = item.Format,
                    unit = item.Unit
                }).ToList();
        }
        if (Has("table"))
        {
            result["tables"] = _store.Tables
                .Where(item => ProjectOk(item.Project) && SearchOk(item.Id, item.Name, item.Description))
                .Select(item => new
                {
                    id = item.Id,
                    name = item.Name,
                    project = item.Project,
                    description = item.Description,
                    sourceId = item.SourceId,
                    kind = item.IsSql ? "sql" : item.IsGrouped ? "grouped" : "detail",
                    columnCount = item.Columns?.Count ?? 0,
                    hasJoins = (item.Joins?.Count ?? 0) > 0,
                    limit = item.Limit
                }).ToList();
        }
        if (Has("template"))
        {
            result["templates"] = _store.Templates
                .Where(item => ProjectOk(item.Project) && SearchOk(item.Id, item.Name, item.Description))
                .Select(item => new
                {
                    id = item.Id,
                    name = item.Name,
                    project = item.Project,
                    type = item.Type,
                    description = item.Description
                }).ToList();
        }
        if (Has("dashboard"))
        {
            result["dashboards"] = _store.Dashboards
                .Where(item => ProjectOk(item.Project) && SearchOk(item.Id, item.Name, item.Description))
                .Select(item => new
                {
                    id = item.Id,
                    name = item.Name,
                    project = item.Project,
                    description = item.Description,
                    canvasCount = item.Canvases?.Count ?? 0,
                    cardCount = (item.Canvases ?? new List<DashboardCanvas>()).Sum(canvas => canvas.Cards?.Count ?? 0)
                }).ToList();
        }
        if (Has("parameter"))
        {
            result["parameters"] = _store.Parameters
                .Where(item => ProjectOk(item.Project) && SearchOk(item.Id, item.Name, item.Description))
                .Select(item => new
                {
                    id = item.Id,
                    name = item.Name,
                    project = item.Project,
                    type = item.Type,
                    optional = item.Optional,
                    defaultValue = item.DefaultValue,
                    description = item.Description
                }).ToList();
        }
        if (Has("project"))
        {
            result["projects"] = _store.Projects
                .Where(item => SearchOk(item.Id, item.Name, item.Description))
                .Select(item => new { id = item.Id, name = item.Name, description = item.Description }).ToList();
        }
        if (Has("connection"))
        {
            result["connections"] = _store.DatabaseConnections
                .Where(item => ProjectOk(item.Project) && SearchOk(item.Id, item.Name, item.Description))
                .Select(item => new { id = item.Id, name = item.Name, project = item.Project, type = item.Type, description = item.Description })
                .ToList();
        }

        var total = result.Values.OfType<System.Collections.ICollection>().Sum(items => items.Count);
        return Ok(result, Loc.T("返回 {0} 项", total));
    }

    private AgentToolResult GetDefinition(JsonElement args)
    {
        var kind = (ArgString(args, "kind") ?? "").Trim().ToLowerInvariant();
        var key = (ArgString(args, "id") ?? "").Trim();
        if (key.Length == 0) throw new InvalidOperationException(Loc.T("请提供要查看的定义 id"));
        object? definition;
        string name;
        switch (kind)
        {
            case "datasource":
                var datasource = FindSource(key) ?? throw new InvalidOperationException(Loc.T("数据源不存在：{0}", key));
                definition = SafeDataSource(datasource);
                name = datasource.Name;
                break;
            case "metric":
                var metric = FindMetric(key) ?? throw new InvalidOperationException(Loc.T("度量值不存在：{0}", key));
                definition = metric;
                name = metric.Name;
                break;
            case "table":
                var table = FindTable(key) ?? throw new InvalidOperationException(Loc.T("表格不存在：{0}", key));
                definition = table;
                name = table.Name;
                break;
            case "template":
                var template = _store.Templates.FirstOrDefault(item =>
                                   string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) ||
                                   string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase))
                               ?? throw new InvalidOperationException(Loc.T("模板不存在：{0}", key));
                definition = template;
                name = template.Name;
                break;
            case "dashboard":
                var dashboard = _store.Dashboards.FirstOrDefault(item =>
                                    string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase))
                                ?? throw new InvalidOperationException(Loc.T("看板不存在：{0}", key));
                definition = SafeDashboard(dashboard);
                name = dashboard.Name;
                break;
            case "parameter":
                var parameter = _store.Parameters.FirstOrDefault(item =>
                                    string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) ||
                                    string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase))
                                ?? throw new InvalidOperationException(Loc.T("参数不存在：{0}", key));
                definition = parameter;
                name = parameter.Name;
                break;
            case "project":
                var project = _store.Projects.FirstOrDefault(item =>
                                  string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase))
                              ?? throw new InvalidOperationException(Loc.T("项目不存在：{0}", key));
                definition = project;
                name = project.Name;
                break;
            case "connection":
                var connection = _store.DatabaseConnections.FirstOrDefault(item =>
                                     string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase))
                                 ?? throw new InvalidOperationException(Loc.T("连接配置不存在：{0}", key));
                // Never expose database credentials to the model.
                definition = new
                {
                    id = connection.Id,
                    name = connection.Name,
                    project = connection.Project,
                    type = connection.Type,
                    description = connection.Description,
                    hasConnectionString = !string.IsNullOrWhiteSpace(connection.ConnectionString),
                    hasFile = !string.IsNullOrWhiteSpace(connection.FilePath)
                };
                name = connection.Name;
                break;
            default:
                throw new InvalidOperationException(Loc.T("不支持的定义类型：{0}", kind));
        }

        return Ok(new Dictionary<string, object?> { ["kind"] = kind, ["definition"] = definition }, name);
    }

    private static object SafeDataSource(DataSourceDefinition source) => new Dictionary<string, object?>
    {
        ["id"] = source.Id,
        ["name"] = source.Name,
        ["project"] = source.Project,
        ["folder"] = source.Folder,
        ["type"] = source.Type,
        ["description"] = source.Description,
        ["sheet"] = source.Sheet,
        ["headerRow"] = source.HeaderRow,
        ["headerRowCount"] = source.HeaderRowCount,
        ["sourceIds"] = source.SourceIds,
        ["files"] = source.ExcelFiles.Select(Path.GetFileName).Where(name => !string.IsNullOrWhiteSpace(name)).ToList(),
        ["table"] = source.IsDatabase ? source.Table : null,
        ["dbSql"] = source.IsDatabase ? source.DbSql : null,
        ["customSql"] = source.CustomSql,
        ["columns"] = (source.Columns ?? new List<DataSourceColumn>())
            .Where(column => !string.IsNullOrWhiteSpace(column.Name))
            .Select(column => new { name = column.Name, type = column.Type }).ToList(),
        ["inlineColumns"] = source.IsInline
            ? (source.InlineColumns ?? new List<InlineColumn>()).Select(column => new { name = column.Name, type = column.Type }).ToList()
            : null,
        ["computedColumns"] = source.ComputedColumns,
        ["selectedColumns"] = source.SelectedColumns,
        ["filters"] = source.Filters,
        ["groupBy"] = source.GroupBy,
        ["aggregates"] = source.Aggregates,
        ["rowFilterSql"] = source.RowFilterSql,
        ["hasInlineRows"] = source.IsInline && (source.InlineRows?.Count ?? 0) > 0,
        ["hasConnectionString"] = !string.IsNullOrWhiteSpace(source.ConnectionString),
        ["hasSharedConnection"] = !string.IsNullOrWhiteSpace(source.ConnectionId)
    };

    private static object SafeDashboard(DashboardDefinition dashboard) => new
    {
        id = dashboard.Id,
        name = dashboard.Name,
        project = dashboard.Project,
        folder = dashboard.Folder,
        description = dashboard.Description,
        width = dashboard.Width,
        height = dashboard.Height,
        unit = dashboard.Unit,
        @params = dashboard.Params,
        canvases = (dashboard.Canvases ?? new List<DashboardCanvas>()).Select(canvas => new
        {
            id = canvas.Id,
            name = canvas.Name,
            description = canvas.Description,
            isStart = canvas.IsStart,
            cards = (canvas.Cards ?? new List<DashboardCard>()).Select(card => new
            {
                id = card.Id,
                type = card.Type,
                title = card.Title,
                x = card.X,
                y = card.Y,
                w = card.W,
                h = card.H,
                metricId = card.MetricId,
                metricIds = card.MetricIds,
                tableId = card.TableId,
                tableLayoutId = card.TableLayoutId,
                chartType = card.ChartType,
                maxRows = card.MaxRows,
                categoryColumn = card.CategoryColumn,
                seriesColumn = card.SeriesColumn,
                valueColumn = card.ValueColumn,
                valueColumns = card.ValueColumns,
                xColumn = card.XColumn,
                yColumn = card.YColumn,
                labelColumn = card.LabelColumn,
                paramName = card.ParamName,
                text = card.Text is null ? null : AgentJson.Truncate(card.Text, 300)
            }).ToList()
        }).ToList()
    };

    // ---------------------------------------------------------------- data tools

    private AgentToolResult PreviewDatasource(JsonElement args)
    {
        var key = (ArgString(args, "id") ?? "").Trim();
        var source = FindSource(key) ?? throw new InvalidOperationException(Loc.T("数据源不存在：{0}", key));
        var limit = Math.Clamp(ArgInt(args, "limit", 20), 1, 50);
        var parameters = ArgParameters(args);
        var preview = _xlsx.Preview(source, limit, parameters);
        var payload = new Dictionary<string, object?>
        {
            ["datasource"] = new { id = source.Id, name = source.Name, project = source.Project, type = source.Type },
            ["columns"] = preview.Columns.Select(column => new { name = column.Name, type = column.Type }).ToList(),
            ["rows"] = preview.Rows,
            ["totalRows"] = preview.TotalRows,
            ["returnedRows"] = preview.Rows.Count,
            ["warnings"] = preview.Warnings
        };
        var summary = Loc.T("数据源「{0}」预览：{1} 行（共 {2} 行）", source.Name, preview.Rows.Count, preview.TotalRows);
        return Ok(payload, summary);
    }

    private AgentToolResult EvaluateMetric(JsonElement args)
    {
        var key = (ArgString(args, "id") ?? "").Trim();
        var metric = FindMetric(key) ?? throw new InvalidOperationException(Loc.T("度量值不存在：{0}", key));
        var parameters = ArgParameters(args);
        using var db = new DuckDbSession();
        var result = _metrics.Evaluate(metric.Id, db, parameters);
        var payload = MetricPayload(result, metric, parameters);
        return Ok(payload, Loc.T("度量值「{0}」：{1}", result.Name, result.Display));
    }

    private AgentToolResult PreviewTable(JsonElement args)
    {
        var key = (ArgString(args, "id") ?? "").Trim();
        var table = FindTable(key) ?? throw new InvalidOperationException(Loc.T("表格不存在：{0}", key));
        var parameters = ArgParameters(args);
        var limit = Math.Clamp(ArgInt(args, "limit", 20), 1, 50);
        using var db = new DuckDbSession();
        var data = _tables.Build(table.Id, db, parameters);
        var payload = TablePayload(data, limit);
        var summary = Loc.T("表格「{0}」预览：{1} 行（共 {2} 行）", table.Name,
            payload["returnedRows"], payload["totalRows"]);
        return Ok(payload, summary);
    }

    private AgentToolResult RunQuery(JsonElement args)
    {
        var sourceKeys = ArgStringList(args, "sourceIds");
        if (sourceKeys.Count == 0) throw new InvalidOperationException(Loc.T("run_query 需要 sourceIds（至少一个数据源 id）"));
        if (sourceKeys.Count > 8) throw new InvalidOperationException(Loc.T("run_query 一次最多加载 8 个数据源"));
        var validated = SqlGuard.Validate(ArgString(args, "sql"), "AI 查询");
        var parameters = ArgParameters(args);
        var limit = Math.Clamp(ArgInt(args, "limit", 30), 1, 100);

        var sources = new List<DataSourceDefinition>();
        foreach (var key in sourceKeys.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var source = FindSource(key) ?? throw new InvalidOperationException(Loc.T("数据源不存在：{0}", key));
            if (!sources.Any(item => string.Equals(item.Id, source.Id, StringComparison.OrdinalIgnoreCase)))
                sources.Add(source);
        }

        var warnings = new List<string>();
        using var db = new DuckDbSession();
        foreach (var source in sources)
        {
            var table = _xlsx.Read(source, parameters);
            db.EnsureTable(source.Id, table);
            warnings.AddRange(table.Warnings.Where(warning => !string.IsNullOrWhiteSpace(warning)).Take(10));
        }

        // A view lets us enforce a row cap while still supporting CTEs and ORDER BY in the generated SQL.
        db.ExecuteScript("CREATE OR REPLACE TEMP VIEW __agent_query AS " + validated);
        var (columns, rows) = db.Table($"SELECT * FROM __agent_query LIMIT {limit + 1}");
        var truncated = rows.Count > limit;
        if (truncated) rows = rows.Take(limit).ToList();
        var jsonRows = rows.Select(row => row.Select(XlsxService.ToJsonValue).ToArray()).ToList();

        var payload = new Dictionary<string, object?>
        {
            ["sourceIds"] = sources.Select(source => source.Id).ToList(),
            ["sql"] = validated,
            ["columns"] = columns.Select(column => new { name = column.Name, type = column.Type }).ToList(),
            ["rows"] = jsonRows,
            ["returnedRows"] = jsonRows.Count,
            ["truncated"] = truncated,
            ["warnings"] = warnings.Distinct().ToList()
        };
        if (truncated)
            payload["note"] = Loc.T("仅返回前 {0} 行；请增加聚合、缩小筛选条件，或把 limit 提高到最多 100。", limit);

        var node = AgentJson.Node(payload)!;
        var summary = Loc.T("SQL 查询返回 {0} 行", jsonRows.Count) + (truncated ? Loc.T("（已截断）") : "");
        var artifact = new AgentArtifact
        {
            Id = NewId("data"),
            Kind = "dataResult",
            Title = Loc.T("查询结果"),
            Summary = summary,
            Data = node
        };
        return new AgentToolResult
        {
            Content = node.ToJsonString(AgentJson.Options),
            Ok = true,
            Summary = summary,
            View = node,
            Artifact = artifact
        };
    }

    private AgentToolResult TestDefinition(JsonElement args)
    {
        var kind = (ArgString(args, "kind") ?? "").Trim().ToLowerInvariant();
        if (!TryArg(args, "definition", out var definitionElement) || definitionElement.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException(Loc.T("test_definition 需要 definition 对象"));
        var parameters = ArgParameters(args);
        using var db = new DuckDbSession();
        switch (kind)
        {
            case "metric":
                var metric = JsonSerializer.Deserialize<MetricDefinition>(definitionElement.GetRawText(), AgentJson.Options)
                             ?? throw new InvalidOperationException(Loc.T("无法解析度量值定义"));
                var result = _metrics.EvaluateDefinition(metric, db, parameters);
                return Ok(MetricPayload(result, metric, parameters), Loc.T("度量值校验通过：{0}", result.Display));
            case "table":
                var definition = JsonSerializer.Deserialize<TableDefinition>(definitionElement.GetRawText(), AgentJson.Options)
                                 ?? throw new InvalidOperationException(Loc.T("无法解析表格定义"));
                var table = _tables.Build(definition, db, parameters);
                var limit = Math.Clamp(ArgInt(args, "limit", 10), 1, 30);
                var payload = TablePayload(table, limit);
                return Ok(payload, Loc.T("表格校验通过：共 {0} 行", table.Rows.Count));
            default:
                throw new InvalidOperationException(Loc.T("test_definition 的 kind 只支持 metric 或 table"));
        }
    }

    // ---------------------------------------------------------------- drafts

    private AgentToolResult DraftDefinition(JsonElement args)
    {
        var kind = (ArgString(args, "kind") ?? "").Trim().ToLowerInvariant();
        if (kind is not ("metric" or "table" or "datasource" or "dashboard"))
            throw new InvalidOperationException(Loc.T("draft_definition 的 kind 只支持 metric / table / datasource / dashboard"));
        if (!TryArg(args, "definition", out var definitionElement) || definitionElement.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException(Loc.T("draft_definition 需要 definition 对象"));
        var definition = JsonNode.Parse(definitionElement.GetRawText()) as JsonObject
                         ?? throw new InvalidOperationException(Loc.T("无法解析定义草稿"));
        var name = ReadString(definition, "name");
        var id = ReadString(definition, "id");
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException(Loc.T("定义草稿必须包含非空的 id 和 name"));
        var summary = (ArgString(args, "summary") ?? "").Trim();

        var data = new JsonObject
        {
            ["definitionKind"] = kind,
            ["definition"] = definition.DeepClone()
        };
        if (summary.Length > 0) data["summary"] = summary;

        var artifact = new AgentArtifact
        {
            Id = NewId("def"),
            Kind = "definitionDraft",
            Title = name!,
            Summary = summary.Length > 0 ? summary : null,
            Data = data
        };
        var content = new
        {
            ok = true,
            artifactId = artifact.Id,
            kind,
            id,
            name,
            saved = false,
            note = "Draft created for user review. It is NOT saved; the user must confirm it in the UI."
        };
        return new AgentToolResult
        {
            Content = AgentJson.Node(content)!.ToJsonString(AgentJson.Options),
            Ok = true,
            Summary = Loc.T("生成草稿「{0}」", name!),
            Artifact = artifact
        };
    }

    private AgentToolResult CreateTemplateDraft(JsonElement args)
    {
        var title = (ArgString(args, "title") ?? "").Trim();
        if (title.Length == 0) title = Loc.T("未命名模板");
        var format = (ArgString(args, "format") ?? "").Trim().ToLowerInvariant();
        if (format is not ("html" or "docx"))
            throw new InvalidOperationException(Loc.T("模板初稿格式只支持 html 或 docx"));
        var content = ArgString(args, "content") ?? "";
        if (content.Trim().Length == 0)
            throw new InvalidOperationException(Loc.T("模板初稿内容不能为空"));
        if (format == "html" && content.Length > 300_000)
            throw new InvalidOperationException(Loc.T("HTML 模板初稿过长（最多 300000 字符）"));
        if (format == "docx" && content.Length > 100_000)
            throw new InvalidOperationException(Loc.T("DOCX 模板初稿大纲过长（最多 100000 字符）"));

        var project = ProjectDefaults.Normalize(ArgString(args, "project"));
        var fileName = SafeDraftFileName(title) + "." + format;
        var data = new JsonObject
        {
            ["format"] = format,
            ["fileName"] = fileName,
            ["project"] = project
        };
        int bytes;
        if (format == "html")
        {
            bytes = Encoding.UTF8.GetByteCount(content);
            data["content"] = content;
        }
        else
        {
            var binary = DocxDraftBuilder.Build(title, content);
            bytes = binary.Length;
            data["base64"] = Convert.ToBase64String(binary);
        }
        data["bytes"] = bytes;

        var summary = (ArgString(args, "summary") ?? "").Trim();
        var artifact = new AgentArtifact
        {
            Id = NewId("tpl"),
            Kind = "templateDraft",
            Title = title,
            Summary = summary.Length > 0 ? summary : Loc.T("模板初稿（{0}）", format.ToUpperInvariant()),
            Data = data
        };
        var note = new
        {
            ok = true,
            artifactId = artifact.Id,
            format,
            fileName,
            bytes,
            saved = false,
            note = "Template draft generated for the user to download or save as a template. It is NOT saved yet."
        };
        return new AgentToolResult
        {
            Content = AgentJson.Node(note)!.ToJsonString(AgentJson.Options),
            Ok = true,
            Summary = Loc.T("生成 {0} 模板初稿「{1}」", format.ToUpperInvariant(), title),
            Artifact = artifact
        };
    }

    // ---------------------------------------------------------------- helpers

    private DataSourceDefinition? FindSource(string key) =>
        _store.DataSources.FirstOrDefault(item => string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase))
        ?? _store.DataSources.FirstOrDefault(item => string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase));

    private MetricDefinition? FindMetric(string key) =>
        _store.Metrics.FirstOrDefault(item => string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase))
        ?? _store.Metrics.FirstOrDefault(item => string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase));

    private TableDefinition? FindTable(string key) =>
        _store.Tables.FirstOrDefault(item => string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase))
        ?? _store.Tables.FirstOrDefault(item => string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase));

    private static Dictionary<string, object?> MetricPayload(MetricResult result, MetricDefinition? metric,
        IReadOnlyDictionary<string, string>? parameters)
    {
        var payload = new Dictionary<string, object?>
        {
            ["result"] = new
            {
                id = result.Id,
                name = result.Name,
                description = metric?.Description,
                format = metric?.Format,
                unit = metric?.Unit
            },
            ["value"] = result.Value,
            ["display"] = result.Display,
            ["isSeries"] = result.IsSeries
        };
        if (result.Series is not null)
        {
            var count = result.Series.Categories.Count;
            payload["series"] = new
            {
                name = result.Series.Name,
                categories = result.Series.Categories.Take(100).ToList(),
                values = result.Series.Values.Take(100).ToList(),
                truncated = count > 100
            };
            payload["note"] = "For series metrics, value is the category count; read series when reporting actual values.";
        }
        if (parameters is { Count: > 0 }) payload["parameters"] = parameters;
        return payload;
    }

    private static Dictionary<string, object?> TablePayload(TableData table, int limit)
    {
        var rows = table.Rows.Take(limit).Select(row => row.Select(XlsxService.ToJsonValue).ToArray()).ToList();
        return new Dictionary<string, object?>
        {
            ["columns"] = table.Columns.Select(column => new { name = column.Name, type = column.Type, format = column.Format }).ToList(),
            ["rows"] = rows,
            ["returnedRows"] = rows.Count,
            ["totalRows"] = table.Rows.Count,
            ["summaryRowIndex"] = table.SummaryRowIndex,
            ["truncated"] = table.Rows.Count > rows.Count,
            ["warnings"] = table.Warnings
        };
    }

    private static AgentToolResult Ok(object payload, string? summary = null, JsonNode? view = null, AgentArtifact? artifact = null)
    {
        var node = AgentJson.Node(payload);
        return new AgentToolResult
        {
            Content = node?.ToJsonString(AgentJson.Options) ?? "null",
            Ok = true,
            Summary = summary,
            View = view ?? node,
            Artifact = artifact
        };
    }

    private static string NewId(string prefix) => prefix + "_" + Guid.NewGuid().ToString("N")[..10];

    private static string SafeDraftFileName(string title)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var cleaned = new string(title.Select(character =>
            invalid.Contains(character) || character is '\r' or '\n' or '\t' ? '_' : character).ToArray()).Trim().TrimEnd('.');
        if (cleaned.Length == 0) cleaned = "template-draft";
        return cleaned.Length > 60 ? cleaned[..60] : cleaned;
    }

    private static string? ReadString(JsonObject obj, string key)
    {
        var value = obj[key];
        if (value is JsonValue jsonValue && jsonValue.TryGetValue<string>(out var text) && !string.IsNullOrWhiteSpace(text))
            return text.Trim();
        return null;
    }

    private static bool TryArg(JsonElement args, string name, out JsonElement value)
    {
        if (args.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in args.EnumerateObject())
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }
        value = default;
        return false;
    }

    private static string? ArgString(JsonElement args, string name)
    {
        if (!TryArg(args, name, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    private static int ArgInt(JsonElement args, string name, int fallback)
    {
        if (!TryArg(args, name, out var value)) return fallback;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        if (value.ValueKind == JsonValueKind.String &&
            int.TryParse(value.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed))
            return parsed;
        return fallback;
    }

    private static List<string> ArgStringList(JsonElement args, string name)
    {
        var items = new List<string>();
        if (!TryArg(args, name, out var value)) return items;
        if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String) continue;
                var text = item.GetString()?.Trim();
                if (!string.IsNullOrWhiteSpace(text)) items.Add(text!);
            }
        }
        else if (value.ValueKind == JsonValueKind.String)
        {
            var text = value.GetString()?.Trim();
            if (!string.IsNullOrWhiteSpace(text))
                items.AddRange(text!.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }
        return items;
    }

    private static Dictionary<string, string> ArgParameters(JsonElement args, string name = "parameters")
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!TryArg(args, name, out var value) || value.ValueKind != JsonValueKind.Object) return result;
        foreach (var property in value.EnumerateObject())
        {
            result[property.Name] = property.Value.ValueKind switch
            {
                JsonValueKind.String => property.Value.GetString() ?? "",
                JsonValueKind.Null or JsonValueKind.Undefined => "",
                _ => property.Value.GetRawText()
            };
        }
        return result;
    }
}
