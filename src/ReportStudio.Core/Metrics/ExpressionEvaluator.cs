using System.Globalization;

namespace ReportStudio.Metrics;

/// <summary>Tiny expression evaluator for derived metrics. Supports numbers, [id], + - * / %, functions, strings and if/compare helpers.</summary>
public sealed class ExpressionEvaluator
{
    private readonly string _text;
    private readonly Func<string, double> _lookup;
    private int _pos;

    private ExpressionEvaluator(string text, Func<string, double> lookup)
    {
        _text = text;
        _lookup = lookup;
    }

    public static object Evaluate(string expression, Func<string, double> lookup)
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

    private static double ToNum(object v) => v switch
    {
        double d => d,
        int i => i,
        long l => l,
        string s when double.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out var dv) => dv,
        _ => throw new FormatException($"期望数值，但得到：{v}")
    };

    private static string ToStr(object v) => v switch
    {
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
