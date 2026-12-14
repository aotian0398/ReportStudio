using System.Globalization;

namespace ReportStudio.Metrics;

/// <summary>Tiny expression evaluator for derived metrics. Supports numbers, [id], + - * / %, functions, strings and if/compare helpers.</summary>
public sealed class ExpressionEvaluator
{
    private readonly string _text;
    private readonly Func<string, object?> _lookup;
    private int _pos;

    private ExpressionEvaluator(string text, Func<string, object?> lookup)
    {
        _text = text;
        _lookup = lookup;
    }

    /// <summary>
    /// Evaluates an expression. The lookup may return a number or text — text is what the string /
    /// date helpers consume (dates travel as ISO text), arithmetic on it raises a clear error.
    /// </summary>
    public static object Evaluate(string expression, Func<string, object?> lookup)
    {
        var parser = new ExpressionEvaluator(expression, lookup);
        var value = parser.ParseExpr();
        parser.SkipWs();
        if (parser._pos < parser._text.Length)
            throw new FormatException($"表达式在位置 {parser._pos + 1} 处无法解析：{expression}");
        return value;
    }

    /// <summary>Extracts [metricId] references from an expression.</summary>
    public static IEnumerable<string> References(string expression)
    {
        var i = 0;
        while (i < expression.Length)
        {
            if (expression[i] == '[')
            {
                var end = expression.IndexOf(']', i + 1);
                if (end < 0) yield break;
                var inner = expression.Substring(i + 1, end - i - 1).Trim();
                if (!string.IsNullOrEmpty(inner)) yield return inner;
                i = end + 1;
            }
            else i++;
        }
    }

    private object ParseExpr()
    {
        var value = ParseTerm();
        while (true)
        {
            SkipWs();
            if (Match('+'))
            {
                var right = ParseTerm();
                if (value is string || right is string)
                    value = ToStr(value) + ToStr(right);
                else
                    value = ToNum(value) + ToNum(right);
            }
            else if (Match('-'))
            {
                value = ToNum(value) - ToNum(ParseTerm());
            }
            else return value;
        }
    }

    private object ParseTerm()
    {
        var value = ParseUnary();
        while (true)
        {
            SkipWs();
            if (Match('*')) value = ToNum(value) * ToNum(ParseUnary());
            else if (Match('/'))
            {
                var d = ToNum(ParseUnary());
                if (Math.Abs(d) < 1e-12) throw new DivideByZeroException("度量值表达式除数为0。");
                value = ToNum(value) / d;
            }
            else if (Match('%'))
            {
                var d = ToNum(ParseUnary());
                if (Math.Abs(d) < 1e-12) throw new DivideByZeroException("度量值表达式取模为0。");
                value = ToNum(value) % d;
            }
            else return value;
        }
    }

    private static double ToNum(object? v) => v switch
    {
        null => 0d,          // a missing cell behaves like 0, matching the historical behaviour
        double d => d,
        int i => i,
        long l => l,
        string s when double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var dv) => dv,
        _ => throw new FormatException($"期望数值，但得到：{v}")
    };

    private static string ToStr(object? v) => v switch
    {
        null => "",
        string s => s,
        double d => d.ToString(CultureInfo.InvariantCulture),
        _ => v?.ToString() ?? ""
    };

    private object ParseUnary()
    {
        SkipWs();
        if (Match('+')) return ParseUnary();
        if (Match('-')) return -ToNum(ParseUnary());
        return ParsePrimary();
    }

    private object ParsePrimary()
    {
        SkipWs();
        if (_pos >= _text.Length) throw new FormatException("表达式不完整。");
        // string literal
        if (_text[_pos] == '"' || _text[_pos] == '\'')
        {
            var quote = _text[_pos++];
            var start = _pos;
            var sb = new System.Text.StringBuilder();
            while (_pos < _text.Length)
            {
                if (_text[_pos] == '\\' && _pos + 1 < _text.Length)
                {
                    sb.Append(_text[_pos + 1]);
                    _pos += 2;
                    continue;
                }
                if (_text[_pos] == quote) { _pos++; break; }
                sb.Append(_text[_pos++]);
            }
            return sb.ToString();
        }
        if (Match('('))
        {
            var v = ParseExpr();
            SkipWs();
            if (!Match(')')) throw new FormatException("缺少右括号。");
            return v;
        }

        if (Match('['))
        {
            var start = _pos;
            while (_pos < _text.Length && _text[_pos] != ']') _pos++;
            if (_pos >= _text.Length) throw new FormatException("度量值引用缺少 ]。");
            var id = _text[start.._pos].Trim();
            _pos++;
            return _lookup(id);
        }

        if (char.IsDigit(_text[_pos]) || _text[_pos] == '.')
            return ParseNumber();

        var name = ParseName();
        if (string.IsNullOrEmpty(name)) throw new FormatException($"位置 {_pos + 1} 处缺少操作数。");

        SkipWs();
        if (Match('('))
        {
            var args = new List<object>();
            SkipWs();
            if (!Match(')'))
            {
                do { args.Add(ParseExpr()); SkipWs(); } while (Match(','));
                SkipWs();
                if (!Match(')')) throw new FormatException("函数参数缺少右括号。");
            }
            return Call(name, args);
        }
        // bare name: try to lookup as metric id
        return _lookup(name);
    }

    private double ParseNumber()
    {
        var start = _pos;
        while (_pos < _text.Length && (char.IsDigit(_text[_pos]) || _text[_pos] == '.')) _pos++;
        return double.Parse(_text[start.._pos], CultureInfo.InvariantCulture);
    }

    private string ParseName()
    {
        var start = _pos;
        while (_pos < _text.Length &&
               (char.IsLetterOrDigit(_text[_pos]) || _text[_pos] == '_' || _text[_pos] == '.' || _text[_pos] > 127))
            _pos++;
        return _text[start.._pos];
    }

    private static object Call(string name, List<object> args)
    {
        var lower = name.ToLowerInvariant();
        return lower switch
        {
            "abs" => Math.Abs(ToNum(One(name, args))),
            "round" => RoundTo(args),
            "floor" => Math.Floor(ToNum(One(name, args))),
            "ceil" or "ceiling" => Math.Ceiling(ToNum(One(name, args))),
            "sqrt" => Math.Sqrt(ToNum(One(name, args))),
            "min" => args.Select(ToNum).Min(),
            "max" => args.Select(ToNum).Max(),
            "neg" or "negative" => -ToNum(One(name, args)),
            "if" => IfCall(args),
            "ifnull" => args.Count >= 2 ? (Math.Abs(ToNum(args[0])) > 1e-12 ? args[0] : args[1]) : throw new FormatException("函数 ifnull 需要 2 个参数。"),
            "gt" => ToNum(args[0]) > ToNum(args[1]) ? 1.0 : 0.0,
            "lt" => ToNum(args[0]) < ToNum(args[1]) ? 1.0 : 0.0,
            "gte" or "ge" => ToNum(args[0]) >= ToNum(args[1]) ? 1.0 : 0.0,
            "lte" or "le" => ToNum(args[0]) <= ToNum(args[1]) ? 1.0 : 0.0,
            "eq" => Math.Abs(ToNum(args[0]) - ToNum(args[1])) < 1e-12 ? 1.0 : 0.0,
            "neq" or "ne" => Math.Abs(ToNum(args[0]) - ToNum(args[1])) >= 1e-12 ? 1.0 : 0.0,
            "concat" => string.Concat(args.Select(ToStr)),
            // ---- 字符串 ----
            "len" or "length" => (double)ToStr(One(name, args)).Length,
            "trim" => ToStr(One(name, args)).Trim(),
            "lower" => ToStr(One(name, args)).ToLowerInvariant(),
            "upper" => ToStr(One(name, args)).ToUpperInvariant(),
            "left" => LeftOrRight(args, fromLeft: true),
            "right" => LeftOrRight(args, fromLeft: false),
            "replace" => ReplaceCall(args),
            "substring" or "substr" => SubstringCall(args),
            "split_part" => SplitPartCall(args),
            "strpos" => StrPosCall(args),
            "starts_with" => StartsWithCall(args),
            // ---- 日期 ----
            "today" => DateText(DateTime.Today),
            "now" => DateText(DateTime.Now),
            "year" => (double)ToDate(One(name, args)).Year,
            "month" => (double)ToDate(One(name, args)).Month,
            "day" => (double)ToDate(One(name, args)).Day,
            "last_day" => DateText(LastDay(ToDate(One(name, args)))),
            "date_trunc" => DateText(Truncate(ToDate(Arg(name, args, 1)), Unit(Arg(name, args, 0)))),
            "date_add" => DateText(AddUnits(ToDate(Arg(name, args, 0)), Arg(name, args, 1), Unit(Arg(name, args, 2)), 1)),
            "date_sub" => DateText(AddUnits(ToDate(Arg(name, args, 0)), Arg(name, args, 1), Unit(Arg(name, args, 2)), -1)),
            "date_diff" => DateDiff(Arg(name, args, 0), Arg(name, args, 1), Unit(Arg(name, args, 2))),
            // ---- 空值 ----
            "coalesce" => Coalesce(args),
            "isnull" => IsNull(One(name, args)),
            _ => throw new FormatException($"未知函数：{name}")
        };
    }

    private static object IfCall(List<object> args)
    {
        if (args.Count != 3) throw new FormatException("函数 if 需要 3 个参数 (cond, then, else)。");
        var cond = args[0];
        bool isTrue = cond switch
        {
            double d => Math.Abs(d) > 1e-12,
            string s => !string.IsNullOrEmpty(s),
            _ => false
        };
        return isTrue ? args[1] : args[2];
    }

    private static object One(string name, List<object> args) =>
        args.Count == 1 ? args[0] : throw new FormatException($"函数 {name} 需要 1 个参数。");

    // ------------------------------------------------------------ 字符串函数

    private static object LeftOrRight(List<object> args, bool fromLeft)
    {
        var name = fromLeft ? "left" : "right";
        if (args.Count != 2) throw new FormatException($"函数 {name} 需要 2 个参数 (文本, 字符数)。");
        var text = ToStr(args[0]);
        var count = (int)ToNum(args[1]);
        if (count <= 0) return "";
        if (count >= text.Length) return text;
        return fromLeft ? text[..count] : text[^count..];
    }

    private static object ReplaceCall(List<object> args)
    {
        if (args.Count != 3) throw new FormatException("函数 replace 需要 3 个参数 (文本, 原文, 替换为)。");
        var target = ToStr(args[1]);
        var replacement = ToStr(args[2]);
        if (target.Length == 0) return ToStr(args[0]);
        return ToStr(args[0]).Replace(target, replacement, StringComparison.Ordinal);
    }

    /// <summary>SUBSTRING(text, start, length) — 1-based start, like SQL / Lightdash.</summary>
    private static object SubstringCall(List<object> args)
    {
        if (args.Count is not (2 or 3))
            throw new FormatException("函数 substring 需要 2 或 3 个参数 (文本, 起始位置, 长度)。");

        var text = ToStr(args[0]);
        var start = (int)ToNum(args[1]);
        if (start <= 0) start = 1;                    // 1-based; 0 / negative clamps to the first char
        if (start > text.Length) return "";
        var index = start - 1;
        var length = args.Count == 3 ? (int)ToNum(args[2]) : text.Length - index;
        if (length <= 0) return "";
        return index + length >= text.Length ? text[index..] : text.Substring(index, length);
    }

    /// <summary>SPLIT_PART(text, delimiter, n) — 1-based, empty when out of range.</summary>
    private static object SplitPartCall(List<object> args)
    {
        if (args.Count != 3) throw new FormatException("函数 split_part 需要 3 个参数 (文本, 分隔符, 序号)。");
        var text = ToStr(args[0]);
        var delimiter = ToStr(args[1]);
        var index = (int)ToNum(args[2]);
        if (delimiter.Length == 0 || index <= 0) return "";
        var parts = text.Split(delimiter, StringSplitOptions.None);
        return index <= parts.Length ? parts[index - 1] : "";
    }

    /// <summary>STRPOS(text, substring) — 1-based position, 0 when not found.</summary>
    private static object StrPosCall(List<object> args)
    {
        if (args.Count != 2) throw new FormatException("函数 strpos 需要 2 个参数 (文本, 子串)。");
        var index = ToStr(args[0]).IndexOf(ToStr(args[1]), StringComparison.Ordinal);
        return (double)(index < 0 ? 0 : index + 1);
    }

    private static object StartsWithCall(List<object> args)
    {
        if (args.Count != 2) throw new FormatException("函数 starts_with 需要 2 个参数 (文本, 前缀)。");
        return ToStr(args[0]).StartsWith(ToStr(args[1]), StringComparison.Ordinal) ? 1.0 : 0.0;
    }

    // ------------------------------------------------------------ 日期函数

    private static readonly string[] Units =
        { "second", "minute", "hour", "day", "week", "month", "quarter", "year" };

    private static string Unit(object value)
    {
        var unit = ToStr(value).Trim().ToLowerInvariant();
        if (unit.EndsWith('s') && unit.Length > 1) unit = unit[..^1];
        unit = unit switch
        {
            "d" => "day",
            "w" => "week",
            "m" => "month",
            "q" => "quarter",
            "y" => "year",
            _ => unit
        };
        return Units.Contains(unit)
            ? unit
            : throw new FormatException($"未知的时间单位：{ToStr(value)}（可用 day / week / month / quarter / year）。");
    }

    /// <summary>Accepts DateTime, ISO / slash text and <c>yyyy年M月d日</c>.</summary>
    private static DateTime ToDate(object value)
    {
        if (value is DateTime date) return date;
        if (value is double number) return DateTime.FromOADate(number);   // Excel / OLE automation date

        var text = ToStr(value).Trim();
        if (text.Length == 0) throw new FormatException("日期函数收到空值。");
        if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out var parsed)) return parsed;
        if (DateTime.TryParse(text, CultureInfo.CurrentCulture, DateTimeStyles.None, out parsed)) return parsed;
        throw new FormatException($"无法把「{text}」解析为日期。");
    }

    private static string DateText(DateTime value) =>
        value.TimeOfDay == TimeSpan.Zero
            ? value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : value.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private static DateTime LastDay(DateTime value) =>
        new(value.Year, value.Month, DateTime.DaysInMonth(value.Year, value.Month));

    private static DateTime Truncate(DateTime value, string unit) => unit switch
    {
        "year" => new DateTime(value.Year, 1, 1),
        "quarter" => new DateTime(value.Year, (value.Month - 1) / 3 * 3 + 1, 1),
        "month" => new DateTime(value.Year, value.Month, 1),
        // Monday-based week, matching the report period convention.
        "week" => value.Date.AddDays(-(((int)value.DayOfWeek + 6) % 7)),
        "day" => value.Date,
        "hour" => new DateTime(value.Year, value.Month, value.Day, value.Hour, 0, 0),
        "minute" => new DateTime(value.Year, value.Month, value.Day, value.Hour, value.Minute, 0),
        _ => new DateTime(value.Year, value.Month, value.Day, value.Hour, value.Minute, value.Second)
    };

    private static DateTime AddUnits(DateTime value, object amount, string unit, int sign)
    {
        var count = ToNum(amount) * sign;
        return unit switch
        {
            "year" => value.AddYears((int)count),
            "quarter" => value.AddMonths((int)count * 3),
            "month" => value.AddMonths((int)count),
            "week" => value.AddDays((int)count * 7),
            "day" => value.AddDays((int)count),
            "hour" => value.AddHours(count),
            "minute" => value.AddMinutes(count),
            _ => value.AddSeconds(count)
        };
    }

    /// <summary>Whole calendar units between two dates; positive when <paramref name="later"/> is later.</summary>
    private static double DateDiff(object from, object to, string unit)
    {
        var a = Truncate(ToDate(from), unit);
        var b = Truncate(ToDate(to), unit);
        return unit switch
        {
            "year" => b.Year - a.Year,
            "quarter" => (b.Year * 4 + (b.Month - 1) / 3) - (a.Year * 4 + (a.Month - 1) / 3),
            "month" => (b.Year * 12 + b.Month) - (a.Year * 12 + a.Month),
            "week" => (b - a).Days / 7,
            "day" => (b - a).Days,
            "hour" => (b - a).TotalHours,
            "minute" => (b - a).TotalMinutes,
            _ => (b - a).TotalSeconds
        };
    }

    // ------------------------------------------------------------ 空值

    private static object Coalesce(List<object> args)
    {
        if (args.Count == 0) throw new FormatException("函数 coalesce 需要至少 1 个参数。");
        foreach (var value in args)
        {
            if (value is null) continue;
            if (value is string text && text.Length == 0) continue;
            return value;
        }
        return "";
    }

    private static object IsNull(object value) =>
        value is null || (value is string text && text.Length == 0) ? 1.0 : 0.0;

    private static object Arg(string name, List<object> args, int index) =>
        index < args.Count
            ? args[index]
            : throw new FormatException($"函数 {name} 的参数不足（需要第 {index + 1} 个参数）。");

    private static double RoundTo(List<object> args)
    {
        if (args.Count == 0) throw new FormatException("函数 round 需要至少 1 个参数。");
        var digits = args.Count > 1 ? (int)ToNum(args[1]) : 0;
        return Math.Round(ToNum(args[0]), digits, MidpointRounding.AwayFromZero);
    }

    private bool Match(char ch)
    {
        if (_pos < _text.Length && _text[_pos] == ch) { _pos++; return true; }
        return false;
    }

    private void SkipWs()
    {
        while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos])) _pos++;
    }
}
