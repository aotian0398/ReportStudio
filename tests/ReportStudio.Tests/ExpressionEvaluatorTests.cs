using ReportStudio.Metrics;
using Xunit;

namespace ReportStudio.Tests;

public class ExpressionEvaluatorTests
{
    private static double Eval(string expression, params (string Id, double Value)[] refs)
    {
        var lookup = refs.ToDictionary(r => r.Id, r => r.Value, StringComparer.OrdinalIgnoreCase);
        var result = ExpressionEvaluator.Evaluate(expression, id =>
            lookup.TryGetValue(id, out var value) ? value : throw new KeyNotFoundException(id));
        return Convert.ToDouble(result, System.Globalization.CultureInfo.InvariantCulture);
    }

    [Theory]
    [InlineData("1 + 2 * 3", 7)]
    [InlineData("(1 + 2) * 3", 9)]
    [InlineData("-4 + 10", 6)]
    [InlineData("10 % 4", 2)]
    [InlineData("2 + 3 * 4 - 6 / 3", 12)]
    public void Evaluates_arithmetic_with_precedence(string expression, double expected) =>
        Assert.Equal(expected, Eval(expression), 10);

    [Fact]
    public void Resolves_metric_references()
    {
        var value = Eval("[pass] / [total] * 100", ("pass", 82), ("total", 100));
        Assert.Equal(82, value, 10);
    }

    [Fact]
    public void Reference_names_are_case_insensitive()
    {
        Assert.Equal(3, Eval("[M_COUNT] + 0", ("m_count", 3)), 10);
    }

    [Theory]
    [InlineData("round(2.3456, 2)", 2.35)]
    [InlineData("round(2.5)", 3)]
    [InlineData("round(2.3449, 3)", 2.345)]
    [InlineData("abs(-3)", 3)]
    [InlineData("floor(2.9)", 2)]
    [InlineData("ceil(2.1)", 3)]
    [InlineData("sqrt(16)", 4)]
    [InlineData("min(4, 2, 9)", 2)]
    [InlineData("max(4, 2, 9)", 9)]
    [InlineData("ifnull(0, 7)", 7)]
    [InlineData("ifnull(3, 7)", 3)]
    public void Evaluates_functions(string expression, double expected) =>
        Assert.Equal(expected, Eval(expression), 10);

    [Fact]
    public void Lists_references_in_source_order() =>
        Assert.Equal(new[] { "a", "b", "a" }, ExpressionEvaluator.References("[a] + [b] * [a]"));

    [Fact]
    public void Rejects_unknown_functions() =>
        Assert.Throws<FormatException>(() => Eval("nope(1)"));

    [Fact]
    public void Rejects_division_by_zero() =>
        Assert.Throws<DivideByZeroException>(() => Eval("[a] / 0", ("a", 1)));

    [Fact]
    public void Rejects_trailing_garbage() =>
        Assert.Throws<FormatException>(() => Eval("1 + 2 )"));
}
