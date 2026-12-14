using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Core.Domain;

/// <summary>
/// Mission dependencies (Wait for Tab). Rejects self-links and cycles, including across chains.
/// All confirmed prerequisites are required. A model's claim, inactivity or end of response never releases.
/// </summary>
public static class Dependencies
{
    public static string? ValidateLink(IReadOnlyDictionary<string, Mission> missions, string fromId, string onId)
    {
        if (fromId == onId) return "A mission cannot wait for itself.";
        if (!missions.TryGetValue(onId, out var on)) return "That tab is no longer available.";
        if (!missions.TryGetValue(fromId, out var from)) return "Unknown mission.";
        if (on.AccountId != from.AccountId) return "Dependencies stay within one account.";
        if (from.DependsOn.Any(d => d.OnMissionId == onId)) return "This dependency already exists.";
        // Would adding from → on create a path on → ... → from?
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

    public static DependencyLink Link(Mission from, Mission on, string condition = "complete", string? artifactPath = null, string? artifactHash = null)
    {
        var link = new DependencyLink
        {
            OnMissionId = on.Id,
            Condition = condition,
            ArtifactPath = artifactPath,
            ArtifactHash = artifactHash,
            ConditionRevision = on.CompletionRevision,
        };
        from.DependsOn.Add(link);
        Reevaluate(from, new Dictionary<string, Mission> { [on.Id] = on });
        return link;
    }

    /// <summary>
    /// Re-evaluates each link against the blocker's current state. Returns true when the dependency hold
    /// state changed. A completion counts only when it is newer than the link's recorded revision.
    /// </summary>
    public static bool Reevaluate(Mission m, IReadOnlyDictionary<string, Mission> missions, Func<string, string?>? hashFile = null)
    {
        foreach (var d in m.DependsOn)
        {
            if (!missions.TryGetValue(d.OnMissionId, out var on))
            {
                d.Satisfied = false;
                d.Reason = "Blocking mission is unavailable · remap or confirm";
                continue;
            }
            switch (d.Condition)
            {
                case "artifact" when d.ArtifactPath is not null:
                    var h = hashFile?.Invoke(d.ArtifactPath);
                    d.Satisfied = h is not null && (d.ArtifactHash is null || string.Equals(h, d.ArtifactHash, StringComparison.OrdinalIgnoreCase));
                    d.Reason = d.Satisfied ? "Artifact verified" : "Waiting for verified artifact";
                    break;
                default:
                    var done = on.Status == MissionStatus.Completed && on.CompletionRevision > d.ConditionRevision;
                    if (on.Status is MissionStatus.Transferred or MissionStatus.Archived or MissionStatus.HandedOver)
                    {
                        d.Satisfied = false;
                        d.Reason = $"Tab {on.TabNumber} was {on.Status.ToString().ToLowerInvariant()} · remap or confirm";
                    }
                    else
                    {
                        d.Satisfied = done;
                        d.Reason = done ? $"Tab {on.TabNumber} completed" : $"Waiting for Tab {on.TabNumber}";
                    }
                    break;
            }
        }
        var blocked = m.DependsOn.Any(d => !d.Satisfied);
        var had = m.Holds.Contains(HoldKinds.Dependency);
        if (blocked) m.Holds.Add(HoldKinds.Dependency); else m.Holds.Remove(HoldKinds.Dependency);
        return had != blocked;
    }

    /// <summary>Marks a mission complete (verified or user override). Bumps the revision so a stale event cannot release twice.</summary>
    public static void Complete(Mission m, string? overrideNote)
    {
        m.Status = MissionStatus.Completed;
        m.CompletedAt = DateTimeOffset.UtcNow;
        m.CompletionRevision++;
        m.CompletedOverrideNote = overrideNote;
    }

    /// <summary>Suggests links when known files overlap. Requires user confirmation.</summary>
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
