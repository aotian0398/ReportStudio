using System.Text.Json.Nodes;
using ReportStudio.Agent;
using Xunit;

namespace ReportStudio.Tests;

public sealed class AgentHistoryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "ReportStudio.Tests",
        "agent-history-" + Guid.NewGuid().ToString("N"));

    private static AgentTurnResult Turn(string reply) => new()
    {
        Reply = reply,
        Steps =
        {
            new AgentStep
            {
                Name = "list_definitions",
                Title = "查看工作区定义",
                Status = "ok",
                Result = JsonNode.Parse("""{"metrics":[]}""")
            }
        },
        Artifacts =
        {
            new AgentArtifact
            {
                Id = "def_1",
                Kind = "definitionDraft",
                Title = "m_draft",
                Data = new JsonObject { ["definitionKind"] = "metric" }
            }
        }
    };

    [Fact]
    public void AppendTurn_keeps_only_the_newest_turns_as_complete_pairs()
    {
        var conversation = new AgentConversation { SessionId = "ses_history" };
        for (var i = 1; i <= 4; i++)
            conversation.AppendTurn("question " + i, Turn("answer " + i), maxTurns: 2);

        Assert.Equal(4, conversation.Messages.Count);
        Assert.Equal("question 3", conversation.Messages[0].Content);
        Assert.Equal("answer 3", conversation.Messages[1].Content);
        Assert.Equal("question 4", conversation.Messages[2].Content);
        Assert.Equal("answer 4", conversation.Messages[3].Content);
        Assert.Equal(new[] { "user", "assistant", "user", "assistant" }, conversation.Messages.Select(m => m.Role));
        Assert.Equal("ses_history", conversation.SessionId);
    }

    [Fact]
    public void Trim_zero_disables_retention_and_drops_an_orphan_leading_reply()
    {
        var conversation = new AgentConversation();
        conversation.AppendTurn("q1", Turn("a1"), maxTurns: 5);
        conversation.Messages.Insert(0, new AgentConversationMessage { Role = "assistant", Content = "orphan" });

        conversation.Trim(1);
        Assert.Equal(2, conversation.Messages.Count);
        Assert.Equal("user", conversation.Messages[0].Role);

        conversation.Trim(0);
        Assert.Empty(conversation.Messages);
    }

    [Fact]
    public void Json_store_roundtrips_messages_steps_artifacts_and_deletes()
    {
        var directory = Path.Combine(_root, "agent", "history");
        var store = new JsonAgentConversationStore(directory);
        var conversation = new AgentConversation { SessionId = "ses_store" };
        conversation.AppendTurn("列出数据源", Turn("这是回答"), maxTurns: 10);

        store.Save("u_abc123", conversation);
        var loaded = store.Load("u_abc123");

        Assert.NotNull(loaded);
        Assert.Equal("ses_store", loaded!.SessionId);
        Assert.Equal("这是回答", loaded.Messages[1].Content);
        var step = Assert.Single(loaded.Messages[1].Steps!);
        Assert.Equal("list_definitions", step.Name);
        Assert.NotNull(step.Result!["metrics"]);
        var artifact = Assert.Single(loaded.Messages[1].Artifacts!);
        Assert.Equal("definitionDraft", artifact.Kind);
        Assert.Equal("metric", artifact.Data!["definitionKind"]!.GetValue<string>());
        Assert.True(File.Exists(Path.Combine(directory, "u_abc123.json")));

        store.Delete("u_abc123");
        Assert.Null(store.Load("u_abc123"));
    }

    [Fact]
    public void Json_store_rejects_unsafe_user_ids()
    {
        var store = new JsonAgentConversationStore(Path.Combine(_root, "agent", "history"));
        Assert.Throws<ArgumentException>(() => store.Save("../escape", new AgentConversation()));
    }

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch { /* temp files may still be mapped */ }
    }
}
