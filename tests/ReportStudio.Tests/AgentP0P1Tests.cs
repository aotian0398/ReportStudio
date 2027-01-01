using System.Text;
using System.Text.Json;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using ReportStudio.Agent;
using ReportStudio.Data;
using ReportStudio.Metrics;
using ReportStudio.Models;
using ReportStudio.Storage;
using ReportStudio.Tables;
using ReportStudio.Tenancy;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>P0/P1 agent improvements: template doctor, analysis services, schedule/alert drafts and inspection.</summary>
public class AgentP0P1Tests
{
    private static TemplateDefinition SaveHtmlTemplate(TestEnv env, FileBlobStore blobs, string id, string html,
        string project = "测试项目", string? name = null)
    {
        var fileName = id + ".html";
        blobs.WriteText(BlobArea.Template, fileName, html);
        var template = new TemplateDefinition
        {
            Id = id,
            Name = name ?? "测试模板",
            Project = project,
            FileName = fileName,
            Size = Encoding.UTF8.GetByteCount(html),
            Type = "html"
        };
        env.Store.Save(template);
        return template;
    }

    [Fact]
    public void Template_doctor_reports_and_repairs_html_placeholders_into_a_new_template()
    {
        using var env = new TestEnv();
        var blobs = new FileBlobStore(env.Paths);
        var xlsx = new XlsxService(env.Files, env.Store);
        var doctor = new TemplateDoctor(env.Store, xlsx, blobs);
        var template = SaveHtmlTemplate(env, blobs, "tpl_doctor",
            "<h1>{{metric.m_cout}}</h1><p>{{params.missing_param}}</p><p>{{metric.m_count}}</p>");

        var report = doctor.Inspect(template);

        Assert.Equal(2, report.ErrorCount);
        var metricIssue = Assert.Single(report.Issues, issue => issue.Code == "missingMetric");
        Assert.Equal("m_count", metricIssue.Suggestion);
        Assert.Equal("{{metric.m_count}}", metricIssue.SuggestedRaw);
        Assert.Contains(report.Issues, issue => issue.Code == "missingParameter" && !issue.AutoFixable);

        var repaired = doctor.Repair(template);

        Assert.NotNull(repaired);
        Assert.NotNull(repaired!.NewTemplate);
        Assert.NotEqual(template.Id, repaired.NewTemplate!.Id);
        Assert.Contains("{{metric.m_count}}", repaired.AppliedFixes.Single());
        var fixedHtml = Encoding.UTF8.GetString(blobs.ReadAll(BlobArea.Template, repaired.NewTemplate.FileName));
        Assert.Contains("{{metric.m_count}}", fixedHtml);
        Assert.DoesNotContain("{{metric.m_cout}}", fixedHtml);
        // The original template and its file are untouched.
        Assert.Contains("{{metric.m_cout}}", Encoding.UTF8.GetString(blobs.ReadAll(BlobArea.Template, template.FileName)));
        Assert.Equal(2, env.Store.Templates.Count);
        Assert.Equal(1, repaired.ErrorCount); // the missing parameter still needs a human decision
    }

    [Fact]
    public void Template_doctor_repairs_split_run_docx_tags_and_table_references()
    {
        using var env = new TestEnv();
        var blobs = new FileBlobStore(env.Paths);
        var xlsx = new XlsxService(env.Files, env.Store);
        var doctor = new TemplateDoctor(env.Store, xlsx, blobs);
        var bytes = Path.Combine(env.Root, "source.docx");
        using (var document = WordprocessingDocument.Create(bytes, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body(
                new Paragraph(
                    new Run(new Text("{{ m:")),
                    new Run(new Text("m_cout }}"))),
                new Paragraph(new Run(new Text("{{#t:ds_tst}}"))),
                new Paragraph(new Run(new Text("{{t:ds_test.不存在列}}")))));
            main.Document.Save();
        }
        var docx = File.ReadAllBytes(bytes);
        blobs.Write(BlobArea.Template, "tpl_doc.docx", docx);
        var template = new TemplateDefinition
        {
            Id = "tpl_doc", Name = "DOCX 模板", Project = "测试项目", FileName = "tpl_doc.docx",
            Size = docx.Length, Type = "docx"
        };
        env.Store.Save(template);

        var report = doctor.Inspect(template);
        Assert.Contains(report.Issues, issue => issue.Code == "missingMetric" && issue.Suggestion == "m_count");
        Assert.Contains(report.Issues, issue => issue.Code == "missingTable" && issue.Suggestion == "ds_test");

        var repaired = doctor.Repair(template);
        Assert.NotNull(repaired);
        var after = doctor.Inspect(repaired!.NewTemplate!);
        Assert.DoesNotContain(after.Issues, issue => issue.Code == "missingMetric");
        Assert.DoesNotContain(after.Issues, issue => issue.Code == "missingTable");
    }

    [Fact]
    public void Metric_attribution_computes_dimension_contribution_from_parameter_sets()
    {
        using var env = new TestEnv();
        env.Store.Save(new MetricDefinition
        {
            Id = "m_qty_ge", Name = "数量达到阈值的记录数", Project = "测试项目", SourceId = TestEnv.SourceId, Agg = "count",
            Filters = { new FilterDefinition { Field = "数量", Operator = ">=", Value = "{{p:qty}}" } }
        });
        var xlsx = new XlsxService(env.Files, env.Store);
        var metrics = new MetricEngine(env.Store, xlsx);
        var service = new MetricAttributionService(env.Store, xlsx, metrics);

        var result = service.Analyze(new MetricAttributionRequest
        {
            MetricIds = new List<string> { "m_qty_ge" },
            Project = "测试项目",
            Dimension = "类别",
            CurrentParameters = new Dictionary<string, string> { ["qty"] = "1" },
            PreviousParameters = new Dictionary<string, string> { ["qty"] = "2" }
        });

        var item = Assert.Single(result.Metrics);
        Assert.Equal(3d, item.TotalCurrent);
        Assert.Equal(2d, item.TotalPrevious);
        Assert.Equal(1d, item.TotalDelta);
        Assert.Equal("parameters", item.Basis);
        var first = item.Rows[0];
        Assert.Equal("甲", first.Category);
        Assert.Equal(2d, first.Current);
        Assert.Equal(1d, first.Previous);
        Assert.Equal(1d, first.Delta);
        Assert.Equal(100d, first.ContributionPct);
        Assert.Equal("乙", item.Rows[1].Category);
        Assert.Equal(0d, item.Rows[1].Delta);

        var note = service.Analyze(new MetricAttributionRequest
        {
            MetricIds = new List<string> { "m_qty_ge" },
            Project = "测试项目",
            Dimension = "类别"
        });
        Assert.Contains("缺少对比期参数", note.Metrics[0].AttributionNote);
    }

    [Fact]
    public void Metric_attribution_explains_unsupported_sql_and_derived_metrics()
    {
        using var env = new TestEnv();
        var xlsx = new XlsxService(env.Files, env.Store);
        var metrics = new MetricEngine(env.Store, xlsx);
        var service = new MetricAttributionService(env.Store, xlsx, metrics);
        var result = service.Analyze(new MetricAttributionRequest
        {
            MetricIds = new List<string> { "m_rate", "m_by_cat" },
            Dimension = "类别"
        });
        Assert.All(result.Metrics, item => Assert.False(string.IsNullOrWhiteSpace(item.AttributionNote)));
    }

    [Fact]
    public void Alert_triage_prioritizes_firing_failed_and_overdue_alerts()
    {
        using var env = new TestEnv();
        var now = new DateTime(2026, 3, 10, 12, 0, 0);
        env.Store.Alerts.AddRange(new[]
        {
            new AlertDefinition
            {
                Id = "alt_fire", Name = "触发告警", Project = "测试项目", MetricId = "m_count",
                LastStatus = "firing", LastMessage = "当前值 3，条件 > 2 成立", LastRunAt = now.AddMinutes(-10), UpdatedAt = now.AddDays(-1)
            },
            new AlertDefinition
            {
                Id = "alt_fail", Name = "失败告警", Project = "测试项目", MetricId = "m_count",
                LastStatus = "failed", LastMessage = "度量值计算失败", LastRunAt = now.AddMinutes(-5), UpdatedAt = now.AddDays(-1)
            },
            new AlertDefinition
            {
                Id = "alt_overdue", Name = "超时告警", Project = "测试项目", MetricId = "m_count",
                Frequency = "daily", Time = "08:30", LastStatus = "ok", LastRunAt = now.AddDays(-2), UpdatedAt = now.AddDays(-3)
            },
            new AlertDefinition
            {
                Id = "alt_ok", Name = "正常告警", Project = "测试项目", MetricId = "m_count",
                Frequency = "daily", Time = "08:30", LastStatus = "ok", LastRunAt = now.AddHours(-1), UpdatedAt = now.AddDays(-1)
            }
        });

        var report = new AlertTriageService(env.Store).Build(now, "测试项目", false, _ => true);

        Assert.Equal(4, report.Total);
        Assert.Equal(1, report.Firing);
        Assert.Equal(1, report.Failed);
        Assert.Equal(1, report.Overdue);
        Assert.Equal(3, report.Items.Count);
        Assert.DoesNotContain(report.Items, item => item.Id == "alt_ok");
        Assert.Equal("alt_fire", report.Items[0].Id);
        Assert.Equal("critical", report.Items[0].Severity);
        Assert.Equal("alt_fail", report.Items[1].Id);
        Assert.True(report.Items[2].Overdue);
        Assert.All(report.Items, item => Assert.False(string.IsNullOrWhiteSpace(item.SuggestedAction)));

        var all = new AlertTriageService(env.Store).Build(now, "测试项目", true, _ => true);
        Assert.Equal(4, all.Items.Count);
    }

    [Fact]
    public void Report_review_collects_template_issues_metric_history_and_alerts()
    {
        using var env = new TestEnv();
        var blobs = new FileBlobStore(env.Paths);
        var xlsx = new XlsxService(env.Files, env.Store);
        var template = SaveHtmlTemplate(env, blobs, "tpl_review",
            "<h1>{{metric.m_count}}</h1><p>{{metric.m_missing}}</p>", "测试项目", "月度经营报告");
        var metricSnapshots = new MetricSnapshotStore(Path.Combine(env.Root, "metric-snapshots"));
        metricSnapshots.Save(new MetricSnapshot
        {
            Id = "ms1", Project = "测试项目", Name = "1月", AsOf = new DateTime(2026, 1, 31), CreatedAt = new DateTime(2026, 2, 1),
            Metrics = { ["m_count"] = new MetricSnapshotValue { MetricId = "m_count", Name = "记录数", Value = 3d, Display = "3" } }
        });
        metricSnapshots.Save(new MetricSnapshot
        {
            Id = "ms2", Project = "测试项目", Name = "2月", AsOf = new DateTime(2026, 2, 28), CreatedAt = new DateTime(2026, 3, 1),
            Metrics = { ["m_count"] = new MetricSnapshotValue { MetricId = "m_count", Name = "记录数", Value = 5d, Display = "5" } }
        });
        env.Store.Alerts.Add(new AlertDefinition
        {
            Id = "alt_review", Name = "记录数告警", Project = "测试项目", MetricId = "m_count",
            LastStatus = "firing", LastMessage = "当前值 5，超过阈值", LastRunAt = DateTime.Now
        });
        var service = new ReportReviewService(env.Store, blobs, xlsx, metricSnapshots,
            new SnapshotStore(Path.Combine(env.Root, "snapshots")));

        var review = service.Review(new ReportReviewRequest { TemplateId = template.Id, Project = "测试项目" });

        Assert.Equal(template.Id, review.TemplateId);
        var templateReview = Assert.Single(review.Templates);
        Assert.Equal(1, templateReview.ErrorCount);
        Assert.Contains(templateReview.Issues, issue => issue.TargetKey == "m_missing");
        var history = Assert.Single(review.Metrics, item => item.MetricId == "m_count");
        Assert.Equal(2d, history.Summary.Delta);
        Assert.Equal(5d, history.Summary.LastValue);
        Assert.NotNull(review.Alerts);
        Assert.Equal(1, review.Alerts!.Firing);
    }

    [Fact]
    public void Sensitive_field_scanner_flags_columns_and_suggests_scope_fields_without_modifying_data()
    {
        using var env = new TestEnv();
        env.Store.Save(new DataSourceDefinition
        {
            Id = "ds_people", Name = "人员名单", Project = "测试项目", Type = "inline",
            Columns =
            {
                new DataSourceColumn { Name = "姓名", Type = "text" },
                new DataSourceColumn { Name = "手机号", Type = "text" },
                new DataSourceColumn { Name = "身份证号", Type = "text" },
                new DataSourceColumn { Name = "部门", Type = "text" }
            }
        });
        var scanner = new SensitiveFieldScanner(env.Store, new XlsxService(env.Files, env.Store));

        var result = scanner.Scan("ds_people", "测试项目");

        Assert.Equal(1, result.SourcesScanned);
        Assert.Contains(result.Findings, item => item.Field == "手机号" && item.Category == "phone");
        Assert.Contains(result.Findings, item => item.Field == "身份证号" && item.Category == "identity" && item.Severity == "high");
        Assert.Contains(result.Findings, item => item.Field == "姓名" && item.Category == "personName");
        Assert.DoesNotContain(result.Findings, item => item.Field == "部门");
        Assert.All(result.Findings, item => Assert.Contains("部门", item.Suggestion));
        Assert.Null(env.Store.DataSources.First(source => source.Id == "ds_people").RowSecurity.FirstOrDefault());
    }

    [Fact]
    public async Task Agent_tools_inspect_templates_and_draft_schedule_and_alert()
    {
        using var env = new TestEnv();
        var blobs = new FileBlobStore(env.Paths);
        var template = SaveHtmlTemplate(env, blobs, "tpl_tool",
            "<h1>{{metric.m_cout}}</h1>", "测试项目", "工具模板");
        var snapshots = new MetricSnapshotStore(Path.Combine(env.Root, "metric-snapshots"));
        var xlsx = new XlsxService(env.Files, env.Store);
        var metrics = new MetricEngine(env.Store, xlsx);
        var tables = new TableEngine(env.Store, xlsx);
        var catalog = new AgentToolCatalog(env.Store, xlsx, metrics, tables, new AgentOptions { Model = "test" },
            null, null, snapshots, null, blobs, new SnapshotStore(Path.Combine(env.Root, "snapshots")));

        var inspect = await RunTool(catalog, "inspect_template", $$"""{"id":"{{template.Id}}"}""");
        Assert.True(inspect.Ok);
        Assert.Equal("templateHealth", inspect.Artifact?.Kind);
        Assert.Equal(1, inspect.Artifact!.Data!["errorCount"]!.GetValue<int>());
        Assert.Contains("missingMetric", inspect.Content);

        var schedule = await RunTool(catalog, "draft_definition", """
        {
          "kind": "schedule",
          "definition": {
            "id": "sch_agent", "name": "每周经营报告", "templateId": "工具模板",
            "frequency": "weekly", "dayOfWeek": 1, "time": "09:00", "emails": ["owner@example.com"]
          },
          "summary": "每周一发送"
        }
        """);
        Assert.Equal("definitionDraft", schedule.Artifact?.Kind);
        var scheduleDefinition = schedule.Artifact!.Data!["definition"]!;
        Assert.Equal("schedule", schedule.Artifact.Data!["definitionKind"]!.GetValue<string>());
        Assert.Equal(template.Id, scheduleDefinition["templateId"]!.GetValue<string>());
        Assert.Equal("测试项目", scheduleDefinition["project"]!.GetValue<string>());
        Assert.Equal("docx", scheduleDefinition["formats"]![0]!.GetValue<string>());

        var alert = await RunTool(catalog, "draft_definition", """
        {
          "kind": "alert",
          "definition": {
            "id": "alt_agent", "name": "记录数过高", "metricId": "记录数",
            "operator": ">", "threshold": 10, "frequency": "daily", "time": "08:30",
            "emails": ["owner@example.com"], "compareMode": "prev"
          }
        }
        """);
        var alertDefinition = alert.Artifact!.Data!["definition"]!;
        Assert.Equal("m_count", alertDefinition["metricId"]!.GetValue<string>());
        Assert.Equal("默认项目", alertDefinition["project"]!.GetValue<string>());
        Assert.Equal("prev", alertDefinition["compareMode"]!.GetValue<string>());

        var invalidSeries = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            RunTool(catalog, "draft_definition", """
            {"kind":"alert","definition":{"id":"alt_bad","name":"序列告警","metricId":"m_by_cat","threshold":1}}
            """));
        Assert.Contains("序列度量", invalidSeries.Message);
    }

    [Fact]
    public async Task Agent_tools_triage_alerts_scan_sensitive_fields_and_analyze_changes()
    {
        using var env = new TestEnv();
        env.Store.Alerts.Add(new AlertDefinition
        {
            Id = "alt_tool", Name = "工具告警", Project = "测试项目", MetricId = "m_count",
            LastStatus = "firing", LastMessage = "触发", LastRunAt = DateTime.Now
        });
        env.Store.Save(new DataSourceDefinition
        {
            Id = "ds_tool_people", Name = "人员", Project = "测试项目", Type = "inline",
            Columns = { new DataSourceColumn { Name = "手机号", Type = "text" }, new DataSourceColumn { Name = "部门", Type = "text" } }
        });
        env.Store.Save(new MetricDefinition
        {
            Id = "m_tool_ge", Name = "阈值记录数", Project = "测试项目", SourceId = TestEnv.SourceId, Agg = "count",
            Filters = { new FilterDefinition { Field = "数量", Operator = ">=", Value = "{{p:qty}}" } }
        });
        var xlsx = new XlsxService(env.Files, env.Store);
        var catalog = new AgentToolCatalog(env.Store, xlsx, new MetricEngine(env.Store, xlsx),
            new TableEngine(env.Store, xlsx), new AgentOptions { Model = "test" });

        var triage = await RunTool(catalog, "triage_alerts", """{"project":"测试项目"}""");
        Assert.Contains("\"firing\":1", triage.Content);
        Assert.Contains("alt_tool", triage.Content);

        var scan = await RunTool(catalog, "scan_sensitive_fields", """{"sourceId":"ds_tool_people"}""");
        Assert.Contains("手机号", scan.Content);
        Assert.Contains("phone", scan.Content);

        var analysis = await RunTool(catalog, "analyze_metric_changes", """
        {
          "metrics": ["m_tool_ge"], "project": "测试项目", "dimension": "类别",
          "currentParameters": {"qty": "1"}, "previousParameters": {"qty": "2"}
        }
        """);
        Assert.Contains("\"totalDelta\":1", analysis.Content);
        Assert.Contains("\"category\":\"甲\"", analysis.Content);
    }

    [Fact]
    public async Task Report_package_tool_returns_multiple_artifacts_and_runner_keeps_them_all()
    {
        using var env = new TestEnv();
        var blobs = new FileBlobStore(env.Paths);
        SaveHtmlTemplate(env, blobs, "tpl_pkg", "<h1>{{metric.m_count}}</h1>", "测试项目", "周报模板");
        var xlsx = new XlsxService(env.Files, env.Store);
        var metrics = new MetricEngine(env.Store, xlsx);
        var tables = new TableEngine(env.Store, xlsx);
        var catalog = new AgentToolCatalog(env.Store, xlsx, metrics, tables, new AgentOptions { Model = "test" },
            null, null, null, null, blobs, new SnapshotStore(Path.Combine(env.Root, "snapshots")));
        var packageJson = """
        {
          "items": [
            {"kind": "metric", "definition": {"id": "m_pkg", "name": "包指标", "project": "测试项目", "sourceId": "ds_test", "agg": "count"}},
            {"kind": "schedule", "definition": {"id": "sch_pkg", "name": "包调度", "templateId": "周报模板", "frequency": "daily", "time": "08:00"}},
            {"kind": "alert", "definition": {"id": "alt_pkg", "name": "包告警", "metricId": "记录数", "operator": ">", "threshold": 5}}
          ],
          "template": {"title": "周报包", "format": "html", "content": "<h1>{{metric.m_pkg}}</h1>", "project": "测试项目"},
          "summary": "一句话报告包"
        }
        """;
        var package = await RunTool(catalog, "draft_report_package", packageJson);
        Assert.True(package.Ok);
        Assert.Null(package.Artifact);
        Assert.NotNull(package.Artifacts);
        Assert.Equal(4, package.Artifacts!.Count);
        Assert.Equal(2, package.Artifacts.Count(artifact => artifact.Kind == "definitionDraft" && artifact.Data!["definitionKind"]!.GetValue<string>() is "schedule" or "alert"));
        Assert.Single(package.Artifacts, artifact => artifact.Kind == "templateDraft");
        Assert.Contains("sch_pkg", package.Content);

        // The runner must keep every artifact returned by one tool call.
        var client = new PackageScriptedClient(new AgentCompletion
        {
            ToolCalls =
            {
                new AgentToolCall { Id = "call_pkg", Name = "draft_report_package", Arguments = packageJson }
            }
        });
        var runner = new AgentRunner(client, catalog, new AgentOptions { Model = "test", MaxSteps = 3 });
        var turn = await runner.RunAsync("生成一个完整报告包");
        Assert.Equal(4, turn.Artifacts.Count);
        Assert.Contains(turn.Artifacts, artifact => artifact.Kind == "templateDraft");
    }

    private sealed class PackageScriptedClient : IChatCompletionClient
    {
        private readonly Queue<AgentCompletion> _responses;

        public PackageScriptedClient(AgentCompletion first)
        {
            _responses = new Queue<AgentCompletion>(new[]
            {
                first,
                new AgentCompletion { Content = "报告包草稿已生成，请逐张卡片确认保存。" }
            });
        }

        public string Model => "scripted";
        public Task<AgentCompletion> CompleteAsync(IReadOnlyList<AgentChatMessage> messages,
            IReadOnlyList<AgentToolSpec> tools, CancellationToken cancellationToken = default, string? sessionId = null) =>
            Task.FromResult(_responses.Dequeue());
    }

    [Fact]
    public void Inspection_service_persists_findings_and_worker_store_reads_latest()
    {
        using var env = new TestEnv();
        var blobs = new FileBlobStore(env.Paths);
        SaveHtmlTemplate(env, blobs, "tpl_inspect", "<h1>{{metric.m_missing}}</h1>", "测试项目", "巡检模板");
        env.Store.Alerts.Add(new AlertDefinition
        {
            Id = "alt_inspect", Name = "巡检告警", Project = "测试项目", MetricId = "m_count",
            LastStatus = "failed", LastMessage = "计算失败", LastRunAt = DateTime.Now
        });
        var xlsx = new XlsxService(env.Files, env.Store);
        var service = new AgentInspectionService(env.Store, blobs, xlsx, env.Paths);

        var report = service.RunInspection(new DateTime(2026, 3, 10, 12, 0, 0));

        Assert.True(report.CriticalCount >= 2);
        Assert.Contains(report.Findings, finding => finding.Category == "template" && finding.Severity == "critical");
        Assert.Contains(report.Findings, finding => finding.Category == "alert" && finding.TargetId == "alt_inspect");
        var latest = new AgentInspectionStore(env.Paths).Latest();
        Assert.NotNull(latest);
        Assert.Equal(report.Id, latest!.Id);
    }

    private static async Task<AgentToolResult> RunTool(AgentToolCatalog catalog, string name, string json)
    {
        using var document = JsonDocument.Parse(json);
        var tool = catalog.Find(name) ?? throw new InvalidOperationException($"missing tool {name}");
        return await tool.Execute(document.RootElement, CancellationToken.None);
    }
}
