namespace ReportStudio.Security;

/// <summary>
/// Who is reading data right now. Set by the auth middleware for cookie sessions; a null role means
/// a system identity (API key, scheduled render) — role-scoped row security rules do not apply to it.
/// </summary>
public sealed class RowSecurityContext
{
    public string? UserId { get; set; }
    public string? Role { get; set; }

    public bool IsSystem => string.IsNullOrWhiteSpace(Role);
}

public static class RowSecurity
{
    /// <summary>True when <paramref name="roles"/> matches the caller (empty list = everyone).</summary>
    public static bool Applies(IReadOnlyList<string>? roles, string? role)
    {
        if (roles is null || roles.Count == 0) return true;
        if (string.IsNullOrWhiteSpace(role)) return false;
        return roles.Any(item => string.Equals((item ?? "").Trim(), role.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>The WHERE fragments of every rule that applies to the caller.</summary>
    public static List<string> Clauses(Models.DataSourceDefinition source, string? role)
    {
        var clauses = new List<string>();
        foreach (var rule in source.RowSecurity ?? new List<Models.RowSecurityRule>())
        {
            if (rule is null || string.IsNullOrWhiteSpace(rule.Clause)) continue;
            if (!Applies(rule.Roles, role)) continue;
            clauses.Add(rule.Clause.Trim());
        }
        return clauses;
    }

    /// <summary>
    /// Rejects fragments that could escape the WHERE: statement separators, comments and the usual
    /// write keywords. The fragment may only narrow the rows of a SELECT.
    /// </summary>
    public static string? ValidateClause(string? clause)
    {
        var text = (clause ?? "").Trim();
        if (text.Length == 0) return "条件不能为空";
        if (text.Length > 1000) return "条件过长（最多 1000 个字符）";
        if (text.Contains(';')) return "条件里不能出现分号";
        if (text.Contains("--") || text.Contains("/*")) return "条件里不能出现 SQL 注释";

        var lower = text.ToLowerInvariant();
        foreach (var keyword in new[] { " insert ", " update ", " delete ", " drop ", " alter ", " create ", " truncate ", " merge " })
        {
            if (lower.Contains(keyword)) return "条件里不能出现写操作关键字";
        }
        return null;
    }
}
