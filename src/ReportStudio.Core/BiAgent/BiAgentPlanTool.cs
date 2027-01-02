using System.Text.Json;
using ReportStudio.Agent;

namespace ReportStudio.BiAgent;

/// <summary>Plan-gate state shared by the turn engine and the plan tool.</summary>
public sealed class BiAgentPlanState
{
    /// <summary>planning | awaiting | executing</summary>
    public string Phase { get; set; } = "planning";
    public bool Submitted { get; set; }
    public ReportPlan? Plan { get; set; }
}

/// <summary>
/// Shared implementation of <c>submit_report_plan</c>: records the structured plan and, in
/// confirm-plan mode, suspends the tool call until the user approves or sends feedback.
/// </summary>
public sealed class BiAgentPlanFlow
{
    public const string ToolName = "submit_report_plan";

    public const string ToolDescription = """
        Submit the structured report plan for the user to review (and, in confirm-plan mode, to approve or send feedback). This MUST be called before creating or changing any datasource, metric, table, dashboard, template or report file; write and render tools are rejected until the plan is approved/recorded.
        In confirm-plan mode the tool call pauses until the user clicks confirm or sends revision feedback: on feedback, revise the plan and call submit_report_plan again with the complete updated plan; on approval, continue with execution. In auto mode it returns immediately and you continue in the same turn.
        Include the real data you discovered: the exact period, which tables/SQL you will use, each KPI with its formula, the report sections and charts, assumptions and open questions.
        """;

    public const string ToolSchema = """
        {"type":"object","properties":{
          "title":{"type":"string","description":"Report title, e.g. '2026年1月华东区销售分析报告'."},
          "period":{"type":"string","description":"Report period (exact dates), e.g. '2026-01-01 至 2026-01-31（数据中最新完整月）'."},
          "scope":{"type":"string","description":"Objective, audience and scope of the report."},
          "dataSources":{"type":"array","items":{"type":"string"},"description":"Database tables / SELECTs the report will use, e.g. 'sales.orders — 订单明细'."},
          "metrics":{"type":"array","items":{"type":"object","properties":{"name":{"type":"string"},"definition":{"type":"string","description":"Formula / aggregation / filters."}},"required":["name","definition"]},"description":"KPIs and their definitions."},
          "sections":{"type":"array","items":{"type":"object","properties":{"title":{"type":"string"},"content":{"type":"string","description":"What the section shows and which chart/table/visual it uses."}},"required":["title"]},"description":"Report outline."},
          "assumptions":{"type":"array","items":{"type":"string"},"description":"Assumptions made (period choice, definitions, filters ...)."},
          "openQuestions":{"type":"array","items":{"type":"string"},"description":"Optional questions for the user."},
          "outputs":{"type":"array","items":{"type":"string"},"description":"Deliverable formats, e.g. ['html','docx']."}
        },"required":["title","period","scope","metrics","sections"]}
        """;

    public string Autonomy { get; init; } = BiAutonomy.Auto;
    public Func<ReportPlan, CancellationToken, Task<BiPlanDecision>>? ConfirmPlan { get; init; }
    public Action<string, object?>? Emit { get; init; }
    public Action<ReportPlan>? OnPlan { get; init; }
    public BiAgentPlanState State { get; } = new();

    public AgentTool CreateTool() => new()
    {
        Name = ToolName,
        Title = "提交报告计划",
        Description = ToolDescription,
        ParametersJson = ToolSchema,
        Execute = async (args, ct) =>
        {
            var parsed = ReportPlan.Parse(args);
            if (parsed.Title.Length == 0) parsed.Title = "未命名报告";
            State.Submitted = true;
            State.Plan = parsed;
            OnPlan?.Invoke(parsed);
            Emit?.Invoke("plan", parsed);

            if (Autonomy == BiAutonomy.ConfirmPlan)
            {
                State.Phase = "awaiting";
                Emit?.Invoke("status", new BiStatusPayload(BiRunStatus.AwaitingConfirmation));
                Emit?.Invoke("checkpoint", new BiCheckpointPayload(parsed,
                    "请确认报告计划与指标口径，确认后继续执行；也可以填写修改意见。"));
                if (ConfirmPlan is null)
                    throw new InvalidOperationException("当前运行未提供计划确认通道，无法等待用户确认。");
                var decision = await ConfirmPlan(parsed, ct);
                Emit?.Invoke("status", new BiStatusPayload(BiRunStatus.Running));
                if (decision.Approved)
                {
                    State.Phase = "executing";
                    return ToolJson.Ok(new
                    {
                        approved = true,
                        planTitle = parsed.Title,
                        note = "User approved the plan. Proceed now: add datasources, create metrics/tables/dashboards/templates, verify numbers and render the report files."
                    }, "计划已确认，开始执行");
                }
                if (!string.IsNullOrWhiteSpace(decision.Feedback))
                {
                    State.Phase = "planning";
                    State.Submitted = false;
                    State.Plan = null;
                    return ToolJson.Ok(new
                    {
                        approved = false,
                        feedback = decision.Feedback,
                        note = "The user did not approve the plan yet. Revise the plan according to the feedback (explore more data if needed), then call submit_report_plan again with the COMPLETE revised plan."
                    }, "计划已退回修改");
                }
                throw new OperationCanceledException("用户取消了本次任务。");
            }

            State.Phase = "executing";
            return ToolJson.Ok(new
            {
                recorded = true,
                planTitle = parsed.Title,
                note = "Plan recorded. Continue immediately with execution: add datasources, create definitions, verify numbers, compose and render the report files."
            }, "已记录报告计划");
        }
    };
}

/// <summary>Shared knowledge-base search tool over a host-supplied search delegate.</summary>
public sealed class BiKbSearchResult
{
    public string Query { get; init; } = "";
    public string Mode { get; init; } = "hybrid";
    public bool EmbeddingUsed { get; init; }
    public string? Warning { get; init; }
    public IReadOnlyList<BiKbSearchHit> Hits { get; init; } = Array.Empty<BiKbSearchHit>();
}

public sealed record BiKbSearchHit(
    string Path, string Title, string Heading, string Snippet, string? Content, double Score);

/// <summary>Adds a machine-readable note about auto-saved artifacts to the tool result sent to the model.</summary>
public static class BiArtifactAnnotations
{
    public static string Annotate(string content, IReadOnlyList<BiSavedArtifact> applied)
    {
        var persisted = applied
            .Where(item => item.Action is "saved" or "failed")
            .ToList();
        if (persisted.Count == 0) return content;
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(content) is System.Text.Json.Nodes.JsonObject node)
            {
                var array = new System.Text.Json.Nodes.JsonArray();
                foreach (var item in persisted)
                    array.Add(System.Text.Json.JsonSerializer.SerializeToNode(item, ToolJson.Options));
                node["savedToWorkspace"] = array;
                return node.ToJsonString();
            }
        }
        catch
        {
            // Not JSON: fall back to a trailing note below.
        }
        var notes = persisted.Select(item => item.Action == "saved"
            ? $"saved {item.Kind} \"{item.Name}\" (id={item.Id})"
            : $"failed {item.Kind} \"{item.Name}\": {item.Message}");
        return content + "\n\n[shell] " + string.Join("; ", notes);
    }
}

public static class BiAgentToolFactory
{
    public static AgentTool CreateKbSearch(
        Func<string, int, string?, CancellationToken, Task<BiKbSearchResult>> search,
        string title = "检索知识库",
        string description = "Search the workspace knowledge base (business glossary, metric definitions, conventions, past reports and docs). Uses hybrid semantic + keyword retrieval when an embedding model is configured, and falls back to keyword search otherwise. Call this before designing a report or defining metrics so you follow the organization's vocabulary, formulas and reporting conventions; cite the returned document paths in your plan/assumptions. Returns the most relevant chunks with their document path, heading and content.")
    {
        return new AgentTool
        {
            Name = "kb_search",
            Title = title,
            Description = description,
            ParametersJson = """
                {"type":"object","properties":{
                  "query":{"type":"string","description":"What you want to know, e.g. 'GMV 口径' or '月报结构规范'."},
                  "limit":{"type":"integer","description":"Maximum hits to return, 1-12 (default 6)."},
                  "mode":{"type":"string","enum":["hybrid","keyword","semantic"],"description":"Retrieval mode; default hybrid."}
                },"required":["query"]}
                """,
            Execute = async (args, ct) =>
            {
                try
                {
                    var query = (ToolJson.Str(args, "query") ?? "").Trim();
                    if (query.Length == 0) return ToolJson.Error("请提供 query。");
                    var limit = Math.Clamp(ToolJson.Int(args, "limit") ?? 6, 1, 12);
                    var mode = ToolJson.Str(args, "mode");
                    var result = await search(query, limit, mode, ct);
                    return ToolJson.Ok(new
                    {
                        query = string.IsNullOrWhiteSpace(result.Query) ? query : result.Query,
                        mode = result.Mode,
                        embeddingUsed = result.EmbeddingUsed,
                        warning = result.Warning,
                        hits = result.Hits.Select(hit => new
                        {
                            path = hit.Path,
                            title = hit.Title,
                            heading = hit.Heading,
                            snippet = hit.Snippet,
                            content = hit.Content is null ? null : (hit.Content.Length > 1400 ? hit.Content[..1400] + "…" : hit.Content),
                            score = hit.Score
                        }),
                        note = result.Hits.Count == 0
                            ? "没有找到相关知识。可以换一个关键词或 mode=keyword 再试；不要编造知识库内容。"
                            : "Use kb_read(path) to read a full document."
                    }, $"知识库检索「{query}」：{result.Hits.Count} 条结果" + (result.Warning is null ? "" : "（" + result.Warning + "）"));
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
