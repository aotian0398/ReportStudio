using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ReportStudio.Agent;

namespace ReportStudio.DevAgent;

public sealed record DevAgentToolResult(bool Ok, string Content, string? Summary = null)
{
    public static DevAgentToolResult Error(string message) => new(false, "ERROR: " + message, null);
}

/// <summary>One function exposed to the standalone repository engineering agent.</summary>
public sealed class DevAgentTool
{
    public required string Name { get; init; }
    public required string Title { get; init; }
    public required string Description { get; init; }
    public string ParametersJson { get; init; } = """{"type":"object","properties":{}}""";
    public required Func<JsonElement, CancellationToken, Task<DevAgentToolResult>> Execute { get; init; }

    public AgentToolSpec ToSpec() => new() { Name = Name, Description = Description, ParametersJson = ParametersJson };
}

/// <summary>Allowlist and injection guard for repository commands (the agent runs them with user approval).</summary>
public static class CommandGuard
{
    private static readonly Regex ForbiddenShell = new(@"[;&|<>\r\n`]|\$\(|\$\{|%[A-Za-z_][A-Za-z0-9_]*%", RegexOptions.Compiled);
    private static readonly HashSet<string> ReadOnlyGit = new(StringComparer.OrdinalIgnoreCase)
    {
        "status", "diff", "log", "show", "rev-parse", "ls-files", "blame", "describe", "grep"
    };
    private static readonly HashSet<string> AllowedDotnet = new(StringComparer.OrdinalIgnoreCase)
    {
        "build", "test", "restore", "format", "run", "list", "sln", "--info", "--version"
    };
    private static readonly HashSet<string> AllowedYarn = new(StringComparer.OrdinalIgnoreCase)
    {
        "lint", "test", "build", "install", "api:types", "typecheck", "--version"
    };
    private static readonly HashSet<string> AllowedNpm = new(StringComparer.OrdinalIgnoreCase)
    {
        "run", "test", "ci", "install", "--version"
    };

    /// <summary>Returns null when allowed, otherwise a human-readable reason.</summary>
    public static string? Validate(string? command, bool readOnly)
    {
        var text = (command ?? "").Trim();
        if (text.Length == 0) return "命令为空";
        if (text.Length > 1000) return "命令过长";
        if (ForbiddenShell.IsMatch(text)) return "命令包含不允许的 shell 元字符（; & | < > 换行 重定向 等）";
        var tokens = SplitTokens(text);
        if (tokens.Count == 0) return "命令为空";
        var exe = Path.GetFileNameWithoutExtension(tokens[0]).ToLowerInvariant();
        var args = tokens.Skip(1).ToList();
        if (readOnly) return "只读模式不允许运行命令";
        switch (exe)
        {
            case "git":
            {
                if (args.Count == 0) return "git 需要子命令";
                var sub = args[0].ToLowerInvariant();
                if (!ReadOnlyGit.Contains(sub)) return $"不允许的 git 子命令：{sub}（只允许只读子命令：{string.Join(", ", ReadOnlyGit)}）";
                if (args.Any(arg => arg is "-i" or "--interactive" || arg.StartsWith("--output=", StringComparison.OrdinalIgnoreCase)))
                    return "git 子命令包含不允许的参数";
                return null;
            }
            case "dotnet":
            {
                if (args.Count == 0) return "dotnet 需要子命令";
                var sub = args[0].ToLowerInvariant();
                if (!AllowedDotnet.Contains(sub)) return $"不允许的 dotnet 子命令：{sub}";
                if (args.Any(arg => arg.Contains("nuget", StringComparison.OrdinalIgnoreCase) &&
                                    arg.Contains("push", StringComparison.OrdinalIgnoreCase)))
                    return "不允许推送包";
                return null;
            }
            case "yarn":
            {
                if (args.Count == 0) return "yarn 需要子命令";
                return AllowedYarn.Contains(args[0]) ? null : $"不允许的 yarn 子命令：{args[0]}";
            }
            case "npm":
            {
                if (args.Count == 0) return "npm 需要子命令";
                if (!AllowedNpm.Contains(args[0])) return $"不允许的 npm 子命令：{args[0]}";
                if (args.Count > 1 && args[0].Equals("run", StringComparison.OrdinalIgnoreCase) &&
                    !AllowedYarn.Contains(args[1]))
                    return $"不允许的 npm run 脚本：{args[1]}";
                return null;
            }
            case "node":
                return args.Any(arg => arg is "-e" or "--eval" or "-p" or "--print")
                    ? "不允许 node 内联代码执行" : null;
            default:
                return $"不允许的命令：{exe}（允许：dotnet / yarn / npm / node / git 只读子命令）";
        }
    }

    public static List<string> SplitTokens(string command)
    {
        var tokens = new List<string>();
        var current = new StringBuilder();
        var quote = '\0';
        var escaped = false;
        foreach (var ch in command)
        {
            if (escaped) { current.Append(ch); escaped = false; continue; }
            if (ch == '\\' && quote == '"') { escaped = true; continue; }
            if (quote != '\0')
            {
                if (ch == quote) quote = '\0';
                else current.Append(ch);
                continue;
            }
            if (ch is '"' or '\'') { quote = ch; continue; }
            if (char.IsWhiteSpace(ch))
            {
                if (current.Length > 0) { tokens.Add(current.ToString()); current.Clear(); }
                continue;
            }
            current.Append(ch);
        }
        if (current.Length > 0) tokens.Add(current.ToString());
        return tokens;
    }
}

/// <summary>
/// Sandboxed repository tools for the standalone engineering agent: read/search, guarded edits,
/// and allowlisted command execution. Every path is constrained to the repository root; writes
/// and commands require explicit approval unless --yes is passed; --read-only disables both.
/// </summary>
public sealed class WorkspaceTools
{
    private static readonly HashSet<string> SkipDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "bin", "obj", "node_modules", "wwwroot", "dist", ".vs", ".opencode", "graphify-out"
    };
    private static readonly string[] BlockedWritePrefixes = { ".git", "bin", "obj", "node_modules", "wwwroot", "dist" };
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".csproj", ".slnx", ".props", ".json", ".md", ".txt", ".yml", ".yaml", ".ts", ".vue", ".js", ".css",
        ".html", ".xml", ".ps1", ".sh", ".sql", ".svg", ".gitignore", ".gitattributes", ".env.example", ".editorconfig"
    };
    private readonly Func<string, string, bool> _approve;
    private readonly bool _readOnly;

    public WorkspaceTools(string root, bool readOnly, bool autoApprove, Func<string, string, bool>? approve = null)
    {
        Root = Path.GetFullPath(root);
        if (!Directory.Exists(Root)) throw new DirectoryNotFoundException($"工作区不存在：{Root}");
        _readOnly = readOnly;
        _approve = approve ?? ((_, _) => autoApprove);
        if (autoApprove) _approve = (_, _) => true;
    }

    public string Root { get; }
    public List<string> ChangedFiles { get; } = new();

    public List<DevAgentTool> CreateTools() => new()
    {
        new DevAgentTool
        {
            Name = "list_files",
            Title = "列出文件",
            Description = "List repository files matching a glob pattern relative to the repository root (e.g. 'src/**/*.cs', 'frontend/src/**/*.vue'). Build/VCS directories are skipped.",
            ParametersJson = """{"type":"object","properties":{"pattern":{"type":"string","description":"Glob relative to repo root; default **/*"}},"required":["pattern"]}""",
            Execute = (args, _) => Task.FromResult(ListFiles(ArgString(args, "pattern") ?? "**/*"))
        },
        new DevAgentTool
        {
            Name = "search_text",
            Title = "搜索文本",
            Description = "Search repository text files for a literal string (default) or regex. Returns path:line: text, capped. Use this before editing to find all relevant code.",
            ParametersJson = """{"type":"object","properties":{"query":{"type":"string"},"glob":{"type":"string","description":"Optional file glob, e.g. src/**/*.cs"},"regex":{"type":"boolean","description":"Treat query as a regular expression (default false)."},"caseSensitive":{"type":"boolean","description":"Default false."}},"required":["query"]}""",
            Execute = (args, _) => Task.FromResult(SearchText(args))
        },
        new DevAgentTool
        {
            Name = "read_file",
            Title = "读取文件",
            Description = "Read a repository text file with line numbers. Use offset (1-based line) and limit to page through large files; the output is capped at 300 lines per call.",
            ParametersJson = """{"type":"object","properties":{"path":{"type":"string","description":"Path relative to repo root."},"offset":{"type":"integer","description":"1-based start line (default 1)."},"limit":{"type":"integer","description":"Max lines, 1-300 (default 200)."}},"required":["path"]}""",
            Execute = (args, _) => Task.FromResult(ReadFile(args))
        },
        new DevAgentTool
        {
            Name = "write_file",
            Title = "写入文件",
            Description = "Create or overwrite a repository text file (requires user approval; disabled in --read-only). Prefer replace_text for small edits. Use for new files or complete rewrites. Always explain the change in your final answer.",
            ParametersJson = """{"type":"object","properties":{"path":{"type":"string"},"content":{"type":"string"}},"required":["path","content"]}""",
            Execute = (args, _) => Task.FromResult(WriteFile(args))
        },
        new DevAgentTool
        {
            Name = "replace_text",
            Title = "替换文本",
            Description = "Replace exact text in an existing file (requires user approval). oldText must match exactly once unless all=true. Include enough surrounding context to make the match unique. Restore/verify with read_file or build/test tools.",
            ParametersJson = """{"type":"object","properties":{"path":{"type":"string"},"oldText":{"type":"string"},"newText":{"type":"string"},"all":{"type":"boolean","description":"Replace every occurrence (default false)."}},"required":["path","oldText","newText"]}""",
            Execute = (args, _) => Task.FromResult(ReplaceText(args))
        },
        new DevAgentTool
        {
            Name = "run_command",
            Title = "运行命令",
            Description = "Run one allowlisted command in the repository root after user approval: dotnet build/test/restore/format, yarn lint/test/build/install/api:types, npm run/test/ci/install, node <script>, or read-only git (status/diff/log/show/rev-parse/ls-files/blame/describe/grep). No shell pipelines/redirection. Use for verification and inspection; report failures honestly. Timeout default 180s, max 600s.",
            ParametersJson = """{"type":"object","properties":{"command":{"type":"string","description":"Command line, e.g. \"dotnet build ReportStudio.slnx -c Release --nologo -v q\"."},"timeoutSeconds":{"type":"integer","description":"1-600 (default 180)."}},"required":["command"]}""",
            Execute = (args, token) => RunCommandAsync(args, token)
        }
    };

    // ---------------------------------------------------------------- path safety

    public string? ResolvePath(string? raw, bool forWrite, out string error)
    {
        error = "";
        var input = (raw ?? "").Trim();
        if (input.Length == 0) { error = "路径为空"; return null; }
        if (input.IndexOf('\0') >= 0) { error = "路径包含非法字符"; return null; }
        string full;
        try
        {
            full = Path.IsPathRooted(input) ? Path.GetFullPath(input) : Path.GetFullPath(Path.Combine(Root, input));
        }
        catch (Exception ex)
        {
            error = "路径无效：" + ex.Message;
            return null;
        }
        var rootWithSeparator = Root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!full.StartsWith(rootWithSeparator, comparison) && !string.Equals(full, Root, comparison))
        {
            error = "路径超出仓库根目录";
            return null;
        }
        var relative = Path.GetRelativePath(Root, full).Replace('\\', '/');
        if (forWrite)
        {
            var first = relative.Split('/')[0];
            if (BlockedWritePrefixes.Any(prefix => string.Equals(prefix, first, StringComparison.OrdinalIgnoreCase)) ||
                relative.Split('/').Any(part => string.Equals(part, ".git", StringComparison.OrdinalIgnoreCase)))
            {
                error = $"不允许写入该路径：{relative}";
                return null;
            }
        }
        return full;
    }

    private string Relative(string full) => Path.GetRelativePath(Root, full).Replace('\\', '/');

    private IEnumerable<string> EnumerateFiles(string? glob = null)
    {
        var regex = GlobToRegex(string.IsNullOrWhiteSpace(glob) ? "**/*" : glob!.Trim());
        var stack = new Stack<string>();
        stack.Push(Root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            IEnumerable<string> files;
            IEnumerable<string> dirs;
            try
            {
                files = Directory.EnumerateFiles(dir);
                dirs = Directory.EnumerateDirectories(dir);
            }
            catch { continue; }
            foreach (var sub in dirs)
            {
                if (SkipDirectories.Contains(Path.GetFileName(sub))) continue;
                stack.Push(sub);
            }
            foreach (var file in files)
            {
                var relative = Relative(file);
                if (regex.IsMatch(relative)) yield return file;
            }
        }
    }

    private static Regex GlobToRegex(string glob)
    {
        var pattern = glob.Replace('\\', '/').TrimStart('/');
        var sb = new StringBuilder("^");
        for (var i = 0; i < pattern.Length; i++)
        {
            var ch = pattern[i];
            if (ch == '*')
            {
                if (i + 1 < pattern.Length && pattern[i + 1] == '*')
                {
                    i++;
                    if (i + 1 < pattern.Length && pattern[i + 1] == '/') i++;
                    sb.Append("(?:.*/)?");
                }
                else sb.Append("[^/]*");
            }
            else if (ch == '?') sb.Append("[^/]");
            else sb.Append(Regex.Escape(ch.ToString()));
        }
        sb.Append('$');
        return new Regex(sb.ToString(), OperatingSystem.IsWindows() ? RegexOptions.IgnoreCase : RegexOptions.None);
    }

    // ---------------------------------------------------------------- read tools

    private DevAgentToolResult ListFiles(string pattern)
    {
        try
        {
            var files = EnumerateFiles(pattern).Select(Relative).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).Take(300).ToList();
            return new DevAgentToolResult(true, files.Count == 0 ? "(no files matched)" : string.Join("\n", files),
                $"{files.Count} 个文件");
        }
        catch (Exception ex) { return DevAgentToolResult.Error(ex.Message); }
    }

    private DevAgentToolResult SearchText(JsonElement args)
    {
        var query = ArgString(args, "query") ?? "";
        if (query.Length == 0) return DevAgentToolResult.Error("search_text 需要 query");
        var useRegex = ArgBool(args, "regex", false);
        var caseSensitive = ArgBool(args, "caseSensitive", false);
        var glob = ArgString(args, "glob");
        Regex regex;
        try
        {
            var pattern = useRegex ? query : Regex.Escape(query);
            regex = new Regex(pattern, caseSensitive ? RegexOptions.None : RegexOptions.IgnoreCase);
        }
        catch (Exception ex) { return DevAgentToolResult.Error("正则表达式无效：" + ex.Message); }

        var matches = new List<string>();
        foreach (var file in EnumerateFiles(glob))
        {
            if (!LooksText(file)) continue;
            try
            {
                var lines = File.ReadLines(file).Take(5000).ToList();
                for (var i = 0; i < lines.Count; i++)
                {
                    if (!regex.IsMatch(lines[i])) continue;
                    matches.Add($"{Relative(file)}:{i + 1}: {lines[i].Trim()}");
                    if (matches.Count >= 120) break;
                }
            }
            catch { /* unreadable or concurrently modified file */ }
            if (matches.Count >= 120) break;
        }
        return new DevAgentToolResult(true, matches.Count == 0 ? "(no matches)" : string.Join("\n", matches),
            $"{matches.Count} 处匹配");
    }

    private DevAgentToolResult ReadFile(JsonElement args)
    {
        var full = ResolvePath(ArgString(args, "path"), false, out var error);
        if (full is null) return DevAgentToolResult.Error(error);
        if (!File.Exists(full)) return DevAgentToolResult.Error("文件不存在");
        try
        {
            var info = new FileInfo(full);
            if (info.Length > 2_000_000) return DevAgentToolResult.Error("文件过大（超过 2MB），请使用 search_text 定位");
            var lines = File.ReadAllLines(full);
            if (lines.Length == 0) return new DevAgentToolResult(true, $"(empty file, {Relative(full)})");
            var offset = Math.Clamp(ArgInt(args, "offset", 1), 1, Math.Max(1, lines.Length));
            var limit = Math.Clamp(ArgInt(args, "limit", 200), 1, 300);
            var slice = lines.Skip(offset - 1).Take(limit).ToList();
            var sb = new StringBuilder();
            for (var i = 0; i < slice.Count; i++) sb.AppendLine($"{offset + i,5}: {slice[i]}");
            if (offset - 1 + slice.Count < lines.Length)
                sb.AppendLine($"... ({lines.Length - (offset - 1 + slice.Count)} more lines; use offset)");
            return new DevAgentToolResult(true, sb.ToString().TrimEnd(), $"{Relative(full)}:{offset}");
        }
        catch (Exception ex) { return DevAgentToolResult.Error(ex.Message); }
    }

    private static bool LooksText(string path)
    {
        var ext = Path.GetExtension(path);
        if (TextExtensions.Contains(ext) || TextExtensions.Contains(Path.GetFileName(path))) return true;
        if (ext.Length > 0 && ext is not (".txt")) return false;
        return true;
    }

    // ---------------------------------------------------------------- write tools

    private bool Confirm(string tool, string description) => _approve(tool, description);

    private DevAgentToolResult WriteFile(JsonElement args)
    {
        if (_readOnly) return DevAgentToolResult.Error("当前为只读模式（--read-only），禁止写入文件");
        var full = ResolvePath(ArgString(args, "path"), true, out var error);
        if (full is null) return DevAgentToolResult.Error(error);
        var content = ArgString(args, "content") ?? "";
        if (content.Length > 1_000_000) return DevAgentToolResult.Error("内容过长（最多 1MB）");
        var relative = Relative(full);
        var existed = File.Exists(full);
        if (!Confirm("write_file", $"{(existed ? "覆盖" : "创建")}文件 {relative}（{Encoding.UTF8.GetByteCount(content)} bytes）"))
            return DevAgentToolResult.Error("用户未批准写入 " + relative);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content, new UTF8Encoding(false));
            RecordChange(relative);
            return new DevAgentToolResult(true, $"{(existed ? "已覆盖" : "已创建")} {relative}（{Encoding.UTF8.GetByteCount(content)} bytes）",
                (existed ? "更新 " : "新建 ") + relative);
        }
        catch (Exception ex) { return DevAgentToolResult.Error(ex.Message); }
    }

    private DevAgentToolResult ReplaceText(JsonElement args)
    {
        if (_readOnly) return DevAgentToolResult.Error("当前为只读模式（--read-only），禁止修改文件");
        var full = ResolvePath(ArgString(args, "path"), true, out var error);
        if (full is null) return DevAgentToolResult.Error(error);
        if (!File.Exists(full)) return DevAgentToolResult.Error("文件不存在");
        var oldText = ArgString(args, "oldText") ?? "";
        var newText = ArgString(args, "newText") ?? "";
        if (oldText.Length == 0) return DevAgentToolResult.Error("oldText 不能为空");
        var all = ArgBool(args, "all", false);
        string original;
        try { original = File.ReadAllText(full); }
        catch (Exception ex) { return DevAgentToolResult.Error(ex.Message); }
        if (all)
        {
            var count = Regex.Matches(original, Regex.Escape(oldText)).Count;
            if (count == 0) return DevAgentToolResult.Error("oldText 在文件中不存在");
            if (!Confirm("replace_text", $"替换 {Relative(full)} 中全部 {count} 处文本"))
                return DevAgentToolResult.Error("用户未批准修改");
            var updated = original.Replace(oldText, newText, StringComparison.Ordinal);
            File.WriteAllText(full, updated, new UTF8Encoding(false));
            RecordChange(Relative(full));
            return new DevAgentToolResult(true, $"已替换 {count} 处：{Relative(full)}", $"替换 {count} 处");
        }
        var first = original.IndexOf(oldText, StringComparison.Ordinal);
        if (first < 0) return DevAgentToolResult.Error("oldText 在文件中不存在");
        if (original.IndexOf(oldText, first + oldText.Length, StringComparison.Ordinal) >= 0)
            return DevAgentToolResult.Error("oldText 匹配到多处；请提供更多上下文或设置 all=true");
        if (!Confirm("replace_text", $"修改文件 {Relative(full)}（替换 {oldText.Length} 字符为 {newText.Length} 字符）"))
            return DevAgentToolResult.Error("用户未批准修改");
        var next = original[..first] + newText + original[(first + oldText.Length)..];
        File.WriteAllText(full, next, new UTF8Encoding(false));
        RecordChange(Relative(full));
        return new DevAgentToolResult(true, $"已修改 {Relative(full)}", "修改 " + Relative(full));
    }

    private void RecordChange(string relative)
    {
        if (!ChangedFiles.Contains(relative, StringComparer.OrdinalIgnoreCase)) ChangedFiles.Add(relative);
    }

    // ---------------------------------------------------------------- command tool

    private async Task<DevAgentToolResult> RunCommandAsync(JsonElement args, CancellationToken token)
    {
        var command = (ArgString(args, "command") ?? "").Trim();
        var validation = CommandGuard.Validate(command, _readOnly);
        if (validation is not null) return DevAgentToolResult.Error(validation);
        var timeout = Math.Clamp(ArgInt(args, "timeoutSeconds", 180), 1, 600);
        if (!Confirm("run_command", $"在仓库根目录运行：{command}（超时 {timeout}s）"))
            return DevAgentToolResult.Error("用户未批准运行命令");

        var tokens = CommandGuard.SplitTokens(command);
        var psi = new ProcessStartInfo
        {
            FileName = tokens[0],
            WorkingDirectory = Root,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        // Execute through the resolved executable directly (no shell): validate first token and pass args safely.
        if (OperatingSystem.IsWindows() && Path.GetFileNameWithoutExtension(tokens[0]).ToLowerInvariant() is "yarn" or "npm" or "node")
        {
            // yarn/npm are .cmd shims on Windows and need cmd.exe; arguments were validated and contain no shell metacharacters.
            psi.FileName = "cmd.exe";
            psi.Arguments = "/d /s /c \"" + command + "\"";
        }
        else
        {
            foreach (var arg in tokens.Skip(1)) psi.ArgumentList.Add(arg);
        }
        psi.StandardOutputEncoding = new UTF8Encoding(false);
        psi.StandardErrorEncoding = new UTF8Encoding(false);
        try
        {
            using var process = new Process { StartInfo = psi };
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            process.OutputDataReceived += (_, e) => { if (e.Data is not null && stdout.Length < 60_000) stdout.AppendLine(e.Data); };
            process.ErrorDataReceived += (_, e) => { if (e.Data is not null && stderr.Length < 30_000) stderr.AppendLine(e.Data); };
            process.Start();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(token);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(timeout));
            try
            {
                await process.WaitForExitAsync(timeoutCts.Token);
            }
            catch (OperationCanceledException)
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { /* best effort */ }
                if (token.IsCancellationRequested) throw;
                return new DevAgentToolResult(false, $"ERROR: 命令超时（{timeout}s），已终止", "超时");
            }
            var output = new StringBuilder();
            output.AppendLine($"exit={process.ExitCode}");
            if (stdout.Length > 0) output.AppendLine(stdout.ToString().TrimEnd());
            if (stderr.Length > 0) output.AppendLine("[stderr]\n" + stderr.ToString().TrimEnd());
            var text = output.ToString().TrimEnd();
            if (text.Length > 30_000) text = text[..30_000] + "\n… (output truncated)";
            return new DevAgentToolResult(process.ExitCode == 0, text,
                $"exit={process.ExitCode} · {Shorten(command, 70)}");
        }
        catch (Exception ex)
        {
            return DevAgentToolResult.Error(ex.Message);
        }
    }

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..max] + "…";

    private static bool TryArg(JsonElement args, string name, out JsonElement value)
    {
        if (args.ValueKind == JsonValueKind.Object)
            foreach (var property in args.EnumerateObject())
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
        value = default;
        return false;
    }

    private static string? ArgString(JsonElement args, string name)
    {
        if (!TryArg(args, name, out var value)) return null;
        return value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null
        };
    }

    private static int ArgInt(JsonElement args, string name, int fallback)
    {
        if (!TryArg(args, name, out var value)) return fallback;
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)) return number;
        return int.TryParse(value.GetString(), out var parsed) ? parsed : fallback;
    }

    private static bool ArgBool(JsonElement args, string name, bool fallback)
    {
        if (!TryArg(args, name, out var value)) return fallback;
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String => bool.TryParse(value.GetString(), out var parsed) ? parsed : fallback,
            _ => fallback
        };
    }
}
