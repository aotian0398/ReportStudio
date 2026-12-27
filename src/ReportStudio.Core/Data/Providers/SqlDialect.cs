namespace ReportStudio.Data.Providers;

/// <summary>How a <c>LIKE</c> pattern is anchored.</summary>
public enum LikeMode
{
    Contains,
    NotContains,
    StartsWith
}

/// <summary>
/// The SQL syntax differences that matter to the datasource layer: identifier quoting, row
/// limiting and the catalog query used to list tables. Adding a database means adding a dialect,
/// not editing the reader.
/// </summary>
public interface ISqlDialect
{
    /// <summary>Stable id, e.g. <c>postgres</c>.</summary>
    string Id { get; }

    /// <summary>Quotes one identifier (column, alias) for this database.</summary>
    string QuoteIdentifier(string name);

    /// <summary>Quotes a table reference, optionally schema-qualified (<c>dbo.sales</c>).</summary>
    string QuoteTable(string table);

    /// <summary>Wraps a query so it returns at most <paramref name="limit"/> rows.</summary>
    string ApplyLimit(string sql, int limit);

    /// <summary>Query returning the table/view names of the default schema as one text column.</summary>
    string ListTablesSql { get; }

    /// <summary>
    /// Case-insensitive LIKE expression over a text column, or <c>null</c> when this dialect has no
    /// portable way to express it (the filter then stays in the in-memory pass).
    /// </summary>
    string? LikeExpression(string quotedColumn, string value, LikeMode mode);

    /// <summary>Target type for casting a value to text in pushed-down SQL (e.g. VARCHAR / CHAR / String).</summary>
    string TextType => "VARCHAR";

    /// <summary>Target type for casting a value to floating point in pushed-down SQL (DOUBLE / FLOAT / …).</summary>
    string DoubleType => "DOUBLE";

    /// <summary>Separator between a derived table and its alias: <c>" AS "</c>, or <c>" "</c> on Oracle.</summary>
    string TableAliasSeparator => " AS ";
}

/// <summary>
/// ANSI-style dialect: double-quoted identifiers, <c>LIMIT</c>, <c>LOWER(x) LIKE LOWER(y)</c>.
/// PostgreSQL and SQLite share it; databases that differ (MySQL backticks, SQL Server TOP) override.
/// </summary>
public class AnsiSqlDialect : ISqlDialect
{
    public AnsiSqlDialect(string id) => Id = id;

    public string Id { get; }

    public virtual string TextType => "VARCHAR";
    public virtual string DoubleType => "DOUBLE";
    public virtual string TableAliasSeparator => " AS ";

    public virtual string QuoteIdentifier(string name) =>
        "\"" + (name ?? "").Replace("\"", "\"\"") + "\"";

    public virtual string QuoteTable(string table)
    {
        var parts = (table ?? "").Split('.',
            StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || parts.Length > 2 || parts.Any(part => !IsPlainIdentifier(part)))
            throw new InvalidOperationException(
                $"表名「{table}」包含不支持的字符，请只填写表名（可带 schema），或改用查询 SQL。");
        return string.Join(".", parts.Select(QuoteIdentifier));
    }

    public virtual string ApplyLimit(string sql, int limit) =>
        $"SELECT * FROM ({sql}){TableAliasSeparator}__rs_limited LIMIT {limit}";

    public virtual string ListTablesSql =>
        "SELECT table_name FROM information_schema.tables " +
        "WHERE table_schema = current_schema() AND table_type IN ('BASE TABLE','VIEW') ORDER BY table_name";

    public virtual string? LikeExpression(string quotedColumn, string value, LikeMode mode) => mode switch
    {
        LikeMode.Contains => $"LOWER({quotedColumn}) LIKE LOWER('%{value}%')",
        LikeMode.NotContains => $"LOWER({quotedColumn}) NOT LIKE LOWER('%{value}%')",
        _ => $"LOWER({quotedColumn}) LIKE LOWER('{value}%')"
    };

    /// <summary>Unquoted identifiers only — blocks injection through the table name.</summary>
    protected static bool IsPlainIdentifier(string part)
    {
        if (string.IsNullOrEmpty(part) || part.Length > 128) return false;
        if (!char.IsLetter(part[0]) && part[0] != '_') return false;
        return part.All(ch => char.IsLetterOrDigit(ch) || ch is '_' or '$');
    }
}

/// <summary>MySQL / MariaDB: backtick identifiers. MySQL-protocol databases reuse it with their own id.</summary>
public class MySqlDialect : AnsiSqlDialect
{
    public MySqlDialect() : this("mysql")
    {
    }

    protected MySqlDialect(string id) : base(id)
    {
    }

    public override string TextType => "CHAR";

    public override string QuoteIdentifier(string name) =>
        "`" + (name ?? "").Replace("`", "``") + "`";

    public override string ListTablesSql => "SHOW TABLES";
}

/// <summary>SQLite: file-backed, <c>sqlite_master</c> catalog.</summary>
public sealed class SqliteDialect : AnsiSqlDialect
{
    public SqliteDialect() : base("sqlite")
    {
    }

    public override string ListTablesSql =>
        "SELECT name FROM sqlite_master WHERE type IN ('table','view') AND name NOT LIKE 'sqlite_%' ORDER BY name";
}
