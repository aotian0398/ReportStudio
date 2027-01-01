using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using ReportStudio.Dashboards;
using ReportStudio.Data;
using ReportStudio.Docx;
using ReportStudio.Localization;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Schedules;
using ReportStudio.Security;
using ReportStudio.Storage;
using ReportStudio.Tables;
using ReportStudio.Tenancy;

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
    private readonly bool _outputSql;
    private readonly AgentVisionClient? _vision;
    private readonly AgentUploadStore? _uploads;
    private readonly MetricSnapshotStore? _metricSnapshots;
    private readonly MetricHistoryService? _metricHistory;
    private readonly RowSecurityContext? _security;
    private readonly IBlobStore? _blobs;
    private readonly SnapshotStore? _snapshots;
    private readonly TemplateDoctor? _templateDoctor;
    private readonly MetricAttributionService _attribution;
    private readonly AlertTriageService _alertTriage;
    private readonly ReportReviewService? _reportReview;
    private readonly SensitiveFieldScanner _sensitiveFields;
    private readonly int _toolResultChars;
    private string? _currentProject;
    private static readonly Regex DashboardIdPattern = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);
    private static readonly HashSet<string> DashboardCardTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "metric", "chart", "table", "text", "image", "param"
    };
    private static readonly HashSet<string> DashboardChartTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "bar", "barh", "line", "area", "pie", "donut", "scatter", "bubble",
        "waterfall", "funnel", "gauge", "treemap", "heatmap"
    };
    /// <summary>Vision-model roles / aliases → ReportStudio card roles (metric | chart | table | text).</summary>
    private static readonly Dictionary<string, string> DesignRoleAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["metric"] = "metric", ["kpi"] = "metric", ["number"] = "metric", ["value"] = "metric",
        ["stat"] = "metric", ["indicator"] = "metric", ["card"] = "metric",
        ["chart"] = "chart", ["graph"] = "chart", ["line"] = "chart", ["line_chart"] = "chart",
        ["linechart"] = "chart", ["bar"] = "chart", ["bar_chart"] = "chart", ["barchart"] = "chart",
        ["column"] = "chart", ["area"] = "chart", ["pie"] = "chart", ["donut"] = "chart", ["ring"] = "chart",
        ["scatter"] = "chart", ["bubble"] = "chart", ["waterfall"] = "chart", ["funnel"] = "chart",
        ["gauge"] = "chart", ["heatmap"] = "chart", ["treemap"] = "chart",
        ["table"] = "table", ["grid"] = "table", ["list"] = "table", ["detail"] = "table", ["matrix"] = "table",
        ["text"] = "text", ["title"] = "text", ["heading"] = "text", ["note"] = "text",
        ["annotation"] = "text", ["filter"] = "text", ["param"] = "text", ["parameter"] = "text"
    };

    private sealed record DesignCatalogEntry(string Id, string Name, string Kind, string? Description);

    public AgentToolCatalog(ReportStore store, XlsxService xlsx, MetricEngine metrics, TableEngine tables,
        AgentOptions? options = null, AgentVisionClient? vision = null, AgentUploadStore? uploads = null,
        MetricSnapshotStore? metricSnapshots = null, RowSecurityContext? security = null,
        IBlobStore? blobs = null, SnapshotStore? snapshots = null)
    {
        _store = store;
        _xlsx = xlsx;
        _metrics = metrics;
        _tables = tables;
        _outputSql = options?.OutputSql ?? true;
        _vision = vision;
        _uploads = uploads;
        _metricSnapshots = metricSnapshots;
        _metricHistory = metricSnapshots is null ? null : new MetricHistoryService(metricSnapshots);
        _security = security;
        _blobs = blobs;
        _snapshots = snapshots;
        _templateDoctor = blobs is null ? null : new TemplateDoctor(store, xlsx, blobs);
        _attribution = new MetricAttributionService(store, xlsx, metrics, metricSnapshots);
        _alertTriage = new AlertTriageService(store);
        _reportReview = blobs is null ? null : new ReportReviewService(store, blobs, xlsx, metricSnapshots, snapshots, security);
        _sensitiveFields = new SensitiveFieldScanner(store, xlsx);
        _toolResultChars = options?.MaxToolResultChars ?? 6000;
        _tools = BuildTools();
        _byName = _tools.ToDictionary(tool => tool.Name, StringComparer.OrdinalIgnoreCase);
        _specs = _tools.Select(tool => tool.ToSpec()).ToList();
    }

    public IReadOnlyList<AgentTool> Tools => _tools;
    public IReadOnlyList<AgentToolSpec> Specs => _specs;

    public AgentTool? Find(string name) =>
        _byName.TryGetValue(name, out var tool) ? tool : null;

    /// <summary>
    /// Scopes default discovery and name lookups to the project selected in the UI for one turn.
    /// Explicit tool arguments (for example <c>project</c> on list_definitions) still win.
    /// </summary>
    public IDisposable UseProject(string? project)
    {
        var previous = _currentProject;
        _currentProject = string.IsNullOrWhiteSpace(project) ? null : project.Trim();
        return new ProjectScope(this, previous);
    }

    private sealed class ProjectScope : IDisposable
    {
        private readonly AgentToolCatalog _catalog;
        private readonly string? _previous;
        private bool _disposed;

        public ProjectScope(AgentToolCatalog catalog, string? previous)
        {
            _catalog = catalog;
            _previous = previous;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _catalog._currentProject = _previous;
        }
    }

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
            Name = "list_metric_snapshots",
            Title = "查看指标快照",
            Description = "List saved metric snapshots (project-scoped point-in-time captures of metric values, manual or scheduled), newest business date first. Use it to see what history exists before calling get_metric_history. Returns metadata only (id, name, project, business date, source, metric ids/counts, captured parameters are not listed here).",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "project": {"type": "string", "description": "Optional exact project name; defaults to the current project context when one is selected."},
                "metric": {"type": "string", "description": "Optional metric id or exact name; only snapshots that captured this metric."},
                "from": {"type": "string", "description": "Optional start business date (yyyy-MM-dd, inclusive)."},
                "to": {"type": "string", "description": "Optional end business date (yyyy-MM-dd, inclusive)."},
                "limit": {"type": "integer", "description": "Maximum snapshots to return, 1-100 (default 30)."}
              }
            }
            """,
            Execute = (args, _) => Task.FromResult(ListMetricSnapshots(args))
        },
        new AgentTool
        {
            Name = "get_metric_history",
            Title = "读取指标历史",
            Description = "Read the deterministic history of one or more metrics across saved metric snapshots. The engine returns each snapshot's actual value/display, delta and percent change, summary statistics (first/last, min/max, average, up/down counts, longest runs, largest rise/drop, linear trend slope and R2 when there are at least 3 numeric points), category changes for series metrics, and data-quality warnings (missing captures, errors, parameter changes, duplicate dates, too few points). Use the returned facts to analyze problems and trends; never invent values or dates. Long histories are condensed to fit the tool-result budget: summary statistics always cover the full history, `pointsOmitted` tells how many per-snapshot points were left out, and `omittedMetrics` lists metrics that did not fit — narrow from/to or request one metric at a time for detail. Prefer 1-3 metrics per call.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "metrics": {"type": "array", "items": {"type": "string"}, "description": "Metric ids or exact names to analyze, 1-8."},
                "project": {"type": "string", "description": "Optional exact project name filter. Omit it to use the snapshots where the metric was captured."},
                "from": {"type": "string", "description": "Optional start business date (yyyy-MM-dd, inclusive)."},
                "to": {"type": "string", "description": "Optional end business date (yyyy-MM-dd, inclusive)."},
                "limit": {"type": "integer", "description": "Maximum recent snapshots per metric, 1-200 (default 100)."}
              },
              "required": ["metrics"]
            }
            """,
            Execute = (args, _) => Task.FromResult(GetMetricHistory(args))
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
            Description = "Validate an unsaved MetricDefinition, TableDefinition or DashboardDefinition without saving it. Metric/table definitions are evaluated against the real engines (RLS applied); dashboard definitions are checked for canvases, card types, chartType and metric/table bindings. Use it before calling draft_definition. When the definition has an id and name, a saveable draft card is also returned to the UI.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "kind": {"type": "string", "enum": ["metric", "table", "dashboard"], "description": "Draft kind."},
                "definition": {"type": "object", "description": "MetricDefinition, TableDefinition or DashboardDefinition JSON object."},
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
            Description = "Create a reviewable definition draft artifact (metric, table, datasource or dashboard) for the user to confirm and save (or cancel) in the UI. This does NOT save anything. The definition must contain at least id and name; include version when updating an existing definition. Call test_definition first for metric, table or dashboard drafts, then call draft_definition for the final proposal. For dashboards pass a complete DashboardDefinition (id, name, project, width, height, canvases with cards and bindings); never describe a dashboard or chart card only in text, because only draft_definition creates the Save/Cancel card. Call it again for every revision so the user always gets a fresh Save/Cancel card.",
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
            Name = "arrange_dashboard",
            Title = "自动排版看板",
            Description = "Rearrange one canvas of a saved dashboard (by `id`) or of an unsaved DashboardDefinition (`definition`) on a deterministic 12-column grid, and return a saveable dashboard draft card (not saved until the user confirms it). NEVER hand-write x/y/w/h for layout: call this tool instead. First call get_definition(kind=\"dashboard\") to see the card ids, types and titles. `plan` is optional: `{ \"rows\": [{ \"height\"?: number, \"cards\": [{ \"cardId\": string, \"span\"?: 1-24 }] }] }` — rows are listed top to bottom, each row fills the canvas width and `span` is a relative column weight (e.g. 8 + 4 gives a 2:1 split, four KPIs each 3 fill a row). Cards missing from the plan are appended in automatic rows after the planned rows. Omit `plan` for the automatic type-based arrangement (KPI row, charts in pairs, tables full width). Typical patterns: KPI metrics in one equal row; title/filter strip full width; main trend chart span 8 with a ranking chart or table span 4; detail table full width; small note/text cards share a row.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "id": {"type": "string", "description": "Saved dashboard id or exact name. Required unless `definition` is given."},
                "definition": {"type": "object", "description": "An unsaved DashboardDefinition (same schema as draft_definition) to arrange instead of a saved dashboard."},
                "canvasId": {"type": "string", "description": "Canvas id or exact name to arrange; defaults to the start canvas. Other canvases are left unchanged."},
                "plan": {
                  "type": "object",
                  "description": "Optional explicit layout: rows of cards in reading order. Omit for the automatic layout.",
                  "properties": {
                    "rows": {
                      "type": "array",
                      "items": {
                        "type": "object",
                        "properties": {
                          "height": {"type": "number", "description": "Optional row height in canvas pixels; otherwise the tallest card in the row decides."},
                          "cards": {
                            "type": "array",
                            "items": {
                              "type": "object",
                              "properties": {
                                "cardId": {"type": "string", "description": "Card id on the target canvas."},
                                "span": {"type": "integer", "description": "Relative width in grid columns (1-24); omit to derive from the card type and current width."}
                              },
                              "required": ["cardId"]
                            }
                          }
                        },
                        "required": ["cards"]
                      }
                    }
                  }
                },
                "summary": {"type": "string", "description": "Short explanation shown on the draft card."}
              }
            }
            """,
            Execute = (args, _) => Task.FromResult(ArrangeDashboard(args))
        },
        new AgentTool
        {
            Name = "style_dashboard",
            Title = "AI 美化看板",
            Description = "Restyle a saved dashboard (by `id`) or an unsaved DashboardDefinition (`definition`) with design tokens and return a saveable dashboard draft card (not saved until the user confirms it). The server validates tokens deterministically (hex colours only), applies them to cards (canvas background, card surface, border, text colour, radius, padding, shadow, font, chart primary and series palette) and keeps text readable with a WCAG contrast guard. Prefer a curated `preset` — default (fresh teal), business (blue, white), cockpit (dark slate with bright accents), warm (orange, cream) — and override only a few tokens via `tokens` when the user asks for a specific tweak; do not invent a full random palette. Omit `canvasId` to restyle the whole report (recommended, also sets the canvas background); pass a canvas id only when the user wants a single canvas restyled. NEVER paint individual cards by hand — use this tool instead. Call it again for every revision so the user always gets a fresh Save/Cancel card.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "id": {"type": "string", "description": "Saved dashboard id or exact name. Required unless `definition` is given."},
                "definition": {"type": "object", "description": "An unsaved DashboardDefinition to style instead of a saved dashboard."},
                "preset": {"type": "string", "enum": ["default", "business", "cockpit", "warm"], "description": "Curated style preset: default (fresh teal), business (blue), cockpit (dark), warm (orange). Start from a preset and override only the tokens the user asked for."},
                "tokens": {
                  "type": "object",
                  "description": "Optional token overrides merged onto the preset (or used alone). Colours must be hex (#rgb / #rrggbb). Only include fields you want to change.",
                  "properties": {
                    "primary": {"type": "string", "description": "Main accent and first chart colour."},
                    "accent": {"type": "string"},
                    "positive": {"type": "string"},
                    "negative": {"type": "string"},
                    "background": {"type": "string", "description": "Canvas background (whole-report scope only)."},
                    "surface": {"type": "string", "description": "Card background."},
                    "text": {"type": "string", "description": "Text colour on cards."},
                    "muted": {"type": "string"},
                    "border": {"type": "string", "description": "Card border colour."},
                    "radius": {"type": "number", "description": "Card corner radius 0-48 px."},
                    "padding": {"type": "number", "description": "Card inner padding 0-64 px (compact ~12, comfortable 16, spacious ~20)."},
                    "shadow": {"type": "boolean", "description": "Enable or disable card shadows."},
                    "fontFamily": {"type": "string", "description": "sans | serif | kai | mono, or empty to keep the app font."},
                    "chartColors": {"type": "array", "items": {"type": "string"}, "description": "Series palette, up to 8 hex colours; the first is the main chart colour."}
                  }
                },
                "canvasId": {"type": "string", "description": "Optional canvas id or name; omit to restyle the whole report."},
                "summary": {"type": "string", "description": "Short explanation shown on the draft card."}
              }
            }
            """,
            Execute = (args, _) => Task.FromResult(StyleDashboard(args))
        },
        new AgentTool
        {
            Name = "create_dashboard_from_image",
            Title = "按图片生成看板",
            Description = "Rebuild a NEW dashboard draft from a reference image (a dashboard screenshot or a Figma frame exported as PNG) attached by the user. Pass the `uploadId` from the attachment note in the user's message. A vision model reads the image and returns a design spec (style tokens + rows of blocks); the server deterministically builds the dashboard: theme tokens applied to cards, 12-column grid layout computed by the layout engine, real metric/table bindings resolved ONLY from the workspace catalog (regions that cannot be matched become text cards instead of invented data). Never tell the user the screenshot itself is the dashboard or that it is a pixel-perfect clone — it is a rebuild of the same style and structure bound to real data. Returns a saveable dashboard draft card (not saved until the user confirms). The result lists `mapped` regions (title -> metricId/tableId) and `unmapped` regions; explain them and ask the user to confirm, or call again with the same `uploadId` and `mapping` (an object of region title -> workspace metric/table id) to bind unmatched regions — the cached design spec is reused so the vision model is not called again unless `refresh` is true.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "uploadId": {"type": "string", "description": "Upload id of the reference image (img_...), from the attachment note in the user message."},
                "name": {"type": "string", "description": "Optional dashboard name; defaults to the title read from the image."},
                "project": {"type": "string", "description": "Optional project name; defaults to the current project context."},
                "mapping": {"type": "object", "description": "Optional corrections for unmatched regions: keys are region titles, values are workspace metric or table ids.", "additionalProperties": {"type": "string"}},
                "refresh": {"type": "boolean", "description": "Re-analyze the image instead of reusing the cached design spec (default false)."},
                "summary": {"type": "string", "description": "Short explanation shown on the draft card."}
              },
              "required": ["uploadId"]
            }
            """,
            Execute = (args, cancellationToken) => CreateDashboardFromImageAsync(args, cancellationToken)
        },
        new AgentTool
        {
            Name = "create_template_draft",
            Title = "生成模板初稿",
            Description = "Generate a downloadable HTML or DOCX template draft artifact (not saved yet; the user can save it as a template). Write lively, polished business-report copy (executive summary, section lead-ins, interpretation and recommendations) with dynamic facts as placeholders; never hard-code numbers or period-specific conclusions. For html pass complete self-contained HTML with ReportStudio placeholders. For docx pass a Markdown outline: '# ' / '## ' / '### ' headings, paragraphs, '- ' bullets, '1. ' numbered lists, pipe tables, '> ' quote callouts, '---' dividers and standalone chart lines; the server converts it to a professionally styled Word document (cover, table of contents, themed headings, styled tables with repeating header rows, header/footer with page numbers, coloured native charts) and preserves literal tags like {{m:id}} / {{#t:tableId}}. Pick a DOCX look with `style` (default | business | tech | warm) instead of trying to set colours in Markdown. A standalone `{{chart:type|metricIds|title}}` line (type: bar | barh | line | area | pie | doughnut) becomes a native Word chart bound to the given series-metric ids.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "title": {"type": "string", "description": "Template title (used as the file name, cover title and suggested template name)."},
                "format": {"type": "string", "enum": ["html", "docx"], "description": "Template draft format."},
                "content": {"type": "string", "description": "HTML source for html; Markdown outline for docx."},
                "style": {"type": "string", "enum": ["default", "business", "tech", "warm"], "description": "Optional visual style preset for DOCX drafts: default (teal, light), business (blue, formal), tech (cyan, modern), warm (orange, friendly). Defaults to default; ignored for html."},
                "project": {"type": "string", "description": "Optional project name; defaults to the default project."},
                "summary": {"type": "string", "description": "Optional short description shown on the draft card."}
              },
              "required": ["title", "format", "content"]
            }
            """,
            Execute = (args, _) => Task.FromResult(CreateTemplateDraft(args))
        },
        new AgentTool
        {
            Name = "inspect_template",
            Title = "模板体检",
            Description = "Check a saved DOCX / HTML / PPTX template against the real workspace definitions (metrics, tables/datasources, fields, layouts, parameters). Returns every unresolved tag with its location, a deterministic fuzzy suggestion when a confident workspace match exists, and a `templateHealth` artifact card with an Auto-fix button (repair saves a NEW template; the original is untouched). Call this when the user asks whether a template is valid, why tags are missing, or to doctor/fix a template. Never claim a template was fixed or saved unless the user clicks the button.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "id": {"type": "string", "description": "Template id or exact name."}
              },
              "required": ["id"]
            }
            """,
            Execute = (args, _) => Task.FromResult(InspectTemplate(args))
        },
        new AgentTool
        {
            Name = "review_report",
            Title = "报告自动点评",
            Description = "Collect deterministic review facts for a report template (or a project): template reference health, metric snapshot history and deltas for the metrics used by the template, firing/failed/overdue alerts, and recent report renders. Use these facts to write an executive commentary: key changes, risks, data-quality caveats and suggested follow-ups. Every number/date must come from this result; never invent values or causes. Returns a `reportReview` artifact card as well.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "templateId": {"type": "string", "description": "Template id or exact name; omit to review every template/metric in the project."},
                "project": {"type": "string", "description": "Optional exact project name."},
                "from": {"type": "string", "description": "Optional start business date (yyyy-MM-dd) for metric history."},
                "to": {"type": "string", "description": "Optional end business date (yyyy-MM-dd) for metric history."}
              }
            }
            """,
            Execute = (args, _) => Task.FromResult(ReviewReport(args))
        },
        new AgentTool
        {
            Name = "analyze_metric_changes",
            Title = "指标变化归因",
            Description = "Deterministically analyze one or more metrics: snapshot history summary (latest value, delta, max rise/drop, trend, quality warnings, series category changes) plus optional dimension attribution for a scalar base metric. For dimension attribution pass `dimension` (a datasource field) and either explicit `currentParameters` + `previousParameters` (e.g. two `period` values), or omit them to use the two latest visible metric snapshots' parameters. Contribution rows show current/previous/delta and share of total change. Returns a note instead of guessing when the metric is SQL/derived/series or comparison parameters are missing.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "metrics": {"type": "array", "items": {"type": "string"}, "description": "Metric ids or exact names, 1-8."},
                "project": {"type": "string", "description": "Optional exact project name."},
                "from": {"type": "string", "description": "Optional start business date (yyyy-MM-dd)."},
                "to": {"type": "string", "description": "Optional end business date (yyyy-MM-dd)."},
                "dimension": {"type": "string", "description": "Optional datasource field to break the change down by (scalar base metrics only)."},
                "currentParameters": {"type": "object", "description": "Optional current-period parameter values.", "additionalProperties": {"type": "string"}},
                "previousParameters": {"type": "object", "description": "Optional previous-period parameter values.", "additionalProperties": {"type": "string"}},
                "limit": {"type": "integer", "description": "Max contribution rows per metric, 1-50 (default 20)."}
              },
              "required": ["metrics"]
            }
            """,
            Execute = (args, _) => Task.FromResult(AnalyzeMetricChanges(args))
        },
        new AgentTool
        {
            Name = "triage_alerts",
            Title = "告警分诊摘要",
            Description = "Summarize metric alerts visible to the caller: firing / failed / never-run / overdue / ok counts, each alert's last value, threshold, last message, next run time and a deterministic suggested action. Use this for 'which alerts need attention', alert triage or daily operations summaries. Do not invent alert IDs or statuses.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "project": {"type": "string", "description": "Optional exact project name."},
                "includeOk": {"type": "boolean", "description": "Include healthy alerts too (default false)."}
              }
            }
            """,
            Execute = (args, _) => Task.FromResult(TriageAlerts(args))
        },
        new AgentTool
        {
            Name = "scan_sensitive_fields",
            Title = "发现敏感字段",
            Description = "Heuristically scan datasource columns for sensitive data (ID card, bank card, phone, email, salary, health, biometrics, credentials, address, person name, IP) and suggest access-control / row-level-security actions. Returns findings only and never changes definitions. With includeSamples=true, reads up to 50 sample rows and returns masked samples only. When applying rules, first get_definition(kind=\"datasource\") and update the datasource via draft_definition with RowSecurity rules after confirming the role names and scope values with the user.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "sourceId": {"type": "string", "description": "Optional datasource id or exact name; omit to scan all datasources (max 30)."},
                "project": {"type": "string", "description": "Optional exact project name filter."},
                "includeSamples": {"type": "boolean", "description": "Read up to 50 rows per source and return masked samples to confirm the classification (default false)."}
              }
            }
            """,
            Execute = (args, _) => Task.FromResult(ScanSensitiveFields(args))
        },
        new AgentTool {
            Name = "draft_report_package",
            Title = "生成完整报告包草稿",
            Description = "Create a complete report package as MULTIPLE reviewable draft cards in one call (not saved): definitions (metric / table / dashboard / datasource / schedule / alert), an optional template draft, and their summaries. Use this for a one-sentence report package request after discovering real datasource fields and ids. Validation is deterministic: metric/table definitions are evaluated with the real engines, dashboards are structurally validated, schedule/alert are normalized (template/metric ids, frequencies, emails, webhooks). Each item becomes its own Save/Cancel card; nothing is saved until the user confirms every card. The result lists every artifact id/kind/title so you can tell the user what the package contains.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "items": {
                  "type": "array",
                  "description": "Definitions to validate and propose (max 12).",
                  "items": {
                    "type": "object",
                    "properties": {
                      "kind": {"type": "string", "enum": ["metric", "table", "datasource", "dashboard", "schedule", "alert"]},
                      "definition": {"type": "object", "description": "Complete definition JSON for the kind."},
                      "summary": {"type": "string", "description": "Optional short explanation shown on the draft card."}
                    },
                    "required": ["kind", "definition"]
                  }
                },
                "template": {
                  "type": "object",
                  "description": "Optional template draft (same fields as create_template_draft).",
                  "properties": {
                    "title": {"type": "string"},
                    "format": {"type": "string", "enum": ["html", "docx"]},
                    "content": {"type": "string"},
                    "style": {"type": "string", "enum": ["default", "business", "tech", "warm"]},
                    "project": {"type": "string"},
                    "summary": {"type": "string"}
                  },
                  "required": ["title", "format", "content"]
                },
                "parameters": {"type": "object", "description": "Optional report parameter values used while validating metrics/tables.", "additionalProperties": {"type": "string"}},
                "summary": {"type": "string", "description": "Short overall package summary."}
              }
            }
            """,
            Execute = (args, _) => Task.FromResult(DraftReportPackage(args))
        },
        new AgentTool
        {
            Name = "migrate_legacy_report",
            Title = "迁移旧报表/模板文件",
            Description = "Migrate an uploaded legacy report/template document (DOCX / PPTX / HTML / XLSX) into reviewable ReportStudio drafts. Pass the `uploadId` from the document attachment note. DOCX/PPTX: if placeholders exist, the original layout is preserved and legacy tokens (${x}, [[x]], plain {{x}}) or broken ReportStudio tags are mapped to real workspace ids; static files are rebuilt as a clean template outline. HTML: returns a migrated HTML template draft. XLSX: extracts the first sheet (up to 200 rows) into an inline datasource draft. Returns a `templateDraft` / `definitionDraft` plus a `migrationReport` card (mappings, issues, notes). Nothing is saved; the user must confirm each card. Use `migrate_report_from_image` for screenshot/image reports.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "uploadId": {"type": "string", "description": "Document upload id (doc_...) from the attachment note."},
                "name": {"type": "string", "description": "Original file name (optional, used for the title)."},
                "title": {"type": "string", "description": "Optional title override for the migrated template/datasource."},
                "project": {"type": "string", "description": "Optional project name; defaults to the current project context."},
                "targetFormat": {"type": "string", "description": "Optional preferred output format hint (html / docx); server chooses the best preservation strategy."}
              },
              "required": ["uploadId"]
            }
            """,
            Execute = (args, _) => Task.FromResult(MigrateLegacyReport(args))
        },
        new AgentTool
        {
            Name = "migrate_report_from_image",
            Title = "按截图迁移旧报告",
            Description = "Rebuild a legacy report screenshot or exported report image into a NEW ReportStudio template draft using the vision model. Pass the image `uploadId` from the attachment note. The server gives the vision model the real workspace metric/table/parameter catalog; it returns an HTML or DOCX template draft that may only reference real catalog ids via {{metric.<id>}} / {{table.<id>}} / {{params.<name>}} (HTML) or {{m:<id>}} / {{#t:<id>}} (DOCX). The returned `templateDraft` can be saved as a template; problems are listed on a `migrationReport` card. This is a structural/style rebuild, not a pixel-perfect clone; never claim numbers are real until rendered.",
            ParametersJson = """
            {
              "type": "object",
              "properties": {
                "uploadId": {"type": "string", "description": "Image upload id (img_...) from the attachment note."},
                "title": {"type": "string", "description": "Optional title override."},
                "project": {"type": "string", "description": "Optional project name; defaults to the current project context."},
                "format": {"type": "string", "enum": ["html", "docx"], "description": "Preferred template format (default html)."}
              },
              "required": ["uploadId"]
            }
            """,
            Execute = (args, cancellationToken) => MigrateReportFromImageAsync(args, cancellationToken)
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
        if (project.Length == 0 && !string.IsNullOrWhiteSpace(_currentProject)) project = _currentProject!;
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
        theme = dashboard.Theme,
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
            ["truncated"] = preview.Truncated,
            ["returnedRows"] = preview.Rows.Count,
            ["warnings"] = preview.Warnings
        };
        var summary = preview.TotalRows is { } total
            ? Loc.T("数据源「{0}」预览：{1} 行（共 {2} 行）", source.Name, preview.Rows.Count, total)
            : Loc.T("数据源「{0}」预览：{1} 行（已截断，还有更多数据）", source.Name, preview.Rows.Count);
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

    private AgentToolResult ListMetricSnapshots(JsonElement args)
    {
        var snapshots = RequireMetricSnapshots();
        var projectArg = (ArgString(args, "project") ?? "").Trim();
        var project = projectArg.Length > 0 ? projectArg : _currentProject;
        var metricKey = (ArgString(args, "metric") ?? "").Trim();
        var metricId = metricKey.Length == 0 ? null : FindMetric(metricKey)?.Id ?? metricKey;
        var from = ArgDate(args, "from");
        var to = ArgDate(args, "to");
        var limit = Math.Clamp(ArgInt(args, "limit", 30), 1, 100);

        var matches = snapshots.List(project, metricId, from, to)
            .Where(CanSeeSnapshot)
            .ToList();
        var entries = matches.Take(limit).ToList();

        var payload = new Dictionary<string, object?>
        {
            ["project"] = string.IsNullOrWhiteSpace(project) ? null : project,
            ["metric"] = string.IsNullOrWhiteSpace(metricKey) ? null : metricId,
            ["from"] = from?.ToString("yyyy-MM-dd"),
            ["to"] = to?.ToString("yyyy-MM-dd"),
            ["count"] = entries.Count,
            ["totalMatches"] = matches.Count,
            ["snapshots"] = entries.Select(entry => new
            {
                entry.Id,
                entry.Name,
                entry.Project,
                asOf = entry.AsOf.ToString("yyyy-MM-dd"),
                entry.CreatedAt,
                entry.Source,
                entry.ScheduleName,
                entry.Note,
                entry.MetricCount,
                entry.ErrorCount,
                metricIds = entry.MetricIds.Take(50).ToList(),
                metricIdsTruncated = entry.MetricIds.Count > 50
            }).ToList()
        };
        var summary = entries.Count == 0
            ? Loc.T("没有找到符合条件的指标快照")
            : Loc.T("找到 {0} 份指标快照", entries.Count);
        return Ok(payload, summary);
    }

    private AgentToolResult GetMetricHistory(JsonElement args)
    {
        var snapshots = RequireMetricSnapshots();
        var keys = ArgStringList(args, "metrics").Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (keys.Count == 0) throw new InvalidOperationException(Loc.T("get_metric_history 需要 metrics（至少一个度量值）"));
        if (keys.Count > 8) throw new InvalidOperationException(Loc.T("get_metric_history 一次最多分析 8 个度量值"));

        var projectArg = (ArgString(args, "project") ?? "").Trim();
        var project = projectArg.Length > 0 ? projectArg : null;
        var from = ArgDate(args, "from");
        var to = ArgDate(args, "to");
        var limit = Math.Clamp(ArgInt(args, "limit", 100), 1, 200);

        var ids = new List<string>();
        var missing = new List<string>();
        foreach (var key in keys)
        {
            var metric = FindMetric(key);
            if (metric is not null)
            {
                if (!ids.Contains(metric.Id, StringComparer.OrdinalIgnoreCase)) ids.Add(metric.Id);
                continue;
            }
            // A deleted metric's values remain in old snapshots; allow lookup by its captured id.
            var captured = snapshots.List(project, null, from, to)
                .Where(CanSeeSnapshot)
                .SelectMany(entry => entry.MetricIds)
                .FirstOrDefault(id => string.Equals(id, key, StringComparison.OrdinalIgnoreCase));
            if (captured is null) missing.Add(key);
            else if (!ids.Contains(captured, StringComparer.OrdinalIgnoreCase)) ids.Add(captured);
        }

        var histories = ids.Count == 0
            ? new List<MetricHistory>()
            : _metricHistory!.Build(ids, project, from, to, CanSeeSnapshot, limit).ToList();

        var payload = new Dictionary<string, object?>
        {
            ["from"] = from?.ToString("yyyy-MM-dd"),
            ["to"] = to?.ToString("yyyy-MM-dd"),
            ["metrics"] = histories,
            ["notFound"] = missing
        };
        if (missing.Count > 0)
            payload["note"] = Loc.T("以下度量值在当前项目和快照中都找不到：{0}", string.Join("、", missing));
        if (histories.Count == 0)
            payload["note"] = Loc.T("没有找到这些度量值的快照历史。可以先用 list_metric_snapshots 查看已有快照。");

        var totalPoints = histories.Sum(history => history.Quality.SnapshotCount);
        var names = histories.Take(4).Select(history => history.MetricName).ToList();
        var summary = histories.Count == 0
            ? Loc.T("没有可分析的指标历史")
            : Loc.T("读取 {0} 的快照历史（共 {1} 份快照记录）", string.Join("、", names), totalPoints);

        // Show the underlying points as the usual table card, so every conclusion can be checked.
        var columns = new List<object>
        {
            new { name = Loc.T("度量值") }, new { name = Loc.T("快照日期") }, new { name = Loc.T("快照") },
            new { name = Loc.T("值") }, new { name = Loc.T("变化量") }, new { name = Loc.T("变化率(%)") },
            new { name = Loc.T("说明") }
        };
        var rows = new List<object?[]>();
        var truncated = false;
        foreach (var history in histories)
        {
            foreach (var point in history.Points)
            {
                if (rows.Count >= 150) { truncated = true; break; }
                var note = point.Error is not null ? Loc.T("计算失败") : point.IsSeries ? Loc.T("序列度量，见工具结果中的分类历史") : "";
                rows.Add(new object?[]
                {
                    history.MetricName, point.AsOf.ToString("yyyy-MM-dd"), point.SnapshotName,
                    point.Error is not null ? Loc.T("失败") : point.Display,
                    point.Delta, point.DeltaPct, note
                });
            }
            if (truncated) break;
        }
        var artifactData = new JsonObject
        {
            ["columns"] = AgentJson.Node(columns),
            ["rows"] = AgentJson.Node(rows),
            ["truncated"] = truncated
        };
        var artifact = new AgentArtifact
        {
            Id = NewId("history"),
            Kind = "dataResult",
            Title = Loc.T("指标历史"),
            Summary = summary,
            Data = artifactData
        };
        var result = Ok(payload, summary, artifact: artifact);
        // What the model reads is compact enough for the configured tool-result budget; the full
        // payload stays in View and every point shown in the artifact table remains available to the UI.
        var compact = BuildHistoryContent(histories, missing, from, to, _toolResultChars);
        return new AgentToolResult
        {
            Content = AgentJson.Node(compact)!.ToJsonString(AgentJson.Options),
            Ok = true,
            Summary = result.Summary,
            View = result.View,
            Artifact = result.Artifact
        };
    }

    private sealed class HistoryContentState
    {
        public MetricHistory History { get; }
        public List<MetricHistoryPoint> Points { get; set; }
        public int Omitted { get; set; }

        public HistoryContentState(MetricHistory history)
        {
            History = history;
            Points = history.Points.ToList();
        }
    }

    private static Dictionary<string, object?> BuildHistoryContent(List<MetricHistory> histories, List<string> missing,
        DateTime? from, DateTime? to, int budget)
    {
        var states = histories.Select(history => new HistoryContentState(history)).ToList();
        var omittedMetrics = new List<string>();

        Dictionary<string, object?> Build()
        {
            var payload = new Dictionary<string, object?>
            {
                ["from"] = from?.ToString("yyyy-MM-dd"),
                ["to"] = to?.ToString("yyyy-MM-dd"),
                ["metrics"] = states.Select(state => new
                {
                    state.History.MetricId,
                    state.History.MetricName,
                    state.History.Project,
                    state.History.IsSeries,
                    points = state.Points,
                    pointsOmitted = state.Omitted,
                    series = state.History.Series,
                    summary = state.History.Summary,
                    quality = state.History.Quality
                }).ToList(),
                ["notFound"] = missing,
                ["omittedMetrics"] = omittedMetrics
            };
            if (missing.Count > 0)
                payload["note"] = Loc.T("以下度量值在当前项目和快照中都找不到：{0}", string.Join("、", missing));
            else if (states.Count == 0)
                payload["note"] = Loc.T("没有找到这些度量值的快照历史。可以先用 list_metric_snapshots 查看已有快照。");
            if (states.Count > 0 && (states.Any(state => state.Omitted > 0) || omittedMetrics.Count > 0))
                payload["note"] = Loc.T("历史较长时已压缩：pointsOmitted 是省略的逐点数量（summary 仍基于完整历史），omittedMetrics 是本次未放入的度量值；可缩小 from/to 或单独查询一个度量值。");
            return payload;
        }

        var payload = Build();
        if (budget <= 0) return payload;

        while (Length(payload) > budget)
        {
            var withPoints = states.Where(state => state.Points.Count > 0)
                .OrderByDescending(state => state.Points.Count)
                .FirstOrDefault();
            if (withPoints is not null)
            {
                var target = Math.Max(0, Math.Min(withPoints.Points.Count - 1, withPoints.Points.Count / 2));
                withPoints.Points = RepresentativePoints(withPoints.History.Points, target);
                withPoints.Omitted = withPoints.History.Points.Count - withPoints.Points.Count;
                payload = Build();
                continue;
            }

            // Not even a summary for every metric fits: drop from the end and tell the model which ones
            // to request separately. At least one metric always stays in the payload.
            if (states.Count <= 1) break;
            var removed = states[^1];
            states.RemoveAt(states.Count - 1);
            omittedMetrics.Add(removed.History.MetricName);
            payload = Build();
        }
        return payload;

        static int Length(Dictionary<string, object?> value) =>
            AgentJson.Node(value)?.ToJsonString(AgentJson.Options).Length ?? 0;
    }

    /// <summary>Keeps first/last, extrema and the largest move endpoints, then fills from the newest points.</summary>
    private static List<MetricHistoryPoint> RepresentativePoints(IReadOnlyList<MetricHistoryPoint> all, int max)
    {
        if (max <= 0) return new List<MetricHistoryPoint>();
        if (all.Count <= max) return all.ToList();

        var priority = new List<int>();
        void Add(int index)
        {
            if (index >= 0 && index < all.Count && !priority.Contains(index)) priority.Add(index);
        }

        var summary = SummarizeForRepresentative(all);
        Add(all.Count - 1);
        Add(0);
        Add(IndexOfName(summary.MinSnapshotName, summary.MinAsOf));
        Add(IndexOfName(summary.MaxSnapshotName, summary.MaxAsOf));
        Add(IndexOfSnapshot(summary.MaxRise?.FromSnapshotId));
        Add(IndexOfSnapshot(summary.MaxRise?.ToSnapshotId));
        Add(IndexOfSnapshot(summary.MaxDrop?.FromSnapshotId));
        Add(IndexOfSnapshot(summary.MaxDrop?.ToSnapshotId));
        for (var i = all.Count - 1; i >= 0 && priority.Count < max; i--) Add(i);
        return priority.Take(max).OrderBy(index => index).Select(index => all[index]).ToList();

        int IndexOfSnapshot(string? snapshotId)
        {
            if (string.IsNullOrWhiteSpace(snapshotId)) return -1;
            for (var i = 0; i < all.Count; i++)
                if (string.Equals(all[i].SnapshotId, snapshotId, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        int IndexOfName(string? name, DateTime? asOf)
        {
            if (string.IsNullOrWhiteSpace(name)) return -1;
            for (var i = 0; i < all.Count; i++)
                if ((asOf is null || all[i].AsOf == asOf.Value) &&
                    string.Equals(all[i].SnapshotName, name, StringComparison.Ordinal)) return i;
            return -1;
        }
    }

    private static MetricHistorySummary SummarizeForRepresentative(IReadOnlyList<MetricHistoryPoint> points)
    {
        // Reuse the engine's summary on a shallow snapshot list so the representative points match
        // exactly the extrema and largest moves the model is told about.
        var numeric = points.Where(point => point.Error is null && !point.IsSeries && point.Numeric is not null).ToList();
        var summary = new MetricHistorySummary();
        if (numeric.Count == 0) return summary;
        var min = numeric.OrderBy(point => point.Numeric).First();
        var max = numeric.OrderByDescending(point => point.Numeric).First();
        summary.MinSnapshotName = min.SnapshotName;
        summary.MinAsOf = min.AsOf;
        summary.MaxSnapshotName = max.SnapshotName;
        summary.MaxAsOf = max.AsOf;
        MetricHistoryPoint? previous = null;
        foreach (var current in numeric)
        {
            if (previous is not null && current.Delta is { } delta)
            {
                var change = new MetricHistoryChange
                {
                    FromSnapshotId = previous.SnapshotId, ToSnapshotId = current.SnapshotId, Delta = delta
                };
                if (delta > 0 && (summary.MaxRise is null || delta > summary.MaxRise.Delta)) summary.MaxRise = change;
                if (delta < 0 && (summary.MaxDrop is null || delta < summary.MaxDrop.Delta)) summary.MaxDrop = change;
            }
            previous = current;
        }
        return summary;
    }

    private MetricSnapshotStore RequireMetricSnapshots() =>
        _metricSnapshots ?? throw new InvalidOperationException(Loc.T("当前环境未启用指标快照。"));

    private bool CanSeeSnapshot(MetricSnapshotEntry entry) =>
        _security?.CanSeeScope(entry.RowSecurityRole) ?? true;

    private static DateTime? ArgDate(JsonElement args, string name)
    {
        var raw = (ArgString(args, name) ?? "").Trim();
        if (raw.Length == 0) return null;
        if (DateTime.TryParse(raw, CultureInfo.InvariantCulture, DateTimeStyles.AllowWhiteSpaces, out var value))
            return value.Date;
        throw new InvalidOperationException(Loc.T("日期格式应为 yyyy-MM-dd：{0}", raw));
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
            ["columns"] = columns.Select(column => new { name = column.Name, type = column.Type }).ToList(),
            ["rows"] = jsonRows,
            ["returnedRows"] = jsonRows.Count,
            ["truncated"] = truncated,
            ["warnings"] = warnings.Distinct().ToList()
        };
        if (_outputSql) payload["sql"] = validated;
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
        // Every validated complete definition gets a saveable draft card, so the UI always offers
        // Save even when the model skips the separate draft_definition call.
        var draft = BuildDefinitionDraftFromJson(kind, definitionElement, Loc.T("校验通过，未保存"));
        using var db = new DuckDbSession();
        switch (kind)
        {
            case "metric":
                var metric = JsonSerializer.Deserialize<MetricDefinition>(definitionElement.GetRawText(), AgentJson.Options)
                             ?? throw new InvalidOperationException(Loc.T("无法解析度量值定义"));
                var result = _metrics.EvaluateDefinition(metric, db, parameters);
                return Ok(MetricPayload(result, metric, parameters), Loc.T("度量值校验通过：{0}", result.Display),
                    artifact: draft);
            case "table":
                var definition = JsonSerializer.Deserialize<TableDefinition>(definitionElement.GetRawText(), AgentJson.Options)
                                 ?? throw new InvalidOperationException(Loc.T("无法解析表格定义"));
                var table = _tables.Build(definition, db, parameters);
                var limit = Math.Clamp(ArgInt(args, "limit", 10), 1, 30);
                var payload = TablePayload(table, limit);
                return Ok(payload, Loc.T("表格校验通过：共 {0} 行", table.Rows.Count), artifact: draft);
            case "dashboard":
                var dashboard = JsonSerializer.Deserialize<DashboardDefinition>(definitionElement.GetRawText(), AgentJson.Options)
                                ?? throw new InvalidOperationException(Loc.T("无法解析看板定义"));
                var check = ValidateDashboardDraft(dashboard);
                if (check.Error is not null) throw new InvalidOperationException(check.Error);
                var cardCount = dashboard.Canvases.Sum(canvas => canvas.Cards?.Count ?? 0);
                var dashboardPayload = new Dictionary<string, object?>
                {
                    ["ok"] = true,
                    ["kind"] = "dashboard",
                    ["id"] = dashboard.Id,
                    ["name"] = dashboard.Name,
                    ["canvasCount"] = dashboard.Canvases.Count,
                    ["cardCount"] = cardCount,
                    ["warnings"] = check.Warnings
                };
                return Ok(dashboardPayload,
                    Loc.T("看板校验通过：{0} 个画布 / {1} 张卡片", dashboard.Canvases.Count, cardCount),
                    artifact: draft);
            default:
                throw new InvalidOperationException(Loc.T("test_definition 的 kind 只支持 metric、table 或 dashboard"));
        }
    }

    /// <summary>
    /// Structural validation for an unsaved dashboard draft: enough for the model to fix a broken
    /// definition before the user clicks Save. References to not-yet-saved metrics/tables are
    /// warnings, not errors (the same turn may contain those drafts).
    /// </summary>
    private (string? Error, List<string> Warnings) ValidateDashboardDraft(DashboardDefinition dashboard)
    {
        var warnings = new List<string>();
        if (!DashboardIdPattern.IsMatch(dashboard.Id ?? ""))
            return (Loc.T("看板 ID 只能包含字母、数字、下划线和短横线（1-64 位）"), warnings);
        if (string.IsNullOrWhiteSpace(dashboard.Name))
            return (Loc.T("请填写看板名称"), warnings);
        var canvases = dashboard.Canvases ?? new List<DashboardCanvas>();
        if (canvases.Count == 0)
            return (Loc.T("看板草稿至少需要一个画布（canvases）"), warnings);
        if (canvases.Count > 20)
            return (Loc.T("看板草稿最多 20 个画布"), warnings);

        var metricIds = new HashSet<string>(_store.Metrics.Select(item => item.Id), StringComparer.OrdinalIgnoreCase);
        var tableIds = new HashSet<string>(_store.Tables.Select(item => item.Id), StringComparer.OrdinalIgnoreCase);
        var cardCount = 0;

        foreach (var canvas in canvases)
        {
            if (canvas?.Cards is null) continue;
            foreach (var card in canvas.Cards)
            {
                if (card is null) continue;
                cardCount++;
                var label = string.IsNullOrWhiteSpace(card.Title) ? (card.Id ?? "?") : card.Title!.Trim();
                var type = (card.Type ?? "").Trim().ToLowerInvariant();
                if (!DashboardCardTypes.Contains(type))
                    return (Loc.T("看板卡片「{0}」的 type 不支持：{1}（可用：metric / chart / table / text / image / param）",
                        label, card.Type ?? ""), warnings);

                var hasMetric = !string.IsNullOrWhiteSpace(card.MetricId) ||
                                (card.MetricIds?.Any(id => !string.IsNullOrWhiteSpace(id)) ?? false);
                var hasTable = !string.IsNullOrWhiteSpace(card.TableId) ||
                               !string.IsNullOrWhiteSpace(card.TableLayoutId);

                if (type == "chart")
                {
                    var chartType = (card.ChartType ?? "bar").Trim().ToLowerInvariant();
                    if (!DashboardChartTypes.Contains(chartType))
                        return (Loc.T("看板图表卡片「{0}」的 chartType 不支持：{1}", label, card.ChartType ?? ""), warnings);
                }
                if ((type is "metric" or "chart") && !hasMetric && !hasTable)
                    return (Loc.T("看板卡片「{0}」缺少数据绑定（metricId / metricIds / tableId）", label), warnings);
                if (type == "metric" && string.IsNullOrWhiteSpace(card.MetricId))
                    return (Loc.T("指标卡片「{0}」缺少 metricId", label), warnings);
                if (type == "table" && !hasTable)
                    return (Loc.T("表格卡片「{0}」缺少 tableId", label), warnings);
                if (type == "param" && string.IsNullOrWhiteSpace(card.ParamName))
                    return (Loc.T("参数卡片「{0}」缺少 paramName", label), warnings);
                if (type == "text" && string.IsNullOrWhiteSpace(card.Text))
                    warnings.Add(Loc.T("文本卡片「{0}」的内容为空", label));

                var refs = new List<string>();
                if (!string.IsNullOrWhiteSpace(card.MetricId)) refs.Add(card.MetricId!.Trim());
                if (card.MetricIds is not null)
                    refs.AddRange(card.MetricIds.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()));
                foreach (var metricId in refs.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (!metricIds.Contains(metricId))
                        warnings.Add(Loc.T("卡片「{0}」引用的度量值 {1} 尚未保存", label, metricId));
                }
                if (!string.IsNullOrWhiteSpace(card.TableId) && !tableIds.Contains(card.TableId!.Trim()))
                    warnings.Add(Loc.T("卡片「{0}」引用的表格 {1} 尚未保存", label, card.TableId!.Trim()));
            }
        }

        if (cardCount == 0)
            return (Loc.T("看板草稿至少需要一张卡片（画布 cards 不能为空）"), warnings);
        return (null, warnings.Distinct().Take(20).ToList());
    }

    // ---------------------------------------------------------------- drafts

    private AgentToolResult DraftDefinition(JsonElement args)
    {
        var kind = (ArgString(args, "kind") ?? "").Trim().ToLowerInvariant();
        if (kind is not ("metric" or "table" or "datasource" or "dashboard" or "schedule" or "alert"))
            throw new InvalidOperationException(Loc.T("draft_definition 的 kind 只支持 metric / table / datasource / dashboard / schedule / alert"));
        if (!TryArg(args, "definition", out var definitionElement) || definitionElement.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException(Loc.T("draft_definition 需要 definition 对象"));
        var definition = JsonNode.Parse(definitionElement.GetRawText()) as JsonObject
                         ?? throw new InvalidOperationException(Loc.T("无法解析定义草稿"));
        var name = ReadString(definition, "name");
        var id = ReadString(definition, "id");
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id))
            throw new InvalidOperationException(Loc.T("定义草稿必须包含非空的 id 和 name"));
        var summary = (ArgString(args, "summary") ?? "").Trim();
        if (kind == "schedule") definition = NormalizeScheduleDraft(definition);
        else if (kind == "alert") definition = NormalizeAlertDraft(definition);

        var artifact = BuildDefinitionDraft(kind, definition, summary.Length > 0 ? summary : null)!;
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

    private JsonObject NormalizeScheduleDraft(JsonObject draft)
    {
        var schedule = JsonSerializer.Deserialize<ScheduleDefinition>(draft.ToJsonString(), AgentJson.Options)
                       ?? throw new InvalidOperationException(Loc.T("无法解析定时任务草稿"));
        schedule.Id = (schedule.Id ?? "").Trim();
        schedule.Name = (schedule.Name ?? "").Trim();
        if (schedule.Id.Length == 0 || schedule.Name.Length == 0)
            throw new InvalidOperationException(Loc.T("定时任务草稿必须包含非空的 id 和 name"));
        if (schedule.Name.Length > 60) throw new InvalidOperationException(Loc.T("定时任务名称最多 60 个字符"));
        if (string.IsNullOrWhiteSpace(schedule.TemplateId))
            throw new InvalidOperationException(Loc.T("定时任务必须指定 templateId"));
        var template = FindTemplateOrThrow(schedule.TemplateId);
        schedule.TemplateId = template.Id;
        schedule.Project = draft["project"] is null
            ? ProjectDefaults.Normalize(template.Project)
            : ProjectDefaults.Normalize(schedule.Project);

        var frequency = (schedule.Frequency ?? "").Trim().ToLowerInvariant();
        if (frequency is not ("daily" or "weekly" or "monthly"))
            throw new InvalidOperationException(Loc.T("定时任务频率只支持 daily / weekly / monthly"));
        schedule.Frequency = frequency;
        if (!ScheduleClock.TryParseTime(schedule.Time, out _))
            throw new InvalidOperationException(Loc.T("执行时间格式应为 HH:mm"));
        schedule.Time = (schedule.Time ?? "").Trim();
        schedule.DayOfWeek = Math.Clamp(schedule.DayOfWeek, 1, 7);
        schedule.DayOfMonth = Math.Clamp(schedule.DayOfMonth, 1, 31);

        var allowedFormats = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "docx", "pdf", "html", "pptx" };
        var formats = (schedule.Formats ?? new List<string>())
            .Select(format => (format ?? "").Trim().TrimStart('.').ToLowerInvariant())
            .Where(format => allowedFormats.Contains(format))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        schedule.Formats = formats.Count > 0 ? formats : new List<string> { "docx" };

        var period = (schedule.PeriodMode ?? "").Trim().ToLowerInvariant();
        schedule.PeriodMode = AllowedPeriodModes.Contains(period) ? period : "none";
        schedule.Emails = NormalizeDraftEmails(schedule.Emails);
        schedule.WeComWebhooks = NormalizeDraftWebhooks(schedule.WeComWebhooks);
        schedule.SubscriptionIds = (schedule.SubscriptionIds ?? new List<string>())
            .Select(item => (item ?? "").Trim()).Where(item => item.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        schedule.Params = new Dictionary<string, string>(schedule.Params ?? new Dictionary<string, string>(),
            StringComparer.OrdinalIgnoreCase);
        var existing = _store.Schedules.FirstOrDefault(item =>
            string.Equals(item.Id, schedule.Id, StringComparison.OrdinalIgnoreCase));
        if (existing is not null && draft["version"] is null) schedule.Version = existing.Version;
        return JsonSerializer.SerializeToNode(schedule, AgentJson.Options) as JsonObject
               ?? throw new InvalidOperationException(Loc.T("无法序列化定时任务草稿"));
    }

    private JsonObject NormalizeAlertDraft(JsonObject draft)
    {
        var alert = JsonSerializer.Deserialize<AlertDefinition>(draft.ToJsonString(), AgentJson.Options)
                    ?? throw new InvalidOperationException(Loc.T("无法解析告警草稿"));
        alert.Id = (alert.Id ?? "").Trim();
        alert.Name = (alert.Name ?? "").Trim();
        if (alert.Id.Length == 0 || alert.Name.Length == 0)
            throw new InvalidOperationException(Loc.T("告警草稿必须包含非空的 id 和 name"));
        if (alert.Name.Length > 60) throw new InvalidOperationException(Loc.T("告警名称最多 60 个字符"));
        if (string.IsNullOrWhiteSpace(alert.MetricId))
            throw new InvalidOperationException(Loc.T("告警必须指定 metricId"));
        var metric = FindMetric(alert.MetricId) ?? throw new InvalidOperationException(Loc.T("度量值不存在：{0}", alert.MetricId));
        if (!string.IsNullOrWhiteSpace(metric.GroupBy))
            throw new InvalidOperationException(Loc.T("序列度量（带分组字段）不能用于告警，请选择一个标量指标"));
        alert.MetricId = metric.Id;
        alert.Project = draft["project"] is null
            ? ProjectDefaults.Normalize(metric.Project)
            : ProjectDefaults.Normalize(alert.Project);

        var op = (alert.Operator ?? ">").Trim();
        alert.Operator = AlertOperators.Contains(op) ? op : ">";
        if (!double.IsFinite(alert.Threshold)) alert.Threshold = 0;
        var frequency = (alert.Frequency ?? "daily").Trim().ToLowerInvariant();
        if (frequency is not ("daily" or "weekly" or "monthly"))
            throw new InvalidOperationException(Loc.T("告警频率只支持 daily / weekly / monthly"));
        alert.Frequency = frequency;
        if (!ScheduleClock.TryParseTime(alert.Time, out _))
            throw new InvalidOperationException(Loc.T("执行时间格式应为 HH:mm"));
        alert.Time = (alert.Time ?? "").Trim();
        alert.DayOfWeek = Math.Clamp(alert.DayOfWeek, 1, 7);
        alert.DayOfMonth = Math.Clamp(alert.DayOfMonth, 1, 31);
        var period = (alert.PeriodMode ?? "none").Trim().ToLowerInvariant();
        alert.PeriodMode = AllowedPeriodModes.Contains(period) ? period : "none";
        var compare = (alert.CompareMode ?? "none").Trim().ToLowerInvariant();
        alert.CompareMode = compare is "prev" or "yoy" ? compare : "none";
        alert.Emails = NormalizeDraftEmails(alert.Emails);
        alert.WeComWebhooks = NormalizeDraftWebhooks(alert.WeComWebhooks);
        alert.SubscriptionIds = (alert.SubscriptionIds ?? new List<string>())
            .Select(item => (item ?? "").Trim()).Where(item => item.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        alert.Params = new Dictionary<string, string>(alert.Params ?? new Dictionary<string, string>(),
            StringComparer.OrdinalIgnoreCase);
        var existing = _store.Alerts.FirstOrDefault(item =>
            string.Equals(item.Id, alert.Id, StringComparison.OrdinalIgnoreCase));
        if (existing is not null && draft["version"] is null) alert.Version = existing.Version;
        return JsonSerializer.SerializeToNode(alert, AgentJson.Options) as JsonObject
               ?? throw new InvalidOperationException(Loc.T("无法序列化告警草稿"));
    }

    private static readonly string[] AlertOperators = { ">", ">=", "<", "<=", "=", "!=" };

    private static readonly HashSet<string> AllowedPeriodModes = new(StringComparer.OrdinalIgnoreCase)
    {
        "none", "current-day", "previous-day", "current-week", "previous-week", "current-month", "previous-month"
    };

    private static List<string> NormalizeDraftEmails(IEnumerable<string>? emails)
    {
        var list = (emails ?? Array.Empty<string>())
            .Select(email => (email ?? "").Trim())
            .Where(email => email.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(20)
            .ToList();
        if (list.Any(email => email.Length > 200 || !email.Contains('@')))
            throw new InvalidOperationException(Loc.T("收件人邮箱格式不正确"));
        return list;
    }

    private static List<string> NormalizeDraftWebhooks(IEnumerable<string>? webhooks)
    {
        var list = (webhooks ?? Array.Empty<string>())
            .Select(url => (url ?? "").Trim())
            .Where(url => url.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(10)
            .ToList();
        if (list.Any(url => url.Length > 500 ||
                            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                            !url.Contains("qyapi.weixin.qq.com", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(Loc.T("企业微信 Webhook 必须是 qyapi.weixin.qq.com 的 https 地址"));
        return list;
    }

    /// <summary>
    /// Deterministic AI layout: the model proposes rows and relative column spans; the layout
    /// engine computes exact, non-overlapping geometry and a saveable dashboard draft card is
    /// returned. The stored dashboard is cloned first, so nothing is modified or saved here.
    /// </summary>
    private AgentToolResult ArrangeDashboard(JsonElement args)
    {
        var summary = (ArgString(args, "summary") ?? "").Trim();
        var canvasKey = (ArgString(args, "canvasId") ?? "").Trim();
        var dashboard = LoadDashboardForDraft(args, "arrange_dashboard");

        var canvases = dashboard.Canvases ?? new List<DashboardCanvas>();
        DashboardCanvas? canvas;
        if (canvasKey.Length > 0)
        {
            canvas = canvases.FirstOrDefault(c => string.Equals(c.Id, canvasKey, StringComparison.OrdinalIgnoreCase))
                     ?? canvases.FirstOrDefault(c => string.Equals(c.Name, canvasKey, StringComparison.OrdinalIgnoreCase));
            if (canvas is null)
                throw new InvalidOperationException(Loc.T("画布不存在：{0}（可用：{1}）", canvasKey,
                    string.Join("、", canvases.Select(c => c.Id))));
        }
        else
        {
            canvas = dashboard.StartCanvas ?? canvases.FirstOrDefault();
        }
        if (canvas is null) throw new InvalidOperationException(Loc.T("看板没有任何画布"));
        canvas.Cards ??= new List<DashboardCard>();
        if (canvas.Cards.Count == 0)
            throw new InvalidOperationException(Loc.T("画布「{0}」没有卡片，无法排版", canvas.Name));

        DashboardLayoutPlan? plan = null;
        if (TryArg(args, "plan", out var planElement) && planElement.ValueKind == JsonValueKind.Object)
        {
            plan = JsonSerializer.Deserialize<DashboardLayoutPlan>(planElement.GetRawText(), AgentJson.Options);
            var validIds = canvas.Cards.Select(card => card.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var unknown = new List<string>();
            foreach (var row in plan?.Rows ?? new List<DashboardLayoutRow>())
            foreach (var item in row?.Cards ?? new List<DashboardLayoutItem>())
            {
                var id = (item?.CardId ?? "").Trim();
                if (id.Length > 0 && !validIds.Contains(id) && !unknown.Contains(id, StringComparer.OrdinalIgnoreCase))
                    unknown.Add(id);
            }
            if (unknown.Count > 0)
                throw new InvalidOperationException(Loc.T(
                    "布局计划引用了画布上不存在的卡片：{0}。可用卡片 id：{1}",
                    string.Join("、", unknown), string.Join("、", canvas.Cards.Select(card => card.Id))));
        }

        var rects = DashboardLayoutEngine.Arrange(canvas.Cards, dashboard.Width, dashboard.Height, null, plan);
        var placements = new List<object>();
        foreach (var card in canvas.Cards)
        {
            if (!rects.TryGetValue(card.Id, out var rect)) continue;
            card.X = rect.X;
            card.Y = rect.Y;
            card.W = rect.W;
            card.H = rect.H;
            placements.Add(new
            {
                cardId = card.Id,
                title = card.Title,
                type = card.Type,
                x = Math.Round(rect.X, 2),
                y = Math.Round(rect.Y, 2),
                w = Math.Round(rect.W, 2),
                h = Math.Round(rect.H, 2)
            });
        }

        var definitionNode = JsonSerializer.SerializeToNode(dashboard, AgentJson.Options) as JsonObject
                             ?? throw new InvalidOperationException(Loc.T("无法序列化排版后的看板"));
        var cardSummary = summary.Length > 0
            ? summary
            : Loc.T("已重新排版画布「{0}」，共 {1} 张卡片；确认后保存", canvas.Name, placements.Count);
        var artifact = BuildDefinitionDraft("dashboard", definitionNode, cardSummary)
                       ?? throw new InvalidOperationException(Loc.T("看板缺少 id 或 name，无法生成草稿卡片"));

        var content = new
        {
            ok = true,
            artifactId = artifact.Id,
            dashboardId = dashboard.Id,
            dashboardName = dashboard.Name,
            canvasId = canvas.Id,
            canvasName = canvas.Name,
            canvasCount = canvases.Count,
            arranged = placements,
            note = "Draft created for user review. It is NOT saved; the user must confirm it in the UI."
        };
        return new AgentToolResult
        {
            Content = AgentJson.Node(content)!.ToJsonString(AgentJson.Options),
            Ok = true,
            Summary = Loc.T("看板「{0}」已排版：画布「{1}」{2} 张卡片", dashboard.Name, canvas.Name, placements.Count),
            Artifact = artifact
        };
    }

    /// <summary>
    /// Resolves the dashboard a draft tool works on: either an unsaved `definition` object or a
    /// saved dashboard by id/name. Saved dashboards are cloned so the stored definition is never
    /// mutated by a draft. Definition inputs go through the same structural validation as
    /// test_definition / draft_definition.
    /// </summary>
    private DashboardDefinition LoadDashboardForDraft(JsonElement args, string toolName)
    {
        if (TryArg(args, "definition", out var definitionElement) && definitionElement.ValueKind == JsonValueKind.Object)
        {
            var definition = JsonSerializer.Deserialize<DashboardDefinition>(definitionElement.GetRawText(), AgentJson.Options)
                             ?? throw new InvalidOperationException(Loc.T("无法解析看板定义"));
            var check = ValidateDashboardDraft(definition);
            if (check.Error is not null) throw new InvalidOperationException(check.Error);
            return definition;
        }

        var key = (ArgString(args, "id") ?? "").Trim();
        if (key.Length == 0)
            throw new InvalidOperationException(Loc.T("{0} 需要看板 id 或 definition 对象", toolName));
        var stored = FindByKey(_store.Dashboards, key, item => item.Id, item => item.Name, item => item.Project)
                     ?? throw new InvalidOperationException(Loc.T("看板不存在：{0}", key));
        return JsonSerializer.Deserialize<DashboardDefinition>(
                   JsonSerializer.Serialize(stored, AgentJson.Options), AgentJson.Options)
               ?? throw new InvalidOperationException(Loc.T("无法解析看板定义"));
    }

    /// <summary>
    /// Deterministic AI styling: the model picks a curated preset and/or a few token overrides;
    /// the server validates them (hex colours only, contrast guard for text), stores the resolved
    /// theme on the draft dashboard and applies the tokens to the cards. Nothing is saved here.
    /// </summary>
    private AgentToolResult StyleDashboard(JsonElement args)
    {
        var summary = (ArgString(args, "summary") ?? "").Trim();
        var canvasKey = (ArgString(args, "canvasId") ?? "").Trim();
        var dashboard = LoadDashboardForDraft(args, "style_dashboard");

        var presetKey = (ArgString(args, "preset") ?? "").Trim();
        var preset = DashboardThemePresets.Find(presetKey);
        if (presetKey.Length > 0 && preset is null)
            throw new InvalidOperationException(Loc.T("未知的风格预设：{0}（可用：{1}）", presetKey,
                string.Join("、", DashboardThemePresets.All.Select(item => item.Key))));

        var theme = preset is null
            ? new DashboardTheme()
            : JsonSerializer.Deserialize<DashboardTheme>(
                  JsonSerializer.Serialize(preset.Tokens, AgentJson.Options), AgentJson.Options)!;

        var hasOverrides = TryArg(args, "tokens", out var tokensElement) &&
                           tokensElement.ValueKind == JsonValueKind.Object;
        if (hasOverrides)
        {
            var overrides = JsonSerializer.Deserialize<DashboardTheme>(tokensElement.GetRawText(), AgentJson.Options)
                            ?? throw new InvalidOperationException(Loc.T("无法解析主题令牌 tokens"));
            // Only keys actually present in the JSON override the preset; missing keys keep the preset value.
            var given = new HashSet<string>(
                (JsonNode.Parse(tokensElement.GetRawText()) as JsonObject)?.Select(pair => pair.Key) ?? Array.Empty<string>(),
                StringComparer.OrdinalIgnoreCase);
            bool Given(string name) => given.Contains(name);

            if (Given("primary")) theme.Primary = overrides.Primary;
            if (Given("accent")) theme.Accent = overrides.Accent;
            if (Given("positive")) theme.Positive = overrides.Positive;
            if (Given("negative")) theme.Negative = overrides.Negative;
            if (Given("background")) theme.Background = overrides.Background;
            if (Given("surface")) theme.Surface = overrides.Surface;
            if (Given("text")) theme.Text = overrides.Text;
            if (Given("muted")) theme.Muted = overrides.Muted;
            if (Given("border")) theme.Border = overrides.Border;
            if (Given("radius")) theme.Radius = overrides.Radius;
            if (Given("padding")) theme.Padding = overrides.Padding;
            if (Given("shadow")) theme.Shadow = overrides.Shadow;
            if (Given("fontFamily")) theme.FontFamily = overrides.FontFamily ?? "";
            if (Given("chartColors")) theme.ChartColors = overrides.ChartColors ?? new List<string>();
        }

        if (preset is null && !hasOverrides)
            throw new InvalidOperationException(Loc.T("style_dashboard 需要 preset 或 tokens（至少提供风格预设或令牌）"));

        var normalized = DashboardThemeRules.Normalize(theme)
                         ?? throw new InvalidOperationException(Loc.T(
                             "没有有效的主题令牌：颜色须为 #rgb 或 #rrggbb 十六进制，或半径 / 内边距 / 字体 / 阴影取值无效"));

        var warnings = new List<string>();
        if (normalized.Surface is not null && normalized.Text is not null &&
            DashboardThemeRules.ContrastRatio(normalized.Surface, normalized.Text) < DashboardThemeRules.MinTextContrast)
        {
            var ink = DashboardThemeRules.ContrastInk(normalized.Surface);
            warnings.Add(Loc.T("文字颜色 {0} 在底色 {1} 上对比度不足，已改为 {2}",
                normalized.Text, normalized.Surface, ink));
            normalized.Text = ink;
        }

        var canvases = dashboard.Canvases ?? new List<DashboardCanvas>();
        DashboardCanvas? canvas = null;
        if (canvasKey.Length > 0)
        {
            canvas = canvases.FirstOrDefault(c => string.Equals(c.Id, canvasKey, StringComparison.OrdinalIgnoreCase))
                     ?? canvases.FirstOrDefault(c => string.Equals(c.Name, canvasKey, StringComparison.OrdinalIgnoreCase));
            if (canvas is null)
                throw new InvalidOperationException(Loc.T("画布不存在：{0}（可用：{1}）", canvasKey,
                    string.Join("、", canvases.Select(c => c.Id))));
        }

        dashboard.Theme = normalized;
        var applied = DashboardThemeApplier.Apply(dashboard, normalized, canvas?.Id);

        var definitionNode = JsonSerializer.SerializeToNode(dashboard, AgentJson.Options) as JsonObject
                             ?? throw new InvalidOperationException(Loc.T("无法序列化排版后的看板"));
        var cardSummary = summary.Length > 0
            ? summary
            : Loc.T("已应用「{0}」风格到 {1} 张卡片；确认后保存", preset?.Title ?? "自定义", applied);
        var artifact = BuildDefinitionDraft("dashboard", definitionNode, cardSummary)
                       ?? throw new InvalidOperationException(Loc.T("看板缺少 id 或 name，无法生成草稿卡片"));

        var content = new
        {
            ok = true,
            artifactId = artifact.Id,
            dashboardId = dashboard.Id,
            dashboardName = dashboard.Name,
            preset = preset?.Key,
            scope = canvas is null ? "whole report" : "canvas:" + canvas.Id,
            theme = normalized,
            chartPalette = DashboardThemeRules.ResolveChartColors(normalized),
            appliedCards = applied,
            warnings,
            note = "Draft created for user review. It is NOT saved; the user must confirm it in the UI."
        };
        return new AgentToolResult
        {
            Content = AgentJson.Node(content)!.ToJsonString(AgentJson.Options),
            Ok = true,
            Summary = Loc.T("看板「{0}」已应用风格：{1} 张卡片", dashboard.Name, applied),
            Artifact = artifact
        };
    }

    // ---------------------------------------------------------------- image import

    /// <summary>
    /// Reference-image import: a vision model reads the attached screenshot / Figma PNG export
    /// into a design spec (style tokens + rows of blocks, never coordinates); the server builds a
    /// new dashboard draft deterministically through the layout engine and theme applier, binding
    /// only real workspace metrics / tables and degrading unmatched regions to text cards.
    /// </summary>
    private async Task<AgentToolResult> CreateDashboardFromImageAsync(JsonElement args, CancellationToken cancellationToken)
    {
        var uploadId = (ArgString(args, "uploadId") ?? "").Trim();
        if (uploadId.Length == 0)
            throw new InvalidOperationException(Loc.T("create_dashboard_from_image 需要 uploadId（用户上传的参考图片）"));
        if (_uploads is null) throw new InvalidOperationException(Loc.T("图片上传存储不可用"));
        if (_vision is null || !_vision.Configured)
            throw new InvalidOperationException(Loc.T(
                "未配置视觉模型：请在 Agent:Vision 中设置支持图片输入的 Model（以及需要时的 BaseUrl / ApiKey），或让主对话模型支持图片输入。"));

        var imagePath = _uploads.FindImage(uploadId)
                        ?? throw new InvalidOperationException(Loc.T("图片附件不存在或已过期，请重新上传"));
        var refresh = args.TryGetProperty("refresh", out var refreshElement) && refreshElement.ValueKind == JsonValueKind.True;
        var nameArg = (ArgString(args, "name") ?? "").Trim();
        var projectArg = (ArgString(args, "project") ?? "").Trim();
        var projectContext = projectArg.Length > 0 ? projectArg : (_currentProject ?? "");

        var warnings = new List<string>();
        DashboardDesignSpec? spec = null;
        if (!refresh) spec = ReadCachedDesignSpec(uploadId, warnings);
        if (spec is null)
        {
            spec = await AnalyzeDesignImageAsync(imagePath, projectContext, cancellationToken);
            _uploads.SaveSpec(uploadId, JsonSerializer.Serialize(spec, AgentJson.Options));
        }

        // Optional corrections: region title -> workspace metric/table id.
        var overrides = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (TryArg(args, "mapping", out var mappingElement) && mappingElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in mappingElement.EnumerateObject())
            {
                var key = (property.Name ?? "").Trim();
                var value = property.Value.ValueKind == JsonValueKind.String
                    ? (property.Value.GetString() ?? "").Trim()
                    : "";
                if (key.Length == 0 || value.Length == 0) continue;
                if (!_store.Metrics.Any(item => string.Equals(item.Id, value, StringComparison.OrdinalIgnoreCase)) &&
                    !_store.Tables.Any(item => string.Equals(item.Id, value, StringComparison.OrdinalIgnoreCase)))
                    throw new InvalidOperationException(Loc.T("mapping 里的 id 不存在：{0}（请使用工作区里度量值或表格的 id）", value));
                overrides[key] = value;
            }
        }
        var usedOverrides = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        MetricDefinition? FindMetric(string? key)
        {
            var k = (key ?? "").Trim();
            if (k.Length == 0) return null;
            var byId = _store.Metrics.FirstOrDefault(item => string.Equals(item.Id, k, StringComparison.OrdinalIgnoreCase));
            if (byId is not null) return byId;
            return _store.Metrics
                .Where(item => string.Equals((item.Name ?? "").Trim(), k, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(item => projectContext.Length > 0 &&
                    string.Equals((item.Project ?? "").Trim(), projectContext, StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();
        }

        TableDefinition? FindTable(string? key)
        {
            var k = (key ?? "").Trim();
            if (k.Length == 0) return null;
            var byId = _store.Tables.FirstOrDefault(item => string.Equals(item.Id, k, StringComparison.OrdinalIgnoreCase));
            if (byId is not null) return byId;
            return _store.Tables
                .Where(item => string.Equals((item.Name ?? "").Trim(), k, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(item => projectContext.Length > 0 &&
                    string.Equals((item.Project ?? "").Trim(), projectContext, StringComparison.OrdinalIgnoreCase))
                .FirstOrDefault();
        }

        var theme = BuildDesignTheme(spec, warnings);
        var dashboard = new DashboardDefinition
        {
            Id = "dash_" + Guid.NewGuid().ToString("N")[..8],
            Name = "",
            Project = ProjectDefaults.Normalize(projectArg.Length > 0 ? projectArg : _currentProject),
            Width = 1280,
            Height = 4000,
            Theme = theme,
            Canvases = { new DashboardCanvas { Id = "canvas_main", Name = Loc.T("主画布"), IsStart = true } }
        };
        var canvas = dashboard.Canvases[0];
        var plan = new DashboardLayoutPlan();
        var items = new List<object>();
        var unmapped = new List<string>();
        var cardIndex = 0;
        var degradedCount = 0;
        var truncated = false;

        foreach (var row in spec.Rows ?? new List<DashboardDesignRow>())
        {
            if (row?.Cards is null || row.Cards.Count == 0) continue;
            if (plan.Rows.Count >= 10)
            {
                truncated = true;
                break;
            }

            var planRow = new DashboardLayoutRow { Height = row.Height };
            foreach (var block in row.Cards)
            {
                if (block is null) continue;
                if (canvas.Cards.Count >= 40)
                {
                    truncated = true;
                    break;
                }

                var rawRole = (block.Role ?? "").Trim().ToLowerInvariant();
                var role = DesignRoleAliases.TryGetValue(rawRole, out var mappedRole) ? mappedRole : "text";
                var title = (block.Title ?? "").Trim();
                if (title.Length > 80) title = title[..80];
                var chartType = (block.ChartType ?? "").Trim().ToLowerInvariant();
                if (!DashboardChartTypes.Contains(chartType))
                {
                    if (DashboardChartTypes.Contains(rawRole))
                    {
                        chartType = rawRole;
                    }
                    else if (rawRole.EndsWith("_chart", StringComparison.Ordinal))
                    {
                        var stem = rawRole[..^6];
                        if (DashboardChartTypes.Contains(stem)) chartType = stem;
                    }
                }
                if (!DashboardChartTypes.Contains(chartType)) chartType = "bar";

                // Apply a user/AI mapping override by region title.
                if (title.Length > 0 && overrides.TryGetValue(title, out var mappedId))
                {
                    usedOverrides.Add(title);
                    if (_store.Metrics.Any(item => string.Equals(item.Id, mappedId, StringComparison.OrdinalIgnoreCase)))
                    {
                        block.MetricId = mappedId;
                        block.TableId = null;
                    }
                    else
                    {
                        block.TableId = mappedId;
                        block.MetricId = null;
                    }
                }

                var cardId = "card_" + (++cardIndex).ToString(CultureInfo.InvariantCulture);
                DashboardCard card;
                var bound = true;
                var roleLabel = role switch
                {
                    "metric" => Loc.T("指标"),
                    "chart" => Loc.T("图表"),
                    "table" => Loc.T("表格"),
                    _ => Loc.T("文字")
                };

                if (role == "metric")
                {
                    var metric = FindMetric(block.MetricId) ?? FindMetric(title);
                    if (metric is not null && !metric.IsSeries)
                    {
                        card = new DashboardCard
                        {
                            Id = cardId, Type = "metric", Title = title.Length > 0 ? title : metric.Name,
                            MetricId = metric.Id, W = 300, H = 160
                        };
                    }
                    else
                    {
                        bound = false;
                        card = DegradedTextCard(cardId, title, roleLabel, block.Text);
                    }
                }
                else if (role == "chart")
                {
                    var metric = FindMetric(block.MetricId) ?? FindMetric(title);
                    var table = metric is null ? (FindTable(block.TableId) ?? FindTable(title)) : null;
                    if (metric is not null && (metric.IsSeries || chartType is "waterfall" or "gauge"))
                    {
                        card = new DashboardCard
                        {
                            Id = cardId, Type = "chart", Title = title.Length > 0 ? title : metric.Name,
                            MetricId = metric.Id, ChartType = chartType, W = 560, H = 320
                        };
                    }
                    else if (table is not null)
                    {
                        card = new DashboardCard
                        {
                            Id = cardId, Type = "chart", Title = title.Length > 0 ? title : table.Name,
                            TableId = table.Id, ChartType = chartType, W = 560, H = 320
                        };
                    }
                    else
                    {
                        bound = false;
                        card = DegradedTextCard(cardId, title, roleLabel, block.Text);
                    }
                }
                else if (role == "table")
                {
                    var table = FindTable(block.TableId) ?? FindTable(title);
                    if (table is not null)
                    {
                        card = new DashboardCard
                        {
                            Id = cardId, Type = "table", Title = title.Length > 0 ? title : table.Name,
                            TableId = table.Id, W = 600, H = 340
                        };
                    }
                    else
                    {
                        bound = false;
                        card = DegradedTextCard(cardId, title, roleLabel, block.Text);
                    }
                }
                else
                {
                    var text = (block.Text ?? "").Trim();
                    if (text.Length == 0) text = title;
                    if (text.Length == 0) continue;
                    if (text.Length > 2000) text = text[..2000];
                    card = new DashboardCard
                    {
                        Id = cardId, Type = "text", Title = title, Text = text, W = 360, H = 90, FontSize = 14
                    };
                }

                if (!bound) degradedCount++;
                canvas.Cards.Add(card);
                planRow.Cards.Add(new DashboardLayoutItem
                {
                    CardId = card.Id,
                    Span = block.Span is { } span && span > 0 ? Math.Clamp(span, 1, 24) : null
                });
                items.Add(new
                {
                    cardId = card.Id,
                    title = card.Title,
                    role,
                    bound,
                    type = card.Type,
                    metricId = card.MetricId,
                    tableId = card.TableId,
                    chartType = card.Type == "chart" ? card.ChartType : null
                });
                if (!bound) unmapped.Add(string.IsNullOrWhiteSpace(card.Title) ? roleLabel : card.Title!);
            }

            if (planRow.Cards.Count > 0) plan.Rows.Add(planRow);
            if (canvas.Cards.Count >= 40)
            {
                truncated = true;
                break;
            }
        }

        if (truncated) warnings.Add(Loc.T("参考图区块较多，已截取前 10 行 / 40 张卡片"));
        if (canvas.Cards.Count == 0)
            throw new InvalidOperationException(Loc.T("参考图中没有可用的区块（请上传包含看板卡片区域的截图）"));
        foreach (var key in overrides.Keys.Where(key => !usedOverrides.Contains(key)))
            warnings.Add(Loc.T("mapping 里的「{0}」没有匹配到图片中的区块标题", key));

        // Geometry: the layout engine computes exact non-overlapping rectangles from the rows/spans.
        var rects = DashboardLayoutEngine.Arrange(canvas.Cards, dashboard.Width, dashboard.Height, null, plan);
        var bottom = rects.Count > 0 ? rects.Values.Max(rect => rect.Y + rect.H) : 0;
        var targetHeight = Math.Clamp(Math.Ceiling(bottom + 24), 600, 2400);
        if (bottom + 24 > 2400)
            rects = DashboardLayoutEngine.Arrange(canvas.Cards, dashboard.Width, targetHeight, null, plan);
        dashboard.Height = targetHeight;
        foreach (var card in canvas.Cards)
        {
            if (!rects.TryGetValue(card.Id, out var rect)) continue;
            card.X = rect.X;
            card.Y = rect.Y;
            card.W = rect.W;
            card.H = rect.H;
        }
        if (theme is not null) DashboardThemeApplier.Apply(dashboard, theme);

        var titleText = nameArg.Length > 0 ? nameArg : (spec.Title ?? "").Trim();
        if (titleText.Length > 80) titleText = titleText[..80];
        if (titleText.Length == 0) titleText = Loc.T("图片导入看板");
        dashboard.Name = titleText;

        var definitionNode = JsonSerializer.SerializeToNode(dashboard, AgentJson.Options) as JsonObject
                             ?? throw new InvalidOperationException(Loc.T("无法序列化生成的看板"));
        var customSummary = (ArgString(args, "summary") ?? "").Trim();
        var cardSummary = customSummary.Length > 0
            ? customSummary
            : Loc.T("已按参考图重建看板：{0} 张卡片，其中 {1} 张未匹配到数据（已转为文本卡片）",
                canvas.Cards.Count, degradedCount);
        var artifact = BuildDefinitionDraft("dashboard", definitionNode, cardSummary)
                       ?? throw new InvalidOperationException(Loc.T("看板缺少 id 或 name，无法生成草稿卡片"));

        var content = new
        {
            ok = true,
            artifactId = artifact.Id,
            dashboardId = dashboard.Id,
            name = dashboard.Name,
            width = dashboard.Width,
            height = dashboard.Height,
            theme = dashboard.Theme,
            cards = items,
            unmapped,
            warnings,
            note = "Draft created for user review. It is NOT saved. The dashboard is rebuilt with the same style and structure bound to real workspace data; it is not a pixel-perfect copy and the image itself is not placed in the dashboard."
        };
        return new AgentToolResult
        {
            Content = AgentJson.Node(content)!.ToJsonString(AgentJson.Options),
            Ok = true,
            Summary = Loc.T("已从参考图生成看板草稿「{0}」", dashboard.Name),
            Artifact = artifact
        };
    }

    private DashboardDesignSpec? ReadCachedDesignSpec(string uploadId, List<string> warnings)
    {
        var json = _uploads?.LoadSpec(uploadId);
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<DashboardDesignSpec>(json, AgentJson.Options);
        }
        catch (JsonException)
        {
            warnings.Add(Loc.T("缓存的图片设计结果无法解析，已重新分析图片"));
            return null;
        }
    }

    private async Task<DashboardDesignSpec> AnalyzeDesignImageAsync(string imagePath, string projectContext,
        CancellationToken cancellationToken)
    {
        var bytes = await File.ReadAllBytesAsync(imagePath, cancellationToken);
        var dataUrl = $"data:{AgentUploadStore.ContentType(imagePath)};base64,{Convert.ToBase64String(bytes)}";

        bool InScope(string? project) => projectContext.Length == 0 ||
            string.Equals((project ?? "").Trim(), projectContext, StringComparison.OrdinalIgnoreCase);
        List<DesignCatalogEntry> MetricEntries(IEnumerable<MetricDefinition> source) => source
            .Take(150)
            .Select(item => new DesignCatalogEntry(item.Id, item.Name,
                item.IsSql ? "sql" : item.IsDerived ? "derived" : item.IsSeries ? "series" : "scalar",
                AgentJson.Truncate(item.Description, 80)))
            .ToList();
        List<DesignCatalogEntry> TableEntries(IEnumerable<TableDefinition> source) => source
            .Take(80)
            .Select(item => new DesignCatalogEntry(item.Id, item.Name,
                item.IsSql ? "sql" : item.IsGrouped ? "grouped" : "detail",
                AgentJson.Truncate(item.Description, 80)))
            .ToList();

        var metrics = MetricEntries(_store.Metrics.Where(item => InScope(item.Project)));
        if (metrics.Count == 0) metrics = MetricEntries(_store.Metrics);
        var tables = TableEntries(_store.Tables.Where(item => InScope(item.Project)));
        if (tables.Count == 0) tables = TableEntries(_store.Tables);

        var catalog = AgentJson.Node(new { metrics, tables })!.ToJsonString(AgentJson.Options);
        var prompt = BuildDesignPrompt(projectContext, catalog);
        var completion = await _vision!.Client.CompleteAsync(
            new[] { AgentChatMessage.UserWithImages(prompt, new[] { dataUrl }) },
            Array.Empty<AgentToolSpec>(), cancellationToken);
        return ParseDesignSpec(completion.Content);
    }

    private static string BuildDesignPrompt(string projectContext, string catalogJson) => $$"""
        You are a BI dashboard design analyst. Analyze the attached dashboard screenshot (it may come from Figma or another BI tool) and describe how to rebuild it in ReportStudio. Return ONLY one JSON object — no markdown fences, no commentary.

        JSON shape:
        {
          "title": "short report title read from the image (or a sensible one in the image's language)",
          "preset": "default | business | cockpit | warm (optional nearest curated style)",
          "style": {
            "primary": "#rrggbb", "accent": "#rrggbb", "background": "#rrggbb (page/canvas)", "surface": "#rrggbb (card background)",
            "text": "#rrggbb", "muted": "#rrggbb", "border": "#rrggbb",
            "radius": 10, "padding": 16, "shadow": true, "fontFamily": "" | "sans" | "serif" | "kai" | "mono",
            "chartColors": ["#rrggbb", "up to 8 colours"]
          },
          "rows": [
            { "height": 120, "cards": [
              { "role": "metric | chart | table | text", "title": "visible title", "span": 3,
                "metricId": "exact id from the catalog or null", "tableId": "exact id from the catalog or null",
                "chartType": "bar|barh|line|area|pie|donut|scatter|bubble|waterfall|funnel|gauge|treemap|heatmap",
                "text": "short body text for text blocks" }
            ] }
          ]
        }

        Rules:
        - Describe the layout from top to bottom: one entry in `rows` per visual band. Cards in the same row share a band; `span` is the relative width (1-24, about 12 across a row: four equal KPIs use span 3, a 2:1 split uses 8 and 4, a full-width table uses 12). NEVER output x/y/w/h coordinates.
        - Use role "metric" for KPI number tiles, "chart" for charts, "table" for tables/lists, "text" for titles, notes, filters or any region without data.
        - Colours: read them from the image as #rrggbb hex (approximate is fine). Pick `preset` as the closest curated style and only override the style fields that differ from it. Omit fields you cannot read.
        - Bind data ONLY to real catalog entries below, by exact `id`. Match the visible title/caption to a metric/table name or description semantically (translation is fine). If nothing clearly matches, leave `metricId`/`tableId` null — NEVER invent ids and NEVER guess numbers. Regions that cannot be bound are saved as text cards.
        - For chart blocks choose the best `chartType` for the data shape (trend -> line/area, ranking -> bar, share -> pie/donut, target -> gauge). A chart bound to a scalar metric only works with waterfall or gauge; otherwise bind a series metric or a table.
        - At most 10 rows and 40 cards. Write titles and text in the image's language.

        Current project context: {{(projectContext.Length > 0 ? projectContext : "(all projects)")}}

        Workspace catalog (metrics and tables you may bind):
        {{catalogJson}}
        """;

    private static DashboardDesignSpec ParseDesignSpec(string? content)
    {
        var text = (content ?? "").Trim();
        if (text.Length == 0) throw new InvalidOperationException(Loc.T("视觉模型没有返回设计内容"));
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLine = text.IndexOf('\n');
            if (firstLine >= 0) text = text[(firstLine + 1)..];
            var fence = text.LastIndexOf("```", StringComparison.Ordinal);
            if (fence >= 0) text = text[..fence];
        }
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start)
            throw new InvalidOperationException(Loc.T("视觉模型没有返回可解析的设计 JSON：{0}", AgentJson.Truncate(text, 200)));
        try
        {
            return JsonSerializer.Deserialize<DashboardDesignSpec>(text[start..(end + 1)], AgentJson.Options)
                   ?? throw new InvalidOperationException(Loc.T("视觉模型返回的设计 JSON 为空"));
        }
        catch (JsonException ex)
        {
            throw new InvalidOperationException(Loc.T("视觉模型返回的设计 JSON 无法解析：{0}", AgentJson.Truncate(ex.Message, 200)));
        }
    }

    /// <summary>Merges the spec's style over the nearest preset (or a blank theme), validates it and guards text contrast.</summary>
    private static DashboardTheme? BuildDesignTheme(DashboardDesignSpec spec, List<string> warnings)
    {
        var preset = DashboardThemePresets.Find(spec.Preset);
        var theme = preset is null
            ? new DashboardTheme()
            : JsonSerializer.Deserialize<DashboardTheme>(
                  JsonSerializer.Serialize(preset.Tokens, AgentJson.Options), AgentJson.Options)!;
        var style = spec.Style;
        if (style is not null)
        {
            if (style.Primary is not null) theme.Primary = style.Primary;
            if (style.Accent is not null) theme.Accent = style.Accent;
            if (style.Positive is not null) theme.Positive = style.Positive;
            if (style.Negative is not null) theme.Negative = style.Negative;
            if (style.Background is not null) theme.Background = style.Background;
            if (style.Surface is not null) theme.Surface = style.Surface;
            if (style.Text is not null) theme.Text = style.Text;
            if (style.Muted is not null) theme.Muted = style.Muted;
            if (style.Border is not null) theme.Border = style.Border;
            if (style.Radius is not null) theme.Radius = style.Radius;
            if (style.Padding is not null) theme.Padding = style.Padding;
            if (style.Shadow is not null) theme.Shadow = style.Shadow;
            if (!string.IsNullOrWhiteSpace(style.FontFamily)) theme.FontFamily = style.FontFamily;
            if (style.ChartColors is { Count: > 0 }) theme.ChartColors = style.ChartColors;
        }

        var normalized = DashboardThemeRules.Normalize(theme);
        if (normalized is null) return null;
        if (normalized.Surface is not null && normalized.Text is not null &&
            DashboardThemeRules.ContrastRatio(normalized.Surface, normalized.Text) < DashboardThemeRules.MinTextContrast)
        {
            var ink = DashboardThemeRules.ContrastInk(normalized.Surface);
            warnings.Add(Loc.T("文字颜色 {0} 在底色 {1} 上对比度不足，已改为 {2}",
                normalized.Text, normalized.Surface, ink));
            normalized.Text = ink;
        }
        return normalized;
    }

    private static DashboardCard DegradedTextCard(string id, string title, string roleLabel, string? text)
    {
        var body = string.IsNullOrWhiteSpace(text)
            ? Loc.T("参考图中的{0}区域未匹配到工作区数据，请在设计器中绑定度量值或表格。", roleLabel)
            : text!.Trim();
        if (body.Length > 2000) body = body[..2000];
        return new DashboardCard
        {
            Id = id, Type = "text", Title = title, Text = body, W = 360, H = 90, FontSize = 13
        };
    }

    private static AgentArtifact? BuildDefinitionDraftFromJson(string kind, JsonElement definitionElement, string? summary)
    {
        if (definitionElement.ValueKind != JsonValueKind.Object) return null;
        if (JsonNode.Parse(definitionElement.GetRawText()) is not JsonObject definition) return null;
        return BuildDefinitionDraft(kind, definition, summary);
    }

    private static AgentArtifact? BuildDefinitionDraft(string kind, JsonObject definition, string? summary)
    {
        var name = ReadString(definition, "name");
        var id = ReadString(definition, "id");
        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(id)) return null;
        var trimmedSummary = (summary ?? "").Trim();
        var data = new JsonObject
        {
            ["definitionKind"] = kind,
            ["definition"] = definition.DeepClone()
        };
        if (trimmedSummary.Length > 0) data["summary"] = trimmedSummary;
        return new AgentArtifact
        {
            Id = NewId("def"),
            Kind = "definitionDraft",
            Title = name!,
            Summary = trimmedSummary.Length > 0 ? trimmedSummary : null,
            Data = data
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

        DocxStylePreset? preset = null;
        if (format == "docx")
        {
            var requested = (ArgString(args, "style") ?? "").Trim();
            preset = requested.Length == 0 ? DocxStylePresets.Default : DocxStylePresets.Find(requested);
            if (preset is null)
                throw new InvalidOperationException(Loc.T("模板风格只支持 default、business、tech 或 warm"));
        }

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
            var binary = DocxDraftBuilder.Build(title, content, preset!.Key);
            bytes = binary.Length;
            data["base64"] = Convert.ToBase64String(binary);
            data["style"] = preset.Key;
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
            style = preset?.Key,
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

    // ---------------------------------------------------------------- template doctor / analysis

    private TemplateDefinition FindTemplateOrThrow(string? key)
    {
        var text = (key ?? "").Trim();
        if (text.Length == 0) throw new InvalidOperationException(Loc.T("请提供模板 id 或名称"));
        return _store.Templates.FirstOrDefault(item =>
                   string.Equals(item.Id, text, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(item.Name, text, StringComparison.OrdinalIgnoreCase))
               ?? throw new InvalidOperationException(Loc.T("模板不存在：{0}", text));
    }

    private AgentToolResult InspectTemplate(JsonElement args)
    {
        var doctor = _templateDoctor ?? throw new InvalidOperationException(Loc.T("当前环境未启用模板体检。"));
        var template = FindTemplateOrThrow(ArgString(args, "id"));
        var health = doctor.Inspect(template);
        var payload = TemplateHealthPayload(health);
        var summary = health.ErrorCount > 0
            ? Loc.T("模板体检：{0} 个错误、{1} 个提醒，可自动修复 {2} 项", health.ErrorCount, health.WarningCount, health.FixableCount)
            : Loc.T("模板体检通过：{0} 个标签全部有效（{1} 个提醒）", health.TagCount, health.WarningCount);
        var node = AgentJson.Node(payload)!;
        var artifact = new AgentArtifact
        {
            Id = NewId("health"),
            Kind = "templateHealth",
            Title = Loc.T("模板体检：{0}", template.Name),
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

    private static Dictionary<string, object?> TemplateHealthPayload(TemplateHealthReport health) =>
        new()
        {
            ["ok"] = health.ErrorCount == 0,
            ["templateId"] = health.TemplateId,
            ["templateName"] = health.TemplateName,
            ["templateType"] = health.TemplateType,
            ["version"] = health.Version,
            ["tagCount"] = health.TagCount,
            ["resolvedCount"] = health.ResolvedCount,
            ["errorCount"] = health.ErrorCount,
            ["warningCount"] = health.WarningCount,
            ["fixableCount"] = health.FixableCount,
            ["canAutoFix"] = health.CanAutoFix,
            ["chartCount"] = health.ChartCount,
            ["issues"] = health.Issues.Select(issue => new
            {
                severity = issue.Severity,
                code = issue.Code,
                message = issue.Message,
                raw = issue.Raw,
                location = issue.Location,
                targetKind = issue.TargetKind,
                targetKey = issue.TargetKey,
                suggestion = issue.Suggestion,
                suggestionLabel = issue.SuggestionLabel,
                suggestedRaw = issue.SuggestedRaw,
                autoFixable = issue.AutoFixable
            }).ToList(),
            ["warnings"] = health.Warnings.Distinct().Take(30).ToList()
        };

    private AgentToolResult ReviewReport(JsonElement args)
    {
        var service = _reportReview ?? throw new InvalidOperationException(Loc.T("当前环境未启用报告点评。"));
        var request = new ReportReviewRequest
        {
            TemplateId = ArgString(args, "templateId"),
            Project = (ArgString(args, "project") ?? "").Trim() is { Length: > 0 } project ? project : _currentProject,
            From = ArgDate(args, "from"),
            To = ArgDate(args, "to")
        };
        var review = service.Review(request);
        var payload = new Dictionary<string, object?>
        {
            ["generatedAt"] = review.GeneratedAt,
            ["templateId"] = review.TemplateId,
            ["templateName"] = review.TemplateName,
            ["project"] = review.Project,
            ["templates"] = review.Templates.Select(item => new
            {
                templateId = item.TemplateId,
                name = item.Name,
                errorCount = item.ErrorCount,
                warningCount = item.WarningCount,
                issues = item.Issues.Take(20).Select(issue => new
                {
                    severity = issue.Severity,
                    code = issue.Code,
                    message = issue.Message,
                    raw = issue.Raw,
                    location = issue.Location,
                    suggestion = issue.Suggestion,
                    suggestedRaw = issue.SuggestedRaw
                }).ToList()
            }).ToList(),
            ["metrics"] = review.Metrics.Select(MetricHistoryPayload).ToList(),
            ["alerts"] = review.Alerts,
            ["recentSnapshots"] = review.RecentSnapshots,
            ["notes"] = review.Notes
        };
        var node = AgentJson.Node(payload)!;
        var summary = Loc.T("报告点评素材：{0} 个模板、{1} 个指标、{2} 个需关注告警",
            review.Templates.Count, review.Metrics.Count, review.Alerts?.Items.Count ?? 0);
        var artifact = new AgentArtifact
        {
            Id = NewId("review"),
            Kind = "reportReview",
            Title = review.TemplateName is { Length: > 0 } name
                ? Loc.T("报告点评：{0}", name)
                : Loc.T("报告点评：{0}", review.Project ?? Loc.T("工作区")),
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

    private static object MetricHistoryPayload(MetricHistory history) => new
    {
        metricId = history.MetricId,
        metricName = history.MetricName,
        project = history.Project,
        isSeries = history.IsSeries,
        summary = history.Summary,
        quality = history.Quality,
        series = history.Series.Take(20).ToList(),
        recentPoints = history.Points.TakeLast(15).Select(point => new
        {
            snapshotName = point.SnapshotName,
            asOf = point.AsOf,
            display = point.Display,
            numeric = point.Numeric,
            delta = point.Delta,
            deltaPct = point.DeltaPct,
            error = point.Error
        }).ToList()
    };

    private AgentToolResult AnalyzeMetricChanges(JsonElement args)
    {
        var metrics = ArgStringList(args, "metrics");
        if (metrics.Count == 0) throw new InvalidOperationException(Loc.T("analyze_metric_changes 需要 metrics（至少一个度量值）"));
        if (metrics.Count > 8) throw new InvalidOperationException(Loc.T("analyze_metric_changes 一次最多分析 8 个度量值"));
        var current = ArgParameters(args, "currentParameters");
        var previous = ArgParameters(args, "previousParameters");
        var request = new MetricAttributionRequest
        {
            MetricIds = metrics,
            Project = (ArgString(args, "project") ?? "").Trim() is { Length: > 0 } project ? project : _currentProject,
            From = ArgDate(args, "from"),
            To = ArgDate(args, "to"),
            Dimension = (ArgString(args, "dimension") ?? "").Trim() is { Length: > 0 } dimension ? dimension : null,
            CurrentParameters = current.Count > 0 ? current : null,
            PreviousParameters = previous.Count > 0 ? previous : null,
            Limit = Math.Clamp(ArgInt(args, "limit", 20), 1, 50)
        };
        var result = _attribution.Analyze(request,
            entry => _security?.CanSeeScope(entry.RowSecurityRole) ?? true);
        var payload = new Dictionary<string, object?>
        {
            ["generatedAt"] = result.GeneratedAt,
            ["metrics"] = result.Metrics.Select(item => new
            {
                metricId = item.MetricId,
                metricName = item.MetricName,
                isSeries = item.IsSeries,
                history = item.History is null ? null : MetricHistoryPayload(item.History),
                dimension = item.Dimension,
                basis = item.Basis,
                attributionNote = item.AttributionNote,
                currentParameters = item.CurrentParameters,
                previousParameters = item.PreviousParameters,
                totalCurrent = item.TotalCurrent,
                totalPrevious = item.TotalPrevious,
                totalDelta = item.TotalDelta,
                rows = item.Rows
            }).ToList(),
            ["warnings"] = result.Warnings
        };
        var node = AgentJson.Node(payload)!;
        var withRows = result.Metrics.Count(item => item.Rows.Count > 0);
        var summary = Loc.T("完成 {0} 个度量值的变化分析", result.Metrics.Count) +
                      (withRows > 0 ? Loc.T("（{0} 个含维度贡献）", withRows) : "");
        return new AgentToolResult
        {
            Content = node.ToJsonString(AgentJson.Options),
            Ok = true,
            Summary = summary,
            View = node
        };
    }

    private AgentToolResult TriageAlerts(JsonElement args)
    {
        var project = (ArgString(args, "project") ?? "").Trim() is { Length: > 0 } value ? value : _currentProject;
        var report = _alertTriage.Build(DateTime.Now, project, ArgBool(args, "includeOk", false),
            alert => _security?.CanSeeScope(alert.RowSecurityRole) ?? true);
        var payload = new Dictionary<string, object?>
        {
            ["generatedAt"] = report.GeneratedAt,
            ["total"] = report.Total,
            ["firing"] = report.Firing,
            ["failed"] = report.Failed,
            ["overdue"] = report.Overdue,
            ["neverRun"] = report.NeverRun,
            ["ok"] = report.Ok,
            ["items"] = report.Items
        };
        var node = AgentJson.Node(payload)!;
        var summary = Loc.T("告警分诊：触发 {0}、失败 {1}、超时 {2}、未运行 {3}（共 {4} 条）",
            report.Firing, report.Failed, report.Overdue, report.NeverRun, report.Total);
        return new AgentToolResult
        {
            Content = node.ToJsonString(AgentJson.Options),
            Ok = true,
            Summary = summary,
            View = node
        };
    }

    private AgentToolResult ScanSensitiveFields(JsonElement args)
    {
        var sourceId = ArgString(args, "sourceId");
        var project = (ArgString(args, "project") ?? "").Trim() is { Length: > 0 } value ? value : _currentProject;
        var result = _sensitiveFields.Scan(sourceId, project, ArgBool(args, "includeSamples", false));
        var node = AgentJson.Node(result)!;
        var summary = Loc.T("敏感字段扫描：{0} 个数据源，发现 {1} 个候选字段", result.SourcesScanned, result.Findings.Count);
        return new AgentToolResult
        {
            Content = node.ToJsonString(AgentJson.Options),
            Ok = true,
            Summary = summary,
            View = node
        };
    }

    private AgentToolResult DraftReportPackage(JsonElement args)
    {
        var artifacts = new List<AgentArtifact>();
        var manifest = new List<object>();
        var parameters = ArgParameters(args);
        var items = new List<JsonElement>();
        if (TryArg(args, "items", out var itemsElement) && itemsElement.ValueKind == JsonValueKind.Array)
            items.AddRange(itemsElement.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object));
        var hasTemplate = TryArg(args, "template", out var templateElement) && templateElement.ValueKind == JsonValueKind.Object;
        if (items.Count == 0 && !hasTemplate)
            throw new InvalidOperationException(Loc.T("报告包至少需要一个定义或一个模板草稿。"));
        if (items.Count > 12)
            throw new InvalidOperationException(Loc.T("报告包一次最多包含 12 个定义草稿。"));

        using var db = new DuckDbSession();
        foreach (var item in items)
        {
            var kind = (ArgString(item, "kind") ?? "").Trim().ToLowerInvariant();
            if (kind is not ("metric" or "table" or "datasource" or "dashboard" or "schedule" or "alert"))
                throw new InvalidOperationException(Loc.T("报告包条目的 kind 不支持：{0}", kind));
            if (!TryArg(item, "definition", out var definitionElement) || definitionElement.ValueKind != JsonValueKind.Object)
                throw new InvalidOperationException(Loc.T("报告包条目缺少 definition 对象（{0}）", kind));
            var itemName = ArgString(definitionElement, "name") ?? ArgString(definitionElement, "id") ?? kind;
            var summary = (ArgString(item, "summary") ?? "").Trim();
            try
            {
                switch (kind)
                {
                    case "metric":
                    {
                        var metric = JsonSerializer.Deserialize<MetricDefinition>(definitionElement.GetRawText(), AgentJson.Options)
                                     ?? throw new InvalidOperationException(Loc.T("无法解析度量值定义"));
                        _metrics.EvaluateDefinition(metric, db, parameters);
                        break;
                    }
                    case "table":
                    {
                        var table = JsonSerializer.Deserialize<TableDefinition>(definitionElement.GetRawText(), AgentJson.Options)
                                    ?? throw new InvalidOperationException(Loc.T("无法解析表格定义"));
                        _tables.Build(table, db, parameters);
                        break;
                    }
                    case "dashboard":
                    {
                        var dashboard = JsonSerializer.Deserialize<DashboardDefinition>(definitionElement.GetRawText(), AgentJson.Options)
                                        ?? throw new InvalidOperationException(Loc.T("无法解析看板定义"));
                        var check = ValidateDashboardDraft(dashboard);
                        if (check.Error is not null) throw new InvalidOperationException(check.Error);
                        break;
                    }
                }

                var call = new JsonObject
                {
                    ["kind"] = kind,
                    ["definition"] = JsonNode.Parse(definitionElement.GetRawText()),
                    ["summary"] = summary
                };
                using var callDocument = JsonDocument.Parse(call.ToJsonString(AgentJson.Options));
                var draft = DraftDefinition(callDocument.RootElement);
                if (draft.Artifact is null) throw new InvalidOperationException(Loc.T("未生成草稿卡片"));
                artifacts.Add(draft.Artifact);
                manifest.Add(new
                {
                    artifactId = draft.Artifact.Id,
                    artifactKind = draft.Artifact.Kind,
                    kind,
                    id = draft.Artifact.Data?["definition"]?["id"]?.GetValue<string>(),
                    name = draft.Artifact.Data?["definition"]?["name"]?.GetValue<string>(),
                    title = draft.Artifact.Title
                });
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException(Loc.T("报告包条目「{0}」校验失败：{1}", itemName, ex.Message));
            }
        }

        if (hasTemplate)
        {
            using var templateDocument = JsonDocument.Parse(templateElement.GetRawText());
            var templateResult = CreateTemplateDraft(templateDocument.RootElement);
            if (templateResult.Artifact is null) throw new InvalidOperationException(Loc.T("模板初稿生成失败"));
            artifacts.Add(templateResult.Artifact);
            manifest.Add(new
            {
                artifactId = templateResult.Artifact.Id,
                artifactKind = templateResult.Artifact.Kind,
                kind = "template",
                id = "",
                name = templateResult.Artifact.Title,
                title = templateResult.Artifact.Title
            });
        }

        var payload = new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["count"] = artifacts.Count,
            ["artifacts"] = manifest,
            ["saved"] = false,
            ["note"] = "Package draft created for user review. Nothing is saved; the user must confirm each card in the UI."
        };
        var node = AgentJson.Node(payload)!;
        var summaryText = Loc.T("已生成报告包草稿：{0} 个组件（均未保存）", artifacts.Count);
        return new AgentToolResult
        {
            Content = node.ToJsonString(AgentJson.Options),
            Ok = true,
            Summary = summaryText,
            View = node,
            Artifacts = artifacts
        };
    }

    // ---------------------------------------------------------------- legacy report migration

    private AgentToolResult MigrateLegacyReport(JsonElement args)
    {
        if (_uploads is null)
            throw new InvalidOperationException(Loc.T("当前环境未启用文件上传。"));
        var uploadId = (ArgString(args, "uploadId") ?? "").Trim();
        if (uploadId.Length == 0) throw new InvalidOperationException(Loc.T("migrate_legacy_report 需要 uploadId"));
        var path = _uploads.FindDocument(uploadId, out var extension)
                   ?? throw new InvalidOperationException(Loc.T("未找到上传的文档或文件已过期：{0}", uploadId));
        var name = (ArgString(args, "name") ?? "").Trim();
        if (name.Length == 0) name = Path.GetFileName(path);
        var project = (ArgString(args, "project") ?? "").Trim() is { Length: > 0 } value ? value : _currentProject;
        var result = new LegacyReportMigrator(_store).Migrate(File.ReadAllBytes(path), extension, name, project,
            ArgString(args, "targetFormat"));
        var titleOverride = (ArgString(args, "title") ?? "").Trim();
        if (titleOverride.Length > 0)
        {
            result.Title = titleOverride.Length > 80 ? titleOverride[..80] : titleOverride;
            if (result.DatasourceDraft is not null) result.DatasourceDraft["name"] = result.Title;
        }

        var artifacts = new List<AgentArtifact>();
        var manifest = new List<object>();
        if (result.TemplateFormat.Length > 0)
        {
            var bytes = result.TemplateBase64 is null ? null : Convert.FromBase64String(result.TemplateBase64);
            var artifact = BuildMigratedTemplateDraft(result.Title, result.TemplateFormat, result.Project,
                Loc.T("旧报表迁移草稿（{0}）", result.TemplateFormat.ToUpperInvariant()), result.TemplateContent, bytes);
            artifacts.Add(artifact);
            manifest.Add(new { artifactId = artifact.Id, artifactKind = artifact.Kind, kind = "template", format = result.TemplateFormat, title = artifact.Title });
        }
        if (result.DatasourceDraft is not null)
        {
            var datasourceArtifact = BuildDefinitionDraft("datasource", result.DatasourceDraft,
                Loc.T("由 Excel 旧报表提取的内联数据源草稿"));
            if (datasourceArtifact is not null)
            {
                artifacts.Add(datasourceArtifact);
                manifest.Add(new { artifactId = datasourceArtifact.Id, artifactKind = datasourceArtifact.Kind, kind = "datasource", title = datasourceArtifact.Title });
            }
        }

        var data = new
        {
            sourceType = result.SourceType,
            sourceName = result.SourceName,
            title = result.Title,
            project = result.Project,
            templateFormat = result.TemplateFormat,
            tagCount = result.TagCount,
            appliedCount = result.AppliedCount,
            mappings = result.Mappings,
            issues = result.Issues,
            notes = result.Notes,
            sheetNames = result.SheetNames,
            outlinePreview = AgentJson.Truncate(result.Outline, 2000),
            datasource = result.DatasourceDraft is null ? null : new
            {
                id = result.DatasourceDraft["id"]?.GetValue<string>(),
                name = result.DatasourceDraft["name"]?.GetValue<string>(),
                columnCount = result.DatasourceDraft["inlineColumns"]?.AsArray().Count ?? 0,
                rowCount = result.DatasourceDraft["inlineRows"]?.AsArray().Count ?? 0
            }
        };
        var reportArtifact = new AgentArtifact
        {
            Id = NewId("mig"),
            Kind = "migrationReport",
            Title = Loc.T("旧报表迁移：{0}", result.Title),
            Summary = Loc.T("迁移 {0} 个占位符，{1} 个问题，{2} 个草稿", result.AppliedCount, result.Issues.Count, artifacts.Count),
            Data = AgentJson.Node(data)!
        };
        artifacts.Insert(0, reportArtifact);
        manifest.Insert(0, new { artifactId = reportArtifact.Id, artifactKind = reportArtifact.Kind, kind = "migrationReport", title = reportArtifact.Title });

        var payload = new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["sourceType"] = result.SourceType,
            ["title"] = result.Title,
            ["project"] = result.Project,
            ["templateFormat"] = result.TemplateFormat,
            ["tagCount"] = result.TagCount,
            ["appliedCount"] = result.AppliedCount,
            ["mappings"] = result.Mappings,
            ["issues"] = result.Issues,
            ["notes"] = result.Notes,
            ["artifacts"] = manifest,
            ["saved"] = false,
            ["note"] = "Migration drafts created for user review. Nothing is saved until the user confirms each card."
        };
        var node = AgentJson.Node(payload)!;
        var summary = Loc.T("旧报表迁移完成：{0} 个占位符，{1} 个问题", result.AppliedCount, result.Issues.Count);
        return new AgentToolResult
        {
            Content = node.ToJsonString(AgentJson.Options),
            Ok = true,
            Summary = summary,
            View = node,
            Artifacts = artifacts
        };
    }

    private AgentArtifact BuildMigratedTemplateDraft(string title, string format, string project, string summary,
        string? content, byte[]? bytes)
    {
        var fileName = SafeDraftFileName(title) + "." + format;
        var data = new JsonObject
        {
            ["format"] = format,
            ["fileName"] = fileName,
            ["project"] = ProjectDefaults.Normalize(project),
            ["bytes"] = format == "html" ? Encoding.UTF8.GetByteCount(content ?? "") : bytes?.Length ?? 0
        };
        if (format == "html") data["content"] = content ?? "";
        else data["base64"] = Convert.ToBase64String(bytes ?? Array.Empty<byte>());
        return new AgentArtifact
        {
            Id = NewId("tpl"),
            Kind = "templateDraft",
            Title = title,
            Summary = summary,
            Data = data
        };
    }

    private async Task<AgentToolResult> MigrateReportFromImageAsync(JsonElement args, CancellationToken cancellationToken)
    {
        if (_vision is null || !_vision.Configured)
            throw new InvalidOperationException(Loc.T("未配置视觉模型：请在 Agent:Vision 中设置支持图片输入的 Model（以及需要时的 BaseUrl / ApiKey）。"));
        if (_uploads is null)
            throw new InvalidOperationException(Loc.T("当前环境未启用文件上传。"));
        var uploadId = (ArgString(args, "uploadId") ?? "").Trim();
        if (uploadId.Length == 0) throw new InvalidOperationException(Loc.T("migrate_report_from_image 需要 uploadId"));
        var imagePath = _uploads.FindImage(uploadId)
                        ?? throw new InvalidOperationException(Loc.T("未找到上传的图片或图片已过期：{0}", uploadId));
        var format = (ArgString(args, "format") ?? "html").Trim().ToLowerInvariant();
        if (format is not ("html" or "docx")) format = "html";
        var project = (ArgString(args, "project") ?? "").Trim() is { Length: > 0 } value ? value : _currentProject;
        var normalizedProject = ProjectDefaults.Normalize(project);

        var bytes = await File.ReadAllBytesAsync(imagePath, cancellationToken);
        var dataUrl = $"data:{AgentUploadStore.ContentType(imagePath)};base64,{Convert.ToBase64String(bytes)}";
        var catalog = BuildMigrationCatalog(normalizedProject);
        var prompt = BuildReportMigrationPrompt(normalizedProject, format, catalog);
        var completion = await _vision.Client.CompleteAsync(
            new[] { AgentChatMessage.UserWithImages(prompt, new[] { dataUrl }) },
            Array.Empty<AgentToolSpec>(), cancellationToken);
        var spec = ParseVisionMigrationSpec(completion.Content);
        var title = (ArgString(args, "title") ?? "").Trim();
        if (title.Length == 0) title = (spec.Title ?? "").Trim();
        if (title.Length == 0) title = Loc.T("旧报告模板");
        if (title.Length > 80) title = title[..80];
        var content = (spec.Content ?? "").Trim();
        if (content.Length == 0) throw new InvalidOperationException(Loc.T("视觉模型没有返回模板内容"));

        var issues = new List<LegacyMigrationIssue>();
        string? htmlContent = null;
        byte[]? draftBytes = null;
        if (format == "html")
        {
            if (content.Length > 300_000) throw new InvalidOperationException(Loc.T("HTML 模板内容过长（最多 300000 字符）"));
            htmlContent = content;
            ValidateHtmlTemplateDraft(htmlContent, issues);
        }
        else
        {
            if (content.Length > 100_000) throw new InvalidOperationException(Loc.T("DOCX 模板大纲过长（最多 100000 字符）"));
            draftBytes = DocxDraftBuilder.Build(title, content, "default");
            ValidateDocxTemplateDraft(content, issues);
        }

        var templateArtifact = BuildMigratedTemplateDraft(title, format, normalizedProject,
            Loc.T("按截图迁移的旧报告模板草稿"), htmlContent, draftBytes);
        var data = new
        {
            sourceType = "image",
            sourceName = Path.GetFileName(imagePath),
            title,
            project = normalizedProject,
            templateFormat = format,
            tagCount = 0,
            appliedCount = 0,
            mappings = Array.Empty<object>(),
            issues,
            notes = new[] { Loc.T("已根据旧报告截图重建 {0} 模板草稿；请确认布局、占位符与真实数据绑定。", format.ToUpperInvariant()) },
            datasource = (object?)null
        };
        var reportArtifact = new AgentArtifact
        {
            Id = NewId("mig"),
            Kind = "migrationReport",
            Title = Loc.T("旧报表迁移：{0}", title),
            Summary = Loc.T("视觉迁移模板草稿，{0} 个问题", issues.Count),
            Data = AgentJson.Node(data)!
        };
        var artifacts = new List<AgentArtifact> { reportArtifact, templateArtifact };
        var payload = new Dictionary<string, object?>
        {
            ["ok"] = true,
            ["sourceType"] = "image",
            ["title"] = title,
            ["project"] = normalizedProject,
            ["templateFormat"] = format,
            ["issues"] = issues,
            ["notes"] = new[] { Loc.T("已根据截图重建 {0} 模板草稿；尚未保存，请检查 migrationReport 中的问题。", format.ToUpperInvariant()) },
            ["artifacts"] = new object[]
            {
                new { artifactId = reportArtifact.Id, artifactKind = reportArtifact.Kind, kind = "migrationReport", title = reportArtifact.Title },
                new { artifactId = templateArtifact.Id, artifactKind = templateArtifact.Kind, kind = "template", format, title = templateArtifact.Title }
            },
            ["saved"] = false
        };
        var node = AgentJson.Node(payload)!;
        var summary = Loc.T("按截图生成旧报告迁移模板草稿（{0}，{1} 个问题）", format.ToUpperInvariant(), issues.Count);
        return new AgentToolResult
        {
            Content = node.ToJsonString(AgentJson.Options),
            Ok = true,
            Summary = summary,
            View = node,
            Artifacts = artifacts
        };
    }

    private string BuildMigrationCatalog(string project)
    {
        bool InScope(string? value) => string.Equals(ProjectDefaults.Normalize(value), project, StringComparison.OrdinalIgnoreCase);
        var metrics = _store.Metrics.Where(item => InScope(item.Project)).Take(120)
            .Select(item => new { id = item.Id, name = item.Name, kind = item.IsSeries ? "series" : item.IsDerived ? "derived" : item.IsSql ? "sql" : "scalar" }).ToList();
        if (metrics.Count == 0)
            metrics = _store.Metrics.Take(120).Select(item => new { id = item.Id, name = item.Name, kind = item.IsSeries ? "series" : item.IsDerived ? "derived" : item.IsSql ? "sql" : "scalar" }).ToList();
        var tables = _store.Tables.Where(item => InScope(item.Project)).Take(80)
            .Select(item => new { id = item.Id, name = item.Name }).ToList();
        if (tables.Count == 0) tables = _store.Tables.Take(80).Select(item => new { id = item.Id, name = item.Name }).ToList();
        var parameters = _store.Parameters.Where(item => InScope(item.Project)).Take(60).Select(item => item.Name).ToList();
        return AgentJson.Node(new { metrics, tables, parameters })!.ToJsonString(AgentJson.Options);
    }

    private static string BuildReportMigrationPrompt(string project, string format, string catalogJson)
    {
        var template = """
        You are a report migration analyst. Analyze the attached screenshot/scan of a legacy report and rebuild it as a ReportStudio template draft in [[FORMAT]] format. Return ONLY one JSON object — no markdown fences, no commentary.

        JSON shape:
        { "title": "report title from the image or a sensible one in the image's language", "format": "[[FORMAT_LOWER]]", "content": "..." }

        Rules:
        - For "html": content must be one complete self-contained HTML document with inline CSS, preserving the report's visual hierarchy, sections, colors, typography, KPI tiles, charts/tables layout (use responsive HTML/CSS grids; no external scripts/fonts/images). Use ONLY ReportStudio placeholders for dynamic facts: {{metric.<metricId>}}, {{table.<tableId>}}, {{params.<name>}} (and optionally {{layout.<layoutId>}}). Never hard-code numbers or period-specific conclusions; use short static labels/commentary that stay true across periods. Prefer real catalog ids that match the visible titles semantically.
        - For "docx": content is a Markdown outline: '# ' / '## ' / '### ' headings, paragraphs, '- ' bullets, '1. ' numbered lists, pipe tables, '> ' callouts, '---' dividers and optional standalone chart lines. Use literal ReportStudio tags like {{m:<metricId>}} (with optional |format) and {{p:<name>}}; table loops use a template row with {{#t:<tableId>}} and {{t:<tableId>.<field>}} plus {{t:<tableId>.__index}}. Never hard-code dynamic numbers; write structure and reusable commentary.
        - Use ONLY exact ids/names from the catalog below for placeholders. If no catalog entry clearly fits a region, use a text heading/label instead of inventing an id or placeholder. Do not bind a scalar metric to a chart placeholder in DOCX; use series metrics for charts.
        - Keep the user's language for visible text. Output at most one HTML document or one Markdown outline, concise enough for a template draft.

        Current project context: [[PROJECT]]

        Workspace catalog:
        [[CATALOG]]
        """;
        return template
            .Replace("[[FORMAT_LOWER]]", format)
            .Replace("[[FORMAT]]", format.ToUpperInvariant())
            .Replace("[[PROJECT]]", project.Length > 0 ? project : "默认项目")
            .Replace("[[CATALOG]]", catalogJson);
    }

    private sealed class VisionMigrationSpec
    {
        public string? Title { get; set; }
        public string? Format { get; set; }
        public string? Content { get; set; }
    }

    private static VisionMigrationSpec ParseVisionMigrationSpec(string? content)
    {
        var text = (content ?? "").Trim();
        if (text.Length == 0) throw new InvalidOperationException(Loc.T("视觉模型没有返回模板内容"));
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLine = text.IndexOf('\n');
            if (firstLine >= 0) text = text[(firstLine + 1)..];
            var fence = text.LastIndexOf("```", StringComparison.Ordinal);
            if (fence >= 0) text = text[..fence];
        }
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start >= 0 && end > start)
        {
            try { return JsonSerializer.Deserialize<VisionMigrationSpec>(text[start..(end + 1)], AgentJson.Options) ?? new VisionMigrationSpec(); }
            catch (JsonException) { /* fall through to raw content */ }
        }
        // Some vision models return the HTML document directly; accept that as content.
        if (text.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("<html", StringComparison.OrdinalIgnoreCase))
            return new VisionMigrationSpec { Content = text };
        throw new InvalidOperationException(Loc.T("视觉模型返回的模板 JSON 无法解析：{0}", AgentJson.Truncate(text, 200)));
    }

    private void ValidateHtmlTemplateDraft(string html, List<LegacyMigrationIssue> issues)
    {
        foreach (Match match in Regex.Matches(html, @"\{\{\s*([^{}]+?)\s*\}\}"))
        {
            var inner = match.Groups[1].Value.Trim();
            var dot = inner.IndexOf('.');
            if (dot <= 0) { continue; }
            var prefix = inner[..dot].Trim().ToLowerInvariant();
            var key = inner[(dot + 1)..].Trim();
            if (key.Length == 0) continue;
            bool ok;
            if (prefix == "metric") ok = FindMetric(key) is not null;
            else if (prefix == "table") ok = FindTable(key) is not null;
            else if (prefix == "layout") ok = _store.TableLayouts.Any(item =>
                string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase) || string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase));
            else if (prefix == "params") ok = FindParameterByName(key) is not null;
            else continue;
            if (ok) continue;
            issues.Add(new LegacyMigrationIssue
            {
                Severity = "error",
                Code = prefix switch { "metric" => "missingMetric", "table" => "missingTable", "layout" => "missingLayout", _ => "missingParameter" },
                Token = match.Value,
                Message = prefix switch
                {
                    "metric" => Loc.T("HTML 模板中的度量不存在：{0}", key),
                    "table" => Loc.T("HTML 模板中的表格不存在：{0}", key),
                    "layout" => Loc.T("HTML 模板中的表格布局不存在：{0}", key),
                    _ => Loc.T("HTML 模板中的参数不存在：{0}", key)
                }
            });
        }
    }

    private void ValidateDocxTemplateDraft(string markdown, List<LegacyMigrationIssue> issues)
    {
        foreach (Match match in Regex.Matches(markdown, @"\{\{\s*([^{}]+?)\s*\}\}"))
        {
            var inner = match.Groups[1].Value.Trim();
            var (name, _) = TagText.SplitFormat(inner);
            if (name.StartsWith("m:", StringComparison.OrdinalIgnoreCase))
            {
                var key = name[2..].Trim();
                if (FindMetric(key) is null) issues.Add(new LegacyMigrationIssue
                {
                    Severity = "error", Code = "missingMetric", Token = match.Value,
                    Message = Loc.T("引用的度量值不存在：{0}", key)
                });
            }
            else if (name.StartsWith("#t:", StringComparison.OrdinalIgnoreCase))
            {
                var key = name[3..].Trim();
                if (FindTable(key) is null && FindSource(key) is null) issues.Add(new LegacyMigrationIssue
                {
                    Severity = "error", Code = "missingTable", Token = match.Value,
                    Message = Loc.T("引用的数据源或表格不存在：{0}", key)
                });
            }
            else if (name.StartsWith("p:", StringComparison.OrdinalIgnoreCase))
            {
                var key = name[2..].Trim();
                if (FindParameterByName(key) is null) issues.Add(new LegacyMigrationIssue
                {
                    Severity = "error", Code = "missingParameter", Token = match.Value,
                    Message = Loc.T("参数不存在：{0}", key)
                });
            }
        }
    }

    private ParameterDefinition? FindParameterByName(string key) =>
        _store.Parameters.FirstOrDefault(item =>
            string.Equals(item.Name, key, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(item.Id, key, StringComparison.OrdinalIgnoreCase));

    // ---------------------------------------------------------------- helpers

    private DataSourceDefinition? FindSource(string key) =>
        FindByKey(_store.DataSources, key, item => item.Id, item => item.Name, item => item.Project);

    private MetricDefinition? FindMetric(string key) =>
        FindByKey(_store.Metrics, key, item => item.Id, item => item.Name, item => item.Project);

    private TableDefinition? FindTable(string key) =>
        FindByKey(_store.Tables, key, item => item.Id, item => item.Name, item => item.Project);

    /// <summary>
    /// Finds a definition by exact id first, then by exact name. When several definitions share
    /// a name across projects, the project selected in the UI wins.
    /// </summary>
    private T? FindByKey<T>(IEnumerable<T> items, string key, Func<T, string?> id, Func<T, string?> name,
        Func<T, string?> project) where T : class
    {
        var list = items.ToList();
        var byId = list.FirstOrDefault(item => string.Equals(id(item), key, StringComparison.OrdinalIgnoreCase));
        if (byId is not null) return byId;
        var matches = list.Where(item => string.Equals(name(item), key, StringComparison.OrdinalIgnoreCase)).ToList();
        if (matches.Count == 0) return null;
        if (!string.IsNullOrWhiteSpace(_currentProject))
        {
            var preferred = matches.FirstOrDefault(item =>
                string.Equals((project(item) ?? "").Trim(), _currentProject, StringComparison.OrdinalIgnoreCase));
            if (preferred is not null) return preferred;
        }
        return matches[0];
    }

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

    private static bool ArgBool(JsonElement args, string name, bool fallback)
    {
        if (!TryArg(args, name, out var value)) return fallback;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(value.GetString(), out var parsed) ? parsed : fallback,
            JsonValueKind.Number => value.TryGetInt32(out var number) ? number != 0 : fallback,
            _ => fallback
        };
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
