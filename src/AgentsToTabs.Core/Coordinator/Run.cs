using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Providers;
using AgentsToTabs.Core.Terminal;

namespace AgentsToTabs.Core.Coordinator;

public sealed class Run
{
    public required string RunId { get; init; }
    public required string MissionId { get; init; }
    public required string AccountId { get; init; }
    public required string ProjectId { get; init; }
    public required string Nonce { get; set; }
    public required PermissionMode Mode { get; init; }
    public required ControlLease Lease { get; init; }
    public required long OwnerGeneration { get; init; }
    public IAgentProvider Provider { get; init; } = AgentProviders.ClaudeCode;
    public ITerminal? Worker { get; set; }
    public RunState State { get; set; } = RunState.Opening;
    public DateTimeOffset StartedAt { get; } = DateTimeOffset.UtcNow;
    public DateTimeOffset StateSince { get; set; } = DateTimeOffset.UtcNow;
    public string? OutstandingOpId { get; set; }
    public string? ActivePromptId { get; set; }
    public string? ObservedSessionId { get; set; }
    public string? ObservedCwd { get; set; }
    public string? PendingQuestion { get; set; }
    public string? LastTool { get; set; }
    public string? LastFile { get; set; }
    public DateTimeOffset LastEventAt { get; set; } = DateTimeOffset.UtcNow;
    public List<(string Path, string Scope, string Reason)> Instructions { get; } = [];
    public bool HooksObserved { get; set; }
    public bool StatusObserved { get; set; }
    public bool IdentityVerified { get; set; }
    public bool ProtectionVerified { get; set; }
    public bool StopUnconfirmed { get; set; }
    public Lock InputLock { get; } = new();
    public int ActionCounter { get; set; }
    public bool StopRequested { get; set; }
    public DateTimeOffset? StopRequestedAt { get; set; }
    public DateTimeOffset? StillStoppingAnnounced { get; set; }
    public bool Retiring { get; set; }
    public string? IdentityProblem { get; set; }
    public string? SettingsPath { get; set; }
    public List<string> TouchedFiles { get; } = [];
    public PendingAsk? PendingAsk { get; set; }
    public string? Model { get; set; }
    public int ResultsSeen { get; set; }
    public int TurnEndsSeen { get; set; }
    public bool Busy => State is RunState.Busy or RunState.Stopping;
    public bool Live => State is not (RunState.Stopped or RunState.Failed);
}

public sealed record WriteEvidence(string ProjectId, string RunId, string MissionId, string? PromptId, string FullPath, DateTimeOffset At, string Tool, bool Completed, string? AfterHash = null, DateTimeOffset? Started = null);

public sealed record FileReservation(string ProjectId, string FullPath, string MissionId, string RunId, DateTimeOffset Expires, string? ToolUseId = null, bool Uncertain = false, DateTimeOffset? Started = null);
