using System.Text.Json;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Providers;
using AgentsToTabs.Core.Storage;
using Xunit;

namespace AgentsToTabs.Tests;

public class CodexDiscoveryTests
{
    [Theory]
    [InlineData("codex-cli 0.174.0", "0.174.0")]
    [InlineData("codex-cli 0.174.12\r\n", "0.174.12")]
    [InlineData("codex 1.2.3-beta", "1.2.3")]
    [InlineData("codex-cli", null)]
    [InlineData("", null)]
    public void VersionIsReadFromTheCliOutput(string output, string? expected) => Assert.Equal(expected, CodexLocator.ParseVersion(output));

    [Theory]
    [InlineData("0.174.0", "tested")]
    [InlineData("0.174.9", "tested")]
    [InlineData("0.173.9", "too-old")]
    [InlineData("0.175.0", "too-new")]
    [InlineData("1.0.0", "too-new")]
    [InlineData(null, "unknown")]
    public void OnlyTheTestedVersionRangeIsSupported(string? version, string support) => Assert.Equal(support, CodexLocator.Support(version));

    [Fact]
    public void DiscoveryFindsAChosenFileAndProbesOnlyRealPrograms()
    {
        using var dir = new TempDir();
        var fake = Path.Combine(dir.Path, "codex.exe");
        File.WriteAllText(fake, "not a program");
        var found = CodexLocator.FindAll(fake);
        Assert.Equal(new CodexInstall(fake, "Chosen in settings", null, null), found[0]);
        Assert.Equal(found.Count, found.Select(i => i.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.DoesNotContain(found, i => i.Path.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("Not a Windows program", CodexLocator.Probe(found[0]).Problem);
        Assert.Null(CodexLocator.Pick([CodexLocator.Probe(found[0])]));
        var chosen = new CodexInstall(fake, "Chosen in settings", "0.174.0", null);
        var other = new CodexInstall(@"C:\x\codex.exe", "Codex installer", "0.174.0", null);
        Assert.Same(chosen, CodexLocator.Pick([other, chosen]));
        Assert.Equal(other.Path, CodexLocator.Pick([other, chosen with { Problem = "broken" }])!.Path);
    }

    [Fact]
    public void TestRunsNeverLookForTheRealCodex()
    {
        using var f = new CoordinatorFixture();
        for (var i = 0; i < 500 && f.C.CodexReadinessFor().State == "checking"; i++) Thread.Sleep(10);
        Assert.Null(f.C.Codex);
        Assert.Equal("missing", f.C.CodexReadinessFor().State);
    }

    public static IEnumerable<object?[]> States() =>
    [
        [null, "missing", "Codex is not installed, or the app cannot find it. Install it from OpenAI, or choose codex.exe in Settings › Updates and tools, then press Recheck."],
        [new CodexInstall(@"C:\c\codex.exe", "PATH", "0.174.0", null), "ready", "Codex 0.174.0 is ready."],
        [new CodexInstall(@"C:\c\codex.exe", "PATH", "0.170.1", null), "incompatible", "Codex 0.170.1 is too old. Agents To Tabs is tested with 0.174.0 and later. Update Codex, then press Recheck."],
        [new CodexInstall(@"C:\c\codex.exe", "PATH", "0.180.0", null), "unsupported", "Codex 0.180.0 is newer than the versions Agents To Tabs is tested with (before 0.175.0). It is not supported yet."],
        [new CodexInstall(@"C:\c\codex.exe", "PATH", null, "Version check timed out"), "unverified", "Codex was found but could not be checked: Version check timed out. Press Recheck, or choose another copy."],
    ];

    [Theory]
    [MemberData(nameof(States))]
    public void ReadinessExplainsEachState(CodexInstall? install, string state, string message)
    {
        using var f = new CoordinatorFixture();
        f.C.ApplyCodexDetection(install is null ? [] : [install]);
        Assert.Equal(new Coordinator.Readiness(state, message), f.C.CodexReadinessFor());
        using var doc = JsonDocument.Parse(Json.Serialize(f.C.Snapshot()));
        Assert.Equal(state, doc.RootElement.GetProperty("codex").GetProperty("readiness").GetProperty("state").GetString());
        Assert.Equal(install?.Path, doc.RootElement.GetProperty("codex").TryGetProperty("path", out var path) ? path.GetString() : null);
    }

    [Fact]
    public void SetupFinishesWithAnyReadyProviderThatHasAnAccount()
    {
        using var f = new CoordinatorFixture((_, _) => new FakeTerminal());
        var c = f.C;
        for (var i = 0; i < 500 && c.ClaudeReadinessFor().State == "checking"; i++) Thread.Sleep(10);
        Assert.Equal("ready", c.ClaudeReadinessFor().State);
        Assert.Null(c.OnboardingProblem());
        c.ApplyClaudeDetection([]);
        var claudeMissing = c.ClaudeReadinessFor().Message;
        Assert.Equal(claudeMissing, c.OnboardingProblem());
        c.ApplyCodexDetection([new CodexInstall(@"C:\c\codex.exe", "PATH", "0.174.0", null)]);
        Assert.Equal(claudeMissing, c.OnboardingProblem());
        var claudeAccount = c.AddAccount(AccountKind.Subscription, "Claude").Id!;
        Assert.Equal(claudeMissing, c.OnboardingProblem());
        var codexAccount = c.AddAccount(AccountKind.Subscription, "Codex").Id!;
        c.GetAccount(codexAccount)!.Provider = ProviderId.Codex;
        Assert.Null(c.OnboardingProblem());
        c.ApplyCodexDetection([new CodexInstall(@"C:\c\codex.exe", "PATH", "0.180.0", null)]);
        Assert.Equal(claudeMissing, c.OnboardingProblem());
        Assert.NotNull(claudeAccount);
    }

    [Fact]
    public void TheChosenCodexIsAMachineSettingThatResetsKeep()
    {
        using var f = new CoordinatorFixture();
        f.C.UpdateSettings(s => { s.CodexPath = @"D:\Tools\codex.exe"; s.ClaudePath = @"D:\Tools\claude.exe"; });
        Assert.True(f.C.ResetGroup("Components").Ok);
        Assert.Equal(@"D:\Tools\codex.exe", f.C.Settings.CodexPath);
        f.C.ResetAllSettings();
        Assert.Equal(@"D:\Tools\codex.exe", f.C.Settings.CodexPath);
        Assert.Contains(nameof(AppSettings.CodexPath), Coordinator.MachineSettings);
        Assert.False(Coordinator.Editable(nameof(AppSettings.CodexPath)));
        Assert.DoesNotContain("codexPath", f.C.ExportSettingsJson());
        Assert.Equal("Reset Updates and tools to its defaults? Update checks turn on and skipped versions are shown again. The chosen Claude Code and Notepad++ stay, and so does the chosen Codex.",
            Coordinator.ResetGroupPrompt("Components"));
    }
}
