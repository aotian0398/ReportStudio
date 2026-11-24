using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using ReportStudio.Data;
using ReportStudio.Docx;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Rendering;
using ReportStudio.Tables;
using ReportStudio.Tenancy;
using Xunit;

namespace ReportStudio.Tests;

public class SnapshotRenderTests
{
    private static DocxRenderer Renderer(TestEnv env)
    {
        var xlsx = new XlsxService(env.Paths);
        return new DocxRenderer(env.Store, xlsx, new MetricEngine(env.Store, xlsx), new TableEngine(env.Store, xlsx));
    }

    private static ReportSnapshot PreviousSnapshot()
    {
        var snapshot = new ReportSnapshot
        {
            Id = "snap_prev",
            TemplateId = "tpl_test",
            TemplateName = "模板",
            Period = new PeriodInfo
            {
                Key = "2026-W45",
                Start = new DateTime(2026, 11, 9),
                End = new DateTime(2026, 11, 15),
                Granularity = "week"
            }
        };
        snapshot.Metrics["m_count"] = new SnapshotMetric { Name = "记录数", Value = 2d, Display = "2" };
        return snapshot;
    }

    private static (string Text, List<string> Warnings, RenderTrace Trace) Render(TestEnv env, SnapshotContext context)
    {
        var path = env.PathOf("snapshot-tags.docx");
        var lines = new[]
        {
            "上期：{{prev:m:m_count}}",
            "变化：{{prevDiff:m:m_count}}",
            "变化率：{{prevPct:m:m_count|0.00%}}",
            "同比：{{yoy:m:m_count}}",
            "无前缀：{{prev:m_count}}"
        };

        using (var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            var body = new Body();
            foreach (var line in lines)
                body.Append(new Paragraph(new Run(new Text(line))));
            main.Document = new Document(body);
            main.Document.Save();
        }

        var warnings = new List<string>();
        var trace = new RenderTrace();
        var bytes = Renderer(env).Render(path, new Dictionary<string, string>(), warnings, trace, context);

        using var stream = new MemoryStream(bytes);
        using var result = WordprocessingDocument.Open(stream, false);
        var text = string.Join("|", result.MainDocumentPart!.Document.Body!.Descendants<Text>().Select(t => t.Text));
        return (text, warnings, trace);
    }

    [Fact]
    public void Renders_previous_values_differences_and_rates()
    {
        using var env = new TestEnv();
        var context = new SnapshotContext { Previous = PreviousSnapshot() };

        var (text, warnings, trace) = Render(env, context);

        Assert.Contains("上期：2", text);
        Assert.Contains("变化：1", text);
        Assert.Contains("变化率：50.00%", text);
        Assert.Contains("无前缀：2", text);
        Assert.DoesNotContain(warnings, w => w.Contains("未找到上一期"));
        Assert.True(trace.Metrics.ContainsKey("m_count"));
    }

    [Fact]
    public void Missing_snapshots_render_empty_with_warnings()
    {
        using var env = new TestEnv();

        var (text, warnings, _) = Render(env, SnapshotContext.Empty);

        Assert.Contains("上期：|", text);
        Assert.Contains(warnings, w => w.Contains("环比"));
        Assert.Contains(warnings, w => w.Contains("同比"));
    }

    [Fact]
    public void Snapshot_without_the_metric_warns()
    {
        using var env = new TestEnv();
        var snapshot = PreviousSnapshot();
        snapshot.Metrics.Clear();
        var context = new SnapshotContext { Previous = snapshot };

        var (_, warnings, _) = Render(env, context);

        Assert.Contains(warnings, w => w.Contains("中没有度量值"));
    }
}
