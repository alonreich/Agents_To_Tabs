using System.Text;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;
using Xunit;

namespace AgentsToTabs.Tests;

/// <summary>
/// Live launch smoke test of the real Claude Code CLI. Runs only when AGENTSTOTABS_LIVE=1.
/// Uses a throwaway project folder and an isolated profile (CLAUDE_CONFIG_DIR inside a temp data root), so the
/// owner's real login and settings are never touched. Sends no prompt and types nothing: spends no usage.
/// </summary>
public class LiveTests
{
    private static bool Enabled => Environment.GetEnvironmentVariable("AGENTSTOTABS_LIVE") == "1";

    private static string HookExe()
    {
        var dir = AppContext.BaseDirectory;
        for (var i = 0; i < 8 && dir is not null; i++, dir = Path.GetDirectoryName(dir))
        {
            var candidate = Path.Combine(dir, "src", "AgentsToTabs.Hook", "bin", "Debug", "net11.0-windows", "agentstotabs-hook.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return "";
    }

    [Fact]
    public void ClaudeIsDiscoverable()
    {
        if (!Enabled) return;
        var best = ClaudeLocator.Best(null);
        Assert.NotNull(best);
        Assert.False(string.IsNullOrEmpty(best!.Version));
    }

    [Fact]
    public async Task LaunchesRealClaudeInIsolatedProfileWithoutPrompting()
    {
        if (!Enabled) return;
        using var data = new TempDir();
        using var project = new TempDir();
        var hook = HookExe();
        Assert.True(File.Exists(hook), "Build the Hook project first.");
        var c = new Coordinator(new CoordinatorOptions { Paths = new AppPaths(data.Path), StartTimers = false, HardenFolders = false, HookExePath = hook });
        c.Start();
        c.DetectClaude();
        Assert.NotNull(c.Claude);
        var acc = c.AddAccount(AccountKind.Subscription, "LiveSmoke").Id!;
        c.SwitchAccount(acc);
        var r = c.NewSession(acc, project.Path, Priority.Normal, PermissionMode.Project, "Smoke", start: true);
        Assert.True(r.Ok, r.Message);
        var run = c.RunFor(r.Id!);
        Assert.NotNull(run);
        string text = "";
        var deadline = DateTime.UtcNow.AddSeconds(25);
        while (DateTime.UtcNow < deadline)
        {
            var snap = c.TerminalSnapshot(run!.RunId);
            text = snap is null ? "" : Encoding.UTF8.GetString(snap.Value.Data);
            if (text.Length > 200) break;
            await Task.Delay(250);
        }
        var settingsFile = run!.SettingsPath;
        try
        {
            Assert.True(text.Length > 0, "No terminal output from Claude Code.");
            Assert.True(settingsFile is not null && File.Exists(settingsFile), "Generated settings file missing.");
            // The isolated profile must live in the temp data root, never the owner's ~/.claude.
            Assert.StartsWith(data.Path, c.GetAccount(acc)!.ConfigDir ?? "");
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "agentstotabs-live-smoke.txt"), text);
        }
        finally
        {
            await c.ShutdownAsync();
            c.Dispose();
        }
        Assert.Empty(c.LiveRuns);
    }
}
