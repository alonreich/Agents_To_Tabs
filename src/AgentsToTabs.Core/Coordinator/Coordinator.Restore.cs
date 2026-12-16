using AgentsToTabs.Core.History;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;

namespace AgentsToTabs.Core.Coordinator;

public sealed partial class Coordinator
{
    internal readonly Dictionary<string, (string Token, DateTimeOffset Expires)> RestoreLocks = new(StringComparer.OrdinalIgnoreCase);

    internal string? RestoreLockedFor(string fullPath)
    {
        if (!RestoreLocks.TryGetValue(fullPath, out var l)) return null;
        if (l.Expires > Now) return l.Token;
        RestoreLocks.Remove(fullPath);
        return null;
    }

    internal string? BeginRestore(string projectId, IEnumerable<string> relPaths, out string token)
    {
        token = "restore-" + Guid.NewGuid().ToString("N");
        lock (_gate)
        {
            if (!Projects.TryGetValue(projectId, out var p)) return "Unknown project.";
            var full = relPaths.Select(r => Path.GetFullPath(Path.Combine(p.Path, r.Replace('/', '\\')))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            foreach (var f in full)
            {
                if (RestoreLockedFor(f) is not null) return $"{Path.GetFileName(f)} is already being restored. Try again in a moment.";
                if (Reservations.TryGetValue(f, out var res) && res.Expires > Now && (res.Uncertain || Runs.TryGetValue(res.RunId, out var h) && h.Live))
                {
                    var tab = Missions.TryGetValue(res.MissionId, out var om) ? $"{om.DisplayName()}" : "Another session";
                    return res.Uncertain
                        ? $"{tab} stopped while editing {Path.GetFileName(f)}. Review its change first. Nothing was restored."
                        : $"{tab} is editing {Path.GetFileName(f)}. Wait until it finishes or stop it, then try again. Nothing was restored.";
                }
            }
            foreach (var f in full) RestoreLocks[f] = (token, Now.AddMinutes(5));
        }
        return null;
    }

    internal void EndRestore(string token)
    {
        lock (_gate)
            foreach (var k in RestoreLocks.Where(kv => kv.Value.Token == token).Select(kv => kv.Key).ToList()) RestoreLocks.Remove(k);
    }

    public OpResult RestoreChange(long changeId, int? hunk, string? currentHash, List<int>? lines = null, bool whole = false)
    {
        var c = History.Get(changeId);
        if (c is null) return OpResult.Fail("This version expired.");
        var p = GetProject(c.ProjectId);
        if (p is null) return OpResult.Fail("Unknown project.");
        if (p.OwnerAccountId != c.AccountId || p.OwnerGeneration != c.OwnerGeneration) return OpResult.Fail("Ownership changed. Restore is disabled.");
        if (BeginRestore(p.Id, [c.Path], out var token) is { } busy) return OpResult.Fail(busy);
        try
        {
            var pv = History.PreviewRestore(c, p.Path, hunk, lines, whole);
            if (pv.CurrentHash != currentHash) return OpResult.Fail("The file changed after the preview. Review again.");
            var (ok, msg, _) = History.ApplyRestore(pv, p.Path, c, Now.AddHours(Settings.RetentionHours));
            RescanProject(p.Id);
            return ok ? OpResult.Success(message: msg) : OpResult.Fail(msg);
        }
        finally { EndRestore(token); }
    }

    public (Project? P, List<(ChangeRecord Net, RestorePreview Preview)> Items, string? Error) BuildRestoreSet(string missionId, string? promptId)
    {
        var set = History.ForSet(missionId, promptId);
        if (set.Count == 0) return (null, [], "No restorable changes in this selection.");
        var p = GetProject(set[0].ProjectId)!;
        if (set.Any(c => p.OwnerAccountId != c.AccountId || p.OwnerGeneration != c.OwnerGeneration))
            return (p, [], "Ownership changed since some of these changes. Restore is disabled.");
        return (p, History.PreviewRestoreSet(set, p.Path), null);
    }

    public OpResult ApplyRestoreSet(string missionId, string? promptId, IReadOnlyDictionary<string, string?> hashes)
    {
        var (p, first, error) = BuildRestoreSet(missionId, promptId);
        if (error is not null) return OpResult.Fail(error);
        if (BeginRestore(p!.Id, first.Select(i => i.Preview.Path), out var token) is { } busy) return OpResult.Fail(busy);
        try
        {
            var (_, items, again) = BuildRestoreSet(missionId, promptId);
            if (again is not null) return OpResult.Fail(again);
            if (items.Count == 0 || items.Any(i => !i.Preview.CanApply)) return OpResult.Fail("Some files cannot be restored. Review the preview again.");
            foreach (var i in items)
                if (!hashes.TryGetValue(i.Preview.Path, out var h) || h != i.Preview.CurrentHash)
                    return OpResult.Fail($"{i.Preview.Path} changed after the preview. Review again.");
            if (hashes.Count != items.Count) return OpResult.Fail("The set of files changed after the preview. Review again.");
            var r = ApplyJournaled(p, items[0].Net.AccountId, missionId, items.Select(i => (i.Preview, i.Net)).ToList());
            RescanProject(p.Id);
            if (r.FailPath is not null)
                return OpResult.Fail(r.Unrolled.Count == 0
                    ? $"Stopped at {r.FailPath}: {r.FailMessage} Nothing was changed: {(r.Done == 1 ? "the file" : $"the {r.Done} files")} restored before it {(r.Done == 1 ? "was" : "were")} put back."
                    : $"Stopped at {r.FailPath}: {r.FailMessage} These files could not be put back and are restored: {string.Join(", ", r.Unrolled)}. Each restore can be undone from the timeline.");
            return OpResult.Success(message: $"Restored {Plural(r.Done, "file", "files")}. Each restoration can be undone from the timeline.");
        }
        finally { EndRestore(token); }
    }

    internal int? FailRestoreAfter { get; set; }

    internal sealed record JournaledResult(int Done, string? FailPath, string? FailMessage, List<string> Unrolled);

    internal JournaledResult ApplyJournaled(Project p, string accountId, string? missionId, List<(RestorePreview Preview, ChangeRecord Source)> items)
    {
        var expires = Now.AddHours(Settings.RetentionHours);
        var journal = new RestoreJournal { ProjectId = p.Id, AccountId = accountId, MissionId = missionId, Started = Now };
        foreach (var (pv, _) in items.Where(i => i.Preview.Scope != "none"))
        {
            var full = HistoryStore.SafeTarget(p.Path, pv.Path);
            if (full is null) return new(0, pv.Path, "The file path leaves the project folder or goes through a link.", []);
            var now = File.Exists(full) ? ChangeCapture.StableRead(full) : null;
            if ((now is null ? null : Storage.BlobStore.Hash(now)) != pv.CurrentHash) return new(0, pv.Path, "The file changed after the preview. Review again.", []);
            var proposed = HistoryStore.ProposedBytes(pv, now);
            var step = new RestoreStep { Path = pv.Path };
            if (now is not null) { step.OriginalHash = Blobs.Put(accountId, now, expires); Blobs.SetProtected(accountId, step.OriginalHash, true); }
            if (proposed is not null) { step.ProposedHash = Blobs.Put(accountId, proposed, expires); Blobs.SetProtected(accountId, step.ProposedHash, true); }
            if (now is not null && Blobs.Get(accountId, step.OriginalHash!) is null) return new(0, pv.Path, "Could not verify a recovery snapshot. Nothing was changed.", []);
            journal.Steps.Add(step);
        }
        SaveJournal(journal);
        var done = new List<(string Path, string? Recovery)>();
        foreach (var (pv, source) in items.Where(i => i.Preview.Scope != "none"))
        {
            if (FailRestoreAfter == done.Count) throw new IOException("Injected failure during restore");
            var (ok, msg, recovery) = History.ApplyRestore(pv, p.Path, source, expires);
            if (!ok)
            {
                var unrolled = done.AsEnumerable().Reverse().Where(x => !History.RevertRestore(accountId, p.Path, x.Path, x.Recovery)).Select(x => x.Path).ToList();
                journal.State = unrolled.Count == 0 ? "rolled-back" : "partial";
                FinishJournal(journal);
                return new(done.Count, pv.Path, msg, unrolled);
            }
            done.Add((pv.Path, recovery));
            journal.Steps.First(s => s.Path == pv.Path).Done = true;
            SaveJournal(journal);
        }
        journal.State = "done";
        FinishJournal(journal);
        return new(done.Count, null, null, []);
    }

    private void SaveJournal(RestoreJournal j) =>
        Db.Exec("INSERT OR REPLACE INTO journal(id, kind, state, json, updated) VALUES($i,'restore',$s,$j,$u)",
            ("$i", j.Id), ("$s", j.State), ("$j", Json.Serialize(j)), ("$u", Now.ToUnixTimeMilliseconds()));

    private void FinishJournal(RestoreJournal j)
    {
        SaveJournal(j);
        foreach (var s in j.Steps)
        {
            if (s.OriginalHash is not null) Blobs.SetProtected(j.AccountId, s.OriginalHash, false);
            if (s.ProposedHash is not null) Blobs.SetProtected(j.AccountId, s.ProposedHash, false);
        }
    }

    internal bool RestoreReviewPending(string missionId) =>
        Missions.TryGetValue(missionId, out var m) && RestoreJournals("review").Any(j => j.ProjectId == m.ProjectId);

    internal List<RestoreJournal> RestoreJournals(params string[] states) =>
        Db.Query("SELECT json FROM journal WHERE kind='restore'", r => Json.Deserialize<RestoreJournal>(r.GetString(0))!)
            .Where(j => states.Length == 0 || states.Contains(j.State)).ToList();

    private string? FileHash(Project p, string rel)
    {
        var full = HistoryStore.SafeTarget(p.Path, rel);
        return full is not null && File.Exists(full) && ChangeCapture.StableRead(full) is { } b ? Storage.BlobStore.Hash(b) : null;
    }

    internal void ReconcileRestores()
    {
        foreach (var j in RestoreJournals("running"))
        {
            if (!Projects.TryGetValue(j.ProjectId, out var p)) continue;
            foreach (var s in j.Steps)
            {
                var actual = FileHash(p, s.Path);
                s.Outcome = actual == s.ProposedHash ? "restored" : actual == s.OriginalHash ? "unchanged" : "changed-elsewhere";
            }
            if (j.Steps.All(s => s.Outcome == "restored"))
            {
                j.State = "done";
                FinishJournal(j);
                AddNotice(new Notice { AccountId = j.AccountId, Kind = "info", GroupKey = "restore-" + j.Id, Headline = "Restore finished", Sentence = "A restore was complete when the app closed. Every file matches the restored version." });
            }
            else if (j.Steps.All(s => s.Outcome == "unchanged"))
            {
                j.State = "aborted";
                FinishJournal(j);
                AddNotice(new Notice { AccountId = j.AccountId, Kind = "info", GroupKey = "restore-" + j.Id, Headline = "Restore did not happen", Sentence = "The app closed before any file was restored. Nothing was changed." });
            }
            else
            {
                j.State = "review";
                SaveJournal(j);
                foreach (var m in Missions.Values.Where(m => m.ProjectId == j.ProjectId && m.Status == MissionStatus.Open)) Hold(m.Id, HoldKinds.Review);
                var restored = j.Steps.Count(s => s.Outcome == "restored");
                var elsewhere = j.Steps.Where(s => s.Outcome == "changed-elsewhere").Select(s => s.Path).ToList();
                AddNotice(new Notice
                {
                    AccountId = j.AccountId, Kind = "safety", Actionable = true, GroupKey = "restore-" + j.Id,
                    Headline = "Restore was interrupted",
                    Sentence = $"{restored} of {Plural(j.Steps.Count, "file", "files")} {(restored == 1 ? "was" : "were")} restored before the app closed." +
                               (elsewhere.Count > 0 ? $" Changed by someone else since, kept as they are: {string.Join(", ", elsewhere)}." : "") +
                               " Sessions in this project wait until you choose Finish or Undo.",
                    ActionLabel = "Decide", Action = "restore-recover:" + j.Id,
                });
            }
            LogEvent("restore-recovered", j.AccountId, j.MissionId, null, new { j.Id, j.State });
        }
    }

    public OpResult ResolveInterruptedRestore(string journalId, bool finish, string? actingAccountId = null)
    {
        List<string> skipped = [];
        List<string> blocked = [];
        lock (_gate)
        {
            var j = RestoreJournals("review").FirstOrDefault(x => x.Id == journalId);
            if (j is null) return OpResult.Fail("This restore was already resolved.");
            if (actingAccountId is not null && j.AccountId != actingAccountId) return OpResult.Fail("This restore belongs to another account.");
            if (Projects.TryGetValue(j.ProjectId, out var owner) && owner.OwnerAccountId != j.AccountId) return OpResult.Fail("The project changed owner. Ask its current owner to review the files.");
            if (!Projects.TryGetValue(j.ProjectId, out var p)) return OpResult.Fail("Unknown project.");
            foreach (var s in j.Steps)
            {
                var actual = FileHash(p, s.Path);
                var (want, from) = finish ? (s.ProposedHash, s.OriginalHash) : (s.OriginalHash, s.ProposedHash);
                if (actual == want) continue;
                if (actual != from) { skipped.Add(s.Path); continue; }
                var bytes = want is null ? null : Blobs.Get(j.AccountId, want);
                if (want is not null && bytes is null) { skipped.Add(s.Path); continue; }
                try { HistoryStore.WriteAtomic(HistoryStore.SafeTarget(p.Path, s.Path)!, bytes); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { blocked.Add(s.Path); }
            }
            if (blocked.Count > 0)
            {
                SaveJournal(j);
                RescanProject(p.Id);
                return OpResult.Fail($"Could not write {string.Join(", ", blocked)}. It may be open in another program. Close it and try again; sessions in this project keep waiting.");
            }
            j.State = finish ? "finished" : "rolled-back";
            FinishJournal(j);
            foreach (var m in Missions.Values.Where(m => m.ProjectId == j.ProjectId)) Release(m.Id, HoldKinds.Review);
            foreach (var n in Notices.Values.Where(n => n.GroupKey == "restore-" + j.Id && !n.Resolved)) { n.Resolved = true; SaveNotice(n); }
            RescanProject(p.Id);
        }
        Changed();
        return OpResult.Success(message: (finish ? "Restore finished." : "Restore rolled back.") +
            (skipped.Count > 0 ? $" Left as they are because they changed elsewhere: {string.Join(", ", skipped)}." : ""));
    }
}

public sealed class RestoreJournal
{
    public string Id { get; set; } = Ids.New("rst");
    public string ProjectId { get; set; } = "";
    public string AccountId { get; set; } = "";
    public string? MissionId { get; set; }
    public DateTimeOffset Started { get; set; }
    public string State { get; set; } = "running";
    public List<RestoreStep> Steps { get; set; } = [];
}

public sealed class RestoreStep
{
    public string Path { get; set; } = "";
    public string? OriginalHash { get; set; }
    public string? ProposedHash { get; set; }
    public bool Done { get; set; }
    public string? Outcome { get; set; }
}
