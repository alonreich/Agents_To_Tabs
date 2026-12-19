using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Handover;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;
using Xunit;

namespace AgentsToTabs.Tests;

public sealed class CoordinatorFixture : IDisposable
{
    public TempDir Data { get; } = new();
    public TempDir ProjectA { get; } = new();
    public TempDir ProjectB { get; } = new();
    public Coordinator C { get; }
    public DateTimeOffset Clock = new(2026, 5, 4, 9, 0, 0, TimeSpan.Zero);
    public int? ForeignClaude = 0;

    public CoordinatorFixture(Func<string, AgentsToTabs.Core.Claude.LaunchSpec, AgentsToTabs.Core.Terminal.ITerminal>? terminal = null, TimeZoneInfo? zone = null, Func<ReviseCall, CancellationToken, Task<string>>? revise = null,
        Func<string, IReadOnlyList<string>, string, IDictionary<string, string>, AgentsToTabs.Core.Providers.Codex.CodexConnection>? codex = null)
    {
        C = new Coordinator(new CoordinatorOptions
        {
            Paths = new AppPaths(Data.Path), StartTimers = false, HardenFolders = false,
            ClaudeExeOverride = Path.Combine(Environment.SystemDirectory, "cmd.exe"), Clock = () => Clock,
            TerminalFactory = terminal, TimeZone = zone ?? TimeZoneInfo.Utc, ForeignClaudeProcesses = _ => ForeignClaude, ReviseRunner = revise,
            CodexConnectionFactory = codex, CodexUserHome = Path.Combine(Data.Path, "user-codex-home"),
        });
        C.Start();
        for (var i = 0; i < 500 && C.Claude is null; i++) Thread.Sleep(10);
    }

    public void SignInProfile(string accountId, string principal)
    {
        var account = C.Accounts[accountId];
        Assert.Equal(AccountKind.Subscription, account.Kind);
        var path = Path.Combine(account.ConfigDir!, ".claude.json");
        Assert.StartsWith(Data.Path + Path.DirectorySeparatorChar, Path.GetFullPath(path), StringComparison.OrdinalIgnoreCase);
        File.WriteAllText(path, Json.Serialize(new { oauthAccount = new { accountUuid = principal } }));
        lock (C.GateForTests) Assert.Equal(principal, C.VerifyAccountLocked(account));
    }

    public string NewMission(string accountId, string folder)
    {
        var r = C.NewSession(accountId, folder, Priority.Normal, PermissionMode.Project, "Test", start: false);
        Assert.True(r.Ok, r.Message);
        return r.Id!;
    }

    public void Dispose()
    {
        try { C.ShutdownAsync().Wait(5000); } catch { }
        C.Dispose();
        ProjectA.Dispose();
        ProjectB.Dispose();
        Data.Dispose();
    }
}

public class CoordinatorTests
{
    [Fact]
    public void AccountsRequireDistinctAliases()
    {
        using var f = new CoordinatorFixture();
        Assert.True(f.C.AddAccount(AccountKind.Subscription, "Personal").Ok);
        Assert.False(f.C.AddAccount(AccountKind.Subscription, "personal").Ok);
        Assert.False(f.C.AddAccount(AccountKind.ApiKey, "Api", null).Ok);
    }

    [Fact]
    public void AccountsShowFullEmailAndDistinctColors()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        var b = f.C.AddAccount(AccountKind.Subscription, "Work").Id!;
        var accA = f.C.Accounts[a]; var accB = f.C.Accounts[b];
        Assert.NotEqual(accA.Color, accB.Color);
        Assert.Null(accA.Email);
        foreach (var (acc, mail) in new[] { (accA, "alpha@example.com"), (accB, "beta@example.com") })
        {
            Directory.CreateDirectory(acc.ConfigDir!);
            File.WriteAllText(Path.Combine(acc.ConfigDir!, ".claude.json"), "{\"oauthAccount\":{\"accountUuid\":\"" + Guid.NewGuid() + "\",\"emailAddress\":\"" + mail + "\"}}");
            Assert.True(f.C.RefreshEmailLocked(acc));
        }
        var json = System.Text.Json.JsonSerializer.Serialize(f.C.Snapshot(), Json.Options);
        Assert.Contains("alpha@example.com", json);
        Assert.Contains("beta@example.com", json);
    }

    [Fact]
    public void SessionQueueAndPause()
    {
        using var f = new CoordinatorFixture();
        var acc = f.C.AddAccount(AccountKind.Subscription, "Work").Id!;
        f.C.SwitchAccount(acc);
        var mid = f.NewMission(acc, f.ProjectA.Path);
        var view = f.C.Workspace(acc).Tabs.Single(t => t.MissionId == mid).ViewId;
        var r1 = f.C.Submit(view, 0, "Fix the playback timeline", null);
        Assert.True(r1.Ok, r1.Message);
        Assert.Contains("Queued", r1.Message);
        Assert.Single(f.C.Queue.Values, q => q.MissionId == mid && q.State == QueueState.Approved);
        Assert.DoesNotContain("playback", f.C.Queue.Values.First().ProtectedText);
        f.C.PauseAll(acc);
        Assert.Contains(HoldKinds.ManualPause, f.C.GetMission(mid)!.Holds);
        f.C.ResumeEligible(acc);
        Assert.Contains(HoldKinds.ManualPause, f.C.GetMission(mid)!.Holds);
        f.C.ResumeAll(acc);
        Assert.DoesNotContain(HoldKinds.ManualPause, f.C.GetMission(mid)!.Holds);
        var q = f.C.Queue.Values.First(x => x.MissionId == mid);
        Assert.True(f.C.EditQueued(q.Id, "Fix the playback timeline and tests").Ok);
        Assert.True(f.C.CancelQueued(q.Id).Ok);
    }

    [Fact]
    public void SecondAccountGetsItsOwnProjectAndCannotTouchTheFirst()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var b = f.C.AddAccount(AccountKind.Subscription, "B").Id!;
        var ma = f.NewMission(a, f.ProjectA.Path);
        var pa = f.C.Missions[ma].ProjectId;
        var r = f.C.NewSession(b, f.ProjectA.Path, Priority.Normal, PermissionMode.Project, null, start: false);
        Assert.True(r.Ok, r.Message);
        Assert.NotEqual(pa, f.C.Missions[r.Id!].ProjectId);
        Assert.Equal(a, f.C.Projects[pa].OwnerAccountId);
        Assert.False(f.C.BelongsTo(b, "project", pa));
        Assert.False(f.C.BelongsTo(b, "mission", ma));
        Assert.False(f.C.ReleaseProject(pa, b).Ok);
    }

    [Fact]
    public void UsageThresholdHoldsAndAnswerContinues()
    {
        using var f = new CoordinatorFixture();
        var acc = f.C.AddAccount(AccountKind.Subscription, "U").Id!;
        f.C.SwitchAccount(acc);
        var mid = f.NewMission(acc, f.ProjectA.Path);
        f.C.RecordUsage(new UsageObservation { AccountId = acc, ObservedAt = f.Clock, FiveHourPct = 96, FiveHourReset = f.Clock.AddHours(3), WeeklyPct = 20, WeeklyReset = f.Clock.AddDays(3) });
        Assert.Contains(HoldKinds.UsageFiveHour, f.C.GetMission(mid)!.Holds);
        Assert.True(f.C.AnswerUsage(acc, "continue", true).Ok);
        Assert.DoesNotContain(HoldKinds.UsageFiveHour, f.C.GetMission(mid)!.Holds);
        f.C.RecordUsage(new UsageObservation { AccountId = acc, ObservedAt = f.Clock.AddMinutes(1), FiveHourPct = 100, FiveHourReset = f.Clock.AddHours(3), WeeklyPct = 20, WeeklyReset = f.Clock.AddDays(3) });
        Assert.Contains(HoldKinds.UsageExhausted, f.C.GetMission(mid)!.Holds);
    }

    [Fact]
    public void DependencyHoldReleasedOnComplete()
    {
        using var f = new CoordinatorFixture();
        var acc = f.C.AddAccount(AccountKind.Subscription, "D").Id!;
        var m1 = f.NewMission(acc, f.ProjectA.Path);
        var m2 = f.NewMission(acc, f.ProjectA.Path);
        Assert.True(f.C.WaitFor(m2, m1).Ok);
        Assert.False(f.C.WaitFor(m1, m2).Ok);
        Assert.Contains(HoldKinds.Dependency, f.C.GetMission(m2)!.Holds);
        Assert.True(f.C.MarkComplete(m1, null).Ok);
        Assert.DoesNotContain(HoldKinds.Dependency, f.C.GetMission(m2)!.Holds);
    }

    [Fact]
    public void HandoverCheckpointPublishesVerifiedFile()
    {
        using var f = new CoordinatorFixture();
        var acc = f.C.AddAccount(AccountKind.Subscription, "H").Id!;
        var mid = f.NewMission(acc, f.ProjectA.Path);
        var plan = f.C.PrepareHandover(f.C.GetMission(mid)!.ProjectId, [mid]);
        Assert.False(plan.Blocked);
        Assert.True(f.C.PublishHandover(plan.Id, plan.Hash).Ok);
        var text = File.ReadAllText(Path.Combine(f.ProjectA.Path, HandoverDocument.FileName));
        Assert.Contains("Test", text);
        var plan2 = f.C.PrepareHandover(f.C.GetMission(mid)!.ProjectId, [mid]);
        Assert.False(f.C.PublishHandover(plan2.Id, "wrong-hash").Ok);
    }

    [Fact]
    public async Task SelectiveTransferMovesOnlySelectedMissions()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "Src").Id!;
        var b = f.C.AddAccount(AccountKind.Subscription, "Dst").Id!;
        var m1 = f.NewMission(a, f.ProjectA.Path);
        var m2 = f.NewMission(a, f.ProjectA.Path);
        f.SignInProfile(a, "org-a:user-a");
        f.SignInProfile(b, "org-b:user-b");
        var pid = f.C.GetMission(m1)!.ProjectId;
        var plan = f.C.PrepareTransfer(pid, b, [m1], userContentReviewed: true);
        Assert.False(plan.Blocked, plan.BlockReason);
        Assert.Contains(HoldKinds.Transfer, f.C.GetMission(m2)!.Holds);
        var r = await f.C.CommitTransfer(plan.Id, plan.Hash, resumeSelected: false, resumeRemainingOnReturn: false);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(b, f.C.GetProject(pid)!.OwnerAccountId);
        Assert.Equal(MissionStatus.Transferred, f.C.GetMission(m1)!.Status);
        Assert.Contains(HoldKinds.Ownership, f.C.GetMission(m2)!.Holds);
        var received = f.C.Missions.Values.Single(m => m.AccountId == b && m.TransferredFromMissionId == m1);
        Assert.Contains(HoldKinds.ManualPause, received.Holds);
        var back = await f.C.Reclaim(pid, a);
        Assert.True(back.Ok, back.Message);
        Assert.Equal(a, f.C.GetProject(pid)!.OwnerAccountId);
        Assert.Contains(HoldKinds.Ownership, f.C.GetMission(m1)!.Holds);
        Assert.Contains(HoldKinds.Ownership, received.Holds);
    }

    [Fact]
    public void CancelTransferReleasesPause()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "Src").Id!;
        var b = f.C.AddAccount(AccountKind.Subscription, "Dst").Id!;
        var m1 = f.NewMission(a, f.ProjectA.Path);
        var plan = f.C.PrepareTransfer(f.C.GetMission(m1)!.ProjectId, b, [m1], true);
        f.C.CancelTransfer(plan.Id);
        Assert.DoesNotContain(HoldKinds.Transfer, f.C.GetMission(m1)!.Holds);
        Assert.Equal(a, f.C.GetProject(f.C.GetMission(m1)!.ProjectId)!.OwnerAccountId);
    }

    [Fact]
    public void StateSurvivesRestartAndQueuesWait()
    {
        using var data = new TempDir();
        using var proj = new TempDir();
        string mid, acc;
        var paths = new AppPaths(data.Path);
        var opts = new CoordinatorOptions { Paths = paths, StartTimers = false, HardenFolders = false, ClaudeExeOverride = "cmd.exe" };
        using (var c = new Coordinator(opts))
        {
            c.Start();
            acc = c.AddAccount(AccountKind.Subscription, "R").Id!;
            mid = c.NewSession(acc, proj.Path, Priority.Critical, PermissionMode.Project, "Persist", start: false).Id!;
            var view = c.Workspace(acc).Tabs.Single().ViewId;
            c.Submit(view, 0, "Keep this queued", null);
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        using (var c2 = new Coordinator(opts))
        {
            c2.Start();
            var m = c2.GetMission(mid)!;
            Assert.Equal("Persist", m.Title);
            Assert.Equal(Priority.Critical, m.Priority);
            Assert.Single(c2.Queue.Values, q => q.MissionId == mid && q.State == QueueState.Approved);
            Assert.NotNull(c2.RecoveryFor(acc));
        }
    }

    [Fact]
    public void SnapshotHidesOtherAccountDetails()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "Mine").Id!;
        var b = f.C.AddAccount(AccountKind.Subscription, "Other").Id!;
        f.NewMission(b, f.ProjectB.Path);
        f.C.SwitchAccount(a);
        var json = System.Text.Json.JsonSerializer.Serialize(f.C.Snapshot(), Json.Options);
        Assert.DoesNotContain(f.ProjectB.Path.Replace("\\", "\\\\"), json);
        Assert.Contains("Other", json);
    }
}

public class DataRemovalTests
{
    [Fact]
    public void RemoveSelectedCategoriesKeepsActionableNotices()
    {
        using var f = new CoordinatorFixture();
        var acc = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        f.C.AddNotice(new Notice { AccountId = acc, Kind = "info", Headline = "fyi", Sentence = "x" });
        f.C.AddNotice(new Notice { AccountId = acc, Kind = "safety", Headline = "decide", Sentence = "y", Actionable = true, Action = "accounts" });
        f.C.Db.Exec("INSERT INTO usage_obs(account_id, at, json) VALUES('a', 1, '{}')");
        Assert.False(f.C.RemoveAppData(["bogus"]).Ok);
        var r = f.C.RemoveAppData(["notices", "usage", "draftRevisions", "history"]);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(0L, Convert.ToInt64(f.C.Db.Scalar("SELECT COUNT(*) FROM usage_obs")));
        Assert.Contains(f.C.Notices.Values, n => n.Headline == "decide");
        Assert.DoesNotContain(f.C.Notices.Values, n => n.Headline == "fyi");
    }
}

public class FinderTests
{
    [Fact]
    public void ListsSessionsOfAllAccountsAndCanRemoveThem()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        var b = f.C.AddAccount(AccountKind.Subscription, "Work").Id!;
        f.C.SwitchAccount(a);
        var m1 = f.NewMission(a, f.ProjectA.Path);
        f.C.SwitchAccount(b);
        var m2 = f.NewMission(b, f.ProjectB.Path);
        f.C.Missions[m1].LastActive = f.Clock.AddHours(-2);
        f.C.Missions[m2].LastActive = f.Clock.AddHours(-1);
        var list = f.C.Search(a, "", "all", out _).Where(r => r.Kind == "mission").ToList();
        Assert.Equal([m2, m1], list.Select(r => r.Id).ToList());
        Assert.Equal("Work", list[0].AccountAlias);
        var conversation = f.C.Missions[m1].ConversationId;
        Assert.True(f.C.DeleteSession("mission", m1).Ok);
        Assert.DoesNotContain(f.C.Search(a, "", "all", out _), r => r.Id == m1);
        Assert.Contains(conversation, f.C.Settings.HiddenSessionIds);
    }

    [Fact]
    public void DeletedSessionsCanOnlyComeBackThroughUndo()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        f.C.SwitchAccount(a);
        var m = f.NewMission(a, f.ProjectA.Path);
        var del = f.C.DeleteSession("mission", m);
        Assert.True(del.Ok);
        Assert.False(f.C.Reopen(m).Ok);
        Assert.False(f.C.OpenMission(m).Ok);
        Assert.True(f.C.UndoSessionDelete(del.Id!).Ok);
        Assert.Equal(MissionStatus.Open, f.C.Missions[m].Status);
        Assert.DoesNotContain(f.C.Missions[m].ConversationId, f.C.Settings.HiddenSessionIds);
        Assert.Contains(f.C.Search(a, "", "all", out _), r => r.Id == m);
    }

    [Fact]
    public void ResetSettingAcceptsCamelCaseAndReturnsDefault()
    {
        using var f = new CoordinatorFixture();
        f.C.UpdateSettings(s => s.StaggerSeconds = 30);
        Assert.Equal(new AppSettings().StaggerSeconds, f.C.ResetSetting("staggerSeconds"));
        Assert.Equal(new AppSettings().StaggerSeconds, f.C.Settings.StaggerSeconds);
    }

    [Fact]
    public void CaptureFollowsSettingsChangedAfterItStarted()
    {
        using var f = new CoordinatorFixture();
        var cap = new AgentsToTabs.Core.History.ChangeCapture(f.C.Db, f.C.Blobs, () => f.C.Settings, new Project { Path = f.ProjectA.Path }, "a", 1, (_, _, _) => default!);
        Assert.False(cap.IsExcluded("generated/x.txt"));
        f.C.UpdateSettings(s => s.ExcludePatterns = [.. s.ExcludePatterns, "generated"]);
        Assert.True(cap.IsExcluded("generated/x.txt"));
    }

    [Fact]
    public void BellListsEveryAccountAndClearAllKeepsOpenDecisions()
    {
        using var f = new CoordinatorFixture();
        var one = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        var two = f.C.AddAccount(AccountKind.Subscription, "Work").Id!;
        f.C.AddNotice(new Notice { AccountId = one, Headline = "First" }, toast: false);
        f.C.AddNotice(new Notice { AccountId = two, Headline = "Second" }, toast: false);
        f.C.AddNotice(new Notice { AccountId = two, Headline = "Decide", Actionable = true }, toast: false);
        var json = System.Text.Json.JsonSerializer.Serialize(f.C.Snapshot());
        Assert.Contains("First", json);
        Assert.Contains("Second", json);
        f.C.MarkNoticesRead();
        Assert.All(f.C.Notices.Values, n => Assert.True(n.Read));
        var before = f.C.Notices.Count;
        Assert.Equal(before - 1, f.C.ClearNotices());
        Assert.Equal("Decide", Assert.Single(f.C.Notices.Values).Headline);
    }

    [Fact]
    public void ResettingUpdatesAndToolsKeepsTheChosenPrograms()
    {
        using var f = new CoordinatorFixture();
        f.C.UpdateSettings(s => { s.ClaudePath = @"D:\\Tools\\claude.exe"; s.NotepadPlusPlusPath = @"D:\\Tools\\notepad++.exe"; s.CheckUpdates = false; s.SkippedVersions["node"] = "24.0.0"; });
        Assert.True(f.C.ResetGroup("Components").Ok);
        Assert.Equal(@"D:\\Tools\\claude.exe", f.C.Settings.ClaudePath);
        Assert.Equal(@"D:\\Tools\\notepad++.exe", f.C.Settings.NotepadPlusPlusPath);
        Assert.True(f.C.Settings.CheckUpdates);
        Assert.Empty(f.C.Settings.SkippedVersions);
        Assert.Contains("chosen Claude Code and Notepad++ stay", Coordinator.ResetGroupPrompt("Components"));
        Assert.Contains("Start with Windows", Coordinator.ResetGroupPrompt("General"));
        Assert.Equal("Reset Usage to its defaults? This replaces your choices in this section.", Coordinator.ResetGroupPrompt("Usage"));
    }

    [Fact]
    public void RestoringOneSectionLeavesTheOthersAlone()
    {
        using var f = new CoordinatorFixture();
        f.C.UpdateSettings(s => { s.Theme = "light"; s.EditorFontSize = 20; s.FiveHourThreshold = 80; s.RetentionHours = 12; s.CloseToTray = false; s.ExcludePatterns = ["src/generated"]; });
        Assert.False(f.C.ResetGroup("Nope").Ok);
        Assert.True(f.C.ResetGroup("Appearance").Ok);
        Assert.Equal("system", f.C.Settings.Theme);
        Assert.Equal(14, f.C.Settings.EditorFontSize);
        Assert.Equal(80, f.C.Settings.FiveHourThreshold);
        Assert.Equal(12, f.C.Settings.RetentionHours);
        Assert.False(f.C.Settings.CloseToTray);
        Assert.True(f.C.ResetGroup("Storage").Ok);
        Assert.Equal(168, f.C.Settings.RetentionHours);
        Assert.Equal(new AppSettings().ExcludePatterns, f.C.Settings.ExcludePatterns);
    }

    [Fact]
    public void FolderValidationAcceptsPathsInsideTheProjectOnly()
    {
        Assert.True(Coordinator.ValidFolders(["node_modules", "src/generated", "src\\generated\\"]));
        Assert.False(Coordinator.ValidFolders(["C:\\work\\tmp"]));
        Assert.False(Coordinator.ValidFolders(["../outside"]));
        Assert.False(Coordinator.ValidFolders(["src/*.cs"]));
        Assert.False(Coordinator.ValidFolders(["trailing."]));
    }

    [Fact]
    public void ExcludedFoldersAcceptPathsInsideTheProjectAndDropUnusableEntries()
    {
        using var f = new CoordinatorFixture();
        var cap = new AgentsToTabs.Core.History.ChangeCapture(f.C.Db, f.C.Blobs, () => f.C.Settings, new Project { Path = f.ProjectA.Path }, "a", 1, (_, _, _) => default!);
        f.C.UpdateSettings(s => s.ExcludePatterns = ["src\\generated\\", @"C:\work\tmp", "../outside", " logs ", "logs"]);
        Assert.Equal(new[] { "src/generated", "logs" }, f.C.Settings.ExcludePatterns);
        Assert.True(cap.IsExcluded(@"src\generated\a.cs"));
        Assert.True(cap.IsExcluded("SRC/Generated/deep/b.cs"));
        Assert.False(cap.IsExcluded("other/src/generated/a.cs"));
        Assert.False(cap.IsExcluded("src/generator.cs"));
        Assert.True(cap.IsExcluded("x/logs/today.txt"));
    }

    [Fact]
    public void ApiKeyCanBeReplacedOnlyWithAValidKey()
    {
        using var f = new CoordinatorFixture();
        var add = f.C.AddAccount(AccountKind.ApiKey, "Api", "sk-ant-" + new string('a', 30));
        Assert.True(add.Ok, add.Message);
        Assert.False(f.C.ReplaceApiKey(add.Id!, "nope").Ok);
        Assert.True(f.C.ReplaceApiKey(add.Id!, "sk-ant-" + new string('b', 30)).Ok);
        Assert.Equal("sk-ant-" + new string('b', 30), Protector.UnprotectSecret(f.C.Accounts[add.Id!].ProtectedApiKey!));
        var sub = f.C.AddAccount(AccountKind.Subscription, "Plan");
        Assert.False(f.C.ReplaceApiKey(sub.Id!, "sk-ant-" + new string('c', 30)).Ok);
    }

    [Fact]
    public void RestoreAllDefaultsKeepsMachineChoices()
    {
        using var f = new CoordinatorFixture();
        f.C.UpdateSettings(s => { s.Theme = "dark"; s.WordWrap = false; s.StartWithWindows = true; s.NotepadPlusPlusPath = @"C:\npp\notepad++.exe"; s.OnboardingComplete = true; });
        f.C.ResetAllSettings();
        var x = f.C.Settings;
        Assert.Equal(("system", true, true, @"C:\npp\notepad++.exe", true), (x.Theme, x.WordWrap, x.StartWithWindows, x.NotepadPlusPlusPath, x.OnboardingComplete));
    }

    [Fact]
    public void SettingsExportLeavesOutMachineDataAndImportIsClamped()
    {
        using var f = new CoordinatorFixture();
        f.C.UpdateSettings(s => { s.Theme = "light"; s.NotepadPlusPlusPath = @"C:\npp\notepad++.exe"; });
        var json = f.C.ExportSettingsJson();
        Assert.Contains("\"theme\": \"light\"", json);
        Assert.DoesNotContain("notepad", json, StringComparison.OrdinalIgnoreCase);
        Assert.False(f.C.ImportSettingsJson("{\"theme\":\"dark\"}").Ok);
        Assert.False(f.C.ImportSettingsJson("not json").Ok);
        var r = f.C.ImportSettingsJson("{\"format\":\"agentstotabs-settings-1\",\"theme\":\"contrast\",\"maxConcurrentStarts\":99,\"claudePath\":\"C:\\\\evil.exe\",\"bogus\":1}");
        Assert.True(r.Ok, r.Message);
        Assert.Equal(("contrast", 10, (string?)null), (f.C.Settings.Theme, f.C.Settings.MaxConcurrentStarts, f.C.Settings.ClaudePath));
    }

    [Fact]
    public void NumericSettingsAreKeptInsideTheirRanges()
    {
        using var f = new CoordinatorFixture();
        f.C.UpdateSettings(s => { s.MaxConcurrentStarts = 0; s.FiveHourThreshold = 0; s.WeeklyThreshold = 500; s.StaggerSeconds = -4; s.IdleNavigateSeconds = 999; s.EditorFontSize = 2; s.FiveHourMinRemainingHours = 9; s.RetentionHours = 720; });
        var x = f.C.Settings;
        Assert.Equal((1, 50d, 99.5d, 0, 120, 10d, 5d, 168), (x.MaxConcurrentStarts, x.FiveHourThreshold, x.WeeklyThreshold, x.StaggerSeconds, x.IdleNavigateSeconds, x.EditorFontSize, x.FiveHourMinRemainingHours, x.RetentionHours));
    }
}
