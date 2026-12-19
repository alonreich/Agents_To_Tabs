using System.Text.Json;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Providers;
using Xunit;

namespace AgentsToTabs.Tests;

public class ProviderLayerTests
{
    private static readonly IAgentProvider Claude = AgentProviders.ClaudeCode;

    private static IReadOnlyList<AgentEvent> N(string json) => Claude.Normalize(JsonDocument.Parse(json).RootElement.Clone());

    [Fact]
    public void ClaudeKeepsEveryCapabilityAndCodexIsRegistered()
    {
        Assert.Equal(ProviderId.ClaudeCode, Claude.Id);
        Assert.Equal("Claude Code", Claude.DisplayName);
        Assert.Equal("Claude", Claude.AgentName);
        Assert.Same(Claude, AgentProviders.For(ProviderId.ClaudeCode));
        Assert.Equal([ProviderId.ClaudeCode, ProviderId.Codex], AgentProviders.All.Select(p => p.Id));
        Assert.Same(AgentProviders.Codex, AgentProviders.For(ProviderId.Codex));
        var caps = Claude.Capabilities;
        Assert.All(typeof(ProviderCapabilities).GetProperties().Where(p => p.PropertyType == typeof(bool)), p => Assert.True((bool)p.GetValue(caps)!, p.Name));
        Assert.Same(AgentsToTabs.Core.Claude.LaunchBuilder.SanitizedVariables, Claude.SanitizedVariables);
        Assert.Same(Claude, AgentsToTabs.Core.Coordinator.Coordinator.ProviderFor(new Mission()));
        Assert.Same(AgentProviders.Codex, AgentsToTabs.Core.Coordinator.Coordinator.ProviderFor(new Mission { Provider = ProviderId.Codex }));
    }

    [Fact]
    public void InitCancelAndUsageAreNormalized()
    {
        var init = Assert.IsType<SessionInitialized>(Assert.Single(N("""{"type":"system","subtype":"init","session_id":"s1","model":"m1","cwd":"C:\\p"}""")));
        Assert.Equal(("s1", "m1", @"C:\p"), (init.SessionId, init.Model, init.Cwd));
        Assert.IsType<OtherEvent>(Assert.Single(N("""{"type":"system","subtype":"compact_boundary"}""")));
        Assert.Equal("r9", Assert.IsType<ApprovalCancelled>(Assert.Single(N("""{"type":"control_cancel_request","request_id":"r9"}"""))).RequestId);
        var usage = Assert.IsType<UsageObserved>(Assert.Single(N("""{"type":"rate_limit_event","rate_limit_info":{"status":"allowed"}}""")));
        Assert.Equal("allowed", usage.Info.GetProperty("status").GetString());
        Assert.IsType<OtherEvent>(Assert.Single(N("""{"type":"rate_limit_event"}""")));
        Assert.Equal("Try this", Assert.IsType<PromptSuggested>(Assert.Single(N("""{"type":"prompt_suggestion","suggestion":" Try this "}"""))).Text);
    }

    [Theory]
    [InlineData("""{"type":"result","subtype":"success","is_error":false,"total_cost_usd":0.25}""", TurnOutcome.Finished, null, 0.25)]
    [InlineData("""{"type":"result","subtype":"error_max_turns","is_error":true,"result":"Too many turns"}""", TurnOutcome.Failed, "Too many turns", null)]
    [InlineData("""{"type":"result","subtype":"error_max_turns","is_error":true}""", TurnOutcome.Failed, "error_max_turns", null)]
    [InlineData("""{"type":"result","subtype":"error_during_execution","is_error":true}""", TurnOutcome.Interrupted, "error_during_execution", null)]
    [InlineData("""{"type":"result","subtype":"success","total_cost_usd":"1"}""", TurnOutcome.Finished, null, null)]
    public void ResultsBecomeTurnEnds(string json, TurnOutcome outcome, string? error, double? cost)
    {
        var end = Assert.IsType<TurnEnded>(Assert.Single(N(json)));
        Assert.Equal((outcome, error, cost), (end.Outcome, end.Error, end.CostUsd));
    }

    [Fact]
    public void AssistantUserAndDeltaLinesBecomeTextAndToolEvents()
    {
        var a = N("""{"type":"assistant","message":{"id":"msg1","content":[{"type":"text","text":"Hi"},{"type":"tool_use","id":"tu1","name":"Bash","input":{"command":"ls"}},{"type":"thinking"}]}}""");
        Assert.Equal(2, a.Count);
        var text = Assert.IsType<AssistantText>(a[0]);
        Assert.Equal(("msg1", "Hi", false), (text.MessageId, text.Text, text.Partial));
        var tool = Assert.IsType<ToolStarted>(a[1]);
        Assert.Equal(("tu1", "Bash", "ls"), (tool.ToolUseId, tool.Name, tool.Input.GetProperty("command").GetString()));
        var u = N("""{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"tu1","is_error":true},{"type":"text","text":"x"}]}}""");
        var done = Assert.IsType<ToolFinished>(Assert.Single(u));
        Assert.Equal(("tu1", true), (done.ToolUseId, done.IsError));
        Assert.IsType<OtherEvent>(Assert.Single(N("""{"type":"user","message":{"content":"plain"}}""")));
        var delta = Assert.IsType<AssistantText>(Assert.Single(N("""{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"pa"}}}""")));
        Assert.True(delta.Partial);
        Assert.IsType<OtherEvent>(Assert.Single(N("""{"type":"stream_event","event":{"type":"message_start"}}""")));
        Assert.Equal("keep_alive", Assert.IsType<OtherEvent>(Assert.Single(N("""{"type":"keep_alive"}"""))).Kind);
        Assert.Null(Assert.IsType<OtherEvent>(Assert.Single(N("[1]"))).Kind);
    }

    [Fact]
    public void OnlyToolPermissionRequestsBecomeApprovals()
    {
        var req = JsonDocument.Parse("""{"subtype":"can_use_tool","tool_name":"Write","input":{"file_path":"a.txt"}}""").RootElement;
        var ask = Assert.IsType<ApprovalRequested>(Claude.NormalizeRequest("q1", req));
        Assert.Equal(("q1", "Write", "a.txt"), (ask.RequestId, ask.Tool, ask.Input.GetProperty("file_path").GetString()));
        var bare = Assert.IsType<ApprovalRequested>(Claude.NormalizeRequest("q2", JsonDocument.Parse("""{"subtype":"can_use_tool"}""").RootElement));
        Assert.Equal(("a tool", JsonValueKind.Undefined), (bare.Tool, bare.Input.ValueKind));
        var other = Assert.IsType<UnsupportedRequest>(Claude.NormalizeRequest("q3", JsonDocument.Parse("""{"subtype":"mcp_message"}""").RootElement));
        Assert.Equal(("q3", "mcp_message"), (other.RequestId, other.Kind));
    }
}
