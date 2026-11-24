using DocumentFormat.OpenXml.Wordprocessing;
using ReportStudio.Docx;
using Xunit;

namespace ReportStudio.Tests;

public class TagTextTests
{
    [Theory]
    [InlineData("m:total", "m:total", null)]
    [InlineData("m:total|0.00%", "m:total", "0.00%")]
    [InlineData("  p:period  |  yyyy  ", "p:period", "yyyy")]
    public void Splits_name_and_format(string tag, string name, string? format)
    {
        var (actualName, actualFormat) = TagText.SplitFormat(tag);
        Assert.Equal(name, actualName);
        Assert.Equal(format, actualFormat);
    }

    [Fact]
    public void Replaces_tags_split_across_runs()
    {
        var paragraph = new Paragraph(
            new Run(new Text("共")),
            new Run(new Text("{{m:")),
            new Run(new Text("m_count}}")),
            new Run(new Text("条")));

        var calls = 0;
        var replaced = TagText.Replace(paragraph, _ => { calls++; return "9"; });

        Assert.Equal(1, replaced);
        Assert.Equal(1, calls);
        Assert.Equal("共9条", TagText.Text(paragraph));
    }

    [Fact]
    public void Keeps_text_when_resolver_returns_null()
    {
        var paragraph = new Paragraph(new Run(new Text("标签 {{unknown}} 保留")));
        Assert.Equal(0, TagText.Replace(paragraph, _ => null));
        Assert.Equal("标签 {{unknown}} 保留", TagText.Text(paragraph));
    }

    [Fact]
    public void Replaces_multiple_tags_in_one_pass()
    {
        var paragraph = new Paragraph(new Run(new Text("{{a}}/{{b}}")));
        TagText.Replace(paragraph, tag => tag == "a" ? "1" : "2");
        Assert.Equal("1/2", TagText.Text(paragraph));
    }

    [Fact]
    public void Snippet_truncates_long_text()
    {
        Assert.Equal("abc", TagText.Snippet("abc", 10));
        Assert.Equal("abcdefgh…", TagText.Snippet("abcdefghij", 8));
    }
}
