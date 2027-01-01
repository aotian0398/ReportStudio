using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using ReportStudio.Agent;
using ReportStudio.Data.Providers;
using ReportStudio.Models;
using ReportStudio.Storage;
using StorageJson = ReportStudio.Storage.Json;

namespace ReportStudio.BiAgent;

/// <summary>
/// Runtime behind both the CLI and the local HTTP server: owns the current workspace, runs turns
/// in the background, fans events out to SSE subscribers, and persists runs / sessions / settings.
/// </summary>
public sealed class BiAgentHost
{
    private readonly object _lock = new();
    private readonly object _sessionsLock = new();
    private readonly object _runsLock = new();
    private readonly Func<BiConfig, IChatCompletionClient?>? _chatFactory;
    private readonly Func<BiConfig, IEmbeddingClient?>? _embeddingFactory;
    private readonly string _root;
    private readonly IBiSessionStore _sessionStore;
    private readonly IBiRunStore _runStore;
    private readonly IBiAuditSink _audit;
    private readonly IBiPrincipalAccessor _principal;
    private readonly IBiToolAuthorizer _toolAuthorizer;
    private BiWorkspace _workspace;
    private BiConfig _config;
    private readonly Dictionary<string, RunEntry> _runs = new(StringComparer.OrdinalIgnoreCase);
    private List<BiSession> _sessions = new();

    private sealed class RunEntry
    {
        public BiRunRecord Record = new();
        public List<BiEventRecord> Events = new();
        public List<Channel<BiEventRecord>> Subscribers = new();
        public CancellationTokenSource Cancel = new();
        public TaskCompletionSource<BiPlanDecision>? PendingPlan;
        public Task Completion = Task.CompletedTask;
    }

    public BiAgentHost(string workspaceRoot, Func<BiConfig, IChatCompletionClient?>? chatFactory = null,
        Func<BiConfig, IEmbeddingClient?>? embeddingFactory = null, bool indexOnStart = false,
        BiConfig? configOverride = null, BiHostServices? services = null)
    {
        _chatFactory = chatFactory;
        _embeddingFactory = embeddingFactory;
        _root = Path.GetFullPath(workspaceRoot);
        Directory.CreateDirectory(_root);
        _config = (configOverride ?? BiConfig.Load(_root)).Clone().Normalize();
        _workspace = OpenWorkspace(_config);
        _audit = services?.Audit ?? NullBiAuditSink.Instance;
        _principal = services?.Principal ?? LocalBiPrincipalAccessor.Instance;
        _toolAuthorizer = services?.ToolAuthorizer ?? AllowAllBiToolAuthorizer.Instance;
        _sessionStore = services?.Sessions ?? new FileBiSessionStore(Path.Combine(_workspace.StateDir, "sessions.json"));
        _runStore = services?.Runs ?? new FileBiRunStore(Path.Combine(_workspace.StateDir, "runs"));
        LoadSessions();
        LoadRuns();
        if (indexOnStart) _ = Task.Run(BackgroundSyncAsync);
    }

    public string Root => _root;

    /// <summary>Records an audit event; sink failures never break the operation.</summary>
    private void Audit(string action, string targetType, string targetId, string outcome = "ok",
        IReadOnlyDictionary<string, object?>? detail = null)
    {
        try
        {
            var principal = _principal.Current;
            _audit.Record(new BiAuditEvent
            {
                Action = action,
                ActorId = principal.Id,
                ActorName = principal.Name,
                TenantId = principal.TenantId,
                TargetType = targetType,
                TargetId = targetId,
                Outcome = outcome,
                Detail = detail
            });
        }
        catch
        {
            // Auditing is best-effort at this layer; enterprise sinks persist asynchronously.
        }
    }

    public BiWorkspace Workspace
    {
        get { lock (_lock) return _workspace; }
    }

    public BiConfig Config
    {
        get { lock (_lock) return _config; }
    }

    private BiWorkspace OpenWorkspace(BiConfig config) =>
        BiWorkspace.Open(_root, config,
            _chatFactory is null ? null : _chatFactory(config),
            _embeddingFactory is null ? null : _embeddingFactory(config));

    private async Task BackgroundSyncAsync()
    {
        try
        {
            await Workspace.Knowledge.SyncAsync();
        }
        catch
        {
            // Index errors are kept in KnowledgeStatus.LastError and surfaced in the UI.
        }
    }

    // ------------------------------------------------------------------ settings

    public BiSettingsView GetSettings()
    {
        BiConfig config;
        BiWorkspace workspace;
        lock (_lock)
        {
            config = _config;
            workspace = _workspace;
        }
        return new BiSettingsView
        {
            Workspace = _root,
            Model = config.Model,
            BaseUrl = config.BaseUrl,
            ApiKeyConfigured = !string.IsNullOrWhiteSpace(config.ApiKey),
            EmbeddingModel = config.EmbeddingModel,
            EmbeddingBaseUrl = config.EmbeddingBaseUrl,
            EmbeddingApiKeyConfigured = !string.IsNullOrWhiteSpace(config.EmbeddingApiKey),
            Autonomy = config.Autonomy,
            Formats = config.Formats.ToList(),
            MaxSteps = config.MaxSteps,
            MaxToolResultChars = config.MaxToolResultChars,
            Temperature = config.Temperature,
            TimeoutSeconds = config.TimeoutSeconds,
            Language = config.Language,
            Instructions = config.Instructions,
            Configured = config.IsConfigured,
            EmbeddingConfigured = config.IsEmbeddingConfigured
        };
    }

    public BiSettingsView UpdateSettings(BiSettingsUpdate update)
    {
        var embeddingChanged = false;
        lock (_lock)
        {
            var config = _config.Clone();
            if (update.Model is not null) config.Model = update.Model.Trim();
            if (update.BaseUrl is not null) config.BaseUrl = update.BaseUrl.Trim();
            if (!string.IsNullOrWhiteSpace(update.ApiKey)) config.ApiKey = update.ApiKey.Trim();
            if (update.ClearApiKey == true) config.ApiKey = "";
            if (update.EmbeddingModel is not null) config.EmbeddingModel = update.EmbeddingModel.Trim();
            if (update.EmbeddingBaseUrl is not null) config.EmbeddingBaseUrl = update.EmbeddingBaseUrl.Trim();
            if (!string.IsNullOrWhiteSpace(update.EmbeddingApiKey)) config.EmbeddingApiKey = update.EmbeddingApiKey.Trim();
            if (update.ClearEmbeddingApiKey == true) config.EmbeddingApiKey = "";
            if (update.Autonomy is not null) config.Autonomy = BiAutonomy.Normalize(update.Autonomy);
            if (update.Formats is not null) config.Formats = BiConfig.NormalizeFormats(update.Formats);
            if (update.MaxSteps is not null) config.MaxSteps = update.MaxSteps.Value;
            if (update.MaxToolResultChars is not null) config.MaxToolResultChars = update.MaxToolResultChars.Value;
            if (update.Temperature is not null) config.Temperature = update.Temperature.Value;
            if (update.TimeoutSeconds is not null) config.TimeoutSeconds = update.TimeoutSeconds.Value;
            if (update.Language is not null) config.Language = update.Language.Trim();
            if (update.Instructions is not null) config.Instructions = update.Instructions.Trim();
            config.Normalize();
            embeddingChanged = !string.Equals(_config.EmbeddingModel, config.EmbeddingModel, StringComparison.Ordinal) ||
                              !string.Equals(_config.EffectiveEmbeddingBaseUrl, config.EffectiveEmbeddingBaseUrl, StringComparison.Ordinal) ||
                              !string.Equals(_config.EffectiveEmbeddingApiKey, config.EffectiveEmbeddingApiKey, StringComparison.Ordinal);
            config.Save(_root);
            _config = config;
            _workspace = OpenWorkspace(config);
        }
        Audit("settings.update", "settings", _root, detail: new Dictionary<string, object?>
        {
            ["fields"] = ChangedSettingFields(update),
            ["embeddingChanged"] = embeddingChanged
        });
        if (embeddingChanged) _ = Task.Run(BackgroundSyncAsync);
        return GetSettings();
    }

    /// <summary>Field names touched by a settings update; values and keys are never recorded.</summary>
    private static List<string> ChangedSettingFields(BiSettingsUpdate update)
    {
        var fields = new List<string>();
        if (update.Model is not null) fields.Add("model");
        if (update.BaseUrl is not null) fields.Add("baseUrl");
        if (!string.IsNullOrWhiteSpace(update.ApiKey)) fields.Add("apiKey");
        if (update.ClearApiKey == true) fields.Add("clearApiKey");
        if (update.EmbeddingModel is not null) fields.Add("embeddingModel");
        if (update.EmbeddingBaseUrl is not null) fields.Add("embeddingBaseUrl");
        if (!string.IsNullOrWhiteSpace(update.EmbeddingApiKey)) fields.Add("embeddingApiKey");
        if (update.ClearEmbeddingApiKey == true) fields.Add("clearEmbeddingApiKey");
        if (update.Autonomy is not null) fields.Add("autonomy");
        if (update.Formats is not null) fields.Add("formats");
        if (update.MaxSteps is not null) fields.Add("maxSteps");
        if (update.MaxToolResultChars is not null) fields.Add("maxToolResultChars");
        if (update.Temperature is not null) fields.Add("temperature");
        if (update.TimeoutSeconds is not null) fields.Add("timeoutSeconds");
        if (update.Language is not null) fields.Add("language");
        if (update.Instructions is not null) fields.Add("instructions");
        return fields;
    }

    public async Task<object> TestModelAsync(CancellationToken cancellationToken = default)
    {
        var workspace = Workspace;
        var chat = workspace.Chat;
        if (chat is null) return new { ok = false, error = "尚未配置模型（Base URL / Model）。" };
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(45));
            var completion = await chat.CompleteAsync(new[] { AgentChatMessage.User("ping") },
                Array.Empty<AgentToolSpec>(), timeout.Token);
            var reply = (completion.Content ?? "").Trim().Replace("\r", " ").Replace("\n", " ");
            return new { ok = true, model = chat.Model, reply = reply.Length > 200 ? reply[..200] : reply };
        }
        catch (Exception ex)
        {
            return new { ok = false, error = ex.Message };
        }
    }

    public async Task<object> TestEmbeddingAsync(CancellationToken cancellationToken = default)
    {
        var workspace = Workspace;
        var embedding = workspace.Embedding;
        if (embedding is null) return new { ok = false, error = "尚未配置 Embedding 模型。" };
        try
        {
            var vectors = await embedding.EmbedAsync(new[] { "知识库连接测试" }, cancellationToken);
            return new { ok = true, model = embedding.Model, dimensions = vectors.FirstOrDefault()?.Length ?? 0 };
        }
        catch (Exception ex)
        {
            return new { ok = false, error = ex.Message };
        }
    }

    // ------------------------------------------------------------------ connections

    public List<BiConnectionView> ListConnections() =>
        Workspace.Store.DatabaseConnections.Select(ToConnectionView).ToList();

    public static BiConnectionView ToConnectionView(DatabaseConnection connection) => new()
    {
        Id = connection.Id,
        Name = connection.Name,
        Type = connection.Type,
        Project = connection.Project,
        Description = connection.Description,
        FilePath = connection.FilePath ?? "",
        HasConnectionString = !string.IsNullOrWhiteSpace(connection.ConnectionString),
        UpdatedAt = connection.UpdatedAt
    };

    private static readonly Regex IdPattern = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);

    public BiConnectionView SaveConnection(BiConnectionInput input)
    {
        var workspace = Workspace;
        var id = (input.Id ?? "").Trim();
        if (id.Length == 0) id = "conn_" + Guid.NewGuid().ToString("N")[..8];
        if (!IdPattern.IsMatch(id))
            throw new InvalidOperationException("连接 id 只能包含字母、数字、下划线和短横线（最多 64 个字符）。");
        var type = (input.Type ?? "").Trim().ToLowerInvariant();
        var provider = DataSourceProviders.FindDatabase(type)
                       ?? throw new InvalidOperationException(
                           $"不支持的数据库类型：{(type.Length == 0 ? "（空）" : type)}。支持：{string.Join("、", DataSourceProviders.Databases.Select(item => item.Id))}");
        var existing = workspace.Store.DatabaseConnections.FirstOrDefault(item =>
            string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
        var name = (input.Name ?? "").Trim();
        if (name.Length == 0) name = existing?.Name ?? id;
        var connection = new DatabaseConnection
        {
            Id = id,
            Name = name,
            Type = provider.Id,
            Project = ProjectDefaults.Normalize(input.Project ?? existing?.Project),
            Description = input.Description ?? existing?.Description,
            FilePath = input.FilePath is not null ? input.FilePath.Trim() : existing?.FilePath ?? "",
            ConnectionString = !string.IsNullOrEmpty(input.ConnectionString)
                ? input.ConnectionString.Trim()
                : existing?.ConnectionString,
            Version = 0
        };
        if (string.Equals(provider.Id, "sqlite", StringComparison.OrdinalIgnoreCase))
        {
            if (connection.FilePath.Length == 0 && string.IsNullOrWhiteSpace(connection.ConnectionString))
                throw new InvalidOperationException("SQLite 连接需要填写数据库文件路径。");
        }
        else if (string.IsNullOrWhiteSpace(connection.ConnectionString) && connection.FilePath.Length == 0)
        {
            throw new InvalidOperationException($"请填写 {provider.DisplayName} 的连接字符串。");
        }
        workspace.Store.Save(connection);
        Audit("connection.save", "connection", connection.Id, detail: new Dictionary<string, object?>
        {
            ["type"] = connection.Type,
            ["project"] = connection.Project
        });
        return ToConnectionView(connection);
    }

    public bool DeleteConnection(string id)
    {
        var workspace = Workspace;
        var idText = (id ?? "").Trim();
        var users = workspace.Store.DataSources.Count(source =>
            string.Equals(source.ConnectionId, idText, StringComparison.OrdinalIgnoreCase));
        if (users > 0)
            throw new InvalidOperationException($"仍有 {users} 个数据源引用该连接，无法删除。");
        var deleted = workspace.Store.DeleteConnection(idText);
        if (deleted) Audit("connection.delete", "connection", idText);
        return deleted;
    }

    public async Task<BiConnectionTestResult> TestConnectionAsync(string? id, BiConnectionInput? input = null,
        CancellationToken cancellationToken = default)
    {
        var workspace = Workspace;
        try
        {
            DatabaseConnection connection;
            if (!string.IsNullOrWhiteSpace(id))
            {
                connection = workspace.FindConnection(id);
            }
            else
            {
                if (input is null) return new BiConnectionTestResult { Ok = false, Message = "请提供连接配置。" };
                var provider = DataSourceProviders.FindDatabase((input.Type ?? "").Trim())
                               ?? throw new InvalidOperationException($"不支持的数据库类型：{input.Type}");
                connection = new DatabaseConnection
                {
                    Id = "_test",
                    Name = "_test",
                    Type = provider.Id,
                    FilePath = (input.FilePath ?? "").Trim(),
                    ConnectionString = input.ConnectionString
                };
            }
            var version = await RawDatabase.TestAsync(workspace.Store, workspace.Files, connection, cancellationToken);
            return new BiConnectionTestResult { Ok = true, Version = version, Message = "连接成功" + (version is null ? "" : $"，版本 {version}") };
        }
        catch (Exception ex)
        {
            return new BiConnectionTestResult { Ok = false, Message = ex.Message };
        }
    }

    // ------------------------------------------------------------------ knowledge

    public BiKnowledgeView GetKnowledge()
    {
        var workspace = Workspace;
        return new BiKnowledgeView
        {
            Status = workspace.Knowledge.GetStatus(),
            Documents = workspace.Knowledge.ListDocuments()
        };
    }

    public async Task<bool> SyncKnowledgeAsync(bool force = false, CancellationToken cancellationToken = default) =>
        await Workspace.Knowledge.SyncAsync(force, cancellationToken);

    public object AddKnowledgePaths(IEnumerable<string> paths)
    {
        var workspace = Workspace;
        var added = workspace.Knowledge.AddPaths(paths);
        if (added.Count > 0)
        {
            Audit("knowledge.add", "knowledge", _root, detail: new Dictionary<string, object?>
            {
                ["count"] = added.Count,
                ["paths"] = added
            });
            _ = Task.Run(BackgroundSyncAsync);
        }
        return new { added, count = added.Count };
    }

    /// <summary>
    /// Adds documents uploaded through the HTTP API (multipart/form-data) to the workspace knowledge
    /// directory. Unsupported or oversized files are reported in <see cref="BiKnowledgeAddResult.Skipped"/>.
    /// </summary>
    public BiKnowledgeAddResult AddKnowledgeUploads(IEnumerable<BiKnowledgeUpload> uploads)
    {
        var workspace = Workspace;
        var files = new List<(string Name, byte[] Content)>();
        var skipped = new List<string>();
        foreach (var upload in uploads ?? Enumerable.Empty<BiKnowledgeUpload>())
        {
            if (upload is null) continue;
            var name = Path.GetFileName((upload.Name ?? "").Replace('\\', '/')).Trim();
            if (name.Length == 0 || name is "." or "..") continue;
            if (!KnowledgeExtractor.IsSupported(name))
            {
                skipped.Add(name + "（不支持的文件类型）");
                continue;
            }
            if (upload.Content is null || upload.Content.LongLength == 0) continue;
            if (upload.Content.LongLength > KnowledgeExtractor.MaxFileBytes)
            {
                skipped.Add(name + "（超过 " + (KnowledgeExtractor.MaxFileBytes / (1024 * 1024)) + "MB 上限）");
                continue;
            }
            files.Add((name, upload.Content));
        }
        var added = workspace.Knowledge.AddUploadedFiles(files);
        if (added.Count > 0)
        {
            Audit("knowledge.add", "knowledge", _root, detail: new Dictionary<string, object?>
            {
                ["count"] = added.Count,
                ["paths"] = added,
                ["source"] = "upload"
            });
            _ = Task.Run(BackgroundSyncAsync);
        }
        return new BiKnowledgeAddResult { Added = added, Count = added.Count, Skipped = skipped };
    }

    public object StartReindex(bool force)
    {
        var workspace = Workspace;
        _ = Task.Run(async () =>
        {
            try { await workspace.Knowledge.SyncAsync(force); }
            catch { /* status carries the error */ }
        });
        Audit("knowledge.reindex", "knowledge", _root, detail: new Dictionary<string, object?> { ["force"] = force });
        return workspace.Knowledge.GetStatus();
    }

    public bool DeleteKnowledgeDocument(string path)
    {
        var deleted = Workspace.Knowledge.DeleteDocument(path);
        if (deleted) Audit("knowledge.delete", "knowledge", path);
        return deleted;
    }

    // ------------------------------------------------------------------ sessions

    private void LoadSessions()
    {
        try
        {
            _sessions = _sessionStore.Load().ToList();
        }
        catch
        {
            _sessions = new List<BiSession>();
        }
    }

    private void SaveSessions()
    {
        try { _sessionStore.Save(_sessions); }
        catch { /* session persistence is best-effort */ }
    }

    private BiSession EnsureSession(string? sessionId, string prompt)
    {
        lock (_sessionsLock)
        {
            var id = (sessionId ?? "").Trim();
            var session = id.Length > 0
                ? _sessions.FirstOrDefault(item => string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase))
                : null;
            if (session is null)
            {
                session = new BiSession
                {
                    Id = id.Length > 0 && IdPattern.IsMatch(id) ? id : "ses_" + Guid.NewGuid().ToString("N")[..12],
                    Title = prompt.Length <= 40 ? prompt : prompt[..40] + "…",
                    CreatedAt = DateTime.Now,
                    UpdatedAt = DateTime.Now
                };
                _sessions.Add(session);
            }
            else if (session.Title.Length == 0)
            {
                session.Title = prompt.Length <= 40 ? prompt : prompt[..40] + "…";
            }
            return session;
        }
    }

    public List<BiSession> ListSessions()
    {
        lock (_sessionsLock)
        {
            return _sessions.OrderByDescending(session => session.UpdatedAt)
                .Select(CloneSession).ToList();
        }
    }

    public BiSession? GetSession(string id)
    {
        lock (_sessionsLock)
        {
            var session = _sessions.FirstOrDefault(item =>
                string.Equals(item.Id, id, StringComparison.OrdinalIgnoreCase));
            return session is null ? null : CloneSession(session);
        }
    }

    private static BiSession CloneSession(BiSession session) =>
        JsonSerializer.Deserialize<BiSession>(JsonSerializer.Serialize(session, StorageJson.Options), StorageJson.Options)
        ?? new BiSession();

    // ------------------------------------------------------------------ runs

    private void LoadRuns()
    {
        IReadOnlyList<BiRunRecord> records;
        try
        {
            records = _runStore.Load();
        }
        catch
        {
            return;
        }
        foreach (var record in records)
        {
            if (record is null || string.IsNullOrWhiteSpace(record.Id)) continue;
            _runs[record.Id] = new RunEntry { Record = record };
        }
    }

    private void SaveRun(BiRunRecord record)
    {
        try
        {
            BiRunRecord snapshot;
            lock (_lock)
            {
                snapshot = JsonSerializer.Deserialize<BiRunRecord>(
                    JsonSerializer.Serialize(record, StorageJson.Options), StorageJson.Options)!;
            }
            _runStore.Save(snapshot);
        }
        catch
        {
            // Run persistence is best-effort at this layer.
        }
    }

    public BiRunRecord GetRun(string id)
    {
        RunEntry? entry;
        lock (_runsLock) _runs.TryGetValue(id, out entry);
        if (entry is null) throw new InvalidOperationException("运行不存在：" + id);
        string json;
        lock (_lock) json = JsonSerializer.Serialize(entry.Record, StorageJson.Options);
        return JsonSerializer.Deserialize<BiRunRecord>(json, StorageJson.Options)!;
    }

    public List<BiRunRecord> ListRuns(int limit = 50)
    {
        List<RunEntry> entries;
        lock (_runsLock) entries = _runs.Values.ToList();
        var records = new List<BiRunRecord>();
        foreach (var entry in entries.OrderByDescending(item => item.Record.CreatedAt).Take(Math.Clamp(limit, 1, 200)))
        {
            string json;
            lock (_lock) json = JsonSerializer.Serialize(entry.Record, StorageJson.Options);
            records.Add(JsonSerializer.Deserialize<BiRunRecord>(json, StorageJson.Options)!);
        }
        return records;
    }

    private List<BiHistoryMessage> BuildHistory(BiSession session, string currentRunId)
    {
        lock (_sessionsLock)
        {
            return session.Messages
                .Where(message => !string.Equals(message.RunId, currentRunId, StringComparison.OrdinalIgnoreCase))
                .Where(message => message.Role is "user" or "assistant" && !string.IsNullOrWhiteSpace(message.Content))
                .TakeLast(12)
                .Select(message => new BiHistoryMessage
                {
                    Role = message.Role,
                    Content = message.Content.Length <= 6000 ? message.Content : message.Content[..6000]
                })
                .ToList();
        }
    }

    public BiRunRecord StartRun(BiRunStartRequest request,
        Func<ReportPlan, CancellationToken, Task<BiPlanDecision>>? confirmPlan = null)
    {
        var prompt = (request.Prompt ?? "").Trim();
        if (prompt.Length == 0) throw new InvalidOperationException("请输入任务内容。");
        BiWorkspace workspace;
        BiConfig config;
        lock (_lock)
        {
            workspace = _workspace;
            config = _config;
        }
        var chat = workspace.Chat
                   ?? throw new InvalidOperationException("尚未配置模型：请在「设置」中填写模型 Base URL、API Key 和模型名称。");
        var autonomy = BiAutonomy.Normalize(string.IsNullOrWhiteSpace(request.Autonomy) ? config.Autonomy : request.Autonomy);
        var formats = BiConfig.NormalizeFormats(request.Formats is { Count: > 0 } ? request.Formats : config.Formats);
        var session = EnsureSession(request.SessionId, prompt);
        var runId = "run_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + "_" + Guid.NewGuid().ToString("N")[..4];

        var entry = new RunEntry();
        var record = entry.Record;
        record.Id = runId;
        record.SessionId = session.Id;
        record.Prompt = prompt;
        record.Status = BiRunStatus.Queued;
        record.Autonomy = autonomy;
        record.Formats = formats;
        record.Model = chat.Model;
        record.CreatedAt = DateTime.Now;
        record.UpdatedAt = DateTime.Now;
        record.OutputDir = "output/" + runId;
        lock (_runsLock) _runs[runId] = entry;

        var history = BuildHistory(session, runId);
        lock (_sessionsLock)
        {
            session.Messages.Add(new BiSessionMessage { Role = "user", Content = prompt, RunId = runId, At = DateTime.Now });
            session.RunIds.Add(runId);
            session.UpdatedAt = DateTime.Now;
            SaveSessions();
        }
        SaveRun(record);
        Audit("run.start", "run", runId, detail: new Dictionary<string, object?>
        {
            ["sessionId"] = session.Id,
            ["autonomy"] = autonomy,
            ["formats"] = formats,
            ["model"] = record.Model
        });

        var outputDir = Path.Combine(workspace.OutputDir, runId);
        Directory.CreateDirectory(outputDir);
        entry.Completion = Task.Run(() => ExecuteAsync(entry, workspace, prompt, autonomy, formats, session.Id,
            history, outputDir, confirmPlan));
        return GetRun(runId);
    }

    private async Task ExecuteAsync(RunEntry entry, BiWorkspace workspace, string prompt, string autonomy,
        List<string> formats, string sessionId, List<BiHistoryMessage> history, string outputDir,
        Func<ReportPlan, CancellationToken, Task<BiPlanDecision>>? confirmPlan)
    {
        var record = entry.Record;
        var token = entry.Cancel.Token;
        SetStatus(entry, BiRunStatus.Running);
        try
        {
            var runner = new BiAgentRunner(workspace, _toolAuthorizer, _audit, _principal);
            var request = new BiTurnRequest
            {
                RunId = record.Id,
                Prompt = prompt,
                Autonomy = autonomy,
                Formats = formats,
                OutputDir = outputDir,
                SessionId = sessionId,
                History = history,
                ConfirmPlan = confirmPlan ?? ((plan, ct) => WaitForPlanDecision(entry, ct)),
                Emit = evt => OnRunnerEvent(entry, evt)
            };
            var result = await runner.RunAsync(request, token);
            lock (_lock)
            {
                record.Reply = result.Reply;
                record.Truncated = result.Truncated;
                record.ModelCalls = result.ModelCalls;
                record.ElapsedMs = result.ElapsedMs;
                if (result.Plan is not null) record.Plan = result.Plan;
                record.Status = BiRunStatus.Succeeded;
                record.FinishedAt = DateTime.Now;
                record.UpdatedAt = DateTime.Now;
            }
            lock (_sessionsLock)
            {
                var session = _sessions.FirstOrDefault(item =>
                    string.Equals(item.Id, sessionId, StringComparison.OrdinalIgnoreCase));
                if (session is not null)
                {
                    session.Messages.Add(new BiSessionMessage
                    {
                        Role = "assistant",
                        Content = result.Reply,
                        RunId = record.Id,
                        At = DateTime.Now
                    });
                    session.UpdatedAt = DateTime.Now;
                    SaveSessions();
                }
            }
            SaveRun(record);
            AppendEvent(entry, "done", new BiStatusEvent { Status = BiRunStatus.Succeeded });
            Audit("run.finish", "run", record.Id, outcome: BiRunStatus.Succeeded, detail: new Dictionary<string, object?>
            {
                ["status"] = BiRunStatus.Succeeded,
                ["modelCalls"] = record.ModelCalls,
                ["elapsedMs"] = record.ElapsedMs,
                ["truncated"] = record.Truncated
            });
        }
        catch (OperationCanceledException)
        {
            lock (_lock)
            {
                record.Status = BiRunStatus.Cancelled;
                record.Error ??= "任务已取消。";
                record.FinishedAt = DateTime.Now;
                record.UpdatedAt = DateTime.Now;
            }
            SaveRun(record);
            AppendEvent(entry, "done", new BiStatusEvent { Status = BiRunStatus.Cancelled });
            Audit("run.finish", "run", record.Id, outcome: BiRunStatus.Cancelled, detail: new Dictionary<string, object?>
            {
                ["status"] = BiRunStatus.Cancelled
            });
        }
        catch (Exception ex)
        {
            lock (_lock)
            {
                record.Status = BiRunStatus.Failed;
                record.Error = ex.Message;
                record.FinishedAt = DateTime.Now;
                record.UpdatedAt = DateTime.Now;
            }
            AppendEvent(entry, "error", new BiErrorEvent { Message = ex.Message });
            SaveRun(record);
            AppendEvent(entry, "done", new BiStatusEvent { Status = BiRunStatus.Failed });
            Audit("run.finish", "run", record.Id, outcome: BiRunStatus.Failed, detail: new Dictionary<string, object?>
            {
                ["status"] = BiRunStatus.Failed
            });
        }
    }

    private void SetStatus(RunEntry entry, string status)
    {
        lock (_lock)
        {
            entry.Record.Status = status;
            entry.Record.UpdatedAt = DateTime.Now;
        }
        AppendEvent(entry, "status", new BiStatusEvent { Status = status });
    }

    private void OnRunnerEvent(RunEntry entry, BiAgentEvent evt)
    {
        var record = entry.Record;
        switch (evt.Data)
        {
            case BiStatusEvent status:
            {
                // Status events from the runner (awaiting_confirmation / running) are also applied here.
                if (evt.Type == "status")
                {
                    lock (_lock)
                    {
                        record.Status = status.Status;
                        record.UpdatedAt = DateTime.Now;
                    }
                }
                break;
            }
            case BiAgentStep step:
                lock (_lock) { record.Steps.Add(step); record.UpdatedAt = DateTime.Now; }
                break;
            case ReportPlan plan:
                lock (_lock) { record.Plan = plan; record.UpdatedAt = DateTime.Now; }
                break;
            case BiSavedArtifact artifact:
                lock (_lock) { record.Artifacts.Add(artifact); record.UpdatedAt = DateTime.Now; }
                break;
            case RenderedFile file:
                if (!record.Outputs.Any(existing => string.Equals(existing.AbsolutePath, file.AbsolutePath, StringComparison.OrdinalIgnoreCase)))
                    lock (_lock) { record.Outputs.Add(file); record.UpdatedAt = DateTime.Now; }
                break;
            case BiReplyEvent reply:
                lock (_lock)
                {
                    record.Reply = reply.Reply;
                    record.Truncated = reply.Truncated;
                    record.ModelCalls = reply.ModelCalls;
                    record.ElapsedMs = reply.ElapsedMs;
                    record.UpdatedAt = DateTime.Now;
                }
                break;
        }
        AppendEvent(entry, evt.Type, evt.Data);
    }

    private void AppendEvent(RunEntry entry, string type, object? data)
    {
        BiEventRecord record;
        lock (_lock)
        {
            record = new BiEventRecord { Seq = entry.Events.Count + 1, Type = type, Data = data, At = DateTime.Now };
            entry.Events.Add(record);
            if (entry.Events.Count > 4000) entry.Events.RemoveRange(0, 1000);
            foreach (var subscriber in entry.Subscribers)
                subscriber.Writer.TryWrite(record);
        }
        if (type is "done" or "error" or "plan" or "checkpoint" or "reply")
            SaveRun(entry.Record);
    }

    private async Task<BiPlanDecision> WaitForPlanDecision(RunEntry entry, CancellationToken cancellationToken)
    {
        var tcs = new TaskCompletionSource<BiPlanDecision>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_lock) entry.PendingPlan = tcs;
        using var registration = cancellationToken.Register(() => tcs.TrySetCanceled(cancellationToken));
        try
        {
            return await tcs.Task;
        }
        finally
        {
            lock (_lock)
            {
                if (ReferenceEquals(entry.PendingPlan, tcs)) entry.PendingPlan = null;
            }
        }
    }

    public bool ConfirmPlan(string runId, bool approved, string? feedback)
    {
        RunEntry? entry;
        lock (_runsLock) _runs.TryGetValue(runId, out entry);
        if (entry is null) return false;
        TaskCompletionSource<BiPlanDecision>? tcs;
        lock (_lock) tcs = entry.PendingPlan;
        if (tcs is null) return false;
        var text = string.IsNullOrWhiteSpace(feedback) ? null : feedback.Trim();
        if (!tcs.TrySetResult(new BiPlanDecision { Approved = approved, Feedback = text })) return false;
        lock (_lock)
        {
            if (text is not null) entry.Record.PlanFeedback = text;
            entry.Record.UpdatedAt = DateTime.Now;
        }
        Audit("run.confirm", "run", runId, detail: new Dictionary<string, object?>
        {
            ["approved"] = approved,
            ["hasFeedback"] = text is not null
        });
        return true;
    }

    public bool CancelRun(string runId)
    {
        RunEntry? entry;
        lock (_runsLock) _runs.TryGetValue(runId, out entry);
        if (entry is null) return false;
        try { entry.Cancel.Cancel(); } catch { /* already disposed */ }
        Audit("run.cancel", "run", runId);
        return true;
    }

    public async Task<BiRunRecord> WaitForRunAsync(string runId, CancellationToken cancellationToken = default)
    {
        RunEntry? entry;
        lock (_runsLock) _runs.TryGetValue(runId, out entry);
        if (entry is null) throw new InvalidOperationException("运行不存在：" + runId);
        await entry.Completion.WaitAsync(cancellationToken);
        return GetRun(runId);
    }

    /// <summary>Starts a run, forwards its events to <paramref name="onEvent"/> and waits for completion.</summary>
    public async Task<BiRunRecord> RunAndWaitAsync(BiRunStartRequest request,
        Func<ReportPlan, CancellationToken, Task<BiPlanDecision>>? confirmPlan,
        Action<BiEventRecord>? onEvent = null, CancellationToken cancellationToken = default)
    {
        var started = StartRun(request, confirmPlan);
        await foreach (var item in StreamEventsAsync(started.Id, cancellationToken))
        {
            if (item.Type == "ping") continue;
            onEvent?.Invoke(item);
        }
        return GetRun(started.Id);
    }

    /// <summary>
    /// Replays a run's events and then streams new ones until the <c>done</c> event. Emits
    /// <c>ping</c> records every ~15 seconds so the HTTP layer can keep the SSE connection alive.
    /// </summary>
    public IAsyncEnumerable<BiEventRecord> StreamEventsAsync(string runId,
        CancellationToken cancellationToken = default) =>
        StreamEventsCoreAsync(runId, 0, cancellationToken);

    /// <summary>Replays events with <c>Seq &gt; afterSeq</c>, then streams new ones (SSE resume).</summary>
    public IAsyncEnumerable<BiEventRecord> StreamEventsAsync(string runId, long afterSeq,
        CancellationToken cancellationToken = default) =>
        StreamEventsCoreAsync(runId, afterSeq, cancellationToken);

    private async IAsyncEnumerable<BiEventRecord> StreamEventsCoreAsync(string runId, long afterSeq,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        RunEntry? entry;
        lock (_runsLock) _runs.TryGetValue(runId, out entry);
        if (entry is null) yield break;

        var channel = Channel.CreateUnbounded<BiEventRecord>();
        List<BiEventRecord> replay;
        string status;
        lock (_lock)
        {
            replay = entry.Events.ToList();
            status = entry.Record.Status;
            entry.Subscribers.Add(channel);
        }
        var lastSeq = Math.Max(0, afterSeq);
        try
        {
            foreach (var item in replay)
            {
                if (item.Seq <= lastSeq) continue;
                lastSeq = item.Seq;
                yield return item;
                if (item.Type == "done") yield break;
            }
            if (BiRunStatus.IsTerminal(status))
            {
                // Terminal run and no un-replayed "done" event (resume after the last event or
                // a loaded run without persisted events): emit a synthetic completion.
                yield return new BiEventRecord
                {
                    Seq = lastSeq + 1, Type = "done", Data = new BiStatusEvent { Status = status }, At = DateTime.Now
                };
                yield break;
            }
            while (!cancellationToken.IsCancellationRequested)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(15));
                var hasData = false;
                var timedOut = false;
                try
                {
                    hasData = await channel.Reader.WaitToReadAsync(timeout.Token);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    timedOut = true;
                }
                if (timedOut)
                {
                    yield return new BiEventRecord { Seq = lastSeq, Type = "ping", At = DateTime.Now };
                    continue;
                }
                if (!hasData) yield break;
                while (channel.Reader.TryRead(out var item))
                {
                    if (item.Seq <= lastSeq) continue;
                    lastSeq = item.Seq;
                    yield return item;
                    if (item.Type == "done") yield break;
                }
            }
        }
        finally
        {
            lock (_lock) entry.Subscribers.Remove(channel);
            channel.Writer.TryComplete();
        }
    }
}
