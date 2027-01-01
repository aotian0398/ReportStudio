using System.Text.Json;
using ReportStudio.Agent;

namespace ReportStudio.BiAgent;

/// <summary>Run-scoped tools that turn saved definitions into report files in the run output folder.</summary>
public static class ReportTools
{
    public static AgentTool CreateRenderTool(BiWorkspace workspace, string runId, string outputDir,
        Action<RenderedFile>? onFile = null)
    {
        var renderer = new BiReportRenderer(workspace);
        return new AgentTool
        {
            Name = "render_report",
            Title = "生成报告文件",
            Description = """
                Render a saved template or dashboard into report files inside this run's output folder.
                - kind="dashboard": evaluates KPI / chart / table / text cards deterministically and writes a self-contained HTML report (inline CSS + SVG charts). Use this for the visual HTML report.
                - kind="template": renders a saved DOCX / HTML / PPTX template (with real metric values, tables and native charts). Use the DOCX template for the narrative Word report.
                `id` is the template or dashboard id or exact name (template drafts and definition drafts created in this shell are saved automatically; the saved id is returned in the tool result). `formats` defaults to HTML for dashboards and the template's native format for templates; "pdf" is attempted only when a local converter is available and otherwise reported as a warning. The result lists the generated files with workspace-relative paths; pass those paths to the user in your final answer.
                """,
            ParametersJson = """
            {"type":"object","properties":{
              "kind":{"type":"string","enum":["template","dashboard"],"description":"Which saved definition to render."},
              "id":{"type":"string","description":"Template or dashboard id / exact name."},
              "formats":{"type":"array","items":{"type":"string"},"description":"Output formats: template → docx | html | pptx | pdf; dashboard → html | pdf. Omit for the default."},
              "params":{"type":"object","additionalProperties":{"type":"string"},"description":"Optional report parameter values (for example period)."}
            },"required":["kind","id"]}
            """,
            Execute = async (args, ct) =>
            {
                try
                {
                    var kind = (ToolJson.Str(args, "kind") ?? "").Trim().ToLowerInvariant();
                    var id = (ToolJson.Str(args, "id") ?? "").Trim();
                    if (id.Length == 0) return ToolJson.Error("请提供模板或看板的 id / 名称。");
                    var formats = ToolJson.StringList(args, "formats")
                        .Select(format => format.Trim().ToLowerInvariant())
                        .Where(format => format.Length > 0)
                        .Distinct()
                        .ToList();
                    var parameters = ToolJson.StringMap(args, "params");

                    RenderOutcome outcome;
                    string title;
                    if (kind == "template")
                    {
                        var template = workspace.Store.Templates.FirstOrDefault(item =>
                                           string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase))
                                       ?? workspace.Store.Templates.FirstOrDefault(item =>
                                           string.Equals(item.Name, id, StringComparison.OrdinalIgnoreCase))
                                       ?? throw new InvalidOperationException(
                                           $"模板不存在：{id}。可用模板：" +
                                           (workspace.Store.Templates.Count == 0
                                               ? "（无，请先调用 create_template_draft 生成模板）"
                                               : string.Join("、", workspace.Store.Templates.Select(item => $"{item.Name}({item.Id})"))));
                        if (formats.Count == 0)
                        {
                            var type = string.IsNullOrWhiteSpace(template.Type) ? "docx" : template.Type.ToLowerInvariant();
                            formats = new List<string> { type };
                        }
                        outcome = renderer.RenderTemplate(template, formats, parameters, outputDir, "report", ct);
                        title = template.Name;
                    }
                    else if (kind == "dashboard")
                    {
                        var dashboard = workspace.Store.Dashboards.FirstOrDefault(item =>
                                            string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase))
                                        ?? workspace.Store.Dashboards.FirstOrDefault(item =>
                                            string.Equals(item.Name, id, StringComparison.OrdinalIgnoreCase))
                                        ?? throw new InvalidOperationException(
                                            $"看板不存在：{id}。可用看板：" +
                                            (workspace.Store.Dashboards.Count == 0
                                                ? "（无，请先调用 draft_definition 创建看板）"
                                                : string.Join("、", workspace.Store.Dashboards.Select(item => $"{item.Name}({item.Id})"))));
                        if (formats.Count == 0) formats = new List<string> { "html" };
                        outcome = renderer.RenderDashboard(dashboard, formats, parameters, outputDir, "report", ct);
                        title = dashboard.Name;
                    }
                    else
                    {
                        return ToolJson.Error("kind 只能是 template（模板）或 dashboard（看板）。");
                    }

                    foreach (var file in outcome.Files) onFile?.Invoke(file);
                    return ToolJson.Ok(new
                    {
                        ok = true,
                        kind,
                        id,
                        title,
                        runId,
                        files = outcome.Files.Select(file => new
                        {
                            format = file.Format,
                            name = file.Name,
                            path = file.RelativePath,
                            absolutePath = file.AbsolutePath,
                            size = file.Size
                        }),
                        warnings = outcome.Warnings,
                        note = outcome.Files.Count == 0
                            ? "没有生成任何文件，请检查 formats 与警告信息。"
                            : "Files written. Mention their paths in the final answer."
                    }, $"生成 {outcome.Files.Count} 个文件" +
                       (outcome.Files.Count > 0 ? "：" + string.Join("、", outcome.Files.Select(file => file.Name)) : ""));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return ToolJson.Error(ex.Message);
                }
            }
        };
    }
}
