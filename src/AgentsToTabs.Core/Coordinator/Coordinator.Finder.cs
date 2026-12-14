using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Core.Coordinator;

/// <summary>One row of the session finder. Covers managed missions and sessions started outside, across all accounts.</summary>
public sealed record FinderResult(
    string Kind, string Id, string Title, string Folder, string FullPath, string State, DateTimeOffset LastActive, bool Pinned,
    int Queued, string? Preview, double Score, int? TabNumber, string? OpenViewId,
    string AccountId, string AccountAlias, string AccountColor, string? AccountEmail, bool CanResume, string? Note);

public sealed partial class Coordinator
{
    private readonly Dictionary<string, (DateTimeOffset At, List<ExternalSession> Sessions)> _externalCache = new();

    private List<ExternalSession> DiscoverCached(string? configDir)
    {
        var key = configDir ?? "";
        if (_externalCache.TryGetValue(key, out var c) && DateTimeOffset.UtcNow - c.At < TimeSpan.FromSeconds(15)) return c.Sessions;
        var list = ExternalSessions.Discover(configDir, 500);
        _externalCache[key] = (DateTimeOffset.UtcNow, list);
        return list;
    }

    /// <summary>
    /// Sessions from every account, newest first (by score when searching). Sessions of other accounts are listed with
    /// their account so the owner can resume them; opening one switches to that account.
    /// </summary>
    public List<FinderResult> Search(string? activeAccountId, string query, string filter, out int unverifiedExternal)
    {
        unverifiedExternal = 0;
        var results = new List<FinderResult>();
        var q = (query ?? "").Trim().ToLowerInvariant();
        lock (_gate)
        {
            var hidden = Settings.HiddenSessionIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var labels = TabLabels.Compute(Projects.Values.Select(p => p.Path).Distinct().ToList());
            // The "archived" filter lists only sessions removed from the list, so they can be found and restored.
            var archivedOnly = filter == "archived";
            foreach (var m in Missions.Values.Where(m => archivedOnly
                         ? m.Status == MissionStatus.Archived
                         : m.Status != MissionStatus.Archived && !hidden.Contains(m.ConversationId)))
            {
                if (!Accounts.TryGetValue(m.AccountId, out var acc)) continue;
                var p = Projects[m.ProjectId];
                var run = RunFor(m.Id);
                var state = StateLabel(m, run);
                if (!archivedOnly && !FilterMatch(filter, m, run, state)) continue;
                var label = labels.GetValueOrDefault(p.Path) ?? p.Path;
                var score = Score(q, m.Title, label, m.KnownFiles, m.PromptKeywords, m.Pinned, m.LastActive);
                if (q.Length > 0 && score <= 0) continue;
                var view = Workspace(m.AccountId).Tabs.FirstOrDefault(t => t.MissionId == m.Id);
                var queued = Queue.Values.Count(x => x.MissionId == m.Id && QueueMachine.IsPending(x.State));
                results.Add(new("mission", m.Id, m.Title, label, p.Path, state, m.LastActive, m.Pinned, queued,
                    m.Activity.Length > 0 ? m.Activity : null, score, m.TabNumber, view?.ViewId,
                    acc.Id, acc.Alias, acc.Color, acc.Email, true, null));
            }
            if (Settings.ExternalDiscovery && filter is "all" or "external" or "recent")
            {
                var known = Missions.Values.Select(m => m.ConversationId).ToHashSet(StringComparer.OrdinalIgnoreCase);
                // Each profile folder is scanned once; the regular login and API keys share the default folder.
                foreach (var acc in Accounts.Values.OrderBy(a => a.Id == activeAccountId ? 0 : 1)
                             .GroupBy(a => a.Kind == AccountKind.ExistingLogin ? "" : a.ConfigDir ?? "").Select(g => g.First()))
                {
                    var configDir = acc.Kind == AccountKind.ExistingLogin ? null : acc.ConfigDir;
                    var profileUuid = ExternalSessions.ProfileAccountUuid(configDir);
                    foreach (var s in DiscoverCached(configDir))
                    {
                        if (s.Cwd is null || known.Contains(s.SessionId) || hidden.Contains(s.SessionId)) continue;
                        // Ownership: verified when the transcript names this profile's account; older transcripts
                        // without an owner can still be resumed by the profile they live in.
                        var mismatch = profileUuid is not null && s.OwnerAccountUuid is not null &&
                                       !s.OwnerAccountUuid.Equals(profileUuid, StringComparison.OrdinalIgnoreCase);
                        if (mismatch) unverifiedExternal++;
                        var title = TitleDeriver.Derive(s.FirstPrompt);
                        var score = Score(q, title, s.Cwd, [], TitleDeriver.Keywords(s.FirstPrompt ?? ""), false, s.LastWrite);
                        if (q.Length > 0 && score <= 0) continue;
                        var note = mismatch ? "Started by a different sign-in" : s.PossiblyActive ? "May be open in another terminal" : null;
                        results.Add(new("external", s.SessionId, title, TabLabels.Compute([s.Cwd]).Values.First(), s.Cwd,
                            "Started outside", s.LastWrite, false, 0, s.FirstPrompt is null ? null : Bound(s.FirstPrompt, 160), score, null, null,
                            acc.Id, acc.Alias, acc.Color, acc.Email, !mismatch && !s.PossiblyActive, note));
                    }
                }
            }
        }
        return results
            .OrderByDescending(r => q.Length == 0 ? r.LastActive.ToUnixTimeSeconds() : r.Score)
            .ThenByDescending(r => r.LastActive)
            .Take(1000).ToList();
    }

    /// <summary>
    /// Removes a session from the list. A managed session is archived and its tabs closed; Claude Code keeps its own
    /// transcript, so the conversation id is also hidden from the "started outside" list. Nothing is deleted from disk.
    /// </summary>
    public OpResult RemoveFromList(string kind, string id)
    {
        string conversationId;
        lock (_gate)
        {
            if (kind == "mission")
            {
                if (!Missions.TryGetValue(id, out var m)) return OpResult.Fail("Unknown session.");
                if (RunFor(id) is { Live: true }) return OpResult.Fail("Stop the session first.");
                m.Status = MissionStatus.Archived;
                SaveMission(m);
                var ws = Workspace(m.AccountId);
                ws.Tabs.RemoveAll(t => t.MissionId == id);
                ws.ClosedStack.RemoveAll(t => t.MissionId == id);
                if (ws.ActiveViewId is not null && ws.Tabs.All(t => t.ViewId != ws.ActiveViewId)) ws.ActiveViewId = ws.Tabs.FirstOrDefault()?.ViewId;
                SaveWorkspace(ws);
                conversationId = m.ConversationId;
            }
            else conversationId = id;
            _externalCache.Clear();
        }
        UpdateSettings(s => { if (!s.HiddenSessionIds.Contains(conversationId)) s.HiddenSessionIds.Add(conversationId); });
        return OpResult.Success(message: "Removed from the list. Claude Code still keeps its own copy of the conversation.");
    }
}
