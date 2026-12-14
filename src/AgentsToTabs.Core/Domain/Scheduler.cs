using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Core.Domain;

public sealed record Candidate(
    string MissionId,
    string ProjectId,
    Priority Priority,
    DateTimeOffset WaitingSince,
    IReadOnlyCollection<string> Holds,
    bool RunReady);

public sealed record ScheduleDecision(string MissionId, DateTimeOffset NotBefore, string Reason);

/// <summary>
/// Orders eligible waiting work by priority, then waiting time (FIFO among equals). Reserves a turn for
/// long-waiting low-priority work so a stream of new jobs cannot starve it. Staggers independent
/// projects and limits parallel starts. Visibility never changes eligibility.
/// </summary>
public sealed class Scheduler
{
    public TimeSpan Stagger { get; set; } = TimeSpan.FromSeconds(3);
    public int MaxConcurrentStarts { get; set; } = 3;
    public TimeSpan StarvationLimit { get; set; } = TimeSpan.FromMinutes(10);
    public int HigherStartsBeforeLowTurn { get; set; } = 4;

    private int _higherStartsSinceLow;

    public static int Rank(Priority p) => (int)p;

    public List<Candidate> Order(IEnumerable<Candidate> candidates, DateTimeOffset now)
    {
        var eligible = candidates.Where(c => c.Holds.Count == 0 && c.RunReady).ToList();
        var ordered = eligible
            .OrderBy(c => Rank(c.Priority))
            .ThenBy(c => c.WaitingSince)
            .ThenBy(c => c.MissionId, StringComparer.Ordinal)
            .ToList();
        // Anti-starvation: promote the oldest low-priority item when it waited too long or higher work had several turns.
        var starving = ordered
            .Where(c => c.Priority == Priority.Low && (now - c.WaitingSince > StarvationLimit || _higherStartsSinceLow >= HigherStartsBeforeLowTurn))
            .OrderBy(c => c.WaitingSince)
            .FirstOrDefault();
        if (starving is not null && ordered.IndexOf(starving) > 0)
        {
            ordered.Remove(starving);
            ordered.Insert(0, starving);
        }
        return ordered;
    }

    /// <summary>
    /// Produces staggered start times. One start per project per round (shared-folder missions revalidate
    /// file state first), at most <see cref="MaxConcurrentStarts"/> per round.
    /// </summary>
    public List<ScheduleDecision> Plan(IEnumerable<Candidate> candidates, DateTimeOffset now, int resourcePressure = 0)
    {
        var limit = Math.Max(1, MaxConcurrentStarts - resourcePressure);
        var result = new List<ScheduleDecision>();
        var projects = new HashSet<string>();
        var slot = 0;
        foreach (var c in Order(candidates, now))
        {
            if (result.Count >= limit) break;
            if (!projects.Add(c.ProjectId)) continue; // same-project contender waits for the next round
            result.Add(new ScheduleDecision(c.MissionId, now + Stagger * slot,
                $"{c.Priority} priority, waiting since {c.WaitingSince:HH:mm:ss}"));
            slot++;
        }
        return result;
    }

    public void RecordStart(Priority p)
    {
        if (p == Priority.Low) _higherStartsSinceLow = 0;
        else _higherStartsSinceLow++;
    }

    public static string Tooltip(Priority p) => p switch
    {
        Priority.Critical => "Start before waiting normal and low-priority work when eligible. Never interrupt an active file operation.",
        Priority.Normal => "Default. Start after eligible critical work and before low-priority work.",
        _ => "Run after higher-priority work gets a turn. Best for nonurgent tasks.",
    };

    public static string Label(Priority p) => p switch
    {
        Priority.Critical => "CRITICAL",
        Priority.Normal => "NORMAL",
        _ => "LOW PRIORITY",
    };
}
