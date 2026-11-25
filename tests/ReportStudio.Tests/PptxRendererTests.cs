using DocumentFormat.OpenXml.Packaging;
using System.Xml.Linq;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Rendering;
using ReportStudio.Tables;
using Xunit;
using D = DocumentFormat.OpenXml.Drawing;

namespace ReportStudio.Tests;

public class PptxRendererTests
{
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/drawingml/2006/chart";

    /// <summary>Real PowerPoint file with a text placeholder, a table placeholder and a chart.</summary>
    private static string FixturePath => Path.Combine(AppContext.BaseDirectory, "fixtures", "pptx-template.pptx");

    [Fact]
    public void Fixture_is_available()
    {
        Assert.True(File.Exists(FixturePath), "缺少测试夹具：" + FixturePath);
    }

    [Fact]
    public void Replaces_text_placeholders_tables_and_charts()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_cat",
            Name = "名单",
            SourceId = TestEnv.SourceId,
            Columns = { new TableColumn { Name = "名称", Kind = "field", Field = "名称" } }
        });

        var output = env.PathOf("out.pptx");
        var xlsx = new XlsxService(env.Files);
        var renderer = new PptxRenderer(new MetricEngine(env.Store, xlsx), new TableEngine(env.Store, xlsx));
        var warnings = new List<string>();

        renderer.Render(FixturePath, output, FindMetric(env), FindTable(env),
            new Dictionary<string, string> { ["period"] = "2026Q1" }, warnings);

        Assert.DoesNotContain(warnings, w => w.Contains("PPTX处理失败"));

        using var doc = PresentationDocument.Open(output, false);
        var slidePart = doc.PresentationPart!.SlideParts.Single();
        var slide = slidePart.Slide;

        var text = string.Join("|", slide.Descendants<D.Text>().Select(t => t.Text));
        Assert.Contains("周期：2026Q1", text);
        Assert.Contains("送检：3", text);
        Assert.Contains("分类 | 值", text);
        Assert.DoesNotContain("{{", text);

        // The {{table.*}} text box became a real table.
        var frame = slide.Descendants<DocumentFormat.OpenXml.Presentation.GraphicFrame>()
            .FirstOrDefault(f => f.Graphic?.GraphicData?.GetFirstChild<D.Table>() != null);
        Assert.NotNull(frame);
        var table = frame!.Graphic!.GraphicData!.GetFirstChild<D.Table>()!;
        var rows = table.Elements<D.TableRow>().ToList();
        Assert.Equal(4, rows.Count); // header + A/B/C
        Assert.Contains("名称", string.Concat(rows[0].Descendants<D.Text>().Select(t => t.Text)));
        Assert.Contains("A", string.Concat(rows[1].Descendants<D.Text>().Select(t => t.Text)));
        Assert.Contains("C", string.Concat(rows[3].Descendants<D.Text>().Select(t => t.Text)));

        // The chart series is re-bound to the metric.
        var chartPart = slidePart.ChartParts.Single();
        using var stream = chartPart.GetStream(FileMode.Open, FileAccess.Read);
        var xml = XDocument.Load(stream);
        var seriesName = xml.Descendants(C + "ser").First().Element(C + "tx")!.Descendants(C + "v").First().Value;
        Assert.Equal("按类别计数", seriesName);

        var values = xml.Descendants(C + "numCache").Descendants(C + "pt")
            .Select(p => p.Element(C + "v")!.Value).OrderBy(v => v, StringComparer.Ordinal).ToList();
        Assert.Equal(new[] { "1", "2" }, values);

        var categories = xml.Descendants(C + "cat").Descendants(C + "pt")
            .Select(p => p.Element(C + "v")!.Value).ToList();
        Assert.Contains("甲", categories);
        Assert.Contains("乙", categories);
    }

    [Fact]
    public void Missing_metric_and_table_are_reported_instead_of_throwing()
    {
        using var env = new TestEnv();
        var output = env.PathOf("out-missing.pptx");
        var xlsx = new XlsxService(env.Files);
        var renderer = new PptxRenderer(new MetricEngine(env.Store, xlsx), new TableEngine(env.Store, xlsx));
        var warnings = new List<string>();

        renderer.Render(FixturePath, output, _ => null, _ => null, null, warnings);

        Assert.Contains(warnings, w => w.Contains("m_by_cat"));
        Assert.Contains(warnings, w => w.Contains("tbl_cat"));

        using var doc = PresentationDocument.Open(output, false);
        var text = string.Join("|", doc.PresentationPart!.SlideParts.Single().Slide.Descendants<D.Text>().Select(t => t.Text));
        Assert.Contains("[缺失度量:m_by_cat]", text);
        Assert.Contains("[缺失表格:tbl_cat]", text);
    }

    private static Func<string, MetricDefinition?> FindMetric(TestEnv env) =>
        id => env.Store.Metrics.FirstOrDefault(m => string.Equals(m.Id, id, StringComparison.OrdinalIgnoreCase));

    private static Func<string, TableDefinition?> FindTable(TestEnv env) =>
        id => env.Store.Tables.FirstOrDefault(t => string.Equals(t.Id, id, StringComparison.OrdinalIgnoreCase));
}
