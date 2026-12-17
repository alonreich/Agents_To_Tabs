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
    private static void AssertEmptyEventData(CoordinatorFixture f, string missionId, string kind)
    {
        var rows = f.C.Db.Query("SELECT json FROM events WHERE mission_id=$m AND kind=$k",
            row => row.GetString(0), ("$m", missionId), ("$k", kind));
        Assert.Equal("{}", Assert.Single(rows));
    }

    private static (string A, string B, string C) ThreeVerified(CoordinatorFixture f)
    {
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var b = f.C.AddAccount(AccountKind.Subscription, "B").Id!;
        var c = f.C.AddAccount(AccountKind.Subscription, "C").Id!;
        f.SignInProfile(a, "org-a:user-a");
        f.SignInProfile(b, "org-b:user-b");
        f.SignInProfile(c, "org-c:user-c");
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
        Assert.False(f.C.AddGrant(pid, new Grant { Kind = "network", Target = "EXAMPLE.COM", Direction = "download", Scope = "once" }, a).Ok);
        Assert.True(Allowed(await f.C.HookForTests(run, Fetch("op1"))));
        Assert.True(Allowed(await f.C.HookForTests(run, Fetch("op1"))));
        Assert.False(Allowed(await f.C.HookForTests(run, Fetch("op2"))));
        Assert.False(f.C.AddGrant(pid, new Grant { Kind = "folder", Target = f.ProjectB.Path, Scope = "once" }, a).Ok);
        f.C.RunFor(m)!.Worker!.Kill();
        for (var i = 0; i < 50 && f.C.RunFor(m) is not null; i++) await Task.Delay(20);
        Assert.Empty(f.C.GetProject(pid)!.Grants);
    }

    [Fact]
    public async Task ToolGrantCoversCurrentProjectRunsAndCanBeRevoked()
    {
        using var f = new CoordinatorFixture((_, _) => new FakeTerminal());
        f.C.DetectClaude();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var first = f.NewMission(a, f.ProjectA.Path);
        var second = f.NewMission(a, f.ProjectA.Path);
        var pid = f.C.GetMission(first)!.ProjectId;
        Assert.True(f.C.StartRun(first, false).Ok);
        Assert.True(f.C.StartRun(second, false).Ok);
        Assert.True(f.C.AddGrant(pid, new Grant { Kind = "command", Target = "mcp:sample", Scope = "session" }, a).Ok);
        var grant = Assert.Single(f.C.GetProject(pid)!.Grants);
        Assert.Equal(2, grant.RunIds.Count);
        Assert.Contains(f.C.RunFor(first)!.RunId, grant.RunIds);
        Assert.Contains(f.C.RunFor(second)!.RunId, grant.RunIds);
        Assert.True(f.C.RevokeGrant(pid, grant.Id, a).Ok);
        Assert.Empty(f.C.GetProject(pid)!.Grants);
        await f.C.ShutdownAsync();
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

    private static async Task<(CoordinatorFixture F, string A, string M, string Run, FakeTerminal T, string View)> ReadyRun()
    {
        FakeTerminal? term = null;
        var f = new CoordinatorFixture((_, _) => term = new FakeTerminal());
        f.C.DetectClaude();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var run = f.C.StartRun(m, false).Id!;
        await f.C.HookForTests(run, new { hook_event_name = "SessionStart", session_id = f.C.GetMission(m)!.ConversationId, source = "startup", cwd = f.ProjectA.Path });
        f.C.Runs[run].State = RunState.Ready;
        return (f, a, m, run, term!, f.C.Workspace(a).Tabs.Single().ViewId);
    }

    private static QueueItem Dispatch(CoordinatorFixture f, string run, string view, string text)
    {
        f.C.Runs[run].State = RunState.Ready;
        Assert.True(f.C.Submit(view, f.C.Runs[run].Lease.Generation, text, null).Ok);
        f.C.TickForTests();
        return f.C.Queue.Values.Single(q => q.State == QueueState.DispatchAttempted);
    }

    private static Task<HookResponse> Prompt(CoordinatorFixture f, string run, string m, string text) =>
        f.C.HookForTests(run, new { hook_event_name = "UserPromptSubmit", session_id = f.C.GetMission(m)!.ConversationId, prompt = text });

    [Theory]
    [InlineData("Refactor the parser so that every token keeps its source position and then update the tests for module A", "Refactor the parser so that every token keeps its source position and then update the tests for module B")]
    [InlineData("def f():\n    return 1", "def f():\n  return 1")]
    [InlineData("naïve café — ok", "naive cafe - ok")]
    public async Task R2_11_OnlyTheExactPayloadMatches(string sent, string received)
    {
        var (f, _, m, run, _, view) = await ReadyRun();
        using var _f = f;
        var q = Dispatch(f, run, view, sent);
        await Prompt(f, run, m, received);
        Assert.Equal(QueueState.DeliveryUncertain, q.State);
        Assert.Contains(HoldKinds.DeliveryUncertain, f.C.GetMission(m)!.Holds);
    }

    [Fact]
    public async Task R2_11_ExactUnicodeAndLineEndingsMatch()
    {
        var (f, _, m, run, _, view) = await ReadyRun();
        using var _f = f;
        var q = Dispatch(f, run, view, "naïve café\r\n    indented line\r\n");
        await Prompt(f, run, m, "naïve café\n    indented line");
        Assert.Equal(QueueState.Processing, q.State);
    }

    [Fact]
    public async Task R2_11_TurnEndFromAnotherConversationDoesNotCompleteWork()
    {
        var (f, _, m, run, _, view) = await ReadyRun();
        using var _f = f;
        var q = Dispatch(f, run, view, "do the thing");
        await Prompt(f, run, m, "do the thing");
        await f.C.HookForTests(run, new { hook_event_name = "Stop", session_id = "other-conversation" });
        Assert.Equal(QueueState.Processing, q.State);
        await f.C.HookForTests(run, new { hook_event_name = "Stop", session_id = f.C.GetMission(m)!.ConversationId });
        Assert.Equal(QueueState.Finished, q.State);
    }

    [Fact]
    public async Task R2_11_DirectTerminalPromptHasItsOwnProvenance()
    {
        var (f, _, m, run, _, _) = await ReadyRun();
        using var _f = f;
        await Prompt(f, run, m, "typed directly");
        var q = f.C.Queue.Values.Single();
        Assert.Equal("terminal", q.Origin);
        Assert.Equal(QueueState.Processing, q.State);
    }

    [Fact]
    public async Task R2_13_QuestionBetweenPasteAndEnterWithholdsEnter()
    {
        var (f, _, m, run, term, view) = await ReadyRun();
        using var _f = f;
        term.BeforeEnter = () => { f.C.HookForTests(run, new { hook_event_name = "Notification", notification_type = "permission_prompt", message = "Allow?" }).Wait(); return true; };
        f.C.Runs[run].State = RunState.Ready;
        Assert.True(f.C.Submit(view, f.C.Runs[run].Lease.Generation, "risky", null).Ok);
        f.C.TickForTests();
        Assert.Single(term.Pasted);
        Assert.Empty(term.Submitted);
        var q = f.C.Queue.Values.Single();
        Assert.Equal(QueueState.DeliveryUncertain, q.State);
        Assert.Contains(HoldKinds.DeliveryUncertain, f.C.GetMission(m)!.Holds);
        f.C.TickForTests();
        Assert.Single(term.Pasted);
    }

    [Fact]
    public async Task R2_13_StopBetweenPasteAndEnterWithholdsEnter()
    {
        var (f, _, m, run, term, view) = await ReadyRun();
        using var _f = f;
        term.BeforeEnter = () => { f.C.Stop(m, false); return true; };
        f.C.Runs[run].State = RunState.Ready;
        Assert.True(f.C.Submit(view, f.C.Runs[run].Lease.Generation, "work", null).Ok);
        f.C.TickForTests();
        Assert.Empty(term.Submitted);
    }

    [Fact]
    public async Task R2_13_NormalDispatchStillSubmitsOnce()
    {
        var (f, _, _, run, term, view) = await ReadyRun();
        using var _f = f;
        Dispatch(f, run, view, "ok");
        f.C.TickForTests();
        Assert.Equal(["ok"], term.Submitted);
    }

    [Fact]
    public async Task R2_12_StopWaitsOnTheFakeClockAndNeverMarksReadyByItself()
    {
        var (f, _, m, run, term, view) = await ReadyRun();
        using var _f = f;
        Dispatch(f, run, view, "long job");
        await Prompt(f, run, m, "long job");
        Assert.True(f.C.Stop(m, false).Ok);
        Assert.Contains(HoldKinds.ManualPause, f.C.GetMission(m)!.Holds);
        Assert.Equal(1, term.Interrupts);
        Assert.False(f.C.StillStopping(f.C.Runs[run]));
        f.Clock = f.Clock.AddSeconds(7);
        f.C.TickForTests();
        Assert.True(f.C.StillStopping(f.C.Runs[run]));
        AssertEmptyEventData(f, m, "stop-unconfirmed");
        Assert.NotEqual(RunState.Ready, f.C.Runs[run].State);
        f.C.ResumeQueue(m);
        Assert.True(f.C.Submit(view, f.C.Runs[run].Lease.Generation, "next", null).Ok);
        f.C.TickForTests();
        Assert.Equal(["long job"], term.Submitted);
        await f.C.HookForTests(run, new { hook_event_name = "Stop", session_id = f.C.GetMission(m)!.ConversationId });
        Assert.False(f.C.StillStopping(f.C.Runs[run]));
    }

    [Fact]
    public async Task R2_12_ForceStopEndsOnlyThisRun()
    {
        FakeTerminal? first = null, second = null;
        using var f = new CoordinatorFixture((_, _) => first is null ? first = new FakeTerminal() : second = new FakeTerminal());
        f.C.DetectClaude();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m1 = f.NewMission(a, f.ProjectA.Path);
        var m2 = f.NewMission(a, f.ProjectA.Path);
        f.C.StartRun(m1, false);
        f.C.StartRun(m2, false);
        f.C.Stop(m1, false);
        f.Clock = f.Clock.AddSeconds(7);
        Assert.True((await f.C.StopMissionProcess(m1)).Ok);
        Assert.Null(f.C.RunFor(m1));
        Assert.NotNull(f.C.RunFor(m2));
        Assert.Contains(HoldKinds.ManualPause, f.C.GetMission(m1)!.Holds);
        await f.C.ShutdownAsync();
    }

    private static async Task<(CoordinatorFixture F, string M, string Run, FakeTerminal T, string View, string Correction, string MainDraft)> StoppedForEdit()
    {
        var (f, a, m, run, term, view) = await ReadyRun();
        var main = f.C.GetDrafts(m).First(d => d.Kind == "main");
        Assert.True(f.C.SaveDraftText(main.Id, "my unsent idea", main.Revision, true, 0, 0, 0).Ok);
        Dispatch(f, run, view, "original request");
        await Prompt(f, run, m, "original request");
        Assert.True(f.C.Submit(view, f.C.Runs[run].Lease.Generation, "waiting one", null).Ok);
        Assert.True(f.C.Submit(view, f.C.Runs[run].Lease.Generation, "waiting two", null).Ok);
        var stop = f.C.Stop(m, true);
        Assert.True(stop.Ok);
        await f.C.HookForTests(run, new { hook_event_name = "Stop", session_id = f.C.GetMission(m)!.ConversationId });
        return (f, m, run, term, view, stop.Id!, main.Id);
    }

    [Fact]
    public async Task R2_14_CorrectionGoesFirstAndTheRestWaitsForExplicitResume()
    {
        var (f, m, run, term, view, correction, mainDraft) = await StoppedForEdit();
        using var _f = f;
        var d = f.C.GetDrafts(m).Single(x => x.Id == correction);
        Assert.True(f.C.SaveDraftText(correction, "corrected request", d.Revision, true, 0, 0, 0).Ok);
        Assert.True(f.C.Submit(view, f.C.Runs[run].Lease.Generation, "corrected request", correction, true).Ok);
        f.C.Runs[run].State = RunState.Ready;
        f.Clock = f.Clock.AddMinutes(1);
        f.C.TickForTests();
        Assert.Equal(["original request", "corrected request"], term.Submitted);
        await Prompt(f, run, m, "corrected request");
        await f.C.HookForTests(run, new { hook_event_name = "Stop", session_id = f.C.GetMission(m)!.ConversationId });
        f.C.TickForTests();
        Assert.Equal(2, term.Submitted.Count);
        Assert.True(f.C.ResumeAfterStopEdit(m).Ok);
        AssertEmptyEventData(f, m, "stop-edit-resumed");
        f.Clock = f.Clock.AddMinutes(1);
        f.C.TickForTests();
        Assert.Equal("waiting one", term.Submitted[^1]);
        Assert.Equal("my unsent idea", f.C.GetDrafts(m).Single(x => x.Id == mainDraft).Text);
    }

    [Fact]
    public async Task R2_14_OtherCorrectionsCannotPassTheHold()
    {
        var (f, m, run, term, view, _, mainDraft) = await StoppedForEdit();
        using var _f = f;
        Assert.True(f.C.Submit(view, f.C.Runs[run].Lease.Generation, "my unsent idea", mainDraft, true).Ok);
        f.Clock = f.Clock.AddMinutes(1);
        f.C.TickForTests();
        Assert.Equal(["original request"], term.Submitted);
    }

    [Fact]
    public async Task R2_14_CancelKeepsTextAndBacklogPaused()
    {
        var (f, m, run, term, _, correction, _) = await StoppedForEdit();
        using var _f = f;
        Assert.True(f.C.CancelCorrection(m).Ok);
        Assert.False(f.C.CancelCorrection(m).Ok);
        AssertEmptyEventData(f, m, "stop-edit-cancelled");
        var mm = f.C.GetMission(m)!;
        Assert.DoesNotContain(HoldKinds.StopEdit, mm.Holds);
        Assert.Contains(HoldKinds.ManualPause, mm.Holds);
        Assert.Equal("recovered", f.C.GetDrafts(m).Single(x => x.Id == correction).Kind);
        f.C.TickForTests();
        Assert.Equal(["original request"], term.Submitted);
    }

    [Fact]
    public async Task R2_14_ResumeClearsOnlyTheStopEditHoldAndSecondStopReusesTheCorrection()
    {
        var (f, m, run, _, _, correction, _) = await StoppedForEdit();
        using var _f = f;
        Assert.Equal(correction, f.C.Stop(m, true).Id);
        f.C.Hold(m, HoldKinds.ManualPause);
        Assert.True(f.C.ResumeAfterStopEdit(m).Ok);
        Assert.Contains(HoldKinds.ManualPause, f.C.GetMission(m)!.Holds);
        Assert.False(f.C.ResumeAfterStopEdit(m).Ok);
    }

    private static string QueueStopped(CoordinatorFixture f, string a, string text = "queued work")
    {
        var m = f.NewMission(a, f.ProjectA.Path);
        var view = f.C.Workspace(a).Tabs.Single(t => t.MissionId == m).ViewId;
        Assert.True(f.C.Submit(view, 0, text, null).Ok);
        return m;
    }

    [Fact]
    public async Task R2_15_EligibleStoppedMissionStartsOnceWithoutAVisibleTab()
    {
        var starts = 0;
        using var f = new CoordinatorFixture((_, _) => { starts++; return new FakeTerminal(); });
        f.C.DetectClaude();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = QueueStopped(f, a);
        var tab = f.C.Workspace(a).Tabs.Single(t => t.MissionId == m);
        Assert.True((await f.C.CloseView(tab.ViewId, "background")).Ok);
        f.C.TickForTests();
        f.C.TickForTests();
        Assert.Equal(1, starts);
        AssertEmptyEventData(f, m, "autostart");
        Assert.NotNull(f.C.RunFor(m));
        Assert.Single(f.C.Workspace(a).Tabs, t => t.MissionId == m);
    }

    [Fact]
    public void R2_15_HeldOrHandedOverWorkNeverStartsByItself()
    {
        var starts = 0;
        using var f = new CoordinatorFixture((_, _) => { starts++; return new FakeTerminal(); });
        f.C.DetectClaude();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var paused = QueueStopped(f, a);
        f.C.Hold(paused, HoldKinds.ManualPause);
        var owned = QueueStopped(f, a);
        f.C.Hold(owned, HoldKinds.Ownership);
        f.C.TickForTests();
        Assert.Equal(0, starts);
    }

    [Fact]
    public void R2_15_FailedStartsBackOffThenPauseWithRetry()
    {
        var fail = true;
        var attempts = 0;
        using var f = new CoordinatorFixture((_, _) => { attempts++; if (fail) throw new InvalidOperationException("cannot launch"); return new FakeTerminal(); });
        f.C.DetectClaude();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = QueueStopped(f, a);
        f.C.TickForTests();
        Assert.Equal(1, attempts);
        f.C.TickForTests();
        Assert.Equal(1, attempts);
        f.Clock = f.Clock.AddMinutes(3);
        f.C.TickForTests();
        Assert.Equal(2, attempts);
        Assert.DoesNotContain(HoldKinds.ManualPause, f.C.GetMission(m)!.Holds);
        f.Clock = f.Clock.AddMinutes(5);
        f.C.TickForTests();
        Assert.Equal(3, attempts);
        Assert.Contains(HoldKinds.ManualPause, f.C.GetMission(m)!.Holds);
        f.Clock = f.Clock.AddHours(1);
        f.C.TickForTests();
        Assert.Equal(3, attempts);
        fail = false;
        Assert.True(f.C.RetryStart(m).Ok);
        Assert.NotNull(f.C.RunFor(m));
    }

    [Fact]
    public void R2_15_StartsRespectTheConcurrencyLimit()
    {
        using var f = new CoordinatorFixture((_, _) => new FakeTerminal());
        f.C.DetectClaude();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        f.C.Settings.MaxConcurrentStarts = 2;
        var ms = Enumerable.Range(0, 4).Select(i => QueueStopped(f, a, "job " + i)).ToList();
        f.C.TickForTests();
        Assert.Equal(2, ms.Count(m => f.C.RunFor(m) is not null));
    }

    private static object Write(string file, string id) => new { hook_event_name = "PreToolUse", tool_name = "Write", tool_input = new { file_path = file, content = "x" }, tool_use_id = id };
    private static object Wrote(string file, string id) => new { hook_event_name = "PostToolUse", tool_name = "Write", tool_input = new { file_path = file, content = "x" }, tool_use_id = id, tool_response = new { success = true } };
    private static object Read(string file, string id) => new { hook_event_name = "PreToolUse", tool_name = "Read", tool_input = new { file_path = file }, tool_use_id = id };

    private static async Task<(CoordinatorFixture F, string R1, string R2, string M1)> TwoWriters()
    {
        var f = new CoordinatorFixture((_, _) => new FakeTerminal());
        f.C.DetectClaude();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m1 = f.NewMission(a, f.ProjectA.Path);
        var m2 = f.NewMission(a, f.ProjectA.Path);
        var r1 = f.C.StartRun(m1, false).Id!;
        var r2 = f.C.StartRun(m2, false).Id!;
        foreach (var (r, m) in new[] { (r1, m1), (r2, m2) })
        {
            await f.C.HookForTests(r, new { hook_event_name = "SessionStart", session_id = f.C.GetMission(m)!.ConversationId, source = "startup", cwd = f.ProjectA.Path });
            await f.C.HookForTests(r, new { hook_event_name = "UserPromptSubmit", session_id = f.C.GetMission(m)!.ConversationId, prompt = "work" });
        }
        return (f, r1, r2, m1);
    }

    [Fact]
    public async Task R2_16_LongWriteStaysProtectedAndOnlyItsOwnCompletionReleasesIt()
    {
        var (f, r1, r2, _) = await TwoWriters();
        using var _f = f;
        var file = Path.Combine(f.ProjectA.Path, "shared.txt");
        var other = Path.Combine(f.ProjectA.Path, "other.txt");
        await f.C.HookForTests(r1, Write(file, "t1"));
        for (var i = 0; i < 6; i++) { f.Clock = f.Clock.AddSeconds(50); f.C.TickForTests(); }
        Assert.False(Allowed(await f.C.HookForTests(r2, Write(file, "u1"))));
        Assert.True(Allowed(await f.C.HookForTests(r2, Read(file, "u2"))) || !(await f.C.HookForTests(r2, Read(file, "u3"))).Stdout.Contains("deny"));
        Assert.True(Allowed(await f.C.HookForTests(r2, Write(other, "u4"))));
        await f.C.HookForTests(r1, Wrote(file, "t-other"));
        await f.C.HookForTests(r1, new { hook_event_name = "PostToolUse", tool_name = "Write", tool_input = new { file_path = file } });
        Assert.False(Allowed(await f.C.HookForTests(r2, Write(file, "u5"))));
        await f.C.HookForTests(r1, Wrote(file, "t1"));
        Assert.True(Allowed(await f.C.HookForTests(r2, Write(file, "u6"))));
    }

    [Fact]
    public async Task R2_16_CrashedWriterLeavesTheFileProtectedUntilReviewed()
    {
        var (f, r1, r2, m1) = await TwoWriters();
        using var _f = f;
        var file = Path.Combine(f.ProjectA.Path, "shared.txt");
        await f.C.HookForTests(r1, Write(file, "t1"));
        f.C.RunFor(m1)!.Worker!.Kill();
        for (var i = 0; i < 50 && f.C.RunFor(m1) is not null; i++) await Task.Delay(20);
        Assert.False(Allowed(await f.C.HookForTests(r2, Write(file, "u1"))));
    }

    private static (CoordinatorFixture F, string M, string Transcript) ExternalMission(Func<string, LaunchSpec, ITerminal>? terminal = null)
    {
        var f = new CoordinatorFixture(terminal ?? ((_, _) => new FakeTerminal()));
        f.C.DetectClaude();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var transcript = Path.Combine(f.Data.Path, "conv.jsonl");
        File.WriteAllText(transcript, "{}");
        File.SetLastWriteTimeUtc(transcript, DateTime.UtcNow.AddHours(-5));
        var mm = f.C.GetMission(m)!;
        mm.External = true;
        mm.ExternalTranscript = transcript;
        mm.Started = true;
        f.C.SaveMission(mm);
        return (f, m, transcript);
    }

    [Fact]
    public void R2_17_OldTranscriptWithAnotherClaudeRunningIsUncertainNotWritable()
    {
        var (f, m, _) = ExternalMission();
        using var _f = f;
        f.ForeignClaude = 1;
        Assert.Equal("uncertain", f.C.ExternalActivityFor(f.C.GetMission(m)!));
        Assert.False(f.C.StartRun(m, true).Ok);
        f.ForeignClaude = null;
        Assert.Equal("uncertain", f.C.ExternalActivityFor(f.C.GetMission(m)!));
        Assert.False(f.C.StartRun(m, true).Ok);
    }

    [Fact]
    public void R2_17_RecentWriteIsActiveAndCannotBeConfirmedAway()
    {
        var (f, m, transcript) = ExternalMission();
        using var _f = f;
        File.SetLastWriteTimeUtc(transcript, DateTime.UtcNow);
        Assert.Equal("active", f.C.ExternalActivityFor(f.C.GetMission(m)!));
        Assert.False(f.C.ConfirmExternalClosed(m).Ok);
        Assert.False(f.C.StartRun(m, true).Ok);
    }

    [Fact]
    public void R2_17_ExplicitConfirmationAllowsOneResumeAndANewWriteRevokesIt()
    {
        var starts = 0;
        var (f, m, transcript) = ExternalMission((_, _) => { starts++; return new FakeTerminal(); });
        using var _f = f;
        f.Clock = DateTimeOffset.UtcNow;
        f.ForeignClaude = 1;
        Assert.True(f.C.ConfirmExternalClosed(m).Ok);
        AssertEmptyEventData(f, m, "external-closed-confirmed");
        Assert.Equal("closed", f.C.ExternalActivityFor(f.C.GetMission(m)!));
        File.SetLastWriteTimeUtc(transcript, DateTime.UtcNow.AddMinutes(-4));
        f.C.GetMission(m)!.ExternalClosedConfirmedAt = f.Clock.AddMinutes(-5);
        Assert.Equal("uncertain", f.C.ExternalActivityFor(f.C.GetMission(m)!));
        f.C.GetMission(m)!.ExternalClosedConfirmedAt = f.Clock;
        f.Clock = f.Clock.AddMinutes(11);
        Assert.Equal("uncertain", f.C.ExternalActivityFor(f.C.GetMission(m)!));
        Assert.True(f.C.ConfirmExternalClosed(m).Ok);
        Assert.True(f.C.StartRun(m, true).Ok);
        Assert.True(f.C.StartRun(m, true).Ok);
        Assert.Equal(1, starts);
    }

    [Fact]
    public async Task R2_19_BusyCompletionNeedsAnOverrideThatNamesTheWaitingTabs()
    {
        var (f, a, m, run, _, view) = await ReadyRun();
        using var _f = f;
        var w1 = f.NewMission(a, f.ProjectA.Path);
        var w2 = f.NewMission(a, f.ProjectA.Path);
        Assert.True(f.C.WaitFor(w1, m).Ok);
        Assert.True(f.C.WaitFor(w2, m).Ok);
        Dispatch(f, run, view, "busy");
        await Prompt(f, run, m, "busy");
        var refused = f.C.MarkComplete(m, null);
        Assert.False(refused.Ok);
        Assert.Contains(f.C.GetMission(w1)!.DisplayName(), refused.Message);
        Assert.DoesNotContain("Tab ", refused.Message);
        Assert.Equal(MissionStatus.Open, f.C.GetMission(m)!.Status);
        Assert.Contains(HoldKinds.Dependency, f.C.GetMission(w1)!.Holds);
        Assert.Contains(HoldKinds.Dependency, f.C.GetMission(w2)!.Holds);
        Assert.True(f.C.MarkComplete(m, null, overrideActive: true).Ok);
        Assert.DoesNotContain(HoldKinds.Dependency, f.C.GetMission(w1)!.Holds);
        Assert.False(f.C.MarkComplete(m, null, overrideActive: true).Ok);
    }

    [Fact]
    public void R2_19_TwoBlockersReleaseOnlyWhenBothAreDoneAndReopenHoldsAgain()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var b1 = f.NewMission(a, f.ProjectA.Path);
        var b2 = f.NewMission(a, f.ProjectA.Path);
        var w = f.NewMission(a, f.ProjectA.Path);
        Assert.True(f.C.WaitFor(w, b1).Ok);
        Assert.True(f.C.WaitFor(w, b2).Ok);
        Assert.False(f.C.WaitFor(b1, w).Ok);
        Assert.True(f.C.MarkComplete(b1, null).Ok);
        var held = f.C.GetMission(w)!;
        Assert.Contains(HoldKinds.Dependency, held.Holds);
        Assert.Contains(held.DependsOn, d => !d.Satisfied && d.Reason!.Contains(f.C.GetMission(b2)!.DisplayName()) && !d.Reason.Contains("Tab "));
        Assert.True(f.C.MarkComplete(b2, null).Ok);
        Assert.DoesNotContain(HoldKinds.Dependency, f.C.GetMission(w)!.Holds);
        Assert.True(f.C.Reopen(b2).Ok);
        Assert.Contains(HoldKinds.Dependency, f.C.GetMission(w)!.Holds);
    }

    [Fact]
    public void R2_19_PreExistingArtifactDoesNotSatisfyTheWait()
    {
        var on = new Mission { TabNumber = 2 };
        var from = new Mission { TabNumber = 3 };
        var link = Dependencies.Link(from, on, "artifact", "out.txt", null, "hash-old");
        var missions = new Dictionary<string, Mission> { [on.Id] = on };
        Dependencies.Reevaluate(from, missions, _ => "hash-old");
        Assert.False(link.Satisfied);
        Dependencies.Reevaluate(from, missions, _ => null);
        Assert.False(link.Satisfied);
        Dependencies.Reevaluate(from, missions, _ => "hash-new");
        Assert.True(link.Satisfied);
    }

    [Fact]
    public async Task R2_20_DependenciesFollowTheTransferAndPrivateBlockersStayAnonymous()
    {
        using var f = new CoordinatorFixture();
        var (a, b, _) = ThreeVerified(f);
        var ma = f.NewMission(a, f.ProjectA.Path);
        var mb = f.NewMission(a, f.ProjectA.Path);
        var mc = f.NewMission(a, f.ProjectA.Path);
        f.C.Rename(mc, "PrivateCanaryTitle");
        Assert.True(f.C.WaitFor(mb, ma).Ok);
        Assert.True(f.C.WaitFor(mb, mc).Ok);
        var pid = f.C.GetMission(ma)!.ProjectId;
        var plan = f.C.PrepareTransfer(pid, b, [ma, mb], true);
        Assert.False(plan.Blocked, plan.BlockReason);
        Assert.DoesNotContain("PrivateCanaryTitle", plan.Text);
        Assert.True((await f.C.CommitTransfer(plan.Id, plan.Hash, false, false)).Ok);
        var ra = f.C.Missions.Values.Single(x => x.AccountId == b && x.TransferredFromMissionId == ma);
        var rb = f.C.Missions.Values.Single(x => x.AccountId == b && x.TransferredFromMissionId == mb);
        Assert.Equal(2, rb.DependsOn.Count);
        Assert.Contains(rb.DependsOn, d => d.OnMissionId == ra.Id);
        var anon = rb.DependsOn.Single(d => d.Condition == Dependencies.LeftBehind);
        Assert.DoesNotContain(rb.DependsOn, d => d.OnMissionId == mc || d.OnMissionId == ma);
        Assert.DoesNotContain("PrivateCanaryTitle", anon.Reason);
        Assert.Contains(HoldKinds.Dependency, rb.Holds);
        f.C.ClearReviewHold(rb.Id);
        Assert.Contains(HoldKinds.Dependency, f.C.GetMission(rb.Id)!.Holds);
        f.C.Release(ra.Id, HoldKinds.ManualPause);
        Assert.True(f.C.MarkComplete(ra.Id, null, overrideActive: true).Ok);
        Assert.Contains(HoldKinds.Dependency, f.C.GetMission(rb.Id)!.Holds);
        Assert.True(f.C.RemoveWait(rb.Id, anon.OnMissionId).Ok);
        Assert.DoesNotContain(HoldKinds.Dependency, f.C.GetMission(rb.Id)!.Holds);
        Assert.Contains(HoldKinds.Dependency, f.C.GetMission(mb)!.Holds.Concat(f.C.GetMission(mb)!.DependsOn.Where(d => !d.Satisfied).Select(_ => HoldKinds.Dependency)));
    }

    private static UsageEvaluation Eval(double? five, double? remainingMin, double? week, List<UsageDecision>? decisions = null)
    {
        var now = new DateTimeOffset(2026, 5, 4, 9, 0, 0, TimeSpan.Zero);
        var obs = new UsageObservation
        {
            AccountId = "a", ObservedAt = now, FiveHourPct = five, WeeklyPct = week,
            FiveHourReset = remainingMin is { } r ? now.AddMinutes(r) : null, WeeklyReset = now.AddDays(3),
        };
        return UsageEvaluator.Evaluate("a", obs, now, new AppSettings(), decisions ?? []);
    }

    [Theory]
    [InlineData(94.9, 300.0, 10.0, false, false)]
    [InlineData(95.0, 119.0, 10.0, false, false)]
    [InlineData(95.0, 120.0, 10.0, true, false)]
    [InlineData(10.0, 300.0, 97.9, false, false)]
    [InlineData(10.0, 300.0, 98.0, false, true)]
    [InlineData(96.0, 200.0, 99.0, true, true)]
    public void R2_25_ThresholdBoundaries(double five, double remaining, double week, bool fiveHold, bool weekHold)
    {
        var ev = Eval(five, remaining, week);
        Assert.Equal(fiveHold, ev.Holds.Contains(HoldKinds.UsageFiveHour));
        Assert.Equal(weekHold, ev.Holds.Contains(HoldKinds.UsageWeekly));
    }

    [Fact]
    public void R2_25_UnknownResetHoldsCautiouslyAndHundredIsExhausted()
    {
        Assert.Contains(HoldKinds.UsageFiveHour, Eval(95, null, 10).Holds);
        var ev = Eval(100, 60, 10);
        Assert.True(ev.Exhausted);
        Assert.Contains(HoldKinds.UsageExhausted, ev.Holds);
    }

    [Fact]
    public void R2_25_AnsweringOneDecisionLeavesTheOtherInEffect()
    {
        var decisions = new List<UsageDecision>();
        var ev = Eval(96, 200, 99, decisions);
        Assert.Equal(2, ev.NeedsAnswer.Count);
        var week = ev.NeedsAnswer.Single(d => d.Kind == "week");
        UsageEvaluator.Answer([week], UsageDecisionState.Continue, true);
        var after = Eval(96, 200, 99, decisions);
        Assert.DoesNotContain(HoldKinds.UsageWeekly, after.Holds);
        Assert.Contains(HoldKinds.UsageFiveHour, after.Holds);
        Assert.True(decisions.Single(d => d.Kind == "5h").AutoResume);
    }

    [Fact]
    public async Task R2_25_DecisionCoversBackgroundMissionsInEveryProject()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m1 = f.NewMission(a, f.ProjectA.Path);
        var m2 = f.NewMission(a, f.ProjectB.Path);
        var tab = f.C.Workspace(a).Tabs.Single(t => t.MissionId == m2);
        Assert.True((await f.C.CloseView(tab.ViewId, "background")).Ok);
        lock (f.C.GateForTests)
            f.C.RecordUsage(new UsageObservation { AccountId = a, ObservedAt = f.Clock, FiveHourPct = 96, FiveHourReset = f.Clock.AddHours(3), WeeklyPct = 10, WeeklyReset = f.Clock.AddDays(3) });
        Assert.Contains(HoldKinds.UsageFiveHour, f.C.GetMission(m1)!.Holds);
        Assert.Contains(HoldKinds.UsageFiveHour, f.C.GetMission(m2)!.Holds);
    }

    [Fact]
    public void R2_22_InheritedWeeklyKeepsItsOwnTimeAndCannotProveAReset()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var t0 = f.Clock;
        lock (f.C.GateForTests)
        {
            f.C.RecordUsage(new UsageObservation { AccountId = a, ObservedAt = t0, FiveHourPct = 20, FiveHourReset = t0.AddHours(4), WeeklyPct = 99, WeeklyReset = t0.AddMinutes(30) });
            f.Clock = t0.AddMinutes(10);
            f.C.RecordUsage(new UsageObservation { AccountId = a, ObservedAt = f.Clock, FiveHourPct = 25, FiveHourReset = t0.AddHours(4) });
        }
        var u = f.C.LatestUsage[a];
        Assert.Equal(t0, u.WeeklySeenAt);
        Assert.Equal(t0.AddMinutes(10), u.FiveHourSeenAt);
        var decision = new UsageDecision { AccountId = "x", Kind = "week", ResetAt = t0.AddMinutes(30), TriggerPct = 98 };
        var later = new UsageObservation { AccountId = "x", ObservedAt = t0.AddMinutes(40), FiveHourPct = 25, FiveHourSeenAt = t0.AddMinutes(40), WeeklyPct = 5, WeeklySeenAt = t0, WeeklyReset = t0.AddDays(7) };
        var ev = UsageEvaluator.Evaluate("x", later, t0.AddMinutes(41), new AppSettings(), [decision]);
        Assert.Empty(ev.Cleared);
        later.WeeklySeenAt = t0.AddMinutes(40);
        ev = UsageEvaluator.Evaluate("x", later, t0.AddMinutes(41), new AppSettings(), [decision]);
        Assert.Single(ev.Cleared);
    }

    [Fact]
    public void R2_22_OutOfOrderSampleIsIgnored()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        lock (f.C.GateForTests)
        {
            f.C.RecordUsage(new UsageObservation { AccountId = a, ObservedAt = f.Clock, FiveHourPct = 50, FiveHourReset = f.Clock.AddHours(2) });
            f.C.RecordUsage(new UsageObservation { AccountId = a, ObservedAt = f.Clock.AddMinutes(-5), FiveHourPct = 10, FiveHourReset = f.Clock.AddHours(2) });
        }
        Assert.Equal(50, f.C.LatestUsage[a].FiveHourPct);
    }

    [Theory]
    [InlineData("Invalid API key · Please run /login", false, RefusalKind.Authentication)]
    [InlineData("Your credit balance is too low to access the Anthropic API", true, RefusalKind.Billing)]
    [InlineData("You have reached your specified API usage limits", true, RefusalKind.ApiSpendCap)]
    [InlineData("Claude usage limit reached. Your limit will reset at 5pm", false, RefusalKind.SubscriptionLimit)]
    [InlineData("429 rate_limit_error: please try again in 30 seconds", true, RefusalKind.Throttle)]
    [InlineData("API Error: fetch failed (ECONNRESET)", false, RefusalKind.Connectivity)]
    [InlineData("Tool failed: file not found", false, RefusalKind.None)]
    public void R2_24_RefusalsAreClassifiedSeparately(string error, bool api, RefusalKind expected)
    {
        Assert.Equal(expected, Refusals.Classify(error, api).Kind);
    }

    [Fact]
    public void R2_24_ThrottleUsesTheRetryTime()
    {
        var (_, retry) = Refusals.Classify("429: try again in 30 seconds", true);
        Assert.Equal(TimeSpan.FromSeconds(30), retry);
        Assert.Equal(TimeSpan.FromSeconds(60), Refusals.Backoff(TimeSpan.FromSeconds(30), 2));
    }

    [Fact]
    public async Task R2_24_ApiSpendCapPausesUntilRecheckAndSuccessDoesNotClearIt()
    {
        FakeTerminal? term = null;
        using var f = new CoordinatorFixture((_, _) => term = new FakeTerminal());
        f.C.DetectClaude();
        var a = f.C.AddAccount(AccountKind.ApiKey, "K", "sk-ant-" + new string('b', 60)).Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var run = f.C.StartRun(m, false).Id!;
        var cid = f.C.GetMission(m)!.ConversationId;
        await f.C.HookForTests(run, new { hook_event_name = "SessionStart", session_id = cid, source = "startup", cwd = f.ProjectA.Path });
        await f.C.HookForTests(run, new { hook_event_name = "StopFailure", session_id = cid, error = "You have reached your specified API usage limits" });
        Assert.Contains(HoldKinds.ProviderRefused, f.C.GetMission(m)!.Holds);
        Assert.DoesNotContain(HoldKinds.UsageExhausted, f.C.GetMission(m)!.Holds);
        await f.C.StatusForTests(run, new { cost = new { total_cost_usd = 1.0 } });
        await f.C.HookForTests(run, new { hook_event_name = "Stop", session_id = cid });
        f.Clock = f.Clock.AddHours(3);
        f.C.TickForTests();
        Assert.Contains(HoldKinds.ProviderRefused, f.C.GetMission(m)!.Holds);
        var m2 = f.NewMission(a, f.ProjectA.Path);
        f.C.TickForTests();
        Assert.Contains(HoldKinds.ProviderRefused, f.C.GetMission(m2)!.Holds);
        Assert.True(f.C.RecheckProvider(a).Ok);
        Assert.DoesNotContain(HoldKinds.ProviderRefused, f.C.GetMission(m)!.Holds);
        await f.C.ShutdownAsync();
    }

    [Fact]
    public async Task R2_24_ThrottleReleasesByItselfAfterTheRetryTime()
    {
        var (f, _, m, run, _, _) = await ReadyRun();
        using var _f = f;
        await f.C.HookForTests(run, new { hook_event_name = "StopFailure", session_id = f.C.GetMission(m)!.ConversationId, error = "429 Too Many Requests, try again in 30 seconds" });
        Assert.Contains(HoldKinds.ProviderRefused, f.C.GetMission(m)!.Holds);
        f.Clock = f.Clock.AddSeconds(20);
        f.C.TickForTests();
        Assert.Contains(HoldKinds.ProviderRefused, f.C.GetMission(m)!.Holds);
        f.Clock = f.Clock.AddSeconds(15);
        f.C.TickForTests();
        Assert.DoesNotContain(HoldKinds.ProviderRefused, f.C.GetMission(m)!.Holds);
    }

    private static void SignIn(CoordinatorFixture f, string accountId, string uuid)
    {
        var dir = f.C.Accounts[accountId].ConfigDir!;
        File.WriteAllText(Path.Combine(dir, ".claude.json"), "{\"oauthAccount\":{\"accountUuid\":\"" + uuid + "\",\"emailAddress\":\"" + uuid + "@example.invalid\"}}");
        lock (f.C.GateForTests) f.C.VerifyAccountLocked(f.C.Accounts[accountId]);
    }

    [Fact]
    public void R2_26_IdentityChangeHoldsWorkAndRestoringTheOldSignInReleasesIt()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        SignIn(f, a, "uuid-old");
        var m = f.NewMission(a, f.ProjectA.Path);
        SignIn(f, a, "uuid-new");
        Assert.Contains(HoldKinds.Billing, f.C.GetMission(m)!.Holds);
        var m2 = f.NewMission(a, f.ProjectA.Path);
        f.C.TickForTests();
        Assert.Contains(HoldKinds.Billing, f.C.GetMission(m2)!.Holds);
        Assert.Equal("uuid-old@example.invalid", f.C.Accounts[a].PreviousEmail);
        SignIn(f, a, "uuid-old");
        Assert.DoesNotContain(HoldKinds.Billing, f.C.GetMission(m)!.Holds);
        Assert.Null(f.C.Accounts[a].IdentityChangedAt);
    }

    [Fact]
    public void R2_26_StaleConfirmationIsRejectedAndUnrelatedHoldsStay()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        SignIn(f, a, "uuid-1");
        var m = f.NewMission(a, f.ProjectA.Path);
        f.C.Hold(m, HoldKinds.ManualPause);
        SignIn(f, a, "uuid-2");
        var seen = f.C.Accounts[a].IdentityRevision;
        SignIn(f, a, "uuid-3");
        Assert.False(f.C.ConfirmBilling(a, seen).Ok);
        Assert.Contains(HoldKinds.Billing, f.C.GetMission(m)!.Holds);
        Assert.True(f.C.ConfirmBilling(a, f.C.Accounts[a].IdentityRevision).Ok);
        Assert.DoesNotContain(HoldKinds.Billing, f.C.GetMission(m)!.Holds);
        Assert.Contains(HoldKinds.ManualPause, f.C.GetMission(m)!.Holds);
        Assert.False(f.C.ConfirmBilling(a).Ok);
        SignIn(f, a, "uuid-3");
        Assert.DoesNotContain(HoldKinds.Billing, f.C.GetMission(m)!.Holds);
    }

    [Fact]
    public void R2_23_SharedAllowancePausesBothProfilesButNotADistinctOne()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var b = f.C.AddAccount(AccountKind.Subscription, "B").Id!;
        var c = f.C.AddAccount(AccountKind.Subscription, "C").Id!;
        var d = f.C.AddAccount(AccountKind.Subscription, "D").Id!;
        SignIn(f, a, "same");
        SignIn(f, b, "same");
        SignIn(f, c, "other");
        using var pc = new TempDir();
        using var pd = new TempDir();
        var ma = f.NewMission(a, f.ProjectA.Path);
        var mb = f.NewMission(b, f.ProjectB.Path);
        var mc = f.NewMission(c, pc.Path);
        var md = f.NewMission(d, pd.Path);
        lock (f.C.GateForTests)
            f.C.RecordUsage(new UsageObservation { AccountId = a, ObservedAt = f.Clock, FiveHourPct = 10, FiveHourReset = f.Clock.AddHours(3), WeeklyPct = 99, WeeklyReset = f.Clock.AddDays(2) });
        Assert.Contains(HoldKinds.UsageWeekly, f.C.GetMission(ma)!.Holds);
        Assert.Contains(HoldKinds.UsageWeekly, f.C.GetMission(mb)!.Holds);
        Assert.DoesNotContain(HoldKinds.UsageWeekly, f.C.GetMission(mc)!.Holds);
        Assert.DoesNotContain(HoldKinds.UsageWeekly, f.C.GetMission(md)!.Holds);
        Assert.True(f.C.AnswerUsage(a, "continue", true).Ok);
        Assert.DoesNotContain(HoldKinds.UsageWeekly, f.C.GetMission(mb)!.Holds);
        Assert.Single(f.C.UsageDecisions, x => x.AccountId == b && x.State == UsageDecisionState.Continue);
        Assert.Empty(f.C.SameIdentity(d));
    }

    [Fact]
    public void R2_27_RemovalPlanListsBlockersAndReleaseThenRemoveWorks()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.ApiKey, "K", "sk-ant-" + new string('c', 60)).Id!;
        var b = f.C.AddAccount(AccountKind.Subscription, "B").Id!;
        var m = QueueStopped(f, a);
        var plan = f.C.PlanRemoval(a)!;
        Assert.Single(plan.OwnedProjects);
        Assert.Equal(1, plan.QueuedPrompts);
        Assert.Contains(plan.Blockers, x => x.Contains("owns"));
        Assert.False(f.C.RemoveAccount(a, false).Ok);
        Assert.True(f.C.Accounts.ContainsKey(a));
        Assert.False(f.C.ReleaseProject(plan.OwnedProjects[0].ProjectId, b).Ok);
        Assert.True(f.C.ReleaseProject(plan.OwnedProjects[0].ProjectId, a).Ok);
        Assert.Equal(MissionStatus.Archived, f.C.GetMission(m)!.Status);
        Assert.All(f.C.Queue.Values.Where(q => q.MissionId == m), q => Assert.Equal(QueueState.Canceled, q.State));
        Assert.Empty(f.C.PlanRemoval(a)!.Blockers);
        Assert.True(f.C.RemoveAccount(a, false).Ok);
        Assert.False(f.C.Accounts.ContainsKey(a));
        Assert.True(Directory.Exists(f.ProjectA.Path));
        Assert.True(f.C.ClaimProject(f.ProjectA.Path, b).Ok);
    }

    [Fact]
    public void RemovingASubscriptionAccountCanDeleteItsOwnSignInOnly()
    {
        using var f = new CoordinatorFixture();
        var keep = f.C.AddAccount(AccountKind.Subscription, "Keep").Id!;
        var wipe = f.C.AddAccount(AccountKind.Subscription, "Wipe").Id!;
        var kept = f.C.AddAccount(AccountKind.Subscription, "Kept").Id!;
        foreach (var id in new[] { keep, wipe, kept }) { Directory.CreateDirectory(f.C.Accounts[id].ConfigDir!); File.WriteAllText(Path.Combine(f.C.Accounts[id].ConfigDir!, ".credentials.json"), "{}"); }
        Assert.Contains("untick", f.C.PlanRemoval(wipe)!.Credentials);
        Assert.True(f.C.RemoveAccount(wipe, true).Ok);
        Assert.False(Directory.Exists(f.C.Paths.ProfileConfigDir(wipe)));
        Assert.False(Directory.Exists(Path.GetDirectoryName(f.C.Paths.ProfileConfigDir(wipe))));
        Assert.True(Directory.Exists(f.C.Accounts[keep].ConfigDir));
        Assert.True(f.C.RemoveAccount(kept, false).Ok);
        Assert.True(Directory.Exists(f.C.Paths.ProfileConfigDir(kept)));
        Assert.True(Directory.Exists(f.C.Paths.Profiles));
    }

    [Fact]
    public async Task R2_27_RunningOrUncertainWorkBlocksRemoval()
    {
        var (f, a, m, run, _, _) = await ReadyRun();
        using var _f = f;
        var plan = f.C.PlanRemoval(a)!;
        Assert.Equal(1, plan.RunningWorkers);
        Assert.Contains(plan.Blockers, x => x.Contains("running"));
        Assert.False(f.C.RemoveAccount(a, false).Ok);
    }
}
