using System.Diagnostics;
using System.Text;
using System.Text.Json;
using ReportStudio.Localization;
using ReportStudio.Models;
using ReportStudio.Storage;

namespace ReportStudio.Agent;

public sealed class AgentWorkflowRequest
{
    public string Prompt { get; set; } = "";
    public string? Project { get; set; }
    public string? SessionId { get; set; }
    public List<AgentHistoryItem>? History { get; set; }
}

public sealed class AgentWorkflowPlanStep
{
    public string Title { get; set; } = "";
    public string? ToolHint { get; set; }
    public string? Acceptance { get; set; }
}

public sealed class AgentWorkflowPlan
{
    public string Goal { get; set; } = "";
    public List<AgentWorkflowPlanStep> Steps { get; set; } = new();
    public List<string> Risks { get; set; } = new();
}

public sealed class AgentWorkflowReview
{
    /// <summary>pass | revise</summary>
    public string Verdict { get; set; } = "pass";
    public List<string> Issues { get; set; } = new();
    public string? RevisionInstructions { get; set; }
    public string? Error { get; set; }
}

public sealed class AgentWorkflowPhase
{
    public string Name { get; set; } = "";
    public string Status { get; set; } = "ok";
    public string? Summary { get; set; }
    public long ElapsedMs { get; set; }
}

public sealed class AgentWorkflowTrace
{
    public AgentWorkflowPlan Plan { get; set; } = new();
    public AgentWorkflowReview Review { get; set; } = new();
    public int Iterations { get; set; }
    public List<AgentWorkflowPhase> Phases { get; set; } = new();
}

public sealed class AgentWorkflowResult
{
    public string TaskId { get; set; } = "";
    public string Reply { get; set; } = "";
    public AgentWorkflowPlan Plan { get; set; } = new();
    public AgentWorkflowReview Review { get; set; } = new();
    public int Iterations { get; set; }
    public List<AgentWorkflowPhase> Phases { get; set; } = new();
    public List<AgentStep> Steps { get; set; } = new();
    public List<AgentArtifact> Artifacts { get; set; } = new();
    public string Model { get; set; } = "";
    public string SessionId { get; set; } = "";
    public bool Truncated { get; set; }
    public long ElapsedMs { get; set; }
}

/// <summary>
/// Multi-agent workflow using the existing OpenAI-compatible client:
/// Planner (workspace snapshot -> JSON plan) -> Executor (the tested tool-calling AgentRunner) ->
/// Reviewer (checks the executor result against the task/plan and may request one revision).
/// Drafts remain artifacts and nothing is saved; the reviewer never edits data itself.
/// </summary>
public sealed class AgentWorkflowRunner
{
    private readonly IChatCompletionClient _client;
    private readonly AgentRunner _executor;
    private readonly ReportStore _store;
    private readonly AgentOptions _options;

    public AgentWorkflowRunner(IChatCompletionClient client, AgentRunner executor, ReportStore store,
        AgentOptions options)
    {
        _client = client;
        _executor = executor;
        _store = store;
        _options = options;
    }

    public async Task<AgentWorkflowResult> RunAsync(AgentWorkflowRequest request,
        CancellationToken cancellationToken = default)
    {
        var watch = Stopwatch.StartNew();
        var prompt = (request.Prompt ?? "").Trim();
        if (prompt.Length == 0) throw new InvalidOperationException(Loc.T("请输入问题"));
        var project = string.IsNullOrWhiteSpace(request.Project) ? null : request.Project.Trim();
        var sessionId = string.IsNullOrWhiteSpace(request.SessionId)
            ? "ses_" + Guid.NewGuid().ToString("N")
            : request.SessionId.Trim();
        var result = new AgentWorkflowResult
        {
            TaskId = "wf_" + Guid.NewGuid().ToString("N")[..12],
            Model = _client.Model,
            SessionId = sessionId
        };
        var maxRevisions = Math.Clamp(_options.WorkflowMaxRevisions, 0, 2);

        // 1) Planner: deterministic workspace snapshot + no tools, so it plans without side effects.
        var plannerWatch = Stopwatch.StartNew();
        var snapshot = BuildWorkspaceSnapshot(project);
        var plannerRaw = await CompleteTextAsync(PlannerSystemPrompt,
            $"User task:\n{prompt}\n\nWorkspace snapshot (ids and names only; use tools for details and data):\n{snapshot}",
            sessionId, cancellationToken);
        var (plan, planParsed) = ParsePlan(plannerRaw, prompt);
        result.Plan = plan;
        result.Phases.Add(new AgentWorkflowPhase
        {
            Name = "planner",
            Status = planParsed ? "ok" : "fallback",
            Summary = planParsed
                ? Loc.T("规划 {0} 个步骤", plan.Steps.Count)
                : Loc.T("规划输出无法解析，使用单步计划继续执行"),
            ElapsedMs = plannerWatch.ElapsedMilliseconds
        });

        // 2) Executor -> Reviewer loop.
        var effectivePrompt = BuildExecutorPrompt(prompt, plan, null);
        var artifacts = new List<AgentArtifact>();
        var lastTurn = new AgentTurnResult { SessionId = sessionId, Model = _client.Model };
        AgentWorkflowReview? review = null;
        var iterations = 0;
        for (var revision = 0; revision <= maxRevisions; revision++)
        {
            iterations++;
            var executorWatch = Stopwatch.StartNew();
            lastTurn = await _executor.RunAsync(effectivePrompt, revision == 0 ? request.History : null,
                project, sessionId, cancellationToken);
            result.Steps.AddRange(lastTurn.Steps);
            result.Truncated |= lastTurn.Truncated;
            if (lastTurn.Artifacts.Count > 0) artifacts = lastTurn.Artifacts.ToList();
            var artifactCount = lastTurn.Artifacts.Count;
            result.Phases.Add(new AgentWorkflowPhase
            {
                Name = revision == 0 ? "executor" : "executor_revision",
                Status = lastTurn.Truncated ? "warning" : "ok",
                Summary = Loc.T("第 {0} 轮执行：调用 {1} 次工具，生成 {2} 张草稿卡片", iterations,
                    lastTurn.Steps.Count, artifactCount),
                ElapsedMs = executorWatch.ElapsedMilliseconds
            });

            var reviewerWatch = Stopwatch.StartNew();
            var artifactSummary = BuildArtifactSummary(artifacts);
            var reviewInput = BuildReviewInput(prompt, plan, lastTurn.Reply, lastTurn.Steps, artifactSummary);
            try
            {
                var reviewRaw = await CompleteTextAsync(ReviewerSystemPrompt, reviewInput, sessionId, cancellationToken);
                review = ParseReview(reviewRaw);
                result.Phases.Add(new AgentWorkflowPhase
                {
                    Name = revision == 0 ? "reviewer" : "reviewer_final",
                    Status = review.Verdict == "revise" ? "warning" : "ok",
                    Summary = review.Verdict == "revise"
                        ? Loc.T("复核要求修订：{0} 个问题", review.Issues.Count)
                        : Loc.T("复核通过"),
                    ElapsedMs = reviewerWatch.ElapsedMilliseconds
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                review = new AgentWorkflowReview
                {
                    Verdict = "pass",
                    Error = Loc.T("复核步骤调用失败，已跳过：{0}", ex.Message)
                };
                result.Phases.Add(new AgentWorkflowPhase
                {
                    Name = "reviewer",
                    Status = "warning",
                    Summary = review.Error,
                    ElapsedMs = reviewerWatch.ElapsedMilliseconds
                });
            }
            if (review.Verdict != "revise" || revision >= maxRevisions) break;
            effectivePrompt = BuildRevisionPrompt(prompt, plan, lastTurn.Reply, review);
        }

        result.Reply = lastTurn.Reply;
        result.Artifacts = artifacts;
        result.Review = review ?? new AgentWorkflowReview();
        result.Iterations = iterations;
        result.ElapsedMs = watch.ElapsedMilliseconds;
        return result;
    }

    private async Task<string> CompleteTextAsync(string system, string user, string sessionId,
        CancellationToken cancellationToken)
    {
        var completion = await _client.CompleteAsync(
            new[] { AgentChatMessage.System(system), AgentChatMessage.User(user) },
            Array.Empty<AgentToolSpec>(), cancellationToken, sessionId);
        return (completion.Content ?? "").Trim();
    }

    private string BuildWorkspaceSnapshot(string? project)
    {
        bool InScope(string? value) => project is null ||
            string.Equals(ProjectDefaults.Normalize(value), ProjectDefaults.Normalize(project), StringComparison.OrdinalIgnoreCase);
        var sb = new StringBuilder();
        sb.AppendLine($"Current project context: {(project ?? "(not specified)")}");
        sb.AppendLine("Projects: " + string.Join(", ", _store.Projects.Take(30).Select(item => item.Name)));
        var metrics = _store.Metrics.Where(item => InScope(item.Project)).Take(80).ToList();
        if (metrics.Count == 0) metrics = _store.Metrics.Take(80).ToList();
        sb.AppendLine("Metrics (id | name | kind | project):");
        foreach (var metric in metrics)
            sb.AppendLine($"- {metric.Id} | {metric.Name} | {(metric.IsSql ? "sql" : metric.IsDerived ? "derived" : metric.IsSeries ? "series" : "scalar")} | {metric.Project}");
        var tables = _store.Tables.Where(item => InScope(item.Project)).Take(50).ToList();
        if (tables.Count == 0) tables = _store.Tables.Take(50).ToList();
        sb.AppendLine("Tables (id | name | project):");
        foreach (var table in tables) sb.AppendLine($"- {table.Id} | {table.Name} | {table.Project}");
        var templates = _store.Templates.Where(item => InScope(item.Project)).Take(40).ToList();
        sb.AppendLine("Templates (id | name | type):");
        foreach (var template in templates) sb.AppendLine($"- {template.Id} | {template.Name} | {template.Type}");
        var datasources = _store.DataSources.Where(item => InScope(item.Project)).Take(40).ToList();
        sb.AppendLine("Datasources (id | name | type):");
        foreach (var source in datasources) sb.AppendLine($"- {source.Id} | {source.Name} | {source.Type}");
        sb.AppendLine($"Schedules: {_store.Schedules.Count(item => InScope(item.Project))}; Alerts: {_store.Alerts.Count(item => InScope(item.Project))}; Parameters: {_store.Parameters.Count(item => InScope(item.Project))}.");
        sb.AppendLine("Workspace inspection reports and metric snapshots are available through the executor tools.");
        return AgentJson.Truncate(sb.ToString(), 7000);
    }

    private static (AgentWorkflowPlan Plan, bool Parsed) ParsePlan(string? content, string prompt)
    {
        var json = ExtractJsonObject(content);
        if (json is not null)
        {
            try
            {
                var plan = JsonSerializer.Deserialize<AgentWorkflowPlan>(json, AgentJson.Options);
                if (plan is not null && plan.Steps is { Count: > 0 })
                {
                    plan.Goal = string.IsNullOrWhiteSpace(plan.Goal) ? prompt : AgentJson.Truncate(plan.Goal.Trim(), 500);
                    plan.Steps = plan.Steps.Where(step => step is not null && !string.IsNullOrWhiteSpace(step.Title))
                        .Take(8).Select(step => new AgentWorkflowPlanStep
                        {
                            Title = AgentJson.Truncate(step.Title.Trim(), 200),
                            ToolHint = step.ToolHint is null ? null : AgentJson.Truncate(step.ToolHint.Trim(), 160),
                            Acceptance = step.Acceptance is null ? null : AgentJson.Truncate(step.Acceptance.Trim(), 240)
                        }).ToList();
                    plan.Risks = (plan.Risks ?? new List<string>()).Where(risk => !string.IsNullOrWhiteSpace(risk))
                        .Take(6).Select(risk => AgentJson.Truncate(risk.Trim(), 200)).ToList();
                    if (plan.Steps.Count > 0) return (plan, true);
                }
            }
            catch (JsonException)
            {
                // fall through to the single-step plan
            }
        }
        return (new AgentWorkflowPlan
        {
            Goal = AgentJson.Truncate(prompt, 500),
            Steps =
            {
                new AgentWorkflowPlanStep
                {
                    Title = "分析工作区并完成用户任务",
                    ToolHint = "list_definitions / get_definition / preview_datasource / 相关分析工具",
                    Acceptance = "回答有工具结果支撑；需要保存的内容以草稿卡片呈现，不声称已保存"
                }
            }
        }, false);
    }

    private static AgentWorkflowReview ParseReview(string? content)
    {
        var json = ExtractJsonObject(content);
        if (json is not null)
        {
            try
            {
                var review = JsonSerializer.Deserialize<AgentWorkflowReview>(json, AgentJson.Options);
                if (review is not null)
                {
                    var verdict = (review.Verdict ?? "pass").Trim().ToLowerInvariant();
                    review.Verdict = verdict is "revise" or "revision" or "needs_revision" or "fail" or "reject"
                        ? "revise" : "pass";
                    review.Issues = (review.Issues ?? new List<string>())
                        .Where(issue => !string.IsNullOrWhiteSpace(issue)).Take(10)
                        .Select(issue => AgentJson.Truncate(issue.Trim(), 300)).ToList();
                    review.RevisionInstructions = string.IsNullOrWhiteSpace(review.RevisionInstructions)
                        ? null : AgentJson.Truncate(review.RevisionInstructions.Trim(), 2000);
                    return review;
                }
            }
            catch (JsonException)
            {
                // fall through: an unparseable review must not block the executor's answer
            }
        }
        return new AgentWorkflowReview
        {
            Verdict = "pass",
            Error = Loc.T("复核输出无法解析，已视为通过；请人工核对结果。")
        };
    }

    private static string? ExtractJsonObject(string? content)
    {
        var text = (content ?? "").Trim();
        if (text.Length == 0) return null;
        if (text.StartsWith("```", StringComparison.Ordinal))
        {
            var firstLine = text.IndexOf('\n');
            if (firstLine >= 0) text = text[(firstLine + 1)..];
            var fence = text.LastIndexOf("```", StringComparison.Ordinal);
            if (fence >= 0) text = text[..fence];
        }
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        return start >= 0 && end > start ? text[start..(end + 1)] : null;
    }

    private static string BuildExecutorPrompt(string prompt, AgentWorkflowPlan plan, AgentWorkflowReview? previousReview)
    {
        var sb = new StringBuilder();
        sb.AppendLine("A Planner agent produced the following plan for the user's task. Execute it using the available tools.");
        sb.AppendLine();
        sb.AppendLine("Plan:");
        sb.AppendLine($"Goal: {plan.Goal}");
        for (var i = 0; i < plan.Steps.Count; i++)
        {
            var step = plan.Steps[i];
            sb.AppendLine($"{i + 1}. {step.Title}" +
                          (string.IsNullOrWhiteSpace(step.ToolHint) ? "" : $" (tools: {step.ToolHint})") +
                          (string.IsNullOrWhiteSpace(step.Acceptance) ? "" : $" — done when: {step.Acceptance}"));
        }
        if (plan.Risks.Count > 0)
            sb.AppendLine("Risks to watch: " + string.Join("; ", plan.Risks));
        sb.AppendLine();
        sb.AppendLine("Rules: validate facts with tools, never invent numbers or ids; create reviewable draft cards for any proposed change (nothing is saved); answer in the user's language with evidence and clear next steps.");
        sb.AppendLine();
        sb.AppendLine("User task:");
        sb.AppendLine(prompt);
        return sb.ToString();
    }

    private static string BuildRevisionPrompt(string prompt, AgentWorkflowPlan plan, string previousReply,
        AgentWorkflowReview review)
    {
        var sb = new StringBuilder();
        sb.AppendLine("The Reviewer agent asked for a revision of the previous execution. Fix the issues, re-run the necessary tools and return a complete final answer (call draft tools again if the drafts need changes).");
        sb.AppendLine();
        sb.AppendLine("Original plan goal: " + plan.Goal);
        sb.AppendLine("Reviewer issues:");
        foreach (var issue in review.Issues) sb.AppendLine("- " + issue);
        if (!string.IsNullOrWhiteSpace(review.RevisionInstructions))
            sb.AppendLine("Revision instructions: " + review.RevisionInstructions);
        sb.AppendLine();
        sb.AppendLine("Previous answer:");
        sb.AppendLine(AgentJson.Truncate(previousReply, 3000));
        sb.AppendLine();
        sb.AppendLine("Original user task:");
        sb.AppendLine(prompt);
        return sb.ToString();
    }

    private static string BuildReviewInput(string prompt, AgentWorkflowPlan plan, string reply,
        IReadOnlyList<AgentStep> steps, string artifactSummary)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Original user task:");
        sb.AppendLine(prompt);
        sb.AppendLine();
        sb.AppendLine("Plan:");
        sb.AppendLine($"Goal: {plan.Goal}");
        for (var i = 0; i < plan.Steps.Count; i++)
            sb.AppendLine($"{i + 1}. {plan.Steps[i].Title} — {plan.Steps[i].Acceptance}");
        sb.AppendLine();
        sb.AppendLine("Executor final answer:");
        sb.AppendLine(AgentJson.Truncate(reply, 6000));
        sb.AppendLine();
        sb.AppendLine("Tool activity (latest):");
        foreach (var step in steps.TakeLast(12))
            sb.AppendLine($"- {step.Name} [{step.Status}]: {AgentJson.Truncate(step.Summary ?? "", 200)}");
        sb.AppendLine();
        sb.AppendLine("Draft artifacts produced:");
        sb.AppendLine(string.IsNullOrWhiteSpace(artifactSummary) ? "(none)" : artifactSummary);
        return sb.ToString();
    }

    private static string BuildArtifactSummary(IReadOnlyList<AgentArtifact> artifacts)
    {
        if (artifacts.Count == 0) return "";
        var sb = new StringBuilder();
        foreach (var artifact in artifacts.Take(20))
            sb.AppendLine($"- {artifact.Kind}: {artifact.Title}" +
                          (string.IsNullOrWhiteSpace(artifact.Summary) ? "" : $" — {AgentJson.Truncate(artifact.Summary, 160)}"));
        return sb.ToString().Trim();
    }

    private const string PlannerSystemPrompt = """
        You are the Planner agent in ReportStudio's report automation workbench. You do not call tools or change data. Break the user's task into a short, ordered, tool-aware plan that another Executor agent will carry out with ReportStudio tools.

        Return ONLY one JSON object (no markdown fences, no prose):
        {
          "goal": "one sentence describing the outcome",
          "steps": [
            { "title": "short imperative step", "toolHint": "suggested ReportStudio tool names", "acceptance": "how to know this step is done" }
          ],
          "risks": ["data quality or assumption risks worth checking"]
        }

        Rules:
        - Use 2-6 steps. Start with discovery (inspect definitions / preview data) before creating drafts.
        - Use exact workspace ids/names from the snapshot when naming them; when unsure, say "resolve exact id with tools".
        - For modeling/template/dashboard/schedule/alert changes, require validation and a draft card (nothing saved until user confirms). For analysis, require citing snapshot dates/values from tools.
        - Never plan to modify databases, bypass permissions/row-level security, or invent data.
        """;

    private const string ReviewerSystemPrompt = """
        You are the Reviewer agent in ReportStudio's report automation workbench. Compare the Executor's answer and drafts against the original user task and plan. You do not call tools or change data.

        Return ONLY one JSON object (no markdown fences, no prose):
        { "verdict": "pass" | "revise", "issues": ["specific, actionable problems"], "revisionInstructions": "what the Executor should fix; empty when pass" }

        Review criteria:
        - Was every planned step completed? Are requested deliverables present as draft cards (not just text)?
        - Are numbers, dates, ids and tool results consistent? Flag invented or unsupported values or claims that something was saved.
        - Are drafts valid and complete for the task (for example template tags use real ids, schedules/alerts specify required fields)?
        - Is the answer clear, in the user's language, and honest about assumptions/limitations?
        - Choose "revise" only for material problems that the Executor can fix with existing tools. Do not request cosmetic rewrites or ask for extra scope. If the result is usable, choose "pass" with no issues.
        """;
}
