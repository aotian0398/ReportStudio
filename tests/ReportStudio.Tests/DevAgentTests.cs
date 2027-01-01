using System.Text.Json;
using ReportStudio.Agent;
using ReportStudio.DevAgent;
using Xunit;

namespace ReportStudio.Tests;

/// <summary>Standalone repository engineering agent: sandbox, command guard, loop and CLI.</summary>
public class DevAgentTests : IDisposable
{
    private readonly string _root;

    public DevAgentTests()
    {
        _root = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests", "devagent-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(_root, "src"));
        File.WriteAllText(Path.Combine(_root, "src", "sample.cs"), "line 1\nline 2\nline 3\n");
        File.WriteAllText(Path.Combine(_root, "README.md"), "# Demo\nhello world\n");
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* best effort */ }
    }

    private sealed class QueueClient : IChatCompletionClient
    {
        private readonly Queue<AgentCompletion> _responses;
        public QueueClient(params AgentCompletion[] responses) => _responses = new Queue<AgentCompletion>(responses);
        public string Model => "fake-model";
        public Task<AgentCompletion> CompleteAsync(IReadOnlyList<AgentChatMessage> messages,
            IReadOnlyList<AgentToolSpec> tools, CancellationToken cancellationToken = default, string? sessionId = null) =>
            Task.FromResult(_responses.Dequeue());
    }

    private static async Task<DevAgentToolResult> RunTool(WorkspaceTools workspace, string name, string json)
    {
        using var document = JsonDocument.Parse(json);
        var tool = workspace.CreateTools().Single(item => item.Name == name);
        return await tool.Execute(document.RootElement, CancellationToken.None);
    }

    [Fact]
    public void Command_guard_allows_expected_commands_and_blocks_dangerous_ones()
    {
        Assert.Null(CommandGuard.Validate("dotnet build ReportStudio.slnx -c Release --nologo -v q", false));
        Assert.Null(CommandGuard.Validate("yarn lint", false));
        Assert.Null(CommandGuard.Validate("git diff --stat", false));
        Assert.Null(CommandGuard.Validate("npm run test", false));
        Assert.Null(CommandGuard.Validate("node tools/script.js", false));

        Assert.NotNull(CommandGuard.Validate("git push origin main", false));
        Assert.NotNull(CommandGuard.Validate("git reset --hard", false));
        Assert.NotNull(CommandGuard.Validate("dotnet nuget push package.nupkg", false));
        Assert.NotNull(CommandGuard.Validate("yarn publish", false));
        Assert.NotNull(CommandGuard.Validate("npm run deploy", false));
        Assert.NotNull(CommandGuard.Validate("node -e process.exit(1)", false));
        Assert.NotNull(CommandGuard.Validate("dotnet build & del README.md", false));
        Assert.NotNull(CommandGuard.Validate("dotnet build > out.txt", false));
        Assert.NotNull(CommandGuard.Validate("powershell -Command Remove-Item x", false));
        Assert.NotNull(CommandGuard.Validate("dotnet test", readOnly: true));
    }

    [Fact]
    public async Task Workspace_tools_enforce_sandbox_and_approval_and_edit_files()
    {
        var approvals = new List<string>();
        var workspace = new WorkspaceTools(_root, readOnly: false, autoApprove: false,
            approve: (tool, description) => { approvals.Add(tool + ":" + description); return true; });

        Assert.Null(workspace.ResolvePath("../outside.txt", false, out _));
        Assert.Null(workspace.ResolvePath(Path.Combine(Path.GetTempPath(), "outside.txt"), true, out _));
        Assert.NotNull(workspace.ResolvePath("src/new.cs", true, out _));

        var read = await RunTool(workspace, "read_file", """{"path":"src/sample.cs","offset":2,"limit":2}""");
        Assert.True(read.Ok);
        Assert.Contains("2: line 2", read.Content);
        Assert.Contains("3: line 3", read.Content);
        Assert.DoesNotContain("line 1", read.Content);

        var search = await RunTool(workspace, "search_text", """{"query":"hello"}""");
        Assert.True(search.Ok);
        Assert.Contains("README.md:2:", search.Content);

        var write = await RunTool(workspace, "write_file", """{"path":"src/new.cs","content":"alpha\nbeta\n"}""");
        Assert.True(write.Ok);
        Assert.True(File.Exists(Path.Combine(_root, "src", "new.cs")));
        Assert.Contains(approvals, item => item.StartsWith("write_file:", StringComparison.Ordinal));
        Assert.Contains("src/new.cs", workspace.ChangedFiles);

        var replace = await RunTool(workspace, "replace_text", """{"path":"src/new.cs","oldText":"beta","newText":"gamma"}""");
        Assert.True(replace.Ok);
        Assert.Equal("alpha\ngamma\n", File.ReadAllText(Path.Combine(_root, "src", "new.cs")));

        var duplicate = await RunTool(workspace, "replace_text", """{"path":"README.md","oldText":"e","newText":"E"}""");
        Assert.False(duplicate.Ok);
        Assert.Contains("多处", duplicate.Content);

        var blocked = await RunTool(workspace, "write_file", """{"path":"../outside.txt","content":"x"}""");
        Assert.False(blocked.Ok);
        Assert.Contains("超出", blocked.Content);

        var readOnly = new WorkspaceTools(_root, readOnly: true, autoApprove: true);
        var denied = await RunTool(readOnly, "write_file", """{"path":"src/x.cs","content":"x"}""");
        Assert.False(denied.Ok);
        Assert.Contains("只读", denied.Content);
        var commandDenied = await RunTool(readOnly, "run_command", """{"command":"dotnet --info"}""");
        Assert.False(commandDenied.Ok);
    }

    [Fact]
    public void Workspace_tools_return_denied_write_when_approval_is_false()
    {
        var workspace = new WorkspaceTools(_root, readOnly: false, autoApprove: false, approve: (_, _) => false);
        var denied = RunTool(workspace, "write_file", """{"path":"src/denied.cs","content":"x"}""").GetAwaiter().GetResult();
        Assert.False(denied.Ok);
        Assert.False(File.Exists(Path.Combine(_root, "src", "denied.cs")));
        Assert.Contains("未批准", denied.Content);
    }

    [Fact]
    public async Task Dev_agent_loop_runs_tool_calls_and_returns_final_answer()
    {
        var workspace = new WorkspaceTools(_root, readOnly: false, autoApprove: true);
        var client = new QueueClient(
            new AgentCompletion
            {
                ToolCalls = { new AgentToolCall { Id = "c1", Name = "read_file", Arguments = """{"path":"README.md"}""" } }
            },
            new AgentCompletion { Content = "已读取 README。" });
        var loop = new DevAgentLoop(client, workspace.CreateTools(), DevAgentLoop.BuildSystemPrompt(_root, false), 4);
        var steps = new List<DevAgentStep>();
        loop.OnStep = step => steps.Add(step);

        var result = await loop.RunAsync("读取 README");

        Assert.Equal("已读取 README。", result.Reply);
        Assert.Equal(2, result.ModelCalls);
        var step = Assert.Single(result.Steps);
        Assert.Equal("read_file", step.Name);
        Assert.Equal("ok", step.Status);
        Assert.Single(steps);
        Assert.False(result.Truncated);
    }

    [Fact]
    public async Task Dev_agent_loop_reports_denied_tool_result_and_continues()
    {
        var workspace = new WorkspaceTools(_root, readOnly: false, autoApprove: false, approve: (_, _) => false);
        var client = new QueueClient(
            new AgentCompletion
            {
                ToolCalls = { new AgentToolCall { Id = "c1", Name = "write_file", Arguments = """{"path":"src/x.cs","content":"x"}""" } }
            },
            new AgentCompletion { Content = "写入被拒绝，未修改文件。" });
        var loop = new DevAgentLoop(client, workspace.CreateTools(), "system", 4);

        var result = await loop.RunAsync("写一个文件");

        var step = Assert.Single(result.Steps);
        Assert.Equal("error", step.Status);
        Assert.False(File.Exists(Path.Combine(_root, "src", "x.cs")));
        Assert.Contains("未修改", result.Reply);
    }

    [Fact]
    public async Task Dev_agent_cli_runs_with_injected_client_and_lists_tools()
    {
        var outWriter = new StringWriter();
        var errWriter = new StringWriter();
        var client = new QueueClient(new AgentCompletion { Content = "这是独立 Agent 的回答。" });

        var exit = await DevAgentApp.RunAsync(new[]
        {
            "run", "解释这个仓库", "--root", _root, "--model", "fake-model", "--read-only"
        }, outWriter, errWriter, new StringReader(""), null, client);

        Assert.Equal(0, exit);
        Assert.Contains("ReportStudio DevAgent", outWriter.ToString());
        Assert.Contains("这是独立 Agent 的回答。", outWriter.ToString());
        Assert.Contains("read-only", outWriter.ToString());
        Assert.Equal("", errWriter.ToString());

        var toolsOut = new StringWriter();
        var toolsExit = await DevAgentApp.RunAsync(new[] { "tools", "--root", _root }, toolsOut, errWriter, new StringReader(""), null, client);
        Assert.Equal(0, toolsExit);
        Assert.Contains("list_files", toolsOut.ToString());
        Assert.Contains("replace_text", toolsOut.ToString());
        Assert.Contains("run_command", toolsOut.ToString());

        var helpOut = new StringWriter();
        var helpExit = await DevAgentApp.RunAsync(new[] { "--help" }, helpOut, errWriter, new StringReader(""), null, client);
        Assert.Equal(0, helpExit);
        Assert.Contains("--read-only", helpOut.ToString());
    }
}
