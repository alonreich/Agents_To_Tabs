namespace AgentsToTabs.Core.Domain;

public sealed class CostSegment
{
    public string Key { get; set; } = "";
    public string AccountId { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string MissionId { get; set; } = "";
    public string RunId { get; set; } = "";
    public string Currency { get; set; } = "USD";
    public double Closed { get; set; }
    public double Current { get; set; }
    public DateTimeOffset FirstAt { get; set; }
    public DateTimeOffset LastAt { get; set; }
    public double Total => Closed + Current;
}

public sealed record CostTotals(double? Session, double? Project, double? Workspace, int Days, string Currency);

public static class CostLedger
{
    public static CostSegment Observe(CostSegment? existing, string accountId, string projectId, string missionId, string runId, double cumulative, DateTimeOffset at, string currency = "USD")
    {
        var s = existing ?? new CostSegment
        {
            Key = runId, AccountId = accountId, ProjectId = projectId, MissionId = missionId, RunId = runId, Currency = currency, FirstAt = at,
        };
        if (cumulative < 0 || double.IsNaN(cumulative) || double.IsInfinity(cumulative)) return s;
        if (at < s.LastAt) return s;
        if (cumulative + 1e-9 < s.Current) s.Closed += s.Current;
        s.Current = cumulative;
        s.LastAt = at;
        return s;
    }

    public static CostTotals Totals(IEnumerable<CostSegment> all, string accountId, string? projectId, string? runId, DateTimeOffset now, int days = 7, string currency = "USD")
    {
        var mine = all.Where(s => s.AccountId == accountId && s.Currency == currency && s.LastAt >= now.AddDays(-days)).ToList();
        double? Sum(IEnumerable<CostSegment> xs) { var l = xs.ToList(); return l.Count == 0 ? null : l.Sum(x => x.Total); }
        return new(
            runId is null ? null : Sum(mine.Where(s => s.RunId == runId)),
            projectId is null ? null : Sum(mine.Where(s => s.ProjectId == projectId)),
            Sum(mine), days, currency);
    }
}
