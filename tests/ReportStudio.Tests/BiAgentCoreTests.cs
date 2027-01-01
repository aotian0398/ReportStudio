using System.Globalization;
using System.Text;
using System.Text.Json;
using ReportStudio.BiAgent;
using ReportStudio.Data;
using ReportStudio.Models;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>Standalone BI agent: knowledge base, database tools, artifact persistence and report rendering.</summary>
public class BiAgentCoreTests
{
    [Fact]
    public async Task Knowledge_base_hybrid_search_indexes_embeds_and_updates()
    {
        var root = BiAgentTestKit.NewWorkspace();
        try
        {
            BiAgentTestKit.WriteKnowledge(root, "glossary.md",
                "# 销售口径\n\nGMV 指订单金额之和，不含退款。\n\n## 月报规范\n\n月报默认取数据中最新完整自然月。\n");
            BiAgentTestKit.WriteKnowledge(root, "shipping.md",
                "# 物流时效\n\n配送时效按签收时间减发货时间计算。\n");
            var embedding = new FakeEmbeddingClient();
            var workspace = BiWorkspace.Open(root, new BiConfig(), embeddingClient: embedding);

            Assert.True(await workspace.Knowledge.SyncAsync());
            var status = workspace.Knowledge.GetStatus();
            Assert.Equal(2, status.TotalDocuments);
            Assert.True(status.EmbeddingConfigured);
            Assert.Equal(status.TotalChunks, status.EmbeddedChunks);
            Assert.True(embedding.Calls > 0);
            Assert.All(workspace.Knowledge.ListDocuments(), doc => Assert.True(doc.Embedded));

            var keyword = await workspace.Knowledge.SearchAsync("GMV 口径", 5, "keyword");
            Assert.NotEmpty(keyword.Hits);
            Assert.Equal("glossary.md", keyword.Hits[0].Path);
            Assert.Contains("订单金额", keyword.Hits[0].Content);

            // Two-character Chinese keyword needs the LIKE fallback (trigram FTS needs >= 3 chars).
            var twoChar = await workspace.Knowledge.SearchAsync("退款", 5, "keyword");
            Assert.Contains(twoChar.Hits, hit => hit.Path == "glossary.md");

            // Semantic retrieval finds the sales glossary for a query with no literal overlap.
            var semantic = await workspace.Knowledge.SearchAsync("收入怎么计算", 5, "semantic");
            Assert.True(semantic.EmbeddingUsed);
            Assert.NotEmpty(semantic.Hits);
            Assert.Equal("glossary.md", semantic.Hits[0].Path);

            var hybridShipping = await workspace.Knowledge.SearchAsync("发货后多久签收", 5, "hybrid");
            Assert.NotEmpty(hybridShipping.Hits);
            Assert.Equal("shipping.md", hybridShipping.Hits[0].Path);

            // Updating a document replaces its chunks.
            BiAgentTestKit.WriteKnowledge(root, "glossary.md",
                "# 销售口径\n\nGMV 指含税订单金额之和。\n\n退货率 = 退货单数 / 订单总数。\n");
            Assert.True(await workspace.Knowledge.SyncAsync());
            var refreshed = await workspace.Knowledge.SearchAsync("退货率", 5, "keyword");
            Assert.NotEmpty(refreshed.Hits);
            Assert.Contains("退货单数", refreshed.Hits[0].Content);
            Assert.DoesNotContain(refreshed.Hits, hit => hit.Content.Contains("月报默认"));

            // kb_read pages through the extracted text with line numbers.
            var readTool = KnowledgeTools.Create(workspace).Single(tool => tool.Name == "kb_read");
            var (read, readDoc) = await BiAgentTestKit.CallTool(readTool, """{"path":"glossary.md","offset":1,"limit":3}""");
            readDoc.Dispose();
            Assert.True(read.Ok);
            Assert.Contains("1: # 销售口径", read.Content);

            // kb_write stores a note and indexes it immediately.
            var writeTool = KnowledgeTools.Create(workspace).Single(tool => tool.Name == "kb_write");
            var (write, writeDoc) = await BiAgentTestKit.CallTool(writeTool,
                """{"title":"毛利率口径","content":"毛利率 = (收入 - 成本) / 收入。财务部确认。"}""");
            writeDoc.Dispose();
            Assert.True(write.Ok, write.Content);
            var noteHit = await workspace.Knowledge.SearchAsync("毛利率", 5, "keyword");
            Assert.NotEmpty(noteHit.Hits);
            Assert.StartsWith("notes/", noteHit.Hits[0].Path);
            Assert.Contains("财务部确认", noteHit.Hits[0].Content);

            // Deleting a document removes it from disk and the index.
            Assert.True(workspace.Knowledge.DeleteDocument("shipping.md"));
            Assert.DoesNotContain(workspace.Knowledge.ListDocuments(), doc => doc.Path == "shipping.md");
            var afterDelete = await workspace.Knowledge.SearchAsync("配送时效", 5, "hybrid");
            Assert.DoesNotContain(afterDelete.Hits, hit => hit.Path == "shipping.md");
        }
        finally
        {
            BiAgentTestKit.TryDelete(root);
        }
    }

    [Fact]
    public async Task Knowledge_base_degrades_to_keyword_without_embedding()
    {
        var root = BiAgentTestKit.NewWorkspace();
        try
        {
            BiAgentTestKit.WriteKnowledge(root, "glossary.md", "# 销售口径\n\nGMV 指订单金额之和。\n");
            var workspace = BiWorkspace.Open(root, new BiConfig());
            Assert.True(await workspace.Knowledge.SyncAsync());
            var status = workspace.Knowledge.GetStatus();
            Assert.False(status.EmbeddingConfigured);
            Assert.Equal(0, status.EmbeddedChunks);

            var result = await workspace.Knowledge.SearchAsync("GMV", 5, "hybrid");
            Assert.False(result.EmbeddingUsed);
            Assert.NotNull(result.Warning);
            Assert.NotEmpty(result.Hits);
            Assert.Equal("glossary.md", result.Hits[0].Path);
            Assert.Contains("订单金额", result.Hits[0].Content);
        }
        finally
        {
            BiAgentTestKit.TryDelete(root);
        }
    }

    [Fact]
    public void Chunk_text_splits_long_documents_and_tracks_headings()
    {
        var markdown = new StringBuilder("# 年度报告\n\n");
        for (var i = 0; i < 60; i++) markdown.AppendLine($"第 {i} 行经营分析内容，包含收入与成本的说明文字。");
        markdown.AppendLine("\n## 附录\n\n附录说明。");
        var chunks = KnowledgeBase.ChunkText(markdown.ToString());
        Assert.True(chunks.Count > 1);
        Assert.All(chunks, chunk => Assert.InRange(chunk.Content.Length, 1, 1400));
        Assert.Contains(chunks, chunk => chunk.Heading.Contains("附录"));
        Assert.Contains(chunks, chunk => chunk.Content.Contains("第 0 行"));
    }

    [Fact]
    public async Task Database_tools_support_read_only_exploration_and_datasource_registration()
    {
        var root = BiAgentTestKit.NewWorkspace();
        try
        {
            var dbPath = BiAgentTestKit.CreateSalesDatabase(root);
            var workspace = BiWorkspace.Open(root, new BiConfig());
            workspace.Store.Save(new DatabaseConnection
            {
                Id = "sales", Name = "销售库", Type = "sqlite", FilePath = dbPath
            });
            var tools = DatabaseTools.Create(workspace);

            var list = await BiAgentTestKit.CallTool(tools.Single(t => t.Name == "db_list_tables"), """{"connection":"sales"}""");
            list.Document.Dispose();
            Assert.True(list.Result.Ok, list.Result.Content);
            Assert.Contains("orders", list.Result.Content);
            Assert.Contains("customers", list.Result.Content);
            Assert.DoesNotContain("sqlite_", list.Result.Content);

            var filtered = await BiAgentTestKit.CallTool(tools.Single(t => t.Name == "db_list_tables"),
                """{"connection":"sales","search":"ord"}""");
            filtered.Document.Dispose();
            Assert.Contains("orders", filtered.Result.Content);
            Assert.DoesNotContain("customers", filtered.Result.Content);

            var describe = await BiAgentTestKit.CallTool(tools.Single(t => t.Name == "db_describe_table"),
                """{"connection":"sales","table":"orders"}""");
            describe.Document.Dispose();
            Assert.True(describe.Result.Ok, describe.Result.Content);
            Assert.Contains("region", describe.Result.Content);
            Assert.Contains("amount", describe.Result.Content);
            Assert.Contains("\"rowCount\":5", describe.Result.Content);

            var sample = await BiAgentTestKit.CallTool(tools.Single(t => t.Name == "db_sample_rows"),
                """{"connection":"sales","table":"orders","limit":2}""");
            sample.Document.Dispose();
            Assert.True(sample.Result.Ok, sample.Result.Content);
            Assert.Contains("\"rowCount\":2", sample.Result.Content);
            Assert.Contains("\"truncated\":true", sample.Result.Content);

            var aggregate = await BiAgentTestKit.CallTool(tools.Single(t => t.Name == "db_query"),
                """{"connection":"sales","sql":"SELECT region, SUM(amount) AS total FROM orders GROUP BY region ORDER BY region"}""");
            aggregate.Document.Dispose();
            Assert.True(aggregate.Result.Ok, aggregate.Result.Content);
            Assert.Contains("华东", aggregate.Result.Content);
            Assert.Contains("150.5", aggregate.Result.Content);
            Assert.Contains("华北", aggregate.Result.Content);

            var delete = await BiAgentTestKit.CallTool(tools.Single(t => t.Name == "db_query"),
                """{"connection":"sales","sql":"DELETE FROM orders"}""");
            delete.Document.Dispose();
            Assert.False(delete.Result.Ok);
            Assert.Contains("SELECT", delete.Result.Content);

            var multi = await BiAgentTestKit.CallTool(tools.Single(t => t.Name == "db_query"),
                """{"connection":"sales","sql":"SELECT 1; DROP TABLE orders"}""");
            multi.Document.Dispose();
            Assert.False(multi.Result.Ok);

            var injection = await BiAgentTestKit.CallTool(tools.Single(t => t.Name == "db_describe_table"),
                """{"connection":"sales","table":"orders; DROP TABLE orders"}""");
            injection.Document.Dispose();
            Assert.False(injection.Result.Ok);

            // Table still intact after the rejected write attempts.
            var count = await BiAgentTestKit.CallTool(tools.Single(t => t.Name == "db_query"),
                """{"connection":"sales","sql":"SELECT COUNT(*) AS n FROM orders"}""");
            count.Document.Dispose();
            Assert.True(count.Result.Ok);
            Assert.Contains("5", count.Result.Content);

            var add = await BiAgentTestKit.CallTool(tools.Single(t => t.Name == "add_datasource"),
                """{"connection":"sales","table":"orders","id":"ds_orders","name":"订单明细"}""");
            add.Document.Dispose();
            Assert.True(add.Result.Ok, add.Result.Content);
            Assert.Contains("\"saved\":true", add.Result.Content);
            var datasource = Assert.Single(workspace.Store.DataSources, item => item.Id == "ds_orders");
            Assert.Equal("sales", datasource.ConnectionId);
            Assert.Equal("orders", datasource.Table);
            Assert.Equal(5, datasource.Columns.Count);

            // The saved datasource is immediately usable by the deterministic metric engine.
            workspace.Store.Save(new MetricDefinition
            {
                Id = "m_total", Name = "总金额", SourceId = "ds_orders", Agg = "sum", Field = "amount"
            });
            using var db = new DuckDbSession();
            var metric = workspace.Metrics.Evaluate("m_total", db, null);
            Assert.Equal(301.0, Convert.ToDouble(metric.Value, CultureInfo.InvariantCulture), 3);

            var saved = await BiAgentTestKit.CallTool(tools.Single(t => t.Name == "add_datasource"),
                """{"connection":"sales","sql":"SELECT region, amount FROM orders WHERE amount > 50","id":"ds_big","name":"大额订单"}""");
            saved.Document.Dispose();
            Assert.True(saved.Result.Ok, saved.Result.Content);
            Assert.Equal(2, workspace.Store.DataSources.Single(item => item.Id == "ds_big").Columns.Count);
        }
        finally
        {
            BiAgentTestKit.TryDelete(root);
        }
    }

    [Fact]
    public async Task Artifact_applier_saves_definitions_templates_and_renderer_outputs_html_and_docx()
    {
        var root = BiAgentTestKit.NewWorkspace();
        try
        {
            var dbPath = BiAgentTestKit.CreateSalesDatabase(root);
            var workspace = BiWorkspace.Open(root, new BiConfig());
            workspace.Store.Save(new DatabaseConnection { Id = "sales", Name = "销售库", Type = "sqlite", FilePath = dbPath });
            var addDs = await BiAgentTestKit.CallWorkspaceTool(workspace, "add_datasource",
                """{"connection":"sales","table":"orders","id":"ds_orders","name":"订单明细"}""");
            Assert.True(addDs.Ok, addDs.Content);

            var applier = new ArtifactApplier(workspace);

            var metricDraft = await BiAgentTestKit.CallWorkspaceTool(workspace, "draft_definition",
                """{"kind":"metric","definition":{"id":"m_total","name":"总金额","project":"默认项目","sourceId":"ds_orders","agg":"sum","field":"amount","format":"#,##0"}}""");
            Assert.True(metricDraft.Ok, metricDraft.Content);
            var metricApplied = applier.Apply(metricDraft);
            var savedMetric = Assert.Single(metricApplied);
            Assert.Equal("saved", savedMetric.Action);
            Assert.Equal("metric", savedMetric.Kind);
            Assert.Equal("m_total", savedMetric.Id);
            Assert.Contains(workspace.Store.Metrics, metric => metric.Id == "m_total");
            var annotated = ArtifactApplier.AnnotateResult(metricDraft.Content, metricApplied);
            Assert.Contains("savedToWorkspace", annotated);

            var seriesDraft = await BiAgentTestKit.CallWorkspaceTool(workspace, "draft_definition",
                """{"kind":"metric","definition":{"id":"m_by_region","name":"区域金额","sourceId":"ds_orders","agg":"sum","field":"amount","groupBy":"region"}}""");
            Assert.Equal("saved", applier.Apply(seriesDraft).Single().Action);

            var templateDraft = await BiAgentTestKit.CallWorkspaceTool(workspace, "create_template_draft",
                """{"title":"销售分析报告","format":"docx","style":"business","content":"# 销售分析报告\n\n## 概览\n\n本期总金额 {{m:m_total|#,##0}} 元。\n\n{{chart:bar|m_by_region|区域销售}}\n"}""");
            Assert.True(templateDraft.Ok, templateDraft.Content);
            var templateApplied = Assert.Single(applier.Apply(templateDraft));
            Assert.Equal("template", templateApplied.Kind);
            Assert.Equal("saved", templateApplied.Action);
            var template = workspace.Store.Templates.Single(item => item.Id == templateApplied.Id);
            Assert.Equal("docx", template.Type);
            Assert.True(workspace.Blobs.Exists(ReportStudio.Storage.BlobArea.Template, template.FileName));

            var renderer = new BiReportRenderer(workspace);
            var outputDir = Path.Combine(root, "output", "test-render");
            var docxOutcome = renderer.RenderTemplate(template, new[] { "docx" }, null, outputDir, "report");
            var docxFile = Assert.Single(docxOutcome.Files);
            Assert.Equal("docx", docxFile.Format);
            Assert.Equal("report.docx", docxFile.Name);
            Assert.True(File.Exists(docxFile.AbsolutePath));
            Assert.True(new FileInfo(docxFile.AbsolutePath).Length > 1000);
            var header = new byte[2];
            using (var stream = File.OpenRead(docxFile.AbsolutePath)) stream.ReadExactly(header);
            Assert.Equal(new byte[] { 0x50, 0x4B }, header);

            var dashboardDraft = await BiAgentTestKit.CallWorkspaceTool(workspace, "draft_definition",
                """
                {"kind":"dashboard","definition":{"id":"dash_sales","name":"销售看板","project":"默认项目","width":1280,"height":720,"canvases":[{"id":"main","name":"总览","isStart":true,"cards":[
                  {"id":"kpi_total","type":"metric","title":"总金额","x":24,"y":24,"w":280,"h":140,"metricId":"m_total","format":"#,##0"},
                  {"id":"chart_region","type":"chart","title":"区域销售","x":24,"y":180,"w":560,"h":320,"chartType":"bar","metricId":"m_by_region"},
                  {"id":"note","type":"text","title":"洞察","text":"华东区域贡献最高。","x":620,"y":180,"w":400,"h":120}
                ]}]}}
                """);
            Assert.True(dashboardDraft.Ok, dashboardDraft.Content);
            var dashboardApplied = Assert.Single(applier.Apply(dashboardDraft));
            Assert.Equal("dashboard", dashboardApplied.Kind);
            var dashboard = workspace.Store.Dashboards.Single(item => item.Id == "dash_sales");

            var htmlOutcome = renderer.RenderDashboard(dashboard, new[] { "html" }, null, outputDir, "report");
            var htmlFile = Assert.Single(htmlOutcome.Files);
            Assert.Equal("html", htmlFile.Format);
            var html = File.ReadAllText(htmlFile.AbsolutePath);
            Assert.Contains("301", html);
            Assert.Contains("<svg", html);
            Assert.Contains("华东区域贡献最高", html);
            Assert.DoesNotContain("尚未计算", html);

            // render_report resolves saved templates / dashboards by id or exact name.
            var renderTool = ReportTools.CreateRenderTool(workspace, "run_test", Path.Combine(root, "output", "run_test"));
            var rendered = await BiAgentTestKit.CallTool(renderTool,
                """{"kind":"dashboard","id":"dash_sales","formats":["html"]}""");
            rendered.Document.Dispose();
            Assert.True(rendered.Result.Ok, rendered.Result.Content);
            Assert.Contains("report.html", rendered.Result.Content);
        }
        finally
        {
            BiAgentTestKit.TryDelete(root);
        }
    }
}
