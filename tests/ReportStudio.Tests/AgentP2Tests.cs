using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using ReportStudio.Agent;
using ReportStudio.Data;
using ReportStudio.Docx;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Storage;
using ReportStudio.Tables;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>P2: legacy report migration (documents + vision) and Planner/Executor/Reviewer workflows.</summary>
public class AgentP2Tests
{
    private static async Task<AgentToolResult> RunTool(AgentToolCatalog catalog, string name, string json)
    {
        using var document = JsonDocument.Parse(json);
        var tool = catalog.Find(name) ?? throw new InvalidOperationException($"missing tool {name}");
        return await tool.Execute(document.RootElement, CancellationToken.None);
    }

    private sealed class QueueClient : IChatCompletionClient
    {
        private readonly Queue<AgentCompletion> _responses;
        public QueueClient(params AgentCompletion[] responses) => _responses = new Queue<AgentCompletion>(responses);
        public string Model => "scripted-model";
        public Task<AgentCompletion> CompleteAsync(IReadOnlyList<AgentChatMessage> messages,
            IReadOnlyList<AgentToolSpec> tools, CancellationToken cancellationToken = default, string? sessionId = null) =>
            Task.FromResult(_responses.Dequeue());
    }

    [Fact]
    public void Legacy_migrator_maps_legacy_html_tokens_and_reports_missing_ones()
    {
        using var env = new TestEnv();
        env.Store.Save(new ParameterDefinition { Id = "p_region", Name = "区域", Project = "测试项目" });
        var migrator = new LegacyReportMigrator(env.Store);
        var html = "<h1>${数量合计}</h1><p>[[测试明细]]</p><p>${区域}</p><p>[[记录数]]</p><p>{{metric.m_missing}}</p>";

        var result = migrator.Migrate(Encoding.UTF8.GetBytes(html), ".html", "旧报表.html", "测试项目");

        Assert.Equal("html", result.TemplateFormat);
        Assert.Contains("{{metric.m_qty}}", result.TemplateContent);
        Assert.Contains("{{table.ds_test}}", result.TemplateContent);
        Assert.Contains("{{params.区域}}", result.TemplateContent);
        Assert.Contains("{{metric.m_count}}", result.TemplateContent);
        Assert.Equal(4, result.AppliedCount);
        Assert.Equal(4, result.Mappings.Count);
        Assert.Contains(result.Issues, issue => issue.Code == "missingMetric" && issue.Token == "{{metric.m_missing}}");
        Assert.Contains("{{metric.m_missing}}", result.TemplateContent);
    }

    [Fact]
    public void Legacy_migrator_preserves_docx_layout_and_fixes_split_run_tokens()
    {
        using var env = new TestEnv();
        var path = env.PathOf("legacy.docx");
        using (var document = WordprocessingDocument.Create(path, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body(
                new Paragraph(new Run(new Text("记录数: ${m_")), new Run(new Text("count}"))),
                new Paragraph(new Run(new Text("{{#t:ds_test}}"))),
                new Paragraph(new Run(new Text("静态说明文字")))));
            main.Document.Save();
        }
        env.Store.Save(new TemplateDefinition
        {
            Id = "tpl_mig", Name = "迁移 DOCX", Project = "测试项目", FileName = "legacy.docx",
            Type = "docx", Size = new FileInfo(path).Length
        });
        var result = new LegacyReportMigrator(env.Store).Migrate(File.ReadAllBytes(path), ".docx", "旧模板.docx", "测试项目");

        Assert.Equal("docx", result.TemplateFormat);
        Assert.NotNull(result.TemplateBase64);
        Assert.Equal(1, result.AppliedCount);
        Assert.Contains(result.Mappings, mapping => mapping.From == "${m_count}" && mapping.To == "{{m:m_count}}");
        var migratedPath = env.PathOf("migrated.docx");
        File.WriteAllBytes(migratedPath, Convert.FromBase64String(result.TemplateBase64!));
        var scanner = new TemplateScanner(env.Store, new XlsxService(env.Files, env.Store));
        var scan = scanner.Scan(migratedPath);
        Assert.Contains(scan.Tags, tag => tag.Kind == "metric" && tag.Name == "m_count" && tag.Resolved);
        Assert.Contains(scan.Tags, tag => tag.Kind == "table" && tag.Resolved);
        Assert.Contains(scan.Tags, tag => tag.Raw == "{{#t:ds_test}}");

        // A static DOCX without tokens is rebuilt as a clean template draft with an outline.
        var staticPath = env.PathOf("static.docx");
        using (var document = WordprocessingDocument.Create(staticPath, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            var heading = new Paragraph(new ParagraphProperties(new ParagraphStyleId { Val = "Heading1" }),
                new Run(new Text("月度经营报告")));
            main.Document = new Document(new Body(heading,
                new Paragraph(new Run(new Text("本月运行情况说明"))),
                new Table(new TableRow(new TableCell(new Paragraph(new Run(new Text("指标")))),
                    new TableCell(new Paragraph(new Run(new Text("数值"))))))));
            main.Document.Save();
        }
        var staticResult = new LegacyReportMigrator(env.Store).Migrate(File.ReadAllBytes(staticPath), ".docx", "静态报告.docx", "测试项目");
        Assert.Equal("docx", staticResult.TemplateFormat);
        Assert.Contains("# 月度经营报告", staticResult.Outline);
        Assert.Contains("| 指标 | 数值 |", staticResult.Outline);
        Assert.Equal(0, staticResult.AppliedCount);
        Assert.Contains(staticResult.Notes, note => note.Contains("未检测到占位符"));
        Assert.True(Convert.FromBase64String(staticResult.TemplateBase64!).Length > 100);
    }

    [Fact]
    public void Legacy_migrator_extracts_xlsx_first_sheet_into_inline_datasource_draft()
    {
        using var env = new TestEnv();
        using var stream = new MemoryStream();
        using (var workbook = new XLWorkbook())
        {
            var sheet = workbook.AddWorksheet("明细");
            sheet.Cell(1, 1).Value = "名称";
            sheet.Cell(1, 2).Value = "数量";
            sheet.Cell(2, 1).Value = "A";
            sheet.Cell(2, 2).Value = 1;
            sheet.Cell(3, 1).Value = "B";
            sheet.Cell(3, 2).Value = 2;
            workbook.AddWorksheet("其他");
            workbook.SaveAs(stream);
        }
        var result = new LegacyReportMigrator(env.Store).Migrate(stream.ToArray(), ".xlsx", "旧报表.xlsx", "测试项目");

        Assert.NotNull(result.DatasourceDraft);
        Assert.Equal("", result.TemplateFormat);
        var columns = result.DatasourceDraft!["inlineColumns"]!.AsArray();
        Assert.Equal(2, columns.Count);
        Assert.Equal("Number", columns[1]!["type"]!.GetValue<string>());
        var rows = result.DatasourceDraft["inlineRows"]!.AsArray();
        Assert.Equal(2, rows.Count);
        Assert.Contains("明细", result.SheetNames);
        Assert.Contains("其他", result.SheetNames);
        Assert.Contains(result.Notes, note => note.Contains("其他"));
    }

    [Fact]
    public async Task Migrate_legacy_report_tool_returns_template_and_migration_report_artifacts()
    {
        using var env = new TestEnv();
        var uploads = new AgentUploadStore(env.Paths.TempDir);
        var saved = uploads.SaveDocument(Encoding.UTF8.GetBytes("<h1>${数量合计}</h1><p>{{metric.m_missing}}</p>"), ".html");
        var xlsx = new XlsxService(env.Files, env.Store);
        var catalog = new AgentToolCatalog(env.Store, xlsx, new MetricEngine(env.Store, xlsx),
            new TableEngine(env.Store, xlsx), new AgentOptions { Model = "test" }, null, uploads);

        var result = await RunTool(catalog, "migrate_legacy_report", $$"""
        {"uploadId":"{{saved.UploadId}}","name":"旧报表.html","project":"测试项目","title":"迁移后的模板"}
        """);

        Assert.True(result.Ok);
        Assert.NotNull(result.Artifacts);
        Assert.Equal(2, result.Artifacts!.Count);
        Assert.Contains(result.Artifacts, artifact => artifact.Kind == "migrationReport");
        var template = Assert.Single(result.Artifacts, artifact => artifact.Kind == "templateDraft");
        Assert.Equal("html", template.Data!["format"]!.GetValue<string>());
        Assert.Equal("迁移后的模板", template.Title);
        Assert.Contains("{{metric.m_qty}}", template.Data["content"]!.GetValue<string>());
        Assert.Contains("\"appliedCount\":1", result.Content);
        Assert.Contains("missingMetric", result.Content);
        Assert.DoesNotContain("<h1>", result.Content); // template body stays in the card, not in the model context
    }

    [Fact]
    public async Task Migrate_report_from_image_tool_builds_template_draft_and_reports_placeholder_issues()
    {
        using var env = new TestEnv();
        var uploads = new AgentUploadStore(env.Paths.TempDir);
        var saved = uploads.Save(new byte[] { 0x89, 0x50, 0x4E, 0x47, 1, 2, 3, 4 }, ".png");
        var vision = new QueueClient(new AgentCompletion
        {
            Content = JsonSerializer.Serialize(new
            {
                title = "旧版周报",
                format = "html",
                content = "<html><body><h1>{{metric.m_count}}</h1><p>{{metric.m_missing}}</p><p>{{params.region}}</p></body></html>"
            })
        });
        var xlsx = new XlsxService(env.Files, env.Store);
        var catalog = new AgentToolCatalog(env.Store, xlsx, new MetricEngine(env.Store, xlsx),
            new TableEngine(env.Store, xlsx), new AgentOptions { Model = "test" },
            new AgentVisionClient(vision, "vision-model", true), uploads, null, null,
            new FileBlobStore(env.Paths));

        var result = await RunTool(catalog, "migrate_report_from_image", $$"""
        {"uploadId":"{{saved.UploadId}}","project":"测试项目"}
        """);

        Assert.True(result.Ok);
        Assert.Equal(2, result.Artifacts!.Count);
        var template = Assert.Single(result.Artifacts, artifact => artifact.Kind == "templateDraft");
        Assert.Equal("html", template.Data!["format"]!.GetValue<string>());
        Assert.Equal("旧版周报", template.Title);
        Assert.Contains("{{metric.m_count}}", template.Data["content"]!.GetValue<string>());
        var report = Assert.Single(result.Artifacts, artifact => artifact.Kind == "migrationReport");
        Assert.Contains("missingMetric", report.Data!.ToJsonString());
        Assert.Contains("missingParameter", report.Data.ToJsonString());
    }

    [Fact]
    public async Task Multi_agent_workflow_plans_executes_and_reviews_without_changes_on_pass()
    {
        using var env = new TestEnv();
        env.Store.Alerts.Add(new AlertDefinition
        {
            Id = "alt_wf", Name = "工作流告警", Project = "测试项目", MetricId = "m_count",
            LastStatus = "firing", LastRunAt = DateTime.Now
        });
        var xlsx = new XlsxService(env.Files, env.Store);
        var catalog = new AgentToolCatalog(env.Store, xlsx, new MetricEngine(env.Store, xlsx),
            new TableEngine(env.Store, xlsx), new AgentOptions { Model = "scripted-model" });
        var client = new QueueClient(
            new AgentCompletion
            {
                Content = """
                {"goal":"分诊当前项目告警","steps":[{"title":"查询告警状态","toolHint":"triage_alerts","acceptance":"列出需处理告警"}],"risks":["告警数据可能过期"]}
                """
            },
            new AgentCompletion
            {
                ToolCalls = { new AgentToolCall { Id = "call_1", Name = "triage_alerts", Arguments = "{\"project\":\"测试项目\"}" } }
            },
            new AgentCompletion { Content = "当前有 1 条触发中的告警：工作流告警，请优先核对。" },
            new AgentCompletion { Content = """{"verdict":"pass","issues":[],"revisionInstructions":""}""" });
        var options = new AgentOptions { Model = "scripted-model", MaxSteps = 4, WorkflowMaxRevisions = 1 };
        var executor = new AgentRunner(client, catalog, options);
        var workflow = new AgentWorkflowRunner(client, executor, env.Store, options);

        var result = await workflow.RunAsync(new AgentWorkflowRequest { Prompt = "哪些告警需要优先处理？", Project = "测试项目" });

        Assert.Equal("分诊当前项目告警", result.Plan.Goal);
        Assert.Single(result.Plan.Steps);
        Assert.Equal("triage_alerts", result.Plan.Steps[0].ToolHint);
        Assert.Equal(1, result.Iterations);
        Assert.Equal("pass", result.Review.Verdict);
        Assert.Contains("工作流告警", result.Reply);
        Assert.Single(result.Steps, step => step.Name == "triage_alerts" && step.Status == "ok");
        Assert.Contains(result.Phases, phase => phase.Name == "planner" && phase.Status == "ok");
        Assert.Contains(result.Phases, phase => phase.Name == "executor");
        Assert.Contains(result.Phases, phase => phase.Name == "reviewer" && phase.Status == "ok");
    }

    [Fact]
    public async Task Multi_agent_workflow_runs_a_bounded_revision_when_reviewer_requests_changes()
    {
        using var env = new TestEnv();
        var xlsx = new XlsxService(env.Files, env.Store);
        var catalog = new AgentToolCatalog(env.Store, xlsx, new MetricEngine(env.Store, xlsx),
            new TableEngine(env.Store, xlsx), new AgentOptions { Model = "scripted-model" });
        var client = new QueueClient(
            new AgentCompletion { Content = """{"goal":"解释指标","steps":[{"title":"查询快照"}],"risks":[]}""" },
            new AgentCompletion { Content = "初稿回答" },
            new AgentCompletion { Content = """{"verdict":"revise","issues":["没有引用快照证据"],"revisionInstructions":"补充工具结果中的证据"}""" },
            new AgentCompletion { Content = "修订后的回答" },
            new AgentCompletion { Content = """{"verdict":"pass","issues":[],"revisionInstructions":""}""" });
        var options = new AgentOptions { Model = "scripted-model", MaxSteps = 3, WorkflowMaxRevisions = 1 };
        var executor = new AgentRunner(client, catalog, options);
        var workflow = new AgentWorkflowRunner(client, executor, env.Store, options);

        var result = await workflow.RunAsync(new AgentWorkflowRequest { Prompt = "解释指标变化", Project = "测试项目" });

        Assert.Equal(2, result.Iterations);
        Assert.Equal("修订后的回答", result.Reply);
        Assert.Equal("pass", result.Review.Verdict);
        Assert.Contains(result.Phases, phase => phase.Name == "executor_revision");
        Assert.Contains(result.Phases, phase => phase.Name == "reviewer_final");
    }

    [Fact]
    public async Task Workflow_falls_back_to_single_step_plan_when_planner_json_is_malformed()
    {
        using var env = new TestEnv();
        var xlsx = new XlsxService(env.Files, env.Store);
        var catalog = new AgentToolCatalog(env.Store, xlsx, new MetricEngine(env.Store, xlsx),
            new TableEngine(env.Store, xlsx), new AgentOptions { Model = "scripted-model" });
        var client = new QueueClient(
            new AgentCompletion { Content = "这不是 JSON" },
            new AgentCompletion { Content = "直接回答" },
            new AgentCompletion { Content = "评审也不是 JSON" });
        var options = new AgentOptions { Model = "scripted-model", MaxSteps = 3, WorkflowMaxRevisions = 0 };
        var workflow = new AgentWorkflowRunner(client, new AgentRunner(client, catalog, options), env.Store, options);

        var result = await workflow.RunAsync(new AgentWorkflowRequest { Prompt = "简单问题" });

        Assert.Single(result.Plan.Steps);
        Assert.Equal("pass", result.Review.Verdict);
        Assert.Contains(result.Phases, phase => phase.Name == "planner" && phase.Status == "fallback");
        Assert.NotNull(result.Review.Error);
        Assert.Equal("直接回答", result.Reply);
    }
}
