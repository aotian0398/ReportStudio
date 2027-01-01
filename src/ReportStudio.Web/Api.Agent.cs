using System.Text.Json;
using System.Text.RegularExpressions;
using ReportStudio.Agent;
using ReportStudio.Data;
using ReportStudio.Localization;
using ReportStudio.Security;
using ReportStudio.Tenancy;

namespace ReportStudio;

public sealed class AgentChatRequest
{
    public string? Prompt { get; set; }
    public List<AgentHistoryItem>? History { get; set; }
    public string? Project { get; set; }

    /// <summary>Stable id for one browser conversation (sent as the provider session header).</summary>
    public string? SessionId { get; set; }

    /// <summary>Optional reference images attached to this turn (upload ids from POST /api/agent/uploads).</summary>
    public List<AgentAttachment>? Attachments { get; set; }
}

/// <summary>One uploaded reference image attached to a chat turn.</summary>
public sealed class AgentAttachment
{
    public string? UploadId { get; set; }
    public string? Name { get; set; }
}

public sealed class AgentSkillRequest
{
    public string? Id { get; set; }
    public string? Name { get; set; }
    public string? Project { get; set; }
    public string? Content { get; set; }
    public bool? Enabled { get; set; }
}

/// <summary>Downloads an AI query result card's columns/rows as xlsx or csv.</summary>
public sealed class AgentExportRequest
{
    public string? Format { get; set; }
    public string? FileName { get; set; }
    public JsonElement? Data { get; set; }
}

/// <summary>
/// HTTP surface for the optional AI assistant: status and one tool-calling chat turn. The endpoint
/// runs inside the normal tenant middleware, so every tool sees the caller's tenant and RLS scope.
/// </summary>
public static class AgentApi
{
    public static void MapAgentApi(this WebApplication app)
    {
        var api = app.MapGroup("/api/agent");

        api.MapGet("/status", (AgentOptions options) => Results.Ok(new
        {
            enabled = options.Enabled,
            configured = options.IsConfigured,
            model = options.Model,
            baseUrl = options.BaseUrl,
            maxSteps = Math.Clamp(options.MaxSteps, 1, 12),
            apiKeyConfigured = !string.IsNullOrWhiteSpace(options.ApiKey),
            maxStoredTurns = Math.Clamp(options.MaxStoredTurns, 0, 200),
            historyEnabled = options.MaxStoredTurns > 0,
            outputSql = options.OutputSql,
            visionConfigured = options.IsVisionConfigured,
            visionModel = options.IsVisionConfigured ? options.EffectiveVisionModel : "",
            visionMaxImageBytes = Math.Clamp(options.Vision.MaxImageBytes, 1_000_000, 20_000_000)
        }));

        // Export a query result card (columns + rows already returned to the caller) as xlsx / csv.
        // The endpoint does not read any server-side data; it only formats the posted card payload.
        api.MapPost("/export", (AgentExportRequest request) =>
        {
            var format = (request.Format ?? "").Trim().ToLowerInvariant();
            string contentType;
            string extension;
            if (format is "xlsx" or "excel")
            {
                format = "xlsx";
                contentType = TableExporter.XlsxContentType;
                extension = ".xlsx";
            }
            else if (format == "csv")
            {
                contentType = TableExporter.CsvContentType;
                extension = ".csv";
            }
            else
            {
                return Results.BadRequest(new { error = Loc.T("导出格式只支持 xlsx / csv") });
            }

            if (!AgentDataExport.TryBuildTable(request.Data, request.FileName, out var table, out var error))
                return Results.BadRequest(new { error });

            var displayName = string.IsNullOrWhiteSpace(request.FileName) ? Loc.T("AI 查询结果") : request.FileName.Trim();
            var bytes = format == "csv"
                ? TableExporter.ToCsv(table)
                : TableExporter.ToXlsx(table, table.Name);
            return Results.File(bytes, contentType, ApiEndpoints.SafeFileName(displayName) + extension);
        });

        // Upload a reference image (dashboard screenshot / Figma PNG export) for one conversation
        // turn. Stored only in the tenant temp directory with a 24h retention, never in a report.
        api.MapPost("/uploads", async (HttpRequest request, TenantContext context, AgentOptions options) =>
        {
            if (!options.Enabled)
                return Results.Json(new { error = Loc.T("AI 助手已关闭。") }, statusCode: StatusCodes.Status503ServiceUnavailable);
            if (!request.HasFormContentType) return Results.BadRequest(new { error = Loc.T("需要上传图片文件") });
            var form = await request.ReadFormAsync();
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0) return Results.BadRequest(new { error = Loc.T("文件为空") });

            var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
            var isImage = ext is ".png" or ".jpg" or ".jpeg" or ".webp";
            var isDocument = AgentUploadStore.IsDocumentExtension(ext);
            if (!isImage && !isDocument)
                return Results.BadRequest(new { error = Loc.T("支持 PNG / JPG / WEBP 图片，或 DOCX / PPTX / XLSX / HTML 旧报表文件") });

            var maxBytes = isImage
                ? Math.Clamp(options.Vision.MaxImageBytes, 1_000_000, 20_000_000)
                : 25 * 1024 * 1024;
            if (file.Length > maxBytes)
                return Results.BadRequest(new
                {
                    error = isImage
                        ? Loc.T("图片不能超过 {0} MB", maxBytes / 1024 / 1024)
                        : Loc.T("文件不能超过 {0} MB", maxBytes / 1024 / 1024)
                });

            using var buffer = new MemoryStream();
            await file.CopyToAsync(buffer);
            var bytes = buffer.ToArray();
            var store = new AgentUploadStore(context.Paths.TempDir);
            string uploadId;
            if (isImage)
            {
                if (!AgentUploadStore.LooksLikeImage(bytes.AsSpan(0, Math.Min(bytes.Length, 12))))
                    return Results.BadRequest(new { error = Loc.T("文件内容不是有效图片") });
                uploadId = store.Save(bytes, ext).UploadId;
            }
            else
            {
                if (ext is ".docx" or ".pptx" or ".xlsx" or ".xlsm" &&
                    !(bytes.Length > 3 && bytes[0] == 0x50 && bytes[1] == 0x4B))
                    return Results.BadRequest(new { error = Loc.T("文件内容不是有效的 Office 文档") });
                uploadId = store.SaveDocument(bytes, ext).UploadId;
            }
            var name = Path.GetFileName(file.FileName);
            if (name.Length > 120) name = name[..120];
            return Results.Ok(new { uploadId, name, size = bytes.Length, kind = isImage ? "image" : "document", extension = ext.TrimStart('.') });
        });

        api.MapPost("/chat", async (AgentChatRequest request, AgentRunner runner, AgentOptions options,
            TenantContext context, TenantRegistry tenants, RowSecurityContext security,
            TenantAuthorization auth, ILoggerFactory loggerFactory, CancellationToken cancellationToken) =>
        {
            var logger = loggerFactory.CreateLogger("ReportStudio.Agent.AgentApi");
            // The assistant tools read the tenant store directly; project-scoped members are kept out
            // so they cannot ask the model to read definitions outside their scopes.
            if (auth.HasProjectRestrictions)
                return auth.Forbidden("当前账号仅被授权访问部分项目，AI 助手暂不可用。");
            if (!options.Enabled)
                return Results.Json(new { error = Loc.T("AI 助手已关闭。") }, statusCode: StatusCodes.Status503ServiceUnavailable);
            if (!options.IsConfigured)
                return Results.Json(new { error = Loc.T("AI 助手尚未配置模型。请设置 Agent__BaseUrl、Agent__ApiKey、Agent__Model 后重启服务。") },
                    statusCode: StatusCodes.Status503ServiceUnavailable);

            var prompt = (request.Prompt ?? "").Trim();
            if (prompt.Length == 0) return Results.BadRequest(new { error = Loc.T("请输入问题") });
            if (prompt.Length > 8000) return Results.BadRequest(new { error = Loc.T("问题过长（最多 8000 字符）") });

            // Reference images attached to this turn: validated against the short-lived upload
            // store and announced to the model as an attachment note (the image itself goes to the
            // vision model through create_dashboard_from_image, not to the text chat model).
            var effectivePrompt = prompt;
            var attachments = (request.Attachments ?? new List<AgentAttachment>())
                .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.UploadId))
                .Take(4)
                .ToList();
            if (attachments.Count > 0)
            {
                var uploads = new AgentUploadStore(context.Paths.TempDir);
                var imageLines = new List<string>();
                var documentLines = new List<string>();
                foreach (var attachment in attachments)
                {
                    var uploadId = (attachment.UploadId ?? "").Trim();
                    var path = uploads.FindAny(uploadId, out var kind, out var extension);
                    if (path is null) continue;
                    var name = (attachment.Name ?? "").Trim().Replace("\r", " ").Replace("\n", " ");
                    if (name.Length > 120) name = name[..120];
                    var line = $"- uploadId={uploadId} name={(name.Length > 0 ? name : (kind == "image" ? "image" : "document"))}";
                    if (kind == "image") imageLines.Add(line);
                    else documentLines.Add(line + $" extension={extension.TrimStart('.')}");
                }
                if (imageLines.Count == 0 && documentLines.Count == 0)
                    return Results.BadRequest(new { error = Loc.T("附件不存在或已过期，请重新上传") });
                var notes = new List<string>();
                if (imageLines.Count > 0)
                    notes.Add("[用户附带了参考图片，可用 create_dashboard_from_image 按图片生成看板草稿，或用 migrate_report_from_image 迁移旧报告截图]\n" +
                              string.Join("\n", imageLines));
                if (documentLines.Count > 0)
                    notes.Add("[用户附带了旧报表或模板文件，可用 migrate_legacy_report 分析并生成迁移草稿]\n" +
                              string.Join("\n", documentLines));
                effectivePrompt = prompt + "\n\n" + string.Join("\n\n", notes);
            }

            var history = (request.History ?? new List<AgentHistoryItem>())
                .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Content) &&
                               (string.Equals(item.Role, "user", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(item.Role, "assistant", StringComparison.OrdinalIgnoreCase)))
                .TakeLast(Math.Clamp(options.MaxHistoryMessages, 0, 40))
                .Select(item => new AgentHistoryItem
                {
                    Role = string.Equals(item.Role, "assistant", StringComparison.OrdinalIgnoreCase) ? "assistant" : "user",
                    Content = AgentJson.Truncate(item.Content.Trim(), 6000)
                })
                .ToList();
            var project = (request.Project ?? "").Trim();
            if (project.Length > 100) project = project[..100];

            var suppliedSession = !string.IsNullOrWhiteSpace(request.SessionId);
            var sessionId = (request.SessionId ?? "").Trim();
            if (sessionId.Length == 0)
                sessionId = "ses_" + Guid.NewGuid().ToString("N");
            else if (sessionId.Length > 128 ||
                     !sessionId.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.' or ':'))
                return Results.BadRequest(new { error = Loc.T("SessionId 格式不合法（最多 128 个字母、数字或 _ - . : 字符）") });

            try
            {
                var result = await runner.RunAsync(effectivePrompt, history, project.Length > 0 ? project : null,
                    sessionId, cancellationToken);
                // Save one completed exchange for the signed-in platform account (per tenant).
                // Programmatic callers that do not send a sessionId stay stateless.
                if (suppliedSession && options.MaxStoredTurns > 0 && !string.IsNullOrWhiteSpace(security.UserId))
                {
                    try
                    {
                        var store = tenants.AgentConversationsFor(context.Tenant!.Id);
                        var existing = store.Load(security.UserId!);
                        var conversation = existing is not null &&
                                           string.Equals(existing.SessionId, sessionId, StringComparison.Ordinal)
                            ? existing
                            : new AgentConversation { SessionId = sessionId };
                        conversation.SessionId = sessionId;
                        conversation.AppendTurn(prompt, result, options.MaxStoredTurns);
                        store.Save(security.UserId!, conversation);
                    }
                    catch (Exception ex)
                    {
                        // A history write failure must not lose the model's answer.
                        logger.LogWarning(ex, "Saving agent conversation history failed");
                    }
                }
                return Results.Ok(result);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Results.StatusCode(499);
            }
            catch (AgentException ex)
            {
                logger.LogWarning(ex, "Agent model call failed (model {Model})", options.Model);
                return Results.Json(new { error = Loc.T("模型调用失败：{0}", ApiError.Safe(ex)) },
                    statusCode: StatusCodes.Status502BadGateway);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Agent turn failed (model {Model})", options.Model);
                return Results.Json(new { error = Loc.T("AI 助手执行失败：{0}", ApiError.Safe(ex)) },
                    statusCode: StatusCodes.Status500InternalServerError);
            }
        }).RequireRateLimiting("agent");

        // ------------------------------------------------------------ planner/executor/reviewer workflow
        // Deep mode: the Planner plans from a deterministic workspace snapshot, the Executor runs
        // the normal tool-calling agent, and the Reviewer checks completeness/correctness and can
        // request a bounded revision. Drafts are still artifacts and nothing is auto-saved.
        api.MapPost("/workflows", async (AgentChatRequest request, AgentWorkflowRunner runner, AgentOptions options,
            TenantContext context, TenantRegistry tenants, RowSecurityContext security,
            TenantAuthorization auth, ILoggerFactory loggerFactory, CancellationToken cancellationToken) =>
        {
            var logger = loggerFactory.CreateLogger("ReportStudio.Agent.AgentWorkflowApi");
            if (auth.HasProjectRestrictions)
                return auth.Forbidden("当前账号仅被授权访问部分项目，AI 助手暂不可用。");
            if (!options.Enabled)
                return Results.Json(new { error = Loc.T("AI 助手已关闭。") }, statusCode: StatusCodes.Status503ServiceUnavailable);
            if (!options.IsConfigured)
                return Results.Json(new { error = Loc.T("AI 助手尚未配置模型。请设置 Agent__BaseUrl、Agent__ApiKey、Agent__Model 后重启服务。") },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            var prompt = (request.Prompt ?? "").Trim();
            if (prompt.Length == 0) return Results.BadRequest(new { error = Loc.T("请输入问题") });
            if (prompt.Length > 8000) return Results.BadRequest(new { error = Loc.T("问题过长（最多 8000 字符）") });

            var effectivePrompt = prompt;
            var attachments = (request.Attachments ?? new List<AgentAttachment>())
                .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.UploadId))
                .Take(4)
                .ToList();
            if (attachments.Count > 0)
            {
                var uploads = new AgentUploadStore(context.Paths.TempDir);
                var imageLines = new List<string>();
                var documentLines = new List<string>();
                foreach (var attachment in attachments)
                {
                    var uploadId = (attachment.UploadId ?? "").Trim();
                    var path = uploads.FindAny(uploadId, out var kind, out var extension);
                    if (path is null) continue;
                    var name = (attachment.Name ?? "").Trim().Replace("\r", " ").Replace("\n", " ");
                    if (name.Length > 120) name = name[..120];
                    var line = $"- uploadId={uploadId} name={(name.Length > 0 ? name : (kind == "image" ? "image" : "document"))}";
                    if (kind == "image") imageLines.Add(line);
                    else documentLines.Add(line + $" extension={extension.TrimStart('.')}");
                }
                if (imageLines.Count == 0 && documentLines.Count == 0)
                    return Results.BadRequest(new { error = Loc.T("附件不存在或已过期，请重新上传") });
                var notes = new List<string>();
                if (imageLines.Count > 0)
                    notes.Add("[用户附带了参考图片，可用 create_dashboard_from_image 按图片生成看板草稿，或用 migrate_report_from_image 迁移旧报告截图]\n" +
                              string.Join("\n", imageLines));
                if (documentLines.Count > 0)
                    notes.Add("[用户附带了旧报表或模板文件，可用 migrate_legacy_report 分析并生成迁移草稿]\n" +
                              string.Join("\n", documentLines));
                effectivePrompt = prompt + "\n\n" + string.Join("\n\n", notes);
            }

            var history = (request.History ?? new List<AgentHistoryItem>())
                .Where(item => item is not null && !string.IsNullOrWhiteSpace(item.Content) &&
                               (string.Equals(item.Role, "user", StringComparison.OrdinalIgnoreCase) ||
                                string.Equals(item.Role, "assistant", StringComparison.OrdinalIgnoreCase)))
                .TakeLast(Math.Clamp(options.MaxHistoryMessages, 0, 40))
                .Select(item => new AgentHistoryItem
                {
                    Role = string.Equals(item.Role, "assistant", StringComparison.OrdinalIgnoreCase) ? "assistant" : "user",
                    Content = AgentJson.Truncate(item.Content.Trim(), 6000)
                }).ToList();
            var project = (request.Project ?? "").Trim();
            if (project.Length > 100) project = project[..100];
            var suppliedSession = !string.IsNullOrWhiteSpace(request.SessionId);
            var sessionId = (request.SessionId ?? "").Trim();
            if (sessionId.Length == 0) sessionId = "ses_" + Guid.NewGuid().ToString("N");
            else if (sessionId.Length > 128 ||
                     !sessionId.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.' or ':'))
                return Results.BadRequest(new { error = Loc.T("SessionId 格式不合法（最多 128 个字母、数字或 _ - . : 字符）") });

            try
            {
                var workflow = await runner.RunAsync(new AgentWorkflowRequest
                {
                    Prompt = effectivePrompt,
                    Project = project.Length > 0 ? project : null,
                    SessionId = sessionId,
                    History = history
                }, cancellationToken);
                if (suppliedSession && options.MaxStoredTurns > 0 && !string.IsNullOrWhiteSpace(security.UserId))
                {
                    try
                    {
                        var store = tenants.AgentConversationsFor(context.Tenant!.Id);
                        var existing = store.Load(security.UserId!);
                        var conversation = existing is not null &&
                                           string.Equals(existing.SessionId, sessionId, StringComparison.Ordinal)
                            ? existing
                            : new AgentConversation { SessionId = sessionId };
                        conversation.SessionId = sessionId;
                        var turn = new AgentTurnResult
                        {
                            Reply = workflow.Reply,
                            Steps = workflow.Steps,
                            Artifacts = workflow.Artifacts,
                            Model = workflow.Model,
                            SessionId = sessionId,
                            Truncated = workflow.Truncated,
                            ElapsedMs = workflow.ElapsedMs
                        };
                        conversation.AppendTurn(prompt, turn, options.MaxStoredTurns, new AgentWorkflowTrace
                        {
                            Plan = workflow.Plan,
                            Review = workflow.Review,
                            Iterations = workflow.Iterations,
                            Phases = workflow.Phases
                        });
                        store.Save(security.UserId!, conversation);
                    }
                    catch (Exception ex)
                    {
                        logger.LogWarning(ex, "Saving agent workflow history failed");
                    }
                }
                return Results.Ok(workflow);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return Results.StatusCode(499);
            }
            catch (AgentException ex)
            {
                logger.LogWarning(ex, "Agent workflow model call failed (model {Model})", options.Model);
                return Results.Json(new { error = Loc.T("模型调用失败：{0}", ApiError.Safe(ex)) },
                    statusCode: StatusCodes.Status502BadGateway);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Agent workflow failed (model {Model})", options.Model);
                return Results.Json(new { error = Loc.T("AI 助手执行失败：{0}", ApiError.Safe(ex)) },
                    statusCode: StatusCodes.Status500InternalServerError);
            }
        }).RequireRateLimiting("agent");

        // ------------------------------------------------------------ background inspections
        // Deterministic workspace inspection reports produced by AgentInspectionWorker (or an
        // explicit run). Findings are advisory; running a new inspection never changes data.
        api.MapGet("/inspections", (TenantContext context, int? limit) =>
        {
            var store = new AgentInspectionStore(context.Paths);
            var items = store.List(Math.Clamp(limit ?? 10, 1, 50));
            return Results.Ok(new { latest = items.FirstOrDefault(), items });
        });

        api.MapPost("/inspections/run", (TenantContext context, TenantRegistry tenants,
            RowSecurityContext security, HttpContext http, AgentInspectionService inspections) =>
        {
            var tenant = context.Tenant;
            if (tenant is null)
                return Results.Json(new { error = Loc.T("未绑定租户") }, statusCode: StatusCodes.Status401Unauthorized);
            var role = string.IsNullOrWhiteSpace(security.UserId) ? null : tenants.RoleOf(tenant.Id, security.UserId!);
            if (!TenantAccess.CanManage(http, role))
                return Results.Json(new { error = Loc.T("需要租户所有者或平台管理员权限") },
                    statusCode: StatusCodes.Status403Forbidden);
            return Results.Ok(inspections.RunInspection(DateTime.Now));
        });

        // ------------------------------------------------------------ skills (business terminology)
        // Workspace-configured skills are injected into the system prompt of every chat turn.
        // Every tenant member can read them (the assistant uses them); only tenant owners /
        // platform admins may change what is injected into the prompt.

        api.MapGet("/skills", (TenantContext context, TenantRegistry tenants, RowSecurityContext security,
            HttpContext http) =>
        {
            var tenant = context.Tenant;
            if (tenant is null)
                return Results.Json(new { error = Loc.T("未绑定租户") }, statusCode: StatusCodes.Status401Unauthorized);
            var items = tenants.AgentSkillsFor(tenant.Id).List()
                .OrderByDescending(item => item.UpdatedAt)
                .ThenBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            var role = string.IsNullOrWhiteSpace(security.UserId) ? null : tenants.RoleOf(tenant.Id, security.UserId!);
            return Results.Ok(new { items, canManage = TenantAccess.CanManage(http, role) });
        });

        api.MapPost("/skills", (AgentSkillRequest request, TenantContext context, TenantRegistry tenants,
            RowSecurityContext security, HttpContext http, ILoggerFactory loggerFactory) =>
        {
            var denied = EnsureCanManageSkills(context, tenants, security, http);
            if (denied is not null) return denied;

            var name = (request.Name ?? "").Trim();
            if (name.Length == 0) return Results.BadRequest(new { error = Loc.T("请填写技能名称") });
            if (name.Length > 80) return Results.BadRequest(new { error = Loc.T("技能名称最多 80 个字符") });
            if (name.Any(char.IsControl)) return Results.BadRequest(new { error = Loc.T("技能名称不能包含控制字符") });

            var content = (request.Content ?? "").Trim();
            if (content.Length == 0) return Results.BadRequest(new { error = Loc.T("请填写业务术语或技能说明") });
            if (content.Length > 8000) return Results.BadRequest(new { error = Loc.T("技能说明最多 8000 个字符") });

            var project = (request.Project ?? "").Trim();
            if (project.Length > 100) return Results.BadRequest(new { error = Loc.T("项目名称最多 100 个字符") });

            var id = (request.Id ?? "").Trim();
            if (id.Length == 0) id = "sk_" + Guid.NewGuid().ToString("N")[..10];
            else if (!Regex.IsMatch(id, "^[A-Za-z0-9_-]{1,64}$"))
                return Results.BadRequest(new { error = Loc.T("技能 ID 只能包含字母、数字、下划线和连字符，最多 64 个字符") });

            var store = tenants.AgentSkillsFor(context.Tenant!.Id);
            var all = store.List();
            var existing = all.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            if (existing is null && all.Count >= 50)
                return Results.BadRequest(new { error = Loc.T("技能最多 50 个") });
            if (all.Any(item => !string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals((item.Name ?? "").Trim(), name, StringComparison.OrdinalIgnoreCase) &&
                                string.Equals((item.Project ?? "").Trim(), project, StringComparison.OrdinalIgnoreCase)))
                return Results.BadRequest(new { error = Loc.T("该范围内已存在同名技能「{0}」", name) });

            var now = DateTime.Now;
            var skill = new AgentSkill
            {
                Id = existing?.Id ?? id,
                Name = name,
                Project = project,
                Content = content,
                Enabled = request.Enabled ?? existing?.Enabled ?? true,
                CreatedAt = existing?.CreatedAt ?? now,
                UpdatedAt = now
            };
            try
            {
                store.Save(skill);
            }
            catch (Exception ex)
            {
                loggerFactory.CreateLogger("ReportStudio.Agent.AgentApi").LogError(ex, "Saving agent skill failed");
                return Results.Json(new { error = Loc.T("保存技能失败") },
                    statusCode: StatusCodes.Status500InternalServerError);
            }
            return Results.Ok(skill);
        });

        api.MapDelete("/skills/{id}", (string id, TenantContext context, TenantRegistry tenants,
            RowSecurityContext security, HttpContext http) =>
        {
            var denied = EnsureCanManageSkills(context, tenants, security, http);
            if (denied is not null) return denied;
            var removed = tenants.AgentSkillsFor(context.Tenant!.Id).Delete(id.Trim());
            return removed
                ? Results.Ok(new { deleted = true })
                : Results.NotFound(new { error = Loc.T("技能不存在") });
        });

        // The signed-in account's current AI conversation in this tenant. Loaded when the
        // assistant page opens; trimmed to the configured number of turns.
        api.MapGet("/history", (TenantContext context, TenantRegistry tenants, RowSecurityContext security,
            AgentOptions options) =>
        {
            if (string.IsNullOrWhiteSpace(security.UserId))
                return Results.Json(new { error = Loc.T("AI 对话历史仅支持登录账号。") },
                    statusCode: StatusCodes.Status403Forbidden);
            var maxTurns = Math.Clamp(options.MaxStoredTurns, 0, 200);
            AgentConversation? conversation = null;
            if (maxTurns > 0)
            {
                conversation = tenants.AgentConversationsFor(context.Tenant!.Id).Load(security.UserId!);
                conversation?.Trim(maxTurns);
                // Older history may still contain SQL saved while output was enabled.
                if (!options.OutputSql && conversation is not null) AgentSqlOutput.Redact(conversation);
            }
            return Results.Ok(new
            {
                enabled = maxTurns > 0,
                maxStoredTurns = maxTurns,
                sessionId = conversation?.SessionId ?? "",
                updatedAt = conversation?.UpdatedAt,
                messages = conversation?.Messages ?? new List<AgentConversationMessage>()
            });
        });

        api.MapDelete("/history", (TenantContext context, TenantRegistry tenants, RowSecurityContext security) =>
        {
            if (string.IsNullOrWhiteSpace(security.UserId))
                return Results.Json(new { error = Loc.T("AI 对话历史仅支持登录账号。") },
                    statusCode: StatusCodes.Status403Forbidden);
            tenants.AgentConversationsFor(context.Tenant!.Id).Delete(security.UserId!);
            return Results.Ok(new { cleared = true });
        });
    }

    private static IResult? EnsureCanManageSkills(TenantContext context, TenantRegistry tenants,
        RowSecurityContext security, HttpContext http)
    {
        var tenant = context.Tenant;
        if (tenant is null)
            return Results.Json(new { error = Loc.T("未绑定租户") }, statusCode: StatusCodes.Status401Unauthorized);
        var role = string.IsNullOrWhiteSpace(security.UserId) ? null : tenants.RoleOf(tenant.Id, security.UserId!);
        if (TenantAccess.CanManage(http, role)) return null;
        return Results.Json(new { error = Loc.T("需要租户所有者或平台管理员权限") },
            statusCode: StatusCodes.Status403Forbidden);
    }
}
