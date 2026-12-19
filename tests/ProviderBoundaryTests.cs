using System.Text.Json;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Providers;
using AgentsToTabs.Core.Storage;
using Xunit;

namespace AgentsToTabs.Tests;

public class ProviderBoundaryTests
{
    [Fact]
    public void RecordsSavedBeforeProvidersExistedLoadAsClaudeCode()
    {
        var account = Json.Deserialize<Account>("""{"id":"acc_old","alias":"Old","kind":"subscription","configDir":"C:\\x","defaultMode":"project"}""")!;
        Assert.Equal(ProviderId.ClaudeCode, account.Provider);
        Assert.Equal(AccountKind.Subscription, account.Kind);
        var mission = Json.Deserialize<Mission>("""{"id":"msn_old","accountId":"acc_old","projectId":"prj","conversationId":"c1","title":"T","mode":"turbo"}""")!;
        Assert.Equal(ProviderId.ClaudeCode, mission.Provider);
        Assert.Equal("c1", mission.ConversationId);
        account.Provider = ProviderId.Codex;
        mission.Provider = ProviderId.Codex;
        Assert.Contains("\"provider\":\"codex\"", Json.Serialize(account));
        Assert.Equal(ProviderId.Codex, Json.Clone(account).Provider);
        Assert.Equal(ProviderId.Codex, Json.Clone(mission).Provider);
    }

    private static string Codex(CoordinatorFixture f, string alias)
    {
        var id = f.C.AddAccount(AccountKind.Subscription, alias).Id!;
        var a = f.C.GetAccount(id)!;
        a.Provider = ProviderId.Codex;
        f.C.SaveAccount(a);
        return id;
    }

    [Fact]
    public void ASessionKeepsTheProviderItWasCreatedWith()
    {
        using var f = new CoordinatorFixture((_, _) => new FakeTerminal());
        var c = f.C;
        var acc = c.AddAccount(AccountKind.Subscription, "Main").Id!;
        var running = f.NewMission(acc, f.ProjectA.Path);
        var mission = f.NewMission(acc, f.ProjectA.Path);
        Assert.Equal(ProviderId.ClaudeCode, c.Missions[mission].Provider);
        Assert.True(c.StartRun(running, resume: false).Ok);
        Assert.Same(AgentProviders.ClaudeCode, c.RunFor(running)!.Provider);
        var a = c.GetAccount(acc)!;
        a.Provider = ProviderId.Codex;
        var refused = c.StartRun(mission, resume: true);
        Assert.False(refused.Ok);
        Assert.Equal("This session runs on Claude Code, but its account uses Codex. Open it with a Claude Code account.", refused.Message);
        Assert.Equal(ProviderId.ClaudeCode, c.Missions[mission].Provider);
    }

    [Fact]
    public async Task CodexSessionsAreRecordedButCannotRunOrUseMissingFeaturesYet()
    {
        using var f = new CoordinatorFixture((_, _) => new FakeTerminal());
        var c = f.C;
        var acc = Codex(f, "Codex");
        var created = c.NewSession(acc, f.ProjectA.Path, Priority.Normal, PermissionMode.Project, "Codex work");
        Assert.True(created.Ok, created.Message);
        Assert.Equal("The tab is open, but Codex did not start: Codex sessions cannot run in this version yet.", created.Message);
        var mission = created.Id!;
        Assert.Equal(ProviderId.Codex, c.Missions[mission].Provider);
        Assert.Null(c.RunFor(mission));
        Assert.Equal("Codex sessions cannot run in this version yet.", c.StartRun(mission, false).Message);
        var revise = await c.ReviseAsync(mission, "fix this text please", null);
        Assert.False(revise.Ok);
        Assert.Equal("Revise with AI for Codex sessions comes in a later version.", revise.Message);
        var view = c.Workspace(acc).Tabs.Single().ViewId;
        var session = c.AnswerAsk(mission, view, 0, "op1", "req1", true, default, null, rememberForSession: true);
        Assert.Equal("Allow for this session is not available for Codex sessions.", session.Message);
        Assert.Equal("Claude is not running.", c.AnswerAsk(mission, view, 0, "op2", "req1", true, default, null).Message);
        Assert.Equal(ProviderId.Codex, c.Missions[mission].Provider);
    }

    [Fact]
    public void CapabilityChecksFollowTheProviderCatalog()
    {
        var claude = new Mission { Provider = ProviderId.ClaudeCode };
        var codex = new Mission { Provider = ProviderId.Codex };
        foreach (var p in typeof(ProviderCapabilities).GetProperties())
        {
            Func<ProviderCapabilities, bool> has = caps => (bool)p.GetValue(caps)!;
            Assert.Null(Coordinator.CapabilityProblem(claude, has, p.Name));
            var expected = (bool)p.GetValue(ProviderCatalog.Codex.Capabilities)! ? null : $"{p.Name} is not available for Codex sessions.";
            Assert.Equal(expected, Coordinator.CapabilityProblem(codex, has, p.Name));
        }
        Assert.False(ProviderCatalog.Codex.Capabilities.SessionScopedAllow);
        Assert.False(ProviderCatalog.Codex.Capabilities.PromptSuggestions);
        Assert.True(ProviderCatalog.Codex.Capabilities.Turbo);
        Assert.True(ProviderCatalog.Codex.Capabilities.Revise);
        Assert.Same(ProviderCatalog.ClaudeCode, ProviderCatalog.Info(ProviderId.ClaudeCode));
        Assert.Same(ProviderCatalog.Codex, ProviderCatalog.Info(ProviderId.Codex));
        Assert.Null(AgentProviders.TryFor(ProviderId.Codex));
    }

    [Fact]
    public async Task TransfersNeverCrossProviders()
    {
        using var f = new CoordinatorFixture((_, _) => new FakeTerminal());
        var c = f.C;
        var source = c.AddAccount(AccountKind.Subscription, "Source").Id!;
        var receiver = c.AddAccount(AccountKind.Subscription, "Receiver").Id!;
        f.SignInProfile(source, source);
        f.SignInProfile(receiver, receiver);
        var mission = f.NewMission(source, f.ProjectA.Path);
        var project = c.Missions[mission].ProjectId;
        var r = c.GetAccount(receiver)!;
        r.Provider = ProviderId.Codex;
        var blocked = c.PrepareTransfer(project, receiver, [mission], true);
        Assert.True(blocked.Blocked);
        Assert.Equal("These sessions run on Claude Code. Move them only to another Claude Code account, or use Hand over to pass the work on as text.", blocked.BlockReason);
        r.Provider = ProviderId.ClaudeCode;
        var plan = c.PrepareTransfer(project, receiver, [mission], true);
        Assert.False(plan.Blocked, plan.BlockReason);
        r.Provider = ProviderId.Codex;
        var commit = await c.CommitTransfer(plan.Id, plan.Hash, false, false);
        Assert.False(commit.Ok);
        Assert.Equal("These sessions run on another provider than the receiving account. Nothing was transferred.", commit.Message);
        Assert.Equal(source, c.Projects[project].OwnerAccountId);
        r.Provider = ProviderId.ClaudeCode;
        var again = c.PrepareTransfer(project, receiver, [mission], true);
        Assert.True((await c.CommitTransfer(again.Id, again.Hash, false, false)).Ok);
        var successor = Assert.Single(c.Missions.Values, m => m.TransferredFromMissionId == mission);
        Assert.Equal(ProviderId.ClaudeCode, successor.Provider);
    }

    [Fact]
    public void SessionsFoundOnThisPcOpenOnlyInClaudeAccounts()
    {
        using var f = new CoordinatorFixture((_, _) => new FakeTerminal());
        var acc = Codex(f, "Codex");
        var r = f.C.ResumeExternal(acc, Guid.NewGuid().ToString());
        Assert.False(r.Ok);
        Assert.Equal("Sessions found on this PC are Claude Code sessions. Open them with a Claude Code account.", r.Message);
    }

    [Fact]
    public void SnapshotShowsProviderAndCapabilities()
    {
        using var f = new CoordinatorFixture((_, _) => new FakeTerminal());
        var c = f.C;
        var acc = c.AddAccount(AccountKind.Subscription, "Main").Id!;
        f.NewMission(acc, f.ProjectA.Path);
        c.SwitchAccount(acc);
        using var doc = JsonDocument.Parse(Json.Serialize(c.Snapshot()));
        var a = doc.RootElement.GetProperty("accounts")[0];
        Assert.Equal(("ClaudeCode", "Claude Code"), (a.GetProperty("provider").GetString(), a.GetProperty("providerName").GetString()));
        var t = doc.RootElement.GetProperty("tabs")[0];
        Assert.Equal(("ClaudeCode", "Claude"), (t.GetProperty("provider").GetString(), t.GetProperty("agent").GetString()));
        var caps = t.GetProperty("caps");
        Assert.True(caps.GetProperty("sessionScopedAllow").GetBoolean());
        Assert.True(caps.GetProperty("promptSuggestions").GetBoolean());
        Assert.Equal(typeof(ProviderCapabilities).GetProperties().Length, caps.EnumerateObject().Count());
    }
}
