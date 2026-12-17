using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Coordinator;
using Xunit;

namespace AgentsToTabs.Tests;

public class ClaudeUpdateRepairTests
{
    private static (string root, string exe) PackageWithPlaceholder(string? installScript = null)
    {
        var root = Path.Combine(Path.GetTempPath(), "att-repair-" + Guid.NewGuid().ToString("N"));
        var pkg = Path.Combine(root, "node_modules", "@anthropic-ai", "claude-code");
        Directory.CreateDirectory(Path.Combine(pkg, "bin"));
        var exe = Path.Combine(pkg, "bin", "claude.exe");
        File.WriteAllText(exe, "placeholder: run the postinstall step");
        File.WriteAllText(Path.Combine(pkg, "package.json"), "{\"name\":\"@anthropic-ai/claude-code\",\"type\":\"module\"}");
        File.WriteAllText(Path.Combine(pkg, "install.cjs"), installScript ?? "const fs=require('fs');fs.writeFileSync(__dirname+'/bin/claude.exe',Buffer.concat([Buffer.from('MZ'),Buffer.alloc(8192)]));");
        return (root, exe);
    }

    [Fact]
    public void APlaceholderExeIsReportedWithoutStartingIt()
    {
        var (root, exe) = PackageWithPlaceholder();
        try
        {
            Assert.False(ClaudeLocator.IsRunnable(exe));
            var probed = ClaudeLocator.Probe(new ClaudeInstall(exe, "npm global", null, true, null));
            Assert.Equal(ClaudeLocator.PlaceholderProblem, probed.Problem);
            Assert.Null(probed.Version);
            Assert.Null(ClaudeLocator.Pick([probed]));
            Assert.Equal(exe, ClaudeLocator.Broken([probed])?.Path);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void AWindowsProgramHeaderCountsAsRunnable()
    {
        var file = Path.Combine(Path.GetTempPath(), "att-mz-" + Guid.NewGuid().ToString("N") + ".exe");
        File.WriteAllBytes(file, [(byte)'M', (byte)'Z', .. new byte[8192]]);
        try { Assert.True(ClaudeLocator.IsRunnable(file)); }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task ThePostinstallStepRepairsThePlaceholder()
    {
        var (root, exe) = PackageWithPlaceholder();
        try
        {
            Assert.NotNull(ClaudeRepair.PackageDir(exe));
            Assert.Null(await ClaudeRepair.RunPostinstallAsync(exe));
            Assert.True(ClaudeLocator.IsRunnable(exe));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task AFailedPostinstallStepIsReported()
    {
        var (root, exe) = PackageWithPlaceholder("process.stderr.write('platform package missing\\n');process.exit(1);");
        try
        {
            var error = await ClaudeRepair.RunPostinstallAsync(exe);
            Assert.Contains("platform package missing", error);
            Assert.False(ClaudeLocator.IsRunnable(exe));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task NpmUpdatesAllowTheClaudeInstallStepAndStopOnFailure()
    {
        var found = await UpdateCheck.FindAsync(new InstalledVersions(null, null, "2.0.0", true),
            url => Task.FromResult<string?>(url == UpdateCheck.ClaudeLatestUrl ? "{\"version\":\"2.1.0\"}" : null), new Dictionary<string, string>());
        var claude = Assert.Single(found);
        Assert.Contains("--allow-scripts=@anthropic-ai/claude-code", claude.Command);
        Assert.Equal(ClaudeRepair.NpmInstallCommand, claude.Command);
        var window = ClaudeRepair.WindowCommand(claude.Command);
        Assert.StartsWith(claude.Command + " || (", window);
        Assert.Contains("pause & exit /b 1", window);
    }

    [Fact]
    public void ABrokenInstallIsNamedInReadinessAndSignInMessages()
    {
        using var f = new CoordinatorFixture();
        for (var i = 0; i < 100 && f.C.Claude is null; i++) Thread.Sleep(50);
        f.C.ApplyClaudeDetection([new ClaudeInstall(@"C:\npm\node_modules\@anthropic-ai\claude-code\bin\claude.exe", "npm global", null, true, ClaudeLocator.PlaceholderProblem)]);
        Assert.Null(f.C.Claude);
        Assert.Equal("broken", f.C.ClaudeReadinessFor().State);
        Assert.Contains("Repair Claude Code", f.C.ClaudeMissingMessage);
        f.C.ApplyClaudeDetection([]);
        Assert.Equal("missing", f.C.ClaudeReadinessFor().State);
        Assert.Contains("was not found", f.C.ClaudeMissingMessage);
    }

    [Fact]
    public void UpdateResultsAreReportedAndTheRunningUpdateIsShown()
    {
        using var f = new CoordinatorFixture();
        f.C.SetUpdating("claude");
        Assert.Equal("claude", f.C.UpdatingComponent);
        f.C.ReportUpdate("Claude Code", false, "Claude Code cannot start after this update.");
        f.C.SetUpdating(null);
        Assert.Null(f.C.UpdatingComponent);
        var n = Assert.Single(f.C.Notices.Values, x => x.GroupKey == "update-Claude Code");
        Assert.Equal("failure", n.Kind);
        Assert.Equal("settings:components", n.Action);
    }
}
