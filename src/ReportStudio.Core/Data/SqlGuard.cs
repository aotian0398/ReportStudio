using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using ReportStudio.Parameters;

namespace ReportStudio.Data;

/// <summary>
/// Guardrails for hand-written SQL.
/// <para>
/// <see cref="Validate"/> keeps the single-statement rule used by metrics and tables.
/// <see cref="ValidateScript"/> allows a datasource script — several statements separated by
/// <c>;</c> — but only statements that stay inside the in-memory DuckDB database:
/// <c>SELECT</c> / <c>WITH</c>, <c>CREATE [OR REPLACE] [TEMP] TABLE|VIEW ... AS ...</c>,
/// <c>ALTER TABLE|VIEW ...</c> (as long as it does not drop anything), <c>UPDATE ...</c> and
/// <c>INSERT INTO ...</c>. <c>DELETE</c> and <c>DROP</c> are always rejected.
/// The last statement must return rows.
/// </para>
/// DuckDB also runs with external access disabled (see <see cref="DuckDbSession"/>).
/// </summary>
public static class SqlGuard
{
    private static readonly Regex CreateTableScript = new(
        @"^CREATE\s+(OR\s+REPLACE\s+)?(TEMP\s+|TEMPORARY\s+)?(TABLE|VIEW)\s+(IF\s+NOT\s+EXISTS\s+)?",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex AlterTableScript = new(
        @"^ALTER\s+(TABLE|VIEW)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex UpdateScript = new(
        @"^UPDATE\s+\S", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex InsertScript = new(
        @"^INSERT\s+INTO\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>ALTER TABLE is allowed, but not when it drops something.</summary>
    private static readonly Regex DropKeyword = new(@"\bDROP\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>Single SELECT/WITH statement (metrics, tables, database source queries).</summary>
    public static string Validate(string? sql, string owner)
    {
        var text = (sql ?? "").Trim();
        if (text.Length == 0)
            throw new InvalidOperationException($"{owner} 的 SQL 不能为空。");

        // A single trailing semicolon is allowed; anything in the middle means multiple statements.
        text = text.TrimEnd(';').Trim();
        if (text.Contains(';'))
            throw new InvalidOperationException($"{owner} 的 SQL 只能包含一条语句（不要使用分号分隔）。");

        var keyword = FirstKeyword(text);
        if (keyword is not ("SELECT" or "WITH"))
            throw new InvalidOperationException($"{owner} 的 SQL 必须是 SELECT 或 WITH 查询。");
        return text;
    }

    /// <summary>
    /// Validates a datasource script: one or more statements separated by <c>;</c>.
    /// Intermediate statements may create temporary tables; the last one must be a query.
    /// Returns the statements with surrounding whitespace trimmed.
    /// </summary>
    public static IReadOnlyList<string> ValidateScript(string? sql, string owner)
    {
        var statements = SplitStatements(sql);
        if (statements.Count == 0)
            throw new InvalidOperationException($"{owner} 的 SQL 不能为空。");

        for (var i = 0; i < statements.Count; i++)
        {
            var statement = statements[i];
            var keyword = FirstKeyword(statement);
            var body = StripLeadingComments(statement);

            if (keyword is "DELETE" or "DROP" || (keyword == "ALTER" && DropKeyword.IsMatch(body)))
                throw new InvalidOperationException($"{owner} 的第 {i + 1} 条语句禁止使用 DELETE / DROP。");

            var allowed = keyword switch
            {
                "SELECT" or "WITH" => true,
                "CREATE" => CreateTableScript.IsMatch(body),
                "ALTER" => AlterTableScript.IsMatch(body),
                "UPDATE" => UpdateScript.IsMatch(body),
                "INSERT" => InsertScript.IsMatch(body),
                _ => false
            };

            if (!allowed)
                throw new InvalidOperationException(
                    $"{owner} 的第 {i + 1} 条语句不支持：只允许 SELECT / WITH、" +
                    "CREATE [OR REPLACE] [TEMP] TABLE|VIEW ... AS ...、ALTER TABLE|VIEW ...、UPDATE ...、" +
                    "INSERT INTO ...；DELETE 与 DROP 一律禁止。");
        }

        var lastKeyword = FirstKeyword(statements[^1]);
        if (lastKeyword is not ("SELECT" or "WITH"))
            throw new InvalidOperationException(
                $"{owner} 的最后一条语句必须是 SELECT 或 WITH 查询（前面的语句可以用 CREATE TEMP TABLE ... AS SELECT ... 准备数据）。");

        return statements;
    }

    /// <summary>
    /// Validates a computed-column scalar expression: one expression, no statement separators
    /// and no comments (it is pasted into a SELECT list).
    /// </summary>
    public static string ValidateExpression(string? expression, string owner)
    {
        var text = (expression ?? "").Trim();
        if (text.Length == 0)
            throw new InvalidOperationException($"{owner} 的表达式不能为空。");
        if (text.Length > 2000)
            throw new InvalidOperationException($"{owner} 的表达式太长（上限 2000 字符）。");
        if (text.Contains(';') || text.Contains("--", StringComparison.Ordinal) ||
            text.Contains("/*", StringComparison.Ordinal))
            throw new InvalidOperationException($"{owner} 的表达式不能包含分号或注释。");
        return text;
    }

    /// <summary>
    /// Splits a script on <c>;</c> while ignoring separators inside quotes and comments.
    /// Empty statements (for example from a trailing semicolon) are dropped.
    /// </summary>
    public static IReadOnlyList<string> SplitStatements(string? sql)
    {
        var text = sql ?? "";
        var statements = new List<string>();
        var current = new StringBuilder();
        var inSingleQuote = false;
        var inDoubleQuote = false;
        var inLineComment = false;
        var inBlockComment = false;

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            var next = i + 1 < text.Length ? text[i + 1] : '\0';

            if (inLineComment)
            {
                current.Append(ch);
                if (ch == '\n') inLineComment = false;
                continue;
            }

            if (inBlockComment)
            {
                current.Append(ch);
                if (ch == '*' && next == '/')
                {
                    current.Append('/');
                    i++;
                    inBlockComment = false;
                }
                continue;
            }

            if (inSingleQuote)
            {
                current.Append(ch);
                if (ch == '\'')
                {
                    if (next == '\'')
                    {
                        current.Append('\'');
                        i++;
                    }
                    else inSingleQuote = false;
                }
                continue;
            }

            if (inDoubleQuote)
            {
                current.Append(ch);
                if (ch == '"')
                {
                    if (next == '"')
                    {
                        current.Append('"');
                        i++;
                    }
                    else inDoubleQuote = false;
                }
                continue;
            }

            switch (ch)
            {
                case '\'':
                    inSingleQuote = true;
                    current.Append(ch);
                    break;
                case '"':
                    inDoubleQuote = true;
                    current.Append(ch);
                    break;
                case '-' when next == '-':
                    inLineComment = true;
                    current.Append(ch);
                    break;
                case '/' when next == '*':
                    inBlockComment = true;
                    current.Append(ch);
                    break;
                case ';':
                    AddStatement(current, statements);
                    break;
                default:
                    current.Append(ch);
                    break;
            }
        }

        AddStatement(current, statements);
        return statements;
    }

    private static void AddStatement(StringBuilder buffer, List<string> statements)
    {
        var statement = buffer.ToString().Trim();
        buffer.Clear();
        if (statement.Length > 0 && FirstKeyword(statement).Length > 0)
            statements.Add(statement);
    }

    /// <summary>First SQL keyword after leading whitespace and comments.</summary>
    private static string FirstKeyword(string sql)
    {
        var text = StripLeadingComments(sql);
        var length = 0;
        while (length < text.Length && char.IsLetter(text[length])) length++;
        return text[..length].ToUpperInvariant();
    }

    private static string StripLeadingComments(string sql)
    {
        var text = (sql ?? "").TrimStart();
        while (text.Length > 0)
        {
            if (text.StartsWith("--", StringComparison.Ordinal))
            {
                var newline = text.IndexOf('\n');
                text = newline < 0 ? "" : text[(newline + 1)..].TrimStart();
                continue;
            }

            if (text.StartsWith("/*", StringComparison.Ordinal))
            {
                var end = text.IndexOf("*/", StringComparison.Ordinal);
                text = end < 0 ? "" : text[(end + 2)..].TrimStart();
                continue;
            }

            break;
        }
        return text;
    }
}

/// <summary>Expands <c>{{p:name}}</c> inside hand-written SQL into safe literals.</summary>
public static class SqlText
{
    private static readonly Regex ParamRef = new(@"\{\{\s*p:([^}|]+?)\s*\}\}", RegexOptions.Compiled);

    /// <summary>
    /// Replaces <c>{{p:name}}</c> with the raw value (no quoting) — used for in-memory
    /// comparisons such as a datasource row filter, where the value is compared directly.
    /// </summary>
    private static bool TryArray(string text, out List<string> values, bool allowEmpty = false)
    {
        values = new List<string>();
        try
        {
            var parsed = System.Text.Json.JsonSerializer.Deserialize<List<string?>>(text,
                new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (parsed is null) return false;
            values = parsed.Select(item => (item ?? "").Trim()).Where(item => item.Length > 0).ToList();
            return values.Count > 0 || allowEmpty;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>True when a parameter value is a JSON array (multi-select enum), including "[]".</summary>
    public static bool IsMultiValue(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value.Trim().StartsWith("[", StringComparison.Ordinal) &&
        TryArray(value.Trim(), out _, allowEmpty: true);

    /// <summary>The option label / value meaning “all rows” for enum parameters.</summary>
    public const string AllValue = "全部";

    /// <summary>
    /// A parameter value that carries no selection: blank, a multi-select array with no
    /// non-empty item, or an enum value of 全部 (including a multi-select array of 全部).
    /// Used so "全部" drops conditions instead of comparing to ''.
    /// </summary>
    public static bool IsEmptyValue(string? value, string? type = null)
    {
        if (string.IsNullOrWhiteSpace(value)) return true;
        var text = value.Trim();
        var enumType = string.Equals((type ?? "").Trim(), "enum", StringComparison.OrdinalIgnoreCase);
        if (enumType && string.Equals(text, AllValue, StringComparison.OrdinalIgnoreCase)) return true;
        if (IsMultiValue(text))
        {
            var values = MultiValues(text);
            if (values.Count == 0) return true;
            if (enumType && values.All(item => string.Equals(item, AllValue, StringComparison.OrdinalIgnoreCase)))
                return true;
        }
        return false;
    }

    /// <summary>
    /// True when a condition referencing <paramref name="name"/> should be dropped: the parameter
    /// is optional (empty value = all) or an enum whose selection is 全部 / empty.
    /// </summary>
    public static bool IsUnsetOrAll(string name, IReadOnlyDictionary<string, string>? parameters,
        IReadOnlyDictionary<string, string>? types, IReadOnlySet<string>? optional)
    {
        string? type = null;
        types?.TryGetValue(name, out type);
        var enumAll = string.Equals((type ?? "").Trim(), "enum", StringComparison.OrdinalIgnoreCase);
        if (!enumAll && (optional is null || !optional.Contains(name))) return false;
        if (parameters is null || !parameters.TryGetValue(name, out var value)) return true;
        return IsEmptyValue(value, type);
    }

    public static IReadOnlyList<string> MultiValues(string? value) =>
        IsMultiValue(value) && TryArray(value!.Trim(), out var values, allowEmpty: true)
            ? values
            : string.IsNullOrWhiteSpace(value) ? Array.Empty<string>() : new[] { value.Trim() };

    public static string Expand(string? text, IReadOnlyDictionary<string, string>? parameters)
    {
        if (string.IsNullOrEmpty(text)) return text ?? "";
        return ParamRef.Replace(text, match =>
        {
            var key = match.Groups[1].Value.Trim();
            if (parameters is null || !parameters.TryGetValue(key, out var value))
                throw new InvalidOperationException($"SQL 中使用的模板参数未提供：{key}");
            return IsMultiValue(value) ? string.Join(",", MultiValues(value)) : value ?? "";
        });
    }

    /// <summary>Parameter names referenced as <c>{{p:name}}</c> in a SQL fragment.</summary>
    public static IReadOnlyList<string> References(string? sql)
    {
        if (string.IsNullOrEmpty(sql)) return Array.Empty<string>();
        return ParamRef.Matches(sql)
            .Select(match => match.Groups[1].Value.Trim())
            .Where(name => name.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Renders a parameter value as a SQL literal. With parameter types (number / bool / date /
    /// enum / text) the value is validated and quoted per type; without types it keeps the
    /// historical behaviour (numeric raw, everything else quoted).
    /// </summary>
    public static string Literal(string name, string? value, string? type, DateTime? now = null)
    {
        var text = (value ?? "").Trim();

        // A multi-select enum stores its values as a JSON array: render "IN ('a','b')" fragments
        // as comma-separated literals so the SQL can use IN ({{p:x}}).
        if (text.StartsWith("[", StringComparison.Ordinal) && TryArray(text, out var many, allowEmpty: true))
            return many.Count == 0 ? "NULL" : string.Join(", ", many.Select(item => Literal(name, item, type)));
        switch ((type ?? "").Trim().ToLowerInvariant())
        {
            case "number":
                if (!double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out _))
                    throw new InvalidOperationException($"参数「{name}」需要数值，实际是：{value}");
                return text;
            case "bool":
                switch (text.ToLowerInvariant())
                {
                    case "true" or "1" or "y" or "yes" or "是":
                        return "TRUE";
                    case "false" or "0" or "n" or "no" or "否" or "":
                        return "FALSE";
                }
                throw new InvalidOperationException($"参数「{name}」需要布尔值（true/false），实际是：{value}");
            case "date":
            {
                if (DateParameterValue.TryEvaluate(text, now ?? DateTime.Now, out var resolvedText))
                    text = resolvedText;
                if (!DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
                    throw new InvalidOperationException($"参数「{name}」需要日期，实际是：{value}");
                // A date parameter may carry a time part (e.g. from 现在 / 前2时); keep it so
                // timestamp filters work instead of silently truncating to midnight.
                var format = text.Contains(':') ? "yyyy-MM-dd HH:mm:ss" : "yyyy-MM-dd";
                return "'" + date.ToString(format, CultureInfo.InvariantCulture) + "'";
            }
            case "enum":
            case "text":
                return "'" + text.Replace("'", "''") + "'";
            default:
                return double.TryParse(text, NumberStyles.Any, CultureInfo.InvariantCulture, out _)
                    ? text
                    : "'" + text.Replace("'", "''") + "'";
        }
    }

    private static readonly Regex QuotedParamRef = new(@"'\s*\{\{\s*p:([^}|]+?)\s*\}\}\s*'", RegexOptions.Compiled);

    /// <summary>
    /// People commonly write <c>col IN {{p:x}}</c> (or <c>IN '{{p:x}}'</c>) without wrapping
    /// the placeholder in parentheses. Rewrite that to <c>IN ({{p:x}})</c> before literal
    /// expansion so both single values and multi-select arrays become a valid IN list.
    /// </summary>
    private static readonly Regex BareInParamRef = new(
        @"\b(IN|NOT\s+IN)\s+('?)(\{\{\s*p:[^}|]+?\s*\}\})\2",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>
    /// Applies a WHERE fragment, dropping whole top-level AND conditions that only use an
    /// optional parameter whose value is empty ("all"). This lets 站点 = {{p:站点}} mean
    /// "every site" when the user picks 全部 in the preview.
    /// </summary>
    public static string WhereFragment(string where, IReadOnlyDictionary<string, string>? parameters,
        IReadOnlyDictionary<string, string>? types = null, IReadOnlySet<string>? optional = null)
    {
        if (string.IsNullOrWhiteSpace(where)) return where ?? "";

        var candidates = new HashSet<string>(optional ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        if (types is not null)
            foreach (var pair in types)
                if (string.Equals((pair.Value ?? "").Trim(), "enum", StringComparison.OrdinalIgnoreCase))
                    candidates.Add(pair.Key);
        if (candidates.Count == 0) return Substitute(where, parameters, types);

        var dropped = candidates
            .Where(name => IsUnsetOrAll(name, parameters, types, optional))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (dropped.Count == 0) return Substitute(where, parameters, types);

        var kept = new List<string>();
        foreach (var condition in SplitAndConditions(where))
        {
            if (References(condition).Any(name => dropped.Contains(name))) continue;
            kept.Add(Substitute(condition, parameters, types).Trim());
        }

        kept.RemoveAll(condition => condition.Length == 0);
        return kept.Count == 0 ? "" : string.Join(" AND ", kept);
    }

    /// <summary>Splits a WHERE expression on top-level AND (respecting quotes and parentheses).</summary>
    private static List<string> SplitAndConditions(string where)
    {
        var parts = new List<string>();
        var start = 0;
        var depth = 0;
        var inQuote = false;
        for (var i = 0; i < where.Length; i++)
        {
            var ch = where[i];
            if (ch == '\'')
            {
                if (inQuote && i + 1 < where.Length && where[i + 1] == '\'') { i++; continue; }
                inQuote = !inQuote;
                continue;
            }
            if (inQuote) continue;
            if (ch == '(') { depth++; continue; }
            if (ch == ')') { depth = Math.Max(0, depth - 1); continue; }
            if (depth != 0) continue;
            if ((ch == 'a' || ch == 'A') && where.AsSpan(i).StartsWith("AND", StringComparison.OrdinalIgnoreCase) &&
                i > 0 && char.IsWhiteSpace(where[i - 1]) &&
                i + 3 < where.Length && char.IsWhiteSpace(where[i + 3]))
            {
                parts.Add(where[start..i].Trim());
                start = i + 3;
                i += 2;
            }
        }
        parts.Add(where[start..].Trim());
        return parts;
    }

    public static string Substitute(string sql, IReadOnlyDictionary<string, string>? parameters,
        IReadOnlyDictionary<string, string>? types = null)
    {
        if (string.IsNullOrEmpty(sql)) return sql;

        // `IN {{p:x}}` / `IN '{{p:x}}'` -> `IN ({{p:x}})`; the regular placeholder expansion below
        // then turns the list (single or multi values) into a valid SQL IN list.
        sql = BareInParamRef.Replace(sql, match =>
            $"{match.Groups[1].Value} ({match.Groups[2].Value}{match.Groups[3].Value}{match.Groups[2].Value})");

        // People naturally write 公司='{{p:公司}}'; the placeholder already produces a quoted
        // literal, so drop the extra quotes instead of emitting ''value''.
        sql = QuotedParamRef.Replace(sql, match =>
        {
            var key = match.Groups[1].Value.Trim();
            if (parameters is null || !parameters.TryGetValue(key, out var proposed))
                throw new InvalidOperationException($"SQL 中使用的模板参数未提供：{key}");
            string? declared = null;
            if (types is not null) types.TryGetValue(key, out declared);
            return Literal(key, proposed, declared);
        });

        return ParamRef.Replace(sql, match =>
        {
            var key = match.Groups[1].Value.Trim();
            if (parameters is null || !parameters.TryGetValue(key, out var value))
                throw new InvalidOperationException($"SQL 中使用的模板参数未提供：{key}");

            string? type = null;
            if (types is not null) types.TryGetValue(key, out type);
            return Literal(key, value, type);
        });
    }
}
