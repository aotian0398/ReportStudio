using ReportStudio.Rendering;
using Xunit;

namespace ReportStudio.Tests;

public class MetricTagFormatterTests
{
    [Fact]
    public void Plain_format_still_works()
    {
        Assert.Equal("12.50", MetricTagFormatter.Render(12.5, "0.00"));
        Assert.Equal("12.5%", MetricTagFormatter.Render(0.125, "0.0%"));
    }

    [Fact]
    public void Sign_conditions_add_a_prefix_and_render_the_absolute_value()
    {
        const string spec = ">0:增加|<0:减少|0.00";

        Assert.Equal("增加5.00", MetricTagFormatter.Render(5, spec));
        Assert.Equal("减少5.00", MetricTagFormatter.Render(-5, spec));
        Assert.Equal("0.00", MetricTagFormatter.Render(0, spec));
    }

    [Fact]
    public void Else_label_and_thresholds_are_supported()
    {
        Assert.Equal("持平0", MetricTagFormatter.Render(0, ">100:超标|else:持平|0"));
        Assert.Equal("超标150", MetricTagFormatter.Render(150, ">100:超标|else:持平|0"));
        Assert.Equal("正常10", MetricTagFormatter.Render(10, ">100:超标|>=0:正常|<0:下降|0"));
    }

    [Fact]
    public void Default_format_applies_when_the_spec_has_no_format()
    {
        Assert.Equal("上升12.5%", MetricTagFormatter.Render(0.125, ">0:上升", "0.0%"));
    }

    [Fact]
    public void Null_values_render_empty()
    {
        Assert.Equal("", MetricTagFormatter.Render(null, ">0:增加"));
    }

    [Fact]
    public void Placeholder_inside_a_condition_label_puts_the_number_anywhere()
    {
        Assert.Equal("5↑", MetricTagFormatter.Render(5, ">0:{}↑|<0:{}↓|0"));
        Assert.Equal("5↓", MetricTagFormatter.Render(-5, ">0:{}↑|<0:{}↓|0"));
        Assert.Equal("增加12个", MetricTagFormatter.Render(12, ">0:增加{}个|0"));
        Assert.Equal("0→", MetricTagFormatter.Render(0, ">0:{}↑|else:{}→|0"));
    }

    [Fact]
    public void Unconditional_prefix_and_suffix_clauses_are_supported()
    {
        Assert.Equal("12.0个", MetricTagFormatter.Render(12, "0.0|post:个"));
        Assert.Equal("共12个", MetricTagFormatter.Render(12, "pre:共|post:个"));
        Assert.Equal("增加12.00 条", MetricTagFormatter.Render(12, ">0:增加|0.00|post: 条"));
    }
}
