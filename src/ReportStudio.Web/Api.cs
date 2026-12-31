using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml.Packaging;
using ReportStudio.Data;
using ReportStudio.Parameters;
using ReportStudio.Docx;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Rendering;
using ReportStudio.Storage;
using ReportStudio.Tables;
using ReportStudio.Tenancy;

namespace ReportStudio;

public sealed class ParameterOptionsRequest
{
    public string? DataSourceId { get; set; }
    public string? Field { get; set; }
    public string? Project { get; set; }
    public int Limit { get; set; } = 200;
    public string? FilterSql { get; set; }
    public Dictionary<string, string>? Values { get; set; }
}

public sealed class PeriodCycleRequest
{
    public string? Project { get; set; }
    public string? DayBoundaryTime { get; set; } = "00:00";
    public int WeekStartDay { get; set; } = 1;
    public string? WeekBoundaryTime { get; set; } = "00:00";
    public int MonthStartDay { get; set; } = 1;
    public string? MonthBoundaryTime { get; set; } = "00:00";
}

public sealed class SavedPreviewRequest
{
    public Dictionary<string, string>? Params { get; set; }
}

public sealed class PreviewRequest
{
    public DataSourceDefinition Definition { get; set; } = new();
    public int Limit { get; set; } = 30;
    /// <summary>Values for {{p:name}} placeholders in the datasource SQL (preview only).</summary>
    public Dictionary<string, string>? Params { get; set; }
}

public sealed class InspectRequest
{
    public string FilePath { get; set; } = "";
    public DataSourceDefinition? Definition { get; set; }
    /// <summary>Values for {{p:name}} placeholders when inspecting a database query.</summary>
    public Dictionary<string, string>? Params { get; set; }
}

public sealed class MetricTestRequest
{
    public MetricDefinition Metric { get; set; } = new();
    public Dictionary<string, string> Params { get; set; } = new();
}

public sealed class MetricValueResponse
{
    public string Id { get; set; } = "";
    public string Display { get; set; } = "";
    public string? Unit { get; set; }
    public object? Value { get; set; }
    public bool IsSeries { get; set; }
    public int SeriesCount { get; set; }
    public string? Error { get; set; }
}

public sealed class TemplateUpdateRequest
{
    public string? Name { get; set; }
    public string? Project { get; set; }
}

public sealed class TableTestRequest
{
    public TableDefinition Table { get; set; } = new();
    public Dictionary<string, string> Params { get; set; } = new();
}

/// <summary>Ask which columns a datasource or table produces (used by the join builder).</summary>
public sealed class SourceColumnsRequest
{
    public string? Kind { get; set; }
    public string? Id { get; set; }
    public Dictionary<string, string>? Params { get; set; }
}

/// <summary>Export a datasource (possibly an unsaved draft) as xlsx / csv.</summary>
public sealed class ExportRequest
{
    public DataSourceDefinition Definition { get; set; } = new();
    public string? Format { get; set; }
    /// <summary>Values for {{p:name}} placeholders in the datasource SQL.</summary>
    public Dictionary<string, string>? Params { get; set; }
}

/// <summary>Export a table (saved or draft) as xlsx / csv.</summary>
public sealed class TableExportRequest
{
    public TableDefinition Table { get; set; } = new();
    public Dictionary<string, string>? Params { get; set; }
    public string? Format { get; set; }
}

public static class ApiEndpoints
{
    private static readonly Regex IdPattern = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);

    public static void MapReportApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");
        api.WithDefinitionConflicts();

        api.MapGet("/state", (TenantContext context, FileLinkService links, IConfiguration config,
            ParameterOptionsResolver options, ReportStudio.Security.RowSecurityContext security) =>
        {
            var paths = context.Paths;
            var minutes = Math.Clamp(config.GetValue("Files:UrlTtlMinutes", 60), 1, 24 * 60);
            // Restricted roles only see report files produced by jobs of their own scope.
            var allowedReports = JobApi.ReportFilesFor(security, context.Jobs);
            var reports = Directory.Exists(paths.ReportsDir)
                ? Directory.EnumerateFiles(paths.ReportsDir, "*.docx")
                    .Where(f => allowedReports is null || allowedReports.Contains(Path.GetFileName(f)))
                    .Select(f => new FileInfo(f))
                    .OrderByDescending(f => f.LastWriteTime)
                    .Take(8)
                    .Select(f => new
                    {
                        name = f.Name,
                        size = f.Length,
                        time = f.LastWriteTime,
                        url = "/api/files/" + links.Create(context.Tenant!.Id, "reports", f.Name, TimeSpan.FromMinutes(minutes))
                    })
                    .ToList()
                : new();
            return Results.Ok(new
            {
                tenant = new { id = context.Tenant!.Id, name = context.Tenant.Name },
                datasources = context.Store.DataSources,
                connections = context.Store.DatabaseConnections,
                metrics = context.Store.Metrics,
                tables = context.Store.Tables,
                tableLayouts = context.Store.TableLayouts,
                templates = context.Store.Templates,
                projects = context.Store.ProjectSummaries(),
                // Raw definitions only: resolving datasource-backed enum options here would read
                // every datasource on every page load.
                parameters = context.Store.Parameters,
                parameterDefaults = context.Store.ResolvedParameterDefaults(),
                periodCycles = context.Store.PeriodCycles(),
                projectNames = context.Store.ProjectNames(),
                reports,
                wordAvailable = PdfService.WordAvailable,
                pdfAvailable = PdfService.Available
            });
        });

        // ------------------------------------------------------------ projects

        api.MapGet("/projects", (ReportStore store) => Results.Ok(store.ProjectSummaries()));

        api.MapPost("/projects", (ProjectDefinition input, ReportStore store) =>
        {
            var name = (input.Name ?? "").Trim();
            if (name.Length == 0) return Results.BadRequest(new { error = "请填写项目名称" });
            if (name.Length > 40) return Results.BadRequest(new { error = "项目名称最多 40 个字符" });

            try
            {
                input.Name = name;
                input.Id = string.IsNullOrWhiteSpace(input.Id) ? name : input.Id.Trim();
                return Results.Ok(store.Save(input));
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapDelete("/projects/{id}", (string id, ReportStore store) =>
        {
            try
            {
                return store.DeleteProject(id)
                    ? Results.NoContent()
                    : Results.NotFound(new { error = "项目不存在" });
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapPost("/projects/period-cycle", (PeriodCycleRequest request, ReportStore store) =>
        {
            if (string.IsNullOrWhiteSpace(request.Project))
                return Results.BadRequest(new { error = "请选择项目" });
            try
            {
                var saved = store.SavePeriodCycle(request.Project, new PeriodCycleDefinition
                {
                    DayBoundaryTime = request.DayBoundaryTime ?? "00:00",
                    WeekStartDay = request.WeekStartDay,
                    WeekBoundaryTime = request.WeekBoundaryTime ?? "00:00",
                    MonthStartDay = request.MonthStartDay,
                    MonthBoundaryTime = request.MonthBoundaryTime ?? "00:00",
                });
                return Results.Ok(new
                {
                    project = ProjectDefaults.Normalize(request.Project),
                    periodCycle = saved,
                });
            }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
            catch (InvalidOperationException ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        // ------------------------------------------------------------ project parameters

        api.MapGet("/parameters", (bool? resolve, ReportStore store, ParameterOptionsResolver options) => Results.Ok(
            store.Parameters
                .OrderBy(parameter => parameter.Project, StringComparer.CurrentCulture)
                .ThenBy(parameter => parameter.Name, StringComparer.CurrentCulture)
                .Select(parameter => resolve == true
                    ? ParameterResponse(parameter, options, store)
                    : ParameterResponse(parameter, null, store))));

        // Distinct values of a datasource column, for enum parameters whose options come from data.
        api.MapGet("/parameters/{id}/options", (string id, string? values, ReportStore store, ParameterOptionsResolver options) =>
        {
            var parameter = store.Parameters.FirstOrDefault(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            if (parameter is null) return Results.NotFound(new { error = "参数不存在" });
            Dictionary<string, string>? parsed = null;
            if (!string.IsNullOrWhiteSpace(values))
            {
                try { parsed = JsonSerializer.Deserialize<Dictionary<string, string>>(values); }
                catch { /* ignore malformed values and use defaults */ }
            }
            try { return Results.Ok(new { options = options.Resolve(parameter, parsed) }); }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        api.MapPost("/parameters/options/preview", (ParameterOptionsRequest request,
            ParameterOptionsResolver options) =>
        {
            try
            {
                return Results.Ok(new
                {
                    options = options.Resolve(request.DataSourceId, request.Field,
                        request.Limit is > 0 ? request.Limit : 200, request.Project, request.Values, request.FilterSql)
                });
            }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        api.MapPost("/parameters", (ParameterDefinition input, ReportStore store) =>
        {
            var name = (input.Name ?? "").Trim();
            if (name.Length == 0) return Results.BadRequest(new { error = "请填写参数名" });
            if (name.Length > 40) return Results.BadRequest(new { error = "参数名最多 40 个字符" });
            if (name.Any(ch => char.IsWhiteSpace(ch) || ch is '{' or '}' or ':'))
                return Results.BadRequest(new { error = "参数名不能包含空格、花括号或冒号" });

            var type = (input.Type ?? "").Trim().ToLowerInvariant();
            if (type is not ("number" or "text" or "bool" or "date" or "enum"))
                return Results.BadRequest(new { error = "参数类型只支持 number / text / bool / date / enum" });

            input.Options = (input.Options ?? new List<string>())
                .Select(option => (option ?? "").Trim())
                .Where(option => option.Length > 0)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(100)
                .ToList();

            // Enum options either come from a manual list or from a datasource column's distinct values.
            input.OptionsSource = (input.OptionsSource ?? "").Trim().ToLowerInvariant() is "datasource"
                ? "datasource"
                : "manual";
            input.OptionsLimit = Math.Clamp(input.OptionsLimit is > 0 ? input.OptionsLimit : 200, 1, 500);
            input.OptionsSourceId = string.IsNullOrWhiteSpace(input.OptionsSourceId)
                ? null
                : input.OptionsSourceId.Trim();
            input.OptionsField = string.IsNullOrWhiteSpace(input.OptionsField)
                ? null
                : input.OptionsField.Trim();

            input.OptionsFilterSql = string.IsNullOrWhiteSpace(input.OptionsFilterSql) ? null : input.OptionsFilterSql.Trim();

            if (type == "enum" && input.OptionsSource == "datasource")
            {
                if (input.OptionsSourceId is null)
                    return Results.BadRequest(new { error = "选项来自数据源时，请选择数据源" });
                if (input.OptionsField is null)
                    return Results.BadRequest(new { error = "选项来自数据源时，请选择列" });
                if (!store.DataSources.Any(d =>
                        string.Equals(d.Id, input.OptionsSourceId, StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(d.Name, input.OptionsSourceId, StringComparison.OrdinalIgnoreCase)))
                    return Results.BadRequest(new { error = $"数据源不存在：{input.OptionsSourceId}" });
                if (input.OptionsFilterSql is not null)
                {
                    try { input.OptionsFilterSql = SqlGuard.ValidateExpression(input.OptionsFilterSql, "参数选项过滤条件"); }
                    catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
                    if (SqlText.References(input.OptionsFilterSql)
                            .Any(reference => string.Equals(reference, name, StringComparison.OrdinalIgnoreCase)))
                        return Results.BadRequest(new { error = "选项过滤条件不能引用参数自身" });
                    var filterRefError = ValidateParameterReferences(ProjectDefaults.Normalize(input.Project),
                        new[] { input.OptionsFilterSql }, store);
                    if (filterRefError is not null) return Results.BadRequest(new { error = filterRefError });
                }
            }
            else
            {
                input.OptionsSourceId = null;
                input.OptionsField = null;
                input.OptionsFilterSql = null;
                if (type == "enum" && input.Options.Count == 0)
                    return Results.BadRequest(new { error = "枚举型参数至少需要一个选项" });
            }

            input.DefaultValue = string.IsNullOrWhiteSpace(input.DefaultValue) ? null : input.DefaultValue.Trim();
            if (type == "enum" && input.DefaultValue is null) input.DefaultValue = SqlText.AllValue;
            if (input.DefaultValue is not null)
            {
                if (type == "enum" && input.OptionsSource == "manual" &&
                    !string.Equals(input.DefaultValue, SqlText.AllValue, StringComparison.OrdinalIgnoreCase) &&
                    !input.Options.Contains(input.DefaultValue, StringComparer.OrdinalIgnoreCase))
                    return Results.BadRequest(new { error = $"默认值「{input.DefaultValue}」不在枚举选项里" });
                try { SqlText.Literal(name, input.DefaultValue, type); }
                catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
            }

            input.Name = name;
            input.Type = type;
            input.Multiple = type == "enum" && input.Multiple;
            input.Id = string.IsNullOrWhiteSpace(input.Id) ? "p_" + Guid.NewGuid().ToString("N")[..8] : input.Id.Trim();
            input.Project = ProjectDefaults.Normalize(input.Project);
            if (store.Parameters.Any(parameter =>
                    !string.Equals(parameter.Id, input.Id, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(parameter.Name, name, StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(ProjectDefaults.Normalize(parameter.Project), input.Project,
                        StringComparison.OrdinalIgnoreCase)))
                return Results.BadRequest(new { error = $"项目「{input.Project}」里已经有一个叫「{name}」的参数" });

            try { return Results.Ok(store.Save(input)); }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        api.MapDelete("/parameters/{id}", (string id, ReportStore store) =>
            store.DeleteParameter(id) ? Results.NoContent() : Results.NotFound(new { error = "参数不存在" }));

        // ------------------------------------------------------------ database connections

        api.MapGet("/connections", (ReportStore store) => Results.Ok(store.DatabaseConnections));

        api.MapPost("/connections", (DatabaseConnection input, ReportStore store, AppPaths paths) =>
        {
            var error = ValidateConnection(input, paths);
            if (error is not null) return Results.BadRequest(new { error });
            if (input.Version == 0 && store.DatabaseConnections.Any(item =>
                    string.Equals(item.Id, input.Id, StringComparison.OrdinalIgnoreCase)))
                return Results.BadRequest(new { error = "连接 ID 已存在，请更换 ID" });
            try
            {
                var saved = store.Save(input);
                UpdateReferencingSources(store, saved);
                return Results.Ok(saved);
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapDelete("/connections/{id}", (string id, ReportStore store) =>
        {
            var users = store.DataSources.Count(source =>
                string.Equals(source.ConnectionId, id, StringComparison.OrdinalIgnoreCase));
            if (users > 0)
                return Results.BadRequest(new
                {
                    error = $"仍有 {users} 个数据源引用该连接配置，请先修改或删除这些数据源。"
                });
            return store.DeleteConnection(id)
                ? Results.Ok(new { removed = 1 })
                : Results.NotFound(new { error = "连接配置不存在" });
        });

        // ------------------------------------------------------------ data sources

        api.MapGet("/datasources", (ReportStore store) => Results.Ok(store.DataSources));

        // The editor renders its type list from here, so a new provider needs no frontend change.
        api.MapGet("/datasources/providers", () => Results.Ok(
            ReportStudio.Data.Providers.DataSourceProviders.All.Select(provider => new
            {
                provider.Id,
                provider.DisplayName,
                provider.Kind,
                provider.Aliases,
                dialect = (provider as ReportStudio.Data.Providers.IDatabaseProvider)?.Dialect.Id,
                connectionHint = (provider as ReportStudio.Data.Providers.IDatabaseProvider)?.ConnectionHint
            })));

        api.MapPost("/datasources", (DataSourceDefinition input, ReportStore store, AppPaths paths,
            TenantContext context, HttpContext http, ReportStudio.Security.RowSecurityContext security) =>
        {
            input.Type = NormalizeSourceType(input.Type);
            input.SourceIds = input.Type == "derived" ? NormalizeIds(input.SourceIds) : new List<string>();
            if (input.Type == "derived")
            {
                // A derived source reads no file of its own: the SQL and its dependencies are
                // everything, so file / database settings and post-processing are ignored.
                input.FilePath = "";
                input.ExtraFiles = new List<string>();
                input.ConnectionId = null;
                input.ConnectionString = null;
                input.Table = null;
                input.DbSql = null;
                input.MaxRows = null;
                input.Sheet = "";
                input.Range = null;
                input.DataStartRow = null;
                input.SelectedColumns = new List<string>();
                input.Filters = new List<FilterDefinition>();
                input.RowFilterSql = null;
            }
            else if (input.Type == "inline")
            {
                // A hand-written table reads no file and no database: columns/rows (or a
                // standalone SQL script) are the whole definition.
                input.FilePath = "";
                input.ExtraFiles = new List<string>();
                input.ConnectionId = null;
                input.ConnectionString = null;
                input.Table = null;
                input.DbSql = null;
                input.MaxRows = null;
                input.Sheet = "";
                input.Range = null;
                input.DataStartRow = null;
                input.SelectedColumns = new List<string>();
                input.Filters = new List<FilterDefinition>();
                input.RowFilterSql = null;

                input.InlineColumns = (input.InlineColumns ?? new List<InlineColumn>())
                    .Where(column => column is not null &&
                                     (!string.IsNullOrWhiteSpace(column.Name) || !string.IsNullOrWhiteSpace(column.Type)))
                    .Select(column => new InlineColumn
                    {
                        Name = (column.Name ?? "").Trim(),
                        Type = InlineColumn.NormalizeType(column.Type)
                    })
                    .ToList();
                input.InlineRows = (input.InlineRows ?? new List<List<string?>>())
                    .Where(row => row is not null && row.Any(cell => !string.IsNullOrWhiteSpace(cell)))
                    .Select(row => row.Select(cell => string.IsNullOrWhiteSpace(cell) ? null : cell!.Trim()).ToList())
                    .ToList();

                // SQL mode: the script defines the table, typed rows are ignored.
                if (!string.IsNullOrWhiteSpace(input.CustomSql))
                {
                    input.InlineColumns = new List<InlineColumn>();
                    input.InlineRows = new List<List<string?>>();
                }
            }

            // Computed columns: trimmed, de-duplicated and validated up front so a bad
            // expression fails the save instead of the next read.
            input.ComputedColumns = (input.ComputedColumns ?? new List<ComputedColumn>())
                .Where(c => c is not null &&
                            (!string.IsNullOrWhiteSpace(c.Name) || !string.IsNullOrWhiteSpace(c.Expression)))
                .Select(c => new ComputedColumn
                {
                    Name = (c.Name ?? "").Trim(),
                    Expression = (c.Expression ?? "").Trim(),
                    Format = string.IsNullOrWhiteSpace(c.Format) ? null : c.Format!.Trim()
                })
                .ToList();
            if (input.ComputedColumns.Count > 20)
                return Results.BadRequest(new { error = "计算列最多 20 个" });
            for (var i = 0; i < input.ComputedColumns.Count; i++)
            {
                var column = input.ComputedColumns[i];
                if (column.Name.Length == 0 || column.Name.Length > 60)
                    return Results.BadRequest(new { error = $"第 {i + 1} 个计算列需要 1–60 个字符的列名" });
                try { column.Expression = SqlGuard.ValidateExpression(column.Expression, $"第 {i + 1} 个计算列"); }
                catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
            }
            if (input.ComputedColumns.Select(c => c.Name)
                    .Distinct(StringComparer.OrdinalIgnoreCase).Count() != input.ComputedColumns.Count)
                return Results.BadRequest(new { error = "计算列名称重复" });

            input.ConnectionString = string.IsNullOrWhiteSpace(input.ConnectionString) ? null : input.ConnectionString.Trim();
            input.Table = string.IsNullOrWhiteSpace(input.Table) ? null : input.Table.Trim();
            input.MaxRows = input.MaxRows is > 0 ? input.MaxRows : null;
            input.DbSql = string.IsNullOrWhiteSpace(input.DbSql) ? null : input.DbSql.Trim();
            input.SourceFileNameColumn = string.IsNullOrWhiteSpace(input.SourceFileNameColumn) ? null : input.SourceFileNameColumn.Trim();
            input.FilePattern = input.Type == "excel" && !string.IsNullOrWhiteSpace(input.FilePattern)
                ? input.FilePattern.Trim()
                : null;
            if (input.FilePattern is { Length: > 300 })
                return Results.BadRequest(new { error = "文件名匹配规则最多 300 个字符" });
            input.ExtraFiles = input.Type == "excel"
                ? NormalizeFileList(input.ExtraFiles, input.FilePath)
                : new List<string>();
            // Row-level security rules are an administrator setting. Other members may keep editing
            // the datasource, but cannot change (or add) which roles a rule applies to.
            if (!CanManageTenantData(http, security))
            {
                var existing = store.DataSources.FirstOrDefault(d =>
                    string.Equals(d.Id, input.Id, StringComparison.OrdinalIgnoreCase));
                input.RowSecurity = existing?.RowSecurity?.ToList() ?? new List<RowSecurityRule>();
            }

            var error = ValidateDataSource(input, paths, store, context.Tenant);
            if (error is not null) return Results.BadRequest(new { error });
            input.Project = ProjectDefaults.Normalize(input.Project);
            input.SelectedColumns = input.SelectedColumns ?? new List<string>();
            input.Filters = input.Filters ?? new List<FilterDefinition>();
            input.RowFilterSql = string.IsNullOrWhiteSpace(input.RowFilterSql) ? null : input.RowFilterSql.Trim();
            if (!string.IsNullOrWhiteSpace(input.CustomSql))
            {
                try
                {
                    // Datasource SQL may be a script (statements separated by ';'): the last one
                    // must return rows, earlier ones may prepare temporary tables.
                    SqlGuard.ValidateScript(input.CustomSql, "数据源自定义SQL");
                    input.CustomSql = input.CustomSql.Trim();
                }
                catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
            }
            else input.CustomSql = null;
            store.Save(input);
            return Results.Ok(input);
        });

        api.MapDelete("/datasources/{id}", (string id, ReportStore store) =>
            store.DeleteDataSource(id) ? Results.Ok(new { removed = 1 }) : Results.NotFound());

        api.MapPost("/datasources/inspect", (InspectRequest request, IDataFileStore files, XlsxService xlsx) =>
        {
            if (!files.Exists(request.FilePath))
                return Results.BadRequest(new { error = $"文件不存在：{request.FilePath}" });
            try { return Results.Ok(xlsx.Inspect(request.FilePath)); }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        api.MapPost("/datasources/db/inspect", (InspectRequest request, DatabaseSourceReader database, ReportStore store) =>
        {
            if (request.Definition is null || !request.Definition.IsDatabase)
                return Results.BadRequest(new { error = "需要提供数据库数据源定义" });
            try
            {
                var effective = store.EffectiveParameters(request.Definition.Project, request.Params);
                return Results.Ok(database.Inspect(request.Definition, effective));
            }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        api.MapPost("/datasources/db/test", (InspectRequest request, DatabaseSourceReader database) =>
        {
            if (request.Definition is null || !request.Definition.IsDatabase)
                return Results.BadRequest(new { error = "需要提供数据库数据源定义" });
            try
            {
                database.Test(request.Definition);
                return Results.Ok(new { ok = true });
            }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        api.MapPost("/datasources/preview", async (PreviewRequest request, XlsxService xlsx, ReportStore store,
            HttpContext http, ReportStudio.Security.RowSecurityContext security) =>
        {
            ApplyStoredRowSecurity(request.Definition, store, http, security);
            try
            {
                return Results.Ok(await xlsx.PreviewAsync(request.Definition,
                    Math.Clamp(request.Limit, 1, 200), request.Params, http.RequestAborted));
            }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        api.MapPost("/datasources/schema", (PreviewRequest request, XlsxService xlsx) =>
        {
            try { return Results.Ok(new { columns = xlsx.ReadSchema(request.Definition, request.Params) }); }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        api.MapPost("/datasources/{id}/preview", async (string id, int? limit, HttpRequest request, ReportStore store,
            XlsxService xlsx, ExtractBuildQueue extractQueue, PreviewOptions previewOptions,
            TenantContext context, ReportStudio.Security.RowSecurityContext security) =>
        {
            var source = store.DataSources.FirstOrDefault(d => d.Id == id);
            if (source is null) return Results.NotFound(new { error = "数据源不存在" });

            // The body is optional: callers that just want the defaults send no body at all.
            Dictionary<string, string>? parameters = null;
            if (request.ContentLength is > 0)
            {
                try
                {
                    var body = await JsonSerializer.DeserializeAsync<SavedPreviewRequest>(request.Body,
                        new JsonSerializerOptions(JsonSerializerDefaults.Web));
                    parameters = body?.Params;
                }
                catch
                {
                    // Ignore malformed bodies — preview still works with parameter defaults.
                }
            }

            try
            {
                var preview = await xlsx.PreviewAsync(source, Math.Clamp(limit ?? 30, 1, 200), parameters,
                    request.HttpContext.RequestAborted);
                // A cache miss is served from the source with a pushed-down LIMIT; build the
                // Parquet extract in the background so the next preview reads from DuckDB.
                if (previewOptions.AutoBuildExtract && preview.ExtractEligible && preview.ExtractLargeEnough &&
                    !preview.FromCache && context.Tenant is { } tenant)
                {
                    extractQueue.TryEnqueue(tenant.Id, source.Id, parameters, security.Role, preview.ExtractStale);
                }
                return Results.Ok(preview);
            }
            catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
        });

        api.MapPost("/datasources/export", (ExportRequest request, XlsxService xlsx, ReportStore store,
            HttpContext http, ReportStudio.Security.RowSecurityContext security) =>
        {
            if (!TryExportFormat(request.Format, out var format, out var contentType, out var extension, out var error))
                return Results.BadRequest(new { error });

            ApplyStoredRowSecurity(request.Definition, store, http, security);
            try
            {
                var columnar = xlsx.ReadColumnar(request.Definition, request.Params);
                if (!TryExportRows(columnar, out var rowsError))
                    return Results.BadRequest(new { error = rowsError! });

                var displayName = string.IsNullOrWhiteSpace(request.Definition.Name) ? "datasource" : request.Definition.Name;
                var bytes = format == "csv"
                    ? TableExporter.ToCsv(columnar)
                    : TableExporter.ToXlsx(columnar, displayName);
                return Results.File(bytes, contentType, SafeFileName(displayName) + extension);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapPost("/uploads", async (HttpRequest request, AppPaths paths, IBlobStore blobs) =>
        {
            if (!request.HasFormContentType) return Results.BadRequest(new { error = "需要上传文件" });
            var form = await request.ReadFormAsync();
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0) return Results.BadRequest(new { error = "文件为空" });
            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            var isExcel = ext is ".xlsx" or ".xlsm";
            var isSqlite = ext is ".db" or ".sqlite" or ".sqlite3";
            if (!isExcel && !isSqlite)
                return Results.BadRequest(new { error = "仅支持 .xlsx / .xlsm 或 .db / .sqlite 数据文件" });

            var safe = SafeFileName(Path.GetFileNameWithoutExtension(file.FileName));
            var stamp = DateTime.Now.ToString("yyyyMMddHHmmss");
            var name = $"{stamp}_{safe}{ext}";
            for (var suffix = 2; blobs.Exists(BlobArea.Upload, name); suffix++)
                name = $"{stamp}_{safe}_{suffix}{ext}";
            var dest = blobs.LocalPath(BlobArea.Upload, name);
            await using (var stream = File.Create(dest)) await file.CopyToAsync(stream);
            if (isExcel && !IsZipPackage(dest))
            {
                try { File.Delete(dest); } catch { }
                return Results.BadRequest(new { error = "文件内容不是有效的 xlsx / xlsm" });
            }
            if (isSqlite && !IsSqliteDatabase(dest))
            {
                try { File.Delete(dest); } catch { }
                return Results.BadRequest(new { error = "文件内容不是有效的 SQLite 数据库" });
            }
            return Results.Ok(new { path = paths.ToRelative(dest), fileName = file.FileName, size = file.Length });
        });

        // ------------------------------------------------------------ metrics

        api.MapGet("/metrics", (ReportStore store) => Results.Ok(store.Metrics));

        api.MapGet("/metrics/values", (ReportStore store, MetricEngine engine) =>
        {
            using var db = new DuckDbSession();
            var items = new List<MetricValueResponse>();
            foreach (var metric in store.Metrics)
            {
                try
                {
                    var result = engine.Evaluate(metric.Id, db, null);
                    items.Add(new MetricValueResponse
                    {
                        Id = metric.Id,
                        Display = result.Display,
                        Unit = metric.Unit,
                        Value = result.Value,
                        IsSeries = result.IsSeries,
                        SeriesCount = result.Series?.Categories.Count ?? 0
                    });
                }
                catch (Exception ex)
                {
                    items.Add(new MetricValueResponse
                    {
                        Id = metric.Id,
                        Error = ex.Message
                    });
                }
            }
            return Results.Ok(new { items, evaluatedAt = DateTime.Now });
        });

        api.MapPost("/metrics", (MetricDefinition input, ReportStore store) =>
        {
            if (!IdPattern.IsMatch(input.Id ?? ""))
                return Results.BadRequest(new { error = "度量值 ID 只能包含字母、数字、下划线和短横线" });
            if (string.IsNullOrWhiteSpace(input.Name))
                return Results.BadRequest(new { error = "请填写度量值名称" });

            if (input.IsSql)
            {
                try { input.Sql = SqlGuard.Validate(input.Sql, $"度量值「{input.Name}」"); }
                catch (Exception ex) { return Results.BadRequest(new { error = ex.Message }); }
                input.SourceIds = NormalizeIds(input.SourceIds);
                if (input.SourceIds.Count == 0 && !string.IsNullOrWhiteSpace(input.SourceId)) input.SourceIds.Add(input.SourceId.Trim());
                if (input.SourceIds.Count == 0)
                    return Results.BadRequest(new { error = "SQL 度量值需要选择至少一个数据源" });
                input.SourceIds = input.SourceIds.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                input.Expression = null;
                input.Filters = new List<FilterDefinition>();
            }
            else if (input.IsDerived)
            {
                if (string.IsNullOrWhiteSpace(input.Expression))
                    return Results.BadRequest(new { error = "派生度量值需要表达式" });
            }
            else
            {
                if (string.IsNullOrWhiteSpace(input.SourceId))
                    return Results.BadRequest(new { error = "请选择数据源" });
                if (string.IsNullOrWhiteSpace(input.Agg))
                    return Results.BadRequest(new { error = "请选择聚合方式" });
            }

            input.Project = ProjectDefaults.Normalize(input.Project);
            input.Unit = string.IsNullOrWhiteSpace(input.Unit) ? null : input.Unit.Trim();
            store.Save(input);
            return Results.Ok(input);
        });

        api.MapDelete("/metrics/{id}", (string id, ReportStore store) =>
            store.DeleteMetric(id) ? Results.Ok(new { removed = 1 }) : Results.NotFound());

        api.MapPost("/metrics/test", (MetricTestRequest request, ReportStore store, MetricEngine engine) =>
        {
            try
            {
                using var db = new DuckDbSession();
                var result = engine.EvaluateDefinition(request.Metric, db, request.Params);
                return Results.Ok(result);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        // ------------------------------------------------------------ tables

        api.MapGet("/tables", (ReportStore store) => Results.Ok(store.Tables));

        api.MapPost("/tables", (TableDefinition input, ReportStore store) =>
        {
            var error = ValidateTable(input, store);
            if (error is not null) return Results.BadRequest(new { error });

            input.Id = input.Id.Trim();
            input.Name = input.Name.Trim();
            input.Project = ProjectDefaults.Normalize(input.Project);
            input.Sql = string.IsNullOrWhiteSpace(input.Sql) ? null : input.Sql.Trim();
            input.SourceIds = NormalizeIds(input.SourceIds);
            input.GroupBy = input.IsSql || string.IsNullOrWhiteSpace(input.GroupBy) ? null : input.GroupBy.Trim();
            input.OrderBy = string.IsNullOrWhiteSpace(input.OrderBy) ? null : input.OrderBy.Trim();
            input.NumberFormat = string.IsNullOrWhiteSpace(input.NumberFormat) ? null : input.NumberFormat.Trim();
            if (input.Limit is <= 0) input.Limit = null;
            if (input.IsSql)
            {
                input.Columns = (input.Columns ?? new List<TableColumn>())
                    .Where(c => !string.IsNullOrWhiteSpace(c.Name))
                    .Select(c => new TableColumn
                    {
                        Name = c.Name.Trim(),
                        Format = string.IsNullOrWhiteSpace(c.Format) ? null : c.Format.Trim(),
                        ColorRule = NormalizeColorRule(c.ColorRule)
                    })
                    .ToList();
                input.Filters = new List<FilterDefinition>();
                input.Joins = new List<TableJoin>();
            }
            else
            {
                foreach (var column in input.Columns ?? new List<TableColumn>())
                {
                    column.Format = string.IsNullOrWhiteSpace(column.Format) ? null : column.Format.Trim();
                    column.ColorRule = NormalizeColorRule(column.ColorRule);
                }

                input.SourceKind = IsTableKind(input.SourceKind) ? "table" : "datasource";
                foreach (var join in input.Joins ?? new List<TableJoin>())
                {
                    join.SourceId = join.SourceId.Trim();
                    join.Kind = IsTableKind(join.Kind) ? "table" : "datasource";
                    join.Alias = string.IsNullOrWhiteSpace(join.Alias) ? null : join.Alias.Trim();
                    join.Type = string.IsNullOrWhiteSpace(join.Type) ? "inner" : join.Type.Trim().ToLowerInvariant();
                    join.On = (join.On ?? new List<JoinField>())
                        .Where(pair => !string.IsNullOrWhiteSpace(pair.Left) && !string.IsNullOrWhiteSpace(pair.Right))
                        .Select(pair => new JoinField { Left = pair.Left.Trim(), Right = pair.Right.Trim() })
                        .ToList();
                }
            }
            if (input.SummaryRow is not null)
            {
                var summary = input.SummaryRow;
                summary.Position = string.Equals((summary.Position ?? "").Trim(), "top", StringComparison.OrdinalIgnoreCase)
                    ? "top" : "bottom";
                summary.Label = string.IsNullOrWhiteSpace(summary.Label) ? "合计" : summary.Label.Trim();
                summary.LabelColumn = string.IsNullOrWhiteSpace(summary.LabelColumn) ? null : summary.LabelColumn.Trim();
                summary.Style = string.Equals((summary.Style ?? "").Trim(), "normal", StringComparison.OrdinalIgnoreCase)
                    ? "normal" : "bold";
                summary.Columns = (summary.Columns ?? new List<SummaryColumn>())
                    .Where(column => column is not null && !string.IsNullOrWhiteSpace(column.Name))
                    .Select(column => new SummaryColumn
                    {
                        Name = (column.Name ?? "").Trim(),
                        Agg = string.IsNullOrWhiteSpace(column.Agg) ? null : column.Agg!.Trim(),
                        Expression = string.IsNullOrWhiteSpace(column.Expression) ? null : column.Expression!.Trim(),
                        Text = string.IsNullOrWhiteSpace(column.Text) ? null : column.Text!.Trim()
                    })
                    .ToList();
            }

            input.UpdatedAt = DateTime.Now;

            store.Save(input);
            return Results.Ok(input);
        });

        api.MapDelete("/tables/{id}", (string id, ReportStore store) =>
            store.DeleteTable(id) ? Results.Ok(new { removed = 1 }) : Results.NotFound());

        api.MapPost("/sources/columns", (SourceColumnsRequest request, ReportStore store, XlsxService xlsx,
            TableEngine engine) =>
        {
            var id = (request.Id ?? "").Trim();
            if (id.Length == 0) return Results.BadRequest(new { error = "缺少来源 ID" });

            try
            {
                IReadOnlyList<ColumnInfo> columns;
                int rowCount;
                if (IsTableKind(request.Kind))
                {
                    var definition = store.Tables.FirstOrDefault(t =>
                                         string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase))
                                     ?? throw new InvalidOperationException($"表格不存在：{id}");
                    using var db = new DuckDbSession();
                    var table = engine.BuildColumnar(definition, db, request.Params);
                    columns = table.Columns;
                    rowCount = table.RowCount;
                }
                else
                {
                    var source = store.DataSources.FirstOrDefault(d =>
                                     string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))
                                 ?? throw new InvalidOperationException($"数据源不存在：{id}");
                    // Schema only: never read the whole datasource just to list its columns.
                    columns = xlsx.ReadSchema(source, request.Params);
                    rowCount = -1;
                }

                return Results.Ok(new
                {
                    columns = columns.Select(c => new { name = c.Name, type = c.Type, format = c.Format }),
                    rowCount
                });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ex.Message });
            }
        });

        api.MapPost("/tables/export", (TableExportRequest request, TableEngine engine) =>
        {
            if (!TryExportFormat(request.Format, out var format, out var contentType, out var extension, out var error))
                return Results.BadRequest(new { error });

            try
            {
                using var db = new DuckDbSession();
                var columnar = engine.BuildColumnar(request.Table, db, request.Params);
                if (!TryExportRows(columnar, out var rowsError))
                    return Results.BadRequest(new { error = rowsError! });

                var displayName = string.IsNullOrWhiteSpace(request.Table.Name) ? "table" : request.Table.Name;
                var bytes = format == "csv"
                    ? TableExporter.ToCsv(columnar)
                    : TableExporter.ToXlsx(columnar, displayName);
                return Results.File(bytes, contentType, SafeFileName(displayName) + extension);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ReportStudio.Tables.TableEngine.DescribeError(ex) });
            }
        });

        api.MapPost("/tables/plan", (TableTestRequest request, TableEngine engine) =>
        {
            try
            {
                return Results.Ok(engine.DescribePlan(request.Table, request.Params));
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ReportStudio.Tables.TableEngine.DescribeError(ex) });
            }
        });

        api.MapPost("/tables/test", (TableTestRequest request, TableEngine engine) =>
        {
            try
            {
                using var db = new DuckDbSession();
                var data = engine.BuildColumnar(request.Table, db, request.Params);
                var (previewRows, previewSummaryIndex) = TableEngine.TakeRowsPreservingSummary(data, 50);
                return Results.Ok(new
                {
                    columns = data.Columns,
                    rows = previewRows.Select(r => r.Select(XlsxService.ToJsonValue).ToArray()).ToList(),
                    displayRows = previewRows
                        .Select(r => r.Select((cell, i) => TableFormatting.FormatCell(data.Columns[i], cell)).ToArray())
                        .ToList(),
                    totalRows = data.RowCount,
                    summaryRowIndex = previewSummaryIndex,
                    summaryRowBold = data.SummaryRowBold,
                    warnings = data.Warnings
                });
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = ReportStudio.Tables.TableEngine.DescribeError(ex) });
            }
        });

        // ------------------------------------------------------------ templates

        api.MapGet("/templates", (ReportStore store) => Results.Ok(store.Templates));

        api.MapPost("/templates/upload", async (HttpRequest request, ReportStore store, IBlobStore blobs) =>
        {
            if (!request.HasFormContentType) return Results.BadRequest(new { error = "需要上传文件" });
            var form = await request.ReadFormAsync();
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0) return Results.BadRequest(new { error = "文件为空" });
            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            if (ext is not (".docx" or ".html" or ".htm" or ".pptx"))
                return Results.BadRequest(new { error = "仅支持 .docx / .html / .pptx 模板" });

            var id = "tpl_" + Guid.NewGuid().ToString("N")[..8];
            var saveExt = ext == ".htm" ? ".html" : ext;
            var fileName = id + saveExt;
            var dest = blobs.LocalPath(BlobArea.Template, fileName);
            await using (var stream = File.Create(dest)) await file.CopyToAsync(stream);
            if (saveExt is ".docx" or ".pptx")
            {
                if (!IsZipPackage(dest))
                {
                    try { File.Delete(dest); } catch { }
                    return Results.BadRequest(new { error = saveExt == ".pptx" ? "文件内容不是有效的 pptx" : "文件内容不是有效的 docx" });
                }
            }
            // .html: basic check optional; skip zip check

            var name = SafeFileName(Path.GetFileNameWithoutExtension(file.FileName));
            var requestedName = (form["name"].ToString() ?? "").Trim();
            if (requestedName.Length > 0) name = SafeFileName(requestedName);
            var templateType = saveExt.TrimStart('.');
            var template = new TemplateDefinition
            {
                Id = id,
                Name = string.IsNullOrWhiteSpace(name) ? "未命名模板" : name,
                Project = ProjectDefaults.Normalize(form["project"].ToString()),
                FileName = fileName,
                Size = file.Length,
                Type = templateType,
                Description = "上传模板"
            };
            store.Save(template);
            return Results.Ok(template);
        });

        api.MapPost("/templates/{id}", (string id, TemplateUpdateRequest input, ReportStore store) =>
        {
            var template = store.Templates.FirstOrDefault(t => t.Id == id);
            if (template is null) return Results.NotFound(new { error = "模板不存在" });
            if (input.Name is not null && string.IsNullOrWhiteSpace(input.Name))
                return Results.BadRequest(new { error = "请填写模板名称" });

            if (input.Name is not null) template.Name = SafeFileName(input.Name.Trim());
            if (input.Project is not null) template.Project = ProjectDefaults.Normalize(input.Project);
            store.Save(template);
            return Results.Ok(template);
        });

        api.MapDelete("/templates/{id}", (string id, ReportStore store, IBlobStore blobs) =>
        {
            var template = store.Templates.FirstOrDefault(t => t.Id == id);
            if (template is null) return Results.NotFound();
            store.DeleteTemplate(template.Id);
            blobs.Delete(BlobArea.Template, template.FileName);
            return Results.Ok(new { removed = 1 });
        });

        api.MapPost("/templates/{id}/scan", (string id, ReportStore store, IBlobStore blobs, TemplateScanner scanner) =>
        {
            var template = store.Templates.FirstOrDefault(t => t.Id == id);
            if (template is null) return Results.NotFound(new { error = "模板不存在" });
            var ext = Path.GetExtension(template.FileName).ToLowerInvariant();
            if (ext == ".docx")
            {
                try { return Results.Ok(scanner.Scan(blobs.LocalPath(BlobArea.Template, template.FileName))); }
                catch (Exception ex) { return Results.BadRequest(new { error = $"模板解析失败：{ex.Message}" }); }
            }
            if (ext == ".html" || ext == ".htm")
            {
                try
                {
                    var text = File.ReadAllText(blobs.LocalPath(BlobArea.Template, template.FileName));
                    var matches = Regex.Matches(text, @"\{\{([^}]+)\}\}");
                    var tags = new List<string>();
                    foreach (Match m in matches)
                        tags.Add(m.Groups[1].Value.Trim());
                    return Results.Ok(new { tags = tags.Distinct().ToList(), note = "HTML 模板占位符扫描（简单模式）" });
                }
                catch (Exception ex) { return Results.BadRequest(new { error = $"模板解析失败：{ex.Message}" }); }
            }
            if (ext == ".pptx")
            {
                try
                {
                    var tags = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    using (var doc = PresentationDocument.Open(blobs.LocalPath(BlobArea.Template, template.FileName), false))
                    {
                        if (doc.PresentationPart?.SlideParts != null)
                        {
                            foreach (var slidePart in doc.PresentationPart.SlideParts)
                            {
                                foreach (var t in slidePart.Slide.Descendants<DocumentFormat.OpenXml.Drawing.Text>())
                                {
                                    var matches = Regex.Matches(t.Text ?? "", @"\{\{([^}]+)\}\}");
                                    foreach (Match m in matches)
                                        tags.Add(m.Groups[1].Value.Trim());
                                }
                            }
                        }
                    }
                    return Results.Ok(new { tags = tags.ToList(), note = "PPTX 模板占位符扫描（简单模式）" });
                }
                catch (Exception ex) { return Results.BadRequest(new { error = $"模板解析失败：{ex.Message}" }); }
            }
            return Results.BadRequest(new { error = "不支持扫描该模板类型" });
        });

        api.MapGet("/templates/{id}/download", (string id, ReportStore store, IBlobStore blobs) =>
        {
            var template = store.Templates.FirstOrDefault(t => t.Id == id);
            if (template is null) return Results.NotFound();
            if (!blobs.Exists(BlobArea.Template, template.FileName)) return Results.NotFound();
            var ext = Path.GetExtension(template.FileName).ToLowerInvariant();
            var (contentType, dlExt) = ext switch
            {
                ".pptx" => ("application/vnd.openxmlformats-officedocument.presentationml.presentation", ".pptx"),
                ".html" => ("text/html; charset=utf-8", ".html"),
                _ => ("application/vnd.openxmlformats-officedocument.wordprocessingml.document", ".docx")
            };
            return Results.File(blobs.OpenRead(BlobArea.Template, template.FileName), contentType, template.Name + dlExt);
        });

        // ------------------------------------------------------------ reports

        api.MapGet("/reports", (TenantContext context, FileLinkService links, IConfiguration config,
            ReportStudio.Security.RowSecurityContext security) =>
        {
            var paths = context.Paths;
            if (!Directory.Exists(paths.ReportsDir)) return Results.Ok(Array.Empty<object>());
            var minutes = Math.Clamp(config.GetValue("Files:UrlTtlMinutes", 60), 1, 24 * 60);
            var allowedReports = JobApi.ReportFilesFor(security, context.Jobs);
            var files = Directory.EnumerateFiles(paths.ReportsDir)
                .Where(f => f.EndsWith(".docx", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".html", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".htm", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".pptx", StringComparison.OrdinalIgnoreCase))
                .Where(f => allowedReports is null || allowedReports.Contains(Path.GetFileName(f)))
                .Select(f => new FileInfo(f))
                .OrderByDescending(f => f.LastWriteTime)
                .Take(50)
                .Select(f => new
                {
                    name = f.Name,
                    size = f.Length,
                    time = f.LastWriteTime,
                    url = "/api/files/" + links.Create(context.Tenant!.Id, "reports", f.Name, TimeSpan.FromMinutes(minutes))
                });
            return Results.Ok(files);
        });
    }

    private static bool IsTableKind(string? kind) =>
        string.Equals((kind ?? "").Trim(), "table", StringComparison.OrdinalIgnoreCase);

    /// <summary>True when a table joins itself, directly or through other tables.</summary>
    private static bool HasTableCycle(TableDefinition definition, ReportStore store)
    {
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase); // 1 = visiting, 2 = done

        bool Visit(TableDefinition table)
        {
            if (state.TryGetValue(table.Id, out var value)) return value == 1;

            state[table.Id] = 1;
            foreach (var (kind, id) in SourceRefs(table))
            {
                if (!IsTableKind(kind)) continue;
                var next = string.Equals(id, definition.Id, StringComparison.OrdinalIgnoreCase)
                    ? definition
                    : store.Tables.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
                if (next is null) continue;
                if (Visit(next)) return true;
            }
            state[table.Id] = 2;
            return false;
        }

        return Visit(definition);
    }

    private static IEnumerable<(string? Kind, string Id)> SourceRefs(TableDefinition table)
    {
        if (!string.IsNullOrWhiteSpace(table.SourceId)) yield return (table.SourceKind, table.SourceId);
        foreach (var join in table.Joins ?? new List<TableJoin>())
            if (!string.IsNullOrWhiteSpace(join.SourceId)) yield return (join.Kind, join.SourceId);
    }

    /// <summary>Maps a requested export format to its content type and file extension.</summary>
    private static bool TryExportFormat(string? format, out string normalized, out string contentType,
        out string extension, out string? error)
    {
        switch ((format ?? "").Trim().ToLowerInvariant())
        {
            case "xlsx" or "excel":
                normalized = "xlsx";
                contentType = TableExporter.XlsxContentType;
                extension = ".xlsx";
                error = null;
                return true;
            case "csv":
                normalized = "csv";
                contentType = TableExporter.CsvContentType;
                extension = ".csv";
                error = null;
                return true;
            default:
                normalized = "";
                contentType = "";
                extension = "";
                error = "导出格式只支持 xlsx / csv";
                return false;
        }
    }

    /// <summary>Exports are built in memory; refuse huge results instead of exhausting the process.</summary>
    private static bool TryExportRows(ColumnarTable table, out string? error)
    {
        error = null;
        if (table.RowCount <= TableExporter.MaxRows) return true;
        error = $"数据量太大（{table.RowCount} 行），请先筛选后再导出（上限 {TableExporter.MaxRows} 行）";
        return false;
    }

    private static List<string> NormalizeIds(IEnumerable<string>? ids) =>
        (ids ?? Enumerable.Empty<string>())
            .Select(id => (id ?? "").Trim())
            .Where(id => id.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>Trims extra Excel files, de-duplicates them and drops the primary file.</summary>
    private static List<string> NormalizeFileList(IEnumerable<string>? files, string? primary)
    {
        var list = (files ?? Enumerable.Empty<string>())
            .Select(file => (file ?? "").Trim())
            .Where(file => file.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        var primaryPath = (primary ?? "").Trim();
        if (primaryPath.Length > 0)
            list.RemoveAll(file => string.Equals(file, primaryPath, StringComparison.OrdinalIgnoreCase));
        return list;
    }

    private static object ParameterResponse(ParameterDefinition parameter, ParameterOptionsResolver? resolver,
        ReportStore? store = null)
    {
        var options = parameter.Options ?? new List<string>();
        string? error = null;
        if (resolver is not null &&
            string.Equals(parameter.OptionsSource, "datasource", StringComparison.OrdinalIgnoreCase))
        {
            try { options = resolver.Resolve(parameter); }
            catch (Exception ex) { error = ex.Message; }
        }

        var defaultValue = parameter.DefaultValue;
        if (string.Equals(parameter.Type, "enum", StringComparison.OrdinalIgnoreCase) &&
            string.IsNullOrWhiteSpace(defaultValue))
            defaultValue = SqlText.AllValue;

        return new
        {
            parameter.Id,
            parameter.Name,
            parameter.Project,
            parameter.Type,
            DefaultValue = defaultValue,
            ResolvedDefaultValue = store is null
                ? ReportStore.ResolveDateParameter(parameter, defaultValue)
                : store.ResolveParameterDate(parameter, defaultValue),
            parameter.Optional,
            parameter.Multiple,
            parameter.Description,
            parameter.OptionsSource,
            parameter.OptionsSourceId,
            parameter.OptionsField,
            parameter.OptionsLimit,
            parameter.OptionsFilterSql,
            Options = options,
            OptionsError = error,
            parameter.Version,
            parameter.UpdatedAt
        };
    }

    /// <summary>Every {{p:name}} must be declared on the same project before it can be used.</summary>
    private static string? ValidateParameterReferences(string? project, IEnumerable<string?> fragments, ReportStore store)
    {
        var normalized = ProjectDefaults.Normalize(project);
        var known = store.ProjectParameters(normalized)
            .Select(parameter => parameter.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var fragment in fragments)
        {
            foreach (var name in SqlText.References(fragment))
            {
                if (!known.Contains(name))
                    return $"参数「{name}」未在项目「{normalized}」中定义，请先在参数管理里新增";
            }
        }
        return null;
    }

    private static string? ValidateTable(TableDefinition input, ReportStore store)
    {
        if (!IdPattern.IsMatch(input.Id?.Trim() ?? ""))
            return "表格 ID 只能包含字母、数字、下划线和短横线";
        if (string.IsNullOrWhiteSpace(input.Name)) return "请填写表格名称";

        bool SourceExists(string id) => store.DataSources.Any(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
        bool AnyExists(string? kind, string id) => IsTableKind(kind)
            ? store.Tables.Any(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase))
            : SourceExists(id);

        if (input.IsSql)
        {
            try { SqlGuard.Validate(input.Sql, $"表格「{input.Name}」"); }
            catch (Exception ex) { return ex.Message; }

            var ids = NormalizeIds(input.SourceIds);
            if (ids.Count == 0 && !string.IsNullOrWhiteSpace(input.SourceId)) ids.Add(input.SourceId.Trim());
            if (ids.Count == 0) return "SQL 表格需要选择至少一个数据源（用于加载数据）";
            foreach (var id in ids)
                if (!SourceExists(id)) return $"数据源不存在：{id}";
            return null;
        }

        var referenceError = ValidateParameterReferences(input.Project,
            new[] { input.Sql }.Concat((input.Filters ?? new List<FilterDefinition>()).Select(filter => filter.Value)),
            store);
        if (referenceError is not null) return referenceError;

        if (input.SummaryRow is { } summary)
        {
            if (summary.Label.Length > 40) return "汇总行标签太长（最多 40 个字符）";
            if (summary.Columns.Count > 50) return "汇总行最多配置 50 列";

            var allowedAgg = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "sum", "avg", "count", "countdistinct", "min", "max"
            };
            foreach (var cell in summary.Columns)
            {
                if (cell.Agg is not null && cell.Expression is not null)
                    return $"汇总行列「{cell.Name}」只能选一种方式（聚合 / 表达式 / 文本）";
                if (cell.Agg is not null && cell.Text is not null)
                    return $"汇总行列「{cell.Name}」只能选一种方式（聚合 / 表达式 / 文本）";
                if (cell.Agg is not null && !allowedAgg.Contains(cell.Agg))
                    return $"汇总行列「{cell.Name}」的聚合方式不支持：{cell.Agg}";
                if (cell.Expression is not null)
                {
                    try { SqlGuard.ValidateExpression(cell.Expression, $"汇总行列「{cell.Name}」"); }
                    catch (Exception ex) { return ex.Message; }
                }
                if (cell.Text is { Length: > 100 }) return $"汇总行列「{cell.Name}」的文本太长（最多 100 个字符）";
            }
        }

        if (string.IsNullOrWhiteSpace(input.SourceId)) return "请选择主来源";
        if (!AnyExists(input.SourceKind, input.SourceId))
            return IsTableKind(input.SourceKind) ? $"表格不存在：{input.SourceId}" : $"数据源不存在：{input.SourceId}";
        if (input.Columns is null || input.Columns.Count == 0) return "请至少配置一列";

        // Join sources may be datasources or other tables; both need to exist and have a key.
        foreach (var join in input.Joins ?? new List<TableJoin>())
        {
            if (string.IsNullOrWhiteSpace(join.SourceId)) return "关联来源需要选择数据源或表格";
            if (!AnyExists(join.Kind, join.SourceId))
                return IsTableKind(join.Kind) ? $"关联的表格不存在：{join.SourceId}" : $"关联的数据源不存在：{join.SourceId}";
            if (!(join.On ?? new List<JoinField>()).Any(pair =>
                    !string.IsNullOrWhiteSpace(pair.Left) && !string.IsNullOrWhiteSpace(pair.Right)))
                return $"关联「{join.Alias ?? join.SourceId}」需要至少一个关联字段";
        }

        if (HasTableCycle(input, store))
            return "表格关联存在循环引用：表格不能直接或间接关联自己";

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var column in input.Columns)
        {
            var name = column.Name?.Trim() ?? "";
            if (name.Length == 0) return "每一列都需要填写列名";
            if (!names.Add(name)) return $"列名重复：{name}";

            if (column.IsExpression)
            {
                if (string.IsNullOrWhiteSpace(column.Expression)) return $"列「{name}」缺少表达式";
                continue;
            }
            if (column.IsAgg)
            {
                if (!input.IsGrouped) return $"列「{name}」使用了聚合方式，但表格没有配置分组字段";
                var isCount = string.Equals(column.Agg, "count", StringComparison.OrdinalIgnoreCase);
                if (!isCount && string.IsNullOrWhiteSpace(column.Field)) return $"聚合列「{name}」需要指定字段";
                continue;
            }
            if (input.IsGrouped) return $"列「{name}」是明细列，分组汇总表请使用聚合列或表达式列";
            if (string.IsNullOrWhiteSpace(column.Field)) return $"列「{name}」需要指定字段";
        }

        if (input.IsGrouped && names.Contains(input.GroupBy!.Trim()))
            return $"分组字段「{input.GroupBy.Trim()}」与列名重复，请修改列名";

        return null;
    }

    private static string? ValidateDataSource(DataSourceDefinition input, AppPaths paths, ReportStore store,
        Tenant? tenant)
    {
        if (!IdPattern.IsMatch(input.Id ?? "")) return "数据源ID只能包含字母、数字、下划线和短横线";
        if (string.IsNullOrWhiteSpace(input.Name)) return "请填写数据源名称";

        var type = NormalizeSourceType(input.Type);
        input.Type = type;

        input.ConnectionId = string.IsNullOrWhiteSpace(input.ConnectionId) ? null : input.ConnectionId!.Trim();
        DatabaseConnection? sharedConnection = null;
        if (input.ConnectionId is not null)
        {
            sharedConnection = store.DatabaseConnections.FirstOrDefault(item =>
                string.Equals(item.Id, input.ConnectionId, StringComparison.OrdinalIgnoreCase));
            if (sharedConnection is null) return $"数据库连接不存在：{input.ConnectionId}";
            var connectionType = NormalizeSourceType(sharedConnection.Type);
            if (!ReportStudio.Data.Providers.DataSourceProviders.IsDatabase(connectionType))
                return "所选数据库连接配置类型无效";
            input.Type = connectionType;
            type = connectionType;
            input.FilePath = "";
            input.ConnectionString = null;
        }

        input.RowSecurity = (input.RowSecurity ?? new List<RowSecurityRule>())
            .Where(rule => rule is not null)
            .Select(rule => new RowSecurityRule
            {
                Name = (rule.Name ?? "").Trim(),
                Clause = (rule.Clause ?? "").Trim(),
                Roles = (rule.Roles ?? new List<string>())
                    .Select(role => (role ?? "").Trim())
                    .Where(role => role.Length > 0)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Take(20)
                    .ToList()
            })
            .Where(rule => rule.Clause.Length > 0)
            .Take(20)
            .ToList();

        // Roles are tenant-scoped: built-ins plus any created by the tenant administrator.
        var knownRoles = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [TenantRoles.Owner] = TenantRoles.Owner,
            [TenantRoles.Member] = TenantRoles.Member
        };
        foreach (var custom in tenant?.CustomRoles ?? new List<TenantRoleDefinition>())
        {
            var roleName = (custom.Name ?? "").Trim();
            if (roleName.Length > 0) knownRoles.TryAdd(roleName, roleName);
        }

        foreach (var rule in input.RowSecurity)
        {
            if (ReportStudio.Security.RowSecurity.ValidateClause(rule.Clause) is { } clauseError)
                return $"行级安全条件不合法：{clauseError}";
            for (var i = 0; i < rule.Roles.Count; i++)
            {
                if (!knownRoles.TryGetValue(rule.Roles[i], out var canonicalRole))
                    return $"行级安全的角色「{rule.Roles[i]}」不存在，请先在「租户成员」中创建该角色";
                rule.Roles[i] = canonicalRole;
            }
            rule.Roles = rule.Roles.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        }
        input.TotalRowAction = string.Equals((input.TotalRowAction ?? "").Trim(), "skip",
            StringComparison.OrdinalIgnoreCase)
            ? "skip"
            : "stop";

        input.TotalRowKeywords = (input.TotalRowKeywords ?? new List<string>())
            .Select(keyword => (keyword ?? "").Trim())
            .Where(keyword => keyword.Length > 0 && keyword.Length <= 20)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(20)
            .ToList();

        input.GroupBy = (input.GroupBy ?? new List<string>())
            .Select(name => (name ?? "").Trim())
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(12)
            .ToList();

        input.Aggregates = (input.Aggregates ?? new List<PreAggregateColumn>())
            .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Function))
            .Select(item => new PreAggregateColumn
            {
                Function = (item.Function ?? "").Trim().ToLowerInvariant(),
                Field = (item.Field ?? "").Trim(),
                Alias = (item.Alias ?? "").Trim()
            })
            .Where(item => item.Function is "count" or "sum" or "avg" or "min" or "max")
            .Take(20)
            .ToList();

        input.Columns = (input.Columns ?? new List<DataSourceColumn>())
            .Where(column => !string.IsNullOrWhiteSpace(column.Name))
            .GroupBy(column => column.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .Select(group => new DataSourceColumn
            {
                Name = group.Key,
                Type = InlineColumn.NormalizeType(group.First().Type)
            })
            .Take(500)
            .ToList();

        var referenceError = ValidateParameterReferences(input.Project,
            new[] { input.CustomSql, input.RowFilterSql, input.DbSql }
                .Concat((input.Filters ?? new List<FilterDefinition>()).Select(filter => filter.Value))
                .Concat((input.ComputedColumns ?? new List<ComputedColumn>()).Select(column => column.Expression)),
            store);
        if (referenceError is not null) return referenceError;

        if (type == "derived")
        {
            if (input.SourceIds.Count == 0) return "派生数据源需要至少选择一个依赖数据源";
            if (input.SourceIds.Any(id => string.Equals(id, input.Id, StringComparison.OrdinalIgnoreCase)))
                return "派生数据源不能依赖自身";

            foreach (var id in input.SourceIds)
            {
                if (!store.DataSources.Any(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase)))
                    return $"依赖的数据源不存在：{id}";
            }

            if (string.IsNullOrWhiteSpace(input.CustomSql)) return "派生数据源需要填写 SQL";
            return FindDependencyCycle(input, store);
        }

        if (type == "inline")
        {
            if (!string.IsNullOrWhiteSpace(input.CustomSql))
            {
                try { SqlGuard.ValidateScript(input.CustomSql, $"数据源「{input.Name}」的 SQL"); }
                catch (Exception ex) { return ex.Message; }
                return null;
            }

            if (input.InlineColumns is null || input.InlineColumns.Count == 0) return "手填表格至少需要一列";
            if (input.InlineColumns.Count > 50) return "手填表格最多 50 列";

            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var column in input.InlineColumns)
            {
                if (column.Name.Length == 0) return "每一列都需要填写列名";
                if (column.Name.Length > 60) return $"列名太长：{column.Name}";
                if (!names.Add(column.Name)) return $"列名重复：{column.Name}";
            }

            var rows = input.InlineRows ?? new List<List<string?>>();
            if (rows.Count > 5000) return "手填表格最多 5000 行";
            for (var i = 0; i < rows.Count; i++)
            {
                if (rows[i].Count > input.InlineColumns.Count)
                    return $"第 {i + 1} 行的单元格数量多于列数（{rows[i].Count} > {input.InlineColumns.Count}）";
                if (rows[i].Any(cell => (cell ?? "").Length > 500))
                    return $"第 {i + 1} 行有单元格超过 500 个字符";
            }
            return null;
        }

        if (type == "sqlite")
        {
            if (sharedConnection is null && string.IsNullOrWhiteSpace(input.ConnectionString))
            {
                if (string.IsNullOrWhiteSpace(input.FilePath)) return "请选择 SQLite 数据库文件";
                string dbPath;
                try { dbPath = paths.Resolve(input.FilePath); }
                catch (Exception ex) { return ex.Message; }
                if (!File.Exists(dbPath)) return $"文件不存在：{input.FilePath}";
                var ext = Path.GetExtension(dbPath);
                if (!ext.Equals(".db", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".sqlite", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".sqlite3", StringComparison.OrdinalIgnoreCase))
                    return "SQLite 数据库仅支持 .db / .sqlite / .sqlite3 文件";
            }
        }
        else if (type == "mysql")
        {
            if (sharedConnection is null && string.IsNullOrWhiteSpace(input.ConnectionString))
                return "请填写 MySQL 连接字符串";
        }
        else if (type == "postgres")
        {
            if (sharedConnection is null && string.IsNullOrWhiteSpace(input.ConnectionString))
                return "请填写 PostgreSQL 连接字符串";
        }
        else
        {
            var files = input.ExcelFiles;
            if (files.Count == 0) return "请选择 xlsx 文件";
            if (files.Count > 50) return "合并文件最多 50 个";
            foreach (var file in files)
            {
                string filePath;
                try { filePath = paths.Resolve(file); }
                catch (Exception ex) { return ex.Message; }
                if (!File.Exists(filePath)) return $"文件不存在：{file}";
                if (!string.Equals(Path.GetExtension(filePath), ".xlsx", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(Path.GetExtension(filePath), ".xlsm", StringComparison.OrdinalIgnoreCase))
                    return $"仅支持 .xlsx / .xlsm 文件：{file}";
            }
            if (string.IsNullOrWhiteSpace(input.Sheet)) return "请选择工作表";
            return null;
        }

        if (string.IsNullOrWhiteSpace(input.Table) && string.IsNullOrWhiteSpace(input.DbSql))
            return "请选择数据库表，或填写查询 SQL";
        if (!string.IsNullOrWhiteSpace(input.DbSql))
        {
            try { SqlGuard.Validate(input.DbSql, "数据源查询 SQL"); }
            catch (Exception ex) { return ex.Message; }
        }
        return null;
    }

    /// <summary>Validates a reusable database connection profile.</summary>
    private static string? ValidateConnection(DatabaseConnection input, AppPaths paths)
    {
        input.Id = (input.Id ?? "").Trim();
        if (input.Id.Length == 0) input.Id = "conn_" + Guid.NewGuid().ToString("N")[..8];
        else if (!IdPattern.IsMatch(input.Id))
            return "连接 ID 只能包含字母、数字、下划线和短横线（1-64 位）";
        input.Name = (input.Name ?? "").Trim();
        if (input.Name.Length == 0) return "请填写连接名称";
        if (input.Name.Length > 80) return "连接名称最多 80 个字符";
        input.Type = NormalizeSourceType(input.Type);
        var provider = ReportStudio.Data.Providers.DataSourceProviders.FindDatabase(input.Type);
        if (provider is null) return "连接类型必须是数据库（MySQL / PostgreSQL / SQLite 等）";
        input.Project = ProjectDefaults.Normalize(input.Project);
        input.FilePath = (input.FilePath ?? "").Trim();
        input.ConnectionString = string.IsNullOrWhiteSpace(input.ConnectionString)
            ? null
            : input.ConnectionString!.Trim();
        input.Description = string.IsNullOrWhiteSpace(input.Description) ? null : input.Description!.Trim();
        if (input.Type == "sqlite")
        {
            if (input.ConnectionString is null)
            {
                if (input.FilePath.Length == 0) return "请选择 SQLite 数据库文件或填写连接字符串";
                string dbPath;
                try { dbPath = paths.Resolve(input.FilePath); }
                catch (Exception ex) { return ex.Message; }
                if (!File.Exists(dbPath)) return $"文件不存在：{input.FilePath}";
                var ext = Path.GetExtension(dbPath);
                if (!ext.Equals(".db", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".sqlite", StringComparison.OrdinalIgnoreCase) &&
                    !ext.Equals(".sqlite3", StringComparison.OrdinalIgnoreCase))
                    return "SQLite 数据库仅支持 .db / .sqlite / .sqlite3 文件";
            }
        }
        else if (input.ConnectionString is null)
        {
            return $"请填写 {provider.DisplayName} 连接字符串";
        }
        return null;
    }

    /// <summary>Keeps referencing datasources in sync when a shared connection changes type/endpoint.</summary>
    private static void UpdateReferencingSources(ReportStore store, DatabaseConnection connection)
    {
        foreach (var source in store.DataSources
                     .Where(item => string.Equals(item.ConnectionId, connection.Id, StringComparison.OrdinalIgnoreCase))
                     .ToList())
        {
            source.Type = connection.Type;
            source.FilePath = "";
            source.ConnectionString = null;
            store.Save(source);
        }
    }

    /// <summary>
    /// Rejects a dependency graph that loops back to the source being saved (A → B → A).
    /// Reads detect cycles too, but a save-time check keeps broken definitions out of the store.
    /// </summary>
    private static string? FindDependencyCycle(DataSourceDefinition input, ReportStore store)
    {
        bool Reaches(string? sourceId, HashSet<string> seen)
        {
            if (string.IsNullOrWhiteSpace(sourceId)) return false;
            if (string.Equals(sourceId, input.Id, StringComparison.OrdinalIgnoreCase)) return true;
            if (!seen.Add(sourceId)) return false;

            var source = store.DataSources.FirstOrDefault(d =>
                string.Equals(d.Id, sourceId, StringComparison.OrdinalIgnoreCase));
            if (source?.SourceIds is null) return false;
            return source.SourceIds.Any(next => Reaches(next, seen));
        }

        foreach (var dependency in input.SourceIds)
        {
            if (Reaches(dependency, new HashSet<string>(StringComparer.OrdinalIgnoreCase)))
                return "依赖关系存在循环：请检查所选数据源是否直接或间接依赖当前数据源";
        }
        return null;
    }

    /// <summary>Keeps only known presets and valid colours; everything else becomes "no colour".</summary>
    private static TableColorRule? NormalizeColorRule(TableColorRule? rule)
    {
        if (rule is null) return null;

        var preset = (rule.Preset ?? "none").Trim().ToLowerInvariant();
        if (preset is not ("rank-top" or "rank-bottom" or "rank-both" or "above" or "below")) return null;

        return new TableColorRule
        {
            Preset = preset,
            Count = Math.Clamp(rule.Count <= 0 ? 3 : rule.Count, 1, 50),
            Value = double.IsFinite(rule.Value) ? rule.Value : 0,
            Color = ReportStudio.Rendering.ColorSpec.NormalizeColor(rule.Color) ?? "FF0000",
            SecondColor = ReportStudio.Rendering.ColorSpec.NormalizeColor(rule.SecondColor) ?? "00B050"
        };
    }

    private static string NormalizeSourceType(string? type) =>
        ReportStudio.Data.Providers.DataSourceProviders.Normalize(type);

    /// <summary>xlsx / xlsm / docx are all ZIP packages; reject anything else early.</summary>
    private static bool IsZipPackage(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[4];
            if (stream.Read(header) < 4) return false;
            return header[0] == 0x50 && header[1] == 0x4B && header[2] == 0x03 && header[3] == 0x04;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsSqliteDatabase(string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[16];
            if (stream.Read(header) < 16) return false;
            return header.SequenceEqual("SQLite format 3\0"u8);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Owner / platform administrator / system API key: may edit a datasource's RLS rules.</summary>
    private static bool CanManageTenantData(HttpContext http, ReportStudio.Security.RowSecurityContext security) =>
        security.IsSystem || TenantAccess.CanManage(http, security.Role);

    /// <summary>
    /// Datasource preview / export accept an unsaved definition from the client. Callers that may
    /// not edit RLS get the stored rules back, so removing them in the request cannot widen
    /// visibility (tenant-defined roles are deny-by-default when no stored rule covers them).
    /// </summary>
    private static void ApplyStoredRowSecurity(DataSourceDefinition definition, ReportStore store,
        HttpContext http, ReportStudio.Security.RowSecurityContext security)
    {
        if (CanManageTenantData(http, security)) return;
        var id = (definition.Id ?? "").Trim();
        var stored = store.DataSources.FirstOrDefault(d =>
            string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));
        definition.RowSecurity = stored?.RowSecurity?
            .Select(rule => new RowSecurityRule
            {
                Name = rule.Name,
                Clause = rule.Clause,
                Roles = (rule.Roles ?? new List<string>()).ToList()
            })
            .ToList() ?? new List<RowSecurityRule>();
    }

    public static string SafeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "report";
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(name.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(clean) ? "report" : clean;
    }
}
