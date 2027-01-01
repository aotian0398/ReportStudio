using System.Text;
using ReportStudio.Agent;

namespace ReportStudio.BiAgent;

public static class BiAgentProgram
{
    public static async Task<int> Main(string[] args)
    {
        try { Console.OutputEncoding = Encoding.UTF8; } catch { /* redirected or unsupported console */ }
        return await BiCli.RunAsync(args, Console.Out, Console.Error, Console.In);
    }
}

public static class BiCli
{
    private static readonly HashSet<string> BooleanFlags = new(StringComparer.OrdinalIgnoreCase)
    {
        "help", "h", "force", "dev-cors"
    };

    private static readonly HashSet<string> ValueOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "dir", "port", "token", "session", "autonomy", "formats", "model", "base-url", "api-key",
        "embedding-model", "embedding-base-url", "embedding-api-key",
        "id", "name", "type", "connection-string", "file-path", "project", "description", "limit"
    };

    private sealed class Options
    {
        public List<string> Positional { get; } = new();
        public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Flags { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, TextReader stdin,
        CancellationToken cancellationToken = default)
    {
        if (args.Length == 0)
        {
            WriteUsage(stderr);
            return 2;
        }

        Options options;
        try
        {
            options = Parse(args);
        }
        catch (InvalidOperationException ex)
        {
            stderr.WriteLine("参数错误：" + ex.Message);
            return 2;
        }

        var positional = options.Positional;
        var command = positional.Count > 0 ? positional[0].Trim().ToLowerInvariant() : "";
        if (options.Flags.Contains("help") || options.Flags.Contains("h") || command is "help" or "--help" or "-h")
        {
            WriteUsage(stdout);
            return 0;
        }
        if (positional.Count > 0) positional.RemoveAt(0);
        if (command.Length == 0) command = "help";

        try
        {
            return command switch
            {
                "init" => RunInit(options, stdout),
                "serve" => await RunServeAsync(options, stderr, cancellationToken),
                "db" => await RunDbAsync(options, positional, stdout, stderr, cancellationToken),
                "knowledge" or "kb" => await RunKnowledgeAsync(options, positional, stdout, stderr, cancellationToken),
                "ask" => await RunAskAsync(options, positional, stdout, stderr, stdin, cancellationToken),
                "chat" => await RunChatAsync(options, stdout, stderr, stdin, cancellationToken),
                "tools" => RunTools(options, stdout, stderr),
                "runs" => RunRuns(options, stdout, stderr),
                "help" => RunHelp(stdout),
                _ => Unknown(command, stderr)
            };
        }
        catch (OperationCanceledException)
        {
            stderr.WriteLine("已取消。");
            return 130;
        }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException or FileNotFoundException
                                       or System.Text.Json.JsonException or IOException)
        {
            stderr.WriteLine("错误：" + ex.Message);
            return 1;
        }
    }

    private static Options Parse(string[] args)
    {
        var options = new Options();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg is "--help" or "-h")
            {
                options.Flags.Add("help");
                continue;
            }
            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                var body = arg[2..];
                string key;
                string? inline = null;
                var equals = body.IndexOf('=');
                if (equals >= 0)
                {
                    key = body[..equals];
                    inline = body[(equals + 1)..];
                }
                else
                {
                    key = body;
                }
                if (BooleanFlags.Contains(key))
                {
                    options.Flags.Add(key);
                    continue;
                }
                if (!ValueOptions.Contains(key))
                    throw new InvalidOperationException($"未知参数：--{key}");
                if (inline is not null)
                {
                    options.Values[key] = inline;
                }
                else
                {
                    if (i + 1 >= args.Length) throw new InvalidOperationException($"--{key} 缺少参数值");
                    options.Values[key] = args[++i];
                }
                continue;
            }
            if (arg.StartsWith('-') && arg.Length > 1 && !char.IsDigit(arg[1]))
                throw new InvalidOperationException($"未知参数：{arg}");
            options.Positional.Add(arg);
        }
        return options;
    }

    private static string? ResolveWorkspaceDir(Options options, bool forInit)
    {
        if (options.Values.TryGetValue("dir", out var dir) && !string.IsNullOrWhiteSpace(dir))
            return Path.GetFullPath(dir.Trim().Trim('"'));
        if (forInit) return Path.GetFullPath(Environment.CurrentDirectory);
        var current = new DirectoryInfo(Environment.CurrentDirectory);
        for (var depth = 0; depth < 6 && current is not null; depth++)
        {
            if (File.Exists(Path.Combine(current.FullName, BiConfig.FileName))) return current.FullName;
            current = current.Parent;
        }
        return null;
    }

    private static string RequireWorkspaceDir(Options options, bool forInit = false)
    {
        var dir = ResolveWorkspaceDir(options, forInit);
        if (dir is null)
            throw new InvalidOperationException(
                "没有找到工作区（biagent.json）。请用 --dir <工作区目录> 指定，或先运行 `reportstudio-biagent init --dir <目录>`。");
        return dir;
    }

    private static BiAgentHost CreateHost(string root, Options options, bool indexOnStart)
    {
        string[] keys = { "model", "base-url", "api-key", "embedding-model", "embedding-base-url", "embedding-api-key" };
        BiConfig? config = null;
        if (keys.Any(options.Values.ContainsKey))
        {
            config = BiConfig.Load(root);
            if (options.Values.TryGetValue("model", out var model)) config.Model = model;
            if (options.Values.TryGetValue("base-url", out var baseUrl)) config.BaseUrl = baseUrl;
            if (options.Values.TryGetValue("api-key", out var apiKey)) config.ApiKey = apiKey;
            if (options.Values.TryGetValue("embedding-model", out var embeddingModel)) config.EmbeddingModel = embeddingModel;
            if (options.Values.TryGetValue("embedding-base-url", out var embeddingBaseUrl)) config.EmbeddingBaseUrl = embeddingBaseUrl;
            if (options.Values.TryGetValue("embedding-api-key", out var embeddingApiKey)) config.EmbeddingApiKey = embeddingApiKey;
        }
        return new BiAgentHost(root, configOverride: config, indexOnStart: indexOnStart);
    }

    private static int RunHelp(TextWriter stdout)
    {
        WriteUsage(stdout);
        return 0;
    }

    private static int Unknown(string command, TextWriter stderr)
    {
        stderr.WriteLine($"未知命令：{command}");
        WriteUsage(stderr);
        return 2;
    }

    // ------------------------------------------------------------------ init / serve

    private static int RunInit(Options options, TextWriter stdout)
    {
        var root = RequireWorkspaceDir(options, forInit: true);
        var workspace = BiWorkspace.Init(root);
        stdout.WriteLine($"已初始化工作区：{workspace.Root}");
        stdout.WriteLine($"  配置文件：{Path.Combine(workspace.Root, BiConfig.FileName)}");
        stdout.WriteLine($"  数据目录：data/（定义与模板）、knowledge/（知识库）、output/（报告）、state/（运行记录与索引）");
        stdout.WriteLine("下一步：");
        stdout.WriteLine("  1. reportstudio-biagent db add <id> --type sqlite --file-path <数据库文件>");
        stdout.WriteLine("     或 --type postgres --connection-string \"Host=...;Database=...;Username=...;Password=...\"");
        stdout.WriteLine("  2. reportstudio-biagent knowledge add <文件或目录>...");
        stdout.WriteLine("  3. 在桌面应用中填写模型与 Embedding 设置，或设置环境变量 BIAGENT_MODEL / BIAGENT_API_KEY");
        stdout.WriteLine("  4. reportstudio-biagent ask \"出个 2026年1月销售分析报告\"");
        return 0;
    }

    private static async Task<int> RunServeAsync(Options options, TextWriter stderr, CancellationToken cancellationToken)
    {
        var root = RequireWorkspaceDir(options, forInit: false) ?? Path.GetFullPath(Environment.CurrentDirectory);
        Directory.CreateDirectory(root);
        var host = CreateHost(root, options, indexOnStart: true);
        var port = 0;
        if (options.Values.TryGetValue("port", out var portText) && !int.TryParse(portText, out port))
        {
            stderr.WriteLine("--port 需要整数端口（0 表示自动选择）。");
            return 2;
        }
        var token = options.Values.TryGetValue("token", out var tokenText) && !string.IsNullOrWhiteSpace(tokenText)
            ? tokenText.Trim()
            : Environment.GetEnvironmentVariable("BIAGENT_TOKEN");
        if (string.IsNullOrWhiteSpace(token))
            token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(24));
        var devCors = options.Flags.Contains("dev-cors");
        await BiAgentServer.RunAsync(host, port, token, devCors, cancellationToken);
        return 0;
    }

    // ------------------------------------------------------------------ db

    private static async Task<int> RunDbAsync(Options options, List<string> positional, TextWriter stdout,
        TextWriter stderr, CancellationToken cancellationToken)
    {
        var sub = positional.Count > 0 ? positional[0].Trim().ToLowerInvariant() : "";
        var root = RequireWorkspaceDir(options);
        var host = CreateHost(root, options, indexOnStart: false);
        switch (sub)
        {
            case "add":
            {
                var id = positional.Count > 1
                    ? positional[1]
                    : options.Values.TryGetValue("id", out var idValue) ? idValue : "";
                var type = options.Values.TryGetValue("type", out var typeValue) ? typeValue : "";
                if (string.IsNullOrWhiteSpace(type))
                {
                    stderr.WriteLine("用法：reportstudio-biagent db add <id> --type <sqlite|postgres|mysql|sqlserver|clickhouse> [--file-path <路径> | --connection-string <连接串>] [--name <名称>]");
                    return 2;
                }
                var view = host.SaveConnection(new BiConnectionInput
                {
                    Id = id,
                    Name = options.Values.TryGetValue("name", out var name) ? name : null,
                    Type = type,
                    ConnectionString = options.Values.TryGetValue("connection-string", out var cs) ? cs : null,
                    FilePath = options.Values.TryGetValue("file-path", out var fp) ? fp : null,
                    Project = options.Values.TryGetValue("project", out var project) ? project : null,
                    Description = options.Values.TryGetValue("description", out var description) ? description : null
                });
                stdout.WriteLine($"已保存数据库连接：{view.Id}（{view.Name}，{view.Type}）");
                var test = await host.TestConnectionAsync(view.Id, null, cancellationToken);
                if (test.Ok) stdout.WriteLine("连接测试：" + test.Message);
                else
                {
                    stderr.WriteLine("连接测试失败：" + test.Message);
                    return 1;
                }
                return 0;
            }
            case "list":
            {
                var connections = host.ListConnections();
                if (connections.Count == 0)
                {
                    stdout.WriteLine("（没有数据库连接）请用 `reportstudio-biagent db add` 添加。");
                    return 0;
                }
                foreach (var item in connections)
                    stdout.WriteLine($"{item.Id}\t{item.Name}\t{item.Type}\t{(item.HasConnectionString ? "已配置连接串" : item.FilePath)}");
                return 0;
            }
            case "remove":
            {
                if (positional.Count < 2)
                {
                    stderr.WriteLine("用法：reportstudio-biagent db remove <id>");
                    return 2;
                }
                if (host.DeleteConnection(positional[1]))
                {
                    stdout.WriteLine("已删除连接：" + positional[1]);
                    return 0;
                }
                stderr.WriteLine("连接不存在：" + positional[1]);
                return 1;
            }
            case "test":
            {
                if (positional.Count < 2)
                {
                    stderr.WriteLine("用法：reportstudio-biagent db test <id>");
                    return 2;
                }
                var result = await host.TestConnectionAsync(positional[1], null, cancellationToken);
                if (result.Ok)
                {
                    stdout.WriteLine("连接成功" + (result.Version is null ? "" : $"，版本 {result.Version}"));
                    return 0;
                }
                stderr.WriteLine("连接失败：" + result.Message);
                return 1;
            }
            default:
                stderr.WriteLine("用法：reportstudio-biagent db <add|list|remove|test> ...");
                return 2;
        }
    }

    // ------------------------------------------------------------------ knowledge

    private static async Task<int> RunKnowledgeAsync(Options options, List<string> positional, TextWriter stdout,
        TextWriter stderr, CancellationToken cancellationToken)
    {
        var sub = positional.Count > 0 ? positional[0].Trim().ToLowerInvariant() : "";
        var root = RequireWorkspaceDir(options);
        var host = CreateHost(root, options, indexOnStart: false);
        switch (sub)
        {
            case "add":
            {
                var paths = positional.Skip(1).ToList();
                if (paths.Count == 0)
                {
                    stderr.WriteLine("用法：reportstudio-biagent knowledge add <文件或目录>...");
                    return 2;
                }
                var result = host.AddKnowledgePaths(paths);
                var added = (result.GetType().GetProperty("added")?.GetValue(result) as List<string>) ?? new List<string>();
                if (added.Count == 0)
                    stdout.WriteLine("没有复制任何受支持的文件（支持 md / txt / html / docx / xlsx / pptx / csv）。");
                else
                {
                    stdout.WriteLine($"已加入知识库 {added.Count} 个文件：");
                    foreach (var item in added) stdout.WriteLine("  - " + item);
                }
                await host.SyncKnowledgeAsync(false, cancellationToken);
                PrintKnowledgeStatus(host.GetKnowledge(), stdout);
                return 0;
            }
            case "list":
                PrintKnowledgeStatus(host.GetKnowledge(), stdout);
                return 0;
            case "reindex":
            {
                await host.SyncKnowledgeAsync(options.Flags.Contains("force"), cancellationToken);
                PrintKnowledgeStatus(host.GetKnowledge(), stdout);
                return 0;
            }
            case "remove":
            {
                if (positional.Count < 2)
                {
                    stderr.WriteLine("用法：reportstudio-biagent knowledge remove <知识库文档路径>");
                    return 2;
                }
                var ok = host.DeleteKnowledgeDocument(positional[1]);
                stdout.WriteLine(ok ? "已删除：" + positional[1] : "知识库中没有该文档：" + positional[1]);
                return ok ? 0 : 1;
            }
            default:
                stderr.WriteLine("用法：reportstudio-biagent knowledge <add|list|reindex|remove> ...");
                return 2;
        }
    }

    private static void PrintKnowledgeStatus(BiKnowledgeView view, TextWriter stdout)
    {
        var status = view.Status;
        stdout.WriteLine($"知识库：{view.Documents.Count} 篇文档，{status.TotalChunks} 个分块，已向量化 {status.EmbeddedChunks} 块；" +
                         (status.EmbeddingConfigured
                             ? $"Embedding 模型：{status.EmbeddingModel}"
                             : "未配置 Embedding 模型（仅关键词检索）"));
        foreach (var doc in view.Documents)
            stdout.WriteLine($"  - {doc.Path}（{doc.Title}，{doc.Chunks} 块{(doc.Embedded ? "，已向量化" : "")}{(doc.Error is null ? "" : "，错误：" + doc.Error)}）");
        if (!string.IsNullOrWhiteSpace(status.LastError)) stdout.WriteLine("  最近提示：" + status.LastError);
    }

    // ------------------------------------------------------------------ ask / chat

    private static async Task<int> RunAskAsync(Options options, List<string> positional, TextWriter stdout,
        TextWriter stderr, TextReader stdin, CancellationToken cancellationToken)
    {
        var prompt = string.Join(" ", positional).Trim();
        if (prompt.Length == 0)
        {
            stderr.WriteLine("请提供任务描述，例如：reportstudio-biagent ask \"出个 2026年1月销售分析报告\"");
            return 2;
        }
        var root = RequireWorkspaceDir(options);
        var host = CreateHost(root, options, indexOnStart: false);
        await IndexBeforeRunAsync(host, stderr, cancellationToken);
        if (host.Workspace.Chat is null)
        {
            stderr.WriteLine("尚未配置模型：请通过 --model / --base-url / --api-key 或环境变量 BIAGENT_MODEL / BIAGENT_API_KEY 指定。");
            return 2;
        }

        var formats = ParseFormats(options);
        var autonomy = options.Values.TryGetValue("autonomy", out var autonomyText) ? BiAutonomy.Normalize(autonomyText) : host.Config.Autonomy;
        var session = options.Values.TryGetValue("session", out var sessionText) ? sessionText : null;
        var record = await host.RunAndWaitAsync(new BiRunStartRequest
            {
                Prompt = prompt,
                SessionId = session,
                Autonomy = autonomy,
                Formats = formats
            },
            (plan, _) => Task.FromResult(PromptPlan(plan, stdout, stdin)),
            item => PrintEvent(item, stdout, stderr),
            cancellationToken);
        return PrintRunSummary(record, stdout, stderr);
    }

    private static async Task<int> RunChatAsync(Options options, TextWriter stdout, TextWriter stderr, TextReader stdin,
        CancellationToken cancellationToken)
    {
        var root = RequireWorkspaceDir(options);
        var host = CreateHost(root, options, indexOnStart: false);
        await IndexBeforeRunAsync(host, stderr, cancellationToken);
        if (host.Workspace.Chat is null)
        {
            stderr.WriteLine("尚未配置模型：请通过 --model / --base-url / --api-key 或环境变量 BIAGENT_MODEL / BIAGENT_API_KEY 指定。");
            return 2;
        }
        var formats = ParseFormats(options);
        var autonomy = options.Values.TryGetValue("autonomy", out var autonomyText) ? BiAutonomy.Normalize(autonomyText) : host.Config.Autonomy;
        string? sessionId = options.Values.TryGetValue("session", out var sessionText) ? sessionText : null;
        stdout.WriteLine($"ReportStudio BI Agent 对话 · 工作区 {host.Root} · 自动化 {autonomy} · 输入 exit 退出");
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            stdout.Write("你> ");
            var line = stdin.ReadLine();
            if (line is null) break;
            var prompt = line.Trim();
            if (prompt.Length == 0) continue;
            if (prompt is "exit" or "quit" or "/exit" or "/q") break;
            var record = await host.RunAndWaitAsync(new BiRunStartRequest
                {
                    Prompt = prompt,
                    SessionId = sessionId,
                    Autonomy = autonomy,
                    Formats = formats
                },
                (plan, _) => Task.FromResult(PromptPlan(plan, stdout, stdin)),
                item => PrintEvent(item, stdout, stderr),
                cancellationToken);
            sessionId = record.SessionId;
            if (record.Status == BiRunStatus.Succeeded)
            {
                if (record.Outputs.Count > 0)
                {
                    stdout.WriteLine("输出文件：");
                    foreach (var file in record.Outputs) stdout.WriteLine("  - " + file.RelativePath);
                }
                stdout.WriteLine();
            }
            else if (record.Status == BiRunStatus.Failed)
            {
                stderr.WriteLine("失败：" + (record.Error ?? "未知错误"));
            }
        }
        return 0;
    }

    private static async Task IndexBeforeRunAsync(BiAgentHost host, TextWriter stderr, CancellationToken cancellationToken)
    {
        try
        {
            await host.SyncKnowledgeAsync(false, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            stderr.WriteLine("知识库索引未完成：" + ex.Message);
        }
    }

    private static List<string>? ParseFormats(Options options)
    {
        if (!options.Values.TryGetValue("formats", out var text) || string.IsNullOrWhiteSpace(text)) return null;
        return BiConfig.NormalizeFormats(text.Split(',', ';', ' '));
    }

    private static BiPlanDecision PromptPlan(ReportPlan plan, TextWriter stdout, TextReader stdin)
    {
        stdout.WriteLine();
        stdout.WriteLine(FormatPlan(plan));
        stdout.Write("确认执行该计划？[回车/y] 确认，[n] 取消，或直接输入修改意见：");
        var line = stdin.ReadLine();
        if (line is null) return new BiPlanDecision { Approved = false };
        var text = line.Trim();
        if (text.Length == 0 || text.StartsWith("y", StringComparison.OrdinalIgnoreCase) || text is "是" or "确认" or "继续")
            return new BiPlanDecision { Approved = true };
        if (text.StartsWith("n", StringComparison.OrdinalIgnoreCase) || text is "否" or "取消" or "q" || text.Equals("no", StringComparison.OrdinalIgnoreCase))
            return new BiPlanDecision { Approved = false };
        return new BiPlanDecision { Approved = false, Feedback = text };
    }

    public static string FormatPlan(ReportPlan plan)
    {
        var sb = new StringBuilder();
        sb.AppendLine("──────── 报告计划 ────────");
        sb.AppendLine("标题：" + plan.Title);
        if (!string.IsNullOrWhiteSpace(plan.Period)) sb.AppendLine("报告期：" + plan.Period);
        if (!string.IsNullOrWhiteSpace(plan.Scope)) sb.AppendLine("范围：" + plan.Scope);
        if (plan.DataSources.Count > 0) sb.AppendLine("数据来源：" + string.Join("；", plan.DataSources));
        if (plan.Metrics.Count > 0)
        {
            sb.AppendLine("核心指标：");
            foreach (var metric in plan.Metrics)
                sb.AppendLine("  - " + metric.Title + (string.IsNullOrWhiteSpace(metric.Detail) ? "" : "：" + metric.Detail));
        }
        if (plan.Sections.Count > 0)
        {
            sb.AppendLine("报告结构：");
            var index = 1;
            foreach (var section in plan.Sections)
                sb.AppendLine($"  {index++}. " + section.Title + (string.IsNullOrWhiteSpace(section.Detail) ? "" : " — " + section.Detail));
        }
        if (plan.Assumptions.Count > 0) sb.AppendLine("假设：" + string.Join("；", plan.Assumptions));
        if (plan.OpenQuestions.Count > 0) sb.AppendLine("待澄清：" + string.Join("；", plan.OpenQuestions));
        if (plan.Outputs.Count > 0) sb.AppendLine("输出格式：" + string.Join("、", plan.Outputs));
        sb.Append("──────────────────────────");
        return sb.ToString();
    }

    private static void PrintEvent(BiEventRecord item, TextWriter stdout, TextWriter stderr)
    {
        switch (item.Data)
        {
            case BiAgentStep step when item.Type == "step":
                stdout.WriteLine($"  {(step.Status == "ok" ? "✓" : "✗")} {step.Title}" +
                                 (string.IsNullOrWhiteSpace(step.Summary) ? "" : " · " + step.Summary));
                break;
            case ReportPlan plan when item.Type == "plan":
                stdout.WriteLine($"  ▶ 报告计划：{plan.Title}");
                break;
            case BiSavedArtifact artifact when item.Type == "artifact":
                stdout.WriteLine(artifact.Action == "saved"
                    ? $"  ＋ 保存{KindLabel(artifact.Kind)} {artifact.Name}（{artifact.Id}）"
                    : $"  ✗ 保存{KindLabel(artifact.Kind)} {artifact.Name} 失败：{artifact.Message}");
                break;
            case RenderedFile file when item.Type == "output":
                stdout.WriteLine($"  → 生成文件 {file.RelativePath}（{file.Size} 字节）");
                break;
            case BiStatusEvent status when item.Type == "status" && status.Status == BiRunStatus.AwaitingConfirmation:
                stdout.WriteLine("  ⏸ 等待确认报告计划…");
                break;
            case BiReplyEvent reply when item.Type == "reply":
                stdout.WriteLine();
                stdout.WriteLine(reply.Reply);
                break;
            case BiErrorEvent error when item.Type == "error":
                stderr.WriteLine("错误：" + error.Message);
                break;
        }
    }

    private static string KindLabel(string kind) => kind switch
    {
        "metric" => "度量",
        "table" => "表格",
        "datasource" => "数据源",
        "dashboard" => "看板",
        "template" => "模板",
        "schedule" => "定时任务",
        "alert" => "告警",
        "parameter" => "参数",
        _ => kind
    };

    private static int PrintRunSummary(BiRunRecord record, TextWriter stdout, TextWriter stderr)
    {
        if (record.Status == BiRunStatus.Succeeded)
        {
            stdout.WriteLine();
            stdout.WriteLine($"完成：{record.ModelCalls} 次模型调用，{record.Steps.Count} 次工具调用，{record.ElapsedMs} ms" +
                             (record.Truncated ? "（达到工具调用上限）" : ""));
            if (record.Outputs.Count > 0)
            {
                stdout.WriteLine("输出文件：");
                foreach (var file in record.Outputs)
                    stdout.WriteLine($"  - {file.RelativePath}（{file.AbsolutePath}）");
            }
            return 0;
        }
        if (record.Status == BiRunStatus.Cancelled)
        {
            stderr.WriteLine("已取消。");
            return 130;
        }
        stderr.WriteLine("失败：" + (record.Error ?? "未知错误"));
        return 1;
    }

    // ------------------------------------------------------------------ tools / runs

    private static int RunTools(Options options, TextWriter stdout, TextWriter stderr)
    {
        var root = RequireWorkspaceDir(options);
        var host = CreateHost(root, options, indexOnStart: false);
        stdout.WriteLine("submit_report_plan\tsubmit_report_plan\t提交报告计划");
        foreach (var tool in host.Workspace.Catalog.Tools) stdout.WriteLine($"{tool.Name}\t{tool.Title}");
        foreach (var tool in DatabaseTools.Create(host.Workspace)) stdout.WriteLine($"{tool.Name}\t{tool.Title}");
        foreach (var tool in KnowledgeTools.Create(host.Workspace)) stdout.WriteLine($"{tool.Name}\t{tool.Title}");
        stdout.WriteLine("render_report\trender_report\t生成报告文件");
        return 0;
    }

    private static int RunRuns(Options options, TextWriter stdout, TextWriter stderr)
    {
        var root = RequireWorkspaceDir(options);
        var host = CreateHost(root, options, indexOnStart: false);
        var limit = options.Values.TryGetValue("limit", out var limitText) && int.TryParse(limitText, out var parsed) ? parsed : 20;
        var runs = host.ListRuns(limit);
        if (runs.Count == 0)
        {
            stdout.WriteLine("（还没有运行记录）");
            return 0;
        }
        foreach (var run in runs)
            stdout.WriteLine($"{run.Id}\t{run.Status}\t{run.CreatedAt:yyyy-MM-dd HH:mm}\t{run.Prompt}");
        return 0;
    }

    public static void WriteUsage(TextWriter writer) => writer.WriteLine("""
        ReportStudio BI Agent — 独立 BI 分析 Agent（一句话生成完整报告：探索数据库与知识库、建模、出 HTML + DOCX）

        用法：
          reportstudio-biagent init [--dir <工作区目录>]
          reportstudio-biagent serve [--dir <目录>] [--port <端口>] [--token <令牌>] [--dev-cors]
          reportstudio-biagent ask "<任务描述>" [选项]
          reportstudio-biagent chat [选项]
          reportstudio-biagent db add <id> --type <sqlite|postgres|mysql|sqlserver|clickhouse> [--file-path <路径> | --connection-string <连接串>] [--name <名称>]
          reportstudio-biagent db list | test <id> | remove <id>
          reportstudio-biagent knowledge add <文件或目录>... | list | reindex [--force] | remove <路径>
          reportstudio-biagent tools | runs [--limit <n>] | help

        通用选项：
          --dir <目录>              工作区目录（默认从当前目录向上查找 biagent.json）
          --autonomy <模式>         auto（全自动）| confirm-plan（计划口径确认后继续）；默认取工作区设置
          --formats <列表>          输出格式，逗号分隔：html,docx[,pdf,pptx]；默认取工作区设置
          --session <id>            继续某个会话
          --model / --base-url / --api-key                 临时覆盖模型配置
          --embedding-model / --embedding-base-url / --embedding-api-key  临时覆盖 Embedding 配置

        环境变量：BIAGENT_MODEL、BIAGENT_BASE_URL、BIAGENT_API_KEY、BIAGENT_EMBEDDING_MODEL、
          BIAGENT_EMBEDDING_BASE_URL、BIAGENT_EMBEDDING_API_KEY、BIAGENT_AUTONOMY（也兼容 Agent__Model 等）

        示例：
          reportstudio-biagent init --dir D:\bi-workspace
          reportstudio-biagent db add sales --type sqlite --file-path D:\data\sales.db
          reportstudio-biagent knowledge add .\glossary.md .\report-standards
          reportstudio-biagent ask "出个 2026年1月销售分析报告" --autonomy confirm-plan
        """);
}
