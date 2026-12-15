using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Handover;
using AgentsToTabs.Core.History;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;
using AgentsToTabs.Core.Terminal;
using Microsoft.Data.Sqlite;
using Xunit;

namespace AgentsToTabs.Tests;

public sealed class R3RegressionTests : IDisposable
{
    private readonly CoordinatorFixture f = new((_, _) => new FakeTerminal());
    private Coordinator C => f.C;
    private readonly string account;
    private readonly string mission;
    private readonly string project;
    private readonly string view;
    private string Root => C.Projects[project].Path;
    private Mission Session => C.Missions[mission];

    public R3RegressionTests()
    {
        f.Clock = DateTimeOffset.UtcNow;
        C.DetectClaude();
        account = C.AddAccount(AccountKind.Subscription, "Source").Id!;
        var folder = Directory.CreateDirectory(Path.Combine(f.ProjectA.Path, "work")).FullName;
        project = C.ClaimProject(folder, account).ProjectId!;
        C.Projects[project].MonitoringEnabled = false;
        C.SaveProject(C.Projects[project]);
        mission = f.NewMission(account, folder);
        view = C.Workspace(account).Tabs.Single().ViewId;
    }

    public void Dispose() => f.Dispose();

    private Coordinator Restart()
    {
        C.Dispose();
        var reopened = new Coordinator(new CoordinatorOptions
        {
            Paths = new AppPaths(f.Data.Path), StartTimers = false, HardenFolders = false,
            Clock = () => f.Clock, TimeZone = TimeZoneInfo.Utc, ForeignClaudeProcesses = _ => 0,
            ClaudeExeOverride = Path.Combine(Environment.SystemDirectory, "cmd.exe"),
            TerminalFactory = (_, _) => new FakeTerminal()
        });
        reopened.Start();
        return reopened;
    }

    private string Receiver()
    {
        var dest = C.AddAccount(AccountKind.Subscription, "Receiver").Id!;
        foreach (var id in new[] { account, dest })
        {
            var a = C.Accounts[id];
            File.WriteAllText(Path.Combine(a.ConfigDir!, ".claude.json"), Json.Serialize(new { oauthAccount = new { accountUuid = id } }));
            Assert.Equal(id, C.VerifyAccountLocked(a));
        }
        return dest;
    }

    private async Task<Run> Ready()
    {
        var start = C.StartRun(mission, false);
        Assert.True(start.Ok, start.Message);
        var run = C.Runs[start.Id!];
        await C.HookForTests(run.RunId, new { hook_event_name = "SessionStart", session_id = Session.ConversationId, source = "startup", cwd = Root });
        Assert.True(run.IdentityVerified);
        return run;
    }

    private QueueItem Send(string text, string? draft = null, string[]? images = null)
    {
        var sent = C.Submit(view, C.RunFor(mission)?.Lease.Generation ?? 0, text, draft, attachments: images);
        Assert.True(sent.Ok, sent.Message);
        return C.Queue[sent.Id!];
    }

    private Task Prompt(Run run) => C.HookForTests(run.RunId, new
    {
        hook_event_name = "UserPromptSubmit", session_id = Session.ConversationId, prompt = "first", prompt_id = "turn-1"
    });

    private async Task<Run> Processing()
    {
        var run = await Ready();
        var item = Send("first");
        C.TickForTests();
        await Prompt(run);
        Assert.Equal(QueueState.Processing, item.State);
        return run;
    }

    private ExternalWatch Exchange()
    {
        C.LaunchExternalEditor = _ => { };
        var d = C.GetDrafts(mission).Single();
        Assert.True(C.SaveDraftText(d.Id, "base", d.Revision, true, 0, 0, 0).Ok);
        Assert.True(C.OpenInNotepadPlusPlus(d.Id).Ok);
        var watch = C.ExternalWatches[d.Id];
        watch.Watcher!.EnableRaisingEvents = false;
        return watch;
    }

    private string Checkpoint(params string[] files)
    {
        var saved = C.CreateCheckpoint(mission, "Before", files);
        Assert.True(saved.Ok, saved.Message);
        return saved.Id!;
    }

    private Dictionary<string, string?> Preview(string id)
    {
        var (error, items) = C.PreviewCheckpoint(id);
        Assert.Null(error);
        Assert.All(items, i => Assert.True(i.Preview.CanApply, i.Preview.Reason));
        return items.ToDictionary(i => i.Path, i => i.Preview.CurrentHash);
    }

    private ChangeCapture Capture() => new(C.Db, C.Blobs, () => C.Settings, C.Projects[project], account,
        C.Projects[project].OwnerGeneration, (_, _, _) => new Attribution("external", null, null, null, null));

    [Fact(DisplayName = "Issue 1")]
    public void CheckpointCannotOverwriteAReplacementFolder()
    {
        var path = Path.Combine(Root, "a.txt");
        File.WriteAllText(path, "saved");
        var cp = Checkpoint("a.txt");
        File.WriteAllText(path, "current");
        var hashes = Preview(cp);
        Directory.Move(Root, Path.Combine(f.ProjectA.Path, "original"));
        Directory.CreateDirectory(Root);
        File.WriteAllText(path, "current");
        Assert.NotNull(C.VerifyProjectIdentity(C.Projects[project]));
        var applied = C.ApplyCheckpoint(cp, hashes);
        Assert.Equal("current", File.ReadAllText(path));
        Assert.False(applied.Ok);
    }

    [Fact(DisplayName = "Issue 3")]
    public void ConflictResolutionPreservesALaterUnobservedSave()
    {
        var w = Exchange();
        Assert.True(C.SaveDraftText(w.DraftId, "workspace", C.Drafts[w.DraftId].Revision, false, 0, 0, 0).Ok);
        File.WriteAllText(w.Path, "outside");
        C.OnExternalSave(w);
        Assert.NotNull(C.DraftConflictParts(w.DraftId));
        File.WriteAllText(w.Path, "newer outside");
        var result = C.ResolveDraftConflict(w.DraftId, "workspace");
        Assert.Equal("newer outside", File.ReadAllText(w.Path));
        Assert.False(result.Ok);
    }

    [Fact(DisplayName = "Issue 8")]
    public async Task FailedQueueWriteCannotDispatchWhenStorageRecovers()
    {
        var run = await Ready();
        var draft = C.GetDrafts(mission).Single();
        Assert.True(C.SaveDraftText(draft.Id, "once", draft.Revision, false, 0, 0, 0).Ok);
        C.Db.Exec("CREATE TEMP TRIGGER fault BEFORE INSERT ON docs WHEN NEW.kind='queue' BEGIN SELECT RAISE(ABORT,'offline queue'); END");
        try { Assert.False(C.Submit(view, run.Lease.Generation, "once", draft.Id).Ok); }
        catch (SqliteException ex) { Assert.Contains("offline queue", ex.Message); }
        C.Db.Exec("DROP TRIGGER fault");
        Assert.Empty(C.Db.All<QueueItem>("queue"));
        C.TickForTests();
        Assert.Empty(Assert.IsType<FakeTerminal>(run.Worker).Submitted);
        Assert.Empty(C.Queue);
    }

    [Fact(DisplayName = "Issue 7")]
    public async Task FailedTransferRollsBackTheRunningWorkspace()
    {
        var dest = Receiver();
        var plan = C.PrepareTransfer(project, dest, [mission], true);
        Assert.False(plan.Blocked);
        C.FailTransferAt = "transaction";
        try { Assert.False((await C.CommitTransfer(plan.Id, plan.Hash, true, false)).Ok); }
        catch (IOException ex) { Assert.Contains("Injected failure", ex.Message); }
        Assert.Equal(account, C.Db.Get<Project>("project", project)!.OwnerAccountId);
        Assert.Equal(account, C.GetProject(project)!.OwnerAccountId);
        Assert.DoesNotContain(C.Missions.Values, m => m.AccountId == dest);
        C.TickForTests();
        Assert.Empty(C.LiveRuns);
    }

    [Fact(DisplayName = "Issue 10")]
    public void ReleasedParentAndAnotherAccountsChildStaySeparate()
    {
        var child = Directory.CreateDirectory(Path.Combine(Root, "child")).FullName;
        var dest = Receiver();
        Assert.True(C.ReleaseProject(project, account).Ok);
        var childClaim = C.ClaimProject(child, dest);
        Assert.True(childClaim.Ok);
        var parentClaim = C.ClaimProject(Root, account);
        Assert.True(parentClaim.Ok);
        Assert.Equal(project, parentClaim.ProjectId);
        Assert.Equal(account, C.Projects[project].OwnerAccountId);
        Assert.Equal(dest, C.Projects[childClaim.ProjectId!].OwnerAccountId);
    }

    [Fact(DisplayName = "Issue 11")]
    public async Task FormerOwnerCannotPublishFromAnOldTab()
    {
        var dest = Receiver();
        var left = f.NewMission(account, Root);
        var plan = C.PrepareTransfer(project, dest, [mission], true);
        Assert.True((await C.CommitTransfer(plan.Id, plan.Hash, false, false)).Ok);
        Assert.Equal(account, C.ActiveAccountId);
        Assert.Contains(C.Workspace(account).Tabs, x => x.MissionId == left);
        var preview = C.PrepareHandover(project, [left]);
        Assert.True(preview.Blocked || !C.PublishHandover(preview.Id, preview.Hash).Ok, "The source account published into the receiver's project.");
        Assert.Equal(plan.Hash, HandoverPublisher.CurrentHash(Root));
    }

    [Fact(DisplayName = "Issue 12")]
    public async Task SignOutInvalidatesTheReceivingProfile()
    {
        var dest = Receiver();
        var plan = C.PrepareTransfer(project, dest, [mission], true);
        Assert.False(plan.Blocked);
        File.WriteAllText(Path.Combine(C.Accounts[dest].ConfigDir!, ".claude.json"), "{}");
        Assert.Null(C.VerifyAccountLocked(C.Accounts[dest]));
        var result = await C.CommitTransfer(plan.Id, plan.Hash, true, false);
        Assert.False(result.Ok, "Transfer succeeded after receiver sign-out.");
        Assert.Equal(account, C.Projects[project].OwnerAccountId);
    }

    [Fact(DisplayName = "Issue 14")]
    public async Task StopAndClosePreventsAQueuedSessionFromStarting()
    {
        Send("pending");
        Assert.True(C.QueryClose(view).NeedsChoice);
        Assert.True((await C.CloseView(view, "stop")).Ok);
        C.TickForTests();
        Assert.Empty(C.LiveRuns);
        Assert.Empty(C.Workspace(account).Tabs);
        Assert.Contains(HoldKinds.ManualPause, Session.Holds);
    }

    [Fact(DisplayName = "Issue 19")]
    public void FiveHourReadingCannotProveWeeklyExhaustionEnded()
    {
        C.RecordUsage(new UsageObservation { AccountId = account, ObservedAt = f.Clock, WeeklyPct = 100, WeeklyReset = f.Clock.AddMinutes(1) });
        Assert.Contains(HoldKinds.UsageExhausted, Session.Holds);
        f.Clock = f.Clock.AddMinutes(2);
        C.RecordUsage(new UsageObservation { AccountId = account, ObservedAt = f.Clock, FiveHourPct = 10, FiveHourReset = f.Clock.AddHours(4) });
        Assert.Contains(HoldKinds.UsageExhausted, Session.Holds);
    }

    private QueueItem WithImage()
    {
        var image = C.AddAttachment(mission, "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jR5kAAAAASUVORK5CYII=");
        Assert.True(image.Ok);
        return Send("describe", images: [image.Id!]);
    }

    [Fact(DisplayName = "Issue 20")]
    public void UndoCancelRestoresTheImage()
    {
        var item = WithImage();
        Assert.True(C.CancelQueued(item.Id).Ok);
        Assert.True(C.RestoreQueued(item.Id).Ok);
        var copy = Assert.Single(C.Queue.Values, q => q.State == QueueState.Approved);
        Assert.Equal(item.Attachments, copy.Attachments);
    }

    [Fact(DisplayName = "Issue 20")]
    public async Task SendAgainRestoresTheImage()
    {
        var run = await Ready();
        var item = WithImage();
        var worker = run.Worker!;
        var sent = new List<byte[]>();
        using var stream = StreamWorker.ForTests(run.RunId, sent.Add);
        run.Worker = stream;
        try { C.TickForTests(); }
        finally { run.Worker = worker; }
        Assert.Equal(QueueState.DispatchAttempted, item.State);
        Assert.Contains("image", System.Text.Encoding.UTF8.GetString(Assert.Single(sent)));
        worker.Kill();
        Assert.Equal(QueueState.DeliveryUncertain, item.State);
        Assert.True(C.ResolveDelivery(item.Id, "resend").Ok);
        var copy = Assert.Single(C.Queue.Values, q => q.State == QueueState.Approved);
        Assert.Equal(item.Attachments, copy.Attachments);
    }

    [Fact(DisplayName = "Issue 33")]
    public async Task DuplicateSubmitHookLeavesOnlyOneFinishedItem()
    {
        var run = await Processing();
        await Prompt(run);
        await C.HookForTests(run.RunId, new { hook_event_name = "Stop", session_id = Session.ConversationId });
        Assert.Equal(QueueState.Finished, Assert.Single(C.Queue.Values).State);
    }

    [Fact(DisplayName = "Issue 21")]
    public async Task ConfirmedStopThenResumeDispatchesNextMessage()
    {
        var run = await Processing();
        Send("next");
        Assert.True(C.Stop(mission, false).Ok);
        f.Clock = f.Clock.AddMinutes(1);
        Assert.True(C.StillStopping(run));
        Assert.True(C.ConfirmStopped(mission).Ok);
        Assert.True(C.ResumeQueue(mission).Ok);
        C.TickForTests();
        Assert.Equal(["first", "next"], Assert.IsType<FakeTerminal>(run.Worker).Submitted);
    }

    [Fact(DisplayName = "Issue 22")]
    public async Task CorrectionCanRestartWithoutReleasingTheBacklog()
    {
        var run = await Processing();
        Send("backlog");
        var correction = C.Stop(mission, true).Id!;
        await C.HookForTests(run.RunId, new { hook_event_name = "Interrupt", session_id = Session.ConversationId });
        Assert.True((await C.StopMissionProcess(mission)).Ok);
        Assert.True(C.SaveDraftText(correction, "fixed", C.Drafts[correction].Revision, true, 0, 0, 0).Ok);
        Assert.True(Send("fixed", correction).Priority);
        f.Clock = f.Clock.AddMinutes(1);
        C.TickForTests();
        var restarted = Assert.Single(C.LiveRuns);
        await C.HookForTests(restarted.RunId, new { hook_event_name = "SessionStart", session_id = Session.ConversationId, source = "resume", cwd = Root });
        C.TickForTests();
        Assert.Equal(["fixed"], Assert.IsType<FakeTerminal>(restarted.Worker).Submitted);
        Assert.Contains(HoldKinds.StopEdit, Session.Holds);
    }

    private Coordinator RestartDuringRestore()
    {
        foreach (var name in new[] { "one", "two" }) File.WriteAllText(Path.Combine(Root, name), "saved");
        var cp = Checkpoint("one", "two");
        foreach (var name in new[] { "one", "two" }) File.WriteAllText(Path.Combine(Root, name), "current");
        var hashes = Preview(cp);
        C.FailRestoreAfter = 1;
        Assert.Throws<IOException>(() => C.ApplyCheckpoint(cp, hashes));
        return Restart();
    }

    [Fact(DisplayName = "Issue 15")]
    public void ReviewCannotBeClearedBeforeDecidingAnInterruptedRestore()
    {
        Send("pending");
        using var c = RestartDuringRestore();
        Assert.Single(c.RestoreJournals("review"));
        Assert.Contains(HoldKinds.Review, c.Missions[mission].Holds);
        c.ClearReviewHold(mission);
        c.ResumeAll(account);
        c.TickForTests();
        Assert.Empty(c.LiveRuns);
        Assert.Contains(HoldKinds.Review, c.Missions[mission].Holds);
    }

    [Fact(DisplayName = "Issue 16")]
    public void InterruptedRestoreIsRetryableWhenAFileIsLocked()
    {
        var second = Path.Combine(Root, "two");
        using var c = RestartDuringRestore();
        var journal = Assert.Single(c.RestoreJournals("review"));
        using (File.Open(second, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var result = c.ResolveInterruptedRestore(journal.Id, true, account);
            Assert.False(result.Ok, result.Message);
            Assert.Single(c.RestoreJournals("review"));
            Assert.Contains(HoldKinds.Review, c.Missions[mission].Holds);
        }
        Assert.True(c.ResolveInterruptedRestore(journal.Id, true, account).Ok);
        Assert.Equal("saved", File.ReadAllText(second));
    }

    [Fact(DisplayName = "Issue 24")]
    public void UncommittedTransferPreviewDoesNotStrandTheQueueOnRestart()
    {
        var plan = C.PrepareTransfer(project, Receiver(), [mission], true);
        Assert.False(plan.Blocked);
        Assert.Contains(HoldKinds.Transfer, Session.Holds);
        using var c = Restart();
        Assert.Empty(c.Db.All<TransferRecord>("transfer"));
        Assert.DoesNotContain(HoldKinds.Transfer, c.Missions[mission].Holds);
    }

    [Fact(DisplayName = "Issue 26")]
    public async Task ReclaimOfferedAfterInterruptedPublicationWorks()
    {
        var plan = C.PrepareTransfer(project, Receiver(), [mission], true);
        C.FailTransferAt = "published";
        await Assert.ThrowsAsync<IOException>(() => C.CommitTransfer(plan.Id, plan.Hash, false, false));
        using var c = Restart();
        Assert.Contains(c.Notices.Values, n => n.Action == "reclaim:" + project);
        var result = await c.Reclaim(project, account);
        Assert.True(result.Ok, result.Message);
        Assert.DoesNotContain(HoldKinds.Transfer, c.Missions[mission].Holds);
        Assert.DoesNotContain(HoldKinds.Review, c.Missions[mission].Holds);
    }

    [Fact(DisplayName = "Issue 13")]
    public async Task SelectionWithOnlyACompletedSessionBlocksTransfer()
    {
        var dest = Receiver();
        Assert.True(C.MarkComplete(mission, null).Ok);
        var plan = C.PrepareTransfer(project, dest, [mission], true);
        Assert.Equal(0, plan.Selected);
        var commit = await C.CommitTransfer(plan.Id, plan.Hash, true, false);
        Assert.False(commit.Ok, "Committed a transfer with zero eligible sessions.");
        Assert.Equal(account, C.Projects[project].OwnerAccountId);
        Assert.True(plan.Blocked, "Commit is enabled with zero eligible sessions.");
    }

    private void ReplaceFolder()
    {
        Directory.Move(Root, Path.Combine(f.ProjectA.Path, "other"));
        Directory.CreateDirectory(Root);
        Assert.NotNull(C.VerifyProjectIdentity(C.Projects[project]));
    }

    [Fact(DisplayName = "Issue 2")]
    public void PublicationCannotWriteIntoAReplacementProject()
    {
        var plan = C.PrepareHandover(project, [mission]);
        Assert.False(plan.Blocked);
        ReplaceFolder();
        var result = C.PublishHandover(plan.Id, plan.Hash);
        Assert.False(File.Exists(Path.Combine(Root, HandoverDocument.FileName)), "Published into a replacement directory.");
        Assert.False(result.Ok);
    }

    [Fact(DisplayName = "Issue 2")]
    public async Task TransferCannotPublishAfterTheFolderIsReplaced()
    {
        var plan = C.PrepareTransfer(project, Receiver(), [mission], true);
        Assert.False(plan.Blocked);
        ReplaceFolder();
        var result = await C.CommitTransfer(plan.Id, plan.Hash, false, false);
        Assert.False(File.Exists(Path.Combine(Root, HandoverDocument.FileName)), "Transferred into a replacement directory.");
        Assert.False(result.Ok);
        Assert.Equal(account, C.Projects[project].OwnerAccountId);
    }

    [Fact(DisplayName = "Issue 25")]
    public void UnreadableHandoverFileDoesNotLeaveATransferHold()
    {
        var dest = Receiver();
        var file = Path.Combine(Root, HandoverDocument.FileName);
        File.WriteAllText(file, "existing");
        using (File.Open(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            try
            {
                var plan = C.PrepareTransfer(project, dest, [mission], true);
                Assert.True(plan.Blocked);
                C.CancelTransfer(plan.Id);
            }
            catch (IOException ex) when ((ex.HResult & 0xffff) == 32) { }
        }
        Assert.DoesNotContain(HoldKinds.Transfer, Session.Holds);
        Assert.Equal("existing", File.ReadAllText(file));
    }

    [Fact(DisplayName = "Issue 27")]
    public void ChangedDecisionsRequireAnotherHandoverPreview()
    {
        Assert.True(C.SetHandoverNotes(mission, new HandoverNotes { Decisions = ["old choice"] }).Ok);
        var preview = C.PrepareHandover(project, [mission]);
        Assert.Contains("old choice", preview.Text);
        Assert.True(C.SetHandoverNotes(mission, new HandoverNotes { Decisions = ["new choice"] }).Ok);
        Assert.False(C.PublishHandover(preview.Id, preview.Hash).Ok, "Published stale decisions.");
        Assert.False(File.Exists(Path.Combine(Root, HandoverDocument.FileName)));
    }

    [Fact(DisplayName = "Issue 28")]
    public void RestoringAMissingFileIsItselfUndoable()
    {
        var file = Path.Combine(Root, "a.txt");
        File.WriteAllText(file, "initial");
        var cp = Checkpoint("a.txt");
        File.Move(file, Path.Combine(Root, "away.txt"));
        var hashes = Preview(cp);
        Assert.True(C.ApplyCheckpoint(cp, hashes).Ok);
        Assert.Equal("initial", File.ReadAllText(file));
        var change = Assert.Single(C.History.ForMission(mission));
        var preview = C.History.PreviewRestore(change, Root);
        Assert.True(preview.CanApply, preview.Reason);
        Assert.Equal("delete-file", preview.Scope);
    }

    [Fact(DisplayName = "Issue 29")]
    public void RealWorkspaceCanScheduleAndCancelFullRemoval()
    {
        Assert.True(File.Exists(Path.Combine(f.Data.Path, "instance.lock")));
        var schedule = C.ScheduleFullRemoval(true);
        Assert.True(schedule.Ok, schedule.Message);
        Assert.True(C.ScheduleFullRemoval(false).Ok);
        Assert.False(C.FullRemovalScheduled);
    }

    [Fact(DisplayName = "Issue 29")]
    public void MemoFolderIsRecognizedAsAppData()
    {
        using var dir = new TempDir();
        var paths = new AppPaths(dir.Path);
        paths.EnsureCreated(false);
        using var db = new Db(paths.Database);
        Assert.True(Coordinator.LooksLikeAppRoot(dir.Path));
        Directory.CreateDirectory(Path.Combine(dir.Path, "memos", "tmp"));
        Assert.True(Coordinator.LooksLikeAppRoot(dir.Path));
    }

    [Fact(DisplayName = "Issue 30")]
    public void RescanHonorsTheStorageLimit()
    {
        using var capture = Capture();
        File.WriteAllText(Path.Combine(Root, "base.txt"), "base");
        capture.Reconcile("baseline");
        var before = C.Blobs.StoredBytes();
        capture.Reserve = _ => false;
        File.WriteAllText(Path.Combine(Root, "extra.txt"), "outside change");
        var result = capture.Reconcile("rescan");
        Assert.Equal(before, C.Blobs.StoredBytes());
        Assert.Contains(result, r => r.Kind == "gap" && r.Path == "extra.txt");
    }

    [Fact(DisplayName = "Issue 30")]
    public void RenameHonorsTheStorageLimit()
    {
        using var capture = Capture();
        capture.Reserve = _ => false;
        var path = Path.Combine(Root, "after.txt");
        File.WriteAllText(path, "new content");
        var change = capture.Observe(path, Path.Combine(Root, "before.txt"));
        Assert.Equal("gap", change?.Kind);
        Assert.Equal(0, C.Blobs.StoredBytes());
    }

    [Fact(DisplayName = "Issue 32")]
    public void InvalidQueueEditsLeaveThePreviousVersionIntact()
    {
        var item = Send("valid");
        Assert.False(C.EditQueued(item.Id, " \r\n ").Ok, "Whitespace replaced the entire queued message.");
        Assert.Equal("valid", C.QueueText(item));
    }

    [Fact(DisplayName = "Issue 32")]
    public void ConflictMarkersAreAlsoRejectedWhenEditingTheQueue()
    {
        var item = Send("valid");
        const string conflict = "<<<<<<< mine\nfirst\n=======\nsecond\n>>>>>>> theirs";
        Assert.False(C.Submit(view, 0, conflict, null).Ok);
        Assert.False(C.EditQueued(item.Id, conflict).Ok);
        Assert.Equal("valid", C.QueueText(item));
    }

    [Fact(DisplayName = "Issue 31")]
    public void NullExclusionsDoNotBreakCaptureAfterSettingsImport()
    {
        using var capture = Capture();
        Assert.True(capture.IsExcluded(@"node_modules\code.js"));
        C.ImportSettingsJson("""{"format":"agentstotabs-settings-1","excludePatterns":null}""");
        Assert.True(capture.IsExcluded(@"node_modules\code.js"));
    }

    [Fact(DisplayName = "Issue 36")]
    public void DuplicateExternalNotificationRecoversJustOneDraft()
    {
        var w = Exchange();
        var sent = Send("base", w.DraftId);
        File.WriteAllText(w.Path, "late edit");
        C.OnExternalSave(w);
        C.OnExternalSave(w);
        Assert.Equal("base", C.QueueText(sent));
        Assert.Single(C.GetDrafts(mission), d => d.Kind == "recovered" && d.Text == "late edit");
    }

    [Fact(DisplayName = "Issue 37")]
    public void OldAutosavesExpireWithoutAnExplicitSave()
    {
        var d = C.GetDrafts(mission).Single();
        for (var i = 1; i <= 3; ++i)
            Assert.True(C.SaveDraftText(d.Id, $"text {i}", C.Drafts[d.Id].Revision, false, 0, 0, 0).Ok);
        f.Clock = f.Clock.AddHours(C.Settings.RetentionHours + 1);
        C.Retention.Run(C.Settings, f.Clock);
        Assert.Single(C.DraftHistory(d.Id));
        Assert.Equal("text 3", C.GetDrafts(mission).Single().Text);
    }



    [Fact(DisplayName = "Issue 9")]
    public void FileHistoryFollowsTheNewOwnerAfterRelease()
    {
        var dest = Receiver();
        lock (C.GateForTests)
        {
            C.Projects[project].MonitoringEnabled = true;
            C.SaveProject(C.Projects[project]);
            C.RestartCaptureLocked(project);
        }
        var first = C.Captures[project];
        Assert.True(SpinWait.SpinUntil(() => first.Active, TimeSpan.FromSeconds(5)));
        Assert.True(C.ReleaseProject(project, account).Ok);
        f.NewMission(dest, Root);
        Assert.Equal(dest, C.Projects[project].OwnerAccountId);
        var active = C.Captures[project];
        Assert.True(SpinWait.SpinUntil(() => active.Active, TimeSpan.FromSeconds(5)));
        active.Debounce = TimeSpan.FromSeconds(30);
        var file = Path.Combine(Root, "receiver.txt");
        File.WriteAllText(file, "new owner's work");
        var record = active.Observe(file);
        Assert.NotNull(record);
        Assert.Equal(dest, record.AccountId);
        Assert.Equal(C.Projects[project].OwnerGeneration, record.OwnerGeneration);
        Assert.Equal("new owner's work", C.History.Text(dest, record.NewHash!));
    }

    [Fact(DisplayName = "Issue 17")]
    public void EditingASentExternalDraftCannotReportSuccessForOldText()
    {
        var watch = Exchange();
        var sent = Send("base", watch.DraftId);
        Assert.DoesNotContain(C.GetDrafts(mission), d => d.Id == watch.DraftId);
        Assert.False(C.SaveDraftText(watch.DraftId, "different request", C.Drafts[watch.DraftId].Revision, false, 0, 0, 0, view).Ok);
        var result = C.Submit(view, 0, "different request", watch.DraftId);
        Assert.False(result.Ok && result.Id == sent.Id, "A different request received the original send receipt.");
        Assert.Equal("base", C.QueueText(sent));
    }

    [Fact(DisplayName = "Issue 35")]
    public void RepeatedSubmissionOfASentDraftReturnsTheSameReceipt()
    {
        var draft = C.GetDrafts(mission).Single();
        Assert.True(C.SaveDraftText(draft.Id, "one request", draft.Revision, false, 0, 0, 0, view).Ok);
        var first = C.Submit(view, 0, "one request", draft.Id);
        Assert.True(first.Ok, first.Message);
        Assert.True(C.BelongsTo(account, "draft", draft.Id));
        Assert.Equal(mission, C.MissionOf(null, draft.Id, null, null, null));
        var retry = C.Submit(view, 0, "one request", draft.Id);
        Assert.True(retry.Ok, retry.Message);
        Assert.Equal(first.Id, retry.Id);
        Assert.Single(C.Queue);
    }

    [Fact(DisplayName = "Issue 23")]
    public async Task ReceiverCanRemoveAWaitForWorkLeftBehind()
    {
        var dest = Receiver();
        var blocker = f.NewMission(account, Root);
        Assert.True(C.WaitFor(mission, blocker).Ok);
        var plan = C.PrepareTransfer(project, dest, [mission], true);
        Assert.True((await C.CommitTransfer(plan.Id, plan.Hash, false, false)).Ok);
        var received = Assert.Single(C.Missions.Values, m => m.AccountId == dest);
        var wait = Assert.Single(received.DependsOn);
        Assert.StartsWith(Dependencies.LeftBehind + "-", wait.OnMissionId);
        Assert.False(C.BelongsTo(dest, "mission", wait.OnMissionId));
        Assert.True(C.RemoveWait(received.Id, wait.OnMissionId).Ok);
        Assert.DoesNotContain(HoldKinds.Dependency, received.Holds);
        Assert.Contains(HoldKinds.ManualPause, received.Holds);
    }
}
