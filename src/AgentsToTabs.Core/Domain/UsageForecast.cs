namespace AgentsToTabs.Core.Domain;

public sealed record UsagePoint(DateTimeOffset At, double Pct, DateTimeOffset? Reset);

public static class UsageForecast
{
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(90), MinSpan = TimeSpan.FromMinutes(10);

    public static DateTimeOffset? RunsOutAt(IEnumerable<UsagePoint> points, DateTimeOffset now)
    {
        var all = points.Where(p => p.At <= now && p.At >= now - Window && p.Reset is not null && p.Reset > now).OrderBy(p => p.At).ToList();
        if (all.Count < 2) return null;
        var last = all[^1];
        var same = all.Where(p => Math.Abs((p.Reset!.Value - last.Reset!.Value).TotalMinutes) <= 2 && p.Pct <= last.Pct).ToList();
        var first = same[0];
        var span = last.At - first.At;
        if (span < MinSpan || last.Pct >= 100) return null;
        var rate = (last.Pct - first.Pct) / span.TotalMinutes;
        if (rate <= 0.01) return null;
        var at = last.At + TimeSpan.FromMinutes((100 - last.Pct) / rate);
        if (at < now) at = now;
        return at < last.Reset ? at : null;
    }
}
