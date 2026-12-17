using System.Text.Json;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Model;
using Xunit;

namespace AgentsToTabs.Tests;

public class SessionDeleteAndUpdatesTests
{
    private static string NewId() => Guid.NewGuid().ToString();

    [Fact]
    public void WipeRemovesEverySessionFileAndKeepsOthers()
    {
        using var dir = new TempDir();
        var id = NewId();
        var other = NewId();
        var slug = Directory.CreateDirectory(Path.Combine(dir.Path, "projects", "C--work")).FullName;
        File.WriteAllText(Path.Combine(slug, id + ".jsonl"), "{}");
        Directory.CreateDirectory(Path.Combine(slug, id, "subagents"));
        File.WriteAllText(Path.Combine(slug, other + ".jsonl"), "{}");
        Directory.CreateDirectory(Path.Combine(dir.Path, "todos"));
        File.WriteAllText(Path.Combine(dir.Path, "todos", id + "-agent-" + id + ".json"), "[]");
        File.WriteAllText(Path.Combine(dir.Path, "todos", other + "-agent-" + other + ".json"), "[]");
        Directory.CreateDirectory(Path.Combine(dir.Path, "file-history", id));
        Directory.CreateDirectory(Path.Combine(dir.Path, "session-env", id));
        Directory.CreateDirectory(Path.Combine(dir.Path, "debug"));
        File.WriteAllText(Path.Combine(dir.Path, "debug", id + ".txt"), "log");
        File.WriteAllLines(Path.Combine(dir.Path, "history.jsonl"),
        [
            JsonSerializer.Serialize(new { display = "mine", sessionId = id }),
            JsonSerializer.Serialize(new { display = "keep", sessionId = other }),
            JsonSerializer.Serialize(new { display = "mentions " + id }),
        ]);
        var r = ClaudeSessionFiles.Delete(dir.Path, id);
        Assert.Empty(r.Failed);
        Assert.False(File.Exists(Path.Combine(slug, id + ".jsonl")));
        Assert.False(Directory.Exists(Path.Combine(slug, id)));
        Assert.False(Directory.Exists(Path.Combine(dir.Path, "file-history", id)));
        Assert.False(Directory.Exists(Path.Combine(dir.Path, "session-env", id)));
        Assert.False(File.Exists(Path.Combine(dir.Path, "debug", id + ".txt")));
        Assert.Empty(Directory.GetFiles(Path.Combine(dir.Path, "todos"), id + "*"));
        Assert.True(File.Exists(Path.Combine(slug, other + ".jsonl")));
        Assert.Single(Directory.GetFiles(Path.Combine(dir.Path, "todos"), other + "*"));
        var history = File.ReadAllLines(Path.Combine(dir.Path, "history.jsonl"));
        Assert.Equal(2, history.Length);
        Assert.DoesNotContain(history, l => l.Contains("\"mine\""));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("*")]
    [InlineData("abc")]
    [InlineData("..\\..\\Windows")]
    public void WipeRefusesIdsThatAreNotSessionIds(string id)
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "keep.txt"), "x");
        Assert.Equal(0, ClaudeSessionFiles.Delete(dir.Path, id).Removed);
        Assert.Empty(ClaudeSessionFiles.Targets(dir.Path, id));
        Assert.True(File.Exists(Path.Combine(dir.Path, "keep.txt")));
    }

    [Fact]
    public void CommittedDeleteRemovesTheSessionAndItsClaudeTranscript()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        f.C.SwitchAccount(a);
        var m = f.NewMission(a, f.ProjectA.Path);
        var transcript = f.C.TranscriptPathForTests(m);
        Directory.CreateDirectory(Path.GetDirectoryName(transcript)!);
        File.WriteAllText(transcript, "{}");
        f.C.SessionUndoWindow = TimeSpan.FromMinutes(5);
        var del = f.C.DeleteSession("mission", m);
        Assert.True(del.Ok, del.Message);
        Assert.True(File.Exists(transcript));
        Assert.Equal(1, f.C.CommitPendingSessionDeletes(all: true));
        Assert.False(f.C.Missions.ContainsKey(m));
        Assert.False(File.Exists(transcript));
        Assert.DoesNotContain(f.C.Search(a, "", "all", out _), r => r.Id == m);
        Assert.DoesNotContain(f.C.Search(a, "", "archived", out _), r => r.Id == m);
        Assert.False(f.C.UndoSessionDelete(del.Id!).Ok);
    }

    [Fact]
    public void UndoInsideTheWindowKeepsTheTranscript()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        f.C.SwitchAccount(a);
        var m = f.NewMission(a, f.ProjectA.Path);
        var transcript = f.C.TranscriptPathForTests(m);
        Directory.CreateDirectory(Path.GetDirectoryName(transcript)!);
        File.WriteAllText(transcript, "{}");
        f.C.SessionUndoWindow = TimeSpan.FromMinutes(5);
        var del = f.C.DeleteSession("mission", m);
        Assert.True(f.C.UndoSessionDelete(del.Id!).Ok);
        Assert.Equal(0, f.C.CommitPendingSessionDeletes(all: true));
        Assert.True(File.Exists(transcript));
        Assert.True(f.C.Missions.ContainsKey(m));
    }

    [Fact]
    public async Task DeleteCommitsByItselfAfterTheUndoWindow()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        f.C.SwitchAccount(a);
        var m = f.NewMission(a, f.ProjectA.Path);
        f.C.SessionUndoWindow = TimeSpan.FromMilliseconds(50);
        Assert.True(f.C.DeleteSession("mission", m).Ok);
        for (var i = 0; i < 100 && f.C.Missions.ContainsKey(m); i++) await Task.Delay(50);
        Assert.False(f.C.Missions.ContainsKey(m));
    }

    [Fact]
    public async Task TurboNeedsTheWaiverOnceAndNewSessionsNeverAsk()
    {
        using var f = new CoordinatorFixture((_, _) => throw new InvalidOperationException("no terminal in this test"));
        var a = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        f.C.SwitchAccount(a);
        f.C.Settings.DefaultMode = PermissionMode.Turbo;
        var before = f.C.NewSession(a, f.ProjectA.Path, Priority.Normal, null, "Before", start: false).Id!;
        Assert.Equal(PermissionMode.Project, f.C.Missions[before].Mode);
        var m = f.NewMission(a, f.ProjectA.Path);
        var refused = await f.C.SetMode(m, PermissionMode.Turbo);
        Assert.False(refused.Ok);
        Assert.NotNull(refused.Data);
        Assert.True(f.C.AcceptRisk("turbo").Ok);
        Assert.True((await f.C.SetMode(m, PermissionMode.Turbo)).Ok);
        Assert.Equal(PermissionMode.Turbo, f.C.Settings.DefaultMode);
        Assert.Equal(PermissionMode.Turbo, f.C.Missions[m].Mode);
        var after = f.C.NewSession(a, f.ProjectA.Path, Priority.Normal, null, "After", start: false).Id!;
        Assert.Equal(PermissionMode.Turbo, f.C.Missions[after].Mode);
        Assert.False(f.C.AcceptRisk("other").Ok);
    }

    [Fact]
    public void ConsentSettingsAreNeverExportedOrImported()
    {
        using var f = new CoordinatorFixture();
        f.C.AcceptRisk("turbo");
        var json = f.C.ExportSettingsJson();
        Assert.DoesNotContain("turboRiskAccepted", json);
        Assert.DoesNotContain("checkUpdates", json);
        Assert.DoesNotContain("skippedVersions", json);
        using var g = new CoordinatorFixture();
        g.C.ImportSettingsJson("{\"format\":\"agentstotabs-settings-1\",\"turboRiskAccepted\":true,\"checkUpdates\":false}");
        Assert.False(g.C.Settings.TurboRiskAccepted);
        Assert.True(g.C.Settings.CheckUpdates);
    }

    [Fact]
    public void TurningOffUpdateChecksNeedsTheWaiver()
    {
        using var f = new CoordinatorFixture();
        Assert.True(new AppSettings().CheckUpdates);
        Assert.False(f.C.SetAutoUpdateCheck(false, acceptRisk: false).Ok);
        Assert.True(f.C.Settings.CheckUpdates);
        Assert.True(f.C.SetAutoUpdateCheck(false, acceptRisk: true).Ok);
        Assert.False(f.C.Settings.CheckUpdates);
        Assert.True(f.C.SetAutoUpdateCheck(true, acceptRisk: false).Ok);
        Assert.True(f.C.Settings.CheckUpdates);
    }

    [Theory]
    [InlineData("2.1.9", "2.1.5 (Claude Code)", true)]
    [InlineData("v24.3.0", "v24.3.0", false)]
    [InlineData("10.9.0", "11.0.0", false)]
    [InlineData("1.0.10", "1.0.9", true)]
    [InlineData(null, "1.0.0", false)]
    public void VersionsCompareNumerically(string? latest, string installed, bool newer) =>
        Assert.Equal(newer, UpdateCheck.IsNewer(latest, installed));

    [Fact]
    public void NodeUpdatesStayOnTheInstalledLtsLine()
    {
        var index = "[{\"version\":\"v25.1.0\",\"lts\":false},{\"version\":\"v24.4.1\",\"lts\":\"Krypton\"},{\"version\":\"v22.20.0\",\"lts\":\"Jod\"}]";
        Assert.Equal("v22.20.0", UpdateCheck.LatestNodeLts(index, "v22.11.0"));
        Assert.Equal("v24.4.1", UpdateCheck.LatestNodeLts(index, "v25.0.0"));
    }

    [Fact]
    public async Task UpdatesAreOfferedUntilSkippedAndAgainForANewerVersion()
    {
        using var f = new CoordinatorFixture();
        var latest = "2.0.5";
        Task<string?> Fetch(string url) => Task.FromResult<string?>(url switch
        {
            UpdateCheck.ClaudeLatestUrl => $"{{\"version\":\"{latest}\"}}",
            UpdateCheck.NpmLatestUrl => "{\"version\":\"10.0.0\"}",
            UpdateCheck.NodeIndexUrl => "[{\"version\":\"v24.4.1\",\"lts\":\"Krypton\"}]",
            _ => null,
        });
        var installed = new InstalledVersions("v24.1.0", "10.0.0", "2.0.1 (Claude Code)", ClaudeIsNpm: true);
        var found = await f.C.CheckUpdatesAsync(installed, Fetch);
        Assert.Equal(["claude", "node"], found.Select(u => u.Component).ToArray());
        Assert.Equal("npm install -g @anthropic-ai/claude-code@latest --allow-scripts=@anthropic-ai/claude-code", found[0].Command);
        Assert.True(f.C.SkipUpdate("claude", "2.0.5").Ok);
        Assert.DoesNotContain(f.C.Updates, u => u.Component == "claude");
        Assert.DoesNotContain(await f.C.CheckUpdatesAsync(installed, Fetch), u => u.Component == "claude");
        latest = "2.0.6";
        Assert.Contains(await f.C.CheckUpdatesAsync(installed, Fetch), u => u.Component == "claude" && u.Latest == "2.0.6");
        var native = await f.C.CheckUpdatesAsync(installed with { ClaudeIsNpm = false }, Fetch);
        Assert.Equal("claude update", native.First(u => u.Component == "claude").Command);
    }

    [Fact]
    public async Task OfflineChecksFindNothingAndDoNotThrow()
    {
        using var f = new CoordinatorFixture();
        var found = await f.C.CheckUpdatesAsync(new InstalledVersions("v20.0.0", "9.0.0", "1.0.0", true), _ => throw new HttpRequestException("offline"));
        Assert.Empty(found);
    }
}
