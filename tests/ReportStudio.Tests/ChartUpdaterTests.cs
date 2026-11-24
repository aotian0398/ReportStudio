using System.Text;
using System.Xml.Linq;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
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

        var engine = new MetricEngine(env.Store, new XlsxService(env.Paths));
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
