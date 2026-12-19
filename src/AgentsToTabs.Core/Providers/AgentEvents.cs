using System.Text.Json;

namespace AgentsToTabs.Core.Providers;

public enum TurnOutcome { Finished, Failed, Interrupted }

public abstract record AgentEvent(JsonElement Raw);

public sealed record SessionInitialized(JsonElement Raw, string? SessionId, string? Model, string? Cwd) : AgentEvent(Raw);

public sealed record AssistantText(JsonElement Raw, string? MessageId, string Text, bool Partial) : AgentEvent(Raw);

public sealed record ToolStarted(JsonElement Raw, string ToolUseId, string Name, JsonElement Input) : AgentEvent(Raw);

public sealed record ToolFinished(JsonElement Raw, string ToolUseId, bool IsError) : AgentEvent(Raw);

public sealed record ApprovalRequested(JsonElement Raw, string RequestId, string Tool, JsonElement Input) : AgentEvent(Raw);

public sealed record ApprovalCancelled(JsonElement Raw, string? RequestId) : AgentEvent(Raw);

public sealed record TurnEnded(JsonElement Raw, TurnOutcome Outcome, string? Error, double? CostUsd) : AgentEvent(Raw);

public sealed record UsageObserved(JsonElement Raw, JsonElement Info) : AgentEvent(Raw);

public sealed record PromptSuggested(JsonElement Raw, string Text) : AgentEvent(Raw);

public sealed record UnsupportedRequest(JsonElement Raw, string RequestId, string? Kind) : AgentEvent(Raw);

public sealed record OtherEvent(JsonElement Raw, string? Kind) : AgentEvent(Raw);
