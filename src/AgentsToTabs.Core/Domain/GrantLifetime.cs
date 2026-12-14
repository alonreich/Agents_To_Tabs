using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Core.Domain;

public static class GrantLifetime
{
    public static readonly IReadOnlySet<string> Scopes = new HashSet<string> { "once", "session", "tomorrow", "persistent" };

    public static DateTimeOffset EndOfLocalDay(DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone);
        var midnight = local.Date.AddDays(1);
        while (zone.IsInvalidTime(midnight)) midnight = midnight.AddMinutes(30);
        var offset = zone.IsAmbiguousTime(midnight) ? zone.GetAmbiguousTimeOffsets(midnight).Max() : zone.GetUtcOffset(midnight);
        return new DateTimeOffset(midnight, offset).ToUniversalTime();
    }

    public static void Normalize(Grant g)
    {
        if (g.Scope is "session" or "once" && g.Expires is not null && g.RunIds.Count == 0 && g.UsedBy is null) g.Scope = "timed";
    }

    public static bool Expired(Grant g, DateTimeOffset now, Func<string, bool> runLive) => g.Scope switch
    {
        "persistent" => false,
        "tomorrow" or "timed" => g.Expires is not { } e || e <= now,
        "session" => g.RunIds.Count > 0 && !g.RunIds.Any(runLive),
        "once" => g.UsedBy is not null && (g.UsedRunId is null || !runLive(g.UsedRunId)),
        _ => true,
    };

    public static bool InEffectForRun(Grant g, DateTimeOffset now, string runId, string? operationId, Func<string, bool> runLive)
    {
        if (Expired(g, now, runLive)) return false;
        return g.Scope switch
        {
            "session" => g.RunIds.Contains(runId),
            "once" => g.UsedBy is null || g.UsedBy == operationId && g.UsedRunId == runId,
            _ => true,
        };
    }

    public static bool UsableAtLaunch(Grant g, DateTimeOffset now, Func<string, bool> runLive) =>
        !Expired(g, now, runLive) && g.Scope is "persistent" or "tomorrow" or "timed" or "session" && (g.Scope != "session" || g.RunIds.Count == 0 || g.RunIds.Any(runLive));

    public static string Describe(Grant g, DateTimeOffset now, Func<string, bool> runLive, TimeZoneInfo zone)
    {
        if (Expired(g, now, runLive)) return "ended";
        return g.Scope switch
        {
            "persistent" => "always, for this project",
            "tomorrow" or "timed" => "until " + TimeZoneInfo.ConvertTime(g.Expires!.Value, zone).ToString("ddd d MMM HH:mm"),
            "session" => g.RunIds.Count == 0 ? "for the next Claude Code session, until it ends" : "until the current Claude Code session ends",
            "once" => g.UsedBy is null ? "for one action" : "being used by one action",
            _ => "unknown",
        };
    }
}
