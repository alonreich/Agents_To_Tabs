using System.Diagnostics;
using System.Text.Json;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;
using Xunit;

namespace AgentsToTabs.Tests;

public sealed class QaDefectRegressionTests : IDisposable
{
    private readonly CoordinatorFixture f = new((_, _) => new FakeTerminal());
    private readonly TempDir remote = new();
    private Coordinator C => f.C;
    private readonly string repo;
    private readonly string account;

    public QaDefectRegressionTests()
    {
        repo = Directory.CreateDirectory(Path.Combine(f.ProjectA.Path, "repo")).FullName;
        Git(repo, "init", "-q", "-b", "main");
        Git(repo, "config", "user.email", "test@example.invalid");
        Git(repo, "config", "user.name", "Test");
        Git(repo, "config", "commit.gpgsign", "false");
        Directory.CreateDirectory(Path.Combine(repo, "app"));
        File.WriteAllText(Path.Combine(repo, "readme.txt"), "hello\n");
        File.WriteAllText(Path.Combine(repo, "app", "main.txt"), "app\n");
        Git(repo, "add", "-A");
        Git(repo, "commit", "-q", "-m", "init");
        Git(remote.Path, "init", "-q", "--bare");
        Git(repo, "remote", "add", "origin", remote.Path);
        account = C.AddAccount(AccountKind.Subscription, "Qa").Id!;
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

    private static string Same(string path) => Path.GetFullPath(path).TrimEnd('\\').ToLowerInvariant();

    private string View(string accountId) => C.Workspace(accountId).Tabs.Last().ViewId;

    [Fact]
    public void CommitAndShareCommitsOnlyTheFilesTheUserReviewed()
    {
        var m = f.NewMission(account, repo);
        File.WriteAllText(Path.Combine(repo, "feature.txt"), "reviewed\n");
        var preview = C.ShipPreview(m);
        Assert.True(preview.Ok, preview.Message);
        var listed = JsonSerializer.Serialize(preview.Data);
        Assert.Contains("feature.txt", listed);
        Assert.DoesNotContain("unseen.txt", listed);
        File.WriteAllText(Path.Combine(repo, "unseen.txt"), "written after the review\n");
        C.Ship(m, "Add feature", false, false);
        Assert.DoesNotContain("unseen.txt", Committed(repo));
    }

    [Fact]
    public void CommitAndShareWaitsWhileAnotherSessionInTheSameFolderIsWorking()
    {
        C.DetectClaude();
        var shipper = f.NewMission(account, repo);
        var worker = f.NewMission(account, repo);
        var run = C.StartRun(worker, resume: false);
        Assert.True(run.Ok, run.Message);
        C.Runs[run.Id!].State = RunState.Busy;
        File.WriteAllText(Path.Combine(repo, "half-written.txt"), "the other session is still writing\n");
        var shipped = C.Ship(shipper, "Commit while the other session works", false, false);
        Assert.False(shipped.Ok, shipped.Message);
        Assert.DoesNotContain("half-written.txt", Committed(repo));
    }

    [Fact]
    public void SeparateCopyForASubfolderSessionOpensTheSameSubfolder()
    {
        var sub = Path.Combine(repo, "app");
        f.NewMission(account, sub);
        var top = C.CopyOffer(account, sub);
        Assert.Equal(Same(repo), Same(top!));
        var (path, branch) = C.PlanCopy(top!);
        var r = C.NewSessionInCopy(account, top!, path, branch, Priority.Normal, PermissionMode.Project, "Copy", start: false, folder: sub);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(Same(Path.Combine(path, "app")), Same(C.Projects[C.Missions[r.Id!].ProjectId].Path));
    }

    [Fact]
    public void RemovingACopyClosesItsTabAndDropsTheCopyBadge()
    {
        f.NewMission(account, repo);
        var top = C.CopyOffer(account, repo)!;
        var (path, branch) = C.PlanCopy(top);
        var r = C.NewSessionInCopy(account, top, path, branch, Priority.Normal, PermissionMode.Project, "Copy", start: false);
        Assert.True(r.Ok, r.Message);
        var removed = C.RemoveCopy(r.Id!);
        Assert.True(removed.Ok, removed.Message);
        Assert.False(Directory.Exists(path));
        Assert.DoesNotContain(C.Workspace(account).Tabs, t => t.MissionId == r.Id);
        Assert.Null(C.Missions.TryGetValue(r.Id!, out var m) ? m.WorktreeOf : null);
    }

    [Fact]
    public void RunOutForecastDropsReadingsFromThePreviousSignIn()
    {
        f.SignInProfile(account, "org-qa:first-user");
        var start = f.Clock;
        var reset = start.AddHours(3);
        C.RecordUsage(new UsageObservation { AccountId = account, ObservedAt = start, FiveHourPct = 40, FiveHourReset = reset });
        f.Clock = start.AddMinutes(30);
        C.RecordUsage(new UsageObservation { AccountId = account, ObservedAt = f.Clock, FiveHourPct = 60, FiveHourReset = reset });
        lock (C.GateForTests) Assert.NotNull(C.ForecastLocked(account).five);
        f.Clock = f.Clock.AddMinutes(1);
        f.SignInProfile(account, "org-qa:second-user");
        Assert.NotNull(C.Accounts[account].IdentityChangedAt);
        lock (C.GateForTests) Assert.Null(C.ForecastLocked(account).five);
    }

    [Fact]
    public void ForgettingLearnedSentencesAlsoForgetsRemovedAccounts()
    {
        C.DetectClaude();
        var gone = C.AddAccount(AccountKind.Subscription, "Gone").Id!;
        Assert.True(C.SwitchAccount(gone).Ok);
        var mission = f.NewMission(gone, f.ProjectB.Path);
        var view = View(gone);
        Assert.True(C.Submit(view, 0, "Please review the failing tests carefully.", null).Ok);
        Assert.True(C.Submit(view, 0, "Please review the failing tests carefully.", null).Ok);
        Assert.NotNull(C.Db.Get<string[]>("phrases", gone));
        var released = C.ReleaseProject(C.Missions[mission].ProjectId, gone);
        Assert.True(released.Ok, released.Message);
        Assert.True(C.SwitchAccount(account).Ok);
        var removed = C.RemoveAccount(gone, removeCredentials: true);
        Assert.True(removed.Ok, removed.Message);
        Assert.True(C.ForgetPhrases().Ok);
        Assert.Null(C.Db.Get<string[]>("phrases", gone));
    }

    [Fact]
    public void PhraseLearningContinuesAfterTheBookFillsWithRepeatedSentences()
    {
        var book = new PhraseBook();
        for (var round = 0; round < 2; round++)
            for (var i = 0; i < PhraseBook.MaxEntries; i++) book.Learn($"Check the build log number {i} please.", round * PhraseBook.MaxEntries + i);
        Assert.Equal(PhraseBook.MaxEntries, book.Repeated.Count());
        const string fresh = "Deploy the staging build after lunch.";
        book.Learn(fresh, 10_000);
        book.Learn(fresh, 10_001);
        Assert.Contains(book.Repeated, e => e.Text == fresh);
    }

    [Fact]
    public void ImageOnlyMessagesDoNotTeachTheirPlaceholderSentence()
    {
        C.DetectClaude();
        var m = f.NewMission(account, f.ProjectB.Path);
        var view = View(account);
        for (var i = 0; i < 2; i++)
        {
            var image = C.AddAttachment(m, "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jR5kAAAAASUVORK5CYII=");
            Assert.True(image.Ok, image.Message);
            var sent = C.Submit(view, 0, "", null, attachments: [image.Id!]);
            Assert.True(sent.Ok, sent.Message);
        }
        var learned = JsonSerializer.Serialize(C.Phrases().Data);
        Assert.DoesNotContain("Here is an image.", learned);
    }

    [Fact]
    public void HookHoldsAnOversizedToolCallWhenTheWorkspaceCannotAnswer()
    {
        var exe = HookExe();
        Assert.True(File.Exists(exe), "agentstotabs-hook.exe was not built near " + AppContext.BaseDirectory);
        Assert.Equal(2, RunHook(exe, 1_000));
        Assert.Equal(2, RunHook(exe, 4_000_000));
    }

    private static string HookExe()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        var here = Path.Combine(dir.FullName, "agentstotabs-hook.exe");
        if (File.Exists(here)) return here;
        return dir.Parent?.EnumerateFiles("agentstotabs-hook.exe", SearchOption.AllDirectories).FirstOrDefault()?.FullName ?? here;
    }

    private static int RunHook(string exe, int contentChars)
    {
        var payload = JsonSerializer.Serialize(new
        {
            hook_event_name = "PreToolUse", tool_name = "Write",
            tool_input = new { file_path = @"C:\outside-the-project\notes.txt", content = new string('a', contentChars) },
        });
        var psi = new ProcessStartInfo(exe) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.Environment["AGENTSTOTABS_PIPE"] = "agentstotabs-qa-missing-" + Guid.NewGuid().ToString("N");
        psi.Environment["AGENTSTOTABS_RUN"] = "run-qa";
        psi.Environment["AGENTSTOTABS_NONCE"] = "nonce-qa";
        psi.Environment["AGENTSTOTABS_FAILCLOSED"] = "1";
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        try { p.StandardInput.Write(payload); p.StandardInput.Close(); } catch (IOException) { }
        Assert.True(p.WaitForExit(30_000), "The hook did not finish.");
        _ = o.Result + e.Result;
        return p.ExitCode;
    }
}
