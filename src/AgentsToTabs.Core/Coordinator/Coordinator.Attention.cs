using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Core.Coordinator;

public sealed record AttentionItem(string MissionId, string ViewId, string Title, string? RequestId, string? Tool, string? Question, bool Waiting, bool Busy);

public sealed partial class Coordinator
{
    public IReadOnlyList<AttentionItem> AttentionItems()
    {
        lock (_gate)
        {
            if (ActiveAccountId is not { } acc) return [];
            var list = new List<AttentionItem>();
            foreach (var t in Workspace(acc).Tabs)
            {
                if (!Missions.TryGetValue(t.MissionId, out var m) || m.Status != MissionStatus.Open) continue;
                var run = RunFor(m.Id);
                var ask = run?.PendingAsk;
                var title = string.IsNullOrWhiteSpace(m.Title) ? "Session " + m.TabNumber : m.Title!;
                list.Add(new AttentionItem(m.Id, t.ViewId, title, ask?.RequestId, ask?.Tool, ask?.Question ?? run?.PendingQuestion,
                    ask is not null || run?.State == RunState.AwaitingInput || run?.PendingQuestion is not null, run?.Busy ?? false));
            }
            return list;
        }
    }

    public OpResult AnswerFromNotification(string missionId, string requestId, bool allow)
    {
        string? viewId;
        long gen;
        lock (_gate)
        {
            var run = RunFor(missionId);
            if (run?.PendingAsk is not { } ask || ask.RequestId != requestId) return OpResult.Fail("This question was already answered or withdrawn.");
            if (ask.Tool == "AskUserQuestion") return OpResult.Fail("Open the session to answer this question.");
            viewId = run.Lease.ControllerViewId;
            gen = run.Lease.Generation;
            if (viewId is null) return OpResult.Fail("Open the session to answer.");
        }
        return AnswerAsk(missionId, viewId, gen, Guid.NewGuid().ToString("N"), requestId, allow, default, allow ? null : "The user denied this from a Windows notification.");
    }

    public IReadOnlyList<string> RecentProjectPaths(int max)
    {
        lock (_gate)
        {
            if (ActiveAccountId is not { } acc) return [];
            return [.. Missions.Values.Where(m => m.AccountId == acc && Projects.ContainsKey(m.ProjectId) && Projects[m.ProjectId].OwnerAccountId == acc)
                .GroupBy(m => m.ProjectId).Select(g => (path: Projects[g.Key].Path, last: g.Max(m => m.LastActive)))
                .OrderByDescending(x => x.last).Select(x => x.path).Where(Directory.Exists).Take(max)];
        }
    }
}

public sealed record AttentionEvent(string Kind, AttentionItem Item);

public sealed class AttentionTracker
{
    private Dictionary<string, AttentionItem> _last = [];
    private bool _primed;

    public IReadOnlyList<AttentionEvent> Update(IReadOnlyList<AttentionItem> now)
    {
        var events = new List<AttentionEvent>();
        var next = now.GroupBy(i => i.MissionId).ToDictionary(g => g.Key, g => g.First());
        if (_primed)
        {
            foreach (var (id, item) in next)
            {
                var prev = _last.GetValueOrDefault(id);
                if (item.Waiting && (prev is null || !prev.Waiting || prev.RequestId != item.RequestId)) events.Add(new("needs", item));
                else if (!item.Waiting && prev is { Waiting: true }) events.Add(new("cleared", item));
                if (prev is { Busy: true } && !item.Busy && !item.Waiting) events.Add(new("done", item));
            }
            foreach (var (id, prev) in _last)
                if (!next.ContainsKey(id) && prev.Waiting) events.Add(new("cleared", prev));
        }
        _last = next;
        _primed = true;
        return events;
    }

    public int Waiting => _last.Values.Count(i => i.Waiting);
    public bool AnyBusy => _last.Values.Any(i => i.Busy);
}
