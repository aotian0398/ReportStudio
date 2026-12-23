using System.Globalization;
using ReportStudio.Models;

namespace ReportStudio.Data;

/// <summary>
/// A columnar, batch-oriented result set. Text columns are dictionary-encoded per batch and
/// numeric/date/bool columns use typed arrays, so large intermediate results avoid one boxed
/// object per cell. <see cref="TableData"/> remains the compatibility boundary for existing
/// renderers and exporters.
/// </summary>
public sealed class ColumnarTable
{
    public string Name { get; set; } = "";
    public List<ColumnInfo> Columns { get; set; } = new();
    public List<ColumnarBatch> Batches { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
    public int SummaryRowIndex { get; set; } = -1;
    public bool SummaryRowBold { get; set; }

    public int RowCount => Batches.Sum(batch => batch.RowCount);

    public IEnumerable<object?[]> EnumerateRows()
    {
        foreach (var batch in Batches)
        {
            for (var row = 0; row < batch.RowCount; row++)
            {
                var values = new object?[Columns.Count];
                for (var col = 0; col < Columns.Count && col < batch.Columns.Count; col++)
                    values[col] = batch.Columns[col].GetValue(row);
                yield return values;
            }
        }
    }

    /// <summary>Compatibility bridge for consumers that still require a <see cref="TableData"/>.</summary>
    public TableData ToTableData(int? maxRows = null)
    {
        var table = new TableData
        {
            Name = Name,
            Columns = Columns.Select(column => new ColumnInfo
            {
                Name = column.Name, Type = column.Type, Format = column.Format
            }).ToList(),
            Warnings = Warnings.ToList(),
            SummaryRowIndex = SummaryRowIndex,
            SummaryRowBold = SummaryRowBold
        };
        var remaining = maxRows ?? int.MaxValue;
        foreach (var batch in Batches)
        {
            for (var row = 0; row < batch.RowCount && remaining > 0; row++, remaining--)
            {
                var values = new object?[Columns.Count];
                for (var col = 0; col < Columns.Count && col < batch.Columns.Count; col++)
                    values[col] = batch.Columns[col].GetValue(row);
                table.Rows.Add(values);
            }
            if (remaining <= 0) break;
        }
        return table;
    }

    public static ColumnarTable FromTableData(TableData table, int batchSize = 65_536)
    {
        var builder = new ColumnarTableBuilder(table.Columns, batchSize);
        foreach (var row in table.Rows) builder.AddRow(row);
        var result = builder.Build(table.Name);
        // Preserve exact schema metadata from the source table (format etc.).
        result.Columns = table.Columns.Select(column => new ColumnInfo
        {
            Name = column.Name, Type = column.Type, Format = column.Format
        }).ToList();
        result.Warnings = table.Warnings.ToList();
        result.SummaryRowIndex = table.SummaryRowIndex;
        result.SummaryRowBold = table.SummaryRowBold;
        return result;
    }
}

public sealed class ColumnarBatch
{
    public int RowCount { get; set; }
    public List<ColumnarColumn> Columns { get; set; } = new();
}

public sealed class ColumnarColumn
{
    public string Name { get; set; } = "";
    public string Type { get; set; } = "Text";
    public string? Format { get; set; }

    /// <summary>Text columns: distinct values in this batch.</summary>
    public string[] Dictionary { get; set; } = Array.Empty<string>();
    /// <summary>Text columns: dictionary index per row; -1 means null.</summary>
    public int[] TextCodes { get; set; } = Array.Empty<int>();

    public double[] Numbers { get; set; } = Array.Empty<double>();
    public bool[] Flags { get; set; } = Array.Empty<bool>();
    public DateTime[] Dates { get; set; } = Array.Empty<DateTime>();
    public TimeSpan[] Times { get; set; } = Array.Empty<TimeSpan>();
    public bool[] HasValue { get; set; } = Array.Empty<bool>();

    public bool IsText => Type is not ("Number" or "Bool" or "Date" or "Timestamp" or "Time");

    public object? GetValue(int row)
    {
        if (IsText)
        {
            if (row < 0 || row >= TextCodes.Length) return null;
            var code = TextCodes[row];
            return code < 0 || code >= Dictionary.Length ? null : Dictionary[code];
        }
        if (row < 0 || row >= HasValue.Length || !HasValue[row]) return null;
        return Type switch
        {
            "Number" => Numbers[row],
            "Bool" => Flags[row],
            "Date" or "Timestamp" => Dates[row],
            "Time" => Times[row],
            _ => null
        };
    }
}

/// <summary>Builds a <see cref="ColumnarTable"/> incrementally, flushing bounded batches.</summary>
public sealed class ColumnarTableBuilder
{
    private readonly List<ColumnInfo> _columns;
    private readonly int _batchSize;
    private readonly List<ColumnAccumulator> _accumulators;
    private readonly List<ColumnarBatch> _batches = new();
    private int _rows;

    public ColumnarTableBuilder(IEnumerable<ColumnInfo> columns, int batchSize = 65_536)
    {
        _columns = columns.Select(column => new ColumnInfo
        {
            Name = column.Name, Type = column.Type, Format = column.Format
        }).ToList();
        _batchSize = Math.Clamp(batchSize, 256, 1_000_000);
        _accumulators = _columns.Select(column => new ColumnAccumulator(column.Type)).ToList();
    }

    public int BatchSize => _batchSize;
    public int RowCount => _batches.Sum(batch => batch.RowCount) + _rows;

    public void AddRow(IReadOnlyList<object?>? row)
    {
        for (var i = 0; i < _accumulators.Count; i++)
        {
            var value = row is not null && i < row.Count ? row[i] : null;
            _accumulators[i].Add(value);
        }
        _rows++;
        if (_rows >= _batchSize) Flush();
    }

    public ColumnarTable Build(string name = "")
    {
        Flush();
        return new ColumnarTable
        {
            Name = name,
            Columns = _columns.Select(column => new ColumnInfo
            {
                Name = column.Name, Type = column.Type, Format = column.Format
            }).ToList(),
            Batches = _batches
        };
    }

    private void Flush()
    {
        if (_rows == 0) return;
        var batch = new ColumnarBatch { RowCount = _rows };
        for (var i = 0; i < _columns.Count; i++)
            batch.Columns.Add(_accumulators[i].ToColumn(_columns[i].Name, _columns[i].Type, _columns[i].Format));
        _batches.Add(batch);
        foreach (var accumulator in _accumulators) accumulator.Clear();
        _rows = 0;
    }
}

internal sealed class ColumnAccumulator
{
    private readonly string _type;
    private readonly bool _text;
    private readonly Dictionary<string, int> _dictionary = new(StringComparer.Ordinal);
    private readonly List<string> _dictionaryValues = new();
    private readonly List<int> _codes = new();
    private readonly List<double> _numbers = new();
    private readonly List<bool> _flags = new();
    private readonly List<DateTime> _dates = new();
    private readonly List<TimeSpan> _times = new();
    private readonly List<bool> _hasValue = new();

    public ColumnAccumulator(string type)
    {
        _type = type;
        _text = type is not ("Number" or "Bool" or "Date" or "Timestamp" or "Time");
    }

    public void Add(object? value)
    {
        if (_text)
        {
            if (value is null)
            {
                _codes.Add(-1);
                return;
            }
            var text = value as string ?? Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
            if (!_dictionary.TryGetValue(text, out var code))
            {
                code = _dictionaryValues.Count;
                _dictionary[text] = code;
                _dictionaryValues.Add(text);
            }
            _codes.Add(code);
            return;
        }

        var converted = ConvertValue(value, _type);
        _hasValue.Add(converted is not null);
        switch (_type)
        {
            case "Number":
                _numbers.Add(converted is null ? 0d : Convert.ToDouble(converted, CultureInfo.InvariantCulture));
                break;
            case "Bool":
                _flags.Add(converted is not null && Convert.ToBoolean(converted, CultureInfo.InvariantCulture));
                break;
            case "Date":
            case "Timestamp":
                _dates.Add(converted is null ? default : Convert.ToDateTime(converted, CultureInfo.InvariantCulture));
                break;
            case "Time":
                _times.Add(converted is null ? default : converted is TimeSpan span
                    ? span
                    : TimeSpan.Parse(Convert.ToString(converted, CultureInfo.InvariantCulture) ?? "0:0:0",
                        CultureInfo.InvariantCulture));
                break;
        }
    }

    public ColumnarColumn ToColumn(string name, string type, string? format)
    {
        var column = new ColumnarColumn { Name = name, Type = type, Format = format };
        if (_text)
        {
            column.Dictionary = _dictionaryValues.ToArray();
            column.TextCodes = _codes.ToArray();
        }
        else
        {
            column.HasValue = _hasValue.ToArray();
            switch (_type)
            {
                case "Number": column.Numbers = _numbers.ToArray(); break;
                case "Bool": column.Flags = _flags.ToArray(); break;
                case "Date":
                case "Timestamp": column.Dates = _dates.ToArray(); break;
                case "Time": column.Times = _times.ToArray(); break;
            }
        }
        return column;
    }

    public void Clear()
    {
        _dictionary.Clear();
        _dictionaryValues.Clear();
        _codes.Clear();
        _numbers.Clear();
        _flags.Clear();
        _dates.Clear();
        _times.Clear();
        _hasValue.Clear();
    }

    private static object? ConvertValue(object? value, string type)
    {
        if (value is null || value is DBNull) return null;
        try
        {
            switch (type)
            {
                case "Number":
                    if (value is double d) return d;
                    if (value is int i) return (double)i;
                    if (value is long l) return (double)l;
                    if (value is decimal m) return (double)m;
                    if (value is float f) return (double)f;
                    return double.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
                        NumberStyles.Any, CultureInfo.InvariantCulture, out var parsed)
                        ? parsed
                        : null;
                case "Bool":
                    if (value is bool flag) return flag;
                    var boolText = Convert.ToString(value, CultureInfo.InvariantCulture)?.Trim().ToLowerInvariant();
                    return boolText switch
                    {
                        "true" or "1" or "y" or "yes" or "是" => true,
                        "false" or "0" or "n" or "no" or "否" => false,
                        _ => null
                    };
                case "Date":
                case "Timestamp":
                    if (value is DateTime dt) return dt;
                    if (value is DateOnly dateOnly) return dateOnly.ToDateTime(TimeOnly.MinValue);
                    if (value is DateTimeOffset dto) return dto.DateTime;
                    return DateTime.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
                        CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsedDate)
                        ? parsedDate
                        : null;
                case "Time":
                    if (value is TimeSpan span) return span;
                    if (value is TimeOnly timeOnly) return timeOnly.ToTimeSpan();
                    if (value is DateTime moment) return moment.TimeOfDay;
                    return TimeSpan.TryParse(Convert.ToString(value, CultureInfo.InvariantCulture),
                        CultureInfo.InvariantCulture, out var parsedTime)
                        ? parsedTime
                        : null;
                default:
                    return value;
            }
        }
        catch
        {
            return null;
        }
    }
}
