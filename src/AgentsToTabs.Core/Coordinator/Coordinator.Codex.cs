using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Providers;
using AgentsToTabs.Core.Providers.Codex;
using AgentsToTabs.Core.Storage;

namespace AgentsToTabs.Core.Coordinator;

public sealed partial class Coordinator
{
    private static readonly TimeSpan CodexAnswerWait = TimeSpan.FromSeconds(30);

    internal string? CodexProblem()
    {
        var ready = CodexReadiness();
        return ready.State == "ready" && Codex is not null ? null : ready.Message;
    }

    private string? CodexSignInProblem(Account a) => a.Kind switch
    {
        AccountKind.ApiKey => "This account uses an API key. Change the key in Settings › Accounts instead.",
        _ when a.ConfigDir is null => "This account has no private profile folder.",
        _ => CodexProblem(),
    };

    internal CodexConnection OpenCodex(string exe, string home, bool keyInMemory, string name)
    {
        Directory.CreateDirectory(home);
        var args = CodexAppServer.Arguments(keyInMemory);
        var env = CodexAppServer.Environment(home);
        return _opt.CodexConnectionFactory?.Invoke(exe, args, home, env) ?? CodexConnection.Start(exe, args, home, env, name);
    }

    internal static UsageObservation? CodexUsage(string accountId, System.Text.Json.JsonElement limits, DateTimeOffset now, string source)
    {
        if (limits.ValueKind != System.Text.Json.JsonValueKind.Object) return null;
        var obs = new UsageObservation { AccountId = accountId, ObservedAt = now, Source = source };
        foreach (var name in new[] { "primary", "secondary" })
        {
            if (!limits.TryGetProperty(name, out var w) || w.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
            var pct = Num(w, "usedPercent");
            var mins = Num(w, "windowDurationMins");
            var reset = Epoch(w, "resetsAt");
            if (pct is null || mins is null) continue;
            if (mins <= 360) { obs.FiveHourPct = pct; obs.FiveHourReset = reset; }
            else if (mins >= 6 * 24 * 60) { obs.WeeklyPct = pct; obs.WeeklyReset = reset; }
        }
        return obs.FiveHourPct is null && obs.WeeklyPct is null ? null : obs;
    }

    private async Task<OpResult> RefreshCodexUsageAsync(string id)
    {
        string exe, home;
        lock (_gate)
        {
            if (ShuttingDown || !Accounts.TryGetValue(id, out var a)) return OpResult.Fail("Choose a subscription account.");
            if (CodexProblem() is { } problem) return OpResult.Fail(problem);
            if (a.ConfigDir is null) return OpResult.Fail("This account has no private profile folder.");
            if (_checkingUsage.Contains(id)) return OpResult.Fail("Already checking usage.");
            if (Now - _usageChecks.GetValueOrDefault(id) < TimeSpan.FromSeconds(15)) return OpResult.Fail("Wait a few seconds before checking again.");
            _usageChecks[id] = Now;
            _checkingUsage.Add(id);
            _usageProblems.Remove(id);
            exe = Codex!.Path;
            home = a.ConfigDir;
        }
        Changed();
        try
        {
            UsageObservation? obs = null;
            try
            {
                using var c = OpenCodex(exe, home, false, "usage");
                await c.InitializeAsync(CodexAnswerWait);
                var r = await c.Peer.RequestAsync("account/rateLimits/read", null, CodexAnswerWait);
                if (r.TryGetProperty("rateLimits", out var limits)) obs = CodexUsage(id, limits, Now, "codex");
            }
            catch (Exception e) when (e is JsonRpcException or IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
            lock (_gate)
            {
                if (ShuttingDown || !Accounts.ContainsKey(id)) return OpResult.Fail("Account changed. Check usage again.");
                if (obs is null) return OpResult.Fail(_usageProblems[id] = "Usage unavailable. Check the sign-in and your connection, then retry.");
                RecordUsage(obs);
                return OpResult.Success(message: "Usage updated.");
            }
        }
        finally
        {
            lock (_gate) _checkingUsage.Remove(id);
            Changed();
        }
    }

    private async Task<AuthStatus> CodexAuthStatusAsync(Account a, bool checkOnly)
    {
        string exe;
        string? key = null;
        lock (_gate)
        {
            if (CodexProblem() is { } problem) return new AuthStatus(false, "none", null, problem);
            if (a.ConfigDir is null) return new AuthStatus(false, "none", null, "This account has no private profile folder.");
            exe = Codex!.Path;
            if (a.Kind == AccountKind.ApiKey) key = ApiKeyFor(a);
        }
        if (a.Kind == AccountKind.ApiKey && key is null) return new AuthStatus(false, "apiKey", null, "No API key is saved for this account.");
        CodexIdentity id;
        try
        {
            using var c = OpenCodex(exe, a.ConfigDir, key is not null, "auth");
            await c.InitializeAsync(CodexAnswerWait);
            if (key is not null) await c.LoginWithKeyAsync(key, CodexAnswerWait);
            id = await c.ReadAccountAsync(CodexAnswerWait);
        }
        catch (Exception e) { return new AuthStatus(false, "unknown", null, CodexAppServer.Redact(e.Message)); }
        if (!checkOnly && id.Problem is null)
        {
            lock (_gate)
            {
                if (ShuttingDown || !Accounts.ContainsKey(a.Id)) return new AuthStatus(id.LoggedIn, id.Method, id.Email, null);
                if (id.LoggedIn)
                {
                    _signedOut.Remove(a.Id);
                    if (a.Kind != AccountKind.ApiKey && (id.UserId ?? id.Email) is { } who)
                        _codexPrincipals[a.Id] = "codex:" + BlobStore.Hash(System.Text.Encoding.UTF8.GetBytes(who))[..16];
                    if (id.Email is not null && a.Email != id.Email) { a.Email = id.Email; SaveAccount(a); }
                    VerifyAccountLocked(a);
                    if (ProviderBlocks.GetValueOrDefault(a.Id)?.Kind == Domain.RefusalKind.Authentication)
                        ReleaseProviderBlockLocked(a.Id, "signed in");
                }
                else _signedOut.Add(a.Id);
            }
            Changed();
        }
        return new AuthStatus(id.LoggedIn, id.Method, id.Email ?? a.Email, id.Problem);
    }

    private OpResult StartCodexSignIn(Account a, string exe, string method)
    {
        CodexSignInSession s;
        try { s = CodexSignInSession.Create(a.Id, OpenCodex(exe, a.ConfigDir!, false, "signin")); }
        catch (Exception e) { return OpResult.Fail("Could not start the sign-in: " + CodexAppServer.Redact(e.Message)); }
        lock (_gate) SignIns[a.Id] = s;
        s.Line += line => { try { SignInLine?.Invoke(a.Id, line); } catch { } };
        s.Ended += code => _ = FinishSignInAsync(s, code);
        s.BrowserUrl += url => { try { SignInBrowser?.Invoke(a.Id, url); } catch { } };
        var device = method == "device";
        _ = Task.Run(async () =>
        {
            try { await s.BeginAsync(device, CodexAnswerWait); }
            catch (Exception e) { s.Abort("Could not start the sign-in: " + e.Message); }
        });
        LogEvent("signin-start", a.Id, null, null, new { method = device ? "codex-device" : "codex-chatgpt" });
        return OpResult.Success(message: device
            ? "Open the page shown here and enter the code. This window updates by itself."
            : "Your browser opens the ChatGPT sign-in page. Finish there; this window updates by itself.");
    }
}
