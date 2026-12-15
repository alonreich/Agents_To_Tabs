using System.Text;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;
using Xunit;

namespace AgentsToTabs.Tests;

public sealed class LiveFactAttribute : FactAttribute
{
    public LiveFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("AGENTSTOTABS_LIVE") != "1") Skip = "Live check: set AGENTSTOTABS_LIVE=1 to run it against the real Claude Code CLI.";
    }
}

public class LiveTests
{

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

    [LiveFact]
    public void ClaudeIsDiscoverable()
    {
        var best = ClaudeLocator.Best(null);
        Assert.NotNull(best);
        Assert.False(string.IsNullOrEmpty(best!.Version));
    }

    [LiveFact]
    public async Task LaunchesRealClaudeInIsolatedProfileWithoutPrompting()
    {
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
            if (text.Contains("\"app_init\"") && run!.HooksObserved) break;
            await Task.Delay(250);
        }
        var settingsFile = run!.SettingsPath;
        try
        {
            Assert.True(text.Contains("\"app_init\""), "Claude Code did not answer the initialize request in stream mode.");
            Assert.True(run.HooksObserved, "The SessionStart hook did not reach the app.");
            Assert.Equal(RunState.Ready, run.State);
            Assert.True(settingsFile is not null && File.Exists(settingsFile), "Generated settings file missing.");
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
