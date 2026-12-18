using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;
using Xunit;

namespace AgentsToTabs.Tests;

public sealed class WorktreeShipTests : IDisposable
{
    private readonly CoordinatorFixture f = new();
    private readonly TempDir remote = new();
    private Coordinator C => f.C;
    private readonly string repo;

    public WorktreeShipTests()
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

    [Fact]
    public void WorktreeCommitPushAndRemoveWorkOnARealRepository()
    {
        var top = GitOps.TopLevel(repo)!;
        var (path, branch) = GitOps.PlanWorktree(top, new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero));
        Assert.Equal(Path.Combine(f.ProjectA.Path, "repo-sessions"), Path.GetDirectoryName(path));
        Assert.StartsWith("ata/", branch);
        Assert.True(GitOps.AddWorktree(top, path, branch).Ok);
        Assert.True(GitOps.IsRepo(path));
        File.WriteAllText(Path.Combine(path, "new.txt"), "x");
        var st = GitOps.Status(path)!;
        Assert.Equal(branch, st.Branch);
        Assert.True(st.IsWorktree);
        Assert.Equal(["?? new.txt"], st.Files);
        Assert.Equal("origin", st.Remote);
        Assert.False(GitOps.RemoveWorktree(top, path).Ok);
        Assert.True(GitOps.Commit(path, "Add \"new\" file; echo $(whoami) & rem").Ok);
        Assert.Equal("Add \"new\" file; echo $(whoami) & rem", GitOps.Run(path, ["log", "-1", "--format=%s"]).Out.Trim());
        Assert.True(GitOps.Push(path, "origin", branch).Ok);
        Assert.True(GitOps.Run(remote.Path, ["show-ref", "--verify", "refs/heads/" + branch]).Ok);
        Assert.True(GitOps.RemoveWorktree(top, path).Ok);
        Assert.False(Directory.Exists(path));
        Assert.True(GitOps.Run(top, ["show-ref", "--verify", "refs/heads/" + branch]).Ok);
        Assert.Equal("main", GitOps.Status(repo)!.Branch);
    }

    [Fact]
    public void SecondSessionCanGetItsOwnCopyAndShipFromIt()
    {
        var account = C.AddAccount(AccountKind.Subscription, "Coder").Id!;
        Assert.Null(C.CopyOffer(account, repo));
        f.NewMission(account, repo);
        var top = C.CopyOffer(account, repo);
        Assert.Equal(Path.GetFullPath(repo), top);
        C.Settings.OfferOwnCopy = false;
        Assert.Null(C.CopyOffer(account, repo));
        C.Settings.OfferOwnCopy = true;
        Assert.Null(C.CopyOffer(account, f.ProjectB.Path));

        var (path, branch) = C.PlanCopy(top!);
        var r = C.NewSessionInCopy(account, top!, path, branch, Priority.Normal, PermissionMode.Project, "Copy", start: false);
        Assert.True(r.Ok, r.Message);
        var m = C.Missions[r.Id!];
        Assert.Equal(top, m.WorktreeOf);
        Assert.Equal(branch, m.WorktreeBranch);
        Assert.Equal(Path.GetFullPath(path).TrimEnd('\\'), Path.GetFullPath(C.Projects[m.ProjectId].Path).TrimEnd('\\'));
        Assert.Equal("main", GitOps.Status(repo)!.Branch);

        Assert.False(C.Ship(m.Id, "Nothing yet", false, false).Ok);
        File.WriteAllText(Path.Combine(path, "feature.txt"), "x");
        var preview = C.ShipPreview(m.Id);
        Assert.True(preview.Ok, preview.Message);
        Assert.Contains("feature.txt", System.Text.Json.JsonSerializer.Serialize(preview.Data));
        Assert.False(C.RemoveCopy(m.Id).Ok);
        Assert.False(C.Ship(m.Id, "  ", false, false).Ok);
        var shipped = C.Ship(m.Id, "Add feature", true, false);
        Assert.True(shipped.Ok, shipped.Message);
        Assert.Contains("Pushed to origin/" + branch, shipped.Message);
        Assert.True(GitOps.Run(remote.Path, ["show-ref", "--verify", "refs/heads/" + branch]).Ok);
        var removed = C.RemoveCopy(m.Id);
        Assert.True(removed.Ok, removed.Message);
        Assert.False(Directory.Exists(path));
    }

    [Fact]
    public void ShippingNeedsAGitFolderAndAnIdleSession()
    {
        var account = C.AddAccount(AccountKind.Subscription, "Plain").Id!;
        var plain = f.NewMission(account, f.ProjectB.Path);
        Assert.Contains("not a Git repository", C.ShipPreview(plain).Message);
        Assert.Contains("does not have its own copy", C.RemoveCopy(plain).Message);
    }
}
