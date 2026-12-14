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
}
