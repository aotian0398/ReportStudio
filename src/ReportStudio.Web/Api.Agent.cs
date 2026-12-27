using ReportStudio.Agent;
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
            historyEnabled = options.MaxStoredTurns > 0
        }));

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
                var result = await runner.RunAsync(prompt, history, project.Length > 0 ? project : null,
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
}
