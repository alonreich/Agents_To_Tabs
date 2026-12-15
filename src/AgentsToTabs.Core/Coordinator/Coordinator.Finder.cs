using System.Text.Json;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Core.Coordinator;

public sealed record FinderResult(
    string Kind, string Id, string Title, string Folder, string FullPath, string State, DateTimeOffset LastActive, bool Pinned,
    int Queued, string? Preview, double Score, int? TabNumber, string? OpenViewId,
    string AccountId, string AccountAlias, string AccountColor, string? AccountEmail, bool CanResume, string? Note, string? UserNote = null);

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

    public List<FinderResult> Search(string? activeAccountId, string query, string filter, out int unverifiedExternal)
    {
        unverifiedExternal = 0;
        var results = new List<FinderResult>();
        var q = (query ?? "").Trim().ToLowerInvariant();
        lock (_gate)
        {
            var hidden = Settings.HiddenSessionIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var labels = TabLabels.Compute(Projects.Values.Select(p => p.Path).Distinct().ToList());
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
                var score = Score(q, m.UserNote.Length > 0 ? m.Title + " " + m.UserNote : m.Title, label, m.KnownFiles, m.PromptKeywords, m.Pinned, m.LastActive);
                if (q.Length > 0 && score <= 0) continue;
                var view = Workspace(m.AccountId).Tabs.FirstOrDefault(t => t.MissionId == m.Id);
                var queued = Queue.Values.Count(x => x.MissionId == m.Id && QueueMachine.IsPending(x.State));
                results.Add(new("mission", m.Id, m.Title, label, p.Path, state, m.LastActive, m.Pinned, queued,
                    m.Activity.Length > 0 ? m.Activity : null, score, m.TabNumber, view?.ViewId,
                    acc.Id, acc.Alias, acc.Color, acc.Email, true, null, m.UserNote.Length > 0 ? m.UserNote : null));
            }
            if (Settings.ExternalDiscovery && filter is "all" or "external" or "recent")
            {
                var known = Missions.Values.Select(m => m.ConversationId).ToHashSet(StringComparer.OrdinalIgnoreCase);
                foreach (var acc in Accounts.Values.OrderBy(a => a.Id == activeAccountId ? 0 : 1)
                             .GroupBy(a => a.Kind == AccountKind.ExistingLogin ? "" : a.ConfigDir ?? "").Select(g => g.First()))
                {
                    var configDir = acc.Kind == AccountKind.ExistingLogin ? null : acc.ConfigDir;
                    var profileUuid = ExternalSessions.ProfileAccountUuid(configDir);
                    foreach (var s in DiscoverCached(configDir))
                    {
                        if (s.Cwd is null || known.Contains(s.SessionId) || hidden.Contains(s.SessionId)) continue;
                        var ownership = ExternalSessions.Ownership(profileUuid, s.OwnerAccountUuid);
                        var mismatch = ownership != "verified";
                        var quiet = ExternalSessions.Quiet(s.LastWrite, DateTimeOffset.UtcNow);
                        if (mismatch) unverifiedExternal++;
                        var title = s.Title ?? TitleDeriver.Derive(s.FirstPrompt);
                        var score = Score(q, title, s.Cwd, [], TitleDeriver.Keywords(s.FirstPrompt ?? ""), false, s.LastWrite);
                        if (q.Length > 0 && score <= 0) continue;
                        var note = ownership == "different" ? "Started by a different sign-in · can only be opened as a copy"
                            : ownership == "unknown" ? "Owner unknown · can only be opened as a copy"
                            : !quiet ? "May be open in another terminal · can only be opened as a copy" : null;
                        results.Add(new("external", s.SessionId, title, TabLabels.Compute([s.Cwd]).Values.First(), s.Cwd,
                            "Started outside", s.LastWrite, false, 0, s.FirstPrompt is null ? null : Bound(s.FirstPrompt, 160), score, null, null,
                            acc.Id, acc.Alias, acc.Color, acc.Email, !mismatch && quiet, note));
                    }
                }
            }
        }
        return results
            .OrderByDescending(r => q.Length == 0 ? r.LastActive.ToUnixTimeSeconds() : r.Score)
            .ThenByDescending(r => r.LastActive)
            .Take(1000).ToList();
    }

    public const int SummaryBytes = 256 * 1024;

    public string? SessionSummary(string kind, string id)
    {
        string? path = null;
        lock (_gate)
        {
            if (kind == "mission")
            {
                if (Missions.TryGetValue(id, out var m) && Accounts.TryGetValue(m.AccountId, out var acc)) path = TranscriptFor(m, acc);
            }
            else if (kind == "external")
                path = _externalCache.Values.SelectMany(c => c.Sessions).FirstOrDefault(x => string.Equals(x.SessionId, id, StringComparison.OrdinalIgnoreCase))?.TranscriptPath;
        }
        return path is null ? null : SummaryFrom(ReadHistory(path, SummaryBytes));
    }

    internal static string? SummaryFrom(IEnumerable<string> history)
    {
        string? lastAssistant = null, lastUser = null;
        foreach (var line in history)
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                var type = r.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                if (type is not ("user" or "assistant") || !r.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object || !msg.TryGetProperty("content", out var content)) continue;
                var text = content.ValueKind == JsonValueKind.String ? content.GetString()
                    : content.ValueKind == JsonValueKind.Array ? string.Join("\n", content.EnumerateArray()
                        .Where(b => b.ValueKind == JsonValueKind.Object && b.TryGetProperty("type", out var bt) && bt.GetString() == "text" && b.TryGetProperty("text", out var tx) && tx.ValueKind == JsonValueKind.String)
                        .Select(b => b.GetProperty("text").GetString())) : null;
                if (string.IsNullOrWhiteSpace(text)) continue;
                if (type == "assistant") lastAssistant = text; else if (!text.TrimStart().StartsWith('<')) lastUser = text;
            }
            catch (JsonException) { }
        }
        var source = lastAssistant ?? lastUser;
        if (source is null) return null;
        var lines = source.Split('\n').Select(x => x.Trim().TrimStart('#', '>', '-', '*', ' ').Replace("**", "").Replace("`", "").Trim()).Where(x => x.Length > 0).ToList();
        if (lines.Count == 0) return null;
        var joined = string.Join("\n", lines.TakeLast(3).Select(x => Bound(x, 160)));
        return joined.Length <= 300 ? joined : joined[..300] + "…";
    }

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
