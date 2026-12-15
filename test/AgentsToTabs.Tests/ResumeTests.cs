using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;
using Xunit;

namespace AgentsToTabs.Tests;

public class ResumeTests
{
    private static CoordinatorOptions Options(string data) => new()
    {
        Paths = new AppPaths(data), StartTimers = false, HardenFolders = false,
        ClaudeExeOverride = Path.Combine(Environment.SystemDirectory, "cmd.exe"), ForeignClaudeProcesses = _ => 0,
    };

    private static (string Account, string Mission) WorkingSessionThenExit(string data, string project, string? exitKind, string cleanExit, bool pickUp = true)
    {
        string acc, mid;
        using (var c = new Coordinator(Options(data)))
        {
            c.Start();
            c.UpdateSettings(s => s.ResumeAfterWindowsRestart = pickUp);
            acc = c.AddAccount(AccountKind.Subscription, "A").Id!;
            mid = c.NewSession(acc, project, Priority.Normal, PermissionMode.Project, "Busy work", start: false).Id!;
            var view = c.Workspace(acc).Tabs.Single().ViewId;
            Assert.True(c.Submit(view, 0, "Then add a test", null).Ok);
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using (var db = new Db(new AppPaths(data).Database))
        {
            var m = db.Get<Mission>("mission", mid)!;
            m.Started = true;
            m.LastRunState = "Busy";
            db.Put("mission", m.Id, m.AccountId, m);
            db.Put("ui", "clean-exit", null, new[] { cleanExit });
            if (exitKind is not null) db.Put("ui", "exit-kind", null, new[] { exitKind });
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        return (acc, mid);
    }

    [Fact]
    public void WindowsRestartPicksUpTheWorkingSessionWithoutAHold()
    {
        using var data = new TempDir();
        using var proj = new TempDir();
        var (acc, mid) = WorkingSessionThenExit(data.Path, proj.Path, Coordinator.ExitWindows, "0");
        using var c = new Coordinator(Options(data.Path));
        Assert.False(c.LastExitByUser());
        c.Start();
        Assert.True(c.PickedUpAfterSystemStop);
        Assert.DoesNotContain(HoldKinds.Restart, c.GetMission(mid)!.Holds);
        var pending = c.Queue.Values.Where(q => q.MissionId == mid && q.State == QueueState.Approved).OrderBy(q => q.Order).ToList();
        Assert.Equal(2, pending.Count);
        Assert.Equal("pickup", pending[0].Origin);
        Assert.Equal(Coordinator.ContinueAfterRestartText, c.QueueText(pending[0]));
        Assert.Equal("Then add a test", c.QueueText(pending[1]));
        Assert.Contains(c.Notices.Values, n => n.AccountId == acc && n.Headline == "Picked up after Windows restarted");
        Assert.Contains(c.Workspace(acc).Tabs, t => t.MissionId == mid);
    }

    [Fact]
    public void PowerLossIsPickedUpLikeAWindowsRestart()
    {
        using var data = new TempDir();
        using var proj = new TempDir();
        var (acc, mid) = WorkingSessionThenExit(data.Path, proj.Path, Coordinator.ExitRunning, "0");
        using var c = new Coordinator(Options(data.Path));
        Assert.False(c.LastExitByUser());
        c.Start();
        Assert.True(c.PickedUpAfterSystemStop);
        Assert.Contains(c.Queue.Values, q => q.MissionId == mid && q.Origin == "pickup");
        Assert.Contains(c.Notices.Values, n => n.AccountId == acc && n.Headline == "Picked up after an unexpected stop");
    }

    [Fact]
    public void ExitByTheUserStaysPausedAndIsNotPickedUp()
    {
        using var data = new TempDir();
        using var proj = new TempDir();
        var (_, mid) = WorkingSessionThenExit(data.Path, proj.Path, Coordinator.ExitUser, "1");
        using var c = new Coordinator(Options(data.Path));
        Assert.True(c.LastExitByUser());
        c.Start();
        Assert.False(c.PickedUpAfterSystemStop);
        Assert.Contains(HoldKinds.Restart, c.GetMission(mid)!.Holds);
        Assert.DoesNotContain(c.Queue.Values, q => q.Origin == "pickup");
    }

    [Fact]
    public void PickUpCanBeTurnedOff()
    {
        using var data = new TempDir();
        using var proj = new TempDir();
        var (_, mid) = WorkingSessionThenExit(data.Path, proj.Path, Coordinator.ExitWindows, "0", pickUp: false);
        using var c = new Coordinator(Options(data.Path));
        c.Start();
        Assert.False(c.PickedUpAfterSystemStop);
        Assert.Contains(HoldKinds.Restart, c.GetMission(mid)!.Holds);
        Assert.DoesNotContain(c.Queue.Values, q => q.Origin == "pickup");
    }

    [Fact]
    public void NormalExitRecordsAUserExit()
    {
        using var data = new TempDir();
        using (var c = new Coordinator(Options(data.Path))) c.Start();
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using var c2 = new Coordinator(Options(data.Path));
        Assert.True(c2.LastExitByUser());
    }

    [Fact]
    public void PrepareForSystemShutdownRecordsAWindowsExit()
    {
        using var data = new TempDir();
        using var c = new Coordinator(Options(data.Path));
        c.Start();
        c.PrepareForSystemShutdown();
        Assert.Equal(Coordinator.ExitWindows, c.Db.Get<string[]>("ui", "exit-kind")!.Single());
    }

    [Fact]
    public void SleepDoesNotTurnASendIntoUnknownDelivery()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var view = f.C.Workspace(a).Tabs.Single().ViewId;
        var id = f.C.Submit(view, 0, "hello", null).Id!;
        var q = f.C.Queue[id];
        q.State = QueueState.DispatchAttempted;
        q.DispatchAttemptAt = f.Clock;
        f.Clock = f.Clock.AddMinutes(30);
        f.C.ResumedAfterPauseForTests(TimeSpan.FromMinutes(30));
        f.C.TickForTests();
        Assert.Equal(QueueState.DispatchAttempted, f.C.Queue[id].State);
        Assert.DoesNotContain(HoldKinds.DeliveryUncertain, f.C.GetMission(m)!.Holds);
        Assert.NotNull(f.C.LastWake);
    }

    [Fact]
    public void ControllerGetsControlBackAfterSleep()
    {
        var l = new ControlLease("r", "a");
        Assert.True(l.Attach("v1"));
        Assert.True(l.ExpireIfSilent(DateTimeOffset.UtcNow.AddMinutes(5)));
        Assert.False(l.IsController("v1"));
        var gen = l.Generation;
        Assert.True(l.Heartbeat("v1"));
        Assert.True(l.IsController("v1"));
        Assert.True(l.Generation > gen);
    }

    [Fact]
    public void OtherViewDoesNotTakeControlByHeartbeat()
    {
        var l = new ControlLease("r", "a");
        l.Attach("v1");
        l.Attach("v2");
        Assert.True(l.ExpireIfSilent(DateTimeOffset.UtcNow.AddMinutes(5)));
        Assert.False(l.Heartbeat("v2"));
        Assert.False(l.IsController("v2"));
        l.Detach("v1");
        Assert.False(l.Heartbeat("v1"));
    }

    [Fact]
    public async Task DroppedConnectionContinuesTheTurnAtMostThreeTimesAnHour()
    {
        FakeTerminal? term = null;
        using var f = new CoordinatorFixture((_, _) => term = new FakeTerminal());
        f.C.DetectClaude();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var mm = f.C.GetMission(m)!;
        mm.Started = true;
        f.C.SaveMission(mm);
        var run = f.C.StartRun(m, resume: true).Id!;
        for (var i = 0; i < 5; i++)
        {
            await f.C.HookForTests(run, new { hook_event_name = "StopFailure", session_id = mm.ConversationId, error = "API Error: fetch failed (ECONNRESET)" });
            foreach (var q in f.C.Queue.Values.Where(q => q.Origin == "network" && q.State == QueueState.Approved)) { q.State = QueueState.Finished; }
        }
        Assert.Equal(Coordinator.MaxNetworkContinuesPerHour, f.C.Queue.Values.Count(q => q.MissionId == m && q.Origin == "network"));
        await f.C.HookForTests(run, new { hook_event_name = "StopFailure", session_id = mm.ConversationId, error = "Tool failed: file not found" });
        Assert.Equal(Coordinator.MaxNetworkContinuesPerHour, f.C.Queue.Values.Count(q => q.MissionId == m && q.Origin == "network"));
    }
}
