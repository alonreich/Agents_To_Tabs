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
    public string? DestAccountId { get; set; } // null = outside AI
    public List<string> Selected { get; set; } = [];
    public List<string> LeftBehind { get; set; } = [];
    public string Stage { get; set; } = "prepared"; // prepared | published | committed | returned | canceled | failed
    public string PreviewHash { get; set; } = "";
    public string? ExpectedFileHash { get; set; }
    public long SourceGeneration { get; set; }
    public bool ResumeSelected { get; set; } = true;
    public bool ResumeRemainingOnReturn { get; set; }
    public Dictionary<string, string> Received { get; set; } = []; // source mission → receiving mission
    public DateTimeOffset Created { get; set; } = DateTimeOffset.UtcNow;
    public string? Error { get; set; }
}

public sealed record HandoverPlan(string Id, string ProjectId, string Text, string Hash, List<string> Warnings, bool Blocked, string? BlockReason,
    string? ExpectedFileHash, int Selected, int Waiting, int LeftBehind, List<string> BlockedDependencies, string Audience, bool Tracked);

public sealed partial class Coordinator
{
    private readonly Dictionary<string, (HandoverPlan Plan, TransferRecord? Transfer, List<string> MissionIds, Dictionary<string, long> Revisions)> _plans = new();

    private static string StableId(Mission m) => "M" + m.TabNumber.ToString("00");

    private HandoverMission BuildHandoverMission(Mission m, Project p, string? branch, string? commit)
    {
        var items = Queue.Values.Where(q => q.MissionId == m.Id).OrderBy(q => q.Created).ToList();
        var texts = items.Select(q => (q, text: TitleDeriver.Derive(QueueText(q)))).ToList();
        var first = items.FirstOrDefault();
        var changes = History.ForMission(m.Id).Where(c => c.Kind != "gap").Select(c => c.Path).Distinct().Take(40).ToList();
        var run = RunFor(m.Id);
        var remaining = texts.Where(t => QueueMachine.IsPending(t.q.State)).Select(t => t.text).ToList();
        return new HandoverMission
        {
            StableId = StableId(m), MissionId = m.Id, Title = m.Title,
            State = StateLabel(m, run), CurrentStep = m.Activity.Length > 0 ? m.Activity : "Not recorded",
            Summary = m.Title,
            OriginalGoal = first is null ? "" : Bound(QueueText(first), 600),
            Corrections = items.Skip(1).Where(q => q.State is QueueState.Finished or QueueState.Processing or QueueState.Submitted)
                .Select(q => Bound(QueueText(q), 300)).TakeLast(5).ToList(),
            Completed = texts.Where(t => t.q.State == QueueState.Finished).Select(t => $"{t.text} · finished {t.q.FinishedAt?.ToLocalTime():g} (turn ended; task success not verified)").ToList(),
            InProgressUncertain = texts.Where(t => t.q.State is QueueState.Interrupted or QueueState.DeliveryUncertain or QueueState.Processing or QueueState.Submitted)
                .Select(t => $"{t.text} · {t.q.State}").ToList(),
            Remaining = remaining,
            ChangedFiles = changes,
            Branch = branch, Commit = commit,
            Coordination = m.DependsOn.Select(d => $"Waits for {(Missions.TryGetValue(d.OnMissionId, out var o) ? $"{StableId(o)} {o.Title}" : "an unavailable mission")} · {d.Reason}").ToList(),
            Verification = [],
            NextStep = remaining.Count > 0 ? $"Next queued step: {remaining[0]}." : "Re-check the current state and continue from the stopping point.",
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
        if (!Directory.Exists(Path.Combine(root, ".git"))) return (null, null, false);
        var tracked = Run($"ls-files --error-unmatch {HandoverDocument.FileName}") is not null;
        return (Run("rev-parse --abbrev-ref HEAD"), Run("rev-parse --short HEAD"), tracked);
    }

    /// <summary>Checkpoint preview while retaining ownership: replaces only the selected mission sections.</summary>
    public HandoverPlan PrepareHandover(string projectId, List<string> missionIds)
    {
        lock (_gate)
        {
            var p = Projects[projectId];
            var (branch, commit, tracked) = GitInfo(p.Path);
            var path = Path.Combine(p.Path, HandoverDocument.FileName);
            var existing = File.Exists(path) ? File.ReadAllText(path) : null;
            var missions = missionIds.Select(id => Missions[id]).Where(m => m.ProjectId == projectId).ToList();
            var input = new HandoverInput
            {
                ProjectName = Path.GetFileName(p.Path), ProjectRoot = p.Path,
                Missions = missions.Select(m => BuildHandoverMission(m, p, branch, commit)).ToList(),
                ReadFirst = HandoverDocument.FindReadFirst(p.Path),
                OwnershipState = "Owned by " + (Accounts.GetValueOrDefault(p.OwnerAccountId ?? "")?.Alias ?? "nobody") + " · checkpoint",
                Verified = false,
            };
            var preview = HandoverDocument.BuildCheckpoint(existing, input, id =>
            {
                var other = Missions.Values.FirstOrDefault(m => m.ProjectId == projectId && StableId(m) == id);
                return other is null ? null : (other.Title, StateLabel(other, RunFor(other.Id)), other.Activity);
            });
            var warnings = preview.Warnings.ToList();
            if (tracked) warnings.Add("TASK-IN-PROGRESS.md is tracked by Git. Publishing changes a tracked file; old commits are not erased.");
            if (PathPolicy.IsNetworkOrRemovable(p.Path)) warnings.Add("This project is on a shared or removable drive. Other users may be able to read the handover.");
            var plan = new HandoverPlan(Ids.New("hov"), projectId, preview.Text, preview.Hash, warnings, false, null,
                HandoverPublisher.CurrentHash(p.Path), missions.Count, 0, 0, [], PathPolicy.IsNetworkOrRemovable(p.Path) ? "Access unknown" : "Anyone with access to the project folder", tracked);
            _plans[plan.Id] = (plan, null, missionIds, missions.ToDictionary(m => m.Id, m => (long)m.LastActive.ToUnixTimeMilliseconds()));
            return plan;
        }
    }

    /// <summary>Publishes exactly the previewed bytes. Approval is bound to the preview hash and the file's expected version.</summary>
    public OpResult PublishHandover(string planId, string approvedHash)
    {
        lock (_gate)
        {
            if (!_plans.TryGetValue(planId, out var entry) || entry.Transfer is not null) return OpResult.Fail("Preview expired. Prepare again.");
            if (entry.Plan.Hash != approvedHash) return OpResult.Fail("The previewed content changed. Review again.");
            var p = Projects[entry.Plan.ProjectId];
            var res = HandoverPublisher.Publish(p.Path, entry.Plan.Text, entry.Plan.ExpectedFileHash, Path.Combine(Paths.Root, "handover-backups", p.OwnerAccountId ?? "none"));
            if (!res.Ok) return OpResult.Fail(res.Error ?? "Publication failed.");
            foreach (var id in entry.MissionIds) if (Missions.TryGetValue(id, out var m)) { m.HandoverSectionHash = res.NewHash; SaveMission(m); }
            _plans.Remove(planId);
            AddNotice(new Notice
            {
                AccountId = p.OwnerAccountId!, Kind = "handover", GroupKey = "handover-" + p.Id + "-" + res.NewHash,
                Headline = "Handover saved", Sentence = "TASK-IN-PROGRESS.md was verified in the project root.", ActionLabel = "Open", Action = "handover-open:" + p.Id,
            });
        }
        Changed();
        return OpResult.Success();
    }

    public string ContinuationPrompt(string missionId)
    {
        var m = Missions[missionId];
        return $"Read {HandoverDocument.FileName}. Continue only mission {StableId(m)}. Read the listed project instructions in order. Confirm the project, branch, pending changes and stopping point before writing. Preserve other contributors' changes. Resume at the next uncompleted step, verify each success criterion and report remaining gaps. Pause for a decision if the facts conflict with this handover.";
    }

    // ------------------------------------------------------------------ ownership transfer

    /// <summary>
    /// Prepare: pause all source missions in the project, build the selective edition and a mandatory preview. Opening
    /// the dialog never changes ownership. Disabled with no selection, exhausted source or unverified destination.
    /// </summary>
    public HandoverPlan PrepareTransfer(string projectId, string? destAccountId, List<string> selected, bool userContentReviewed)
    {
        lock (_gate)
        {
            var p = Projects[projectId];
            var src = p.OwnerAccountId!;
            string? block = null;
            if (selected.Count == 0) block = "Select at least one mission.";
            else if (UsageState.TryGetValue(src, out var ev) && ev.Exhausted) block = "The source account has reached its limit. A new transfer waits for reset; Reclaim stays available.";
            else if (destAccountId is not null && !Accounts.ContainsKey(destAccountId)) block = "Unknown destination account.";
            else if (destAccountId == src) block = "Choose a different account.";
            else if (destAccountId is not null && Accounts[destAccountId].VerifiedPrincipal is not null && Accounts[destAccountId].VerifiedPrincipal == Accounts[src].VerifiedPrincipal)
                block = "Both profiles resolve to the same identity.";
            var all = Missions.Values.Where(m => m.ProjectId == projectId && m.AccountId == src && m.Status == MissionStatus.Open).ToList();
            foreach (var m in all) Hold(m.Id, HoldKinds.Transfer);
            var chosen = all.Where(m => selected.Contains(m.Id)).ToList();
            var left = all.Where(m => !selected.Contains(m.Id)).ToList();
            var blockedDeps = chosen.SelectMany(m => m.DependsOn.Where(d => left.Any(l => l.Id == d.OnMissionId)).Select(d => $"{StableId(m)} waits for a mission left behind · needs a reviewed condition or remapping")).ToList();
            var (branch, commit, tracked) = GitInfo(p.Path);
            var path = Path.Combine(p.Path, HandoverDocument.FileName);
            var existing = File.Exists(path) ? File.ReadAllText(path) : null;
            var destLabel = destAccountId is null ? "another AI (outside this workspace)" : Accounts[destAccountId].Alias;
            var input = new HandoverInput
            {
                ProjectName = Path.GetFileName(p.Path), ProjectRoot = p.Path,
                Missions = chosen.Select(m => BuildHandoverMission(m, p, branch, commit)).ToList(),
                ReadFirst = HandoverDocument.FindReadFirst(p.Path),
                Dependencies = blockedDeps,
                OwnershipState = $"Transfer from {Accounts[src].Alias} to {destLabel}",
                Verified = false,
            };
            var preview = HandoverDocument.BuildTransferEdition(existing, input, userContentReviewed);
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
                PathPolicy.IsNetworkOrRemovable(p.Path) ? "Access unknown" : "Anyone with access to the project folder", tracked);
            _plans[plan.Id] = (plan, xfr, selected, all.ToDictionary(m => m.Id, m => m.LastActive.ToUnixTimeMilliseconds()));
            Changed();
            return plan;
        }
    }

    public OpResult CancelTransfer(string planId)
    {
        lock (_gate)
        {
            if (_plans.Remove(planId, out var e) && e.Transfer is { } x)
                foreach (var m in Missions.Values.Where(m => m.ProjectId == x.ProjectId)) Release(m.Id, HoldKinds.Transfer);
        }
        Changed();
        return OpResult.Success();
    }

    /// <summary>
    /// Commit: recheck both profiles, allowance, source state, file identity and hashes; durable journal; publish the
    /// reviewed version; switch ownership generation exactly once; revoke old writers before enabling any new writer.
    /// </summary>
    public async Task<OpResult> CommitTransfer(string planId, string approvedHash, bool resumeSelected, bool resumeRemainingOnReturn)
    {
        TransferRecord x;
        List<Run> sourceRuns;
        lock (_gate)
        {
            if (!_plans.TryGetValue(planId, out var entry) || entry.Transfer is null) return OpResult.Fail("Preview expired. Prepare again.");
            if (entry.Plan.Blocked) return OpResult.Fail(entry.Plan.BlockReason ?? "Transfer blocked.");
            if (entry.Plan.Hash != approvedHash) return OpResult.Fail("The previewed content changed. Review again.");
            x = entry.Transfer;
            var p = Projects[x.ProjectId];
            if (p.OwnerGeneration != x.SourceGeneration || p.OwnerAccountId != x.SourceAccountId) return OpResult.Fail("Ownership changed during review. Prepare again.");
            if (UsageState.TryGetValue(x.SourceAccountId, out var ev) && ev.Exhausted) return OpResult.Fail("The source reached its limit before commit. The transfer was not committed.");
            if (HandoverPublisher.CurrentHash(p.Path) != x.ExpectedFileHash) return OpResult.Fail("TASK-IN-PROGRESS.md changed during review. Prepare again.");
            foreach (var (id, rev) in entry.Revisions)
                if (Missions.TryGetValue(id, out var m) && m.LastActive.ToUnixTimeMilliseconds() != rev && RunFor(id) is { Busy: true })
                    return OpResult.Fail("A selected mission changed during review. Prepare again.");
            if (Runs.Values.Any(r => r.ProjectId == x.ProjectId && r.Busy)) return OpResult.Fail("A session is still writing. Wait for it to settle or stop it, then commit.");
            x.ResumeSelected = resumeSelected;
            x.ResumeRemainingOnReturn = resumeRemainingOnReturn;
            x.Stage = "prepared";
            Db.Put("transfer", x.Id, x.SourceAccountId, x);
            Db.Exec("INSERT OR REPLACE INTO journal(id, kind, state, json, updated) VALUES($i,'transfer',$s,$j,$u)",
                ("$i", x.Id), ("$s", x.Stage), ("$j", Json.Serialize(x)), ("$u", Now.ToUnixTimeMilliseconds()));
            sourceRuns = Runs.Values.Where(r => r.ProjectId == x.ProjectId && r.Live).ToList();
            foreach (var r in sourceRuns) r.StopRequested = true; // revoke outstanding operations first
        }
        // Quiesce source workers and their owned children (including a paused Turbo process).
        await Task.WhenAll(sourceRuns.Select(r => StopRunAsync(r, "Ownership transfer")));
        for (var i = 0; i < 60 && sourceRuns.Any(r => Runs.ContainsKey(r.RunId)); i++) await Task.Delay(100);
        lock (_gate)
        {
            if (sourceRuns.Any(r => Runs.ContainsKey(r.RunId)))
            {
                x.Stage = "failed";
                x.Error = "A source process did not stop. Ownership unchanged.";
                Db.Put("transfer", x.Id, x.SourceAccountId, x);
                return OpResult.Fail(x.Error);
            }
            var p = Projects[x.ProjectId];
            var entry = _plans[planId];
            var pub = HandoverPublisher.Publish(p.Path, entry.Plan.Text, x.ExpectedFileHash, Path.Combine(Paths.Root, "handover-backups", x.SourceAccountId));
            if (!pub.Ok)
            {
                x.Stage = "failed";
                x.Error = pub.Error;
                Db.Put("transfer", x.Id, x.SourceAccountId, x);
                return OpResult.Fail("Publication failed; ownership unchanged: " + pub.Error);
            }
            x.Stage = "published";
            Db.Exec("UPDATE journal SET state=$s, updated=$u WHERE id=$i", ("$s", x.Stage), ("$u", Now.ToUnixTimeMilliseconds()), ("$i", x.Id));

            // Switch ownership exactly once.
            p.OwnerGeneration++;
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
                    AccountId = x.DestAccountId, ProjectId = p.Id, Title = src.Title, TitleManual = true, Priority = src.Priority,
                    Mode = PermissionMode.Project, TransferredFromMissionId = src.Id, TabNumber = ws.NextTabNumber++,
                    ReceiveText = ContinuationPrompt(src.Id), AutoResumeOnReset = src.AutoResumeOnReset,
                };
                if (!x.ResumeSelected) recv.Holds.Add(HoldKinds.ManualPause);
                SaveMission(recv);
                SaveWorkspace(ws);
                x.Received[src.Id] = recv.Id;
                // Each automatic continuation carries its own approved text (shown in the preview).
                var q = new QueueItem
                {
                    MissionId = recv.Id, ProtectedText = P(x.DestAccountId, recv.ReceiveText!), TextHash = Hash(recv.ReceiveText!),
                    Order = 1, Origin = "transfer", State = QueueState.Approved,
                };
                Queue[q.Id] = q;
                SaveQueue(q);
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
            Db.Exec("UPDATE journal SET state=$s, updated=$u WHERE id=$i", ("$s", x.Stage), ("$u", Now.ToUnixTimeMilliseconds()), ("$i", x.Id));
            _plans.Remove(planId);
            AddNotice(new Notice
            {
                AccountId = x.SourceAccountId, Kind = "handover", Actionable = true, GroupKey = "xfr-" + x.Id,
                Headline = x.DestAccountId is null ? "Mission handed over · Auto-resume off" : $"Transferred to {Accounts[x.DestAccountId].Alias}",
                Sentence = x.DestAccountId is null ? "Give the file and continuation text to the other AI. Reclaim when it is done." : "Selected missions continue under the new owner.",
                ActionLabel = "Reclaim", Action = "reclaim:" + p.Id,
            });
            if (x.DestAccountId is not null)
                AddNotice(new Notice
                {
                    AccountId = x.DestAccountId, Kind = "handover", GroupKey = "xfr-in-" + x.Id,
                    Headline = $"Received {x.Selected.Count} mission(s)", Sentence = x.ResumeSelected ? "They resume when eligible." : "They wait for you to continue.",
                    ActionLabel = "Open", Action = "finder",
                });
        }
        Changed();
        return OpResult.Success(x.Id);
    }

    /// <summary>Explicit Reclaim/return. Stops destination writers, verifies state, applies only the return checkbox.</summary>
    public async Task<OpResult> Reclaim(string projectId, string toAccountId)
    {
        TransferRecord? x;
        List<Run> destRuns;
        lock (_gate)
        {
            var p = Projects[projectId];
            x = Db.All<TransferRecord>("transfer").Where(t => t.ProjectId == projectId && t.Stage == "committed").OrderByDescending(t => t.Created).FirstOrDefault();
            if (x is null && p.OwnerAccountId == toAccountId && p.TransferState == "None") return OpResult.Fail("Already owned by this account.");
            destRuns = Runs.Values.Where(r => r.ProjectId == projectId && r.Live && r.AccountId != toAccountId).ToList();
            foreach (var r in destRuns) r.StopRequested = true;
        }
        await Task.WhenAll(destRuns.Select(r => StopRunAsync(r, "Ownership reclaimed")));
        for (var i = 0; i < 60 && destRuns.Any(r => Runs.ContainsKey(r.RunId)); i++) await Task.Delay(100);
        lock (_gate)
        {
            if (destRuns.Any(r => Runs.ContainsKey(r.RunId))) return OpResult.Fail("A destination process did not stop. Ownership unchanged.");
            var p = Projects[projectId];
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
                    // Never restart the old copy of a transferred mission alongside its successor.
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
                Headline = "Project reclaimed", Sentence = x?.ResumeRemainingOnReturn == true ? "Eligible missions left behind may resume." : "Missions stay paused until you resume them.",
            });
        }
        Changed();
        return OpResult.Success();
    }

    /// <summary>Recovery: reconciles a transfer interrupted between publication and ownership commit.</summary>
    internal void ReconcileTransfers()
    {
        foreach (var x in Db.All<TransferRecord>("transfer").Where(t => t.Stage == "published"))
        {
            var p = Projects[x.ProjectId];
            if (p.OwnerGeneration == x.SourceGeneration)
            {
                // Published but not committed: hold both sides, keep original owner.
                foreach (var m in Missions.Values.Where(m => m.ProjectId == x.ProjectId)) Hold(m.Id, HoldKinds.Review);
                AddNotice(new Notice
                {
                    AccountId = x.SourceAccountId, Kind = "safety", Actionable = true, GroupKey = "xfr-recover-" + x.Id,
                    Headline = "Transfer interrupted", Sentence = "The handover was published but ownership did not change. Review before continuing.",
                    ActionLabel = "Review", Action = "reclaim:" + p.Id,
                });
            }
        }
    }
}
