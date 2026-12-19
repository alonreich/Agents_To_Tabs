using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.History;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;
using Xunit;

namespace AgentsToTabs.Tests;

public sealed class ArchitectureAuditFixTests
{
    [Theory]
    [InlineData("https://claude.com/download", true)]
    [InlineData("https://docs.anthropic.com/en/docs", true)]
    [InlineData("https://nodejs.org/", true)]
    [InlineData("https://learn.microsoft.com/windows", true)]
    [InlineData("https://evilclaude.com/", false)]
    [InlineData("https://xanthropic.com/", false)]
    [InlineData("https://claude.com.evil.example/", false)]
    [InlineData("http://claude.com/", false)]
    [InlineData("https://user@claude.com/", false)]
    [InlineData("https://claude.com:8443/", false)]
    [InlineData("file:///C:/Windows/notepad.exe", false)]
    [InlineData("not a url", false)]
    public void ExternalLinksAllowOnlyExactDomainsAndSubdomains(string url, bool allowed) =>
        Assert.Equal(allowed, ExternalLinks.Allowed(url) is not null);

    [Fact]
    public void StableReadRefusesFilesOverTheLimitAndStableHashMatchesBlobHash()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "big.bin");
        var bytes = RandomNumberGenerator.GetBytes(300_000);
        File.WriteAllBytes(file, bytes);
        Assert.Null(ChangeCapture.StableRead(file, 1000));
        Assert.Equal(bytes.Length, ChangeCapture.StableRead(file, bytes.Length)!.Length);
        Assert.Equal(BlobStore.Hash(bytes), ChangeCapture.StableHash(file));
        Assert.Null(ChangeCapture.StableHash(Path.Combine(dir.Path, "missing.bin")));
    }

    [Fact]
    public void CheckpointRefusesAFileOverTheHistoryLimitAndSavesNothing()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        File.WriteAllText(Path.Combine(f.ProjectA.Path, "small.txt"), "ok\n");
        File.WriteAllBytes(Path.Combine(f.ProjectA.Path, "huge.log"), new byte[f.C.Settings.MaxCaptureFileBytes + 1]);
        var cp = f.C.CreateCheckpoint(m, "big", ["small.txt", "huge.log"]);
        Assert.False(cp.Ok);
        Assert.Contains("huge.log", cp.Message);
        Assert.Empty(f.C.ListCheckpoints(m));
        Assert.True(f.C.CreateCheckpoint(m, "small", ["small.txt"]).Ok);
    }

    [Fact]
    public void CheckpointReadsFilesWithoutHoldingTheCoordinatorLock()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var file = Path.Combine(f.ProjectA.Path, "locked.txt");
        File.WriteAllText(file, "busy\n");
        using var hold = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var create = Task.Run(() => f.C.CreateCheckpoint(m, "locked", ["locked.txt"]));
        Thread.Sleep(150);
        Assert.False(create.IsCompleted);
        var sw = Stopwatch.StartNew();
        Assert.NotNull(f.C.GetMission(m));
        Assert.True(sw.ElapsedMilliseconds < 400, $"The coordinator lock was held for {sw.ElapsedMilliseconds} ms during file reads.");
        Assert.False(create.Result.Ok);
    }

    [Fact]
    public async Task PostToolUseHashesTheWrittenFileWithoutHoldingTheCoordinatorLock()
    {
        using var f = new CoordinatorFixture((_, _) => new FakeTerminal());
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var start = f.C.StartRun(m, false);
        Assert.True(start.Ok, start.Message);
        var run = f.C.Runs[start.Id!];
        await f.C.HookForTests(run.RunId, new { hook_event_name = "SessionStart", session_id = f.C.GetMission(m)!.ConversationId, source = "startup", cwd = f.ProjectA.Path });
        var file = Path.Combine(f.ProjectA.Path, "written.txt");
        File.WriteAllText(file, "new\n");
        Task<AgentsToTabs.Core.Ipc.HookResponse> post;
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            post = Task.Run(() => f.C.HookForTests(run.RunId, new
            {
                hook_event_name = "PostToolUse", tool_name = "Write", tool_use_id = "t1",
                tool_input = new { file_path = file, content = "new\n" },
            }));
            Thread.Sleep(150);
            Assert.False(post.IsCompleted);
            var sw = Stopwatch.StartNew();
            Assert.NotNull(f.C.GetMission(m));
            Assert.True(sw.ElapsedMilliseconds < 400, $"The coordinator lock was held for {sw.ElapsedMilliseconds} ms while hashing.");
        }
        await post;
        Assert.Contains("written.txt", f.C.GetMission(m)!.KnownFiles);
    }

    [Fact]
    public void HookEndsAHangingChainedStatusLineWithinItsTimeout()
    {
        var exe = HookExe();
        Assert.True(File.Exists(exe), "agentstotabs-hook.exe was not built near " + AppContext.BaseDirectory);
        var psi = new ProcessStartInfo(exe) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("statusline");
        psi.Environment["AGENTSTOTABS_PIPE"] = "agentstotabs-audit-missing-" + Guid.NewGuid().ToString("N");
        psi.Environment["AGENTSTOTABS_RUN"] = "run-audit";
        psi.Environment["AGENTSTOTABS_NONCE"] = "nonce-audit";
        psi.Environment["AGENTSTOTABS_CHAIN_STATUSLINE"] = "sleep 60";
        var sw = Stopwatch.StartNew();
        using var p = Process.Start(psi)!;
        p.StandardInput.Write(JsonSerializer.Serialize(new { session_id = "s" }));
        p.StandardInput.Close();
        var output = p.StandardOutput.ReadToEndAsync();
        var exited = p.WaitForExit(20_000);
        if (!exited) p.Kill(entireProcessTree: true);
        Assert.True(exited, "The hook did not exit while the chained status line hung.");
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(15), $"The hook took {sw.Elapsed.TotalSeconds:0.0} s.");
        Assert.Equal("Agents To Tabs", output.Result);
    }

    [Theory]
    [InlineData("history")]
    [InlineData("finder.search")]
    [InlineData("diff")]
    [InlineData("fileVersions")]
    [InlineData("sessionChanges")]
    [InlineData("restorePreview")]
    [InlineData("restoreApply")]
    [InlineData("restore.recover")]
    [InlineData("restoreSets")]
    [InlineData("checkpoint.create")]
    [InlineData("checkpoint.list")]
    [InlineData("checkpoint.preview")]
    [InlineData("checkpoint.apply")]
    [InlineData("restoreSet.preview")]
    public void BridgeRunsDiskHeavyRequestsOffTheUiThread(string request)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AgentsToTabs.sln"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var bridge = File.ReadAllText(Path.Combine(dir!.FullName, "src", "AgentsToTabs.App", "Bridge.cs"));
        var at = bridge.IndexOf($"case \"{request}\":", StringComparison.Ordinal);
        Assert.True(at >= 0, request + " is not handled by the bridge.");
        var next = bridge.IndexOf("case \"", at + 6, StringComparison.Ordinal);
        Assert.Contains("await Task.Run(", bridge[at..(next < 0 ? bridge.Length : next)]);
    }

    [Fact]
    public void BridgeRunsRestoreSetApplyOffTheUiThread()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AgentsToTabs.sln"))) dir = dir.Parent;
        var bridge = File.ReadAllText(Path.Combine(dir!.FullName, "src", "AgentsToTabs.App", "Bridge.cs"));
        Assert.Contains("await Task.Run(() => _c.ApplyRestoreSet(", bridge);
    }

    private static string HookExe()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        var here = Path.Combine(dir.FullName, "agentstotabs-hook.exe");
        if (File.Exists(here)) return here;
        return dir.Parent?.EnumerateFiles("agentstotabs-hook.exe", SearchOption.AllDirectories).FirstOrDefault()?.FullName ?? here;
    }
}
