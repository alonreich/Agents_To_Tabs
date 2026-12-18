using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Core.Coordinator;

public sealed record ShipPlan(string Folder, string Branch, List<string> Files, string? Remote, bool CanPullRequest, string Title, bool OnMainBranch, bool IsCopy);

public sealed partial class Coordinator
{
    public string? CopyOffer(string accountId, string folder)
    {
        lock (_gate)
        {
            if (!Settings.OfferOwnCopy) return null;
            var key = folder.TrimEnd('\\', '/');
            var busy = Missions.Values.Any(m => m.AccountId == accountId && m.Status == MissionStatus.Open && Projects.TryGetValue(m.ProjectId, out var p)
                && string.Equals(p.Path.TrimEnd('\\', '/'), key, StringComparison.OrdinalIgnoreCase) && Workspace(accountId).Tabs.Any(t => t.MissionId == m.Id));
            if (!busy) return null;
        }
        return GitOps.TopLevel(folder);
    }

    public (string Path, string Branch) PlanCopy(string top) => GitOps.PlanWorktree(top, Now);

    public OpResult NewSessionInCopy(string accountId, string top, string path, string branch, Priority priority, PermissionMode? mode, string? title = null, bool start = true)
    {
        var add = GitOps.AddWorktree(top, path, branch);
        if (!add.Ok) return OpResult.Fail("Could not create the separate copy: " + add.Problem);
        var r = NewSession(accountId, path, priority, mode, title, start);
        if (!r.Ok || r.Id is null) return r;
        lock (_gate)
        {
            if (Missions.TryGetValue(r.Id, out var m)) { m.WorktreeOf = top; m.WorktreeBranch = branch; SaveMission(m); }
            LogEvent("worktree.add", accountId, r.Id, null, new { branch });
        }
        Changed();
        return OpResult.Success(r.Id, $"This session works in its own copy on branch {branch}. Your folder is unchanged.");
    }

    private OpResult? GitTarget(string missionId, out Mission m, out string folder)
    {
        lock (_gate)
        {
            m = Missions.GetValueOrDefault(missionId)!;
            folder = "";
            if (m is null) return OpResult.Fail("This session no longer exists.");
            if (m.AccountId != ActiveAccountId) return OpResult.Fail("Switch to this session's account first.");
            folder = Projects[m.ProjectId].Path;
            if (!GitOps.IsRepo(folder)) return OpResult.Fail("This project folder is not a Git repository.");
            if (RunFor(m.Id) is { State: RunState.Busy or RunState.Opening or RunState.AwaitingInput }) return OpResult.Fail("Claude is still working in this session. Wait until it finishes.");
            return null;
        }
    }

    public OpResult ShipPreview(string missionId)
    {
        if (GitTarget(missionId, out var m, out var folder) is { } refused) return refused;
        var st = GitOps.Status(folder);
        if (st is null) return OpResult.Fail("Git could not read this folder.");
        var plan = new ShipPlan(folder, st.Branch, st.Files.Take(200).ToList(), st.Remote, st.Remote is not null && GitOps.HasGh(),
            m.Title == TitleDeriver.Neutral ? "" : m.Title, st.Branch is "main" or "master", m.WorktreeOf is not null);
        return new(true, null, null, new { plan.Folder, plan.Branch, plan.Files, more = Math.Max(0, st.Files.Count - 200), plan.Remote, plan.CanPullRequest, plan.Title, plan.OnMainBranch, plan.IsCopy, ahead = st.Ahead });
    }

    public OpResult Ship(string missionId, string message, bool push, bool pullRequest)
    {
        message = (message ?? "").Trim();
        if (message.Length == 0) return OpResult.Fail("Write a commit message first.");
        if (message.Length > 5000) return OpResult.Fail("The commit message is too long.");
        if (GitTarget(missionId, out var m, out var folder) is { } refused) return refused;
        var st = GitOps.Status(folder);
        if (st is null) return OpResult.Fail("Git could not read this folder.");
        var steps = new List<string>();
        if (st.Files.Count > 0)
        {
            var c = GitOps.Commit(folder, message);
            if (!c.Ok) return OpResult.Fail("Commit failed: " + c.Problem);
            steps.Add($"Committed {st.Files.Count} file(s) on {st.Branch}");
        }
        else if (!push && !pullRequest) return OpResult.Fail("There is nothing to commit.");
        string? url = null;
        if (push || pullRequest)
        {
            if (st.Remote is null) return new(false, string.Join(". ", steps.Append("Not pushed: this repository has no remote")) + ".");
            var p = GitOps.Push(folder, st.Remote, st.Branch);
            if (!p.Ok) return new(false, string.Join(". ", steps.Append("Push failed: " + p.Problem)) + ".");
            steps.Add($"Pushed to {st.Remote}/{st.Branch}");
        }
        if (pullRequest)
        {
            var pr = GitOps.CreatePullRequest(folder);
            if (!pr.Ok) return new(false, string.Join(". ", steps.Append("Pull request failed: " + pr.Problem)) + ".");
            url = pr.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault(l => l.Trim().StartsWith("https://", StringComparison.Ordinal))?.Trim();
            steps.Add("Opened a pull request");
        }
        lock (_gate) LogEvent("ship", m.AccountId, m.Id, null, new { push, pullRequest, files = st.Files.Count });
        Changed();
        return new(true, string.Join(". ", steps) + ".", null, new { url });
    }

    public OpResult RemoveCopy(string missionId)
    {
        string top, path;
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m) || m.WorktreeOf is null) return OpResult.Fail("This session does not have its own copy.");
            if (m.AccountId != ActiveAccountId) return OpResult.Fail("Switch to this session's account first.");
            if (RunFor(m.Id) is not null) return OpResult.Fail("Stop Claude in this session first.");
            top = m.WorktreeOf;
            path = Projects[m.ProjectId].Path;
        }
        if (!Directory.Exists(path)) return OpResult.Fail("The copy is already gone.");
        var r = GitOps.RemoveWorktree(top, path);
        if (!r.Ok) return OpResult.Fail("Git kept the copy: " + r.Problem + " Commit or discard its changes first.");
        lock (_gate)
        {
            var m = Missions[missionId];
            LogEvent("worktree.remove", m.AccountId, m.Id, null, new { branch = m.WorktreeBranch });
        }
        Changed();
        return OpResult.Success(null, $"The copy was removed. Branch {Missions[missionId].WorktreeBranch} is kept.");
    }
}
