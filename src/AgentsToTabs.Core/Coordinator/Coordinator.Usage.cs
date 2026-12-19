using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;
using AgentsToTabs.Core.Terminal;
using System.Text.Json;

namespace AgentsToTabs.Core.Coordinator;

public sealed partial class Coordinator
{
    private readonly Dictionary<string, UsageObservation> _savedUsage = new();
    private readonly Dictionary<string, DateTimeOffset> _usageChecks = new();
    private readonly Dictionary<string, string> _usageProblems = new();
    private readonly HashSet<string> _checkingUsage = new();
    private readonly CancellationTokenSource _usageStop = new();
    private DateTimeOffset _nextUsageScan;

    private readonly Dictionary<string, (DateTimeOffset at, long revision, DateTimeOffset? five, DateTimeOffset? week)> _forecasts = new();

    internal (DateTimeOffset? five, DateTimeOffset? week) ForecastLocked(string accountId)
    {
        var revision = Accounts.GetValueOrDefault(accountId)?.IdentityRevision ?? 0;
        if (_forecasts.TryGetValue(accountId, out var c) && c.revision == revision && Now - c.at < TimeSpan.FromSeconds(30)) return (c.five, c.week);
        var five = new List<UsagePoint>();
        var week = new List<UsagePoint>();
        try
        {
            foreach (var row in Db.Query("SELECT json FROM usage_obs WHERE account_id=$a AND at >= $cut ORDER BY at", r => r.GetString(0), ("$a", accountId), ("$cut", (Now - UsageForecast.Window).ToUnixTimeMilliseconds())))
            {
                UsageObservation? o;
                try { o = Json.Deserialize<UsageObservation>(row); } catch (JsonException) { continue; }
                if (o is null || o.IdentityRevision != revision) continue;
                if (o.FiveHourPct is { } f) five.Add(new(o.FiveHourSeenAt ?? o.ObservedAt, f, o.FiveHourReset));
                if (o.WeeklyPct is { } w) week.Add(new(o.WeeklySeenAt ?? o.ObservedAt, w, o.WeeklyReset));
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { return (null, null); }
        var result = (UsageForecast.RunsOutAt(five, Now), UsageForecast.RunsOutAt(week, Now));
        _forecasts[accountId] = (Now, revision, result.Item1, result.Item2);
        return result;
    }

    private void LoadUsageLocked()
    {
        foreach (var a in Accounts.Values)
        {
            if (a.Kind == AccountKind.ApiKey || a.Provider != Providers.ProviderId.ClaudeCode || a.VerifiedPrincipal is null || a.IdentityChangedAt is not null
                || ExternalSessions.ProfileAccountUuid(a.ConfigDir) != a.VerifiedPrincipal) continue;
            var rows = Db.Query("SELECT json FROM usage_obs WHERE account_id=$a AND at >= $cut ORDER BY at DESC,id DESC LIMIT 256",
                r => r.GetString(0), ("$a", a.Id), ("$cut", Now.AddDays(-7).ToUnixTimeMilliseconds()));
            var saved = new UsageObservation { AccountId = a.Id, Source = "saved", IdentityRevision = a.IdentityRevision };
            foreach (var row in rows)
            {
                UsageObservation? obs;
                try { obs = Json.Deserialize<UsageObservation>(row); }
                catch (JsonException) { continue; }
                if (obs is null || obs.AccountId != a.Id || obs.IdentityRevision != a.IdentityRevision || obs.ObservedAt > Now) continue;
                if (saved.FiveHourPct is null && obs.FiveHourPct is not null && (obs.FiveHourReset > Now || obs.FiveHourReset is null && obs.FiveHourPct == 0 && obs.FiveHourSeenAt > Now - UsageEvaluator.StaleAfter))
                {
                    saved.FiveHourPct = obs.FiveHourPct;
                    saved.FiveHourReset = obs.FiveHourReset;
                    saved.FiveHourSeenAt = obs.FiveHourSeenAt ?? obs.ObservedAt;
                }
                if (saved.WeeklyPct is null && obs.WeeklyPct is not null && obs.WeeklyReset > Now)
                {
                    saved.WeeklyPct = obs.WeeklyPct;
                    saved.WeeklyReset = obs.WeeklyReset;
                    saved.WeeklySeenAt = obs.WeeklySeenAt ?? obs.ObservedAt;
                }
                if (saved.FiveHourPct is not null && saved.WeeklyPct is not null) break;
            }
            if (saved.FiveHourPct is null && saved.WeeklyPct is null) continue;
            saved.ObservedAt = new[] { saved.FiveHourSeenAt, saved.WeeklySeenAt }.Max()!.Value;
            _savedUsage[a.Id] = saved;
        }
    }

    private UsageObservation? DisplayUsageLocked(string id)
    {
        var live = LatestUsage.GetValueOrDefault(id);
        if (!_savedUsage.TryGetValue(id, out var saved) || saved.IdentityRevision != Accounts[id].IdentityRevision) return live;
        if (saved.FiveHourReset is null && saved.FiveHourSeenAt <= Now - UsageEvaluator.StaleAfter) saved.FiveHourPct = null;
        if (live is null) return saved;
        if (live.FiveHourPct is not null && live.WeeklyPct is not null) return live;
        var view = Json.Clone(live);
        if (view.FiveHourPct is null && saved.FiveHourReset > Now)
        {
            view.FiveHourPct = saved.FiveHourPct;
            view.FiveHourReset = saved.FiveHourReset;
            view.FiveHourSeenAt = saved.FiveHourSeenAt;
        }
        if (view.WeeklyPct is null && saved.WeeklyReset > Now)
        {
            view.WeeklyPct = saved.WeeklyPct;
            view.WeeklyReset = saved.WeeklyReset;
            view.WeeklySeenAt = saved.WeeklySeenAt;
        }
        return view;
    }

    private void ScheduleUsageLocked()
    {
        if (!_opt.StartTimers || Claude is null || Now < _nextUsageScan) return;
        _nextUsageScan = Now.AddSeconds(30);
        foreach (var a in Accounts.Values)
        {
            if (a.Kind == AccountKind.ApiKey || a.Provider != Providers.ProviderId.ClaudeCode || a.IdentityChangedAt is not null || a.VerifiedPrincipal is null) continue;
            if (Now - _usageChecks.GetValueOrDefault(a.Id) < UsageEvaluator.StaleAfter) continue;
            if (LatestUsage.TryGetValue(a.Id, out var u) && u.FiveHourSeenAt > Now - UsageEvaluator.StaleAfter
                && u.WeeklySeenAt > Now - UsageEvaluator.StaleAfter && u.FiveHourReset > Now && u.WeeklyReset > Now) continue;
            _ = Task.Run(() => RefreshAccountUsageAsync(a.Id));
        }
    }

    public async Task<OpResult> RefreshAccountUsageAsync(string id)
    {
        bool codex;
        lock (_gate) codex = Accounts.TryGetValue(id, out var acc) && acc.Provider == Providers.ProviderId.Codex && acc.Kind != AccountKind.ApiKey;
        return codex ? await RefreshCodexUsageAsync(id) : await RefreshClaudeUsageAsync(id);
    }

    private async Task<OpResult> RefreshClaudeUsageAsync(string id)
    {
        string exe;
        string? config;
        string principal;
        long revision;
        IStructuredSession? session;
        lock (_gate)
        {
            if (ShuttingDown || !Accounts.TryGetValue(id, out var a) || a.Kind == AccountKind.ApiKey)
                return OpResult.Fail("Choose a subscription account.");
            if (Claude is null) return OpResult.Fail("Check Claude Code in Settings › Updates and tools.");
            if (_checkingUsage.Contains(id)) return OpResult.Fail("Already checking usage.");
            if (Now - _usageChecks.GetValueOrDefault(id) < TimeSpan.FromSeconds(15)) return OpResult.Fail("Wait a few seconds before checking again.");
            _usageChecks[id] = Now;
            var current = ExternalSessions.ProfileAccountUuid(a.ConfigDir);
            if (current != a.VerifiedPrincipal) VerifyAccountLocked(a);
            if (current is not { } verified || a.IdentityChangedAt is not null)
            {
                if (current is null) _signedOut.Add(id);
                Changed();
                return OpResult.Fail("Check the sign-in in Settings › Accounts.");
            }
            principal = verified;
            revision = a.IdentityRevision;
            exe = Claude.Path;
            config = a.ConfigDir;
            session = Runs.Values.FirstOrDefault(r => r.AccountId == id && r.Live && r.Worker is IStructuredSession)?.Worker as IStructuredSession;
            _checkingUsage.Add(id);
            _usageProblems.Remove(id);
        }
        Changed();
        const string failed = "Usage unavailable. Check your connection and retry.";
        try
        {
            var reply = await Task.Run(async () => session is null
                ? await ReadAccountUsageAsync(exe, config, Paths.Runtime, _usageStop.Token)
                : await session.RequestAsync("get_usage", null, TimeSpan.FromSeconds(20)).WaitAsync(_usageStop.Token));
            var obs = reply is { ValueKind: JsonValueKind.Object } data ? UsageFromReply(id, data, Now) : null;
            var auth = obs is null && !_usageStop.IsCancellationRequested ? await AuthStatusAsync(id, checkOnly: true) : null;
            lock (_gate)
            {
                if (ShuttingDown || !Accounts.TryGetValue(id, out var a) || a.IdentityRevision != revision
                    || a.VerifiedPrincipal != principal || ExternalSessions.ProfileAccountUuid(config) != principal)
                    return OpResult.Fail("Account changed. Check usage again.");
                if (auth is { LoggedIn: false, Problem: null })
                {
                    _signedOut.Add(id);
                    return OpResult.Fail("Signed out. Sign in again to refresh usage.");
                }
                if (obs is null) return OpResult.Fail(_usageProblems[id] = failed);
                _signedOut.Remove(id);
                var partial = obs.FiveHourPct is null || obs.WeeklyPct is null;
                RecordUsage(obs);
                if (partial)
                    return OpResult.Fail(_usageProblems[id] = "Claude Code returned only one window. Try again later.");
                return OpResult.Success(message: "Usage updated.");
            }
        }
        catch (Exception)
        {
            lock (_gate) if (!ShuttingDown && Accounts.ContainsKey(id)) _usageProblems[id] = failed;
            return OpResult.Fail(failed);
        }
        finally
        {
            lock (_gate) _checkingUsage.Remove(id);
            if (!ShuttingDown) Changed();
        }
    }

    internal static async Task<JsonElement?> ReadAccountUsageAsync(string exe, string? config, string cwd, CancellationToken stop)
    {
        var env = LaunchBuilder.CuratedEnvironment();
        if (config is not null) env["CLAUDE_CONFIG_DIR"] = config;
        using var worker = StreamWorker.Start("usage-" + Guid.NewGuid().ToString("N"), exe,
            ["--no-session-persistence", "--setting-sources", "", "--strict-mcp-config", "--tools", ""], cwd, env);
        using var cancel = stop.Register(worker.Kill);
        if (await worker.Initialized.WaitAsync(stop) is null) return null;
        var result = await worker.RequestAsync("get_usage", null, TimeSpan.FromSeconds(20)).WaitAsync(stop);
        if (result is { ValueKind: JsonValueKind.Object } body && body.TryGetProperty("rate_limits", out var limits) && limits.ValueKind == JsonValueKind.Null)
        {
            await Task.Delay(1500, stop);
            result = await worker.RequestAsync("get_usage", null, TimeSpan.FromSeconds(20)).WaitAsync(stop);
        }
        await worker.ShutdownAsync(TimeSpan.FromSeconds(2));
        return result;
    }
}
