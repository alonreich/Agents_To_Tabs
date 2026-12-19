using System.Text.Json;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Terminal;

namespace AgentsToTabs.Core.Providers;

public sealed class ClaudeCodeProvider : IAgentProvider
{
    public ProviderId Id => ProviderId.ClaudeCode;
    public string DisplayName => "Claude Code";
    public string AgentName => "Claude";

    public ProviderCapabilities Capabilities { get; } = new()
    {
        PromptSuggestions = true, SlashCommandsList = true, ModelList = true, SessionScopedAllow = true, AskUserQuestion = true,
        StatusLine = true, InstructionsEvidence = true, ExactFileAttribution = true, ProjectModeEnforced = true, Revise = true,
        Images = true, UsageWindows = true, Resume = true, ExternalDiscovery = true, Turbo = true,
    };

    public IReadOnlyList<string> SanitizedVariables => LaunchBuilder.SanitizedVariables;

    public LaunchSpec BuildLaunch(LaunchRequest r) =>
        LaunchBuilder.Build(r.Exe, r.HookExe, r.Account, r.ApiKey, r.Mission, r.ProjectPath, r.Resume, r.Mode, r.AddDirs, r.RunId, r.PipeName,
            r.RuntimeDir, r.ChainStatusLine);

    public ITerminal Start(string runId, LaunchSpec spec) => StreamWorker.Start(runId, spec.Exe, spec.Args, spec.Cwd, spec.Env);

    public AgentEvent NormalizeRequest(string requestId, JsonElement request) =>
        Str(request, "subtype") == "can_use_tool"
            ? new ApprovalRequested(request, requestId, Str(request, "tool_name") ?? "a tool",
                request.TryGetProperty("input", out var i) ? i : default)
            : new UnsupportedRequest(request, requestId, Str(request, "subtype"));

    public IReadOnlyList<AgentEvent> Normalize(JsonElement m)
    {
        var type = Str(m, "type");
        switch (type)
        {
            case "system" when Str(m, "subtype") == "init":
                return [new SessionInitialized(m, Str(m, "session_id"), Str(m, "model"), Str(m, "cwd"))];
            case "control_cancel_request":
                return [new ApprovalCancelled(m, Str(m, "request_id"))];
            case "rate_limit_event" when m.TryGetProperty("rate_limit_info", out var info) && info.ValueKind == JsonValueKind.Object:
                return [new UsageObserved(m, info)];
            case "result":
                return [Result(m)];
            case "prompt_suggestion":
                return [new PromptSuggested(m, (Str(m, "suggestion") ?? Str(m, "prompt") ?? Str(m, "text") ?? "").Trim())];
            case "stream_event"
                when m.TryGetProperty("event", out var ev) && ev.ValueKind == JsonValueKind.Object && Str(ev, "type") == "content_block_delta"
                && ev.TryGetProperty("delta", out var d) && d.ValueKind == JsonValueKind.Object && Str(d, "type") == "text_delta" && Str(d, "text") is { } t:
                return [new AssistantText(m, null, t, true)];
            case "assistant":
                return Blocks(m).SelectMany(b => Assistant(m, b)).DefaultIfEmpty(new OtherEvent(m, type)).ToList();
            case "user":
                return Blocks(m).SelectMany(b => User(m, b)).DefaultIfEmpty(new OtherEvent(m, type)).ToList();
            default:
                return [new OtherEvent(m, type)];
        }
    }

    private static TurnEnded Result(JsonElement m)
    {
        var error = m.TryGetProperty("is_error", out var ie) && ie.ValueKind == JsonValueKind.True;
        var outcome = Str(m, "subtype") == "error_during_execution" ? TurnOutcome.Interrupted : error ? TurnOutcome.Failed : TurnOutcome.Finished;
        var cost = m.TryGetProperty("total_cost_usd", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDouble() : (double?)null;
        return new TurnEnded(m, outcome, error ? Str(m, "result") ?? Str(m, "subtype") : null, cost);
    }

    private static IEnumerable<JsonElement> Blocks(JsonElement m) =>
        m.TryGetProperty("message", out var msg) && msg.ValueKind == JsonValueKind.Object && msg.TryGetProperty("content", out var c) && c.ValueKind == JsonValueKind.Array
            ? c.EnumerateArray().Where(b => b.ValueKind == JsonValueKind.Object)
            : [];

    private static IEnumerable<AgentEvent> Assistant(JsonElement m, JsonElement b)
    {
        var id = m.TryGetProperty("message", out var msg) ? Str(msg, "id") : null;
        if (Str(b, "type") == "text" && Str(b, "text") is { } text) yield return new AssistantText(m, id, text, false);
        else if (Str(b, "type") == "tool_use" && Str(b, "id") is { } tid)
            yield return new ToolStarted(m, tid, Str(b, "name") ?? "", b.TryGetProperty("input", out var input) ? input : default);
    }

    private static IEnumerable<AgentEvent> User(JsonElement m, JsonElement b)
    {
        if (Str(b, "type") == "tool_result" && Str(b, "tool_use_id") is { } tid)
            yield return new ToolFinished(m, tid, b.TryGetProperty("is_error", out var e) && e.ValueKind == JsonValueKind.True);
    }

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
