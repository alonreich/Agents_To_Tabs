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
                "draft" => Drafts.TryGetValue(id, out var d) ? d.AccountId == accountId
                    : Queue.Values.FirstOrDefault(q => q.DraftId == id) is { } sent && Missions.TryGetValue(sent.MissionId, out var sm) && sm.AccountId == accountId,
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
            if (viewId is null) return run is null || run.Lease.Views.Count == 0 ? null : "Open this session's tab to do this.";
            var view = Workspaces[accountId].Tabs.First(t => t.ViewId == viewId);
            return ViewIsControllerLocked(view) ? null : "This view is a mirror. Take Control first.";
        }
    }

    internal bool ViewIsControllerLocked(WorkspaceView v) =>
        RunFor(v.MissionId) is { } run ? run.Lease.IsController(v.ViewId) : v.Role != ViewRole.Mirror;

    public static readonly IReadOnlySet<string> MissionMutations = new HashSet<string>
    {
        "stop", "complete", "mode", "stopProcess", "startProcess", "resumeQueue", "confirmStopped", "reopenMission", "waitFor", "removeWait",
        "archive", "rename", "note", "memo.start", "memo.stop", "memo.delete", "priority", "autoResume", "clearReview", "handover.notes", "restoreApply", "restoreSet.apply", "checkpoint.create",
        "checkpoint.apply", "reorderQueue", "saveDraft", "discardDraft", "resolveConflict", "openNpp", "editQueued", "cancelQueued",
        "resolveDelivery", "restoreQueued", "submit", "answer", "setModel", "stopEdit.resume", "stopEdit.cancel", "retryStart", "external.confirmClosed",
    };

    public string? MissionOf(string? missionId, string? draftId, string? queueId, long? changeId, string? checkpointId)
    {
        lock (_gate)
        {
            if (missionId is not null) return missionId;
            if (draftId is not null) return Drafts.TryGetValue(draftId, out var d) ? d.MissionId : Queue.Values.FirstOrDefault(q => q.DraftId == draftId)?.MissionId;
            if (queueId is not null) return Queue.TryGetValue(queueId, out var q) ? q.MissionId : null;
            if (changeId is { } cid) return History.Get(cid)?.MissionId;
            if (checkpointId is not null) return Db.Get<Checkpoint>("checkpoint", checkpointId)?.MissionId;
            return null;
        }
    }

    public string? MutationProblem(string accountId, string name, string? missionId, string? viewId)
    {
        if (!MissionMutations.Contains(name)) return null;
        if (missionId is null) return "This item no longer exists. Nothing was changed.";
        return ControlProblem(accountId, missionId, viewId);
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
