using AgentsToTabs.Core;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Handover;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;
using Xunit;

namespace AgentsToTabs.Tests;

public class R2HandoverTests
{
    private static HandoverInput Input(string root, params HandoverMission[] ms) => new() { ProjectName = "demo", ProjectRoot = root, Missions = ms.ToList() };
    private static HandoverMission M(string id, string title, string next = "Continue", string step = "Step one") =>
        new() { StableId = id, MissionId = "mid-" + id, Title = title, NextStep = next, CurrentStep = step };

    private static Coordinator Restart(CoordinatorFixture f)
    {
        f.C.Dispose();
        var c = new Coordinator(new CoordinatorOptions
        {
            Paths = new AppPaths(f.Data.Path), StartTimers = false, HardenFolders = false,
            ClaudeExeOverride = Path.Combine(Environment.SystemDirectory, "cmd.exe"), Clock = () => f.Clock, TimeZone = TimeZoneInfo.Utc,
            ForeignClaudeProcesses = _ => 0,
        });
        c.Start();
        return c;
    }

    private static (string A, string B) TwoVerified(CoordinatorFixture f)
    {
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var b = f.C.AddAccount(AccountKind.Subscription, "B").Id!;
        f.C.Accounts[a].VerifiedPrincipal = "org-a:user-a";
        f.C.Accounts[b].VerifiedPrincipal = "org-b:user-b";
        return (a, b);
    }

    [Fact]
    public void R2_30_ThreeSavesKeepOutsideNotesOnceAndInPlace()
    {
        using var t = new TempDir();
        var first = HandoverDocument.BuildCheckpoint(null, Input(t.Path, M("M01", "Alpha"), M("M02", "Beta")), bases: new Dictionary<string, string>());
        var lines = first.Text.Split('\n').ToList();
        var at = lines.FindIndex(l => l.Contains("agentstotabs:mission M02 begin"));
        lines.Insert(at, "My note between sections.\r\n\r\n");
        var text = string.Join('\n', lines) + "\n\nTrailing   note  with  spaces.\n";
        var bases = first.Sections;
        for (var i = 0; i < 3; i++)
        {
            var next = HandoverDocument.BuildCheckpoint(text, Input(t.Path, M("M01", "Alpha", step: "Step " + i)), bases: bases);
            Assert.False(next.Blocked, next.BlockReason);
            text = next.Text;
            bases = next.Sections;
        }
        Assert.Equal(1, CountOf(text, "My note between sections."));
        Assert.Equal(1, CountOf(text, "Trailing   note  with  spaces."));
        Assert.True(text.IndexOf("My note between sections.") < text.IndexOf("agentstotabs:mission M02 begin"));
        Assert.True(text.IndexOf("agentstotabs:mission M01 begin") < text.IndexOf("My note between sections."));
        Assert.Contains("Step 2", text);
        Assert.DoesNotContain("preserved unchanged", text);
    }

    private static int CountOf(string s, string x) => (s.Length - s.Replace(x, "").Length) / x.Length;

    [Fact]
    public void R2_30_InsertedLineInsideSectionIsMergedWithNewContent()
    {
        using var t = new TempDir();
        var first = HandoverDocument.BuildCheckpoint(null, Input(t.Path, M("M01", "Alpha")), bases: new Dictionary<string, string>());
        var edited = first.Text.Replace("### Decisions\n", "### Decisions\nOwner: keep the old API for now.\n");
        var next = HandoverDocument.BuildCheckpoint(edited, Input(t.Path, M("M01", "Alpha", step: "Step two")), bases: first.Sections);
        Assert.False(next.Blocked, next.BlockReason);
        Assert.Contains("Owner: keep the old API for now.", next.Text);
        Assert.Contains("Step two", next.Text);
    }

    [Fact]
    public void R2_30_OverlapOrMissingBaseNeedsAnExplicitChoice()
    {
        using var t = new TempDir();
        var first = HandoverDocument.BuildCheckpoint(null, Input(t.Path, M("M01", "Alpha")), bases: new Dictionary<string, string>());
        var edited = first.Text.Replace("**Current step:** Step one", "**Current step:** Step one (I changed this)");
        var input = Input(t.Path, M("M01", "Alpha", step: "Step three"));
        var conflict = HandoverDocument.BuildCheckpoint(edited, input, bases: first.Sections);
        Assert.True(conflict.Blocked);
        Assert.Single(conflict.Conflicts, c => c.Id == "M01");
        Assert.Contains("I changed this", conflict.Conflicts[0].Mine);
        var mine = HandoverDocument.BuildCheckpoint(edited, input, bases: first.Sections, choices: new Dictionary<string, string> { ["M01"] = "mine" });
        Assert.False(mine.Blocked);
        Assert.Contains("I changed this", mine.Text);
        var fresh = HandoverDocument.BuildCheckpoint(edited, input, bases: first.Sections, choices: new Dictionary<string, string> { ["M01"] = "new" });
        Assert.Contains("Step three", fresh.Text);
        Assert.DoesNotContain("I changed this", fresh.Text);
        var noBase = HandoverDocument.BuildCheckpoint(edited, input, bases: new Dictionary<string, string>());
        Assert.True(noBase.Blocked);
    }

    [Theory]
    [InlineData("<!-- agentstotabs:mission M01 begin -->\nA\n<!-- agentstotabs:mission M01 end -->\n<!-- agentstotabs:mission M01 begin -->\nB\n<!-- agentstotabs:mission M01 end -->\n")]
    [InlineData("<!-- agentstotabs:mission M01 begin -->\nA\n")]
    [InlineData("A\n<!-- agentstotabs:mission M02 end -->\n")]
    public void R2_30_DamagedMarkersBlockSaving(string existing)
    {
        using var t = new TempDir();
        var r = HandoverDocument.BuildCheckpoint(existing, Input(t.Path, M("M01", "Alpha")), bases: new Dictionary<string, string>());
        Assert.True(r.Blocked);
        Assert.Contains("damaged", r.BlockReason);
    }

    [Fact]
    public void R2_30_LegacyPreservationHeaderIsNotRepeated()
    {
        using var t = new TempDir();
        var first = HandoverDocument.BuildCheckpoint(null, Input(t.Path, M("M01", "Alpha"))).Text;
        var legacy = first + "\n<!-- Content below was written outside Agents To Tabs and is preserved unchanged. -->\n\nOld note.\n";
        var next = HandoverDocument.BuildCheckpoint(legacy, Input(t.Path, M("M01", "Alpha"))).Text;
        Assert.DoesNotContain("preserved unchanged", next);
        Assert.Equal(1, CountOf(next, "Old note."));
    }

    [Fact]
    public void R2_28_DocumentNamesRevisionBlockersUnknownsAndRedactsSecrets()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        File.WriteAllText(Path.Combine(f.ProjectA.Path, "README.md"), "x");
        Directory.CreateDirectory(Path.Combine(f.ProjectA.Path, "my docs"));
        File.WriteAllText(Path.Combine(f.ProjectA.Path, "AGENTS.md"), "x");
        var view = f.C.Workspace(a).Tabs.Single(t => t.MissionId == m).ViewId;
        Assert.True(f.C.Submit(view, 0, "Use token sk-ant-api03-ABCDEFGHIJKLMNOPQRSTUV " + new string('x', 6000), null).Ok);
        f.C.Hold(m, HoldKinds.ManualPause);
        var plan = f.C.PrepareHandover(f.C.GetMission(m)!.ProjectId, [m]);
        Assert.Contains("No Git repository", plan.Text);
        Assert.Contains("Commit when this session started", plan.Text);
        Assert.Contains("### Blockers", plan.Text);
        Assert.Contains("### Unknowns (not verified)", plan.Text);
        Assert.Contains("[redacted secret]", plan.Text);
        Assert.DoesNotContain("ABCDEFGHIJKLMNOPQRSTUV", plan.Text);
        Assert.True(plan.Text.Length < 20000);
        Assert.Contains("[AGENTS.md](AGENTS.md)", plan.Text);
        Assert.Single(plan.Continuations);
        Assert.Contains("M01", plan.Continuations.Keys);
    }

    [Fact]
    public void R2_28_DeselectingTheOriginalTabStillGivesContinuationsForTheChosen()
    {
        using var f = new CoordinatorFixture();
        var (a, b) = TwoVerified(f);
        var m1 = f.NewMission(a, f.ProjectA.Path);
        var m2 = f.NewMission(a, f.ProjectA.Path);
        f.C.Rename(m1, "Secret original");
        var plan = f.C.PrepareTransfer(f.C.GetMission(m1)!.ProjectId, b, [m2], true);
        Assert.False(plan.Blocked, plan.BlockReason);
        Assert.Equal(["M02"], plan.Continuations.Keys.ToList());
        Assert.DoesNotContain("Secret original", plan.Text);
        Assert.Contains("M02", plan.Continuations["M02"]);
        f.C.CancelTransfer(plan.Id);
    }

    [Fact]
    public void R2_29_ChangedSessionOrExpiryForcesAFreshReviewAndPublishesOnce()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var pid = f.C.GetMission(m)!.ProjectId;
        var file = Path.Combine(f.ProjectA.Path, HandoverDocument.FileName);
        var plan = f.C.PrepareHandover(pid, [m]);
        var view = f.C.Workspace(a).Tabs.Single(t => t.MissionId == m).ViewId;
        Assert.True(f.C.Submit(view, 0, "another step", null).Ok);
        var stale = f.C.PublishHandover(plan.Id, plan.Hash);
        Assert.False(stale.Ok);
        Assert.Contains("Review the updated handover", stale.Message);
        Assert.False(File.Exists(file));
        var old = f.C.PrepareHandover(pid, [m]);
        f.Clock = f.Clock.AddMinutes(16);
        Assert.False(f.C.PublishHandover(old.Id, old.Hash).Ok);
        Assert.False(File.Exists(file));
        var good = f.C.PrepareHandover(pid, [m]);
        Assert.True(f.C.PublishHandover(good.Id, good.Hash).Ok);
        Assert.False(f.C.PublishHandover(good.Id, good.Hash).Ok);
        Assert.True(File.Exists(file));
    }

    [Fact]
    public async Task R2_29_ChangedReceiverOrProjectFileRejectsTheCommit()
    {
        using var f = new CoordinatorFixture();
        var (a, b) = TwoVerified(f);
        var m = f.NewMission(a, f.ProjectA.Path);
        var pid = f.C.GetMission(m)!.ProjectId;
        var plan = f.C.PrepareTransfer(pid, b, [m], true);
        f.C.Accounts[b].VerifiedPrincipal = "org-b:someone-else";
        var r = await f.C.CommitTransfer(plan.Id, plan.Hash, false, false);
        Assert.False(r.Ok);
        Assert.Contains("Review the updated handover", r.Message);
        Assert.Equal(a, f.C.GetProject(pid)!.OwnerAccountId);
        Assert.False(File.Exists(Path.Combine(f.ProjectA.Path, HandoverDocument.FileName)));
        var again = f.C.PrepareTransfer(pid, b, [m], true);
        var r2 = await f.C.CommitTransfer(again.Id, again.Hash, false, false);
        Assert.True(r2.Ok, r2.Message);
        Assert.False((await f.C.CommitTransfer(again.Id, again.Hash, false, false)).Ok);
        Assert.Equal(b, f.C.GetProject(pid)!.OwnerAccountId);
    }

    [Fact]
    public async Task R2_31_CrashBeforePublicationRestoresTheOldState()
    {
        using var f = new CoordinatorFixture();
        var (a, b) = TwoVerified(f);
        var m = f.NewMission(a, f.ProjectA.Path);
        var pid = f.C.GetMission(m)!.ProjectId;
        var plan = f.C.PrepareTransfer(pid, b, [m], true);
        f.C.FailTransferAt = "publishing";
        await Assert.ThrowsAsync<IOException>(() => f.C.CommitTransfer(plan.Id, plan.Hash, false, false));
        using var c2 = Restart(f);
        Assert.Equal(a, c2.GetProject(pid)!.OwnerAccountId);
        Assert.DoesNotContain(HoldKinds.Transfer, c2.GetMission(m)!.Holds);
        Assert.False(File.Exists(Path.Combine(f.ProjectA.Path, HandoverDocument.FileName)));
        Assert.Single(c2.Db.All<TransferRecord>("transfer"), x => x.Stage == "aborted");
    }

    [Theory]
    [InlineData("published")]
    [InlineData("transaction")]
    public async Task R2_31_CrashAfterPublicationHoldsForReviewAndASecondRestartChangesNothing(string point)
    {
        using var f = new CoordinatorFixture();
        var (a, b) = TwoVerified(f);
        var m = f.NewMission(a, f.ProjectA.Path);
        var pid = f.C.GetMission(m)!.ProjectId;
        var plan = f.C.PrepareTransfer(pid, b, [m], true);
        f.C.FailTransferAt = point;
        await Assert.ThrowsAsync<IOException>(() => f.C.CommitTransfer(plan.Id, plan.Hash, false, false));
        var c2 = Restart(f);
        Assert.Equal(a, c2.GetProject(pid)!.OwnerAccountId);
        Assert.Contains(HoldKinds.Review, c2.GetMission(m)!.Holds);
        Assert.Empty(c2.Missions.Values.Where(x => x.AccountId == b));
        Assert.Equal(plan.Hash, HandoverPublisher.CurrentHash(f.ProjectA.Path));
        var queued = c2.Queue.Count;
        c2.Dispose();
        using var c3 = new Coordinator(new CoordinatorOptions
        {
            Paths = new AppPaths(f.Data.Path), StartTimers = false, HardenFolders = false,
            ClaudeExeOverride = Path.Combine(Environment.SystemDirectory, "cmd.exe"), Clock = () => f.Clock, TimeZone = TimeZoneInfo.Utc, ForeignClaudeProcesses = _ => 0,
        });
        c3.Start();
        Assert.Equal(queued, c3.Queue.Count);
        Assert.Single(c3.Db.All<TransferRecord>("transfer").Single().Recovered);
        Assert.Equal(a, c3.GetProject(pid)!.OwnerAccountId);
    }

    [Fact]
    public void R2_32_CopyAndGoReopensAClosedTabWithOneReviewDraft()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m1 = f.NewMission(a, f.ProjectA.Path);
        var m2 = f.NewMission(a, f.ProjectA.Path);
        var before = f.C.GetDrafts(m2).Count;
        var tab = f.C.Workspace(a).Tabs.Single(t => t.MissionId == m2);
        Assert.True(f.C.CloseView(tab.ViewId, "background").Result.Ok);
        Assert.DoesNotContain(f.C.Workspace(a).Tabs, t => t.MissionId == m2);
        var card = f.C.ProposeCard(m1, m2, "note", "Please use the new schema").Id!;
        var r = f.C.DeliverCard(card, "Please use the new schema v2");
        Assert.True(r.Ok, r.Message);
        var reopened = f.C.Workspace(a).Tabs.Single(t => t.MissionId == m2);
        Assert.Equal(reopened.ViewId, f.C.Workspace(a).ActiveViewId);
        Assert.Null(f.C.RunFor(m2));
        Assert.Equal(before + 1, f.C.GetDrafts(m2).Count);
        var again = f.C.DeliverCard(card, null);
        Assert.Equal(r.Id, again.Id);
        Assert.Equal(before + 1, f.C.GetDrafts(m2).Count);
        Assert.Single(f.C.Workspace(a).Tabs, t => t.MissionId == m2);
    }

    [Fact]
    public void R2_32_ArchivedRecipientKeepsTheNote()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m1 = f.NewMission(a, f.ProjectA.Path);
        var m2 = f.NewMission(a, f.ProjectA.Path);
        var card = f.C.ProposeCard(m1, m2, "note", "Keep me").Id!;
        Assert.True(f.C.ArchiveMission(m2).Ok);
        var r = f.C.DeliverCard(card, "Keep me, edited");
        Assert.False(r.Ok);
        Assert.Contains("archived", r.Message);
        Assert.Equal("Keep me, edited", f.C.Cards[card].Text);
        Assert.Equal("stale", f.C.Cards[card].State);
    }
}
