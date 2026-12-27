using System.Text.RegularExpressions;
using ReportStudio.Data;
using ReportStudio.Models;
using ReportStudio.Tables;
using ReportStudio.Storage;
using ReportStudio.Storage.Persistence;

namespace ReportStudio;

public sealed class TableLayoutPreviewRequest
{
    public ReportTableLayout? Layout { get; set; }
    public Dictionary<string, string>? Params { get; set; }
}

public static class TableLayoutApi
{
    private static readonly Regex IdPattern = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);
    private static readonly string[] RowKinds = { "header", "detail", "subtotal", "summary", "footer" };
    private static readonly string[] CellKinds = { "text", "field", "aggregate" };
    private static readonly string[] Aggs = { "sum", "count", "countdistinct", "avg", "min", "max" };

    public static void MapTableLayoutApi(this WebApplication app)
    {
        var api = app.MapGroup("/api");

        api.MapGet("/table-layouts", (ReportStore store, TenantAuthorization auth) =>
            Results.Ok(auth.Filter(store.TableLayouts)));

        api.MapPost("/table-layouts", (ReportTableLayout input, ReportStore store, TenantAuthorization auth) =>
        {
            var error = Normalize(input);
            if (error is not null) return Results.BadRequest(new { error });

            if (string.IsNullOrWhiteSpace(input.Id))
                input.Id = "layout_" + Guid.NewGuid().ToString("N")[..8];
            else
                input.Id = input.Id.Trim();
            if (!IdPattern.IsMatch(input.Id))
                return Results.BadRequest(new { error = "表格布局 ID 只能包含字母、数字、下划线和短横线（1-64 位）" });
            if (auth.GuardWrite(store.FindDefinition(DefinitionKind.TableLayout, input.Id),
                    input.Project, input.Folder) is { } denied) return denied;
            if (input.Version == 0 && store.TableLayouts.Any(item =>
                    string.Equals(item.Id, input.Id, StringComparison.OrdinalIgnoreCase)))
                return Results.BadRequest(new { error = "表格布局 ID 已存在，请更换 ID" });
            if (auth.HasProjectRestrictions && !string.IsNullOrWhiteSpace(input.TableId))
            {
                var bound = store.Tables.FirstOrDefault(item =>
                    string.Equals(item.Id, input.TableId, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(item.Name, input.TableId, StringComparison.OrdinalIgnoreCase));
                if (bound is not null && auth.GuardDefinition(bound, "无权引用该项目或文件夹中的表格。") is { } tableDenied)
                    return tableDenied;
            }

            try
            {
                return Results.Ok(store.Save(input));
            }
            catch (InvalidOperationException ex)
            {
                return Results.BadRequest(new { error = ApiError.Safe(ex) });
            }
        });

        api.MapDelete("/table-layouts/{id}", (string id, ReportStore store, TenantAuthorization auth) =>
        {
            var layout = store.FindDefinition(DefinitionKind.TableLayout, id);
            if (layout is null) return Results.NotFound();
            if (auth.GuardDefinition(layout) is { } denied) return denied;
            return store.DeleteTableLayout(id) ? Results.Ok(new { removed = 1 }) : Results.NotFound();
        });

        api.MapGet("/table-layouts/{id}/export", (string id, string? format, ReportStore store, TableEngine tables,
            TenantAuthorization auth) =>
        {
            var layout = store.TableLayouts.FirstOrDefault(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Name, id, StringComparison.OrdinalIgnoreCase));
            if (layout is null) return Results.NotFound(new { error = "表格布局不存在" });
            if (auth.GuardDefinition(layout) is { } denied) return denied;
            var definition = store.Tables.FirstOrDefault(item =>
                string.Equals(item.Id, layout.TableId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Name, layout.TableId, StringComparison.OrdinalIgnoreCase));
            if (definition is null) return Results.BadRequest(new { error = "布局绑定的数据表格不存在" });
            if (auth.GuardDefinition(definition, "无权引用该项目或文件夹中的表格。") is { } tableDenied)
                return tableDenied;

            var kind = (format ?? "xlsx").Trim().ToLowerInvariant();
            if (kind is not ("xlsx" or "docx" or "html"))
                return Results.BadRequest(new { error = "只支持 xlsx / docx / html 导出" });
            try
            {
                using var db = new DuckDbSession();
                var data = tables.BuildColumnar(definition, db, null);
                var dataRows = data.EnumerateRows().ToList();
                var fullData = dataRows.Where((_, index) => index != data.SummaryRowIndex).ToList();
                var resolved = new ReportTableLayoutEngine().Resolve(layout, data, dataRows, data.SummaryRowIndex, fullData);
                var name = SafeExportName(layout.Name);
                return kind switch
                {
                    "docx" => Results.File(TableLayoutExporter.ToDocx(resolved, layout.Name),
                        TableLayoutExporter.DocxContentType, name + ".docx"),
                    "html" => Results.File(TableLayoutExporter.ToHtml(resolved, layout.Name),
                        "text/html; charset=utf-8", name + ".html"),
                    _ => Results.File(TableLayoutExporter.ToXlsx(resolved, layout.Name),
                        TableLayoutExporter.XlsxContentType, name + ".xlsx")
                };
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = TableEngine.DescribeError(ex) });
            }
        });

        api.MapPost("/table-layouts/preview", (TableLayoutPreviewRequest request, ReportStore store, TableEngine tables,
            TenantAuthorization auth) =>
        {
            var layout = request.Layout ?? new ReportTableLayout();
            var error = Normalize(layout, forPreview: true);
            if (error is not null) return Results.BadRequest(new { error });
            if (string.IsNullOrWhiteSpace(layout.TableId))
                return Results.BadRequest(new { error = "请选择数据表格" });
            if (auth.GuardWrite(store.FindDefinition(DefinitionKind.TableLayout, layout.Id),
                    layout.Project, layout.Folder) is { } denied) return denied;
            var definition = store.Tables.FirstOrDefault(item =>
                string.Equals(item.Id, layout.TableId, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(item.Name, layout.TableId, StringComparison.OrdinalIgnoreCase));
            if (definition is null)
                return Results.BadRequest(new { error = $"表格不存在：{layout.TableId}" });
            if (auth.GuardDefinition(definition, "无权引用该项目或文件夹中的表格。") is { } tableDenied)
                return tableDenied;

            try
            {
                using var db = new DuckDbSession();
                var data = tables.BuildColumnar(definition, db, request.Params);
                var dataRows = data.EnumerateRows().ToList();
                var fullData = dataRows.Where((_, index) => index != data.SummaryRowIndex).ToList();
                var resolved = new ReportTableLayoutEngine().Resolve(
                    layout, data, dataRows, data.SummaryRowIndex, fullData);
                return Results.Ok(resolved);
            }
            catch (Exception ex)
            {
                return Results.BadRequest(new { error = TableEngine.DescribeError(ex) });
            }
        });
    }

    public static string? Normalize(ReportTableLayout layout, bool forPreview = false)
    {
        layout.Name = (layout.Name ?? "").Trim();
        if (!forPreview && layout.Name.Length == 0) return "请填写表格布局名称";
        if (layout.Name.Length > 80) return "表格布局名称最多 80 个字符";
        layout.Project = ProjectDefaults.Normalize(layout.Project);
        layout.Folder = ReportStore.NormalizeFolder(layout.Folder);
        layout.Description = string.IsNullOrWhiteSpace(layout.Description) ? null : layout.Description.Trim();
        layout.TableId = string.IsNullOrWhiteSpace(layout.TableId) ? null : layout.TableId.Trim();

        if (layout.Pivot is not null)
        {
            var pivotError = NormalizePivot(layout.Pivot);
            if (pivotError is not null) return pivotError;
            if ((layout.Columns?.Count ?? 0) == 0) layout.Rows = new List<TableLayoutRow>();
        }

        var columns = layout.Columns ?? new List<TableLayoutColumn>();
        if (columns.Count == 0 && layout.Pivot is null) return "表格布局至少需要 1 列";
        if (columns.Count > 50 && layout.Pivot is null) return "表格布局最多 50 列";
        var usedColumnIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < columns.Count; i++)
        {
            var column = columns[i] ??= new TableLayoutColumn();
            var id = (column.Id ?? "").Trim();
            if (id.Length == 0) id = $"c{i + 1}";
            if (!usedColumnIds.Add(id))
            {
                id = $"c{i + 1}";
                var suffix = 2;
                while (!usedColumnIds.Add(id)) id = $"c{i + 1}_{suffix++}";
            }
            column.Id = id;
            column.Width = Math.Clamp(column.Width ?? 120, 30, 1000);
        }
        layout.Columns = columns;

        var rows = layout.Rows ?? new List<TableLayoutRow>();
        if (rows.Count > 100) return "表格布局最多 100 行";
        var usedRowIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var detailCount = 0;
        var summaryCount = 0;
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i] ??= new TableLayoutRow();
            var kind = (row.Kind ?? "detail").Trim().ToLowerInvariant();
            if (!RowKinds.Contains(kind)) kind = "detail";
            if (kind == "detail" && ++detailCount > 1) return "布局只能包含一个明细行模板";
            if (kind == "summary" && ++summaryCount > 1) return "布局只能包含一个合计行";
            row.Kind = kind;
            var id = (row.Id ?? "").Trim();
            if (id.Length == 0) id = $"r{i + 1}";
            if (!usedRowIds.Add(id))
            {
                id = $"r{i + 1}";
                var suffix = 2;
                while (!usedRowIds.Add(id)) id = $"r{i + 1}_{suffix++}";
            }
            row.Id = id;
            row.GroupBy = string.IsNullOrWhiteSpace(row.GroupBy) ? null : row.GroupBy.Trim();
            row.Height = row.Height is > 0 ? Math.Clamp(row.Height.Value, 10, 800) : null;

            var cells = row.Cells ?? new List<TableLayoutCell>();
            if (cells.Count > 200) return "每行最多 200 个单元格";
            for (var c = 0; c < cells.Count; c++)
            {
                var cell = cells[c] ??= new TableLayoutCell();
                cell.Col = Math.Clamp(cell.Col, 0, columns.Count - 1);
                cell.ColSpan = Math.Clamp(cell.ColSpan, 1, columns.Count - cell.Col);
                cell.RowSpan = kind is "header" or "footer" ? Math.Clamp(cell.RowSpan, 1, 50) : 1;
                var cellKind = (cell.Kind ?? "text").Trim().ToLowerInvariant();
                cell.Kind = CellKinds.Contains(cellKind) ? cellKind : "text";
                cell.Text = string.IsNullOrWhiteSpace(cell.Text) ? null : cell.Text.Trim();
                cell.Field = string.IsNullOrWhiteSpace(cell.Field) ? null : cell.Field.Trim();
                var agg = (cell.Agg ?? "sum").Trim().ToLowerInvariant();
                cell.Agg = Aggs.Contains(agg) ? agg : "sum";
                cell.Format = string.IsNullOrWhiteSpace(cell.Format) ? null : cell.Format.Trim();
                cell.Align = (cell.Align ?? "").Trim().ToLowerInvariant() is "center" or "right" or "left"
                    ? (cell.Align ?? "").Trim().ToLowerInvariant()
                    : "left";
                cell.VerticalAlign = (cell.VerticalAlign ?? "").Trim().ToLowerInvariant() is "top" or "middle" or "bottom"
                    ? (cell.VerticalAlign ?? "").Trim().ToLowerInvariant()
                    : "middle";
                cell.BackgroundColor = SafeColor(cell.BackgroundColor);
                cell.Color = SafeColor(cell.Color);
                cell.FontSize = cell.FontSize is > 0 ? Math.Clamp(cell.FontSize.Value, 6, 72) : null;
                cell.RowSpanGroup = string.IsNullOrWhiteSpace(cell.RowSpanGroup) ? null : cell.RowSpanGroup.Trim();
            }
            row.Cells = cells;
        }
        layout.Rows = rows;
        return null;
    }

    private static string? NormalizePivot(TableLayoutPivot pivot)
    {
        var rowFields = new List<string>();
        var seenRowFields = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in (pivot.RowFields ?? new List<string>())
                     .Select(value => (value ?? "").Trim())
                     .Where(value => value.Length > 0))
        {
            if (seenRowFields.Add(field)) rowFields.Add(field);
        }
        if (rowFields.Count == 0) return "透视布局至少需要 1 个行字段";
        if (rowFields.Count > 4) return "透视布局最多 4 个行字段";
        pivot.RowFields = rowFields;

        pivot.ColumnField = string.IsNullOrWhiteSpace(pivot.ColumnField) ? null : pivot.ColumnField.Trim();
        if (string.IsNullOrWhiteSpace(pivot.ColumnField)) return "透视布局需要选择列字段";

        var values = new List<TableLayoutPivotValue>();
        foreach (var raw in pivot.Values ?? new List<TableLayoutPivotValue>())
        {
            if (raw is null || string.IsNullOrWhiteSpace(raw.Field)) continue;
            var field = raw.Field.Trim();
            var agg = (raw.Agg ?? "sum").Trim().ToLowerInvariant();
            if (!Aggs.Contains(agg)) agg = "sum";
            values.Add(new TableLayoutPivotValue
            {
                Field = field,
                Agg = agg,
                Label = string.IsNullOrWhiteSpace(raw.Label) ? null : raw.Label.Trim(),
                Format = string.IsNullOrWhiteSpace(raw.Format) ? null : raw.Format.Trim()
            });
        }
        if (values.Count == 0) return "透视布局至少需要 1 个值字段";
        if (values.Count > 8) return "透视布局最多 8 个值字段";
        pivot.Values = values;
        pivot.NullLabel = string.IsNullOrWhiteSpace(pivot.NullLabel) ? null : pivot.NullLabel.Trim();
        return null;
    }

    private static string SafeExportName(string? name)
    {
        var text = Regex.Replace((name ?? "").Trim(), @"[\\/:*?""<>|]+", "_");
        if (text.Length == 0) text = "table-layout";
        return text.Length > 60 ? text[..60] : text;
    }

    private static string? SafeColor(string? value)
    {
        var text = (value ?? "").Trim();
        if (text.Length == 0 || text.Length > 40) return null;
        foreach (var ch in text)
        {
            if (char.IsLetterOrDigit(ch) || ch is '#' or '(' or ')' or ',' or '.' or '%' or ' ' or '-' or '+')
                continue;
            return null;
        }
        return text;
    }
}
