using System.Text.Json;
using System.Text.Json.Nodes;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Providers;
using AgentsToTabs.Core.Providers.Codex;
using Xunit;

namespace AgentsToTabs.Tests;

public class CodexUsageReviseTests
{
    private const string Limits = """{"primary":{"usedPercent":42,"windowDurationMins":300,"resetsAt":1797700000},"secondary":{"usedPercent":7.5,"windowDurationMins":10080,"resetsAt":1798200000},"planType":"plus"}""";

    private static (CoordinatorFixture F, FakeCodex Fake, string Account) Rig(Func<ReviseCall, CancellationToken, Task<string>>? claudeRevise = null)
    {
        var fake = new FakeCodex();
        var f = new CoordinatorFixture((runId, spec) => new CodexWorker(runId, fake.Create(spec.Exe, spec.Args, spec.Cwd, spec.Env), spec.Codex!), null, claudeRevise, fake.Create);
        f.C.ApplyCodexDetection([new CodexInstall(@"C:\Tools\codex.exe", "Test", "0.174.0", null)]);
        var acc = f.C.AddAccount(AccountKind.Subscription, "Codex", null, ProviderId.Codex).Id!;
        return (f, fake, acc);
    }

    [Fact]
    public void CodexWindowsMapToTheFiveHourAndWeeklyLimits()
    {
        using var doc = JsonDocument.Parse(Limits);
        var obs = Coordinator.CodexUsage("acc", doc.RootElement, DateTimeOffset.UnixEpoch, "stream")!;
        Assert.Equal((42.0, 7.5), (obs.FiveHourPct, obs.WeeklyPct));
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1797700000), obs.FiveHourReset);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1798200000), obs.WeeklyReset);
        using var none = JsonDocument.Parse("""{"primary":null,"secondary":null}""");
        Assert.Null(Coordinator.CodexUsage("acc", none.RootElement, DateTimeOffset.UnixEpoch, "stream"));
    }

    [Fact]
    public async Task CheckingUsageReadsCodexRateLimitsInThePrivateHome()
    {
        var (f, fake, acc) = Rig();
        using var _ = f;
        fake.Reply = (m, _) => m == "account/rateLimits/read" ? JsonNode.Parse($$"""{"rateLimits":{{Limits}}}""") : new JsonObject();
        var r = await f.C.RefreshAccountUsageAsync(acc);
        Assert.True(r.Ok, r.Message);
        Assert.Contains("account/rateLimits/read", fake.Methods());
        Assert.Equal(f.C.GetAccount(acc)!.ConfigDir, fake.Launches.Last().Env["CODEX_HOME"]);
        Assert.Equal((42.0, 7.5), (f.C.LatestUsage[acc].FiveHourPct, f.C.LatestUsage[acc].WeeklyPct));
        fake.Fail = (m, _) => m == "account/rateLimits/read" ? "offline" : null;
        f.Clock += TimeSpan.FromSeconds(20);
        Assert.Equal("Usage unavailable. Check the sign-in and your connection, then retry.", (await f.C.RefreshAccountUsageAsync(acc)).Message);
    }

    [Fact]
    public async Task ReviseUsesCodexForCodexSessionsInAThrowawayReadOnlyThread()
    {
        var claudeCalls = 0;
        var (f, fake, acc) = Rig((_, _) => { claudeCalls++; return Task.FromResult("""{"result":"{\"corrected\":\"from claude\",\"questions\":[],\"improved\":\"x\"}"}"""); });
        using var _ = f;
        var mission = f.C.NewSession(acc, f.ProjectA.Path, Priority.Normal, PermissionMode.Project, "Codex work", start: false).Id!;
        fake.Reply = (m, p) => m switch
        {
            "thread/start" => JsonNode.Parse("""{"thread":{"id":"rev-1"}}"""),
            "turn/start" => Answer(fake),
            _ => new JsonObject(),
        };
        var r = await f.C.ReviseAsync(mission, "plese fix the bug in login", null);
        Assert.True(r.Ok, r.Message);
        Assert.Contains("\"corrected\":\"Please fix the bug in login.\"", JsonSerializer.Serialize(r.Data));
        Assert.Equal(0, claudeCalls);
        var start = fake.Requests.Last(q => q.Method == "thread/start").Params;
        Assert.Equal(("untrusted", "read-only", true), (start.GetProperty("approvalPolicy").GetString(), start.GetProperty("sandbox").GetString(), start.GetProperty("ephemeral").GetBoolean()));
        Assert.DoesNotContain(fake.Requests, q => q.Params.ValueKind == JsonValueKind.Object && (q.Params.GetRawText().Contains("danger-full-access") || q.Params.GetRawText().Contains("\"never\"")));
        f.C.UpdateSettings(s => s.ReviseWith = "claude");
        var other = await f.C.ReviseAsync(mission, "plese fix the bug in login", null);
        Assert.Equal("Add a Claude Code account to revise with Claude Code, or change Revise with AI in Settings › General.", other.Message);
    }

    private static JsonNode Answer(FakeCodex fake)
    {
        var conn = fake.Last!;
        _ = Task.Run(async () =>
        {
            await Task.Delay(50);
            FakeCodex.Ask(conn, 900, "item/commandExecution/requestApproval", JsonNode.Parse("""{"itemId":"c","threadId":"rev-1","turnId":"t","startedAtMs":1,"command":"dir"}""")!);
            FakeCodex.Push(conn, "item/completed", JsonNode.Parse("""{"item":{"type":"agentMessage","id":"a","text":"{\"corrected\":\"Please fix the bug in login.\",\"questions\":[],\"improved\":\"Fix the login bug.\"}"},"threadId":"rev-1","turnId":"t","completedAtMs":1}""")!);
            FakeCodex.Push(conn, "turn/completed", JsonNode.Parse("""{"threadId":"rev-1","turn":{"id":"t","items":[],"status":"completed"}}""")!);
        });
        return JsonNode.Parse("""{"turn":{"id":"t","items":[],"status":"inProgress"}}""")!;
    }

    [Fact]
    public void ReviseWithIsAValidatedSetting()
    {
        using var f = new CoordinatorFixture();
        Assert.Equal("auto", f.C.Settings.ReviseWith);
        f.C.UpdateSettings(s => s.ReviseWith = "gemini");
        Assert.Equal("auto", f.C.Settings.ReviseWith);
        Assert.Equal(ProviderId.Codex, f.C.ReviseEngineFor(new Mission { Provider = ProviderId.Codex }));
        Assert.Equal(ProviderId.ClaudeCode, f.C.ReviseEngineFor(new Mission()));
    }
}
