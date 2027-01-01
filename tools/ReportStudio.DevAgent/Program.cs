using System.Text;
using ReportStudio.Agent;
using ReportStudio.DevAgent;

try { Console.OutputEncoding = Encoding.UTF8; } catch { /* redirected/unsupported console */ }
return await DevAgentApp.RunAsync(args, Console.Out, Console.Error, Console.In);

public static class DevAgentApp
{
    public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr, TextReader stdin,
        Func<string, string, bool>? approve = null, IChatCompletionClient? client = null,
        string? defaultRoot = null, CancellationToken cancellationToken = default)
    {
        Parsed parsed;
        try { parsed = Parse(args); }
        catch (InvalidOperationException ex)
        {
            stderr.WriteLine("参数错误：" + ex.Message);
            return 2;
        }
        if (parsed.Help)
        {
            WriteUsage(stdout);
            return 0;
        }

        var root = FindRoot(parsed.Root ?? defaultRoot ?? Environment.CurrentDirectory);
        if (!Directory.Exists(root))
        {
            stderr.WriteLine($"工作区不存在：{root}");
            return 2;
        }

        var workspace = new WorkspaceTools(root, parsed.ReadOnly, parsed.Yes, approve);
        var tools = workspace.CreateTools();
        if (parsed.Command == "tools")
        {
            foreach (var tool in tools)
                stdout.WriteLine($"{tool.Name,-16} {tool.Title} — {tool.Description}");
            return 0;
        }

        if (parsed.Command == "help")
        {
            WriteUsage(stdout);
            return 0;
        }

        var task = parsed.Task;
        if (string.IsNullOrWhiteSpace(task))
        {
            stderr.WriteLine("请提供任务描述，例如：reportstudio-devagent run \"修复 MetricEngine 的 xxx 测试\"");
            WriteUsage(stderr);
            return 2;
        }

        var model = FirstNonEmpty(parsed.Model, Environment.GetEnvironmentVariable("DEVAGENT_MODEL"),
            Environment.GetEnvironmentVariable("Agent__Model"));
        if (string.IsNullOrWhiteSpace(model))
        {
            stderr.WriteLine("未配置模型：请通过 --model 或环境变量 DEVAGENT_MODEL / Agent__Model 指定模型。");
            return 2;
        }
        var baseUrl = FirstNonEmpty(parsed.BaseUrl, Environment.GetEnvironmentVariable("DEVAGENT_BASE_URL"),
            Environment.GetEnvironmentVariable("Agent__BaseUrl"), "https://api.openai.com/v1")!;
        var apiKey = FirstNonEmpty(parsed.ApiKey, Environment.GetEnvironmentVariable("DEVAGENT_API_KEY"),
            Environment.GetEnvironmentVariable("Agent__ApiKey"), "");
        var timeout = Math.Clamp(parsed.TimeoutSeconds ?? 180, 10, 600);

        if (client is null)
        {
            var options = new AgentOptions
            {
                Enabled = true,
                BaseUrl = baseUrl!,
                ApiKey = apiKey!,
                Model = model!,
                TimeoutSeconds = timeout,
                Temperature = parsed.Temperature ?? 0.1,
                SessionHeaderName = "",
                MaxTokens = 0
            };
            var http = new HttpClient { Timeout = TimeSpan.FromSeconds(timeout) };
            client = new OpenAiCompatibleChatClient(http, options);
        }

        stdout.WriteLine($"ReportStudio DevAgent · root={root} · model={model} · mode={(parsed.ReadOnly ? "read-only" : parsed.Yes ? "auto-approve" : "interactive-approval")}");
        // The approval callback uses the injected TextReader/TextWriter (so it is testable).
        var interactive = new WorkspaceTools(root, parsed.ReadOnly, parsed.Yes && approve is null,
            approve ?? ((tool, description) =>
            {
                if (parsed.Yes) return true;
                stderr.Write($"[需要确认] {tool}: {description} — 允许吗？[y/N] ");
                var line = stdin.ReadLine();
                return line is not null && line.Trim().StartsWith("y", StringComparison.OrdinalIgnoreCase);
            }));
        var loop = new DevAgentLoop(client, interactive.CreateTools(), DevAgentLoop.BuildSystemPrompt(root, parsed.ReadOnly),
            parsed.MaxSteps, parsed.MaxToolResultChars)
        {
            OnStep = step =>
            {
                var icon = step.Status == "ok" ? "✓" : "✗";
                stdout.WriteLine($"  {icon} {step.Title}" + (string.IsNullOrWhiteSpace(step.Summary) ? "" : $" · {step.Summary}"));
            }
        };

        try
        {
            var result = await loop.RunAsync(task, cancellationToken);
            stdout.WriteLine();
            stdout.WriteLine(result.Reply);
            stdout.WriteLine();
            stdout.WriteLine($"完成：{result.ModelCalls} 次模型调用，{result.Steps.Count} 次工具调用，{result.ElapsedMs} ms" +
                             (result.Truncated ? "（达到工具轮数上限）" : ""));
            if (interactive.ChangedFiles.Count > 0)
            {
                stdout.WriteLine("已修改文件（尚未提交）：");
                foreach (var file in interactive.ChangedFiles) stdout.WriteLine("  - " + file);
            }
            return 0;
        }
        catch (OperationCanceledException)
        {
            stderr.WriteLine("已取消。");
            return 130;
        }
        catch (Exception ex)
        {
            stderr.WriteLine($"错误：{ex.Message}");
            return 1;
        }
    }

    private sealed class Parsed
    {
        public string Command { get; set; } = "run";
        public string Task { get; set; } = "";
        public string? Root { get; set; }
        public bool Yes { get; set; }
        public bool ReadOnly { get; set; }
        public bool Help { get; set; }
        public int MaxSteps { get; set; } = 24;
        public int MaxToolResultChars { get; set; } = 10_000;
        public string? BaseUrl { get; set; }
        public string? ApiKey { get; set; }
        public string? Model { get; set; }
        public double? Temperature { get; set; }
        public int? TimeoutSeconds { get; set; }
    }

    private static Parsed Parse(string[] args)
    {
        var parsed = new Parsed();
        var positional = new List<string>();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch (arg.ToLowerInvariant())
            {
                case "-h":
                case "--help":
                case "help":
                    parsed.Help = true;
                    break;
                case "--yes":
                case "-y":
                    parsed.Yes = true;
                    break;
                case "--read-only":
                    parsed.ReadOnly = true;
                    break;
                case "--root":
                    parsed.Root = Next(args, ref i, "--root");
                    break;
                case "--max-steps":
                    if (!int.TryParse(Next(args, ref i, "--max-steps"), out var maxSteps)) throw new InvalidOperationException("--max-steps 需要整数");
                    parsed.MaxSteps = Math.Clamp(maxSteps, 1, 60);
                    break;
                case "--max-tool-chars":
                    if (!int.TryParse(Next(args, ref i, "--max-tool-chars"), out var maxChars)) throw new InvalidOperationException("--max-tool-chars 需要整数");
                    parsed.MaxToolResultChars = Math.Clamp(maxChars, 1000, 100_000);
                    break;
                case "--base-url":
                    parsed.BaseUrl = Next(args, ref i, "--base-url");
                    break;
                case "--api-key":
                    parsed.ApiKey = Next(args, ref i, "--api-key");
                    break;
                case "--model":
                    parsed.Model = Next(args, ref i, "--model");
                    break;
                case "--temperature":
                    if (!double.TryParse(Next(args, ref i, "--temperature"), System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture, out var temperature))
                        throw new InvalidOperationException("--temperature 需要数字");
                    parsed.Temperature = Math.Clamp(temperature, 0, 2);
                    break;
                case "--timeout":
                    if (!int.TryParse(Next(args, ref i, "--timeout"), out var timeout)) throw new InvalidOperationException("--timeout 需要整数秒");
                    parsed.TimeoutSeconds = Math.Clamp(timeout, 10, 600);
                    break;
                default:
                    positional.Add(arg);
                    break;
            }
        }
        if (parsed.Help) return parsed;
        if (positional.Count > 0 && positional[0].ToLowerInvariant() is "run" or "tools" or "help")
        {
            parsed.Command = positional[0].ToLowerInvariant();
            positional.RemoveAt(0);
        }
        parsed.Task = string.Join(" ", positional).Trim();
        return parsed;
    }

    private static string Next(string[] args, ref int index, string flag)
    {
        if (index + 1 >= args.Length) throw new InvalidOperationException(flag + " 缺少参数值");
        return args[++index];
    }

    private static string? FirstNonEmpty(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value))?.Trim();

    private static string FindRoot(string start)
    {
        var dir = Path.GetFullPath(start);
        for (var i = 0; i < 12 && !string.IsNullOrWhiteSpace(dir); i++)
        {
            if (File.Exists(Path.Combine(dir, "ReportStudio.slnx")) || Directory.Exists(Path.Combine(dir, ".git")))
                return dir;
            dir = Path.GetDirectoryName(dir) ?? "";
        }
        return Path.GetFullPath(start);
    }

    private static void WriteUsage(TextWriter writer) => writer.WriteLine("""
        ReportStudio DevAgent — 独立的仓库工程 Agent（OpenAI 兼容模型 + 仓库读写/搜索/构建测试工具）

        用法：
          reportstudio-devagent run "<任务描述>" [选项]
          reportstudio-devagent tools [--root <仓库根目录>]
          reportstudio-devagent --help

        选项：
          --root <dir>            仓库根目录（默认：当前目录向上查找 ReportStudio.slnx）
          --yes, -y               自动批准所有文件写入与命令（谨慎使用）
          --read-only             只读模式：禁止写文件和运行命令
          --max-steps <n>         最大工具轮数（1-60，默认 24）
          --max-tool-chars <n>    单次工具结果返回给模型的最大字符数（默认 10000）
          --base-url <url>        模型服务地址（兼容 /chat/completions）
          --api-key <key>         API Key（本地模型可留空）
          --model <id>            模型 ID
          --temperature <n>       采样温度（0-2，默认 0.1）
          --timeout <sec>         单次模型调用超时（10-600，默认 180）

        环境变量（命令行参数优先）：
          DEVAGENT_BASE_URL / Agent__BaseUrl
          DEVAGENT_API_KEY  / Agent__ApiKey
          DEVAGENT_MODEL    / Agent__Model

        安全边界：
          - 所有路径限制在仓库根目录内；禁止写入 .git / bin / obj / node_modules / wwwroot / dist
          - 写文件、替换文本和运行命令默认需要人工确认（--yes 可自动批准，--read-only 全部禁止）
          - 命令白名单：dotnet build/test/restore/format/run、yarn lint/test/build/install/api:types、npm run/test、node <script>、只读 git 子命令；禁止 shell 管道/重定向

        示例：
          dotnet run --project tools/ReportStudio.DevAgent -- run "查看 HttpApiTests 最近的失败原因并给出修复" --model deepseek-chat --yes
          dotnet run --project tools/ReportStudio.DevAgent -- run "为 MetricEngine 增加新测试" --read-only
        """);
}
