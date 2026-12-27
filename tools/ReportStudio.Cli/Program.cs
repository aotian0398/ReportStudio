using ReportStudio.Cli;

return await CliApp.RunAsync(args, Console.Out, Console.Error);

public static class CliApp
{
    private static readonly HashSet<string> ValueOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "url", "api-key"
    };

    public static async Task<int> RunAsync(string[] args, TextWriter stdout, TextWriter stderr,
        Func<ContentDeployOptions, HttpClient>? httpFactory = null)
    {
        if (args.Length == 0)
        {
            WriteUsage(stderr);
            return 2;
        }

        var command = args[0].Trim().ToLowerInvariant();
        if (command is "help" or "--help" or "-h")
        {
            WriteUsage(stdout);
            return 0;
        }

        var parsed = Parse(args.Skip(1).ToArray());
        try
        {
            return command switch
            {
                "validate" => RunCheck(parsed, stdout, stderr, lint: false),
                "lint" => RunCheck(parsed, stdout, stderr, lint: true),
                "deploy" => await RunDeployAsync(parsed, stdout, stderr, httpFactory),
                _ => Unknown(command, stderr)
            };
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException or InvalidDataException
                                       or System.Text.Json.JsonException or InvalidOperationException)
        {
            stderr.WriteLine($"错误：{ex.Message}");
            return 1;
        }
    }

    private static int Unknown(string command, TextWriter stderr)
    {
        stderr.WriteLine($"未知命令：{command}");
        WriteUsage(stderr);
        return 2;
    }

    private static int RunCheck(ParsedArgs parsed, TextWriter stdout, TextWriter stderr, bool lint)
    {
        if (string.IsNullOrWhiteSpace(parsed.Path))
        {
            stderr.WriteLine("请提供内容包文件或目录路径。");
            return 2;
        }

        var bundle = ContentBundle.Load(parsed.Path);
        var result = ContentValidator.Validate(bundle);
        if (lint)
        {
            var lintResult = ContentLinter.Lint(bundle);
            result.Issues.AddRange(lintResult.Issues);
        }

        foreach (var issue in result.Issues) stdout.WriteLine(issue.ToString());
        var label = lint ? "Lint" : "校验";
        var errors = result.Errors.Count();
        var warnings = result.Warnings.Count();
        var failed = errors > 0 || (parsed.Strict && warnings > 0);
        stdout.WriteLine(failed
            ? $"{label}失败：{bundle.Count} 个定义，{errors} 个错误，{warnings} 个警告" +
              (parsed.Strict && errors == 0 && warnings > 0 ? "（--strict 将警告视为失败）" : "")
            : $"{label}通过：{bundle.Count} 个定义，0 个错误，{warnings} 个警告");
        return failed ? 1 : 0;
    }

    private static async Task<int> RunDeployAsync(ParsedArgs parsed, TextWriter stdout, TextWriter stderr,
        Func<ContentDeployOptions, HttpClient>? httpFactory)
    {
        if (string.IsNullOrWhiteSpace(parsed.Path))
        {
            stderr.WriteLine("请提供内容包文件或目录路径。");
            return 2;
        }

        var url = parsed.Values.GetValueOrDefault("url") ?? Environment.GetEnvironmentVariable("REPORTSTUDIO_URL");
        var apiKey = parsed.Values.GetValueOrDefault("api-key") ?? Environment.GetEnvironmentVariable("REPORTSTUDIO_API_KEY");
        if (string.IsNullOrWhiteSpace(url) && httpFactory is null)
        {
            stderr.WriteLine("请通过 --url 或环境变量 REPORTSTUDIO_URL 指定服务地址。");
            return 2;
        }

        var bundle = ContentBundle.Load(parsed.Path);
        var validation = ContentValidator.Validate(bundle);
        var lint = ContentLinter.Lint(bundle);
        foreach (var issue in validation.Issues.Concat(lint.Issues)) stdout.WriteLine(issue.ToString());
        if (validation.HasErrors)
        {
            stdout.WriteLine($"校验失败：{validation.Errors.Count()} 个错误，已取消部署");
            return 1;
        }

        var options = new ContentDeployOptions
        {
            BaseUrl = url,
            ApiKey = apiKey,
            DryRun = parsed.Flags.Contains("dry-run"),
            CheckFeatureFlag = !parsed.Flags.Contains("skip-feature-check")
        };
        var http = httpFactory?.Invoke(options);
        var ownsHttp = http is null;
        http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        try
        {
            var deployer = new ContentDeployer(http);
            var report = await deployer.DeployAsync(bundle, options);
            foreach (var item in report.Results)
            {
                var marker = report.DryRun ? "dry-run" : item.Action;
                stdout.WriteLine(item.Ok
                    ? $"[{marker}] {item.Kind}/{item.Id}"
                    : $"[failed] {item.Kind}/{item.Id} ({item.Action})：{item.Error}");
            }
            stdout.WriteLine(report.DryRun
                ? $"演练完成：{report.Created} 个新增，{report.Updated} 个更新（未发送任何写入）"
                : $"部署{(report.Ok ? "完成" : "失败")}：{report.Created} 个新增，{report.Updated} 个更新，{report.Failed} 个失败");
            return report.Ok ? 0 : 1;
        }
        finally
        {
            if (ownsHttp) http.Dispose();
        }
    }

    private static ParsedArgs Parse(string[] args)
    {
        var parsed = new ParsedArgs();
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (arg.StartsWith("--", StringComparison.Ordinal))
            {
                var name = arg[2..];
                string? inlineValue = null;
                var equals = name.IndexOf('=');
                if (equals >= 0)
                {
                    inlineValue = name[(equals + 1)..];
                    name = name[..equals];
                }
                if (ValueOptions.Contains(name))
                {
                    var value = inlineValue;
                    if (value is null && i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal))
                        value = args[++i];
                    if (!string.IsNullOrWhiteSpace(value)) parsed.Values[name.ToLowerInvariant()] = value;
                }
                else
                {
                    parsed.Flags.Add(name.ToLowerInvariant());
                }
            }
            else if (string.IsNullOrWhiteSpace(parsed.Path))
            {
                parsed.Path = arg;
            }
        }
        return parsed;
    }

    private static void WriteUsage(TextWriter writer)
    {
        writer.WriteLine("reportstudio-cli —— ReportStudio content-as-code 工具");
        writer.WriteLine();
        writer.WriteLine("用法：");
        writer.WriteLine("  reportstudio-cli validate <文件或目录> [--strict]");
        writer.WriteLine("  reportstudio-cli lint <文件或目录> [--strict]");
        writer.WriteLine("  reportstudio-cli deploy <文件或目录> --url <服务地址> --api-key <API Key> [--dry-run] [--skip-feature-check]");
        writer.WriteLine();
        writer.WriteLine("说明：");
        writer.WriteLine("  validate  校验定义结构、引用与 SQL 安全（错误阻断部署）。");
        writer.WriteLine("  lint      额外执行内容质量建议规则（--strict 时把警告视为失败）。");
        writer.WriteLine("  deploy    按依赖顺序通过 HTTP API 创建或更新定义；需要服务端开启 cli.content-as-code 功能开关。");
        writer.WriteLine("            服务地址 / API Key 也可用环境变量 REPORTSTUDIO_URL / REPORTSTUDIO_API_KEY 提供。");
    }

    private sealed class ParsedArgs
    {
        public string? Path { get; set; }
        public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Flags { get; } = new(StringComparer.OrdinalIgnoreCase);
        public bool Strict => Flags.Contains("strict");
    }
}
