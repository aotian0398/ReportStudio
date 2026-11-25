using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using ReportStudio.Data;
using ReportStudio.Docx;
using ReportStudio.Models;
using Xunit;

namespace ReportStudio.Tests;

public class TemplateScannerTests
{
    [Fact]
    public void Resolves_table_tags_against_table_definitions()
    {
        using var env = new TestEnv();
        env.Store.Tables.Add(new TableDefinition
        {
            Id = "tbl_cat",
            Name = "类别汇总",
            SourceId = TestEnv.SourceId,
            GroupBy = "类别",
            Columns = { new TableColumn { Name = "送检数", Kind = "agg", Agg = "count" } }
        });

        var path = env.PathOf("scan.docx");
        using (var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body(
                new Paragraph(new Run(new Text("{{#t:tbl_cat}}"))),
                new Paragraph(new Run(new Text("{{t:tbl_cat.类别}}"))),
                new Paragraph(new Run(new Text("{{t:tbl_cat.送检数}}"))),
                new Paragraph(new Run(new Text("{{t:tbl_cat.不存在}}")))));
            main.Document.Save();
        }

        var result = new TemplateScanner(env.Store, new XlsxService(env.Files)).Scan(path);

        var loop = Assert.Single(result.Tags, t => t.Kind == "table");
        Assert.True(loop.Resolved);
        Assert.Contains("tbl_cat", result.Datasets);

        Assert.True(Assert.Single(result.Tags, t => t.Name == "tbl_cat.类别").Resolved);
        Assert.True(Assert.Single(result.Tags, t => t.Name == "tbl_cat.送检数").Resolved);
        Assert.False(Assert.Single(result.Tags, t => t.Name == "tbl_cat.不存在").Resolved);
        Assert.Contains(result.Warnings, w => w.Contains("不存在列"));
    }

    [Fact]
    public void Still_resolves_raw_datasource_tags()
    {
        using var env = new TestEnv();
        var path = env.PathOf("raw.docx");
        using (var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body(
                new Paragraph(new Run(new Text("{{#t:ds_test}}"))),
                new Paragraph(new Run(new Text("{{t:ds_test.名称}}")))));
            main.Document.Save();
        }

        var result = new TemplateScanner(env.Store, new XlsxService(env.Files)).Scan(path);

        Assert.All(result.Tags, t => Assert.True(t.Resolved));
        Assert.Empty(result.Warnings);
    }
}
