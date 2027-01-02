using ReportStudio.Agent;
using ReportStudio.Data.Providers;
using ReportStudio.Models;
using ReportStudio.Storage;

namespace ReportStudio.BiAgent;

public sealed class BiTurnRequest
{
    public string RunId { get; set; } = "";
    public string Prompt { get; set; } = "";
    public string Autonomy { get; set; } = BiAutonomy.Auto;
    public List<string> Formats { get; set; } = new();
    public string OutputDir { get; set; } = "";
    public string SessionId { get; set; } = "";
    public IReadOnlyList<BiHistoryMessage> History { get; set; } = Array.Empty<BiHistoryMessage>();
    public Func<ReportPlan, CancellationToken, Task<BiPlanDecision>>? ConfirmPlan { get; set; }
    public Action<BiAgentEvent>? Emit { get; set; }
    public Action<BiAgentStep>? OnStep { get; set; }
    public Action<ReportPlan>? OnPlan { get; set; }
    public Action<BiSavedArtifact>? OnArtifact { get; set; }
    public Action<RenderedFile>? OnOutput { get; set; }
}

public sealed class BiTurnResult
{
    public string Reply { get; set; } = "";
    public ReportPlan? Plan { get; set; }
    public List<BiAgentStep> Steps { get; set; } = new();
    public List<BiSavedArtifact> Artifacts { get; set; } = new();
    public List<RenderedFile> Outputs { get; set; } = new();
    public bool Truncated { get; set; }
    public int ModelCalls { get; set; }
    public long ElapsedMs { get; set; }
}

/// <summary>
/// Local sidecar adapter around the shared <see cref="BiAgentTurnEngine"/>: supplies the workspace
/// tools (database exploration, local knowledge base, report renderer) and persistence callbacks.
/// The enterprise server drives the same engine with its tenant-scoped tools.
/// </summary>
public sealed class BiAgentRunner
{
    private readonly BiWorkspace _workspace;
    private readonly ArtifactApplier _applier;
    private readonly IBiToolAuthorizer _toolAuthorizer;
    private readonly IBiAuditSink _audit;
    private readonly IBiPrincipalAccessor _principal;

    public BiAgentRunner(BiWorkspace workspace, IBiToolAuthorizer? toolAuthorizer = null,
        IBiAuditSink? audit = null, IBiPrincipalAccessor? principal = null)
    {
        _workspace = workspace;
        _applier = new ArtifactApplier(workspace);
        _toolAuthorizer = toolAuthorizer ?? AllowAllBiToolAuthorizer.Instance;
        _audit = audit ?? NullBiAuditSink.Instance;
        _principal = principal ?? LocalBiPrincipalAccessor.Instance;
    }

    public async Task<BiTurnResult> RunAsync(BiTurnRequest request, CancellationToken cancellationToken = default)
    {
        var chat = _workspace.Chat
                   ?? throw new InvalidOperationException("尚未配置模型：请在「设置」中填写模型 Base URL、API Key 和模型名称。");
        var autonomy = BiAutonomy.Normalize(request.Autonomy);
        var formats = BiConfig.NormalizeFormats(request.Formats);
        var result = new BiTurnResult();

        IReadOnlyList<AgentSkill> skills;
        try
        {
            skills = AgentSkills.Applicable(_workspace.Skills.List(), null);
        }
        catch
        {
            skills = Array.Empty<AgentSkill>();
        }

        void Emit(string type, object? data)
        {
            object? payload = data switch
            {
                BiStatusPayload status => new BiStatusEvent { Status = status.Status },
                BiCheckpointPayload checkpoint => new BiCheckpointEvent { Plan = checkpoint.Plan, Message = checkpoint.Message },
                BiReplyPayload reply => new BiReplyEvent
                {
                    Reply = reply.Reply, Truncated = reply.Truncated, ModelCalls = reply.ModelCalls, ElapsedMs = reply.ElapsedMs
                },
                _ => data
            };
            request.Emit?.Invoke(new BiAgentEvent { Type = type, Data = payload });
        }

        var host = new BiAgentTurnHost
        {
            Chat = chat,
            SystemPrompt = BiPrompt.Build(BuildPromptContext(_workspace), autonomy, formats, skills),
            CreateTools = _ => new List<AgentTool>()
                .Concat(_workspace.Catalog.Tools)
                .Concat(DatabaseTools.Create(_workspace))
                .Concat(KnowledgeTools.Create(_workspace))
                .Append(ReportTools.CreateRenderTool(_workspace, request.RunId, request.OutputDir, file =>
                {
                    result.Outputs.Add(file);
                    request.OnOutput?.Invoke(file);
                    request.Emit?.Invoke(new BiAgentEvent { Type = "output", Data = file });
                }))
                .ToList(),
            ApplyArtifacts = toolResult => toolResult.Artifacts is { Count: > 0 } || toolResult.Artifact is not null
                ? _applier.Apply(toolResult)
                : new List<BiSavedArtifact>(),
            AnnotateResult = (toolResult, applied) => ArtifactApplier.AnnotateResult(toolResult.Content, applied),
            AfterArtifactsAsync = async (applied, ct) =>
            {
                if (applied.Any(item => item.Action == "saved" && DefinitionNoteMirror.IsMirroredKind(item.Kind)))
                    await SyncDefinitionNotesAsync(ct);
            },
            ToolAuthorizer = _toolAuthorizer,
            Audit = _audit,
            Principal = _principal
        };

        var outcome = await BiAgentTurnEngine.RunAsync(host, new BiAgentTurnOptions
        {
            RunId = request.RunId,
            SessionId = request.SessionId,
            Prompt = request.Prompt,
            Autonomy = autonomy,
            MaxSteps = _workspace.Config.MaxSteps,
            MaxToolResultChars = _workspace.Config.MaxToolResultChars,
            History = request.History,
            ConfirmPlan = request.ConfirmPlan,
            Emit = Emit,
            OnStep = step => request.OnStep?.Invoke(step),
            OnPlan = plan => request.OnPlan?.Invoke(plan),
            OnArtifact = artifact => request.OnArtifact?.Invoke(artifact)
        }, cancellationToken);

        result.Reply = outcome.Reply;
        result.Plan = outcome.Plan;
        result.Steps = outcome.Steps;
        result.Artifacts = outcome.Artifacts;
        result.Truncated = outcome.Truncated;
        result.ModelCalls = outcome.ModelCalls;
        result.ElapsedMs = outcome.ElapsedMs;
        return result;
    }

    /// <summary>Fills the host-neutral prompt context from the local file workspace.</summary>
    private static BiPromptContext BuildPromptContext(BiWorkspace workspace)
    {
        var status = workspace.Knowledge.GetStatus();
        var documents = workspace.Knowledge.ListDocuments();
        var mirrors = documents.Count(doc => DefinitionNoteMirror.IsMirrorPath(doc.Path));
        var regular = documents
            .Where(doc => !DefinitionNoteMirror.IsMirrorPath(doc.Path))
            .Select(doc => new BiPromptKnowledgeDocument(doc.Path, doc.Title))
            .ToList();
        return new BiPromptContext
        {
            Connections = workspace.Store.DatabaseConnections.ToList(),
            DataSources = workspace.Store.DataSources.Select(item => item.Id).ToList(),
            Metrics = workspace.Store.Metrics.Select(item => item.Id).ToList(),
            Tables = workspace.Store.Tables.Select(item => item.Id).ToList(),
            Templates = workspace.Store.Templates.Select(item => $"{item.Name}[{item.Type}]").ToList(),
            Dashboards = workspace.Store.Dashboards.Select(item => item.Id).ToList(),
            KnowledgeDocuments = documents.Count,
            KnowledgeChunks = status.TotalChunks,
            KnowledgeEmbeddedChunks = status.EmbeddedChunks,
            KnowledgeEmbeddingConfigured = status.EmbeddingConfigured,
            KnowledgeEmbeddingModel = status.EmbeddingModel ?? "",
            KnowledgeDocumentsPreview = regular,
            KnowledgeMirrorDocuments = mirrors,
            Instructions = workspace.Config.Instructions
        };
    }

    /// <summary>
    /// Indexes freshly mirrored definition notes so a kb_search later in the same run can find them.
    /// Indexing failures are surfaced through KnowledgeStatus and never abort the run.
    /// </summary>
    private async Task SyncDefinitionNotesAsync(CancellationToken cancellationToken)
    {
        try
        {
            for (var attempt = 0; attempt < 20; attempt++)
            {
                if (await _workspace.Knowledge.SyncAsync(false, cancellationToken)) return;
                await Task.Delay(300, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            // Best effort: the next knowledge sync picks the mirrors up.
        }
    }
}
