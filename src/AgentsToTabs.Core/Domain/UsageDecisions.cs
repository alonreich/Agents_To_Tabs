using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Core.Domain;

public enum UsageDecisionState { Pending, Continue, Handover, Cleared }

public sealed class UsageDecision
{
    public string Id { get; set; } = Ids.New("usd");
    public string AccountId { get; set; } = "";
    public string Kind { get; set; } = "5h";
    public DateTimeOffset? ResetAt { get; set; }
    public UsageDecisionState State { get; set; } = UsageDecisionState.Pending;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? AnsweredAt { get; set; }
    public bool AutoResume { get; set; } = true;
    public double TriggerPct { get; set; }
    public string Key => $"{AccountId}:{Kind}:{ResetAt?.ToUnixTimeSeconds() / 600}";
}

public sealed class UsageEvaluation
{
    public HashSet<string> Holds { get; } = [];
    public List<UsageDecision> NeedsAnswer { get; } = [];
    public List<UsageDecision> Cleared { get; } = [];
    public bool Stale { get; set; }
    public bool Exhausted { get; set; }
    public bool Hint90 { get; set; }
    public string FiveHourBand { get; set; } = "unknown";
    public string WeeklyBand { get; set; } = "unknown";
    public List<string> Explanations { get; } = [];
    public bool HandoverAllowed => !Exhausted;
}

public static class UsageEvaluator
{
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan SameWindowTolerance = TimeSpan.FromMinutes(15);

    public static string Band(double? pct) => pct switch
    {
        null => "unknown",
        >= 100 => "reached",
        >= 95 => "critical",
        >= 80 => "approaching",
        >= 60 => "moderate",
        _ => "comfortable",
    };

    internal static bool BeforeAsk(double? pct, double threshold, bool asking) =>
        pct is { } p && p >= 90 && p < (asking ? threshold : 100);

    public static UsageEvaluation Evaluate(string accountId, UsageObservation? obs, DateTimeOffset now, AppSettings s, List<UsageDecision> decisions)
    {
        var ev = new UsageEvaluation();
        var mine = decisions.Where(d => d.AccountId == accountId).ToList();

        if (obs is null)
        {
            ev.Stale = true;
            ev.Explanations.Add("No usage reading yet");
            CarryHolds(mine, ev);
            return ev;
        }

        ev.FiveHourBand = Band(obs.FiveHourPct);
        ev.WeeklyBand = Band(obs.WeeklyPct);
        ev.Stale = now - obs.ObservedAt > StaleAfter;

        foreach (var d in mine.Where(d => d.State != UsageDecisionState.Cleared))
        {
            if (ev.Stale || d.ResetAt is null || obs.ObservedAt <= d.ResetAt) continue;
            var fiveHourFresh = obs.FiveHourPct is not null && (obs.FiveHourSeenAt ?? obs.ObservedAt) > d.ResetAt;
            var weeklyFresh = obs.WeeklyPct is not null && (obs.WeeklySeenAt ?? obs.ObservedAt) > d.ResetAt;
            var freshEnough = d.Kind switch
            {
                "5h" => fiveHourFresh,
                "week" => weeklyFresh,
                _ => fiveHourFresh && weeklyFresh,
            };
            if (!freshEnough) continue;
            var currentPct = d.Kind switch { "5h" => obs.FiveHourPct, "week" => obs.WeeklyPct, _ => Max(obs.FiveHourPct, obs.WeeklyPct) };
            var currentReset = d.Kind switch { "5h" => obs.FiveHourReset, "week" => obs.WeeklyReset, _ => null };
            var newWindow = currentReset is not null && currentReset - d.ResetAt > SameWindowTolerance;
            var belowTrigger = currentPct is not null && currentPct < (d.Kind == "exhausted" ? 100 : d.TriggerPct);
            if (d.Kind == "exhausted" && obs.ProviderRefused) continue;
            if (newWindow || belowTrigger)
            {
                d.State = UsageDecisionState.Cleared;
                ev.Cleared.Add(d);
            }
        }

        foreach (var d in mine.Where(d => d.Kind == "exhausted" && d.ResetAt is null && d.State != UsageDecisionState.Cleared))
        {
            var verified = !ev.Stale && !obs.ProviderRefused && obs.ObservedAt > d.CreatedAt
                && obs.FiveHourPct is < 100 && obs.WeeklyPct is < 100 && obs.FiveHourReset is not null && obs.WeeklyReset is not null
                && (obs.FiveHourSeenAt ?? obs.ObservedAt) > d.CreatedAt && (obs.WeeklySeenAt ?? obs.ObservedAt) > d.CreatedAt;
            if (verified)
            {
                d.State = UsageDecisionState.Cleared;
                ev.Cleared.Add(d);
            }
        }

        if (!ev.Stale)
        {
            var exhausted = obs.ProviderRefused || obs.FiveHourPct >= 100 || obs.WeeklyPct >= 100;
            if (exhausted)
            {
                var reset = obs.WeeklyPct >= 100 ? obs.WeeklyReset : obs.FiveHourReset;
                if (obs.ProviderRefused && reset is null) reset = obs.FiveHourReset ?? obs.WeeklyReset;
                Ensure(mine, decisions, accountId, "exhausted", reset, 100, UsageDecisionState.Pending);
            }

            if (obs.WeeklyPct is { } w && w >= s.WeeklyThreshold && w < 100 && s.UsageDecisionsEnabled)
                Ensure(mine, decisions, accountId, "week", obs.WeeklyReset, s.WeeklyThreshold, UsageDecisionState.Pending);

            if (obs.FiveHourPct is { } f && f >= s.FiveHourThreshold && f < 100 && s.UsageDecisionsEnabled)
            {
                var remaining = obs.FiveHourReset - now;
                if (remaining is null || remaining >= TimeSpan.FromHours(s.FiveHourMinRemainingHours))
                {
                    if (remaining is null) ev.Explanations.Add("Reset time unknown at a critical reading · held cautiously");
                    Ensure(mine, decisions, accountId, "5h", obs.FiveHourReset, s.FiveHourThreshold, UsageDecisionState.Pending);
                }
            }
            ev.Hint90 = s.EarlyHint90 && (BeforeAsk(obs.FiveHourPct, s.FiveHourThreshold, s.UsageDecisionsEnabled) || BeforeAsk(obs.WeeklyPct, s.WeeklyThreshold, s.UsageDecisionsEnabled));
        }
        else
        {
            ev.Explanations.Add("Usage reading is stale · last valid holds kept");
        }

        CarryHolds(decisions.Where(d => d.AccountId == accountId).ToList(), ev);
        return ev;
    }

    private static double? Max(double? a, double? b) => a is null ? b : b is null ? a : Math.Max(a.Value, b.Value);

    private static void Ensure(List<UsageDecision> mine, List<UsageDecision> all, string accountId, string kind, DateTimeOffset? reset, double trigger, UsageDecisionState initial)
    {
        var existing = mine.FirstOrDefault(d => d.Kind == kind && SameWindow(d.ResetAt, reset));
        if (existing is not null)
        {
            if (existing.State == UsageDecisionState.Cleared && kind == "exhausted") existing.State = UsageDecisionState.Pending;
            if (reset is not null) existing.ResetAt = reset;
            return;
        }
        var d = new UsageDecision { AccountId = accountId, Kind = kind, ResetAt = reset, State = initial, TriggerPct = trigger };
        mine.Add(d);
        all.Add(d);
    }

    private static bool SameWindow(DateTimeOffset? a, DateTimeOffset? b) =>
        a is null || b is null || (a.Value - b.Value).Duration() <= SameWindowTolerance;

    private static void CarryHolds(List<UsageDecision> mine, UsageEvaluation ev)
    {
        foreach (var d in mine.Where(d => d.State != UsageDecisionState.Cleared))
        {
            switch (d.Kind)
            {
                case "exhausted":
                    ev.Exhausted = true;
                    ev.Holds.Add(HoldKinds.UsageExhausted);
                    break;
                case "week" when d.State != UsageDecisionState.Continue:
                    ev.Holds.Add(HoldKinds.UsageWeekly);
                    if (d.State == UsageDecisionState.Pending) ev.NeedsAnswer.Add(d);
                    break;
                case "5h" when d.State != UsageDecisionState.Continue:
                    ev.Holds.Add(HoldKinds.UsageFiveHour);
                    if (d.State == UsageDecisionState.Pending) ev.NeedsAnswer.Add(d);
                    break;
            }
        }
    }

    public static UsageDecision? Shown(IEnumerable<UsageDecision> needsAnswer) =>
        needsAnswer.OrderBy(d => d.Kind == "week" ? 0 : 1).ThenBy(d => d.CreatedAt).FirstOrDefault();

    public static void Answer(IEnumerable<UsageDecision> windows, UsageDecisionState answer, bool autoResume)
    {
        if (answer is not (UsageDecisionState.Continue or UsageDecisionState.Handover))
            throw new ArgumentException("Answer must be Continue or Handover.");
        foreach (var d in windows)
        {
            if (d.Kind == "exhausted") continue;
            if (d.State != UsageDecisionState.Pending) continue;
            d.State = answer;
            d.AnsweredAt = DateTimeOffset.UtcNow;
            d.AutoResume = autoResume;
        }
    }
}
