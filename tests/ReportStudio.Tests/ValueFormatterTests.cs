using ReportStudio.Metrics;
using Xunit;

namespace ReportStudio.Tests;

public class ValueFormatterTests
{
    [Theory]
    [InlineData(1234.5, "#,##0.00", "1,234.50")]
    [InlineData(1234.5, "#,##0", "1,235")]
    [InlineData(6, "", "6")]
    [InlineData(1, "#,##0.##", "1")]
    [InlineData(1.5, "#,##0.##", "1.5")]
    [InlineData(1, "0.00", "1.00")]
    [InlineData(0.8532, "0.00%", "85.32%")]
    [InlineData(1234.5, "¥#,##0.00", "¥1,234.50")]
    [InlineData(6, "#,##0 台", "6台")]
    public void Formats_numbers(object value, string format, string expected) =>
        Assert.Equal(expected, ValueFormatter.Format(value, format));

    [Fact]
    public void Formats_dates_with_chinese_literals() =>
        Assert.Equal("2026年3月7日", ValueFormatter.Format(new DateTime(2026, 3, 7), "yyyy年M月d日"));

    [Fact]
    public void Formats_null_and_booleans()
    {
        Assert.Equal("—", ValueFormatter.Format(null, ""));
        Assert.Equal("是", ValueFormatter.Format(true, ""));
        Assert.Equal("否", ValueFormatter.Format(false, ""));
        Assert.Equal("原样文本", ValueFormatter.Format("原样文本", "0.00"));
    }

    [Theory]
    [InlineData("0.00%", "0.00%")]
    [InlineData("#,##0", "#,##0")]
    [InlineData("¥#,##0.00", "\"¥\"#,##0.00")]
    [InlineData("#,##0 台", "#,##0\"台\"")]
    [InlineData("(#,##0.00)", "#,##0.00;(#,##0.00)")]
    [InlineData("0", "0")]
    public void Converts_display_format_to_excel_format_code(string format, string expected) =>
        Assert.Equal(expected, ValueFormatter.ToExcelFormatCode(format));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("无数字占位符")]
    public void Unusable_formats_fall_back_to_General(string format) =>
        Assert.Equal("General", ValueFormatter.ToExcelFormatCode(format));

    [Fact]
    public void Replaces_parameter_placeholders()
    {
        var parameters = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["period"] = "2026Q1" };
        Assert.Equal("2026Q1 报告", ValueFormatter.ApplyParams("{{p:period}} 报告", parameters));
        Assert.Equal("{{p:missing}}", ValueFormatter.ApplyParams("{{p:missing}}", parameters));
        Assert.Equal("无参数", ValueFormatter.ApplyParams("无参数", null));
    }
}
