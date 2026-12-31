using System.Globalization;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using A = DocumentFormat.OpenXml.Drawing;
using C = DocumentFormat.OpenXml.Drawing.Charts;
using Wp = DocumentFormat.OpenXml.Drawing.Wordprocessing;

namespace ReportStudio.Docx;

/// <summary>
/// Builds a polished starter Word template from the Markdown-style outline produced by the AI
/// assistant. The model only supplies semantics (headings, paragraphs, lists, pipe tables, quote
/// callouts, dividers, chart directives); all Word styling — cover, table of contents, heading
/// styles, callout boxes, styled tables, header/footer with page numbers and chart colours — is
/// computed deterministically from a <see cref="DocxStylePreset"/>.
/// Placeholders such as {{m:id}} or {{#t:tableId}} stay literal plain text inside ordinary runs so
/// the document still works as a ReportStudio template (scanner + renderer find and replace them).
/// A standalone {{chart:type|metricIds|title}} line becomes a native Word chart whose series names
/// carry the {{m:id}} tags; ReportStudio's ChartUpdater fills the real data at render time.
/// </summary>
public static class DocxDraftBuilder
{
    private static readonly Regex Heading = new(@"^(#{1,6})\s+(.*)$", RegexOptions.Compiled);
    private static readonly Regex Bullet = new(@"^\s*[-*+]\s+(.*)$", RegexOptions.Compiled);
    private static readonly Regex Numbered = new(@"^\s*(\d+)[.)]\s+(.*)$", RegexOptions.Compiled);
    private static readonly Regex TableSeparator = new(@"^\s*\|?\s*:?-{3,}:?\s*(\|\s*:?-{3,}:?\s*)+\|?\s*$", RegexOptions.Compiled);
    private static readonly Regex Rule = new(@"^\s*(?:-{3,}|\*{3,}|_{3,})\s*$", RegexOptions.Compiled);
    private static readonly Regex Quote = new(@"^\s*>\s?(.*)$", RegexOptions.Compiled);
    private static readonly Regex ChartDirective = new(
        @"^\{\{\s*chart\s*:\s*([A-Za-z]+)\s*\|\s*([^|}]+?)\s*(?:\|\s*([^}]+?)\s*)?\}\}$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly HashSet<string> ChartTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "bar", "column", "barh", "line", "area", "pie", "doughnut", "donut"
    };

    // A4 width (11906 twips) minus two 1440-twip margins.
    private const int ContentWidth = 9026;

    public static byte[] Build(string title, string markdown) => Build(title, markdown, null);

    /// <summary>
    /// Builds the document with a curated style preset (default / business / tech / warm);
    /// an unknown or empty style falls back to <see cref="DocxStylePresets.Default"/>.
    /// </summary>
    public static byte[] Build(string title, string markdown, string? style)
    {
        title = string.IsNullOrWhiteSpace(title) ? "未命名模板" : title.Trim();
        var preset = DocxStylePresets.Find(style) ?? DocxStylePresets.Default;
        var lines = (markdown ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

        using var stream = new MemoryStream();
        using (var package = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document, true))
        {
            var main = package.AddMainDocumentPart();
            var body = new Body();
            main.Document = new Document(body);

            DocxStyleKit.WriteStyles(main, preset);
            DocxStyleKit.WriteSettings(main);

            AppendCover(body, title, preset);
            var headingCount = CountHeadings(lines, title);
            if (headingCount >= 2) AppendToc(body);

            var orderedLists = new List<OrderedListStart>();
            var orderedCount = 0;
            var orderedNumId = 0;
            var lastWasOrdered = false;
            var anyList = false;
            uint drawingId = 1;

            for (var i = 0; i < lines.Length;)
            {
                var line = lines[i];
                var trimmed = line.Trim();
                if (trimmed.Length == 0 || trimmed.StartsWith("```", StringComparison.Ordinal))
                {
                    lastWasOrdered = false;
                    i++;
                    continue;
                }

                var chart = ChartDirective.Match(trimmed);
                if (chart.Success && ChartTypes.Contains(chart.Groups[1].Value.Trim()))
                {
                    var metricIds = chart.Groups[2].Value
                        .Split(new[] { ',', '，', '、' }, StringSplitOptions.RemoveEmptyEntries)
                        .Select(item => item.Trim())
                        .Where(item => item.Length > 0)
                        .ToList();
                    if (metricIds.Count > 0)
                    {
                        var chartTitle = chart.Groups[3].Success ? chart.Groups[3].Value.Trim() : "";
                        body.AppendChild(BuildChartParagraph(main, chart.Groups[1].Value.Trim().ToLowerInvariant(),
                            metricIds, chartTitle, drawingId++, preset));
                        i++;
                        lastWasOrdered = false;
                        continue;
                    }
                }

                if (trimmed.StartsWith('|') && i + 1 < lines.Length && TableSeparator.IsMatch(lines[i + 1]))
                {
                    var header = ParseRow(trimmed);
                    i += 2;
                    var rows = new List<List<string>>();
                    while (i < lines.Length && lines[i].Trim().StartsWith('|'))
                    {
                        rows.Add(ParseRow(lines[i].Trim()));
                        i++;
                    }
                    body.AppendChild(BuildTable(header, rows, preset));
                    body.AppendChild(new Paragraph(new ParagraphProperties(new SpacingBetweenLines
                    {
                        Before = "0", After = "120", Line = "240", LineRule = LineSpacingRuleValues.Auto
                    })));
                    lastWasOrdered = false;
                    continue;
                }

                var heading = Heading.Match(trimmed);
                if (heading.Success)
                {
                    var level = heading.Groups[1].Value.Length;
                    var headingText = heading.Groups[2].Value.Trim();
                    // The first-level heading that repeats the template title is already on the cover.
                    if (!(level == 1 && string.Equals(headingText, title, StringComparison.OrdinalIgnoreCase)))
                    {
                        var styleId = level switch
                        {
                            1 => "Heading1",
                            2 => "Heading2",
                            3 => "Heading3",
                            _ => "Heading4"
                        };
                        var paragraph = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = styleId }));
                        AddInline(paragraph, headingText.TrimEnd('#').Trim());
                        body.AppendChild(paragraph);
                    }
                    i++;
                    lastWasOrdered = false;
                    continue;
                }

                if (Rule.IsMatch(trimmed))
                {
                    body.AppendChild(RuleParagraph(preset));
                    i++;
                    lastWasOrdered = false;
                    continue;
                }

                if (Quote.IsMatch(line))
                {
                    var quoteParagraph = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = "Callout" }));
                    var first = true;
                    while (i < lines.Length)
                    {
                        var quote = Quote.Match(lines[i]);
                        if (!quote.Success) break;
                        var content = quote.Groups[1].Value.Trim();
                        if (content.Length > 0)
                        {
                            if (!first) quoteParagraph.AppendChild(new Run(new Break()));
                            AddInline(quoteParagraph, content);
                            first = false;
                        }
                        i++;
                    }
                    if (!first) body.AppendChild(quoteParagraph);
                    lastWasOrdered = false;
                    continue;
                }

                var bullet = Bullet.Match(line);
                if (bullet.Success)
                {
                    var level = Math.Min(3, LeadingSpaces(line) / 2);
                    var paragraph = new Paragraph(new ParagraphProperties(
                        new ParagraphStyleId { Val = "ListParagraph" },
                        new NumberingProperties(new NumberingLevelReference { Val = level }, new NumberingId { Val = 1 })));
                    AddInline(paragraph, bullet.Groups[1].Value.Trim());
                    body.AppendChild(paragraph);
                    anyList = true;
                    lastWasOrdered = false;
                    i++;
                    continue;
                }

                var numbered = Numbered.Match(line);
                if (numbered.Success)
                {
                    var level = Math.Min(3, LeadingSpaces(line) / 2);
                    _ = int.TryParse(numbered.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var number);
                    if (!lastWasOrdered)
                    {
                        orderedCount++;
                        orderedNumId = 1 + orderedCount;
                        orderedLists.Add(new OrderedListStart(orderedNumId, level, Math.Clamp(number, 1, 999)));
                    }
                    var paragraph = new Paragraph(new ParagraphProperties(
                        new ParagraphStyleId { Val = "ListParagraph" },
                        new NumberingProperties(new NumberingLevelReference { Val = level }, new NumberingId { Val = orderedNumId })));
                    AddInline(paragraph, numbered.Groups[2].Value.Trim());
                    body.AppendChild(paragraph);
                    anyList = true;
                    lastWasOrdered = true;
                    i++;
                    continue;
                }

                // A plain markdown paragraph: keep each source line as its own Word paragraph so a
                // template tag on its own line stays easy to find and edit in Word. Body Text carries
                // the standard Chinese first-line indent of two characters (firstLineChars=200).
                var text = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = "BodyText" }));
                AddInline(text, trimmed.TrimEnd('#').Trim());
                body.AppendChild(text);
                lastWasOrdered = false;
                i++;
            }

            if (anyList) DocxStyleKit.WriteNumbering(main, orderedLists);
            var (headerId, footerId) = DocxStyleKit.WriteHeaderFooter(main, title, preset);

            body.AppendChild(new SectionProperties(
                new HeaderReference { Type = HeaderFooterValues.Default, Id = headerId },
                new FooterReference { Type = HeaderFooterValues.Default, Id = footerId },
                new PageSize { Width = 11906U, Height = 16838U },
                new PageMargin
                {
                    Top = 1440, Right = 1440U, Bottom = 1440, Left = 1440U, Header = 720U, Footer = 720U, Gutter = 0U
                },
                new TitlePage()));
            main.Document.Save();
        }
        return stream.ToArray();
    }

    // ---------------------------------------------------------------- cover, TOC, rules

    private static void AppendCover(Body body, string title, DocxStylePreset preset)
    {
        var eyebrow = new Paragraph(
            new ParagraphProperties(new SpacingBetweenLines
            {
                Before = "2600", After = "120", Line = "240", LineRule = LineSpacingRuleValues.Auto
            }),
            new Run(
                new RunProperties(
                    new Bold(),
                    new Color { Val = preset.PrimaryXml },
                    new Spacing { Val = 40 },
                    new FontSize { Val = "20" },
                    new FontSizeComplexScript { Val = "20" }),
                new Text("报告模板") { Space = SpaceProcessingModeValues.Preserve }));
        body.AppendChild(eyebrow);

        var titleParagraph = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = "Title" }));
        AddInline(titleParagraph, title);
        body.AppendChild(titleParagraph);

        body.AppendChild(new Paragraph(new ParagraphProperties(
            new ParagraphBorders(new BottomBorder
            {
                Val = BorderValues.Single, Size = 24U, Space = 0U, Color = preset.PrimaryXml
            }),
            new SpacingBetweenLines { Before = "120", After = "280", Line = "240", LineRule = LineSpacingRuleValues.Auto },
            new Indentation { Right = "6800" })));

        var meta = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = "Subtitle" }));
        AddInline(meta, "ReportStudio 报告工坊 · 生成日期：" + DateTime.Now.ToString("yyyy年M月d日", CultureInfo.InvariantCulture));
        body.AppendChild(meta);

        body.AppendChild(PageBreak());
    }

    private static void AppendToc(Body body)
    {
        body.AppendChild(new Paragraph(
            new ParagraphProperties(new ParagraphStyleId { Val = "TOCHeading" }),
            new Run(new Text("目录"))));

        var paragraph = new Paragraph();
        AppendField(paragraph, " TOC \\o \"1-3\" \\h \\z \\u ",
            "（打开文档时会自动更新目录；如未更新，请右键选择“更新域”）", "6b7280", "18");
        body.AppendChild(paragraph);
        body.AppendChild(PageBreak());
    }

    private static Paragraph PageBreak() => new(new Run(new Break { Type = BreakValues.Page }));

    private static Paragraph RuleParagraph(DocxStylePreset preset) => new(
        new ParagraphProperties(
            new ParagraphBorders(new BottomBorder
            {
                Val = BorderValues.Single, Size = 6U, Space = 0U, Color = preset.BorderXml
            }),
            new SpacingBetweenLines { Before = "160", After = "240", Line = "240", LineRule = LineSpacingRuleValues.Auto }));

    private static int CountHeadings(string[] lines, string title)
    {
        var count = 0;
        foreach (var line in lines)
        {
            var heading = Heading.Match(line.Trim());
            if (!heading.Success) continue;
            var text = heading.Groups[2].Value.Trim();
            if (heading.Groups[1].Value.Length == 1 && string.Equals(text, title, StringComparison.OrdinalIgnoreCase))
                continue;
            count++;
        }
        return count;
    }

    private static int LeadingSpaces(string line)
    {
        var count = 0;
        foreach (var ch in line)
        {
            if (ch == ' ') count++;
            else if (ch == '\t') count += 4;
            else break;
        }
        return count;
    }

    private static void AppendField(Paragraph paragraph, string instruction, string placeholder, string color, string size)
    {
        var props = new RunProperties(
            new Color { Val = color },
            new FontSize { Val = size },
            new FontSizeComplexScript { Val = size });
        paragraph.AppendChild(new Run(new FieldChar { FieldCharType = FieldCharValues.Begin }));
        paragraph.AppendChild(new Run(new FieldCode(instruction) { Space = SpaceProcessingModeValues.Preserve }));
        paragraph.AppendChild(new Run(new FieldChar { FieldCharType = FieldCharValues.Separate }));
        paragraph.AppendChild(new Run(props, new Text(placeholder) { Space = SpaceProcessingModeValues.Preserve }));
        paragraph.AppendChild(new Run(new FieldChar { FieldCharType = FieldCharValues.End }));
    }

    // ---------------------------------------------------------------- charts

    private static Paragraph BuildChartParagraph(MainDocumentPart main, string chartType, List<string> metricIds,
        string title, uint drawingId, DocxStylePreset preset)
    {
        var effectiveType = chartType switch
        {
            "column" => "bar",
            "donut" => "doughnut",
            _ => chartType
        };
        // Pie / doughnut charts show one series; extra metric ids would add invisible series.
        if (effectiveType is "pie" or "doughnut") metricIds = metricIds.Take(1).ToList();

        var chartPart = main.AddNewPart<ChartPart>();
        var xml = BuildChartXml(effectiveType, metricIds, title, drawingId, preset);
        using (var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml)))
            chartPart.FeedData(stream);

        var inline = new Wp.Inline(
            new Wp.Extent { Cx = 5_486_400L, Cy = 3_200_400L },
            new Wp.EffectExtent { LeftEdge = 0L, TopEdge = 0L, RightEdge = 0L, BottomEdge = 0L },
            new Wp.DocProperties { Id = drawingId, Name = "Chart " + drawingId },
            new A.Graphic(
                new A.GraphicData(
                    new C.ChartReference { Id = main.GetIdOfPart(chartPart) }
                ) { Uri = "http://schemas.openxmlformats.org/drawingml/2006/chart" }
            ))
        {
            DistanceFromTop = 0U,
            DistanceFromBottom = 0U,
            DistanceFromLeft = 0U,
            DistanceFromRight = 0U
        };
        return new Paragraph(
            new ParagraphProperties(new ParagraphStyleId { Val = "Figure" }),
            new Run(new Drawing(inline)));
    }

    private static string BuildChartXml(string chartType, IReadOnlyList<string> metricIds, string title, uint drawingId,
        DocxStylePreset preset)
    {
        var catAxisId = 100000000UL + drawingId * 10UL + 1UL;
        var valAxisId = 100000000UL + drawingId * 10UL + 2UL;
        var isPie = chartType is "pie" or "doughnut";
        var textColor = Raw(preset.TextXml);
        var borderColor = Raw(preset.BorderXml);

        var series = new StringBuilder();
        for (var index = 0; index < metricIds.Count; index++)
        {
            var column = ColumnName(index + 2);   // B, C, D ...
            var tag = "{{m:" + metricIds[index] + "}}";
            var color = Raw(preset.ChartColors[index % preset.ChartColors.Count]);
            series.Append($"""
                <c:ser>
                  <c:idx val="{index}"/>
                  <c:order val="{index}"/>
                  <c:tx>
                    <c:strRef>
                      <c:f>Sheet1!${column}$1</c:f>
                      <c:strCache>
                        <c:ptCount val="1"/>
                        <c:pt idx="0"><c:v>{XmlEscape(tag)}</c:v></c:pt>
                      </c:strCache>
                    </c:strRef>
                  </c:tx>
                """);
            // Pie / doughnut rely on varyColors, so only categorical series get an explicit colour.
            if (!isPie)
            {
                var spPr = chartType == "line"
                    ? $"""<c:spPr><a:ln w="28575" cap="rnd"><a:solidFill><a:srgbClr val="{color}"/></a:solidFill><a:round/></a:ln></c:spPr>"""
                    : $"""<c:spPr><a:solidFill><a:srgbClr val="{color}"/></a:solidFill><a:ln><a:noFill/></a:ln></c:spPr>""";
                series.Append(spPr);
            }
            if (chartType == "line")
                series.Append("""<c:marker><c:symbol val="none"/></c:marker>""");
            series.Append($"""
                  <c:cat>
                    <c:strRef>
                      <c:f>Sheet1!$A$2:$A$3</c:f>
                      <c:strCache>
                        <c:ptCount val="2"/>
                        <c:pt idx="0"><c:v>类别 1</c:v></c:pt>
                        <c:pt idx="1"><c:v>类别 2</c:v></c:pt>
                      </c:strCache>
                    </c:strRef>
                  </c:cat>
                  <c:val>
                    <c:numRef>
                      <c:f>Sheet1!${column}$2:${column}$3</c:f>
                      <c:numCache>
                        <c:formatCode>General</c:formatCode>
                        <c:ptCount val="2"/>
                        <c:pt idx="0"><c:v>0</c:v></c:pt>
                        <c:pt idx="1"><c:v>0</c:v></c:pt>
                      </c:numCache>
                    </c:numRef>
                  </c:val>
                </c:ser>
                """);
        }

        var axisLine = $"""<c:spPr><a:ln w="9525"><a:solidFill><a:srgbClr val="{borderColor}"/></a:solidFill></a:ln></c:spPr>""";
        var gridlines = $"""<c:majorGridlines><c:spPr><a:ln w="9525"><a:solidFill><a:srgbClr val="{borderColor}"/></a:solidFill></a:ln></c:spPr></c:majorGridlines>""";

        string plot;
        if (isPie)
        {
            var hole = chartType == "doughnut" ? """<c:holeSize val="50"/>""" : "";
            plot = $"""
                <c:{(chartType == "doughnut" ? "doughnutChart" : "pieChart")}>
                  <c:varyColors val="1"/>
                  {series}
                  {hole}
                </c:{(chartType == "doughnut" ? "doughnutChart" : "pieChart")}>
                """;
        }
        else
        {
            string body;
            if (chartType == "barh")
            {
                body = $"""
                    <c:barChart>
                      <c:barDir val="bar"/>
                      <c:grouping val="clustered"/>
                      <c:varyColors val="0"/>
                      {series}
                      <c:axId val="{catAxisId}"/>
                      <c:axId val="{valAxisId}"/>
                    </c:barChart>
                    """;
            }
            else if (chartType == "line")
            {
                body = $"""
                    <c:lineChart>
                      <c:grouping val="standard"/>
                      <c:varyColors val="0"/>
                      {series}
                      <c:axId val="{catAxisId}"/>
                      <c:axId val="{valAxisId}"/>
                    </c:lineChart>
                    """;
            }
            else if (chartType == "area")
            {
                body = $"""
                    <c:areaChart>
                      <c:grouping val="standard"/>
                      <c:varyColors val="0"/>
                      {series}
                      <c:axId val="{catAxisId}"/>
                      <c:axId val="{valAxisId}"/>
                    </c:areaChart>
                    """;
            }
            else
            {
                body = $"""
                    <c:barChart>
                      <c:barDir val="col"/>
                      <c:grouping val="clustered"/>
                      <c:varyColors val="0"/>
                      {series}
                      <c:axId val="{catAxisId}"/>
                      <c:axId val="{valAxisId}"/>
                    </c:barChart>
                    """;
            }
            plot = body + Environment.NewLine + $"""
                <c:catAx>
                  <c:axId val="{catAxisId}"/>
                  <c:scaling><c:orientation val="minMax"/></c:scaling>
                  <c:delete val="0"/>
                  <c:axPos val="b"/>
                  <c:majorTickMark val="out"/>
                  <c:minorTickMark val="none"/>
                  <c:tickLblPos val="nextTo"/>
                  {axisLine}
                  <c:crossAx val="{valAxisId}"/>
                  <c:crosses val="autoZero"/>
                  <c:auto val="1"/>
                  <c:lblAlgn val="ctr"/>
                  <c:lblOffset val="100"/>
                  <c:noMultiLvlLbl val="0"/>
                </c:catAx>
                <c:valAx>
                  <c:axId val="{valAxisId}"/>
                  <c:scaling><c:orientation val="minMax"/></c:scaling>
                  <c:delete val="0"/>
                  <c:axPos val="l"/>
                  {gridlines}
                  <c:numFmt formatCode="General" sourceLinked="0"/>
                  <c:majorTickMark val="out"/>
                  <c:minorTickMark val="none"/>
                  <c:tickLblPos val="nextTo"/>
                  {axisLine}
                  <c:crossAx val="{catAxisId}"/>
                  <c:crosses val="autoZero"/>
                  <c:crossBetween val="between"/>
                </c:valAx>
                """;
        }

        var chartTitle = string.IsNullOrWhiteSpace(title) ? "图表" : title.Trim();
        return $"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <c:chartSpace xmlns:c="http://schemas.openxmlformats.org/drawingml/2006/chart" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">
              <c:roundedCorners val="0"/>
              <c:chart>
                <c:title>
                  <c:tx>
                    <c:rich>
                      <a:bodyPr/>
                      <a:lstStyle/>
                      <a:p><a:r><a:rPr lang="zh-CN" sz="1200" b="1"><a:solidFill><a:srgbClr val="{textColor}"/></a:solidFill><a:latin typeface="Calibri"/><a:ea typeface="微软雅黑"/></a:rPr><a:t>{XmlEscape(chartTitle)}</a:t></a:r></a:p>
                    </c:rich>
                  </c:tx>
                  <c:overlay val="0"/>
                </c:title>
                <c:autoTitleDeleted val="0"/>
                <c:plotArea>
                  <c:layout/>
                  {plot}
                </c:plotArea>
                <c:legend>
                  <c:legendPos val="b"/>
                  <c:overlay val="0"/>
                </c:legend>
                <c:plotVisOnly val="1"/>
                <c:dispBlanksAs val="gap"/>
              </c:chart>
              <c:spPr>
                <a:noFill/>
                <a:ln><a:noFill/></a:ln>
              </c:spPr>
              <c:txPr>
                <a:bodyPr/>
                <a:lstStyle/>
                <a:p>
                  <a:pPr>
                    <a:defRPr sz="1000">
                      <a:solidFill><a:srgbClr val="{textColor}"/></a:solidFill>
                      <a:latin typeface="Calibri"/>
                      <a:ea typeface="微软雅黑"/>
                    </a:defRPr>
                  </a:pPr>
                  <a:endParaRPr lang="zh-CN"/>
                </a:p>
              </c:txPr>
            </c:chartSpace>
            """;
    }

    private static string Raw(string hex) => hex.TrimStart('#');

    private static string XmlEscape(string value) => SecurityElement.Escape(value) ?? "";

    private static string ColumnName(int column)
    {
        var name = "";
        while (column > 0)
        {
            var rem = (column - 1) % 26;
            name = (char)('A' + rem) + name;
            column = (column - 1) / 26;
        }
        return name;
    }

    // ---------------------------------------------------------------- inline text

    private static void AddInline(Paragraph paragraph, string text, bool bold = false, bool italic = false)
    {
        if (string.IsNullOrEmpty(text)) return;
        var buffer = new StringBuilder();
        void Flush()
        {
            if (buffer.Length == 0) return;
            paragraph.AppendChild(MakeRun(buffer.ToString(), bold, italic, false));
            buffer.Clear();
        }

        var i = 0;
        while (i < text.Length)
        {
            if (i + 1 < text.Length && text[i] == '*' && text[i + 1] == '*')
            {
                var end = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (end > i + 2)
                {
                    Flush();
                    AddInline(paragraph, text.Substring(i + 2, end - i - 2), true, italic);
                    i = end + 2;
                    continue;
                }
            }
            if (text[i] == '*' && !(i + 1 < text.Length && text[i + 1] == '*'))
            {
                var end = text.IndexOf('*', i + 1);
                if (end > i + 1 && !(end + 1 < text.Length && text[end + 1] == '*'))
                {
                    Flush();
                    AddInline(paragraph, text.Substring(i + 1, end - i - 1), bold, true);
                    i = end + 1;
                    continue;
                }
            }
            if (text[i] == '`')
            {
                var end = text.IndexOf('`', i + 1);
                if (end > i + 1)
                {
                    Flush();
                    paragraph.AppendChild(MakeRun(text.Substring(i + 1, end - i - 1), bold, italic, true));
                    i = end + 1;
                    continue;
                }
            }
            buffer.Append(text[i]);
            i++;
        }
        Flush();
    }

    private static Run MakeRun(string text, bool bold, bool italic, bool code)
    {
        var run = new Run();
        if (code || bold || italic)
        {
            var props = new RunProperties();
            if (code) props.AppendChild(new RunStyle { Val = "CodeChar" });
            if (bold) props.AppendChild(new Bold());
            if (italic) props.AppendChild(new Italic());
            run.AppendChild(props);
        }
        run.AppendChild(new Text(text) { Space = SpaceProcessingModeValues.Preserve });
        return run;
    }

    private static List<string> ParseRow(string line)
    {
        var text = line.Trim();
        if (text.StartsWith('|')) text = text[1..];
        if (text.EndsWith('|')) text = text[..^1];
        // Pipe characters inside a placeholder (for example {{m:m_total|#,##0}}) are format
        // separators, not Markdown cell separators. Splitting on them would tear the tag across
        // two Word table cells and leave the template with an unclosed tag.
        var cells = new List<string>();
        var current = new StringBuilder();
        var depth = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '\\' && i + 1 < text.Length && text[i + 1] == '|')
            {
                current.Append('|');
                i++;
                continue;
            }
            if (ch == '{' && i + 1 < text.Length && text[i + 1] == '{')
            {
                depth++;
                current.Append("{{");
                i++;
                continue;
            }
            if (ch == '}' && i + 1 < text.Length && text[i + 1] == '}')
            {
                if (depth > 0) depth--;
                current.Append("}}");
                i++;
                continue;
            }
            if (ch == '|' && depth == 0)
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
                continue;
            }
            current.Append(ch);
        }
        cells.Add(current.ToString().Trim());
        return cells;
    }

    // ---------------------------------------------------------------- tables

    private static Table BuildTable(List<string> header, List<List<string>> rows, DocxStylePreset preset)
    {
        var columnCount = Math.Max(header.Count, rows.Count == 0 ? 0 : rows.Max(row => row.Count));
        if (columnCount == 0) columnCount = 1;
        var widths = ComputeColumnWidths(header, rows, columnCount);

        var table = new Table(
            new TableProperties(
                new TableWidth { Width = "5000", Type = TableWidthUnitValues.Pct },
                new TableBorders(
                    new TopBorder { Val = BorderValues.Single, Size = 8U, Space = 0U, Color = preset.PrimaryXml },
                    new LeftBorder { Val = BorderValues.Nil },
                    new BottomBorder { Val = BorderValues.Single, Size = 8U, Space = 0U, Color = preset.PrimaryXml },
                    new RightBorder { Val = BorderValues.Nil },
                    new InsideHorizontalBorder { Val = BorderValues.Single, Size = 4U, Space = 0U, Color = preset.BorderXml },
                    new InsideVerticalBorder { Val = BorderValues.Nil }),
                new TableLayout { Type = TableLayoutValues.Fixed },
                new TableCellMarginDefault(
                    new TopMargin { Width = "70", Type = TableWidthUnitValues.Dxa },
                    new TableCellLeftMargin { Width = 120, Type = TableWidthValues.Dxa },
                    new BottomMargin { Width = "70", Type = TableWidthUnitValues.Dxa },
                    new TableCellRightMargin { Width = 120, Type = TableWidthValues.Dxa })),
            new TableGrid(widths.Select(width => (OpenXmlElement)new GridColumn
            {
                Width = width.ToString(CultureInfo.InvariantCulture)
            }).ToArray()));

        table.AppendChild(BuildRow(header, columnCount, widths, header: true, preset, banded: false));
        for (var r = 0; r < rows.Count; r++)
            table.AppendChild(BuildRow(rows[r], columnCount, widths, header: false, preset, banded: r % 2 == 1));
        return table;
    }

    private static int[] ComputeColumnWidths(List<string> header, List<List<string>> rows, int columnCount)
    {
        var weights = new double[columnCount];
        for (var c = 0; c < columnCount; c++)
        {
            var max = c < header.Count ? DisplayWidth(header[c]) : 0;
            foreach (var row in rows)
                if (c < row.Count) max = Math.Max(max, DisplayWidth(row[c]));
            weights[c] = Math.Clamp(max, 6, 36);
        }
        var total = weights.Sum();
        var widths = new int[columnCount];
        var used = 0;
        for (var c = 0; c < columnCount; c++)
        {
            if (c == columnCount - 1)
            {
                widths[c] = ContentWidth - used;
            }
            else
            {
                widths[c] = (int)Math.Round(ContentWidth * weights[c] / total);
                used += widths[c];
            }
        }
        return widths;
    }

    private static int DisplayWidth(string text)
    {
        var width = 0;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch)) continue;
            width += ch >= 0x2E80 ? 2 : 1;
        }
        return width;
    }

    private static TableRow BuildRow(List<string> cells, int columnCount, int[] widths, bool header,
        DocxStylePreset preset, bool banded)
    {
        var row = new TableRow();
        var rowProperties = new TableRowProperties(new CantSplit());
        if (header) rowProperties.AppendChild(new TableHeader());
        row.AppendChild(rowProperties);

        var fill = header ? preset.PrimaryXml : banded ? preset.BandXml : preset.SurfaceXml;
        for (var i = 0; i < columnCount; i++)
        {
            var text = i < cells.Count ? cells[i] : "";
            var paragraph = new Paragraph(new ParagraphProperties(
                new ParagraphStyleId { Val = header ? "TableHeader" : "TableText" }));
            AddInline(paragraph, text);
            var cellProperties = new TableCellProperties(
                new TableCellWidth
                {
                    Type = TableWidthUnitValues.Dxa,
                    Width = widths[i].ToString(CultureInfo.InvariantCulture)
                },
                new Shading { Val = ShadingPatternValues.Clear, Color = "auto", Fill = Raw(fill) },
                new TableCellVerticalAlignment { Val = TableVerticalAlignmentValues.Center });
            row.AppendChild(new TableCell(cellProperties, paragraph));
        }
        return row;
    }
}
