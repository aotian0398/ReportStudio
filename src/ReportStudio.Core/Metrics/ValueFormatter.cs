using System.Globalization;
using System.Text.RegularExpressions;

namespace ReportStudio.Metrics;

public static class ValueFormatter
{
    public static string Format(object? value, string? format)
    {
        if (value is null || value is DBNull) return "—";
        format = (format ?? "").Trim();

        if (value is string s) return s;
        if (value is bool b) return b ? "是" : "否";
        if (value is DateTime dt) return FormatDate(dt, format);

        var number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
        if (format.Length == 0) return number.ToString("#,##0.##", CultureInfo.InvariantCulture);

        var percent = format.Contains('%');
        var f = format.Replace("%", "").Trim();

        var start = f.IndexOfAny(new[] { '#', '0' });
        if (start < 0) return number.ToString("#,##0.##", CultureInfo.InvariantCulture);
        var end = f.LastIndexOfAny(new[] { '#', '0' });
        var prefix = f[..start].Trim();
        var suffix = f[(end + 1)..].Trim();
        var core = f[start..(end + 1)];

        var parens = prefix == "(" && suffix == ")";
        if (parens) { prefix = ""; suffix = ""; }

        var dot = core.IndexOf('.');
        var required = 0;
        var optional = 0;
        if (dot >= 0)
        {
            foreach (var ch in core[(dot + 1)..])
            {
                if (ch == '0') required++;
                else if (ch == '#') optional++;
            }
        }
        var group = core.Contains(',');

        if (percent) number *= 100;
        var pattern = group ? "#,##0" : "0";
        if (required > 0 || optional > 0)
            pattern += "." + new string('0', required) + new string('#', optional);
        var text = number.ToString(pattern, CultureInfo.InvariantCulture);
        if (percent) suffix = "%" + suffix;
        if (parens && number < 0) text = "(" + text.TrimStart('-') + ")";
        return prefix + text + suffix;
    }

    /// <summary>
    /// Converts a display format (e.g. <c>0.00%</c>, <c>¥#,##0.00</c>, <c>#,##0 台</c>) into an Excel
    /// number format code, so chart caches and embedded workbooks display values like the report text.
    /// Returns <c>General</c> when the format has no numeric placeholder.
    /// </summary>
    public static string ToExcelFormatCode(string? format)
    {
        var text = (format ?? "").Trim();
        if (text.Length == 0) return "General";

        var percent = text.Contains('%');
        var f = text.Replace("%", "").Trim();

        var start = f.IndexOfAny(new[] { '#', '0' });
        if (start < 0) return "General";
        var end = f.LastIndexOfAny(new[] { '#', '0' });
        var prefix = f[..start].Trim();
        var suffix = f[(end + 1)..].Trim();
        var core = f[start..(end + 1)];

        // "(#,##0)" means "negative in parentheses"; Excel needs positive;negative sections.
        var parens = prefix == "(" && suffix == ")";
        if (parens) { prefix = ""; suffix = ""; }

        var body = Literal(prefix) + core + (percent ? "%" : "") + Literal(suffix);
        return parens ? $"{body};({body})" : body;
    }

    /// <summary>Quotes literal text so Excel does not treat it as format syntax.</summary>
    private static string Literal(string text) =>
        text.Length == 0 ? "" : "\"" + text.Replace("\"", "\"\"") + "\"";

    private static string FormatDate(DateTime dt, string format)
    {
        if (string.IsNullOrWhiteSpace(format))
            return dt.TimeOfDay == TimeSpan.Zero ? dt.ToString("yyyy-MM-dd") : dt.ToString("yyyy-MM-dd HH:mm");
        var f = format
            .Replace("yyyy年", "yyyy'年'")
            .Replace("MM月", "MM'月'")
            .Replace("dd日", "dd'日'");
        try { return dt.ToString(f, CultureInfo.InvariantCulture); }
        catch { return dt.ToString("yyyy-MM-dd"); }
    }

    public static object? Coerce(object? raw, string value)
    {
        if (raw is null) return value;
        return raw switch
        {
            double or int or long or decimal => double.TryParse(value, NumberStyles.Any, CultureInfo.InvariantCulture, out var d) ? d : value,
            DateTime => DateTime.TryParse(value, CultureInfo.InvariantCulture, out var dt) ? dt : value,
            bool => bool.TryParse(value, out var b) ? b : value,
            _ => value
        };
    }

    private static readonly Regex ParamRef = new(@"\{\{\s*p:([^}|]+?)\s*\}\}", RegexOptions.Compiled);

    public static string ApplyParams(string text, IReadOnlyDictionary<string, string>? parameters)
    {
        if (string.IsNullOrEmpty(text) || parameters is null) return text;
        return ParamRef.Replace(text, m =>
            parameters.TryGetValue(m.Groups[1].Value.Trim(), out var v) ? v : m.Value);
    }
}
