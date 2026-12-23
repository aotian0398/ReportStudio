using System.Globalization;
using ReportStudio.Data;
using ReportStudio.Models;

namespace ReportStudio.Tables;

/// <summary>
/// Resolves a <see cref="ReportTableLayout"/> against table data into a fixed grid:
/// multi-row merged headers/footers, grouped detail rows with vertical merges,
/// subtotal rows and a pinned summary row.
/// </summary>
public sealed class ReportTableLayoutEngine
{
    public TableLayoutResolved Resolve(ReportTableLayout layout, TabularTable table,
        IReadOnlyList<object?[]>? pageRows = null, int summaryRowIndex = -1,
        IReadOnlyList<object?[]>? allDataRows = null, IReadOnlyList<string>? warnings = null)
    {
        if (layout.Pivot is not null)
        {
            var pivotWarnings = new List<string>();
            var fullRows = allDataRows ?? table.EnumerateRows()
                .Where((_, i) => i != table.SummaryRowIndex)
                .ToList();
            var pivotResolved = ResolvePivot(layout.Pivot, table, fullRows, pivotWarnings);
            pivotResolved.Warnings = pivotWarnings.Distinct().ToList();
            if (warnings is List<string> pivotTarget)
            {
                foreach (var item in pivotResolved.Warnings)
                    if (!pivotTarget.Contains(item)) pivotTarget.Add(item);
            }
            return pivotResolved;
        }
        var warn = new List<string>();
        var rowsInput = pageRows ?? (IReadOnlyList<object?[]>)table.EnumerateRows().ToList();
        var summaryIndex = pageRows is null ? table.SummaryRowIndex : summaryRowIndex;
        var summaryRaw = summaryIndex >= 0 && summaryIndex < rowsInput.Count ? rowsInput[summaryIndex] : null;
        var pageData = new List<object?[]>();
        for (var i = 0; i < rowsInput.Count; i++)
        {
            if (i != summaryIndex) pageData.Add(rowsInput[i]);
        }
        var fullData = allDataRows ?? table.EnumerateRows()
            .Where((_, i) => i != table.SummaryRowIndex)
            .ToList();

        var columns = layout.Columns ?? new List<TableLayoutColumn>();
        var maxCellCol = 1;
        foreach (var row in layout.Rows ?? new List<TableLayoutRow>())
        {
            foreach (var cell in row.Cells ?? new List<TableLayoutCell>())
                maxCellCol = Math.Max(maxCellCol, cell.Col + Math.Max(1, cell.ColSpan));
        }
        var colCount = Math.Clamp(Math.Max(columns.Count, maxCellCol), 1, 50);
        var resolved = new TableLayoutResolved();
        for (var c = 0; c < colCount; c++)
        {
            var width = c < columns.Count ? columns[c].Width ?? 120 : 120;
            resolved.Columns.Add(new TableLayoutResolvedColumn { Width = Math.Clamp(width, 20, 2000) });
        }

        var fields = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < table.Columns.Count; i++)
            fields[table.Columns[i].Name] = i;

        var layoutRows = layout.Rows ?? new List<TableLayoutRow>();
        var headers = layoutRows.Where(r => KindOf(r) == "header").ToList();
        var footers = layoutRows.Where(r => KindOf(r) == "footer").ToList();
        var detail = layoutRows.FirstOrDefault(r => KindOf(r) == "detail");
        var subtotals = layoutRows.Where(r => KindOf(r) == "subtotal").ToList();
        var summaryLayout = layoutRows.FirstOrDefault(r => KindOf(r) == "summary");

        resolved.Rows.AddRange(BuildFixedRows(headers, table, fields, colCount, warn));

        var summaryIsTop = summaryRaw is not null && summaryIndex == 0;

        var bodyRows = new List<TableLayoutResolvedRow>();
        if (detail is not null || subtotals.Count > 0)
        {
            if (subtotals.Count > 0)
            {
                var groupField = subtotals.FirstOrDefault(r => !string.IsNullOrWhiteSpace(r.GroupBy))?.GroupBy?.Trim();
                var groups = GroupRows(table, pageData, groupField, fields, warn);
                foreach (var (groupRows, groupKeyValue) in groups)
                {
                    if (detail is not null)
                    {
                        var block = BuildDetailRows(detail, groupRows, fullData, table, fields, colCount, warn);
                        bodyRows.AddRange(block);
                    }
                    foreach (var sub in subtotals)
                    {
                        var raw = groupRows.Count > 0 ? groupRows[0] : null;
                        bodyRows.Add(BuildDynamicRow(sub, raw, groupRows, fullData, table, fields, colCount, warn));
                    }
                }
            }
            else if (detail is not null)
            {
                bodyRows.AddRange(BuildDetailRows(detail, pageData, fullData, table, fields, colCount, warn));
            }
        }

        TableLayoutResolvedRow? BuildSummary()
        {
            if (summaryRaw is null && summaryLayout is null) return null;
            if (summaryLayout is not null)
                return BuildDynamicRow(summaryLayout, summaryRaw, fullData, fullData, table, fields, colCount, warn);
            if (detail is null) return null;
            var row = BuildDynamicRow(detail, summaryRaw, fullData, fullData, table, fields, colCount, warn);
            row.Kind = "summary";
            return row;
        }

        if (summaryIsTop)
        {
            var summaryRow = BuildSummary();
            if (summaryRow is not null) resolved.Rows.Add(summaryRow);
        }
        resolved.Rows.AddRange(bodyRows);
        if (!summaryIsTop)
        {
            var summaryRow = BuildSummary();
            if (summaryRow is not null) resolved.Rows.Add(summaryRow);
        }
        resolved.Rows.AddRange(BuildFixedRows(footers, table, fields, colCount, warn));

        resolved.Warnings = warn.Distinct().ToList();
        if (warnings is List<string> target)
        {
            foreach (var item in resolved.Warnings)
                if (!target.Contains(item)) target.Add(item);
        }
        return resolved;
    }

    private static string KindOf(TableLayoutRow row) =>
        (row.Kind ?? "detail").Trim().ToLowerInvariant() switch
        {
            "header" => "header",
            "subtotal" => "subtotal",
            "summary" => "summary",
            "footer" => "footer",
            _ => "detail"
        };

    private static List<(List<object?[]> Rows, object? Key)> GroupRows(
        TabularTable table, List<object?[]> rows, string? groupField, Dictionary<string, int> fields, List<string> warnings)
    {
        if (string.IsNullOrWhiteSpace(groupField) || !fields.TryGetValue(groupField, out var index))
        {
            if (!string.IsNullOrWhiteSpace(groupField))
                warnings.Add($"小计分组字段不存在：{groupField}");
            return rows.Count == 0 ? new() : new() { (rows, null) };
        }
        var result = new List<(List<object?[]> Rows, object? Key)>();
        var lookup = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            var value = index < row.Length ? row[index] : null;
            var key = Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            if (!lookup.TryGetValue(key, out var pos))
            {
                pos = result.Count;
                lookup[key] = pos;
                result.Add((new List<object?[]>(), value));
            }
            result[pos].Rows.Add(row);
        }
        return result;
    }

    private static TableLayoutResolved ResolvePivot(TableLayoutPivot pivot, TabularTable table,
        IReadOnlyList<object?[]> rows, List<string> warnings)
    {
        var resolved = new TableLayoutResolved();
        var fields = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < table.Columns.Count; i++)
            fields[table.Columns[i].Name] = i;

        var nullLabel = string.IsNullOrWhiteSpace(pivot.NullLabel) ? "(空)" : pivot.NullLabel!.Trim();
        var rowFields = new List<(string Name, int Index)>();
        foreach (var raw in (pivot.RowFields ?? new List<string>()).Where(name => !string.IsNullOrWhiteSpace(name))
                     .Select(name => name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (fields.TryGetValue(raw, out var index)) rowFields.Add((raw, index));
            else warnings.Add($"透视行字段不存在：{raw}");
        }

        var columnField = (pivot.ColumnField ?? "").Trim();
        if (columnField.Length == 0)
        {
            warnings.Add("透视布局缺少列字段。");
            return resolved;
        }
        if (!fields.TryGetValue(columnField, out var columnIndex))
        {
            warnings.Add($"透视列字段不存在：{columnField}");
            return resolved;
        }

        var valueDefs = new List<(string Field, int Index, string Agg, string? Label, string? Format)>();
        foreach (var rawValue in (pivot.Values ?? new List<TableLayoutPivotValue>())
                     .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Field)))
        {
            var field = rawValue.Field.Trim();
            if (!fields.TryGetValue(field, out var index))
            {
                warnings.Add($"透视值字段不存在：{field}");
                continue;
            }
            valueDefs.Add((field, index, (rawValue.Agg ?? "sum").Trim(), rawValue.Label?.Trim(),
                rawValue.Format?.Trim()));
        }
        if (valueDefs.Count == 0)
        {
            warnings.Add("透视布局至少需要一个有效值字段。");
            return resolved;
        }

        string KeyOf(object? value) =>
            value is null or DBNull ? "\u0000" : Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        string KeyOfRow(object?[] row, int index) => index < row.Length ? KeyOf(row[index]) : "\u0000";

        var rowGroups = new List<(List<object?> Keys, List<object?[]> Rows)>();
        var rowGroupIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var columnKeys = new List<string>();
        var columnValues = new List<object?>();
        var columnIndexMap = new Dictionary<string, int>(StringComparer.Ordinal);

        foreach (var row in rows)
        {
            var keys = rowFields.Select(field => field.Index < row.Length ? row[field.Index] : null).ToList();
            var rowKey = string.Join("\u001f", keys.Select(KeyOf));
            if (!rowGroupIndex.TryGetValue(rowKey, out var groupPosition))
            {
                groupPosition = rowGroups.Count;
                rowGroupIndex[rowKey] = groupPosition;
                rowGroups.Add((keys, new List<object?[]>()));
            }
            rowGroups[groupPosition].Rows.Add(row);

            var columnValue = columnIndex < row.Length ? row[columnIndex] : null;
            var columnKey = KeyOf(columnValue);
            if (!columnIndexMap.ContainsKey(columnKey))
            {
                columnIndexMap[columnKey] = columnValues.Count;
                columnKeys.Add(columnKey);
                columnValues.Add(columnValue);
            }
        }

        var rowFieldCount = rowFields.Count;
        var valueCount = valueDefs.Count;
        var showRowTotals = pivot.ShowRowTotals && columnValues.Count > 0;
        var showColumnTotals = pivot.ShowColumnTotals && columnValues.Count > 0 && rows.Count > 0;
        var measureCount = columnValues.Count * valueCount;
        var totalCount = showRowTotals ? valueCount : 0;
        var colCount = rowFieldCount + measureCount + totalCount;
        if (colCount == 0)
        {
            warnings.Add("透视布局没有可用列。");
            return resolved;
        }
        for (var c = 0; c < colCount; c++)
            resolved.Columns.Add(new TableLayoutResolvedColumn { Width = c < rowFieldCount ? 140 : 120 });

        string DimensionLabel(int index, object? value) =>
            value is null or DBNull ? nullLabel : TableFormatting.FormatCell(table.Columns[index], value, null);

        TableLayoutResolvedCell MakeCell(int col, int colSpan, int rowSpan, string text, bool bold,
            string align = "left", string? background = null) => new()
        {
            Col = col,
            ColSpan = colSpan,
            RowSpan = rowSpan,
            Text = text,
            Align = align,
            VerticalAlign = "middle",
            BackgroundColor = background,
            Bold = bold
        };

        var headerRows = valueCount > 1 ? 2 : 1;
        var header1 = new TableLayoutResolvedRow { Kind = "header", RepeatOnPage = true };
        TableLayoutResolvedRow? header2 = headerRows > 1
            ? new TableLayoutResolvedRow { Kind = "header", RepeatOnPage = true }
            : null;
        for (var r = 0; r < rowFieldCount; r++)
            header1.Cells.Add(MakeCell(r, 1, headerRows, rowFields[r].Name, true, "center", "#F1F5F9"));
        for (var ci = 0; ci < columnValues.Count; ci++)
        {
            var label = DimensionLabel(columnIndex, columnValues[ci]);
            var start = rowFieldCount + ci * valueCount;
            if (valueCount == 1)
            {
                header1.Cells.Add(MakeCell(start, 1, 1, label, true, "center", "#F1F5F9"));
            }
            else
            {
                header1.Cells.Add(MakeCell(start, valueCount, 1, label, true, "center", "#F1F5F9"));
                for (var vi = 0; vi < valueCount; vi++)
                {
                    var valueLabel = string.IsNullOrWhiteSpace(valueDefs[vi].Label)
                        ? valueDefs[vi].Field
                        : valueDefs[vi].Label!;
                    header2!.Cells.Add(MakeCell(start + vi, 1, 1, valueLabel, true, "center", "#F1F5F9"));
                }
            }
        }
        if (showRowTotals)
        {
            var totalStart = rowFieldCount + measureCount;
            if (valueCount == 1)
            {
                header1.Cells.Add(MakeCell(totalStart, 1, 1, "合计", true, "center", "#F1F5F9"));
            }
            else
            {
                header1.Cells.Add(MakeCell(totalStart, valueCount, 1, "合计", true, "center", "#F1F5F9"));
                for (var vi = 0; vi < valueCount; vi++)
                {
                    var valueLabel = string.IsNullOrWhiteSpace(valueDefs[vi].Label)
                        ? valueDefs[vi].Field
                        : valueDefs[vi].Label!;
                    header2!.Cells.Add(MakeCell(totalStart + vi, 1, 1, valueLabel, true, "center", "#F1F5F9"));
                }
            }
        }
        resolved.Rows.Add(header1);
        if (header2 is not null) resolved.Rows.Add(header2);

        foreach (var group in rowGroups)
        {
            var detail = new TableLayoutResolvedRow { Kind = "detail", RepeatOnPage = true };
            for (var r = 0; r < rowFieldCount; r++)
            {
                var value = r < group.Keys.Count ? group.Keys[r] : null;
                var label = value is null or DBNull ? nullLabel
                    : TableFormatting.FormatCell(table.Columns[rowFields[r].Index], value, null);
                detail.Cells.Add(MakeCell(r, 1, 1, label, false));
            }
            for (var ci = 0; ci < columnValues.Count; ci++)
            {
                var columnKey = columnKeys[ci];
                var matching = group.Rows.Where(row => KeyOfRow(row, columnIndex) == columnKey).ToList();
                for (var vi = 0; vi < valueCount; vi++)
                {
                    var def = valueDefs[vi];
                    var text = matching.Count == 0
                        ? ""
                        : TableFormatting.FormatCell(table.Columns[def.Index], Aggregate(table, matching, def.Field, def.Agg, fields), def.Format);
                    detail.Cells.Add(MakeCell(rowFieldCount + ci * valueCount + vi, 1, 1, text, false, "right"));
                }
            }
            if (showRowTotals)
            {
                var totalStart = rowFieldCount + measureCount;
                for (var vi = 0; vi < valueCount; vi++)
                {
                    var def = valueDefs[vi];
                    var aggregate = Aggregate(table, group.Rows, def.Field, def.Agg, fields);
                    var text = TableFormatting.FormatCell(table.Columns[def.Index], aggregate, def.Format);
                    detail.Cells.Add(MakeCell(totalStart + vi, 1, 1, text, true, "right"));
                }
            }
            resolved.Rows.Add(detail);
        }

        if (showColumnTotals)
        {
            var summary = new TableLayoutResolvedRow { Kind = "summary", RepeatOnPage = true };
            if (rowFieldCount > 0)
                summary.Cells.Add(MakeCell(0, rowFieldCount, 1, "合计", true, "left", "#F1F5F9"));
            for (var ci = 0; ci < columnValues.Count; ci++)
            {
                var columnKey = columnKeys[ci];
                var matching = rows.Where(row => KeyOfRow(row, columnIndex) == columnKey).ToList();
                for (var vi = 0; vi < valueCount; vi++)
                {
                    var def = valueDefs[vi];
                    var aggregate = Aggregate(table, matching, def.Field, def.Agg, fields);
                    var text = TableFormatting.FormatCell(table.Columns[def.Index], aggregate, def.Format);
                    summary.Cells.Add(MakeCell(rowFieldCount + ci * valueCount + vi, 1, 1, text, true,
                        "right", "#F1F5F9"));
                }
            }
            if (showRowTotals)
            {
                var totalStart = rowFieldCount + measureCount;
                for (var vi = 0; vi < valueCount; vi++)
                {
                    var def = valueDefs[vi];
                    var aggregate = Aggregate(table, rows, def.Field, def.Agg, fields);
                    var text = TableFormatting.FormatCell(table.Columns[def.Index], aggregate, def.Format);
                    summary.Cells.Add(MakeCell(totalStart + vi, 1, 1, text, true, "right", "#F1F5F9"));
                }
            }
            resolved.Rows.Add(summary);
        }
        return resolved;
    }

    private static List<TableLayoutResolvedRow> BuildDetailRows(TableLayoutRow detail, List<object?[]> dataRows,
        IReadOnlyList<object?[]> fullData, TabularTable table, Dictionary<string, int> fields, int colCount, List<string> warnings)
    {
        var rows = new List<TableLayoutResolvedRow>();
        foreach (var raw in dataRows)
            rows.Add(BuildDynamicRow(detail, raw, dataRows, fullData, table, fields, colCount, warnings));

        foreach (var cell in detail.Cells ?? new List<TableLayoutCell>())
        {
            var groupField = string.IsNullOrWhiteSpace(cell.RowSpanGroup) ? cell.Field?.Trim() : cell.RowSpanGroup.Trim();
            if (string.IsNullOrWhiteSpace(groupField)) continue;
            if (!fields.TryGetValue(groupField, out var fieldIndex))
            {
                warnings.Add($"纵向合并字段不存在：{groupField}");
                continue;
            }
            var col = Math.Clamp(cell.Col, 0, colCount - 1);
            TableLayoutResolvedCell? anchor = null;
            string? lastKey = null;
            for (var r = 0; r < rows.Count; r++)
            {
                var current = rows[r].Cells.FirstOrDefault(c => c.Col == col);
                if (current is null)
                {
                    anchor = null;
                    lastKey = null;
                    continue;
                }
                var key = fieldIndex < dataRows[r].Length
                    ? Convert.ToString(dataRows[r][fieldIndex], CultureInfo.InvariantCulture) ?? ""
                    : "";
                if (anchor is not null && key == lastKey)
                {
                    anchor.RowSpan += 1;
                    rows[r].Cells.Remove(current);
                }
                else
                {
                    anchor = current;
                    lastKey = key;
                }
            }
        }
        return rows;
    }

    private static List<TableLayoutResolvedRow> BuildFixedRows(List<TableLayoutRow> band,
        TabularTable table, Dictionary<string, int> fields, int colCount, List<string> warnings)
    {
        var result = new List<TableLayoutResolvedRow>();
        if (band.Count == 0) return result;
        var occupied = new bool[band.Count, colCount];
        var anchors = new Dictionary<(int Row, int Col), TableLayoutResolvedCell>();
        var rowAnchors = new List<List<TableLayoutResolvedCell>>();
        for (var i = 0; i < band.Count; i++) rowAnchors.Add(new List<TableLayoutResolvedCell>());

        for (var r = 0; r < band.Count; r++)
        {
            foreach (var cell in (band[r].Cells ?? new List<TableLayoutCell>()).OrderBy(c => c.Col))
            {
                var col = Math.Clamp(cell.Col, 0, colCount - 1);
                var colSpan = Math.Clamp(cell.ColSpan, 1, colCount - col);
                var rowSpan = Math.Clamp(cell.RowSpan, 1, band.Count - r);
                var overlap = false;
                for (var rr = r; rr < r + rowSpan && !overlap; rr++)
                    for (var cc = col; cc < col + colSpan; cc++)
                        if (occupied[rr, cc]) { overlap = true; break; }
                if (overlap)
                {
                    warnings.Add($"合并单元格重叠：第 {r + 1} 行第 {col + 1} 列");
                    continue;
                }
                for (var rr = r; rr < r + rowSpan; rr++)
                    for (var cc = col; cc < col + colSpan; cc++)
                        occupied[rr, cc] = true;
                var resolved = ResolveCell(cell, table, null, Array.Empty<object?[]>(), fields, warnings);
                resolved.Col = col;
                resolved.ColSpan = colSpan;
                resolved.RowSpan = rowSpan;
                anchors[(r, col)] = resolved;
                rowAnchors[r].Add(resolved);
            }
        }

        for (var r = 0; r < band.Count; r++)
        {
            var cells = rowAnchors[r].OrderBy(c => c.Col).ToList();
            for (var c = 0; c < colCount; c++)
            {
                if (occupied[r, c]) continue;
                cells.Add(new TableLayoutResolvedCell
                {
                    Col = c,
                    ColSpan = 1,
                    RowSpan = 1,
                    Text = "",
                    Align = "left",
                    VerticalAlign = "middle"
                });
            }
            result.Add(new TableLayoutResolvedRow
            {
                Kind = KindOf(band[r]),
                RepeatOnPage = band[r].RepeatOnPage,
                Height = band[r].Height is > 0 ? band[r].Height : null,
                Cells = cells.OrderBy(c => c.Col).ToList()
            });
        }
        return result;
    }

    private static TableLayoutResolvedRow BuildDynamicRow(TableLayoutRow layoutRow, object?[]? rawRow,
        IReadOnlyList<object?[]> scopeRows, IReadOnlyList<object?[]> fullData, TabularTable table,
        Dictionary<string, int> fields, int colCount, List<string> warnings)
    {
        var occupied = new bool[colCount];
        var cells = new List<TableLayoutResolvedCell>();
        foreach (var cell in (layoutRow.Cells ?? new List<TableLayoutCell>()).OrderBy(c => c.Col))
        {
            var col = Math.Clamp(cell.Col, 0, colCount - 1);
            var colSpan = Math.Clamp(cell.ColSpan, 1, colCount - col);
            var overlap = false;
            for (var c = col; c < col + colSpan; c++)
                if (occupied[c]) { overlap = true; break; }
            if (overlap)
            {
                warnings.Add($"单元格重叠：第 {col + 1} 列");
                continue;
            }
            var resolved = ResolveCell(cell, table, rawRow, scopeRows, fields, warnings);
            resolved.Col = col;
            resolved.ColSpan = colSpan;
            resolved.RowSpan = 1;
            cells.Add(resolved);
            for (var c = col; c < col + colSpan; c++) occupied[c] = true;
        }
        for (var c = 0; c < colCount; c++)
        {
            if (occupied[c]) continue;
            cells.Add(new TableLayoutResolvedCell
            {
                Col = c,
                ColSpan = 1,
                RowSpan = 1,
                Text = "",
                Align = "left",
                VerticalAlign = "middle"
            });
        }
        return new TableLayoutResolvedRow
        {
            Kind = KindOf(layoutRow),
            RepeatOnPage = layoutRow.RepeatOnPage,
            Height = layoutRow.Height is > 0 ? layoutRow.Height : null,
            Cells = cells.OrderBy(c => c.Col).ToList()
        };
    }

    private static TableLayoutResolvedCell ResolveCell(TableLayoutCell cell, TabularTable table,
        object?[]? rawRow, IReadOnlyList<object?[]> scopeRows, Dictionary<string, int> fields, List<string> warnings)
    {
        var result = new TableLayoutResolvedCell
        {
            Col = Math.Max(0, cell.Col),
            ColSpan = Math.Max(1, cell.ColSpan),
            RowSpan = Math.Max(1, cell.RowSpan),
            Align = NormalizeAlign(cell.Align),
            VerticalAlign = NormalizeVertical(cell.VerticalAlign),
            BackgroundColor = ColorOrNull(cell.BackgroundColor),
            Color = ColorOrNull(cell.Color),
            Bold = cell.Bold,
            Italic = cell.Italic,
            FontSize = cell.FontSize is > 0 ? Math.Clamp(cell.FontSize.Value, 6, 72) : null
        };
        var kind = (cell.Kind ?? "text").Trim().ToLowerInvariant();
        if (kind == "field")
        {
            var field = (cell.Field ?? "").Trim();
            if (field.Length == 0) { result.Text = ""; return result; }
            if (!fields.TryGetValue(field, out var index))
            {
                warnings.Add($"字段不存在：{field}");
                result.Text = "";
                return result;
            }
            var value = rawRow is not null && index < rawRow.Length ? rawRow[index] : null;
            result.Text = TableFormatting.FormatCell(table.Columns[index], value, cell.Format);
            return result;
        }
        if (kind == "aggregate")
        {
            var field = (cell.Field ?? "").Trim();
            var index = field.Length > 0 && fields.TryGetValue(field, out var found) ? found : -1;
            if (field.Length > 0 && index < 0)
            {
                warnings.Add($"字段不存在：{field}");
                result.Text = "";
                return result;
            }
            var value = Aggregate(table, scopeRows, field, cell.Agg, fields);
            result.Text = index >= 0
                ? TableFormatting.FormatCell(table.Columns[index], value, cell.Format)
                : TableFormatting.FormatCell((ColumnInfo?)null, value, cell.Format);
            return result;
        }
        result.Text = cell.Text ?? "";
        return result;
    }

    private static object? Aggregate(TabularTable table, IReadOnlyList<object?[]> rows, string field,
        string? agg, Dictionary<string, int> fields)
    {
        var mode = (agg ?? "sum").Trim().ToLowerInvariant();
        var index = field.Length > 0 && fields.TryGetValue(field, out var found) ? found : -1;
        if (mode is "count")
        {
            if (field.Length == 0) return rows.Count;
            if (index < 0) return rows.Count;
            return rows.Count(r => index < r.Length && r[index] is not null and not DBNull);
        }
        if (mode is "countdistinct" or "count_distinct")
        {
            if (index < 0) return 0;
            return rows.Select(r => index < r.Length ? Convert.ToString(r[index], CultureInfo.InvariantCulture) ?? "" : "")
                .Distinct(StringComparer.OrdinalIgnoreCase).Count();
        }
        var values = new List<double>();
        if (index >= 0)
        {
            foreach (var row in rows)
            {
                if (index >= row.Length) continue;
                if (ToNumber(row[index]) is { } number) values.Add(number);
            }
        }
        return mode switch
        {
            "avg" => values.Count == 0 ? null : values.Average(),
            "min" => values.Count == 0 ? null : values.Min(),
            "max" => values.Count == 0 ? null : values.Max(),
            _ => values.Sum()
        };
    }

    private static double? ToNumber(object? value)
    {
        if (value is null or DBNull) return null;
        if (value is double d) return double.IsFinite(d) ? d : null;
        if (value is int i) return i;
        if (value is long l) return l;
        if (value is decimal m) return (double)m;
        if (value is IConvertible)
        {
            try
            {
                var converted = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                return double.IsFinite(converted) ? converted : null;
            }
            catch { return null; }
        }
        return null;
    }

    private static string NormalizeAlign(string? value) =>
        (value ?? "").Trim().ToLowerInvariant() is "center" or "right" or "left"
            ? (value ?? "").Trim().ToLowerInvariant()
            : "left";

    private static string NormalizeVertical(string? value) =>
        (value ?? "").Trim().ToLowerInvariant() is "top" or "middle" or "bottom"
            ? (value ?? "").Trim().ToLowerInvariant()
            : "middle";

    private static string? ColorOrNull(string? value)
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
