using System.Text.Json;

namespace AgentsToTabs.Core.Domain;

public static class RequestSchema
{
    private static readonly Dictionary<string, string[]> Required = new(StringComparer.Ordinal)
    {
        ["saveDraft"] = ["draftId"], ["submit"] = ["viewId"], ["attach.add"] = ["missionId"], ["liveChanges"] = ["missionId"], ["resolveConflict"] = ["draftId"], ["draftConflict"] = ["draftId"],
        ["openMission"] = ["missionId"], ["note"] = ["missionId"], ["memo.start"] = ["missionId"], ["memo.stop"] = ["missionId"], ["memo.play"] = ["missionId"], ["memo.delete"] = ["missionId"], ["attention"] = ["kind"], ["complete"] = ["missionId"], ["waitFor"] = ["missionId", "onMissionId"],
        ["history"] = ["missionId"], ["finder.summary"] = ["kind", "id"], ["setModel"] = ["missionId"], ["accounts.rename"] = ["accountId"], ["accounts.signin"] = ["accountId"], ["accounts.signinInput"] = ["accountId"], ["accounts.signinCancel"] = ["accountId"], ["accounts.authStatus"] = ["accountId"], ["answer"] = ["missionId", "viewId", "requestId"], ["mode"] = ["missionId"], ["stop"] = ["missionId"], ["retryStart"] = ["missionId"],
        ["accounts.openLogin"] = ["accountId"], ["usage.refresh"] = ["accountId"], ["accounts.switch"] = ["accountId"], ["accounts.remove"] = ["accountId"], ["accounts.removalPlan"] = ["accountId"],
        ["projects.release"] = ["projectId"], ["reclaim"] = ["projectId"], ["grants.add"] = ["projectId"], ["grants.revoke"] = ["projectId"],
        ["restore.recover"] = ["journalId"], ["handover.open"] = ["projectId"],
        ["session.undoDelete"] = ["token"], ["risk.accept"] = ["kind"], ["updates.skip"] = ["component", "version"], ["updates.dismiss"] = ["component"], ["updates.install"] = ["component"],
        ["notices.resolve"] = ["id"], ["recipes.save"] = ["text"], ["recipes.delete"] = ["id"], ["ship.preview"] = ["missionId"], ["ship.run"] = ["missionId", "message"], ["ship.openPullRequest"] = ["missionId"], ["worktree.remove"] = ["missionId"], ["drafts.flushed"] = ["token"], ["snapshot"] = ["runId"],
        ["grammar.projectWords"] = ["missionId"], ["revise"] = ["missionId", "text"], ["revise.cancel"] = ["missionId"],
    };

    public static IReadOnlyCollection<string> Names => Required.Keys;

    public static string? Missing(string name, JsonElement args)
    {
        if (!Required.TryGetValue(name, out var fields)) return null;
        foreach (var f in fields)
            if (args.ValueKind != JsonValueKind.Object || !args.TryGetProperty(f, out var v) || v.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(v.GetString()))
                return f;
        return null;
    }

    public static bool SwitchesAccount(string name) => name is "accounts.switch" or "finder.open" or "accounts.add" or "accounts.remove" or "state";
}
