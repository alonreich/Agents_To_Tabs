using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Core.Coordinator;

public sealed partial class Coordinator
{
    public bool BelongsTo(string accountId, string kind, string id)
    {
        lock (_gate)
        {
            if (string.IsNullOrEmpty(id)) return false;
            return kind switch
            {
                "mission" => Missions.TryGetValue(id, out var m) && m.AccountId == accountId,
                "queue" => Queue.TryGetValue(id, out var q) && Missions.TryGetValue(q.MissionId, out var qm) && qm.AccountId == accountId,
                "draft" => Drafts.TryGetValue(id, out var d) && d.AccountId == accountId,
                "view" => Workspaces.TryGetValue(accountId, out var w) && w.Tabs.Any(t => t.ViewId == id),
                "card" => Cards.TryGetValue(id, out var c) && c.AccountId == accountId,
                "notice" => Notices.TryGetValue(id, out var n) && n.AccountId == accountId,
                "project" => Projects.TryGetValue(id, out var p) && (p.OwnerAccountId == accountId || Missions.Values.Any(x => x.ProjectId == id && x.AccountId == accountId)),
                "change" => long.TryParse(id, out var cid) && History.Get(cid) is { } ch && ch.AccountId == accountId,
                "checkpoint" => Db.Get<Checkpoint>("checkpoint", id) is { } cp && cp.AccountId == accountId,
                _ => false,
            };
        }
    }

    public string? ControlProblem(string accountId, string missionId, string? viewId)
    {
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m) || m.AccountId != accountId) return "This session belongs to another account.";
            if (viewId is not null)
            {
                if (!Workspaces.TryGetValue(accountId, out var w) || w.Tabs.FirstOrDefault(t => t.ViewId == viewId) is not { } v) return "This tab is no longer open.";
                if (v.MissionId != missionId) return "This tab shows a different session. Nothing was changed.";
            }
            var run = RunFor(missionId);
            if (run is null) return null;
            if (viewId is null) return run.Lease.Views.Count == 0 ? null : "Open this session's tab to do this.";
            return run.Lease.IsController(viewId) ? null : "This view is a live mirror. Take Control first.";
        }
    }

    public string? RunAccount(string runId) => Runs.TryGetValue(runId, out var r) ? r.AccountId : null;

    public string? DraftControlProblem(string accountId, string draftId, string? viewId)
    {
        string missionId;
        lock (_gate)
        {
            if (!Drafts.TryGetValue(draftId, out var d) || d.AccountId != accountId) return "This draft belongs to another account.";
            missionId = d.MissionId;
        }
        return ControlProblem(accountId, missionId, viewId);
    }

    public string? QueueControlProblem(string accountId, string queueId, string? viewId)
    {
        string missionId;
        lock (_gate)
        {
            if (!Queue.TryGetValue(queueId, out var q)) return "This queued prompt no longer exists.";
            missionId = q.MissionId;
        }
        return ControlProblem(accountId, missionId, viewId);
    }
}
