using System.Text;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Ipc;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;
using AgentsToTabs.Core.Terminal;
using Xunit;

namespace AgentsToTabs.Tests;

public class R2Tests
{
    private static (string A, string B, string C) ThreeVerified(CoordinatorFixture f)
    {
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var b = f.C.AddAccount(AccountKind.Subscription, "B").Id!;
        var c = f.C.AddAccount(AccountKind.Subscription, "C").Id!;
        f.C.Accounts[a].VerifiedPrincipal = "org-a:user-a";
        f.C.Accounts[b].VerifiedPrincipal = "org-b:user-b";
        f.C.Accounts[c].VerifiedPrincipal = "org-c:user-c";
        return (a, b, c);
    }

    private static async Task<string> TransferTo(CoordinatorFixture f, string pid, string mission, string dest)
    {
        var plan = f.C.PrepareTransfer(pid, dest, [mission], true);
        Assert.False(plan.Blocked, plan.BlockReason);
        var r = await f.C.CommitTransfer(plan.Id, plan.Hash, false, false);
        Assert.True(r.Ok, r.Message);
        return plan.Id;
    }

    [Fact]
    public async Task R2_04_ReturningOwnerInheritsNoGrants()
    {
        FakeTerminal? last = null;
        LaunchSpec? spec = null;
        using var f = new CoordinatorFixture((_, s) => { spec = s; return last = new FakeTerminal(); });
        f.C.DetectClaude();
        var (a, b, _) = ThreeVerified(f);
        var m = f.NewMission(a, f.ProjectA.Path);
        var pid = f.C.GetMission(m)!.ProjectId;
        using var folderA = new TempDir();
        using var folderB = new TempDir();
        Assert.True(f.C.AddGrant(pid, new Grant { Kind = "folder", Target = folderA.Path, Write = true, Scope = "persistent" }, a).Ok);
        await TransferTo(f, pid, m, b);
        Assert.Empty(f.C.GetProject(pid)!.Grants);
        Assert.False(f.C.AddGrant(pid, new Grant { Kind = "folder", Target = folderB.Path, Scope = "persistent" }, a).Ok);
        Assert.True(f.C.AddGrant(pid, new Grant { Kind = "folder", Target = folderB.Path, Write = true, Scope = "persistent" }, b).Ok);
        var gen = f.C.GetProject(pid)!.OwnerGeneration;

        var back = await f.C.Reclaim(pid, a);
        Assert.True(back.Ok, back.Message);
        var p = f.C.GetProject(pid)!;
        Assert.Equal(a, p.OwnerAccountId);
        Assert.Empty(p.Grants);
        Assert.Equal(gen + 1, p.OwnerGeneration);

        var fresh = f.NewMission(a, f.ProjectA.Path);
        Assert.True(f.C.StartRun(fresh, false).Ok);
        Assert.DoesNotContain(spec!.Args, x => x.Contains(folderB.Path, StringComparison.OrdinalIgnoreCase) || x.Contains(folderA.Path, StringComparison.OrdinalIgnoreCase));
        await f.C.ShutdownAsync();
    }

    [Fact]
    public async Task R2_04_RecipientThirdAccountAndDoubleReclaimAreRejected()
    {
        using var f = new CoordinatorFixture();
        var (a, b, c) = ThreeVerified(f);
        var m = f.NewMission(a, f.ProjectA.Path);
        var pid = f.C.GetMission(m)!.ProjectId;
        await TransferTo(f, pid, m, b);
        var gen = f.C.GetProject(pid)!.OwnerGeneration;
        Assert.False((await f.C.Reclaim(pid, b)).Ok);
        Assert.False((await f.C.Reclaim(pid, c)).Ok);
        Assert.Equal(gen, f.C.GetProject(pid)!.OwnerGeneration);
        Assert.True((await f.C.Reclaim(pid, a)).Ok);
        Assert.False((await f.C.Reclaim(pid, a)).Ok);
    }

    [Fact]
    public async Task R2_04_OldTransferCannotBeReclaimedAfterOwnershipMovedOn()
    {
        using var f = new CoordinatorFixture();
        var (a, b, c) = ThreeVerified(f);
        var m = f.NewMission(a, f.ProjectA.Path);
        var pid = f.C.GetMission(m)!.ProjectId;
        await TransferTo(f, pid, m, b);
        var received = f.C.Missions.Values.Single(x => x.AccountId == b && x.TransferredFromMissionId == m);
        f.C.Release(received.Id, HoldKinds.ManualPause);
        await TransferTo(f, pid, received.Id, c);
        Assert.False((await f.C.Reclaim(pid, a)).Ok);
        Assert.Equal(c, f.C.GetProject(pid)!.OwnerAccountId);
        Assert.True((await f.C.Reclaim(pid, b)).Ok);
        Assert.Equal(b, f.C.GetProject(pid)!.OwnerAccountId);
    }

    [Fact]
    public async Task R2_04_ExternalReturnClearsGrants()
    {
        using var f = new CoordinatorFixture();
        var (a, _, c) = ThreeVerified(f);
        var m = f.NewMission(a, f.ProjectA.Path);
        var pid = f.C.GetMission(m)!.ProjectId;
        var plan = f.C.PrepareTransfer(pid, null, [m], true);
        Assert.False(plan.Blocked, plan.BlockReason);
        Assert.True((await f.C.CommitTransfer(plan.Id, plan.Hash, false, false)).Ok);
        using var extra = new TempDir();
        f.C.GetProject(pid)!.Grants.Add(new Grant { Kind = "folder", Target = extra.Path });
        Assert.False((await f.C.Reclaim(pid, c)).Ok);
        Assert.True((await f.C.Reclaim(pid, a)).Ok);
        Assert.Empty(f.C.GetProject(pid)!.Grants);
        Assert.Equal("None", f.C.GetProject(pid)!.TransferState);
    }

    private static (CoordinatorFixture F, string A, string M, string Controller, string Mirror) TwoViews(bool running)
    {
        var f = new CoordinatorFixture((_, _) => new FakeTerminal());
        f.C.DetectClaude();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        if (running) Assert.True(f.C.StartRun(m, false).Ok);
        var first = f.C.Workspace(a).Tabs.Single().ViewId;
        var second = f.C.OpenMission(m, mirror: true, startIfStopped: false).Id!;
        return (f, a, m, first, second);
    }

    public static IEnumerable<object[]> Mutations() => Coordinator.MissionMutations.SelectMany(n => new[] { new object[] { n, true }, new object[] { n, false } });

    [Theory]
    [MemberData(nameof(Mutations))]
    public void R2_05_EveryMutationIsRefusedFromAMirror(string name, bool running)
    {
        var (f, a, m, controller, mirror) = TwoViews(running);
        using var _f = f;
        Assert.NotNull(f.C.MutationProblem(a, name, m, mirror));
        Assert.Null(f.C.MutationProblem(a, name, m, controller));
        Assert.NotNull(f.C.MutationProblem(a, name, m, "view-that-does-not-exist"));
        Assert.NotNull(f.C.MutationProblem(a, name, null, controller));
    }

    [Fact]
    public void R2_05_StoppedSessionKeepsOneControllerAndTakeControlMovesIt()
    {
        var (f, a, m, controller, mirror) = TwoViews(running: false);
        using var _f = f;
        var tabs = f.C.Workspace(a).Tabs.Where(t => t.MissionId == m).ToList();
        Assert.Single(tabs, t => t.Role == ViewRole.Controller);
        Assert.True(f.C.TakeControl(mirror).Ok);
        Assert.NotNull(f.C.ControlProblem(a, m, controller));
        Assert.Null(f.C.ControlProblem(a, m, mirror));
    }

    [Fact]
    public async Task R2_05_ControllerSurvivesRunExitAndClosingAMirrorKeepsTheWorker()
    {
        var (f, a, m, controller, mirror) = TwoViews(running: true);
        using var _f = f;
        await f.C.CloseView(mirror, "stop");
        Assert.NotNull(f.C.RunFor(m));
        Assert.DoesNotContain(HoldKinds.ManualPause, f.C.GetMission(m)!.Holds);
        var again = f.C.OpenMission(m, mirror: true, startIfStopped: false).Id!;
        f.C.RunFor(m)!.Worker!.Kill();
        for (var i = 0; i < 50 && f.C.RunFor(m) is not null; i++) await Task.Delay(20);
        Assert.Null(f.C.ControlProblem(a, m, controller));
        Assert.NotNull(f.C.ControlProblem(a, m, again));
    }

    [Fact]
    public void R2_21_CumulativeReadingsAreNotDoubleCounted()
    {
        var t0 = DateTimeOffset.UtcNow;
        CostSegment? a = null, b = null;
        foreach (var (v, i) in new[] { 1.0, 1.0, 3.0 }.Select((v, i) => (v, i))) a = CostLedger.Observe(a, "acc", "p1", "m1", "run-a", v, t0.AddSeconds(i));
        b = CostLedger.Observe(b, "acc", "p2", "m2", "run-b", 2.0, t0.AddSeconds(5));
        var totals = CostLedger.Totals([a!, b!], "acc", "p1", "run-a", t0.AddMinutes(1));
        Assert.Equal(5.0, totals.Workspace!.Value, 6);
        Assert.Equal(3.0, totals.Session!.Value, 6);
        Assert.Equal(3.0, totals.Project!.Value, 6);
    }

    [Fact]
    public void R2_21_ResetsStaleReadingsAccountsAndMissingValues()
    {
        var t0 = DateTimeOffset.UtcNow;
        var s = CostLedger.Observe(null, "acc", "p", "m", "r", 4.0, t0);
        s = CostLedger.Observe(s, "acc", "p", "m", "r", 1.0, t0.AddSeconds(10));
        Assert.Equal(5.0, s.Total, 6);
        s = CostLedger.Observe(s, "acc", "p", "m", "r", 9.0, t0.AddSeconds(5));
        Assert.Equal(5.0, s.Total, 6);
        var other = CostLedger.Observe(null, "other", "p", "m", "r2", 7.0, t0);
        var eur = CostLedger.Observe(null, "acc", "p", "m", "r3", 7.0, t0, "EUR");
        var totals = CostLedger.Totals([s, other, eur], "acc", "p", null, t0.AddMinutes(1));
        Assert.Equal(5.0, totals.Workspace!.Value, 6);
        Assert.Null(totals.Session);
        Assert.Null(CostLedger.Totals([], "acc", "p", "r", t0).Workspace);
        Assert.Null(CostLedger.Totals([s], "acc", "p", "r", t0.AddDays(8)).Workspace);
    }

    [Fact]
    public async Task R2_21_StatusLineCostFeedsTheLedger()
    {
        FakeTerminal? t = null;
        using var f = new CoordinatorFixture((_, _) => t = new FakeTerminal());
        f.C.DetectClaude();
        var a = f.C.AddAccount(AccountKind.ApiKey, "K", "sk-ant-" + new string('a', 60)).Id!;
        var m1 = f.NewMission(a, f.ProjectA.Path);
        var m2 = f.NewMission(a, f.ProjectA.Path);
        var r1 = f.C.StartRun(m1, false).Id!;
        var r2 = f.C.StartRun(m2, false).Id!;
        foreach (var v in new[] { 1.0, 1.0, 3.0 }) { await f.C.StatusForTests(r1, new { cost = new { total_cost_usd = v } }); f.Clock = f.Clock.AddSeconds(1); }
        await f.C.StatusForTests(r2, new { cost = new { total_cost_usd = 2.0 } });
        Assert.Equal(5.0, f.C.CostFor(a, null, null).Workspace!.Value, 6);
        Assert.Equal(3.0, f.C.CostFor(a, null, r1).Session!.Value, 6);
        await f.C.ShutdownAsync();
    }
}
