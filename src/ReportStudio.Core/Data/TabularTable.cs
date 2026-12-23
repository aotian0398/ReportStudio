using ReportStudio.Models;

namespace ReportStudio.Data;

/// <summary>
/// Lightweight read-only view over either a row-based <see cref="TableData"/> or a
/// <see cref="ColumnarTable"/>. Renderers, layout resolution and snapshot capture consume
/// this view so columnar results do not need to be converted back into row arrays first.
/// </summary>
public sealed class TabularTable
{
    private readonly TableData? _rows;
    private readonly ColumnarTable? _columnar;
    private readonly int[]? _batchStarts;
    private readonly List<ColumnInfo> _columns;
    private readonly List<string> _warnings;

    private TabularTable(TableData table)
    {
        _rows = table;
        _columns = table.Columns;
        _warnings = table.Warnings;
        Name = table.Name;
        RowCount = table.Rows.Count;
        SummaryRowIndex = table.SummaryRowIndex;
        SummaryRowBold = table.SummaryRowBold;
    }

    private TabularTable(ColumnarTable table)
    {
        _columnar = table;
        _columns = table.Columns;
        _warnings = table.Warnings;
        Name = table.Name;
        RowCount = table.RowCount;
        SummaryRowIndex = table.SummaryRowIndex;
        SummaryRowBold = table.SummaryRowBold;
        _batchStarts = new int[table.Batches.Count];
        var offset = 0;
        for (var i = 0; i < table.Batches.Count; i++)
        {
            _batchStarts[i] = offset;
            offset += table.Batches[i].RowCount;
        }
    }

    public string Name { get; }
    public IReadOnlyList<ColumnInfo> Columns => _columns;
    public IReadOnlyList<string> Warnings => _warnings;
    public int RowCount { get; }
    public int SummaryRowIndex { get; }
    public bool SummaryRowBold { get; }

    public int IndexOf(string field) =>
        _columns.FindIndex(column => string.Equals(column.Name, field?.Trim(), StringComparison.OrdinalIgnoreCase));

    public object? GetValue(int row, int column)
    {
        if (row < 0 || column < 0) return null;
        if (_rows is not null)
        {
            if (row >= _rows.Rows.Count) return null;
            var values = _rows.Rows[row];
            return column < values.Length ? values[column] : null;
        }
        if (_columnar is null || _batchStarts is null || row >= RowCount) return null;
        var batchIndex = 0;
        for (var i = _batchStarts.Length - 1; i >= 0; i--)
        {
            if (row < _batchStarts[i]) continue;
            batchIndex = i;
            break;
        }
        var batch = _columnar.Batches[batchIndex];
        var localRow = row - _batchStarts[batchIndex];
        if (localRow < 0 || localRow >= batch.RowCount) return null;
        return column < batch.Columns.Count ? batch.Columns[column].GetValue(localRow) : null;
    }

    public object?[] GetRow(int row)
    {
        if (_rows is not null)
            return row >= 0 && row < _rows.Rows.Count ? _rows.Rows[row] : Array.Empty<object?>();
        var values = new object?[_columns.Count];
        for (var c = 0; c < values.Length; c++) values[c] = GetValue(row, c);
        return values;
    }

    public IEnumerable<object?[]> EnumerateRows()
    {
        if (_rows is not null) return _rows.Rows;
        return _columnar!.EnumerateRows();
    }

    public TableData ToTableData()
    {
        if (_rows is not null) return _rows;
        return _columnar!.ToTableData();
    }

    /// <summary>Builds a row-backed view for ad-hoc filtered rows (e.g. dashboard cross-filtering).</summary>
    public static TabularTable FromRows(string name, IEnumerable<ColumnInfo> columns,
        IEnumerable<object?[]> rows, IEnumerable<string>? warnings = null)
    {
        var table = new TableData { Name = name };
        table.Columns.AddRange(columns.Select(column => new ColumnInfo
        {
            Name = column.Name, Type = column.Type, Format = column.Format
        }));
        table.Rows.AddRange(rows);
        if (warnings is not null) table.Warnings.AddRange(warnings);
        return new TabularTable(table);
    }

    public static implicit operator TabularTable(TableData table) => new(table);
    public static implicit operator TabularTable(ColumnarTable table) => new(table);
}
