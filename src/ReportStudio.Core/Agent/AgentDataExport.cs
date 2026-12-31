using System.Text.Json;
using ReportStudio.Data;
using ReportStudio.Localization;
using ReportStudio.Models;

namespace ReportStudio.Agent;

/// <summary>
/// Builds an exportable <see cref="TableData"/> from an AI query result card payload
/// (<c>{ columns: [{ name, type }], rows: [[...]] }</c>) so it can be downloaded as xlsx / csv.
/// </summary>
public static class AgentDataExport
{
    public const int MaxColumns = 200;
    public const int MaxRows = 5_000;

    public static bool TryBuildTable(JsonElement? data, string? fileName, out TableData table, out string? error)
    {
        table = new TableData
        {
            Name = string.IsNullOrWhiteSpace(fileName) ? Loc.T("AI 查询结果") : fileName.Trim()
        };
        error = null;

        if (data is null || data.Value.ValueKind != JsonValueKind.Object)
        {
            error = Loc.T("查询结果为空，无法导出");
            return false;
        }

        if (!data.Value.TryGetProperty("columns", out var columnsElement) ||
            columnsElement.ValueKind != JsonValueKind.Array)
        {
            error = Loc.T("查询结果缺少列信息，无法导出");
            return false;
        }

        var index = 0;
        foreach (var column in columnsElement.EnumerateArray())
        {
            if (column.ValueKind != JsonValueKind.Object) continue;
            if (table.Columns.Count >= MaxColumns)
            {
                error = Loc.T("列数过多，无法导出（上限 {0} 列）", MaxColumns);
                return false;
            }
            var name = ReadString(column, "name");
            var type = ReadString(column, "type");
            table.Columns.Add(new ColumnInfo
            {
                Name = string.IsNullOrWhiteSpace(name) ? Loc.T("列{0}", index + 1) : name.Trim(),
                Type = NormalizeType(type)
            });
            index++;
        }

        if (table.Columns.Count == 0)
        {
            error = Loc.T("查询结果没有可导出的列");
            return false;
        }

        if (data.Value.TryGetProperty("rows", out var rowsElement) && rowsElement.ValueKind == JsonValueKind.Array)
        {
            foreach (var rowElement in rowsElement.EnumerateArray())
            {
                if (table.Rows.Count >= MaxRows)
                {
                    error = Loc.T("数据量太大，无法导出（上限 {0} 行）", MaxRows);
                    return false;
                }
                var row = new object?[table.Columns.Count];
                if (rowElement.ValueKind == JsonValueKind.Array)
                {
                    var column = 0;
                    foreach (var cell in rowElement.EnumerateArray())
                    {
                        if (column >= row.Length) break;
                        row[column++] = ToCellValue(cell);
                    }
                }
                table.Rows.Add(row);
            }
        }

        return true;
    }

    private static string? ReadString(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => value.GetRawText(),
            _ => null
        };
    }

    private static string NormalizeType(string? raw)
    {
        var type = (raw ?? "").Trim().ToLowerInvariant();
        if (type.Contains("char") || type.Contains("text") || type.Contains("string") || type.Contains("uuid"))
            return "Text";
        if (type.Contains("bool")) return "Bool";
        if (type.Contains("date") || type.Contains("time")) return "Date";
        if (type.Contains("int") || type.Contains("double") || type.Contains("float") ||
            type.Contains("decimal") || type.Contains("numeric") || type.Contains("number") ||
            type == "real")
            return "Number";
        return "Text";
    }

    private static object? ToCellValue(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.TryGetDouble(out var number) ? number : value.GetRawText(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        _ => value.GetRawText()
    };
}
