using ReportStudio.Metrics;
using ReportStudio.Models;

namespace ReportStudio.Tables;

/// <summary>
/// Formats table cells for every output (DOCX / HTML / PPTX) so the same column format
/// produces the same text everywhere. Column formats come from the table definition,
/// with an inline <c>{{t:tbl.field|0.00}}</c> override winning over them.
/// </summary>
public static class TableFormatting
{
    public const string DefaultNumberFormat = "#,##0.##";
    public const string DefaultDateFormat = "yyyy-MM-dd";

    public static string FormatCell(TableData table, int columnIndex, object? value, string? overrideFormat = null)
    {
        if (value is null || value is DBNull) return "";
        var column = columnIndex >= 0 && columnIndex < table.Columns.Count ? table.Columns[columnIndex] : null;
        var format = First(overrideFormat, column?.Format) ?? DefaultFormat(column?.Type);
        return ValueFormatter.Format(value, format);
    }

    public static string FormatCell(ColumnInfo? column, object? value, string? overrideFormat = null)
    {
        if (value is null || value is DBNull) return "";
        var format = First(overrideFormat, column?.Format) ?? DefaultFormat(column?.Type);
        return ValueFormatter.Format(value, format);
    }

    public static string DefaultFormat(string? type) => (type ?? "").ToLowerInvariant() switch
    {
        "number" => DefaultNumberFormat,
        "date" or "datetime" => DefaultDateFormat,
        _ => ""
    };

    private static string? First(string? value, string? fallback) =>
        !string.IsNullOrWhiteSpace(value) ? value : (!string.IsNullOrWhiteSpace(fallback) ? fallback : null);
}
