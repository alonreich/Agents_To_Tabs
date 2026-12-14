using System.Text;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.History;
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

    private static (CoordinatorFixture F, string A, string M, string Run, ChangeRecord Change, string File) RunningWithChange()
    {
        var f = new CoordinatorFixture((_, _) => new FakeTerminal());
        f.C.DetectClaude();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var run = f.C.StartRun(m, false).Id!;
        f.C.HookForTests(run, new { hook_event_name = "SessionStart", session_id = f.C.GetMission(m)!.ConversationId, source = "startup", cwd = f.ProjectA.Path }).Wait();
        var p = f.C.GetProject(f.C.GetMission(m)!.ProjectId)!;
        var file = Path.Combine(f.ProjectA.Path, "x.txt");
        File.WriteAllText(file, "after\n");
        string Blob(string t) => f.C.Blobs.Put(a, Encoding.UTF8.GetBytes(t), DateTimeOffset.UtcNow.AddDays(1));
        var c = new ChangeRecord
        {
            ProjectId = p.Id, AccountId = a, OwnerGeneration = p.OwnerGeneration, At = DateTimeOffset.UtcNow, Path = "x.txt",
            OldHash = Blob("before\n"), NewHash = Blob("after\n"), Attribution = "confirmed", MissionId = m,
        };
        c.Id = HistoryStore.Insert(f.C.Db, c, DateTimeOffset.UtcNow.AddDays(1));
        return (f, a, m, run, c, file);
    }

    [Fact]
    public async Task R2_34_UndoWaitsForAWriterOfTheSameFile()
    {
        var (f, _, _, run, c, file) = RunningWithChange();
        using var _f = f;
        await f.C.HookForTests(run, new { hook_event_name = "PreToolUse", tool_name = "Write", tool_input = new { file_path = file, content = "after\n" }, tool_use_id = "w1" });
        var hash = f.C.History.PreviewRestore(c, f.ProjectA.Path, wholeFile: true).CurrentHash;
        var refused = f.C.RestoreChange(c.Id, null, hash, whole: true);
        Assert.False(refused.Ok);
        Assert.Contains("is editing", refused.Message);
        Assert.Equal("after\n", File.ReadAllText(file));

        await f.C.HookForTests(run, new { hook_event_name = "PostToolUse", tool_name = "Write", tool_input = new { file_path = file, content = "after\n" }, tool_use_id = "w1", tool_response = new { success = true } });
        var ok = f.C.RestoreChange(c.Id, null, hash, whole: true);
        Assert.True(ok.Ok, ok.Message);
        Assert.Equal("before\n", File.ReadAllText(file));
        Assert.Empty(f.C.RestoreLocks);
    }

    [Fact]
    public async Task R2_34_AgentWritesAreDeniedWhileAFileIsBeingRestored()
    {
        var (f, _, m, run, _, file) = RunningWithChange();
        using var _f = f;
        Assert.Null(f.C.BeginRestore(f.C.GetMission(m)!.ProjectId, ["x.txt"], out var token));
        Assert.NotNull(f.C.BeginRestore(f.C.GetMission(m)!.ProjectId, ["x.txt"], out _));
        var denied = await f.C.HookForTests(run, new { hook_event_name = "PreToolUse", tool_name = "Write", tool_input = new { file_path = file, content = "agent" }, tool_use_id = "w2" });
        Assert.Contains("restoring", denied.Stdout);
        f.C.EndRestore(token);
        var allowed = await f.C.HookForTests(run, new { hook_event_name = "PreToolUse", tool_name = "Write", tool_input = new { file_path = file, content = "agent" }, tool_use_id = "w3" });
        Assert.DoesNotContain("restoring", allowed.Stdout);
    }

    [Fact]
    public void R2_34_FormerControllerCannotUndoFromAnOldWindow()
    {
        var (f, a, m, controller, mirror) = TwoViews(running: true);
        using var _f = f;
        Assert.Null(f.C.MutationProblem(a, "restoreApply", m, controller));
        Assert.True(f.C.TakeControl(mirror).Ok);
        Assert.NotNull(f.C.MutationProblem(a, "restoreApply", m, controller));
        Assert.NotNull(f.C.MutationProblem(a, "restoreSet.apply", m, controller));
        Assert.Null(f.C.MutationProblem(a, "restoreApply", m, mirror));
    }

    private static object Fetch(string id) => new { hook_event_name = "PreToolUse", tool_name = "WebFetch", tool_input = new { url = "https://example.com/page", prompt = "x" }, tool_use_id = id };

    private static bool Allowed(HookResponse r) => r.Stdout.Contains("\"allow\"");

    [Fact]
    public async Task R2_10_OnceGrantAuthorizesExactlyOneOperation()
    {
        var (f, a, m, run, _, _) = RunningWithChange();
        using var _f = f;
        var pid = f.C.GetMission(m)!.ProjectId;
        Assert.False(Allowed(await f.C.HookForTests(run, Fetch("before"))));
        Assert.True(f.C.AddGrant(pid, new Grant { Kind = "network", Target = "example.com", Direction = "download", Scope = "once" }, a).Ok);
        Assert.True(Allowed(await f.C.HookForTests(run, Fetch("op1"))));
        Assert.True(Allowed(await f.C.HookForTests(run, Fetch("op1"))));
        Assert.False(Allowed(await f.C.HookForTests(run, Fetch("op2"))));
        Assert.False(f.C.AddGrant(pid, new Grant { Kind = "folder", Target = f.ProjectB.Path, Scope = "once" }, a).Ok);
        f.C.RunFor(m)!.Worker!.Kill();
        for (var i = 0; i < 50 && f.C.RunFor(m) is not null; i++) await Task.Delay(20);
        Assert.Empty(f.C.GetProject(pid)!.Grants);
    }

    [Fact]
    public async Task R2_10_SessionGrantEndsWithItsProcessAndNeverReachesAnotherLaunch()
    {
        LaunchSpec? last = null;
        using var f = new CoordinatorFixture((_, s) => { last = s; return new FakeTerminal(); });
        f.C.DetectClaude();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m1 = f.NewMission(a, f.ProjectA.Path);
        var pid = f.C.GetMission(m1)!.ProjectId;
        Assert.True(f.C.AddGrant(pid, new Grant { Kind = "folder", Target = f.ProjectB.Path, Scope = "session" }, a).Ok);
        Assert.True(f.C.StartRun(m1, false).Ok);
        Assert.Contains(last!.Args, x => x.Contains(f.ProjectB.Path, StringComparison.OrdinalIgnoreCase));
        var m2 = f.NewMission(a, f.ProjectA.Path);
        Assert.True(f.C.StartRun(m2, false).Ok);
        Assert.DoesNotContain(last!.Args, x => x.Contains(f.ProjectB.Path, StringComparison.OrdinalIgnoreCase));
        f.C.RunFor(m1)!.Worker!.Kill();
        for (var i = 0; i < 50 && f.C.RunFor(m1) is not null; i++) await Task.Delay(20);
        Assert.Empty(f.C.GetProject(pid)!.Grants);
        await f.C.ShutdownAsync();
    }

    [Fact]
    public void R2_10_UntilTomorrowEndsAtLocalMidnightAndIsRemoved()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");
        LaunchSpec? last = null;
        using var f = new CoordinatorFixture((_, s) => { last = s; return new FakeTerminal(); }, zone);
        f.Clock = new DateTimeOffset(2026, 5, 4, 21, 30, 0, TimeSpan.Zero);
        f.C.DetectClaude();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var pid = f.C.GetMission(m)!.ProjectId;
        Assert.True(f.C.AddGrant(pid, new Grant { Kind = "folder", Target = f.ProjectB.Path, Scope = "tomorrow" }, a).Ok);
        Assert.Equal(new DateTimeOffset(2026, 5, 4, 22, 0, 0, TimeSpan.Zero), f.C.GetProject(pid)!.Grants.Single().Expires);
        f.Clock = f.Clock.AddMinutes(31);
        f.C.TickForTests();
        Assert.Empty(f.C.GetProject(pid)!.Grants);
        Assert.True(f.C.StartRun(m, false).Ok);
        Assert.DoesNotContain(last!.Args, x => x.Contains(f.ProjectB.Path, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void R2_10_EndOfDayHandlesDaylightSavingChanges()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("W. Europe Standard Time");
        Assert.Equal(new DateTimeOffset(2026, 3, 28, 23, 0, 0, TimeSpan.Zero), GrantLifetime.EndOfLocalDay(new DateTimeOffset(2026, 3, 28, 12, 0, 0, TimeSpan.Zero), zone));
        Assert.Equal(new DateTimeOffset(2026, 3, 29, 22, 0, 0, TimeSpan.Zero), GrantLifetime.EndOfLocalDay(new DateTimeOffset(2026, 3, 29, 12, 0, 0, TimeSpan.Zero), zone));
        Assert.Equal(new DateTimeOffset(2026, 10, 25, 23, 0, 0, TimeSpan.Zero), GrantLifetime.EndOfLocalDay(new DateTimeOffset(2026, 10, 25, 12, 0, 0, TimeSpan.Zero), zone));
    }

    [Fact]
    public async Task R2_10_RevokeTakesEffectBeforeTheNextOperationAndLegacyGrantsKeepTheirTime()
    {
        var (f, a, m, run, _, _) = RunningWithChange();
        using var _f = f;
        var pid = f.C.GetMission(m)!.ProjectId;
        Assert.True(f.C.AddGrant(pid, new Grant { Kind = "network", Target = "example.com", Direction = "download", Scope = "persistent" }, a).Ok);
        Assert.True(Allowed(await f.C.HookForTests(run, Fetch("a1"))));
        Assert.True(f.C.RevokeGrant(pid, f.C.GetProject(pid)!.Grants.Single().Id, a).Ok);
        Assert.False(Allowed(await f.C.HookForTests(run, Fetch("a2"))));

        var legacy = new Grant { Kind = "network", Target = "example.com", Direction = "download", Scope = "session", Expires = f.Clock.AddHours(1) };
        f.C.GetProject(pid)!.Grants.Add(legacy);
        f.C.TickForTests();
        Assert.Equal("timed", legacy.Scope);
        Assert.True(Allowed(await f.C.HookForTests(run, Fetch("a3"))));
        f.Clock = f.Clock.AddHours(2);
        Assert.False(Allowed(await f.C.HookForTests(run, Fetch("a4"))));
    }
}
