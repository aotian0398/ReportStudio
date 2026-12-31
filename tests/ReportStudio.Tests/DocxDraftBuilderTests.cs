using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using DocumentFormat.OpenXml.Wordprocessing;
using ReportStudio.Docx;
using Xunit;

namespace ReportStudio.Tests;

public class DocxDraftBuilderTests
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private static readonly XNamespace A = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";

    private static void AssertValid(WordprocessingDocument document)
    {
        var errors = new OpenXmlValidator(FileFormatVersions.Office2019).Validate(document).ToList();
        Assert.True(errors.Count == 0, string.Join(Environment.NewLine,
            errors.Select(error => $"{error.Description} [{error.Path?.XPath}] part={error.Part?.Uri}")));
    }

    [Fact]
    public void Draft_has_cover_toc_styles_header_footer_and_is_schema_valid()
    {
        var markdown = """
            # 月度经营分析报告

            ## 一、核心结论

            本期共完成 {{m:m_count}} 次送检。

            ## 二、分类结构

            ### 2.1 类别分布

            {{chart:bar|m_by_cat|类别数量}}

            ## 三、建议
            """;
        var bytes = DocxDraftBuilder.Build("月度经营分析报告", markdown, "business");
        using var stream = new MemoryStream(bytes);
        using var document = WordprocessingDocument.Open(stream, false);
        AssertValid(document);

        var main = document.MainDocumentPart!;
        var body = main.Document.Body!;
        var text = body.InnerText;
        Assert.Contains("报告模板", text);
        Assert.Contains("月度经营分析报告", text);
        Assert.Contains("目录", text);
        Assert.Contains("本期共完成 {{m:m_count}} 次送检。", text);
        // The H1 that repeats the title lives on the cover only, not twice in the body.
        Assert.Single(body.Descendants<Paragraph>(), p => p.InnerText == "月度经营分析报告");

        // Styles part defines the full style sheet with the preset palette.
        var stylesPart = main.StyleDefinitionsPart;
        Assert.NotNull(stylesPart);
        using (var stylesStream = stylesPart!.GetStream(FileMode.Open, FileAccess.Read))
        {
            var styles = XDocument.Load(stylesStream);
            string Style(string id) => styles.Root!.Elements(W + "style")
                .Single(s => (string?)s.Attribute(W + "styleId") == id).ToString();
            var normal = Style("Normal");
            Assert.Contains("w:eastAsia=\"微软雅黑\"", normal);
            Assert.Contains("w:val=\"2563eb\"", Style("Heading1"));   // business primary
            Assert.Contains("w:outlineLvl w:val=\"1\"", Style("Heading2"));
            Assert.Contains("w:styleId=\"Callout\"", styles.ToString());
            Assert.Contains("w:firstLineChars=\"200\"", Style("BodyText"));
            Assert.Contains("w:firstLine=\"420\"", Style("BodyText"));
            Assert.DoesNotContain("firstLine", Style("Normal"));
            Assert.DoesNotContain("firstLine", Style("Heading2"));
            Assert.DoesNotContain("firstLine", Style("TableText"));
            Assert.Contains("w:styleId=\"TableHeader\"", styles.ToString());
            Assert.Contains("w:styleId=\"Figure\"", styles.ToString());
            Assert.Contains("w:styleId=\"TOC1\"", styles.ToString());
            Assert.Contains("w:jc w:val=\"center\"", Style("Figure"));
        }

        // Headings reference the named styles, so the navigation pane and TOC work.
        var heading = body.Descendants<Paragraph>()
            .First(p => p.InnerText == "一、核心结论");
        Assert.Equal("Heading2", heading.ParagraphProperties?.ParagraphStyleId?.Val?.Value);
        var bodyParagraph = body.Descendants<Paragraph>()
            .First(p => p.InnerText == "本期共完成 {{m:m_count}} 次送检。");
        Assert.Equal("BodyText", bodyParagraph.ParagraphProperties?.ParagraphStyleId?.Val?.Value);
        var heading3 = body.Descendants<Paragraph>().First(p => p.InnerText == "2.1 类别分布");
        Assert.Equal("Heading3", heading3.ParagraphProperties?.ParagraphStyleId?.Val?.Value);

        // Cover page break + TOC page break + TOC field.
        Assert.True(body.Descendants<Break>().Count(b => b.Type?.Value == BreakValues.Page) >= 2);
        Assert.Contains(body.Descendants<FieldCode>(), code => code.Text.Contains("TOC"));

        // Settings ask Word to refresh fields (the TOC) when the document opens.
        Assert.NotNull(main.DocumentSettingsPart);
        using (var settingsStream = main.DocumentSettingsPart!.GetStream(FileMode.Open, FileAccess.Read))
        {
            var settings = XDocument.Load(settingsStream);
            Assert.Contains(settings.Descendants(W + "updateFields"),
                element => (string?)element.Attribute(W + "val") == "true");
        }

        // Header carries the template title; footer has PAGE / NUMPAGES fields; first page is blank.
        var header = main.HeaderParts.Single();
        Assert.Contains("月度经营分析报告", header.Header!.InnerText);
        var footer = main.FooterParts.Single();
        Assert.Contains(footer.Footer!.Descendants<FieldCode>(), code => code.Text.Contains("PAGE"));
        Assert.Contains(footer.Footer!.Descendants<FieldCode>(), code => code.Text.Contains("NUMPAGES"));
        var section = body.Descendants<SectionProperties>().Single();
        Assert.NotNull(section.GetFirstChild<TitlePage>());
        Assert.Equal("A4", section.GetFirstChild<PageSize>()!.Width?.Value == 11906U ? "A4" : "other");

        // Chart paragraph uses the Figure style and the preset's first chart colour.
        var figure = body.Descendants<Paragraph>()
            .Single(p => p.ParagraphProperties?.ParagraphStyleId?.Val?.Value == "Figure");
        Assert.Contains(figure.Descendants<Drawing>(), _ => true);
        var chartPart = main.ChartParts.Single();
        using var chartStream = chartPart.GetStream(FileMode.Open, FileAccess.Read);
        var chartXml = XDocument.Load(chartStream);
        Assert.Contains(chartXml.Descendants(C + "ser").Single().Descendants(A + "srgbClr"),
            color => (string?)color.Attribute("val") == "2563eb");
        Assert.Equal("b", chartXml.Descendants(C + "legend").Single()
            .Element(C + "legendPos")!.Attribute("val")!.Value);
    }

    [Fact]
    public void Draft_lists_use_real_numbering_and_inline_formatting()
    {
        var markdown = """
            - 项目一
              - 子项
            - 项目二

            1. 第一项
            2. 第二项

            1. 新列表

            正文含 **粗体**、*斜体* 与 `code`。
            """;
        var bytes = DocxDraftBuilder.Build("列表", markdown);
        using var stream = new MemoryStream(bytes);
        using var document = WordprocessingDocument.Open(stream, false);
        AssertValid(document);

        var main = document.MainDocumentPart!;
        var body = main.Document.Body!;
        Assert.NotNull(main.NumberingDefinitionsPart);
        using (var numberingStream = main.NumberingDefinitionsPart!.GetStream(FileMode.Open, FileAccess.Read))
        {
            var numbering = XDocument.Load(numberingStream);
            Assert.Contains(numbering.Descendants(W + "lvl"), lvl =>
                (string?)lvl.Element(W + "numFmt")?.Attribute(W + "val") == "bullet");
            Assert.Contains(numbering.Descendants(W + "num"), num => (string?)num.Attribute(W + "numId") == "2");
            Assert.Contains(numbering.Descendants(W + "num"), num => (string?)num.Attribute(W + "numId") == "3");
        }

        Paragraph Para(string text) => body.Descendants<Paragraph>().First(p => p.InnerText == text);
        int NumId(Paragraph p) => p.ParagraphProperties!.GetFirstChild<NumberingProperties>()!
            .GetFirstChild<NumberingId>()!.Val!.Value;
        int Level(Paragraph p) => p.ParagraphProperties!.GetFirstChild<NumberingProperties>()!
            .GetFirstChild<NumberingLevelReference>()!.Val!.Value;

        var first = Para("项目一");
        var child = Para("子项");
        Assert.Equal(1, NumId(first));
        Assert.Equal(0, Level(first));
        Assert.Equal(1, Level(child));
        Assert.Equal("ListParagraph", first.ParagraphProperties!.ParagraphStyleId!.Val!.Value);

        Assert.Equal(2, NumId(Para("第一项")));
        Assert.Equal(2, NumId(Para("第二项")));
        Assert.Equal(3, NumId(Para("新列表")));   // a new ordered list restarts at 1

        var rich = Para("正文含 粗体、斜体 与 code。");
        Assert.Contains(rich.Descendants<Run>(), run => run.RunProperties?.GetFirstChild<Bold>() is not null);
        Assert.Contains(rich.Descendants<Run>(), run => run.RunProperties?.GetFirstChild<Italic>() is not null);
        Assert.Contains(rich.Descendants<Run>(), run => run.RunProperties?.GetFirstChild<RunStyle>()?.Val?.Value == "CodeChar");
    }

    [Fact]
    public void Draft_tables_are_styled_with_shaded_repeating_header_and_column_widths()
    {
        var markdown = """
            | 指标 | 说明 | 数值 |
            | --- | --- | --- |
            | 记录数 | 本期全部送检记录的数量说明文字 | {{m:m_count|#,##0}} |
            | 数量合计 | 数量 | {{m:m_qty|#,##0}} |
            """;
        var bytes = DocxDraftBuilder.Build("表格", markdown, "tech");
        using var stream = new MemoryStream(bytes);
        using var document = WordprocessingDocument.Open(stream, false);
        AssertValid(document);

        var table = document.MainDocumentPart!.Document.Body!.Descendants<Table>().Single();
        var properties = table.GetFirstChild<TableProperties>()!;
        var borders = properties.GetFirstChild<TableBorders>()!;
        Assert.Equal("0e7490", borders.GetFirstChild<TopBorder>()!.Color!.Value);   // tech primary
        Assert.Equal(BorderValues.Nil, borders.GetFirstChild<LeftBorder>()!.Val!.Value);
        Assert.Equal(BorderValues.Nil, borders.GetFirstChild<InsideVerticalBorder>()!.Val!.Value);
        Assert.NotNull(properties.GetFirstChild<TableLayout>());

        var grid = table.GetFirstChild<TableGrid>()!.Elements<GridColumn>()
            .Select(column => int.Parse(column.Width!.Value!)).ToList();
        Assert.Equal(3, grid.Count);
        Assert.Equal(9026, grid.Sum());
        Assert.True(grid[1] > grid[0]);   // the long description column gets more room

        var rows = table.Elements<TableRow>().ToList();
        Assert.Equal(3, rows.Count);
        var headerRow = rows[0];
        Assert.NotNull(headerRow.TableRowProperties?.GetFirstChild<TableHeader>());
        var headerCell = headerRow.Elements<TableCell>().First();
        Assert.Equal("0e7490", headerCell.TableCellProperties!.GetFirstChild<Shading>()!.Fill!.Value);
        Assert.Equal("TableHeader", headerCell.Elements<Paragraph>().Single()
            .ParagraphProperties!.ParagraphStyleId!.Val!.Value);
        Assert.Equal("记录数", rows[1].Elements<TableCell>().First().InnerText);
        Assert.Equal("{{m:m_count|#,##0}}", rows[1].Elements<TableCell>().Last().InnerText);

        var bodyCell = rows[1].Elements<TableCell>().First();
        Assert.Equal("TableText", bodyCell.Elements<Paragraph>().Single()
            .ParagraphProperties!.ParagraphStyleId!.Val!.Value);
        // Even body rows are lightly banded; odd rows stay white.
        Assert.Equal("ffffff", rows[1].Elements<TableCell>().First()
            .TableCellProperties!.GetFirstChild<Shading>()!.Fill!.Value);
        Assert.Equal("ecfeff", rows[2].Elements<TableCell>().First()
            .TableCellProperties!.GetFirstChild<Shading>()!.Fill!.Value);
    }

    [Fact]
    public void Draft_quote_rules_and_style_presets_are_applied()
    {
        var markdown = """
            > **提示** 这是一段要点。
            > 继续说明。

            ---

            结尾。
            """;
        var defaultBytes = DocxDraftBuilder.Build("文档", markdown);
        using (var stream = new MemoryStream(defaultBytes))
        using (var document = WordprocessingDocument.Open(stream, false))
        {
            AssertValid(document);
            var body = document.MainDocumentPart!.Document.Body!;
            var callout = body.Descendants<Paragraph>()
                .Single(p => p.ParagraphProperties?.ParagraphStyleId?.Val?.Value == "Callout");
            Assert.Contains("这是一段要点", callout.InnerText);
            Assert.Contains("继续说明", callout.InnerText);
            Assert.Contains(callout.Descendants<Run>(), run => run.RunProperties?.GetFirstChild<Bold>() is not null);
            Assert.Contains(body.Descendants<Paragraph>(), p =>
                p.ParagraphProperties?.GetFirstChild<ParagraphBorders>()?.GetFirstChild<BottomBorder>() is not null);
        }

        // Each preset changes the primary accent colour used by headings and table headers.
        var business = HeadingColor(DocxDraftBuilder.Build("文档", "## 节", "business"));
        var warm = HeadingColor(DocxDraftBuilder.Build("文档", "## 节", "warm"));
        Assert.Equal("2563eb", business);
        Assert.Equal("c2410c", warm);
        Assert.Equal("0f766e", HeadingColor(DocxDraftBuilder.Build("文档", "## 节", "nope")));   // falls back to default
    }

    private static string HeadingColor(byte[] bytes)
    {
        using var stream = new MemoryStream(bytes);
        using var document = WordprocessingDocument.Open(stream, false);
        using var stylesStream = document.MainDocumentPart!.StyleDefinitionsPart!.GetStream(FileMode.Open, FileAccess.Read);
        var styles = XDocument.Load(stylesStream);
        var heading = styles.Root!.Elements(W + "style").Single(s => (string?)s.Attribute(W + "styleId") == "Heading1");
        return heading.Descendants(W + "color").First().Attribute(W + "val")!.Value;
    }

    [Fact]
    public void Draft_without_headings_skips_the_table_of_contents()
    {
        var bytes = DocxDraftBuilder.Build("便签", "只有一段正文。");
        using var stream = new MemoryStream(bytes);
        using var document = WordprocessingDocument.Open(stream, false);
        AssertValid(document);
        var body = document.MainDocumentPart!.Document.Body!;
        Assert.DoesNotContain(body.Descendants<FieldCode>(), code => code.Text.Contains("TOC"));
        Assert.Contains("只有一段正文。", body.InnerText);
    }

    [Fact]
    public void Draft_presets_keep_text_contrast_readable()
    {
        Assert.Equal(4, DocxStylePresets.All.Count);
        foreach (var preset in DocxStylePresets.All)
        {
            Assert.True(DocxStylePresets.IsReadableOn(preset.Primary, "#ffffff"), preset.Key + " header text");
            Assert.True(DocxStylePresets.IsReadableOn("#ffffff", preset.Text), preset.Key + " body text");
            Assert.True(DocxStylePresets.IsReadableOn("#ffffff", preset.Muted), preset.Key + " muted text");
            Assert.True(preset.ChartColors.Count >= 4, preset.Key + " chart palette");
        }
    }
}
