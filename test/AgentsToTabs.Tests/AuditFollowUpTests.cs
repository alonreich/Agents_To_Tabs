using System.Text;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Tests;

public class AuditFollowUpTests
{
    private static string Blob(CoordinatorFixture f, string account, string text) =>
        f.C.Blobs.Put(account, Encoding.UTF8.GetBytes(text), DateTimeOffset.UtcNow.AddDays(1));

    [Fact]
    public void UndoSetReversesEachStepAndKeepsManualLine()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        ChangeRecord R(int i, string before, string after) => new()
        {
            Id = i, AccountId = a, Path = "demo.txt", Kind = "modify", OldHash = Blob(f, a, before), NewHash = Blob(f, a, after),
            Attribution = "confirmed", MissionId = "m", PromptId = "p",
        };
        var first = R(1, "one\nmid1\nmid2\nkeep\n", "ONE\nmid1\nmid2\nkeep\n");
        var last = R(3, "ONE\nmid1\nmid2\nMANUAL\n", "ONE2\nmid1\nmid2\nMANUAL\n");
        File.WriteAllText(Path.Combine(f.ProjectA.Path, "demo.txt"), "ONE2\nmid1\nmid2\nMANUAL\n");
        var pv = f.C.History.PreviewRestoreSet([first, last], f.ProjectA.Path).Single().Preview;
        Assert.True(pv.CanApply, pv.Reason);
        Assert.Equal("one\nmid1\nmid2\nMANUAL\n", pv.Proposed);
    }

    [Fact]
    public void UndoSetBlocksWhenAStepHasNoBeforeImage()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        File.WriteAllText(Path.Combine(f.ProjectA.Path, "demo.txt"), "after\n");
        var c = new ChangeRecord { Id = 1, AccountId = a, Path = "demo.txt", Kind = "modify", OldHash = null, NewHash = Blob(f, a, "after\n"), Attribution = "confirmed", MissionId = "m" };
        var pv = f.C.History.PreviewRestoreSet([c], f.ProjectA.Path).Single().Preview;
        Assert.False(pv.CanApply);
    }

    [Fact]
    public void UndoOfUnchangedCreatedFileDeletesIt()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        File.WriteAllText(Path.Combine(f.ProjectA.Path, "new.txt"), "fresh");
        var pv = f.C.History.PreviewRestore(new ChangeRecord { AccountId = a, Path = "new.txt", Kind = "create", OldHash = null, NewHash = Blob(f, a, "fresh") }, f.ProjectA.Path);
        Assert.True(pv.CanApply, pv.Reason);
        Assert.Equal("delete-file", pv.Scope);
    }

    [Fact]
    public void RestoreRefusesPathsOutsideTheProject()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var pv = f.C.History.PreviewRestore(new ChangeRecord { AccountId = a, Path = @"..\outside.txt", Kind = "modify", OldHash = Blob(f, a, "x"), NewHash = Blob(f, a, "y") }, f.ProjectA.Path);
        Assert.False(pv.CanApply);
        Assert.Null(AgentsToTabs.Core.History.HistoryStore.SafeTarget(f.ProjectA.Path, @"..\outside.txt"));
        Assert.NotNull(AgentsToTabs.Core.History.HistoryStore.SafeTarget(f.ProjectA.Path, @"sub\inside.txt"));
    }

    [Fact]
    public void RestoreRefusesNonUtf8Text()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        File.WriteAllBytes(Path.Combine(f.ProjectA.Path, "bin.dat"), [0x41, 0xFF, 0xFE, 0x42]);
        var pv = f.C.History.PreviewRestore(new ChangeRecord { AccountId = a, Path = "bin.dat", Kind = "modify", OldHash = Blob(f, a, "A"), NewHash = Blob(f, a, "AB") }, f.ProjectA.Path);
        Assert.False(pv.CanApply);
    }

    [Fact]
    public void RestoreKeepsByteOrderMark()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var file = Path.Combine(f.ProjectA.Path, "bom.txt");
        File.WriteAllBytes(file, [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("new\n")]);
        var change = new ChangeRecord { AccountId = a, Path = "bom.txt", Kind = "modify", OldHash = Blob(f, a, "old\n"), NewHash = Blob(f, a, "new\n"), Attribution = "confirmed" };
        var pv = f.C.History.PreviewRestore(change, f.ProjectA.Path);
        Assert.True(pv.CanApply, pv.Reason);
        var (ok, msg, _) = f.C.History.ApplyRestore(pv, f.ProjectA.Path, change, DateTimeOffset.UtcNow.AddDays(1));
        Assert.True(ok, msg);
        Assert.Equal([0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("old\n")], File.ReadAllBytes(file));
        Assert.Empty(Directory.GetFiles(f.ProjectA.Path, "*.agentstotabs-restore"));
    }

    [Fact]
    public void RevertRestorePutsExactBytesBack()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var file = Path.Combine(f.ProjectA.Path, "x.txt");
        File.WriteAllText(file, "changed");
        Assert.True(f.C.History.RevertRestore(a, f.ProjectA.Path, "x.txt", Blob(f, a, "original")));
        Assert.Equal("original", File.ReadAllText(file));
        Assert.True(f.C.History.RevertRestore(a, f.ProjectA.Path, "x.txt", null));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void ResumeAllLiftsManualPause()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        f.C.PauseAll(a);
        Assert.True(f.C.ResumeAll(a).Ok);
        Assert.DoesNotContain(HoldKinds.ManualPause, f.C.GetMission(m)!.Holds);
    }

    [Fact]
    public void ResumeEligibleClearsOnlySelectedRestartHolds()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m1 = f.NewMission(a, f.ProjectA.Path);
        var m2 = f.NewMission(a, f.ProjectA.Path);
        f.C.Hold(m1, HoldKinds.Restart);
        f.C.Hold(m2, HoldKinds.Restart);
        f.C.ResumeEligible(a, [m1]);
        Assert.DoesNotContain(HoldKinds.Restart, f.C.GetMission(m1)!.Holds);
        Assert.Contains(HoldKinds.Restart, f.C.GetMission(m2)!.Holds);
    }

    [Fact]
    public void CanceledQueueItemCanBePutBackOnce()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var view = f.C.Workspace(a).Tabs.Single().ViewId;
        var r = f.C.Submit(view, 0, "queued text", null);
        Assert.True(r.Ok, r.Message);
        var id = f.C.Queue.Values.Single(q => q.MissionId == m).Id;
        Assert.True(f.C.CancelQueued(id).Ok);
        Assert.True(f.C.RestoreQueued(id).Ok);
        Assert.True(f.C.RestoreQueued(id).Ok);
        var pending = f.C.Queue.Values.Where(q => q.MissionId == m && QueueMachine.IsPending(q.State)).ToList();
        Assert.Single(pending);
        Assert.Equal("queued text", f.C.QueueText(pending[0]));
    }

    [Fact]
    public void SameDraftRetryReturnsOriginalReceiptAndFreshDraftStillSends()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var view = f.C.Workspace(a).Tabs.Single().ViewId;
        var d = f.C.GetDrafts(m).Single(x => x.Kind == "main").Id;
        var first = f.C.Submit(view, 0, "same words", d);
        var again = f.C.Submit(view, 0, "same words", d);
        Assert.True(first.Ok, first.Message);
        Assert.Equal(first.Id, again.Id);
        var fresh = f.C.GetDrafts(m).Single(x => x.Kind == "main").Id;
        Assert.NotEqual(d, fresh);
        Assert.True(f.C.Submit(view, 0, "same words", fresh).Ok);
        Assert.Equal(2, f.C.Queue.Values.Count(q => q.MissionId == m));
    }

    [Fact]
    public void AccountChecksKeepItemsApart()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var b = f.C.AddAccount(AccountKind.Subscription, "B").Id!;
        var ma = f.NewMission(a, f.ProjectA.Path);
        var mb = f.NewMission(b, f.ProjectB.Path);
        var va = f.C.Workspace(a).Tabs.Single().ViewId;
        Assert.True(f.C.BelongsTo(a, "mission", ma));
        Assert.False(f.C.BelongsTo(a, "mission", mb));
        Assert.True(f.C.BelongsTo(a, "view", va));
        Assert.False(f.C.BelongsTo(b, "view", va));
        Assert.False(f.C.BelongsTo(a, "draft", f.C.GetDrafts(mb).Single().Id));
        Assert.Null(f.C.ControlProblem(a, ma, va));
        Assert.NotNull(f.C.ControlProblem(a, mb, null));
        var ma2 = f.NewMission(a, f.ProjectA.Path);
        Assert.NotNull(f.C.ControlProblem(a, ma2, va));
    }

    [Fact]
    public async Task OnlyTheHandingOverAccountCanReclaim()
    {
        using var f = new CoordinatorFixture();
        var c = f.C;
        var a = c.AddAccount(AccountKind.Subscription, "A").Id!;
        var b = c.AddAccount(AccountKind.Subscription, "B").Id!;
        var third = c.AddAccount(AccountKind.Subscription, "C").Id!;
        c.Accounts[a].VerifiedPrincipal = "org-a:user-a";
        c.Accounts[b].VerifiedPrincipal = "org-b:user-b";
        var m = f.NewMission(a, f.ProjectA.Path);
        var pid = c.GetMission(m)!.ProjectId;
        var plan = c.PrepareTransfer(pid, b, [m], true);
        Assert.False(plan.Blocked, plan.BlockReason);
        Assert.True((await c.CommitTransfer(plan.Id, plan.Hash, false, false)).Ok);
        Assert.False((await c.Reclaim(pid, third)).Ok);
        Assert.Equal(b, c.GetProject(pid)!.OwnerAccountId);
        Assert.True((await c.Reclaim(pid, a)).Ok);
        Assert.Equal(a, c.GetProject(pid)!.OwnerAccountId);
    }

    [Fact]
    public async Task NewerTransferPreviewReplacesOlderOne()
    {
        using var f = new CoordinatorFixture();
        var c = f.C;
        var a = c.AddAccount(AccountKind.Subscription, "A").Id!;
        var b = c.AddAccount(AccountKind.Subscription, "B").Id!;
        c.Accounts[a].VerifiedPrincipal = "org-a:user-a";
        c.Accounts[b].VerifiedPrincipal = "org-b:user-b";
        var m = f.NewMission(a, f.ProjectA.Path);
        var pid = c.GetMission(m)!.ProjectId;
        var older = c.PrepareTransfer(pid, b, [m], true);
        var newer = c.PrepareTransfer(pid, b, [m], true);
        Assert.False((await c.CommitTransfer(older.Id, older.Hash, false, false)).Ok);
        c.CancelTransfer(newer.Id);
        Assert.DoesNotContain(HoldKinds.Transfer, c.GetMission(m)!.Holds);
    }

    [Fact]
    public void LeftBehindBlockerKeepsReceivedSessionInReview()
    {
        using var f = new CoordinatorFixture();
        var c = f.C;
        var a = c.AddAccount(AccountKind.Subscription, "A").Id!;
        var b = c.AddAccount(AccountKind.Subscription, "B").Id!;
        c.Accounts[a].VerifiedPrincipal = "org-a:user-a";
        c.Accounts[b].VerifiedPrincipal = "org-b:user-b";
        var m = f.NewMission(a, f.ProjectA.Path);
        var other = f.NewMission(a, f.ProjectA.Path);
        c.WaitFor(m, other);
        var pid = c.GetMission(m)!.ProjectId;
        var plan = c.PrepareTransfer(pid, b, [m], true);
        Assert.True(c.CommitTransfer(plan.Id, plan.Hash, true, false).Result.Ok);
        var received = c.Missions.Values.Single(x => x.TransferredFromMissionId == m);
        Assert.Contains(HoldKinds.Dependency, received.Holds);
        c.ClearReviewHold(received.Id);
        Assert.Contains(HoldKinds.Dependency, c.GetMission(received.Id)!.Holds);
    }

    [Fact]
    public void AccountCanBeAddedAgainAfterRemovingTheLastOne()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        Assert.True(f.C.RemoveAccount(a, false).Ok);
        var b = f.C.AddAccount(AccountKind.Subscription, "B").Id!;
        f.C.SwitchAccount(b);
        Assert.Equal(b, f.C.ActiveAccountId);
        Assert.Null(Record.Exception(() => f.C.Snapshot()));
    }

    [Fact]
    public void QueuedOnlyTabCanStillBeClosedQuietlyWhenIdle()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        f.NewMission(a, f.ProjectA.Path);
        var v = f.C.Workspace(a).Tabs.Single().ViewId;
        Assert.False(f.C.QueryClose(v).NeedsChoice);
    }

    [Fact]
    public void CompletingReopenedBlockerReleasesWaitAgain()
    {
        using var f = new CoordinatorFixture();
        var c = f.C;
        var a = c.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var other = f.NewMission(a, f.ProjectA.Path);
        c.WaitFor(m, other);
        c.MarkComplete(other, null);
        c.Reopen(other);
        Assert.Contains(HoldKinds.Dependency, c.GetMission(m)!.Holds);
        c.MarkComplete(other, null);
        Assert.DoesNotContain(HoldKinds.Dependency, c.GetMission(m)!.Holds);
    }

    [Fact]
    public void AnsweringOneUsageWarningKeepsMissionPreferences()
    {
        using var f = new CoordinatorFixture();
        var c = f.C;
        var a = c.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        c.SetAutoResume(m, false);
        c.RecordUsage(new() { AccountId = a, ObservedAt = f.Clock, FiveHourPct = 96, WeeklyPct = 99, FiveHourReset = f.Clock.AddHours(4), WeeklyReset = f.Clock.AddDays(3) });
        var shown = UsageEvaluator.Shown(c.UsageState[a].NeedsAnswer)!;
        Assert.Equal("week", shown.Kind);
        Assert.True(c.AnswerUsage(a, "continue", true, shown.Id).Ok);
        Assert.False(c.GetMission(m)!.AutoResumeOnReset);
        Assert.False(c.AnswerUsage(a, "continue", true, shown.Id).Ok);
        var json = System.Text.Json.JsonSerializer.Serialize(c.Snapshot());
        Assert.DoesNotContain("\"kind\":\"week\"", json);
    }
    [Fact]
    public void DeliveringANoteTwiceCreatesOneReviewDraft()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m1 = f.NewMission(a, f.ProjectA.Path);
        var m2 = f.NewMission(a, f.ProjectA.Path);
        var card = f.C.ProposeCard(m1, m2, "question", "Check the shared file first.");
        Assert.True(card.Ok, card.Message);
        var first = f.C.DeliverCard(card.Id!, null);
        var second = f.C.DeliverCard(card.Id!, null);
        Assert.True(first.Ok, first.Message);
        Assert.Equal(first.Id, second.Id);
        Assert.Single(f.C.GetDrafts(m2), d => d.Kind == "incoming-card");
    }

    [Fact]
    public void PeersShowOnlyTheCurrentOwnersSessions()
    {
        using var f = new CoordinatorFixture();
        var c = f.C;
        var a = c.AddAccount(AccountKind.Subscription, "A").Id!;
        var b = c.AddAccount(AccountKind.Subscription, "B").Id!;
        var m1 = f.NewMission(a, f.ProjectA.Path);
        var m2 = f.NewMission(a, f.ProjectA.Path);
        var pid = c.GetMission(m1)!.ProjectId;
        Assert.Contains(c.PeerRows(pid, m1), r => r.MissionId == m2);
        var stranger = c.GetMission(m2)!;
        stranger.AccountId = b;
        c.SaveMission(stranger);
        Assert.DoesNotContain(c.PeerRows(pid, m1), r => r.MissionId == m2);
    }
}

