using System.Globalization;
using System.Text;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Validation;
using DocumentFormat.OpenXml.Wordprocessing;
using ReportStudio.Data;
using ReportStudio.Docx;
using ReportStudio.Metrics;
using Xunit;

namespace ReportStudio.Tests;

public class ChartUpdaterTests
{
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";

    [Fact]
    public void Ties_series_to_metric_and_applies_the_tag_format()
    {
        var (values, formatCode, seriesName, warnings) = RenderChart("{{m:m_by_cat|0.00%}}", "General", "m_by_cat");

        Assert.Empty(warnings);
        Assert.Equal(new[] { 1d, 2d }, values.OrderBy(v => v));
        Assert.Equal("0.00%", formatCode);
        Assert.Equal("按类别计数", seriesName);
    }

    [Fact]
    public void Falls_back_to_the_metric_format()
    {
        var (_, formatCode, _, _) = RenderChart("{{m:m_by_cat}}", "General", "m_by_cat");
        Assert.Equal("#,##0", formatCode);
    }

    [Fact]
    public void Keeps_the_template_format_when_nothing_is_configured()
    {
        var (_, formatCode, _, _) = RenderChart("{{m:m_cat_plain}}", "0.0", "m_cat_plain");
        Assert.Equal("0.0", formatCode);
    }

    [Fact]
    public void Warns_when_the_metric_is_not_a_series()
    {
        var (_, _, _, warnings) = RenderChart("{{m:m_count}}", "General", "m_count");
        Assert.Contains(warnings, w => w.Contains("不是序列度量"));
    }

    [Fact]
    public void Draft_builder_chart_directive_creates_a_native_chart_that_the_updater_fills()
    {
        using var env = new TestEnv();
        var path = env.PathOf("draft-chart.docx");
        var markdown = "# 月度报告\n\n{{chart:bar|m_by_cat|类别数量}}\n\n结尾段落";
        File.WriteAllBytes(path, DocxDraftBuilder.Build("月度报告", markdown));

        using (var document = WordprocessingDocument.Open(path, true))
        {
            Assert.Single(document.MainDocumentPart!.ChartParts);
            var errors = new OpenXmlValidator(FileFormatVersions.Office2019).Validate(document).ToList();
            Assert.Empty(errors);
        }

        var engine = new MetricEngine(env.Store, new XlsxService(env.Files));
        var warnings = new List<string>();
        using (var document = WordprocessingDocument.Open(path, true))
        using (var db = new DuckDbSession())
        {
            var changed = ChartUpdater.Apply(document, env.Store, engine, db, null, warnings);
            Assert.Equal(1, changed);
        }
        Assert.Empty(warnings);

        using var read = WordprocessingDocument.Open(path, false);
        var chart = read.MainDocumentPart!.ChartParts.Single();
        using var chartStream = chart.GetStream(FileMode.Open, FileAccess.Read);
        var xml = XDocument.Load(chartStream);
        var values = xml.Descendants(C + "numCache").Descendants(C + "pt")
            .Select(pt => double.Parse(pt.Element(C + "v")!.Value, CultureInfo.InvariantCulture))
            .OrderBy(v => v)
            .ToList();
        Assert.Equal(new[] { 1d, 2d }, values);
        Assert.Equal(new[] { "甲", "乙" }, xml.Descendants(C + "strCache").Descendants(C + "v")
            .Select(v => v.Value).Where(v => v is "甲" or "乙").OrderBy(v => v).ToList());
        Assert.Equal("按类别计数", xml.Descendants(C + "ser").First().Element(C + "tx")!.Descendants(C + "v").First().Value);
    }

    [Theory]
    [InlineData("barh", "barChart")]
    [InlineData("line", "lineChart")]
    [InlineData("area", "areaChart")]
    [InlineData("pie", "pieChart")]
    [InlineData("doughnut", "doughnutChart")]
    public void Draft_builder_supports_each_chart_type(string chartType, string expectedElement)
    {
        using var env = new TestEnv();
        var path = env.PathOf($"draft-{chartType}.docx");
        File.WriteAllBytes(path, DocxDraftBuilder.Build("图表", $"{{{{chart:{chartType}|m_by_cat|标题}}}}"));

        using var document = WordprocessingDocument.Open(path, true);
        Assert.Single(document.MainDocumentPart!.ChartParts);
        Assert.Empty(new OpenXmlValidator(FileFormatVersions.Office2019).Validate(document));
        using var stream = document.MainDocumentPart!.ChartParts.Single().GetStream(FileMode.Open, FileAccess.Read);
        var xml = XDocument.Load(stream);
        Assert.Contains(xml.Descendants(), element => element.Name.LocalName == expectedElement);
    }

    [Fact]
    public void Draft_builder_multi_series_chart_creates_one_series_per_metric()
    {
        var bytes = DocxDraftBuilder.Build("趋势", "{{chart:line|m_by_cat,m_cat_plain|按类别}}");
        using var stream = new MemoryStream(bytes);
        using var document = WordprocessingDocument.Open(stream, false);
        Assert.Empty(new OpenXmlValidator(FileFormatVersions.Office2019).Validate(document));
        var chartStream = document.MainDocumentPart!.ChartParts.Single().GetStream(FileMode.Open, FileAccess.Read);
        var xml = XDocument.Load(chartStream);
        var names = xml.Descendants(C + "ser")
            .Select(ser => ser.Element(C + "tx")!.Descendants(C + "v").First().Value)
            .ToList();
        Assert.Equal(new[] { "{{m:m_by_cat}}", "{{m:m_cat_plain}}" }, names);
    }

    /// <summary>Creates a docx with one chart part and runs the updater over it.</summary>
    private static (List<double> Values, string FormatCode, string SeriesName, List<string> Warnings) RenderChart(
        string seriesName, string existingFormatCode, string metricId)
    {
        using var env = new TestEnv();
        var path = env.PathOf("chart.docx");

        using (var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body(new Paragraph(new Run(new Text("chart")))));
            var chartPart = main.AddNewPart<ChartPart>();
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(ChartXml(seriesName, existingFormatCode)));
            chartPart.FeedData(stream);
            main.Document.Save();
        }

        var engine = new MetricEngine(env.Store, new XlsxService(env.Files));
        var warnings = new List<string>();
        using (var document = WordprocessingDocument.Open(path, true))
        using (var db = new DuckDbSession())
        {
            ChartUpdater.Apply(document, env.Store, engine, db, null, warnings);
        }

        using var read = WordprocessingDocument.Open(path, false);
        var chart = read.MainDocumentPart!.ChartParts.Single();
        using var chartStream = chart.GetStream(FileMode.Open, FileAccess.Read);
        var xml = XDocument.Load(chartStream);

        var values = xml.Descendants(C + "numCache").Descendants(C + "pt")
            .Select(pt => double.Parse(pt.Element(C + "v")!.Value, System.Globalization.CultureInfo.InvariantCulture))
            .ToList();
        var formatCode = xml.Descendants(C + "formatCode").FirstOrDefault()?.Value ?? "";
        var name = xml.Descendants(C + "ser").First().Element(C + "tx")!.Descendants(C + "v").First().Value;

        return (values, formatCode, name, warnings);
    }

    private static string ChartXml(string seriesName, string formatCode) => """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <c:chartSpace xmlns:c="http://schemas.openxmlformats.org/drawingml/2006/chart" xmlns:a="http://schemas.openxmlformats.org/drawingml/2006/main">
          <c:chart>
            <c:plotArea>
              <c:barChart>
                <c:ser>
                  <c:idx val="0"/>
                  <c:order val="0"/>
                  <c:tx>
                    <c:strRef>
                      <c:f>Sheet1!$B$1</c:f>
                      <c:strCache>
                        <c:ptCount val="1"/>
                        <c:pt idx="0"><c:v>@SERIES@</c:v></c:pt>
                      </c:strCache>
                    </c:strRef>
                  </c:tx>
                  <c:cat>
                    <c:strRef>
                      <c:f>Sheet1!$A$2:$A$3</c:f>
                      <c:strCache>
                        <c:ptCount val="2"/>
                        <c:pt idx="0"><c:v>旧甲</c:v></c:pt>
                        <c:pt idx="1"><c:v>旧乙</c:v></c:pt>
                      </c:strCache>
                    </c:strRef>
                  </c:cat>
                  <c:val>
                    <c:numRef>
                      <c:f>Sheet1!$B$2:$B$3</c:f>
                      <c:numCache>
                        <c:formatCode>@FORMAT@</c:formatCode>
                        <c:ptCount val="2"/>
                        <c:pt idx="0"><c:v>9</c:v></c:pt>
                        <c:pt idx="1"><c:v>9</c:v></c:pt>
                      </c:numCache>
                    </c:numRef>
                  </c:val>
                </c:ser>
              </c:barChart>
            </c:plotArea>
          </c:chart>
        </c:chartSpace>
        """
        .Replace("@SERIES@", seriesName)
        .Replace("@FORMAT@", formatCode);
}
