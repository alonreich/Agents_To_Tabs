using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Terminal;

namespace AgentsToTabs.Core.Coordinator;

/// <summary>A live, supervised Claude Code process for one managed conversation.</summary>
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
    public TerminalWorker? Worker { get; set; }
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
    public bool StopRequested { get; set; }
    public DateTimeOffset? StopRequestedAt { get; set; }
    public bool Retiring { get; set; }
    public string? IdentityProblem { get; set; }
    public bool SettingsPathCleaned { get; set; }
    public string? SettingsPath { get; set; }
    public List<string> TouchedFiles { get; } = [];
    public bool Busy => State is RunState.Busy or RunState.Stopping;
    public bool Live => State is not (RunState.Stopped or RunState.Failed);
}

/// <summary>Recent write evidence used to attribute observed file changes.</summary>
public sealed record WriteEvidence(string ProjectId, string RunId, string MissionId, string? PromptId, string FullPath, DateTimeOffset At, string Tool, bool Completed);

public sealed record FileReservation(string ProjectId, string FullPath, string MissionId, string RunId, DateTimeOffset Expires);
