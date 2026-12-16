using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Core.Domain;

public static class Dependencies
{
    public static string? ValidateLink(IReadOnlyDictionary<string, Mission> missions, string fromId, string onId)
    {
        if (fromId == onId) return "A session cannot wait for itself.";
        if (!missions.TryGetValue(onId, out var on)) return "That tab is no longer available.";
        if (!missions.TryGetValue(fromId, out var from)) return "This session no longer exists.";
        if (on.AccountId != from.AccountId) return "Dependencies stay within one account.";
        if (from.DependsOn.Any(d => d.OnMissionId == onId)) return "This dependency already exists.";
        var stack = new Stack<string>([onId]);
        var seen = new HashSet<string>();
        while (stack.Count > 0)
        {
            var cur = stack.Pop();
            if (cur == fromId) return "That link would create a circular wait.";
            if (!seen.Add(cur) || !missions.TryGetValue(cur, out var m)) continue;
            foreach (var d in m.DependsOn) stack.Push(d.OnMissionId);
        }
        return null;
    }

    public static DependencyLink Link(Mission from, Mission on, string condition = "complete", string? artifactPath = null, string? artifactHash = null, string? artifactBaseline = null)
    {
        var link = new DependencyLink
        {
            OnMissionId = on.Id,
            Condition = condition,
            ArtifactPath = artifactPath,
            ArtifactHash = artifactHash,
            ArtifactBaseline = artifactBaseline,
            ConditionRevision = on.CompletionRevision,
        };
        from.DependsOn.Add(link);
        Reevaluate(from, new Dictionary<string, Mission> { [on.Id] = on });
        return link;
    }

    public const string LeftBehind = "left-behind";

    public static List<DependencyLink> Remap(Mission source, IReadOnlyDictionary<string, string> sourceToReceived)
    {
        var result = new List<DependencyLink>();
        foreach (var d in source.DependsOn.Where(d => !d.Satisfied))
        {
            if (sourceToReceived.TryGetValue(d.OnMissionId, out var mapped))
                result.Add(new DependencyLink
                {
                    OnMissionId = mapped, Condition = d.Condition, ArtifactPath = d.ArtifactPath, ArtifactHash = d.ArtifactHash,
                    ArtifactBaseline = d.ArtifactBaseline, ConditionRevision = 0,
                });
            else
                result.Add(new DependencyLink
                {
                    OnMissionId = LeftBehind + "-" + Guid.NewGuid().ToString("N")[..8], Condition = LeftBehind,
                    Reason = "Waits for work that stayed with the previous owner · remove this wait when it is no longer needed",
                });
        }
        return result;
    }

    public static bool Reevaluate(Mission m, IReadOnlyDictionary<string, Mission> missions, Func<string, string?>? hashFile = null)
    {
        foreach (var d in m.DependsOn)
        {
            if (d.Condition == LeftBehind) { d.Satisfied = false; continue; }
            if (!missions.TryGetValue(d.OnMissionId, out var on))
            {
                d.Satisfied = false;
                d.Reason = "The session it waits for is unavailable · remap or confirm";
                continue;
            }
            switch (d.Condition)
            {
                case "artifact" when d.ArtifactPath is not null:
                    var h = hashFile?.Invoke(d.ArtifactPath);
                    d.Satisfied = h is not null && (d.ArtifactHash is not null
                        ? string.Equals(h, d.ArtifactHash, StringComparison.OrdinalIgnoreCase)
                        : !string.Equals(h, d.ArtifactBaseline, StringComparison.OrdinalIgnoreCase));
                    d.Reason = d.Satisfied ? $"{Path.GetFileName(d.ArtifactPath)} verified" : h is null ? $"Waiting for {Path.GetFileName(d.ArtifactPath)} to exist" : $"Waiting for a new version of {Path.GetFileName(d.ArtifactPath)}";
                    break;
                default:
                    var done = on.Status == MissionStatus.Completed && on.CompletionRevision > d.ConditionRevision;
                    if (on.Status is MissionStatus.Transferred or MissionStatus.Archived or MissionStatus.HandedOver)
                    {
                        d.Satisfied = false;
                        d.Reason = $"{on.DisplayName()} was {on.Status.ToString().ToLowerInvariant()} · remap or confirm";
                    }
                    else
                    {
                        d.Satisfied = done;
                        d.Reason = done ? $"{on.DisplayName()} completed" : $"Waiting for {on.DisplayName()}";
                    }
                    break;
            }
        }
        var blocked = m.DependsOn.Any(d => !d.Satisfied);
        var had = m.Holds.Contains(HoldKinds.Dependency);
        if (blocked) m.Holds.Add(HoldKinds.Dependency); else m.Holds.Remove(HoldKinds.Dependency);
        return had != blocked;
    }

    public static void Complete(Mission m, string? overrideNote)
    {
        m.Status = MissionStatus.Completed;
        m.CompletedAt = DateTimeOffset.UtcNow;
        m.CompletionRevision++;
        m.CompletedOverrideNote = overrideNote;
    }

    public static IEnumerable<(Mission Other, string Reason)> Suggest(Mission m, IEnumerable<Mission> peers)
    {
        foreach (var p in peers)
        {
            if (p.Id == m.Id || p.ProjectId != m.ProjectId || p.Status != MissionStatus.Open) continue;
            var overlap = m.KnownFiles.Intersect(p.KnownFiles, StringComparer.OrdinalIgnoreCase).Take(3).ToList();
            if (overlap.Count > 0) yield return (p, "Both touch " + string.Join(", ", overlap.Select(Path.GetFileName)));
        }
    }
}
