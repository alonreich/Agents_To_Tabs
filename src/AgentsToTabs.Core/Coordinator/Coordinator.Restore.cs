using AgentsToTabs.Core.History;
using AgentsToTabs.Core.Model;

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
                    var tab = Missions.TryGetValue(res.MissionId, out var om) ? $"Tab {om.TabNumber}" : "Another session";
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
            var expires = Now.AddHours(Settings.RetentionHours);
            var done = new List<(string Path, string? Recovery)>();
            foreach (var i in items)
            {
                var (ok, msg, recovery) = History.ApplyRestore(i.Preview, p.Path, i.Net, expires);
                if (!ok)
                {
                    var unrolled = done.AsEnumerable().Reverse().Where(x => !History.RevertRestore(i.Net.AccountId, p.Path, x.Path, x.Recovery)).Select(x => x.Path).ToList();
                    RescanProject(p.Id);
                    return OpResult.Fail(unrolled.Count == 0
                        ? $"Stopped at {i.Preview.Path}: {msg} Nothing was changed: the {done.Count} file(s) restored before it were put back."
                        : $"Stopped at {i.Preview.Path}: {msg} These files could not be put back and are restored: {string.Join(", ", unrolled)}. Each restore can be undone from the timeline.");
                }
                done.Add((i.Preview.Path, recovery));
            }
            RescanProject(p.Id);
            return OpResult.Success(message: $"Restored {done.Count} file(s). Each restoration can be undone from the timeline.");
        }
        finally { EndRestore(token); }
    }
}
