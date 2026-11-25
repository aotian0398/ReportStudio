using System.Globalization;
using System.Text.RegularExpressions;

namespace ReportStudio.Data;

/// <summary>
/// Guardrails for hand-written SQL: one SELECT/WITH statement, no statement chaining.
/// DuckDB also runs with external access disabled (see <see cref="DuckDbSession"/>).
/// </summary>
public static class SqlGuard
{
    public static string Validate(string? sql, string owner)
    {
        var text = (sql ?? "").Trim();
        if (text.Length == 0)
            throw new InvalidOperationException($"{owner} 的 SQL 不能为空。");

        // A single trailing semicolon is allowed; anything in the middle means multiple statements.
        text = text.TrimEnd(';').Trim();
        if (text.Contains(';'))
            throw new InvalidOperationException($"{owner} 的 SQL 只能包含一条语句（不要使用分号分隔）。");

        var keyword = new string(text.TakeWhile(char.IsLetter).ToArray()).ToUpperInvariant();
        if (keyword is not ("SELECT" or "WITH"))
            throw new InvalidOperationException($"{owner} 的 SQL 必须是 SELECT 或 WITH 查询。");
        return text;
    }
}

/// <summary>Expands <c>{{p:name}}</c> inside hand-written SQL into safe literals.</summary>
public static class SqlText
{
    private static readonly Regex ParamRef = new(@"\{\{\s*p:([^}|]+?)\s*\}\}", RegexOptions.Compiled);

    public static string Substitute(string sql, IReadOnlyDictionary<string, string>? parameters)
    {
        if (string.IsNullOrEmpty(sql)) return sql;
        return ParamRef.Replace(sql, match =>
        {
            var key = match.Groups[1].Value.Trim();
            if (parameters is null || !parameters.TryGetValue(key, out var value))
                throw new InvalidOperationException($"SQL 中使用的模板参数未提供：{key}");

            var text = (value ?? "").Trim();
            return double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out _)
                ? text
                : "'" + text.Replace("'", "''") + "'";
        });
    }
}
