using System.Diagnostics;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Handover;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;

namespace AgentsToTabs.Core.Coordinator;

public sealed class TransferRecord
{
    public string Id { get; set; } = Ids.New("xfr");
    public string ProjectId { get; set; } = "";
    public string SourceAccountId { get; set; } = "";
    public string? DestAccountId { get; set; }
    public List<string> Selected { get; set; } = [];
    public List<string> LeftBehind { get; set; } = [];
    public string Stage { get; set; } = "prepared";
    public string PreviewHash { get; set; } = "";
    public string? ExpectedFileHash { get; set; }
    public long SourceGeneration { get; set; }
    public long CommittedGeneration { get; set; }
    public bool ResumeSelected { get; set; } = true;
    public bool ResumeRemainingOnReturn { get; set; }
    public Dictionary<string, string> Received { get; set; } = [];
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public string? Error { get; set; }
    public string? NewFileHash { get; set; }
    public string? BackupDir { get; set; }
    public List<string> Recovered { get; set; } = [];
}

public sealed record HandoverPlan(string Id, string ProjectId, string Text, string Hash, List<string> Warnings, bool Blocked, string? BlockReason,
    string? ExpectedFileHash, int Selected, int Waiting, int LeftBehind, List<string> BlockedDependencies, string Audience, bool Tracked)
{
    public List<SectionConflict> Conflicts { get; init; } = [];
    public Dictionary<string, string> Continuations { get; init; } = [];
    public DateTimeOffset ExpiresAt { get; init; }
}

public sealed partial class Coordinator
{
    private sealed class PlanEntry
    {
        public required HandoverPlan Plan { get; init; }
        public TransferRecord? Transfer { get; init; }
        public required List<string> MissionIds { get; init; }
        public required Dictionary<string, string> Fingerprints { get; init; }
        public required string Binding { get; init; }
        public required string? DestAccountId { get; init; }
        public Dictionary<string, string> Sections { get; init; } = [];
        public bool Committing { get; set; }
    }

    private readonly Dictionary<string, PlanEntry> _plans = new();

    public static readonly TimeSpan PlanLifetime = TimeSpan.FromMinutes(15);

    private string MissionFingerprint(Mission m) => Hash(string.Join("|", m.Status, m.AccountId, m.Title, m.LastActive.ToUnixTimeMilliseconds(), m.Notes.ExpectedOutcome,
        string.Join("\u001f", m.Notes.NextSteps), string.Join("\u001f", m.Notes.Decisions), string.Join("\u001f", m.Notes.CompletionCriteria),
        string.Join(",", m.DependsOn.Select(d => d.OnMissionId)),
        string.Join(",", Queue.Values.Where(q => q.MissionId == m.Id).OrderBy(q => q.Id, StringComparer.Ordinal).Select(q => q.Id + ":" + q.State + ":" + q.TextHash))));

    private long ProjectChangeMark(string projectId) =>
        Db.Query("SELECT COALESCE(MAX(id),0) FROM changes WHERE project_id=$p", r => r.GetInt64(0), ("$p", projectId)).FirstOrDefault();

    private string PlanBinding(Project p, string? destAccountId, string? branch, string? commit) => Hash(string.Join("|",
        p.OwnerAccountId, p.OwnerGeneration, p.FolderIdentity, p.TransferState,
        destAccountId is null ? "external" : Accounts.GetValueOrDefault(destAccountId)?.VerifiedPrincipal ?? "unverified",
        branch, commit, ProjectChangeMark(p.Id), HandoverPublisher.CurrentHash(p.Path),
        string.Join(",", Missions.Values.Where(m => m.ProjectId == p.Id && m.Status == MissionStatus.Open).Select(m => m.Id).OrderBy(x => x, StringComparer.Ordinal))));

    private string? PlanDrift(PlanEntry e, bool missions)
    {
        if (Now > e.Plan.ExpiresAt) return "The preview is older than 15 minutes.";
        if (!Projects.TryGetValue(e.Plan.ProjectId, out var p)) return "The project no longer exists.";
        if (VerifyProjectIdentity(p) is { } moved) return moved;
        var (branch, commit, _) = GitInfo(p.Path);
        if (PlanBinding(p, e.DestAccountId, branch, commit) != e.Binding)
            return "The project, its files, its sessions, the branch or the receiving account changed after the preview.";
        if (e.DestAccountId is { } receiver &&
            (!Accounts.TryGetValue(receiver, out var account) || account.VerifiedPrincipal is not { } expected ||
             VerifyAccountLocked(account) != expected))
            return "The receiving account's sign-in changed after the preview.";
        if (missions)
            foreach (var (id, fp) in e.Fingerprints)
                if (!Missions.TryGetValue(id, out var m) || MissionFingerprint(m) != fp) return "A session in this project changed after the preview.";
        return null;
    }

    private static OpResult ReviewAgain(string why) => new(false, "Review the updated handover: " + why + " Nothing was saved or transferred.", null, new { reviewAgain = true });

    private (Dictionary<string, string>? Bases, bool Trusted) HandoverBases(Project p, string? existing)
    {
        var saved = Db.Get<Dictionary<string, string>>("handover-base", p.Id);
        if (saved is not null) return (saved, false);
        if (existing is null) return (new Dictionary<string, string>(), false);
        var legacy = Missions.Values.Where(m => m.ProjectId == p.Id).Select(m => m.HandoverSectionHash).Where(h => h is not null).ToHashSet();
        return legacy.Contains(HandoverPublisher.CurrentHash(p.Path)) ? (null, true) : (new Dictionary<string, string>(), false);
    }

    private string StableId(Mission m)
    {
        var id = "M" + m.TabNumber.ToString("00");
        if (!Projects.TryGetValue(m.ProjectId, out var p)) return id;
        var first = Projects.Values.Where(o => o.CanonicalKey == p.CanonicalKey).OrderBy(o => o.Created).ThenBy(o => o.Id, StringComparer.Ordinal).First();
        return first.Id == p.Id ? id : id + "-" + m.AccountId[^4..];
    }

    private HandoverMission BuildHandoverMission(Mission m, Project p, string? branch, string? commit, ISet<string>? shareable = null)
    {
        var items = Queue.Values.Where(q => q.MissionId == m.Id && q.State != QueueState.Canceled).OrderBy(q => q.Created).ToList();
        var texts = items.Select(q => (q, text: Bound(QueueText(q), 1500))).ToList();
        var first = items.FirstOrDefault();
        var history = History.ForMission(m.Id).Where(c => c.Kind != "gap").ToList();
        var changes = history.OrderByDescending(c => c.Id).Select(c => c.Path).Distinct(StringComparer.OrdinalIgnoreCase).Take(40).ToList();
        var run = RunFor(m.Id);
        var remaining = texts.Where(t => QueueMachine.IsPending(t.q.State)).Select(t => t.text).ToList();
        var since = first?.Created ?? m.Created;
        var preserve = History.ForProject(p.Id, m.AccountId)
            .Where(c => c.At >= since && c.Kind != "gap" && c.MissionId != m.Id && c.Attribution != "confirmed")
            .Select(c => c.Path).Distinct(StringComparer.OrdinalIgnoreCase).Take(20)
            .Select(f => $"`{f}` changed outside this session · keep those edits").ToList();
        var checks = Db.Query("SELECT kind, json, at FROM events WHERE mission_id=$m AND kind IN ('posttool','posttool-failed') ORDER BY at DESC LIMIT 400",
                r => (Failed: r.GetString(0) == "posttool-failed", Json: r.GetString(1), At: DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2))), ("$m", m.Id))
            .Select(e => (e.Failed, e.At, Command: System.Text.Json.JsonDocument.Parse(e.Json).RootElement.TryGetProperty("command", out var c) && c.ValueKind == System.Text.Json.JsonValueKind.String ? c.GetString() : null))
            .Where(e => e.Command is not null && VerificationCommand().IsMatch(e.Command))
            .GroupBy(e => e.Command).Select(g => g.First()).Take(10)
            .Select(e => $"`{e.Command}` · {(e.Failed ? "FAILED" : "ran without a tool error (check its output)")} · {e.At.ToLocalTime():g}").ToList();
        var notes = m.Notes;
        return new HandoverMission
        {
            StableId = StableId(m), MissionId = m.Id, Title = m.Title,
            State = StateLabel(m, run), CurrentStep = m.Activity.Length > 0 ? m.Activity : "Not recorded",
            Summary = m.Title,
            OriginalGoal = first is null ? "" : Bound(QueueText(first), 4000),
            Corrections = items.Skip(1).Where(q => q.State is QueueState.Finished or QueueState.Processing or QueueState.Submitted or QueueState.ResultUnknown)
                .Select(q => Bound(QueueText(q), 1500)).TakeLast(10).ToList(),
            ExpectedOutcome = notes.ExpectedOutcome.Length > 0 ? notes.ExpectedOutcome : "Unknown · the owner has not stated it",
            CompletionCriteria = notes.CompletionCriteria.ToList(),
            Decisions = notes.Decisions.ToList(),
            PreserveUserChanges = preserve,
            Completed = texts.Where(t => t.q.State == QueueState.Finished).Select(t => $"{t.text} · finished {t.q.FinishedAt?.ToLocalTime():g} (turn ended; task success not verified)").ToList(),
            InProgressUncertain = texts.Where(t => t.q.State is QueueState.Interrupted or QueueState.DeliveryUncertain or QueueState.Processing or QueueState.Submitted)
                .Select(t => $"{t.text} · {t.q.State}").ToList(),
            Remaining = remaining,
            ChangedFiles = changes,
            Branch = branch, Commit = commit,
            Coordination = m.DependsOn.Select(d => !Missions.TryGetValue(d.OnMissionId, out var o) ? "Waits for an unavailable session · needs review"
                : shareable is not null && !shareable.Contains(o.Id) ? "Waits for work that stays with the current owner · needs review before it can start"
                : $"Waits for {StableId(o)} {o.Title} · {d.Reason}").ToList(),
            Verification = checks,
            NextStep = notes.NextSteps.Count > 0 ? "Next steps from the owner: " + string.Join(" Then: ", notes.NextSteps) + "."
                : remaining.Count > 0 ? $"Next queued step: {remaining[0]}" : $"Re-check the current state and continue from the stopping point.{(changes.Count > 0 ? " Start with " + string.Join(", ", changes.Take(3)) + "." : "")}",
        };
    }

    private static (string? Branch, string? Commit, bool Tracked) GitInfo(string root)
    {
        string? Run(string args)
        {
            try
            {
                var psi = new ProcessStartInfo("git", args) { WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
                using var p = Process.Start(psi)!;
                var o = p.StandardOutput.ReadToEnd().Trim();
                return p.WaitForExit(5000) && p.ExitCode == 0 ? o : null;
            }
            catch { return null; }
        }
        if (!GitOps.IsRepo(root)) return (null, null, false);
        var tracked = Run($"ls-files --error-unmatch {HandoverDocument.FileName}") is not null;
        return (Run("rev-parse --abbrev-ref HEAD"), Run("rev-parse --short HEAD"), tracked);
    }

    public HandoverPlan PrepareHandover(string projectId, List<string> missionIds, Dictionary<string, string>? choices = null)
    {
        lock (_gate)
        {
            var p = Projects[projectId];
            foreach (var stale in _plans.Where(e => e.Value.Transfer is null && e.Value.Plan.ProjectId == projectId && !e.Value.Committing).Select(e => e.Key).ToList()) _plans.Remove(stale);
            var (branch, commit, tracked) = GitInfo(p.Path);
            var path = Path.Combine(p.Path, HandoverDocument.FileName);
            var existing = File.Exists(path) ? File.ReadAllText(path) : null;
            var missions = missionIds.Select(id => Missions.GetValueOrDefault(id)).Where(m => m is not null && m.ProjectId == projectId).Select(m => m!).ToList();
            var input = new HandoverInput
            {
                ProjectName = Path.GetFileName(p.Path), ProjectRoot = p.Path,
                Missions = missions.Select(m => BuildHandoverMission(m, p, branch, commit)).ToList(),
                ReadFirst = HandoverDocument.FindReadFirst(p.Path),
                OwnershipState = "Owned by " + (Accounts.GetValueOrDefault(p.OwnerAccountId ?? "")?.Alias ?? "nobody") + " · checkpoint (ownership does not change)",
                Verified = false, Branch = branch, Commit = commit, HasGit = GitOps.IsRepo(p.Path),
            };
            var (bases, _) = HandoverBases(p, existing);
            var preview = HandoverDocument.BuildCheckpoint(existing, input, id =>
            {
                var other = Missions.Values.FirstOrDefault(m => m.ProjectId == projectId && StableId(m) == id);
                return other is null ? null : (other.Title, StateLabel(other, RunFor(other.Id)), other.Activity);
            }, bases, choices);
            var warnings = preview.Warnings.ToList();
            if (tracked) warnings.Add("TASK-IN-PROGRESS.md is tracked by Git. Publishing changes a tracked file; old commits are not erased.");
            if (PathPolicy.IsNetworkOrRemovable(p.Path)) warnings.Add("This project is on a shared or removable drive. Other users may be able to read the handover.");
            var notOwner = p.OwnerAccountId is null || missions.Any(m => m.AccountId != p.OwnerAccountId)
                ? "Only sessions of the account that owns this project now can publish its handover." : null;
            var plan = new HandoverPlan(Ids.New("hov"), projectId, preview.Text, preview.Hash, warnings, notOwner is not null || preview.Blocked, notOwner ?? preview.BlockReason,
                HandoverPublisher.CurrentHash(p.Path), missions.Count, 0, 0, [], PathPolicy.IsNetworkOrRemovable(p.Path) ? "Access unknown" : "Anyone with access to the project folder", tracked)
            {
                Conflicts = preview.Conflicts, Continuations = missions.ToDictionary(m => StableId(m), m => ContinuationPrompt(m.Id)), ExpiresAt = Now + PlanLifetime,
            };
            _plans[plan.Id] = new PlanEntry
            {
                Plan = plan, MissionIds = missionIds, DestAccountId = null, Sections = preview.Sections,
                Fingerprints = Missions.Values.Where(m => m.ProjectId == projectId && m.Status == MissionStatus.Open).ToDictionary(m => m.Id, MissionFingerprint),
                Binding = PlanBinding(p, null, branch, commit),
            };
            return plan;
        }
    }

    public OpResult PublishHandover(string planId, string approvedHash)
    {
        lock (_gate)
        {
            if (!_plans.TryGetValue(planId, out var entry) || entry.Transfer is not null) return OpResult.Fail("Preview expired. Prepare again.");
            if (entry.Committing) return OpResult.Fail("This handover is already being saved.");
            if (entry.Plan.Hash != approvedHash) return OpResult.Fail("The previewed content changed. Review again.");
            if (entry.Plan.Blocked) return OpResult.Fail(entry.Plan.BlockReason ?? "Resolve the problems in the preview first.");
            if (PlanDrift(entry, missions: true) is { } drift) { _plans.Remove(planId); return ReviewAgain(drift); }
            var p = Projects[entry.Plan.ProjectId];
            entry.Committing = true;
            var res = HandoverPublisher.Publish(p.Path, entry.Plan.Text, entry.Plan.ExpectedFileHash, Path.Combine(Paths.Root, "handover-backups", p.OwnerAccountId ?? "none"));
            _plans.Remove(planId);
            if (!res.Ok) return OpResult.Fail(res.Error ?? "Publication failed.");
            Db.Put("handover-base", p.Id, p.OwnerAccountId, entry.Sections);
            foreach (var id in entry.MissionIds) if (Missions.TryGetValue(id, out var m)) { m.HandoverSectionHash = res.NewHash; SaveMission(m); }
            AddNotice(new Notice
            {
                AccountId = p.OwnerAccountId!, Kind = "handover", GroupKey = "handover-" + p.Id + "-" + res.NewHash,
                Headline = "Handover saved", Sentence = "TASK-IN-PROGRESS.md was verified in the project root.", ActionLabel = "Open", Action = "handover-open:" + p.Id,
            });
        }
        Changed();
        return OpResult.Success();
    }

    public string ContinuationPrompt(string missionId) => ContinuationPrompt([missionId]);

    public string ContinuationPrompt(IReadOnlyList<string> missionIds)
    {
        lock (_gate)
        {
            var ms = missionIds.Where(Missions.ContainsKey).Select(id => Missions[id]).OrderBy(m => m.TabNumber).ToList();
            if (ms.Count == 0) return "";
            var list = string.Join(", ", ms.Select(StableId));
            return $"Read {HandoverDocument.FileName}. Continue only {(ms.Count == 1 ? "mission " : "missions ")}{list}" +
                   $"{(ms.Count > 1 ? ", one at a time in this order" : "")}. Ignore other missions in the file. Read the listed project instructions in order. " +
                   "Confirm the project, branch, pending changes and stopping point before writing. Preserve other contributors' changes. " +
                   "Resume at the next uncompleted step, verify each success criterion and report remaining gaps. Pause for a decision if the facts conflict with this handover.";
        }
    }

    public OpResult SetHandoverNotes(string missionId, HandoverNotes notes)
    {
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return OpResult.Fail("This session no longer exists.");
            static List<string> Clean(IEnumerable<string> xs) => xs.Select(x => x.Trim()).Where(x => x.Length > 0).Select(x => x.Length > 500 ? x[..500] : x).Take(20).ToList();
            m.Notes = new HandoverNotes
            {
                ExpectedOutcome = notes.ExpectedOutcome.Trim() is var e && e.Length > 1000 ? e[..1000] : notes.ExpectedOutcome.Trim(),
                CompletionCriteria = Clean(notes.CompletionCriteria), Decisions = Clean(notes.Decisions), NextSteps = Clean(notes.NextSteps),
            };
            SaveMission(m);
        }
        return OpResult.Success(message: "Saved. The preview now includes it.");
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\b(dotnet\s+(test|build)|npm\s+(run\s+)?(test|build|lint)|pnpm\s+(test|build)|yarn\s+(test|build)|pytest|python\s+-m\s+(pytest|unittest)|cargo\s+(test|build|clippy)|go\s+(test|vet|build)|mvn\s+\S*\s*(test|verify)|gradle\w*\s+(test|build)|tsc\b|eslint|ruff|mypy|make\s+(test|check))", System.Text.RegularExpressions.RegexOptions.IgnoreCase)]
    private static partial System.Text.RegularExpressions.Regex VerificationCommand();

    public HandoverPlan PrepareTransfer(string projectId, string? destAccountId, List<string> selected, bool userContentReviewed, Dictionary<string, string>? choices = null)
    {
        lock (_gate)
        {
            var p = Projects[projectId];
            var src = p.OwnerAccountId!;
            string? block = null;
            if (_plans.Values.Any(e => e.Plan.ProjectId == projectId && e.Committing))
                block = "Another handover of this project is being committed. Wait for it to finish.";
            foreach (var stale in _plans.Where(e => e.Value.Transfer is { } t && t.ProjectId == projectId && !e.Value.Committing).Select(e => e.Key).ToList()) _plans.Remove(stale);
            if (selected.Count == 0) block = "Select at least one session.";
            else if (UsageState.TryGetValue(src, out var ev) && ev.Exhausted) block = "The source account has reached its limit. A new transfer waits for reset; Reclaim stays available.";
            else if (destAccountId is not null && !Accounts.ContainsKey(destAccountId)) block = "Unknown destination account.";
            else if (destAccountId == src) block = "Choose a different account.";
            else if (destAccountId is not null && Accounts[destAccountId].Provider != Accounts[src].Provider)
                block = $"These sessions run on {ProviderName(Accounts[src].Provider)}. Move them only to another {ProviderName(Accounts[src].Provider)} account, or use Hand over to pass the work on as text.";
            else if (destAccountId is not null && Accounts[destAccountId].VerifiedPrincipal is null)
                block = $"{Accounts[destAccountId].Alias} is not signed in and verified yet. Open a session in that account and sign in first.";
            else if (destAccountId is not null && Accounts[destAccountId].VerifiedPrincipal == Accounts[src].VerifiedPrincipal)
                block = "Both profiles resolve to the same identity.";
            else if (destAccountId is not null && Projects.Values.Any(o => o.Id != p.Id && o.CanonicalKey == p.CanonicalKey && o.OwnerAccountId == destAccountId))
                block = $"{Accounts[destAccountId].Alias} already has its own sessions in this folder. Start new work there instead of moving these.";
            var all = Missions.Values.Where(m => m.ProjectId == projectId && m.AccountId == src && m.Status == MissionStatus.Open).ToList();
            var chosen = all.Where(m => selected.Contains(m.Id)).ToList();
            var left = all.Where(m => !selected.Contains(m.Id)).ToList();
            if (block is null && chosen.Count == 0) block = "None of the selected sessions can be transferred. Select at least one open session.";
            try { return PrepareTransferLocked(p, src, destAccountId, selected, userContentReviewed, choices, block, all, chosen, left); }
            catch
            {
                if (!_plans.Values.Any(o => o.Transfer?.ProjectId == projectId))
                    foreach (var m in all) Release(m.Id, HoldKinds.Transfer);
                throw;
            }
        }
    }

    private HandoverPlan PrepareTransferLocked(Project p, string src, string? destAccountId, List<string> selected, bool userContentReviewed, Dictionary<string, string>? choices,
        string? block, List<Mission> all, List<Mission> chosen, List<Mission> left)
    {
        var projectId = p.Id;
        var blockedDeps = chosen.SelectMany(m => m.DependsOn.Where(d => left.Any(l => l.Id == d.OnMissionId)).Select(d => $"{StableId(m)} waits for a session left behind · stays paused until you review it")).ToList();
        var (branch, commit, tracked) = GitInfo(p.Path);
        var path = Path.Combine(p.Path, HandoverDocument.FileName);
        var existing = File.Exists(path) ? File.ReadAllText(path) : null;
        var destLabel = destAccountId is null ? "another AI (outside this workspace)" : Accounts[destAccountId].Alias;
        var input = new HandoverInput
        {
            ProjectName = Path.GetFileName(p.Path), ProjectRoot = p.Path,
            Missions = chosen.Select(m => BuildHandoverMission(m, p, branch, commit, chosen.Select(c => c.Id).ToHashSet())).ToList(),
            ReadFirst = HandoverDocument.FindReadFirst(p.Path),
            Dependencies = blockedDeps,
            OwnershipState = $"Transfer from {Accounts[src].Alias} to {destLabel}",
            Verified = false, Branch = branch, Commit = commit, HasGit = GitOps.IsRepo(p.Path),
        };
        var (bases, _) = HandoverBases(p, existing);
        var preview = HandoverDocument.BuildTransferEdition(existing, input, userContentReviewed, bases, choices);
        var busy = Runs.Values.Any(r => r.ProjectId == projectId && r.Busy);
        var warnings = preview.Warnings.ToList();
        if (busy) warnings.Add("A session is still writing. Commit waits until it settles.");
        if (tracked) warnings.Add("TASK-IN-PROGRESS.md is tracked by Git; the recipient and repository history can see it.");
        warnings.Add("Account separation is application-level. Anyone with project access can read existing files, the handover and Git history.");
        var xfr = new TransferRecord
        {
            ProjectId = projectId, SourceAccountId = src, DestAccountId = destAccountId, Selected = chosen.Select(m => m.Id).ToList(),
            LeftBehind = left.Select(m => m.Id).ToList(), PreviewHash = preview.Hash, ExpectedFileHash = HandoverPublisher.CurrentHash(p.Path),
            SourceGeneration = p.OwnerGeneration,
        };
        var plan = new HandoverPlan(xfr.Id, projectId, preview.Text, preview.Hash, warnings, block is not null || preview.Blocked, block ?? preview.BlockReason,
            xfr.ExpectedFileHash, chosen.Count, chosen.Count, left.Count, blockedDeps,
            PathPolicy.IsNetworkOrRemovable(p.Path) ? "Access unknown" : "Anyone with access to the project folder", tracked)
        {
            Conflicts = preview.Conflicts, Continuations = chosen.ToDictionary(m => StableId(m), m => ContinuationPrompt(m.Id)), ExpiresAt = Now + PlanLifetime,
        };
        xfr.NewFileHash = preview.Hash;
        foreach (var m in all) Hold(m.Id, HoldKinds.Transfer);
        _plans[plan.Id] = new PlanEntry
        {
            Plan = plan, Transfer = xfr, MissionIds = selected, DestAccountId = destAccountId, Sections = preview.Sections,
            Fingerprints = all.ToDictionary(m => m.Id, MissionFingerprint), Binding = PlanBinding(p, destAccountId, branch, commit),
        };
        Changed();
        return plan;
    }

    public OpResult CancelTransfer(string planId)
    {
        lock (_gate)
        {
            if (_plans.TryGetValue(planId, out var c) && c.Committing) return OpResult.Fail("The transfer is already being committed and cannot be cancelled now.");
            DropTransferPlan(planId);
        }
        Changed();
        return OpResult.Success();
    }

    private void DropTransferPlan(string planId)
    {
        if (_plans.Remove(planId, out var e) && e.Transfer is { } x && !_plans.Values.Any(o => o.Transfer?.ProjectId == x.ProjectId))
            foreach (var id in e.Fingerprints.Keys) Release(id, HoldKinds.Transfer);
    }

    public async Task<OpResult> CommitTransfer(string planId, string approvedHash, bool resumeSelected, bool resumeRemainingOnReturn)
    {
        TransferRecord x;
        List<Run> sourceRuns;
        lock (_gate)
        {
            if (!_plans.TryGetValue(planId, out var entry) || entry.Transfer is null) return OpResult.Fail("Preview expired. Prepare again.");
            if (entry.Committing) return OpResult.Fail("This transfer is already being committed.");
            if (entry.Plan.Blocked) return OpResult.Fail(entry.Plan.BlockReason ?? "Transfer blocked.");
            if (entry.Plan.Hash != approvedHash) return OpResult.Fail("The previewed content changed. Review again.");
            if (PlanDrift(entry, missions: true) is { } drift) { DropTransferPlan(planId); return ReviewAgain(drift); }
            if (entry.Transfer.Selected.Count == 0) return OpResult.Fail("Select at least one open session. Nothing was transferred.");
            x = entry.Transfer;
            var p = Projects[x.ProjectId];
            if (p.OwnerGeneration != x.SourceGeneration || p.OwnerAccountId != x.SourceAccountId) return OpResult.Fail("Ownership changed during review. Prepare again.");
            if (UsageState.TryGetValue(x.SourceAccountId, out var ev) && ev.Exhausted) return OpResult.Fail("The source reached its limit before commit. The transfer was not committed.");
            if (x.DestAccountId is not null && (!Accounts.TryGetValue(x.DestAccountId, out var dest) || dest.VerifiedPrincipal is null || dest.VerifiedPrincipal == Accounts[x.SourceAccountId].VerifiedPrincipal))
                return OpResult.Fail("The receiving account is no longer verified. Nothing was transferred.");
            if (x.DestAccountId is not null && x.Selected.Any(id => Missions.TryGetValue(id, out var sm) && sm.Provider != Accounts[x.DestAccountId].Provider))
                return OpResult.Fail("These sessions run on another provider than the receiving account. Nothing was transferred.");
            if (HandoverPublisher.CurrentHash(p.Path) != x.ExpectedFileHash) return OpResult.Fail("TASK-IN-PROGRESS.md changed during review. Prepare again.");
            if (Runs.Values.Any(r => r.ProjectId == x.ProjectId && r.Busy)) return OpResult.Fail("A session is still writing. Wait for it to settle or stop it, then commit.");
            entry.Committing = true;
            x.ResumeSelected = resumeSelected;
            x.ResumeRemainingOnReturn = resumeRemainingOnReturn;
            x.BackupDir = Path.Combine(Paths.Root, "handover-backups", x.SourceAccountId);
            x.Stage = "prepared";
            Db.Put("transfer", x.Id, x.SourceAccountId, x);
            Db.Exec("INSERT OR REPLACE INTO journal(id, kind, state, json, updated) VALUES($i,'transfer',$s,$j,$u)",
                ("$i", x.Id), ("$s", x.Stage), ("$j", Json.Serialize(x)), ("$u", Now.ToUnixTimeMilliseconds()));
            sourceRuns = Runs.Values.Where(r => r.ProjectId == x.ProjectId && r.Live).ToList();
            foreach (var r in sourceRuns) r.StopRequested = true;
        }
        await Task.WhenAll(sourceRuns.Select(r => StopRunAsync(r, "Ownership transfer")));
        for (var i = 0; i < 60 && sourceRuns.Any(r => Runs.ContainsKey(r.RunId)); i++) await Task.Delay(100);
        lock (_gate)
        {
            var entry = _plans[planId];
            OpResult Abort(string error, OpResult result)
            {
                x.Stage = "failed";
                x.Error = error;
                Db.Put("transfer", x.Id, x.SourceAccountId, x);
                Db.Exec("UPDATE journal SET state=$s, updated=$u WHERE id=$i", ("$s", x.Stage), ("$u", Now.ToUnixTimeMilliseconds()), ("$i", x.Id));
                _plans.Remove(planId);
                foreach (var id in entry.Fingerprints.Keys) Release(id, HoldKinds.Transfer);
                Changed();
                return result;
            }
            if (sourceRuns.Any(r => Runs.ContainsKey(r.RunId)))
            {
                entry.Committing = false;
                x.Stage = "failed";
                x.Error = "A source process did not stop. Ownership unchanged.";
                Db.Put("transfer", x.Id, x.SourceAccountId, x);
                return OpResult.Fail(x.Error);
            }
            if (PlanDrift(entry, missions: false) is { } drift) return Abort(drift, ReviewAgain(drift));
            var p = Projects[x.ProjectId];
            x.Stage = "publishing";
            Db.Put("transfer", x.Id, x.SourceAccountId, x);
            Db.Exec("UPDATE journal SET state=$s, updated=$u WHERE id=$i", ("$s", x.Stage), ("$u", Now.ToUnixTimeMilliseconds()), ("$i", x.Id));
            if (FailTransferAt == "publishing") throw new IOException("Injected failure before publication");
            var pub = HandoverPublisher.Publish(p.Path, entry.Plan.Text, x.ExpectedFileHash, x.BackupDir!);
            if (!pub.Ok) return Abort(pub.Error ?? "Publication failed.", OpResult.Fail("Publication failed; ownership unchanged: " + pub.Error));
            if (FailTransferAt == "published") throw new IOException("Injected failure after publication");
            x.Stage = "published";
            Db.Put("transfer", x.Id, x.SourceAccountId, x);
            Db.Exec("UPDATE journal SET state=$s, updated=$u WHERE id=$i", ("$s", x.Stage), ("$u", Now.ToUnixTimeMilliseconds()), ("$i", x.Id));

            var projectBefore = Json.Clone(p);
            var missionsBefore = x.Selected.Concat(x.LeftBehind).Where(Missions.ContainsKey).ToDictionary(id => id, id => Json.Clone(Missions[id]));
            var missionIdsBefore = Missions.Keys.ToHashSet();
            var queueBefore = Queue.Keys.ToHashSet();
            var wsBefore = x.DestAccountId is not null && Workspaces.TryGetValue(x.DestAccountId, out var w0) ? Json.Clone(w0) : null;
            try
            {
                Db.InTransaction(() => {
                p.OwnerGeneration++;
                x.CommittedGeneration = p.OwnerGeneration;
                p.Grants.Clear();
                if (x.DestAccountId is null)
                {
                    p.TransferState = "ExternalOwner";
                    p.ExternalOwnerNote = "Handed over to another AI";
                }
                else p.OwnerAccountId = x.DestAccountId;
                SaveProject(p);
                RestartCaptureLocked(p.Id);

                foreach (var id in x.Selected)
                {
                    var src = Missions[id];
                    src.Status = x.DestAccountId is null ? MissionStatus.HandedOver : MissionStatus.Transferred;
                    src.Holds.Remove(HoldKinds.Transfer);
                    src.Holds.Add(HoldKinds.Ownership);
                    SaveMission(src);
                    if (x.DestAccountId is null) continue;
                    var ws = Workspace(x.DestAccountId);
                    var recv = new Mission
                    {
                        AccountId = x.DestAccountId, Provider = src.Provider, ProjectId = p.Id, Title = src.Title, TitleManual = true, Priority = src.Priority,
                        Mode = PermissionMode.Project, TransferredFromMissionId = src.Id, TabNumber = ws.NextTabNumber++,
                        ReceiveText = ContinuationPrompt(src.Id), AutoResumeOnReset = src.AutoResumeOnReset,
                    };
                    if (!x.ResumeSelected) recv.Holds.Add(HoldKinds.ManualPause);
                    SaveMission(recv);
                    OpenViewLocked(recv, ViewRole.Controller, activate: false);
                    SaveWorkspace(ws);
                    x.Received[src.Id] = recv.Id;
                    var q = new QueueItem
                    {
                        MissionId = recv.Id, ProtectedText = P(x.DestAccountId, recv.ReceiveText!), TextHash = Hash(recv.ReceiveText!),
                        Order = 1, Origin = "transfer", State = QueueState.Approved,
                    };
                    Queue[q.Id] = q;
                    SaveQueue(q);
                }
                if (x.DestAccountId is not null)
                    foreach (var (srcId, recvId) in x.Received)
                    {
                        var recv = Missions[recvId];
                        recv.DependsOn = Dependencies.Remap(Missions[srcId], x.Received);
                        Dependencies.Reevaluate(recv, Missions);
                        SaveMission(recv);
                    }
                foreach (var id in x.LeftBehind)
                {
                    var m = Missions[id];
                    m.Holds.Remove(HoldKinds.Transfer);
                    m.Holds.Add(HoldKinds.Ownership);
                    SaveMission(m);
                }
                x.Stage = "committed";
                Db.Put("transfer", x.Id, x.SourceAccountId, x);
                Db.Put("handover-base", p.Id, p.OwnerAccountId, entry.Sections);
                Db.Exec("UPDATE journal SET state=$s, updated=$u WHERE id=$i", ("$s", x.Stage), ("$u", Now.ToUnixTimeMilliseconds()), ("$i", x.Id));
                if (FailTransferAt == "transaction") throw new IOException("Injected failure inside the commit transaction");
                });
            }
            catch
            {
                CopyInto(p, projectBefore);
                foreach (var (id, before) in missionsBefore) CopyInto(Missions[id], before);
                foreach (var id in Missions.Keys.Except(missionIdsBefore).ToList()) Missions.Remove(id);
                foreach (var id in Queue.Keys.Except(queueBefore).ToList()) Queue.Remove(id);
                if (x.DestAccountId is not null)
                {
                    if (wsBefore is null) Workspaces.Remove(x.DestAccountId);
                    else if (Workspaces.TryGetValue(x.DestAccountId, out var ws)) CopyInto(ws, wsBefore);
                }
                x.Received.Clear();
                x.CommittedGeneration = 0;
                x.Stage = "published";
                _plans.Remove(planId);
                RestartCaptureLocked(p.Id);
                try { ReconcileTransfer(x); } catch { }
                Changed();
                throw;
            }
            _plans.Remove(planId);
            AddNotice(new Notice
            {
                AccountId = x.SourceAccountId, Kind = "handover", Actionable = true, GroupKey = "xfr-" + x.Id,
                Headline = x.DestAccountId is null ? "Session handed over · Auto-resume off" : $"Transferred to {Accounts[x.DestAccountId].Alias}",
                Sentence = x.DestAccountId is null ? "Give the file and continuation text to the other AI. Reclaim when it is done." : "Selected sessions continue under the new owner. Extra folder and website access was removed; the new owner grants it again if needed.",
                ActionLabel = "Reclaim", Action = "reclaim:" + p.Id,
            });
            if (x.DestAccountId is not null)
                AddNotice(new Notice
                {
                    AccountId = x.DestAccountId, Kind = "handover", GroupKey = "xfr-in-" + x.Id,
                    Headline = $"Received {Plural(x.Selected.Count, "session", "sessions")}", Sentence = x.ResumeSelected ? "Each has its own tab and starts by itself once nothing holds it." : "Each has its own tab and waits: open it and choose Resume to continue.",
                    ActionLabel = "Open", Action = "finder",
                });
        }
        Changed();
        return OpResult.Success(x.Id);
    }

    public async Task<OpResult> Reclaim(string projectId, string toAccountId)
    {
        TransferRecord? x;
        List<Run> destRuns;
        string? previousOwner;
        long previousGeneration;
        lock (_gate)
        {
            if (!Projects.TryGetValue(projectId, out var p)) return OpResult.Fail("Unknown project.");
            if (_plans.Values.Any(e => e.Plan.ProjectId == projectId && e.Committing)
                || Db.All<TransferRecord>("transfer").Any(t => t.ProjectId == projectId && t.Stage is "prepared" or "publishing" or "published"))
                return OpResult.Fail("A transfer of this project is being committed or needs review. Finish or review it first.");
            var review = Db.All<TransferRecord>("transfer").Where(t => t.ProjectId == projectId && t.Stage == "review").OrderByDescending(t => t.Created).FirstOrDefault();
            if (review is not null) return KeepAfterInterruptedTransfer(p, review, toAccountId);
            x = Db.All<TransferRecord>("transfer").Where(t => t.ProjectId == projectId && t.Stage == "committed").OrderByDescending(t => t.Created).FirstOrDefault();
            if (ReclaimProblem(p, x, toAccountId) is { } problem) return OpResult.Fail(problem);
            previousOwner = p.OwnerAccountId;
            previousGeneration = p.OwnerGeneration;
            destRuns = Runs.Values.Where(r => r.ProjectId == projectId && r.Live && r.AccountId != toAccountId).ToList();
            foreach (var r in destRuns) r.StopRequested = true;
        }
        await Task.WhenAll(destRuns.Select(r => StopRunAsync(r, "Ownership reclaimed")));
        for (var i = 0; i < 60 && destRuns.Any(r => Runs.ContainsKey(r.RunId)); i++) await Task.Delay(100);
        lock (_gate)
        {
            if (destRuns.Any(r => Runs.ContainsKey(r.RunId))) return OpResult.Fail("A destination process did not stop. Ownership unchanged.");
            var p = Projects[projectId];
            if (p.OwnerAccountId != previousOwner || p.OwnerGeneration != previousGeneration)
                return OpResult.Fail("The project changed while it was being reclaimed. Nothing was changed; try again.");
            p.Grants.Clear();
            p.OwnerAccountId = toAccountId;
            p.TransferState = "None";
            p.ExternalOwnerNote = null;
            p.OwnerGeneration++;
            SaveProject(p);
            RestartCaptureLocked(p.Id);
            foreach (var m in Missions.Values.Where(m => m.ProjectId == projectId))
            {
                if (m.AccountId == toAccountId)
                {
                    if (m.Status is MissionStatus.Transferred or MissionStatus.HandedOver) { m.Holds.Add(HoldKinds.Ownership); SaveMission(m); continue; }
                    m.Holds.Remove(HoldKinds.Ownership);
                    m.Holds.Remove(HoldKinds.Transfer);
                    if (!(x?.ResumeRemainingOnReturn ?? false) || !(x?.LeftBehind.Contains(m.Id) ?? false)) m.Holds.Add(HoldKinds.ManualPause);
                    SaveMission(m);
                }
                else if (m.Status == MissionStatus.Open)
                {
                    m.Holds.Add(HoldKinds.Ownership);
                    SaveMission(m);
                }
            }
            if (x is not null)
            {
                x.Stage = "returned";
                Db.Put("transfer", x.Id, x.SourceAccountId, x);
                Db.Exec("UPDATE journal SET state=$s, updated=$u WHERE id=$i", ("$s", x.Stage), ("$u", Now.ToUnixTimeMilliseconds()), ("$i", x.Id));
            }
            AddNotice(new Notice
            {
                AccountId = toAccountId, Kind = "handover", GroupKey = "reclaim-" + projectId + Now.ToUnixTimeSeconds(),
                Headline = "Project reclaimed", Sentence = x?.ResumeRemainingOnReturn == true ? "Eligible sessions left behind may resume." : "Sessions stay paused until you resume them.",
            });
        }
        Changed();
        return OpResult.Success();
    }

    private OpResult KeepAfterInterruptedTransfer(Project p, TransferRecord x, string toAccountId)
    {
        if (toAccountId != x.SourceAccountId || p.OwnerAccountId != toAccountId || p.OwnerGeneration != x.SourceGeneration)
            return OpResult.Fail("Only the account that started this transfer can review it.");
        foreach (var id in x.Selected.Concat(x.LeftBehind))
        {
            Release(id, HoldKinds.Transfer);
            if (!RestoreReviewPending(id)) Release(id, HoldKinds.Review);
        }
        x.Stage = "returned";
        x.Recovered.Add($"{Now:O} kept-by-source");
        Db.Put("transfer", x.Id, x.SourceAccountId, x);
        Db.Exec("UPDATE journal SET state=$s, updated=$u WHERE id=$i", ("$s", x.Stage), ("$u", Now.ToUnixTimeMilliseconds()), ("$i", x.Id));
        foreach (var n in Notices.Values.Where(n => n.GroupKey == "xfr-recover-" + x.Id && !n.Resolved).ToList()) { n.Resolved = true; SaveNotice(n); }
        AddNotice(new Notice
        {
            AccountId = toAccountId, Kind = "info", GroupKey = "xfr-kept-" + x.Id,
            Headline = "Transfer cancelled", Sentence = "The project stays with this account and its sessions continue. TASK-IN-PROGRESS.md was left as saved.",
        });
        LogEvent("transfer-kept", toAccountId, null, null, new { x.Id });
        Changed();
        return OpResult.Success();
    }

    private static string? ReclaimProblem(Project p, TransferRecord? x, string toAccountId)
    {
        if (p.TransferState == "ExternalOwner")
            return toAccountId == p.OwnerAccountId ? null : "Only the account that handed this project over can reclaim it.";
        if (x is null) return p.OwnerAccountId == toAccountId ? "Already owned by this account." : "There is no transfer of this project to undo.";
        if (toAccountId != x.SourceAccountId) return "Only the account that handed this project over can reclaim it.";
        if (p.OwnerAccountId != x.DestAccountId || (x.CommittedGeneration > 0 && p.OwnerGeneration != x.CommittedGeneration))
            return "The project changed hands again after that transfer. Ask its current owner to transfer it back.";
        return null;
    }

    internal string? FailTransferAt { get; set; }

    internal void ReconcileTransfers()
    {
        foreach (var x in Db.All<TransferRecord>("transfer").Where(t => t.Stage is "prepared" or "publishing" or "published" or "failed")) ReconcileTransfer(x);
        var reviewing = Db.All<TransferRecord>("transfer").Where(t => t.Stage == "review").SelectMany(t => t.Selected.Concat(t.LeftBehind)).ToHashSet();
        foreach (var m in Missions.Values.Where(m => m.Holds.Contains(HoldKinds.Transfer) && !reviewing.Contains(m.Id)).ToList()) Release(m.Id, HoldKinds.Transfer);
    }

    private void ReconcileTransfer(TransferRecord x)
    {
        if (!Projects.TryGetValue(x.ProjectId, out var p)) return;
        var involved = x.Selected.Concat(x.LeftBehind).Where(Missions.ContainsKey).ToList();
        var file = HandoverPublisher.CurrentHash(p.Path);
        var committed = p.OwnerGeneration != x.SourceGeneration;
        string outcome;
        if (committed)
        {
            outcome = "committed";
            x.Stage = "committed";
        }
        else if (x.Stage == "failed" || file == x.ExpectedFileHash)
        {
            outcome = "not-published";
            foreach (var id in involved) Release(id, HoldKinds.Transfer);
            x.Stage = "aborted";
            AddNotice(new Notice
            {
                AccountId = x.SourceAccountId, Kind = "info", GroupKey = "xfr-recover-" + x.Id,
                Headline = "Transfer did not happen", Sentence = "The app closed before the handover was saved. Ownership and sessions are unchanged; prepare the transfer again if you still want it.",
            });
        }
        else
        {
            outcome = file == x.NewFileHash ? "published-not-committed" : "file-changed";
            foreach (var id in involved) Hold(id, HoldKinds.Review);
            x.Stage = "review";
            AddNotice(new Notice
            {
                AccountId = x.SourceAccountId, Kind = "safety", Actionable = true, GroupKey = "xfr-recover-" + x.Id,
                Headline = "Transfer interrupted",
                Sentence = outcome == "published-not-committed"
                    ? "The handover file was saved but ownership did not change. Nothing runs until you review: keep working here (Reclaim) or prepare the transfer again."
                    : "TASK-IN-PROGRESS.md does not match the old or the new version; it was left as it is. A backup of the old version is in the app's private storage. Review before continuing.",
                ActionLabel = "Review", Action = "reclaim:" + p.Id,
            });
        }
        x.Recovered.Add($"{Now:O} {outcome}");
        Db.Put("transfer", x.Id, x.SourceAccountId, x);
        Db.Exec("UPDATE journal SET state=$s, updated=$u WHERE id=$i", ("$s", x.Stage), ("$u", Now.ToUnixTimeMilliseconds()), ("$i", x.Id));
        LogEvent("transfer-recovered", x.SourceAccountId, null, null, new { x.Id, outcome });
    }
}
