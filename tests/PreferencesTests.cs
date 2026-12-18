using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;
using Xunit;

namespace AgentsToTabs.Tests;

public sealed class PreferencesTests
{
    [Fact]
    public void FailedWriteLeavesPreferencesUnchangedAndCanBeRetried()
    {
        using var f = new CoordinatorFixture();
        var c = f.C;
        c.UpdateSettings(s => s.EditorFontSize = 16);
        c.Db.Exec("CREATE TEMP TRIGGER unavailable BEFORE INSERT ON docs WHEN NEW.kind='settings' BEGIN SELECT RAISE(ABORT,'write refused'); END");
        try { Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => c.UpdateSettings(s => s.EditorFontSize = 22)); }
        finally { c.Db.Exec("DROP TRIGGER unavailable"); }
        Assert.Equal(16, c.Settings.EditorFontSize);
        Assert.Equal(16, c.Db.Get<AppSettings>("settings", "app")!.EditorFontSize);
        c.UpdateSettings(s => s.EditorFontSize = 22);
        Assert.Equal(22, c.Settings.EditorFontSize);
    }

    [Fact]
    public void SnapshotCarriesSettingDefaultsAndCancelIsMarked()
    {
        using var f = new CoordinatorFixture();
        var c = f.C;
        c.UpdateSettings(s => s.EditorFontSize = 22);
        var snapshot = c.Snapshot();
        var defaults = Assert.IsType<AppSettings>(snapshot.GetType().GetProperty("settingsDefaults")!.GetValue(snapshot));
        Assert.Equal(new AppSettings().EditorFontSize, defaults.EditorFontSize);
        Assert.Equal(22, c.Settings.EditorFontSize);
        var cancelled = OpResult.Cancelled("Nothing changed.");
        Assert.False(cancelled.Ok);
        Assert.Equal("Nothing changed.", cancelled.Message);
        Assert.Equal(true, cancelled.Data!.GetType().GetProperty("cancelled")!.GetValue(cancelled.Data));
        Assert.Null(OpResult.Fail("Nothing changed.").Data);
    }

    [Fact]
    public void GeneralResetKeepsWindowsStartupChoices()
    {
        using var f = new CoordinatorFixture();
        var c = f.C;
        c.UpdateSettings(s => { s.StartWithWindows = true; s.StartMinimized = true; s.ResumeAfterWindowsRestart = false; s.RestoreTabs = false; });
        Assert.True(c.ResetGroup("General").Ok);
        Assert.Equal((true, true, false, true), (c.Settings.StartWithWindows, c.Settings.StartMinimized, c.Settings.ResumeAfterWindowsRestart, c.Settings.RestoreTabs));
    }

    [Fact]
    public void StartupSwitchesAreEditableButNotPortable()
    {
        using var f = new CoordinatorFixture();
        var c = f.C;
        foreach (var name in new[] { "startWithWindows", "StartMinimized", "resumeAfterWindowsRestart" }) Assert.True(Coordinator.Editable(name), name);
        Assert.False(Coordinator.Editable("ClaudePath"));
        c.UpdateSettings(s => { s.StartWithWindows = true; s.StartMinimized = true; });
        var backup = c.ExportSettingsJson();
        Assert.DoesNotContain("startWithWindows", backup, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("startMinimized", backup, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(false, c.ResetSetting("StartMinimized"));
        Assert.False(c.Settings.StartMinimized);
    }

    [Fact]
    public void RenamedSettingsSectionsAcceptOldNames()
    {
        using var f = new CoordinatorFixture();
        var c = f.C;
        Assert.True(c.ResetGroup("Look and typing").Ok);
        Assert.True(c.ResetGroup("Updates and tools").Ok);
        Assert.True(c.ResetGroup("Components").Ok);
        c.SaveLayout("Appearance", 700, 500);
        Assert.Equal("Look and typing", c.ReadLayout().Section);
    }

    [Fact]
    public void PortableSettingsRespectConsentAndPreview()
    {
        using var f = new CoordinatorFixture();
        var c = f.C;
        var backup = c.ExportSettingsJson();
        Assert.DoesNotContain("maxBaselineFiles", backup);
        Assert.DoesNotContain("neverStartAutomatically", backup);
        Assert.DoesNotContain("checkUpdates", backup);
        Assert.False(c.ImportSettingsJson("""{"format":"agentstotabs-settings-1","defaultMode":"turbo"}""").Ok);
        Assert.False(c.ImportSettingsJson("""{"format":"agentstotabs-settings-1","defaultMode":999}""").Ok);
        Assert.False(c.ImportSettingsJson("""{"format":"agentstotabs-settings-1","theme":"unknown"}""").Ok);
        Assert.False(c.ImportSettingsJson("""{"format":"agentstotabs-settings-1","theme":"dark"}""", _ => false).Ok);
        Assert.Equal(backup, c.ExportSettingsJson());
        Assert.True(Coordinator.ValidFolders(["dir/file"]));
        Assert.False(Coordinator.ValidFolders(["C:\\dir"]));
        Assert.False(Coordinator.ValidFolders(["../dir"]));
        Assert.False(Coordinator.ValidFolders(["*.key"]));
        Assert.True(Coordinator.ValidFolders(["temp"]));
        Assert.True(c.ImportSettingsJson("""{"format":"agentstotabs-settings-1","storageBudgetBytes":107374182,"theme":"dark"}""", text => text.Contains("dark")).Ok);
        Assert.Equal(107374182, c.Settings.StorageBudgetBytes);
        Assert.True(c.ResetGroup("Appearance").Ok);
        Assert.Equal("system", c.Settings.Theme);
        Assert.Equal(107374182, c.Settings.StorageBudgetBytes);
    }

    [Fact]
    public void RecoveryIsIndependentAndLayoutIsLocal()
    {
        using var f = new CoordinatorFixture();
        var c = f.C;
        c.UpdateSettings(s => { s.StartWithWindows = true; s.ResumeAfterWindowsRestart = true; });
        c.UpdateSettings(s => s.StartWithWindows = false);
        Assert.True(c.Settings.ResumeAfterWindowsRestart);
        c.SaveLayout("Storage", 810, 610);
        Assert.Equal(new Coordinator.SettingsLayout("Storage", 810, 610), c.ReadLayout());
        c.SaveLayout("Storage", 810, 610, 0, 75);
        Assert.Equal(new Coordinator.SettingsLayout("Storage", 810, 610, 0, 75), c.Db.Get<Coordinator.SettingsLayout>("ui", "settings-layout"));
        c.SaveLayout("Storage", 810, 610, -1, 90);
        Assert.Equal(new Coordinator.SettingsLayout("Storage", 810, 610), c.ReadLayout());
        c.SaveLayout("unknown", 100, 100);
        Assert.Equal("Storage", c.ReadLayout().Section);
        c.UpdateSettings(s => s.NeverStartAutomatically = true);
        Assert.False(c.Settings.ResumeAfterWindowsRestart);
        Assert.False(c.Settings.NeverStartAutomatically);
    }

    [Fact]
    public void WarningUsesConfiguredLimit()
    {
        var now = DateTimeOffset.UtcNow;
        var reading = new UsageObservation { AccountId = "a", ObservedAt = now, FiveHourPct = 96, FiveHourReset = now.AddHours(4) };
        var s = new AppSettings { FiveHourThreshold = 99 };
        Assert.True(UsageEvaluator.Evaluate("a", reading, now, s, []).Hint90);
        s.FiveHourThreshold = 85;
        Assert.False(UsageEvaluator.Evaluate("a", reading, now, s, []).Hint90);
        s.UsageDecisionsEnabled = false;
        Assert.True(UsageEvaluator.Evaluate("a", reading, now, s, []).Hint90);
    }

    [Fact]
    public async Task FailedChecksAndSkippedUpdatesAreDistinct()
    {
        using var f = new CoordinatorFixture();
        var c = f.C;
        await c.CheckUpdatesAsync(new InstalledVersions("22.0.0", null, null, false), _ => Task.FromResult<string?>(null));
        Assert.Contains("Node.js", c.UpdateFailures);
        c.SkipUpdate("node", "22.1.0");
        Assert.True(c.Settings.SkippedVersions.ContainsKey("node"));
        c.RestoreUpdate("node");
        Assert.Empty(c.Settings.SkippedVersions);
    }

    [Fact]
    public void ReleaseRequiresUnchangedImpact()
    {
        using var f = new CoordinatorFixture();
        var c = f.C;
        var account = c.AddAccount(AccountKind.Subscription, "Demo").Id!;
        f.NewMission(account, f.ProjectA.Path);
        var project = c.Projects.Values.Single();
        var preview = c.PreviewRelease(project.Id, account)!;
        f.NewMission(account, f.ProjectA.Path);
        Assert.False(c.ReleaseProject(project.Id, account, preview.Stamp).Ok);
        Assert.Equal(account, project.OwnerAccountId);
    }
}
