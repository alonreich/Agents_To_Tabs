using System.Text.Json.Serialization;
using AgentsToTabs.Core.Providers;

namespace AgentsToTabs.Core.Model;

public enum AccountKind { Subscription, ApiKey, ExistingLogin }
public enum PermissionMode { Restricted, Project, Turbo }
public enum Priority { Critical = 0, Normal = 1, Low = 2 }
public enum MissionStatus { Open, Completed, Transferred, Archived, HandedOver }
public enum RunState { Opening, Ready, Busy, AwaitingInput, Stopping, Stopped, Failed, Unknown }
public enum ViewRole { Controller, Mirror, Disconnected, Hidden }

public static class HoldKinds
{
    public const string UsageFiveHour = "usage-5h";
    public const string UsageWeekly = "usage-week";
    public const string UsageExhausted = "usage-exhausted";
    public const string Ownership = "ownership";
    public const string Conflict = "conflict";
    public const string Dependency = "dependency";
    public const string Review = "review";
    public const string ManualPause = "manual-pause";
    public const string Billing = "billing";
    public const string Permissions = "permissions";
    public const string Restart = "restart";
    public const string StopEdit = "stop-edit";
    public const string DeliveryUncertain = "delivery-uncertain";
    public const string Transfer = "transfer";
    public const string ProviderRefused = "provider-refused";

    public static readonly string[] DisplayOrder =
    [
        DeliveryUncertain, Ownership, Transfer, Billing, ProviderRefused, UsageExhausted, UsageWeekly, UsageFiveHour,
        StopEdit, Review, Conflict, Dependency, Permissions, Restart, ManualPause
    ];

    public static string Describe(string hold) => hold switch
    {
        UsageFiveHour => "Paused at the five-hour usage threshold",
        UsageWeekly => "Paused at the weekly usage threshold",
        UsageExhausted => "Usage limit reached · waiting for reset",
        Ownership => "Project owned by another account",
        Conflict => "Waiting on a file conflict",
        Dependency => "Waiting for another tab",
        Review => "Needs your review before delivery",
        ManualPause => "Paused by you",
        Billing => "Billing identity needs confirmation",
        Permissions => "Permission mode needs confirmation",
        Restart => "Held after restart · nothing was sent",
        StopEdit => "Queue paused after Stop & Edit",
        DeliveryUncertain => "Check delivery of the last prompt",
        Transfer => "Ownership transfer in progress",
        ProviderRefused => "Paused: the provider refused requests for this account",
        _ => hold,
    };
}

public sealed class Account
{
    public string Id { get; set; } = Ids.New("acc");
    public string Alias { get; set; } = "Personal";
    public ProviderId Provider { get; set; } = ProviderId.ClaudeCode;
    public AccountKind Kind { get; set; }
    public string Color { get; set; } = "#6366f1";
    public string Icon { get; set; } = "spark";
    public string? ConfigDir { get; set; }
    public string? ProtectedApiKey { get; set; }
    public string? VerifiedPrincipal { get; set; }
    public DateTimeOffset? IdentityChangedAt { get; set; }
    public string? ConfirmedPrincipal { get; set; }
    public string? PreviousEmail { get; set; }
    public long IdentityRevision { get; set; }
    public string? Email { get; set; }
    public string? BillingKind { get; set; }
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastVerified { get; set; }
    public PermissionMode DefaultMode { get; set; } = PermissionMode.Project;
}

public sealed class Grant
{
    public string Id { get; set; } = Ids.New("grt");
    public string Kind { get; set; } = "folder";
    public string Target { get; set; } = "";
    public bool Write { get; set; }
    public string Scope { get; set; } = "session";
    public string? Direction { get; set; }
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? Expires { get; set; }
    public List<string> RunIds { get; set; } = [];
    public string? UsedBy { get; set; }
    public string? UsedRunId { get; set; }
}

public sealed class Project
{
    public string Id { get; set; } = Ids.New("prj");
    public string Path { get; set; } = "";
    public string CanonicalKey { get; set; } = "";
    public string? FolderIdentity { get; set; }
    public string? OwnerAccountId { get; set; }
    public long OwnerGeneration { get; set; }
    public string TransferState { get; set; } = "None";
    public string? ExternalOwnerNote { get; set; }
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastUsed { get; set; } = DateTimeOffset.UtcNow;
    public bool Pinned { get; set; }
    public List<Grant> Grants { get; set; } = [];
    public bool MonitoringEnabled { get; set; } = true;
}

public sealed class DependencyLink
{
    public string OnMissionId { get; set; } = "";
    public string Condition { get; set; } = "complete";
    public string? ArtifactPath { get; set; }
    public string? ArtifactHash { get; set; }
    public string? ArtifactBaseline { get; set; }
    public long ConditionRevision { get; set; }
    public bool Satisfied { get; set; }
    public string? Reason { get; set; }
}

public sealed class Mission
{
    public string Id { get; set; } = Ids.New("msn");
    public string AccountId { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public ProviderId Provider { get; set; } = ProviderId.ClaudeCode;
    public string ConversationId { get; set; } = Guid.NewGuid().ToString();
    public string Title { get; set; } = "New session";
    public bool TitleManual { get; set; }
    public string UserNote { get; set; } = "";
    public double NoteMemoSeconds { get; set; }
    public DateTimeOffset? NoteMemoAt { get; set; }
    public string Activity { get; set; } = "";
    public MissionStatus Status { get; set; } = MissionStatus.Open;
    public Priority Priority { get; set; } = Priority.Normal;
    public PermissionMode Mode { get; set; } = PermissionMode.Project;
    public string? Model { get; set; }
    public string? ClaudeTitle { get; set; }
    public string? TurboRunId { get; set; }
    public bool TurboLaunchApproved { get; set; }
    public string? ForkFromConversationId { get; set; }
    public HandoverNotes Notes { get; set; } = new();
    public DateTimeOffset? LastRunEndedAt { get; set; }
    public List<DependencyLink> DependsOn { get; set; } = [];
    public SortedSet<string> Holds { get; set; } = [];
    public string? StopEditDraftId { get; set; }
    public string? StopEditQueueId { get; set; }
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset LastActive { get; set; } = DateTimeOffset.UtcNow;
    public int TabNumber { get; set; }
    public string DisplayName() { var t = (Title ?? "").Trim(); if (t.Length == 0) t = "New session"; return t.Length > 48 ? t[..47] + "…" : t; }
    public bool Pinned { get; set; }
    public bool External { get; set; }
    public string? ExternalTranscript { get; set; }
    public DateTimeOffset? ExternalClosedConfirmedAt { get; set; }
    public bool Started { get; set; }
    public bool AutoResumeOnReset { get; set; } = true;
    public string? LastRunState { get; set; }
    public bool Interrupted { get; set; }
    public string? InterruptedNote { get; set; }
    public long PeerRevisionDelivered { get; set; }
    public string? CompletedOverrideNote { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public long CompletionRevision { get; set; }
    public List<string> KnownFiles { get; set; } = [];
    public List<string> PromptKeywords { get; set; } = [];
    public string? HandoverSectionHash { get; set; }
    public string? StartCommit { get; set; }
    public string? WorktreeOf { get; set; }
    public string? WorktreeBranch { get; set; }
    public string? TransferredFromMissionId { get; set; }
    public string? ReceiveText { get; set; }
}

public enum QueueState
{
    Draft, Approved, Reserved, DispatchAttempted, Submitted, Processing,
    Finished, Failed, Interrupted, Canceled, Blocked, DeliveryUncertain, ResultUnknown
}

public sealed class QueueItem
{
    public string Id { get; set; } = Ids.New("op");
    public string MissionId { get; set; } = "";
    public string? HookPromptId { get; set; }
    public int Revision { get; set; } = 1;
    public string ProtectedText { get; set; } = "";
    public QueueState State { get; set; } = QueueState.Approved;
    public double Order { get; set; }
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? DispatchAttemptAt { get; set; }
    public DateTimeOffset? SubmittedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public string? Outcome { get; set; }
    public string? SupersedesId { get; set; }
    public bool Priority { get; set; }
    public string? RunId { get; set; }
    public string? TextHash { get; set; }
    public string? Origin { get; set; }
    public string? DraftId { get; set; }
    public long PeerRevision { get; set; }
    public List<string>? Attachments { get; set; }
}

public sealed class Draft
{
    public string Id { get; set; } = Ids.New("drf");
    public string MissionId { get; set; } = "";
    public string AccountId { get; set; } = "";
    public string ProtectedText { get; set; } = "";
    public long Revision { get; set; }
    public long SavedRevision { get; set; }
    public string ProtectedSavedText { get; set; } = "";
    public int Caret { get; set; }
    public int SelectionEnd { get; set; }
    public double Scroll { get; set; }
    public string? ExternalPath { get; set; }
    public string? ExternalBaseHash { get; set; }
    public string? ProtectedExternalBase { get; set; }
    public string ExternalState { get; set; } = "none";
    public string? ProtectedConflictMine { get; set; }
    public string? ProtectedConflictTheirs { get; set; }
    public bool BackedUpUnsaved { get; set; }
    public DateTimeOffset Updated { get; set; } = DateTimeOffset.UtcNow;
    public string Kind { get; set; } = "main";
    public string? Label { get; set; }
}

public sealed class Notice
{
    public string Id { get; set; } = Ids.New("ntc");
    public string AccountId { get; set; } = "";
    public string? MissionId { get; set; }
    public string Kind { get; set; } = "info";
    public string Headline { get; set; } = "";
    public string Sentence { get; set; } = "";
    public string? ActionLabel { get; set; }
    public string? Action { get; set; }
    public string? Detail { get; set; }
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public bool Read { get; set; }
    public bool Resolved { get; set; }
    public string? GroupKey { get; set; }
    public int Count { get; set; } = 1;
    public bool Actionable { get; set; }
}

public sealed class Card
{
    public string Id { get; set; } = Ids.New("crd");
    public string AccountId { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string FromMissionId { get; set; } = "";
    public string ToMissionId { get; set; } = "";
    public string Type { get; set; } = "question";
    public string Text { get; set; } = "";
    public string State { get; set; } = "proposed";
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public string? StaleReason { get; set; }
    public string? DeliveredDraftId { get; set; }
}

public sealed class UsageObservation
{
    public long IdentityRevision { get; set; }
    public string AccountId { get; set; } = "";
    public DateTimeOffset ObservedAt { get; set; }
    public string Source { get; set; } = "statusline";
    public double? FiveHourPct { get; set; }
    public DateTimeOffset? FiveHourReset { get; set; }
    public double? WeeklyPct { get; set; }
    public DateTimeOffset? WeeklyReset { get; set; }
    public DateTimeOffset? FiveHourSeenAt { get; set; }
    public DateTimeOffset? WeeklySeenAt { get; set; }
    public double? ContextPct { get; set; }
    public double? CostUsd { get; set; }
    public double? SpendPct { get; set; }
    public bool ProviderRefused { get; set; }
    public string? SessionId { get; set; }
}

public sealed class WorkspaceView
{
    public string ViewId { get; set; } = Ids.New("view");
    public string MissionId { get; set; } = "";
    public ViewRole Role { get; set; } = ViewRole.Controller;
    public double EditorHeight { get; set; } = 180;
    public bool ChangesOpen { get; set; }
    public double ChangesWidth { get; set; } = 340;
    public string Focus { get; set; } = "editor";
}

public sealed class AccountWorkspace
{
    public string AccountId { get; set; } = "";
    public List<WorkspaceView> Tabs { get; set; } = [];
    public string? ActiveViewId { get; set; }
    public List<WorkspaceView> ClosedStack { get; set; } = [];
    public int NextTabNumber { get; set; } = 1;
}

public sealed class AppSettings
{
    public bool StartWithWindows { get; set; }
    public bool NeverStartAutomatically { get; set; }
    public bool StartMinimized { get; set; }
    public bool RestoreTabs { get; set; } = true;
    public bool AutoResumeAfterRestart { get; set; }
    public bool ResumeAfterWindowsRestart { get; set; } = true;
    public bool CloseToTray { get; set; } = true;
    public PermissionMode DefaultMode { get; set; } = PermissionMode.Project;
    public double FiveHourThreshold { get; set; } = 95;
    public double FiveHourMinRemainingHours { get; set; } = 2;
    public double WeeklyThreshold { get; set; } = 98;
    public bool EarlyHint90 { get; set; } = true;
    public bool UsageDecisionsEnabled { get; set; } = true;
    public long StorageBudgetBytes { get; set; } = 2L * 1024 * 1024 * 1024;
    public int RetentionHours { get; set; } = 168;
    public bool AdaptiveLowSpace { get; set; } = true;
    public long LowSpaceReserveBytes { get; set; } = 5L * 1024 * 1024 * 1024;
    public int IdleNavigateSeconds { get; set; } = 0;
    public int StaggerSeconds { get; set; } = 3;
    public int MaxConcurrentStarts { get; set; } = 3;
    public double DraftCheckpointSeconds { get; set; } = 1.5;
    public string? NotepadPlusPlusPath { get; set; }
    public string? ClaudePath { get; set; }
    public string? CodexPath { get; set; }
    public bool ExternalDiscovery { get; set; } = true;
    public List<string> HiddenSessionIds { get; set; } = [];
    public string Theme { get; set; } = "system";
    public bool AmberWorkspace { get; set; }
    public string NoteKind { get; set; } = "audio";
    public bool SimpleMode { get; set; } = true;
    public bool CtrlEnterToSend { get; set; }
    public bool WordWrap { get; set; } = true;
    public double EditorFontSize { get; set; } = 14;
    public bool ReducedMotion { get; set; }
    public bool LearnPhrases { get; set; } = true;
    public bool WindowsNotifications { get; set; } = true;
    public bool OfferOwnCopy { get; set; } = true;
    public bool GrammarCheck { get; set; } = true;
    public bool AutoCorrect { get; set; } = true;
    public string SpellingDialect { get; set; } = "american";
    public string ReviseWith { get; set; } = "auto";
    public List<string> SpellingWords { get; set; } = [];
    public List<string> IgnoredIssues { get; set; } = [];
    public List<string> DisabledGrammarRules { get; set; } = [];
    public bool OnboardingComplete { get; set; }
    public bool TurboRiskAccepted { get; set; }
    public bool CheckUpdates { get; set; } = true;
    public Dictionary<string, string> SkippedVersions { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public long MaxCaptureFileBytes { get; set; } = 2 * 1024 * 1024;
    public int MaxBaselineFiles { get; set; } = 20000;
    public List<string> ExcludePatterns { get; set; } =
    [
        ".git", "node_modules", "bin", "obj", "dist", "build", "out", ".vs", ".idea", "__pycache__",
        ".venv", "venv", "target", ".next", ".cache", "coverage", "packages"
    ];
}

public sealed class ChangeRecord
{
    public long Id { get; set; }
    public string ProjectId { get; set; } = "";
    public string AccountId { get; set; } = "";
    public long OwnerGeneration { get; set; }
    public DateTimeOffset At { get; set; }
    public string Path { get; set; } = "";
    public string? OldPath { get; set; }
    public string? OldHash { get; set; }
    public string? NewHash { get; set; }
    public long Size { get; set; }
    public string Kind { get; set; } = "modify";
    public string Attribution { get; set; } = "unknown";
    public string? MissionId { get; set; }
    public string? RunId { get; set; }
    public string? PromptId { get; set; }
    public string? Evidence { get; set; }
    public int Added { get; set; }
    public int Removed { get; set; }
    public bool Reviewed { get; set; }
    public string? Note { get; set; }
}

public static class Ids
{
    public static string New(string prefix) => $"{prefix}_{Guid.NewGuid():N}"[..(prefix.Length + 17)];
}

public sealed class HandoverNotes
{
    public string ExpectedOutcome { get; set; } = "";
    public List<string> CompletionCriteria { get; set; } = [];
    public List<string> Decisions { get; set; } = [];
    public List<string> NextSteps { get; set; } = [];
}
