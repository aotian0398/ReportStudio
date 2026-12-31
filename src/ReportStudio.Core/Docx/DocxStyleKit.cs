using System.Globalization;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;

namespace ReportStudio.Docx;

/// <summary>
/// Writes the Open XML support parts used by <see cref="DocxDraftBuilder"/>: a complete style
/// sheet (doc defaults, headings, callout, figure, table text, TOC entries), multilevel bullet and
/// decimal numbering, document settings (update fields on open) and a title header + paged footer.
/// Everything is derived from a <see cref="DocxStylePreset"/>, so the generated .docx looks like a
/// designed Word template rather than default black-on-white paragraphs, while ReportStudio tags
/// stay plain text inside ordinary runs.
/// </summary>
internal static class DocxStyleKit
{
    private const string W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    public static void WriteStyles(MainDocumentPart main, DocxStylePreset p)
    {
        var part = main.AddNewPart<StyleDefinitionsPart>();
        var xml = $$"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <w:styles xmlns:w="{{W}}">
              <w:docDefaults>
                <w:rPrDefault>
                  <w:rPr>
                    <w:rFonts w:ascii="Calibri" w:hAnsi="Calibri" w:eastAsia="微软雅黑" w:cs="Calibri"/>
                    <w:color w:val="{{p.TextXml}}"/>
                    <w:sz w:val="21"/>
                    <w:szCs w:val="21"/>
                    <w:lang w:val="en-US" w:eastAsia="zh-CN"/>
                  </w:rPr>
                </w:rPrDefault>
                <w:pPrDefault>
                  <w:pPr>
                    <w:spacing w:before="0" w:after="120" w:line="320" w:lineRule="auto"/>
                  </w:pPr>
                </w:pPrDefault>
              </w:docDefaults>
              <w:style w:type="paragraph" w:default="1" w:styleId="Normal">
                <w:name w:val="Normal"/>
                <w:qFormat/>
                <w:pPr>
                  <w:widowControl/>
                  <w:spacing w:before="0" w:after="120" w:line="320" w:lineRule="auto"/>
                </w:pPr>
                <w:rPr>
                  <w:rFonts w:ascii="Calibri" w:hAnsi="Calibri" w:eastAsia="微软雅黑" w:cs="Calibri"/>
                  <w:color w:val="{{p.TextXml}}"/>
                  <w:sz w:val="21"/>
                  <w:szCs w:val="21"/>
                </w:rPr>
              </w:style>
              <w:style w:type="character" w:default="1" w:styleId="DefaultParagraphFont">
                <w:name w:val="Default Paragraph Font"/>
                <w:uiPriority w:val="1"/>
                <w:semiHidden/>
                <w:unhideWhenUsed/>
              </w:style>
              <w:style w:type="table" w:default="1" w:styleId="TableNormal">
                <w:name w:val="Normal Table"/>
                <w:uiPriority w:val="99"/>
                <w:semiHidden/>
                <w:unhideWhenUsed/>
                <w:tblPr>
                  <w:tblInd w:w="0" w:type="dxa"/>
                  <w:tblCellMar>
                    <w:top w:w="0" w:type="dxa"/>
                    <w:left w:w="0" w:type="dxa"/>
                    <w:bottom w:w="0" w:type="dxa"/>
                    <w:right w:w="0" w:type="dxa"/>
                  </w:tblCellMar>
                </w:tblPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="Title">
                <w:name w:val="Title"/>
                <w:basedOn w:val="Normal"/>
                <w:next w:val="Normal"/>
                <w:uiPriority w:val="10"/>
                <w:qFormat/>
                <w:pPr>
                  <w:spacing w:before="0" w:after="80" w:line="264" w:lineRule="auto"/>
                </w:pPr>
                <w:rPr>
                  <w:b/>
                  <w:color w:val="{{p.TextXml}}"/>
                  <w:sz w:val="52"/>
                  <w:szCs w:val="52"/>
                </w:rPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="Subtitle">
                <w:name w:val="Subtitle"/>
                <w:basedOn w:val="Normal"/>
                <w:next w:val="Normal"/>
                <w:uiPriority w:val="11"/>
                <w:qFormat/>
                <w:pPr>
                  <w:spacing w:before="0" w:after="240" w:line="300" w:lineRule="auto"/>
                </w:pPr>
                <w:rPr>
                  <w:color w:val="{{p.MutedXml}}"/>
                  <w:sz w:val="24"/>
                  <w:szCs w:val="24"/>
                </w:rPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="Heading1">
                <w:name w:val="heading 1"/>
                <w:basedOn w:val="Normal"/>
                <w:next w:val="Normal"/>
                <w:uiPriority w:val="9"/>
                <w:qFormat/>
                <w:pPr>
                  <w:keepNext/>
                  <w:keepLines/>
                  <w:pageBreakBefore/>
                  <w:pBdr>
                    <w:bottom w:val="single" w:sz="12" w:space="6" w:color="{{p.PrimaryXml}}"/>
                  </w:pBdr>
                  <w:spacing w:before="240" w:after="200" w:line="300" w:lineRule="auto"/>
                  <w:outlineLvl w:val="0"/>
                </w:pPr>
                <w:rPr>
                  <w:b/>
                  <w:color w:val="{{p.PrimaryXml}}"/>
                  <w:sz w:val="40"/>
                  <w:szCs w:val="40"/>
                </w:rPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="Heading2">
                <w:name w:val="heading 2"/>
                <w:basedOn w:val="Normal"/>
                <w:next w:val="Normal"/>
                <w:uiPriority w:val="9"/>
                <w:unhideWhenUsed/>
                <w:qFormat/>
                <w:pPr>
                  <w:keepNext/>
                  <w:keepLines/>
                  <w:spacing w:before="320" w:after="140" w:line="300" w:lineRule="auto"/>
                  <w:outlineLvl w:val="1"/>
                </w:pPr>
                <w:rPr>
                  <w:b/>
                  <w:color w:val="{{p.PrimaryXml}}"/>
                  <w:sz w:val="28"/>
                  <w:szCs w:val="28"/>
                </w:rPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="Heading3">
                <w:name w:val="heading 3"/>
                <w:basedOn w:val="Normal"/>
                <w:next w:val="Normal"/>
                <w:uiPriority w:val="9"/>
                <w:unhideWhenUsed/>
                <w:qFormat/>
                <w:pPr>
                  <w:keepNext/>
                  <w:keepLines/>
                  <w:spacing w:before="240" w:after="100" w:line="300" w:lineRule="auto"/>
                  <w:outlineLvl w:val="2"/>
                </w:pPr>
                <w:rPr>
                  <w:b/>
                  <w:color w:val="{{p.TextXml}}"/>
                  <w:sz w:val="24"/>
                  <w:szCs w:val="24"/>
                </w:rPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="Heading4">
                <w:name w:val="heading 4"/>
                <w:basedOn w:val="Normal"/>
                <w:next w:val="Normal"/>
                <w:uiPriority w:val="9"/>
                <w:unhideWhenUsed/>
                <w:qFormat/>
                <w:pPr>
                  <w:keepNext/>
                  <w:keepLines/>
                  <w:spacing w:before="200" w:after="80" w:line="300" w:lineRule="auto"/>
                  <w:outlineLvl w:val="3"/>
                </w:pPr>
                <w:rPr>
                  <w:b/>
                  <w:color w:val="{{p.MutedXml}}"/>
                  <w:sz w:val="22"/>
                  <w:szCs w:val="22"/>
                </w:rPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="TOCHeading">
                <w:name w:val="TOC Heading"/>
                <w:basedOn w:val="Normal"/>
                <w:next w:val="Normal"/>
                <w:uiPriority w:val="39"/>
                <w:unhideWhenUsed/>
                <w:qFormat/>
                <w:pPr>
                  <w:spacing w:before="0" w:after="240" w:line="300" w:lineRule="auto"/>
                </w:pPr>
                <w:rPr>
                  <w:b/>
                  <w:color w:val="{{p.PrimaryXml}}"/>
                  <w:sz w:val="36"/>
                  <w:szCs w:val="36"/>
                </w:rPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="TOC1">
                <w:name w:val="toc 1"/>
                <w:basedOn w:val="Normal"/>
                <w:next w:val="Normal"/>
                <w:uiPriority w:val="39"/>
                <w:unhideWhenUsed/>
                <w:pPr>
                  <w:tabs>
                    <w:tab w:val="right" w:leader="dot" w:pos="9026"/>
                  </w:tabs>
                  <w:spacing w:before="80" w:after="40" w:line="300" w:lineRule="auto"/>
                </w:pPr>
                <w:rPr>
                  <w:b/>
                  <w:color w:val="{{p.TextXml}}"/>
                </w:rPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="TOC2">
                <w:name w:val="toc 2"/>
                <w:basedOn w:val="Normal"/>
                <w:next w:val="Normal"/>
                <w:uiPriority w:val="39"/>
                <w:unhideWhenUsed/>
                <w:pPr>
                  <w:tabs>
                    <w:tab w:val="right" w:leader="dot" w:pos="9026"/>
                  </w:tabs>
                  <w:spacing w:before="40" w:after="40" w:line="300" w:lineRule="auto"/>
                  <w:ind w:left="240"/>
                </w:pPr>
                <w:rPr>
                  <w:color w:val="{{p.TextXml}}"/>
                </w:rPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="TOC3">
                <w:name w:val="toc 3"/>
                <w:basedOn w:val="Normal"/>
                <w:next w:val="Normal"/>
                <w:uiPriority w:val="39"/>
                <w:unhideWhenUsed/>
                <w:pPr>
                  <w:tabs>
                    <w:tab w:val="right" w:leader="dot" w:pos="9026"/>
                  </w:tabs>
                  <w:spacing w:before="40" w:after="40" w:line="300" w:lineRule="auto"/>
                  <w:ind w:left="480"/>
                </w:pPr>
                <w:rPr>
                  <w:color w:val="{{p.MutedXml}}"/>
                </w:rPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="BodyText">
                <w:name w:val="Body Text"/>
                <w:basedOn w:val="Normal"/>
                <w:next w:val="BodyText"/>
                <w:qFormat/>
                <w:pPr>
                  <w:spacing w:before="0" w:after="120" w:line="320" w:lineRule="auto"/>
                  <w:ind w:firstLine="420" w:firstLineChars="200"/>
                </w:pPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="ListParagraph">
                <w:name w:val="List Paragraph"/>
                <w:basedOn w:val="Normal"/>
                <w:uiPriority w:val="34"/>
                <w:qFormat/>
                <w:pPr>
                  <w:spacing w:before="0" w:after="80" w:line="300" w:lineRule="auto"/>
                </w:pPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="Callout">
                <w:name w:val="Callout"/>
                <w:basedOn w:val="Normal"/>
                <w:next w:val="Normal"/>
                <w:qFormat/>
                <w:pPr>
                  <w:pBdr>
                    <w:left w:val="single" w:sz="24" w:space="8" w:color="{{p.PrimaryXml}}"/>
                  </w:pBdr>
                  <w:shd w:val="clear" w:color="auto" w:fill="{{p.BandXml}}"/>
                  <w:spacing w:before="160" w:after="160" w:line="300" w:lineRule="auto"/>
                  <w:ind w:left="220" w:right="120"/>
                </w:pPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="Figure">
                <w:name w:val="Figure"/>
                <w:basedOn w:val="Normal"/>
                <w:next w:val="Normal"/>
                <w:qFormat/>
                <w:pPr>
                  <w:keepLines/>
                  <w:pBdr>
                    <w:top w:val="single" w:sz="4" w:space="8" w:color="{{p.BorderXml}}"/>
                    <w:left w:val="single" w:sz="4" w:space="8" w:color="{{p.BorderXml}}"/>
                    <w:bottom w:val="single" w:sz="4" w:space="8" w:color="{{p.BorderXml}}"/>
                    <w:right w:val="single" w:sz="4" w:space="8" w:color="{{p.BorderXml}}"/>
                  </w:pBdr>
                  <w:shd w:val="clear" w:color="auto" w:fill="{{p.SurfaceXml}}"/>
                  <w:spacing w:before="200" w:after="140" w:line="240" w:lineRule="auto"/>
                  <w:jc w:val="center"/>
                </w:pPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="Caption">
                <w:name w:val="caption"/>
                <w:basedOn w:val="Normal"/>
                <w:next w:val="Normal"/>
                <w:uiPriority w:val="35"/>
                <w:unhideWhenUsed/>
                <w:qFormat/>
                <w:pPr>
                  <w:spacing w:before="60" w:after="200" w:line="260" w:lineRule="auto"/>
                  <w:jc w:val="center"/>
                </w:pPr>
                <w:rPr>
                  <w:color w:val="{{p.MutedXml}}"/>
                  <w:sz w:val="18"/>
                  <w:szCs w:val="18"/>
                </w:rPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="TableText">
                <w:name w:val="Table Text"/>
                <w:basedOn w:val="Normal"/>
                <w:qFormat/>
                <w:pPr>
                  <w:spacing w:before="40" w:after="40" w:line="280" w:lineRule="auto"/>
                </w:pPr>
                <w:rPr>
                  <w:color w:val="{{p.TextXml}}"/>
                  <w:sz w:val="19"/>
                  <w:szCs w:val="19"/>
                </w:rPr>
              </w:style>
              <w:style w:type="paragraph" w:styleId="TableHeader">
                <w:name w:val="Table Header"/>
                <w:basedOn w:val="Normal"/>
                <w:qFormat/>
                <w:pPr>
                  <w:spacing w:before="40" w:after="40" w:line="280" w:lineRule="auto"/>
                </w:pPr>
                <w:rPr>
                  <w:b/>
                  <w:color w:val="ffffff"/>
                  <w:sz w:val="19"/>
                  <w:szCs w:val="19"/>
                </w:rPr>
              </w:style>
              <w:style w:type="character" w:styleId="CodeChar">
                <w:name w:val="Code Char"/>
                <w:basedOn w:val="DefaultParagraphFont"/>
                <w:rPr>
                  <w:rFonts w:ascii="Consolas" w:hAnsi="Consolas" w:eastAsia="微软雅黑" w:cs="Consolas"/>
                  <w:color w:val="{{p.TextXml}}"/>
                  <w:sz w:val="19"/>
                  <w:szCs w:val="19"/>
                  <w:shd w:val="clear" w:color="auto" w:fill="{{p.BandXml}}"/>
                </w:rPr>
              </w:style>
            </w:styles>
            """;
        Feed(part, xml);
    }

    public static void WriteNumbering(MainDocumentPart main, IReadOnlyList<OrderedListStart> orderedLists)
    {
        var part = main.AddNewPart<NumberingDefinitionsPart>();
        var xml = new StringBuilder();
        xml.Append($$"""
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <w:numbering xmlns:w="{{W}}">
              <w:abstractNum w:abstractNumId="0">
                <w:multiLevelType w:val="hybridMultilevel"/>
            """);
        var bullets = new[] { "•", "o", "▪" };
        for (var level = 0; level < 9; level++)
        {
            var left = 420 * (level + 1);
            var bullet = bullets[level % bullets.Length];
            var font = level % bullets.Length == 1 ? "Courier New" : "Arial";
            xml.Append($"""
                <w:lvl w:ilvl="{level}">
                  <w:start w:val="1"/>
                  <w:numFmt w:val="bullet"/>
                  <w:lvlText w:val="{bullet}"/>
                  <w:lvlJc w:val="left"/>
                  <w:pPr>
                    <w:ind w:left="{left}" w:hanging="420"/>
                  </w:pPr>
                  <w:rPr>
                    <w:rFonts w:ascii="{font}" w:hAnsi="{font}" w:hint="default"/>
                  </w:rPr>
                </w:lvl>
                """);
        }
        xml.Append("""
              </w:abstractNum>
              <w:abstractNum w:abstractNumId="1">
                <w:multiLevelType w:val="hybridMultilevel"/>
            """);
        for (var level = 0; level < 9; level++)
        {
            var left = 420 * (level + 1);
            xml.Append($"""
                <w:lvl w:ilvl="{level}">
                  <w:start w:val="1"/>
                  <w:numFmt w:val="decimal"/>
                  <w:lvlText w:val="%{level + 1}."/>
                  <w:lvlJc w:val="left"/>
                  <w:pPr>
                    <w:ind w:left="{left}" w:hanging="420"/>
                  </w:pPr>
                </w:lvl>
                """);
        }
        xml.Append("""
              </w:abstractNum>
              <w:num w:numId="1">
                <w:abstractNumId w:val="0"/>
              </w:num>
            """);
        foreach (var list in orderedLists)
        {
            xml.Append($"""
                <w:num w:numId="{list.NumId}">
                  <w:abstractNumId w:val="1"/>
                  <w:lvlOverride w:ilvl="{list.Level}">
                    <w:startOverride w:val="{list.Start}"/>
                  </w:lvlOverride>
                </w:num>
                """);
        }
        xml.Append("</w:numbering>");
        Feed(part, xml.ToString());
    }

    public static void WriteSettings(MainDocumentPart main)
    {
        var part = main.AddNewPart<DocumentSettingsPart>();
        part.Settings = new Settings(new UpdateFieldsOnOpen { Val = true });
        part.Settings.Save();
    }

    /// <summary>Creates the header (document title, right aligned) and footer (第 X 页 / 共 Y 页).</summary>
    public static (string HeaderId, string FooterId) WriteHeaderFooter(MainDocumentPart main, string title,
        DocxStylePreset p)
    {
        var headerPart = main.AddNewPart<HeaderPart>();
        var headerParagraph = new Paragraph(
            new ParagraphProperties(
                new ParagraphStyleId { Val = "Normal" },
                new ParagraphBorders(new BottomBorder
                {
                    Val = BorderValues.Single, Size = 4U, Space = 4U, Color = p.BorderXml
                }),
                new SpacingBetweenLines { Before = "0", After = "0", Line = "240", LineRule = LineSpacingRuleValues.Auto },
                new Justification { Val = JustificationValues.Right }),
            new Run(
                new RunProperties(new Color { Val = p.MutedXml }, new FontSize { Val = "17" }, new FontSizeComplexScript { Val = "17" }),
                new Text(title) { Space = SpaceProcessingModeValues.Preserve }));
        headerPart.Header = new Header(headerParagraph);
        headerPart.Header.Save();

        var footerPart = main.AddNewPart<FooterPart>();
        var footerParagraph = new Paragraph(
            new ParagraphProperties(
                new ParagraphStyleId { Val = "Normal" },
                new SpacingBetweenLines { Before = "0", After = "0", Line = "240", LineRule = LineSpacingRuleValues.Auto },
                new Justification { Val = JustificationValues.Center }));
        AppendText(footerParagraph, "第 ", p.MutedXml);
        AppendField(footerParagraph, " PAGE ", "1", p.MutedXml);
        AppendText(footerParagraph, " 页 / 共 ", p.MutedXml);
        AppendField(footerParagraph, " NUMPAGES ", "1", p.MutedXml);
        AppendText(footerParagraph, " 页", p.MutedXml);
        footerPart.Footer = new Footer(footerParagraph);
        footerPart.Footer.Save();

        return (main.GetIdOfPart(headerPart), main.GetIdOfPart(footerPart));
    }

    private static void AppendText(Paragraph paragraph, string text, string color)
    {
        paragraph.AppendChild(new Run(
            new RunProperties(new Color { Val = color }, new FontSize { Val = "17" }, new FontSizeComplexScript { Val = "17" }),
            new Text(text) { Space = SpaceProcessingModeValues.Preserve }));
    }

    private static void AppendField(Paragraph paragraph, string instruction, string placeholder, string color)
    {
        var props = new RunProperties(new Color { Val = color }, new FontSize { Val = "17" }, new FontSizeComplexScript { Val = "17" });
        paragraph.AppendChild(new Run(new FieldChar { FieldCharType = FieldCharValues.Begin }));
        paragraph.AppendChild(new Run(new FieldCode(instruction) { Space = SpaceProcessingModeValues.Preserve }));
        paragraph.AppendChild(new Run(new FieldChar { FieldCharType = FieldCharValues.Separate }));
        paragraph.AppendChild(new Run((RunProperties)props.CloneNode(true), new Text(placeholder)));
        paragraph.AppendChild(new Run(new FieldChar { FieldCharType = FieldCharValues.End }));
    }

    private static void Feed(OpenXmlPart part, string xml)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        part.FeedData(stream);
    }
}

/// <summary>Start marker of one Markdown ordered list; each list gets its own numbering instance.</summary>
internal readonly record struct OrderedListStart(int NumId, int Level, int Start);
