using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;
using Xunit;

namespace AgentsToTabs.Tests;

public sealed class QaChaosCoverageTests : IDisposable
{
    private readonly CoordinatorFixture f = new();
    private readonly TempDir remote = new();
    private Coordinator C => f.C;
    private readonly string repo;
    private readonly string account;

    public QaChaosCoverageTests()
    {
        repo = Directory.CreateDirectory(Path.Combine(f.ProjectA.Path, "repo")).FullName;
        Git(repo, "init", "-q", "-b", "main");
        Git(repo, "config", "user.email", "test@example.invalid");
        Git(repo, "config", "user.name", "Test");
        Git(repo, "config", "commit.gpgsign", "false");
        File.WriteAllText(Path.Combine(repo, "readme.txt"), "hello\n");
        Git(repo, "add", "-A");
        Git(repo, "commit", "-q", "-m", "init");
        Git(remote.Path, "init", "-q", "--bare");
        Git(repo, "remote", "add", "origin", remote.Path);
        account = C.AddAccount(AccountKind.Subscription, "Chaos").Id!;
    }

    public void Dispose()
    {
        foreach (var d in new[] { f.ProjectA.Path, remote.Path })
            foreach (var file in Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
        remote.Dispose();
        f.Dispose();
    }

    private static void Git(string dir, params string[] args)
    {
        var r = GitOps.Run(dir, args);
        Assert.True(r.Ok, string.Join(" ", args) + ": " + r.Err);
    }

    private static string Committed(string dir) => GitOps.Run(dir, ["ls-tree", "-r", "--name-only", "HEAD"]).Out;

    [Fact]
    public void FailedPushKeepsTheCommitSaysSoAndARetryPushesIt()
    {
        var m = f.NewMission(account, repo);
        Git(repo, "remote", "set-url", "origin", Path.Combine(remote.Path, "unreachable.git"));
        File.WriteAllText(Path.Combine(repo, "feature.txt"), "x\n");
        var first = C.Ship(m, "Add feature", true, false);
        Assert.False(first.Ok);
        Assert.Contains("Committed 1 file(s) on main", first.Message);
        Assert.Contains("Push failed", first.Message);
        Assert.Contains("feature.txt", Committed(repo));
        Git(repo, "remote", "set-url", "origin", remote.Path);
        var retry = C.Ship(m, "Add feature", true, false);
        Assert.True(retry.Ok, retry.Message);
        Assert.DoesNotContain("Committed", retry.Message);
        Assert.Contains("Pushed to origin/main", retry.Message);
        Assert.True(GitOps.Run(remote.Path, ["show-ref", "--verify", "--quiet", "refs/heads/main"]).Ok);
    }

    [Fact]
    public void PushWithoutARemoteCommitsAndExplains()
    {
        var m = f.NewMission(account, repo);
        Git(repo, "remote", "remove", "origin");
        File.WriteAllText(Path.Combine(repo, "feature.txt"), "x\n");
        var r = C.Ship(m, "Add feature", true, false);
        Assert.False(r.Ok);
        Assert.Contains("Not pushed: this repository has no remote", r.Message);
        Assert.Contains("feature.txt", Committed(repo));
    }

    [Fact]
    public void StaleGitLockFromACrashBlocksTheCommitCleanlyUntilItIsGone()
    {
        var m = f.NewMission(account, repo);
        var lockFile = Path.Combine(repo, ".git", "index.lock");
        File.WriteAllText(lockFile, "");
        File.WriteAllText(Path.Combine(repo, "feature.txt"), "x\n");
        var blocked = C.Ship(m, "Add feature", false, false);
        Assert.False(blocked.Ok);
        Assert.StartsWith("Commit failed:", blocked.Message);
        Assert.DoesNotContain("feature.txt", Committed(repo));
        File.Delete(lockFile);
        var shipped = C.Ship(m, "Add feature", false, false);
        Assert.True(shipped.Ok, shipped.Message);
        Assert.Contains("feature.txt", Committed(repo));
    }

    [Fact]
    public void CopyFailsCleanlyWhenItsBranchAppearedMeanwhile()
    {
        f.NewMission(account, repo);
        var top = C.CopyOffer(account, repo)!;
        var (path, branch) = C.PlanCopy(top);
        Git(repo, "branch", branch);
        var missions = C.Missions.Count;
        var tabs = C.Workspace(account).Tabs.Count;
        var r = C.NewSessionInCopy(account, top, path, branch, Priority.Normal, PermissionMode.Project, "Copy", start: false);
        Assert.False(r.Ok);
        Assert.StartsWith("Could not create the separate copy:", r.Message);
        Assert.Equal(missions, C.Missions.Count);
        Assert.Equal(tabs, C.Workspace(account).Tabs.Count);
        Assert.False(Directory.Exists(path));
        Assert.Equal("main", GitOps.Status(repo)!.Branch);
    }

    [Fact]
    public void MissingGitReportsAProblemInsteadOfThrowing()
    {
        var r = GitOps.Run(repo, ["--version"], "git-not-installed-qa-check");
        Assert.False(r.Ok);
        Assert.Equal(-1, r.Code);
        Assert.Contains("could not start", r.Problem);
    }

    [Fact]
    public void ForecastIgnoresReadingsStampedAfterAClockChange()
    {
        var now = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        var reset = now.AddHours(3);
        Assert.Null(UsageForecast.RunsOutAt([new(now.AddMinutes(20), 40, reset), new(now.AddMinutes(50), 70, reset)], now));
        Assert.Equal(now.AddMinutes(60), UsageForecast.RunsOutAt([new(now.AddMinutes(-30), 40, reset), new(now.AddMinutes(10), 99, reset), new(now, 60, reset)], now));
    }
}
