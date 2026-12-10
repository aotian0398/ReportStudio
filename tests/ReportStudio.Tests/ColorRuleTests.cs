using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using ReportStudio.Data;
using ReportStudio.Docx;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Rendering;
using ReportStudio.Tables;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>
/// Conditional font colours: threshold rules (<c>color:&gt;100=red</c>) and rank rules inside a
/// column (<c>rank:top3=red,bottom3=green</c>).
/// </summary>
public class ColorRuleTests
{
    // ---------------------------------------------------------------- parsing

    [Fact]
    public void Threshold_clauses_are_parsed_with_named_and_hex_colours()
    {
        var (format, colors) = TagFormat.Split("color:>100=red,<50=#00B050|0.00");

        Assert.Equal("0.00", format);
        Assert.NotNull(colors);
        Assert.Equal(2, colors!.Thresholds.Count);
        Assert.Equal(">", colors.Thresholds[0].Operator);
        Assert.Equal(100, colors.Thresholds[0].Threshold);
        Assert.Equal("FF0000", colors.Thresholds[0].Color);
        Assert.Equal("00B050", colors.Thresholds[1].Color);
    }

    [Fact]
    public void Rank_clauses_are_parsed()
    {
        var (format, colors) = TagFormat.Split("rank:top3=red,bottom 3=green");

        Assert.Null(format);
        Assert.NotNull(colors);
        Assert.Equal(2, colors!.Ranks.Count);
        Assert.True(colors.Ranks[0].Top);
        Assert.Equal(3, colors.Ranks[0].Count);
        Assert.False(colors.Ranks[1].Top);
    }

    [Fact]
    public void A_plain_format_spec_has_no_colours()
    {
        var (format, colors) = TagFormat.Split("0.00");

        Assert.Equal("0.00", format);
        Assert.Null(colors);
    }

    [Fact]
    public void The_existing_conditional_metric_syntax_survives()
    {
        // ">0:增加|<0:减少|0.00" is a label rule, not a colour rule.
        var (format, colors) = TagFormat.Split(">0:增加|<0:减少|0.00");

        Assert.Equal(">0:增加|<0:减少|0.00", format);
        Assert.Null(colors);
    }

    [Fact]
    public void Broken_clauses_are_ignored_instead_of_failing()
    {
        var (format, colors) = TagFormat.Split("color:abc|rank:top=red|0.00");

        Assert.Equal("0.00", format);
        Assert.Null(colors);
    }

    [Fact]
    public void Colour_names_and_hex_values_normalize()
    {
        Assert.Equal("FF0000", ColorSpec.NormalizeColor("red"));
        Assert.Equal("FF0000", ColorSpec.NormalizeColor("#ff0000"));
        Assert.Equal("AABBCC", ColorSpec.NormalizeColor("ABC"));
        Assert.Null(ColorSpec.NormalizeColor("not-a-colour"));
    }

    // ---------------------------------------------------------------- evaluation

    [Fact]
    public void Threshold_rules_match_in_order()
    {
        var spec = new ColorSpec();
        spec.Add(">=100=FF0000,>=50=FFC000,<0=00B050", rank: false);

        Assert.Equal("FF0000", spec.Resolve(150));
        Assert.Equal("FFC000", spec.Resolve(75));
        Assert.Null(spec.Resolve(10));
        Assert.Equal("00B050", spec.Resolve(-1));
    }

    [Fact]
    public void Equality_and_not_equal_rules_work()
    {
        var spec = new ColorSpec();
        spec.Add("=0=808080,!=0=000000", rank: false);

        Assert.Equal("808080", spec.Resolve(0));
        Assert.Equal("000000", spec.Resolve(5));
    }

    [Fact]
    public void Rank_rules_use_the_whole_series()
    {
        var spec = new ColorSpec();
        spec.Add("top2=FF0000,bottom2=00B050", rank: true);
        double[] series = { 30, 20, 10, 5, 1 };

        Assert.Equal("FF0000", spec.Resolve(30, series));
        Assert.Equal("FF0000", spec.Resolve(20, series));
        Assert.Null(spec.Resolve(10, series));
        Assert.Equal("00B050", spec.Resolve(5, series));
        Assert.Equal("00B050", spec.Resolve(1, series));
    }

    [Fact]
    public void Tied_values_share_a_rank()
    {
        var spec = new ColorSpec();
        spec.Add("top1=FF0000", rank: true);
        double[] series = { 10, 10, 5 };

        // Both 10s are rank 1, so both are highlighted.
        Assert.Equal("FF0000", spec.Resolve(10, series));
        Assert.Null(spec.Resolve(5, series));
    }

    [Fact]
    public void Rank_rules_need_a_series_and_fall_back_to_thresholds()
    {
        var spec = new ColorSpec();
        spec.Add("top1=FF0000", rank: true);
        spec.Add(">100=00B050", rank: false);

        // No series (inline value): the rank rule cannot apply, the threshold can.
        Assert.Equal("00B050", spec.Resolve(150, null));
        Assert.Null(spec.Resolve(10, null));
    }

    // ---------------------------------------------------------------- end to end

    [Fact]
    public void Table_cells_are_coloured_by_rank()
    {
        using var env = new TestEnv();
        var template = env.PathOf("rank-colour.docx");

        using (var document = WordprocessingDocument.Create(template, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            var row = new TableRow(
                Cell("{{#t:ds_test}}{{t:ds_test.类别}}"),
                Cell("{{t:ds_test.数量|rank:top1=red,bottom1=green}}"));
            main.Document = new Document(new Body(new Table(row)));
            main.Document.Save();
        }

        var warnings = new List<string>();
        var bytes = Renderer(env).Render(template, new Dictionary<string, string>(), warnings);
        Assert.Empty(warnings);

        using var stream = new MemoryStream(bytes);
        using var result = WordprocessingDocument.Open(stream, false);
        var rows = result.MainDocumentPart!.Document.Body!.Descendants<TableRow>().ToList();

        // Test data: 甲 1, 甲 3, 乙 2 → 3 is the top value, 1 the bottom one.
        Assert.Equal(3, rows.Count);
        var colors = rows.Select(RowColor).ToList();
        Assert.Contains("FF0000", colors);
        Assert.Contains("00B050", colors);
        Assert.Contains(null, colors);
    }

    [Fact]
    public void Inline_metric_values_are_coloured_by_threshold()
    {
        using var env = new TestEnv();
        var template = env.PathOf("threshold-colour.docx");

        using (var document = WordprocessingDocument.Create(template, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body(
                new Paragraph(new Run(new Text("{{m:m_qty|color:>=6=red,<6=green}}")))));
            main.Document.Save();
        }

        var warnings = new List<string>();
        var bytes = Renderer(env).Render(template, new Dictionary<string, string>(), warnings);

        using var stream = new MemoryStream(bytes);
        using var result = WordprocessingDocument.Open(stream, false);
        var runs = result.MainDocumentPart!.Document.Body!.Descendants<Run>()
            .Where(run => run.RunProperties?.Color is not null).ToList();

        var run = Assert.Single(runs);
        // m_qty = 1 + 3 + 2 = 6 → ">=6" wins.
        Assert.Equal("FF0000", run.RunProperties!.Color!.Val!.Value);
        Assert.Equal("6", run.InnerText);
    }

    [Fact]
    public void Colouring_keeps_the_surrounding_text_and_its_format()
    {
        using var env = new TestEnv();
        var template = env.PathOf("surrounding.docx");

        using (var document = WordprocessingDocument.Create(template, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            var paragraph = new Paragraph(
                new Run(new Text("共 ")),
                new Run(new Text("{{t:ds_test.数量|color:>=2=red}}")),
                new Run(new Text(" 条")));
            main.Document = new Document(new Body(paragraph));
            main.Document.Save();
        }

        var warnings = new List<string>();
        var bytes = Renderer(env).Render(template, new Dictionary<string, string>(), warnings);

        using var stream = new MemoryStream(bytes);
        using var result = WordprocessingDocument.Open(stream, false);
        var rendered = result.MainDocumentPart!.Document.Body!.Elements<Paragraph>().First();

        // 甲 1（不着色）、甲 3（红）、乙 2（红）
        Assert.Contains("共", rendered.InnerText);
        Assert.Contains("条", rendered.InnerText);
        var colored = rendered.Descendants<Run>()
            .Where(run => run.RunProperties?.Color is not null)
            .Select(run => run.InnerText)
            .ToList();
        Assert.All(colored, text => Assert.Matches("^[0-9]+$", text));
    }

    // ---------------------------------------------------------------- column presets

    [Fact]
    public void A_rank_preset_becomes_the_same_rules_as_the_tag_syntax()
    {
        var top = ColorSpec.FromRule(new TableColorRule { Preset = "rank-top", Count = 3, Color = "red" });
        Assert.NotNull(top);
        Assert.Equal("FF0000", top!.Resolve(10, new double[] { 10, 5, 1 }));

        var onlyTop = ColorSpec.FromRule(new TableColorRule { Preset = "rank-top", Count = 1 });
        Assert.Null(onlyTop!.Resolve(5, new double[] { 10, 5, 1 }));
    }

    [Fact]
    public void Both_ends_of_a_column_can_be_coloured()
    {
        var both = ColorSpec.FromRule(new TableColorRule
        {
            Preset = "rank-both", Count = 1, Color = "#FF0000", SecondColor = "green"
        });

        Assert.NotNull(both);
        Assert.Equal("FF0000", both!.Resolve(10, new double[] { 10, 5, 1 }));
        Assert.Equal("00B050", both.Resolve(1, new double[] { 10, 5, 1 }));
        Assert.Null(both.Resolve(5, new double[] { 10, 5, 1 }));
    }

    [Fact]
    public void Threshold_presets_use_the_configured_value()
    {
        var above = ColorSpec.FromRule(new TableColorRule { Preset = "above", Value = 100, Color = "red" });
        var below = ColorSpec.FromRule(new TableColorRule { Preset = "below", Value = 50, Color = "green" });

        Assert.Equal("FF0000", above!.Resolve(150));
        Assert.Null(above.Resolve(99));
        Assert.Equal("00B050", below!.Resolve(10));
        Assert.Null(below.Resolve(60));
    }

    [Fact]
    public void No_preset_means_no_colour()
    {
        Assert.Null(ColorSpec.FromRule(null));
        Assert.Null(ColorSpec.FromRule(new TableColorRule { Preset = "none" }));
        Assert.Null(ColorSpec.FromRule(new TableColorRule { Preset = "unknown" }));
    }

    [Fact]
    public void A_tag_rule_wins_over_the_column_preset()
    {
        var tag = new ColorSpec();
        tag.Add("top1=00B050", rank: true);
        var preset = ColorSpec.FromRule(new TableColorRule { Preset = "rank-top", Count = 1, Color = "red" });

        var merged = tag.Merge(preset);

        // Both describe "rank 1"; the tag colour is used.
        Assert.Equal("00B050", merged.Resolve(10, new double[] { 10, 5 }));
    }

    [Fact]
    public void Non_conflicting_rules_are_combined()
    {
        var tag = new ColorSpec();
        tag.Add("<2=00B050", rank: false);
        var preset = ColorSpec.FromRule(new TableColorRule { Preset = "rank-top", Count = 1, Color = "red" });

        var merged = tag.Merge(preset);

        Assert.Equal("FF0000", merged.Resolve(10, new double[] { 10, 5 }));
        Assert.Equal("00B050", merged.Resolve(1, new double[] { 10, 5 }));
    }

    [Fact]
    public void A_column_preset_colours_the_cells_without_any_tag_clause()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_colour",
            Name = "类别着色",
            SourceId = TestEnv.SourceId,
            GroupBy = "类别",
            OrderBy = "数量合计",
            Descending = true,
            Columns =
            {
                new TableColumn
                {
                    Name = "数量合计", Kind = "agg", Agg = "sum", Field = "数量",
                    ColorRule = new TableColorRule { Preset = "rank-top", Count = 1, Color = "red" }
                },
                new TableColumn { Name = "送检数", Kind = "agg", Agg = "count" }
            }
        });

        var template = env.PathOf("column-preset.docx");
        using (var document = WordprocessingDocument.Create(template, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            var row = new TableRow(
                Cell("{{#t:tbl_colour}}{{t:tbl_colour.类别}}"),
                Cell("{{t:tbl_colour.数量合计}}"),      // no color: clause at all
                Cell("{{t:tbl_colour.送检数}}"));
            main.Document = new Document(new Body(new Table(row)));
            main.Document.Save();
        }

        var warnings = new List<string>();
        var bytes = Renderer(env).Render(template, new Dictionary<string, string>(), warnings);
        Assert.Empty(warnings);

        using var stream = new MemoryStream(bytes);
        using var result = WordprocessingDocument.Open(stream, false);
        var rows = result.MainDocumentPart!.Document.Body!.Descendants<TableRow>().ToList();

        // 甲 = 1 + 3 = 4（第 1 名，红）；乙 = 2（不着色）
        Assert.Equal(2, rows.Count);
        Assert.Equal("FF0000", RowColor(rows[0]));
        Assert.Null(RowColor(rows[1]));
    }

    /// <summary>
    /// Templates saved by Word 2010+ carry <c>w14:textFill</c> (themed text colour), which wins over
    /// <c>w:color</c>. Colouring must drop it, otherwise the value silently stays black.
    /// </summary>
    [Fact]
    public void A_themed_textFill_does_not_swallow_the_colour()
    {
        using var env = new TestEnv();
        var template = env.PathOf("themed-fill.docx");

        using (var document = WordprocessingDocument.Create(template, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            var run = new Run();
            var props = new RunProperties();
            props.Append(new Color { Val = "000000", ThemeColor = ThemeColorValues.Text1 });
            var fill = new OpenXmlUnknownElement("w14:textFill",
                "http://schemas.microsoft.com/office/word/2010/wordml");
            fill.InnerXml = "<w14:solidFill><w14:schemeClr w14:val=\"tx1\"/></w14:solidFill>";
            props.Append(fill);
            run.Append(props);
            run.Append(new Text("{{m:m_qty|color:>=6=red}}"));

            main.Document = new Document(new Body(new Paragraph(run)));
            main.Document.Save();
        }

        var warnings = new List<string>();
        var bytes = Renderer(env).Render(template, new Dictionary<string, string>(), warnings);

        using var stream = new MemoryStream(bytes);
        using var result = WordprocessingDocument.Open(stream, false);
        var rendered = result.MainDocumentPart!.Document.Body!.Descendants<Run>().Last();

        Assert.Equal("FF0000", rendered.RunProperties!.Color!.Val!.Value);
        Assert.DoesNotContain(rendered.RunProperties.ChildElements,
            child => string.Equals(child.LocalName, "textFill", StringComparison.Ordinal));
        // The theme colour attribute must be gone too, otherwise Word keeps using the theme.
        Assert.Null(rendered.RunProperties.Color!.ThemeColor);
    }

    private static TableCell Cell(string text) => new(new Paragraph(new Run(new Text(text))));

    private static string? RowColor(TableRow row)
    {
        foreach (var run in row.Descendants<Run>())
            if (run.RunProperties?.Color?.Val?.Value is { } color) return color;
        return null;
    }

    private static DocxRenderer Renderer(TestEnv env)
    {
        var xlsx = new XlsxService(env.Files);
        return new DocxRenderer(env.Store, xlsx, new MetricEngine(env.Store, xlsx), new TableEngine(env.Store, xlsx));
    }
}
