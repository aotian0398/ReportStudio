using System.Text.Json.Serialization;

namespace ReportStudio.Models;

/// <summary>
/// A reusable presentation layout for a data table: multi-row headers, merged cells,
/// grouped detail rows with vertical merges, subtotals, totals and footers.
/// Data stays in <see cref="TableDefinition"/>; this definition only describes how it is drawn.
/// </summary>
public sealed class ReportTableLayout : IDefinition
{
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Project { get; set; } = ProjectDefaults.DefaultName;
    public string? Folder { get; set; }
    public string? Description { get; set; }

    /// <summary>Data table definition (id or name) supplying columns and rows.</summary>
    public string? TableId { get; set; }

    public List<TableLayoutColumn> Columns { get; set; } = new();
    public List<TableLayoutRow> Rows { get; set; } = new();

    public int Version { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.Now;
}

public sealed class TableLayoutColumn
{
    public string Id { get; set; } = "";
    public int? Width { get; set; }
}

public sealed class TableLayoutRow
{
    public string Id { get; set; } = "";
    /// <summary>header | detail | subtotal | summary | footer</summary>
    public string Kind { get; set; } = "detail";
    /// <summary>For subtotal rows: group data rows by this field.</summary>
    public string? GroupBy { get; set; }
    /// <summary>Headers marked repeat-on-page are kept with each page (reserved for paged renderers).</summary>
    public bool RepeatOnPage { get; set; } = true;
    public double? Height { get; set; }
    public List<TableLayoutCell> Cells { get; set; } = new();
}

public sealed class TableLayoutCell
{
    public int Col { get; set; }
    public int ColSpan { get; set; } = 1;
    public int RowSpan { get; set; } = 1;

    /// <summary>text | field | aggregate</summary>
    public string Kind { get; set; } = "text";
    public string? Text { get; set; }
    public string? Field { get; set; }
    /// <summary>sum | count | countDistinct | avg | min | max</summary>
    public string? Agg { get; set; }
    public string? Format { get; set; }

    public string? Align { get; set; } = "left";
    public string? VerticalAlign { get; set; } = "middle";
    public string? BackgroundColor { get; set; }
    public string? Color { get; set; }
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public double? FontSize { get; set; }

    /// <summary>Detail rows: merge consecutive equal values of this field vertically.</summary>
    public string? RowSpanGroup { get; set; }
}

/// <summary>Resolved, render-ready grid produced by <c>ReportTableLayoutEngine</c>.</summary>
public sealed class TableLayoutResolved
{
    public List<TableLayoutResolvedColumn> Columns { get; set; } = new();
    public List<TableLayoutResolvedRow> Rows { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
}

public sealed class TableLayoutResolvedColumn
{
    public int Width { get; set; } = 120;
}

public sealed class TableLayoutResolvedRow
{
    /// <summary>header | detail | subtotal | summary | footer</summary>
    public string Kind { get; set; } = "detail";
    /// <summary>Header rows marked repeat-on-page (used by paged export adapters).</summary>
    public bool RepeatOnPage { get; set; } = true;
    public double? Height { get; set; }
    public List<TableLayoutResolvedCell> Cells { get; set; } = new();
}

public sealed class TableLayoutResolvedCell
{
    public int Col { get; set; }
    public int ColSpan { get; set; } = 1;
    public int RowSpan { get; set; } = 1;
    public string Text { get; set; } = "";
    public string? Align { get; set; }
    public string? VerticalAlign { get; set; }
    public string? BackgroundColor { get; set; }
    public string? Color { get; set; }
    public bool Bold { get; set; }
    public bool Italic { get; set; }
    public double? FontSize { get; set; }
}
