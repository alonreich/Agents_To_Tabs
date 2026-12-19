using System.Text.Json.Nodes;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Providers;
using AgentsToTabs.Core.Providers.Codex;
using Xunit;

namespace AgentsToTabs.Tests;

public class CodexExternalTests
{
    private const string Id = "01a28f0a-d1c4-7792-b22d-20e8a49d4fa0";
    private const string Other = "01a28f0a-0000-7000-8000-000000000001";

    private static string Rollout(string home, string id, string cwd, string prompt, bool old = true)
    {
        var dir = Path.Combine(home, "sessions", "2026", "12", "19");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, $"rollout-2026-12-19T18-03-00-{id}.jsonl");
        var lines = new[]
        {
            new JsonObject { ["timestamp"] = "2026-12-19T16:03:00.679Z", ["type"] = "session_meta", ["payload"] = new JsonObject { ["id"] = id, ["cwd"] = cwd, ["timestamp"] = "2026-12-19T16:03:00.679Z", ["cli_version"] = "0.174.0" } },
            new JsonObject { ["type"] = "response_item", ["payload"] = new JsonObject { ["type"] = "message", ["role"] = "user", ["content"] = new JsonArray(new JsonObject { ["type"] = "input_text", ["text"] = "<environment_context>x</environment_context>" }) } },
            new JsonObject { ["type"] = "response_item", ["payload"] = new JsonObject { ["type"] = "message", ["role"] = "user", ["content"] = new JsonArray(new JsonObject { ["type"] = "input_text", ["text"] = prompt }) } },
        };
        File.WriteAllLines(path, lines.Select(l => l.ToJsonString()));
        if (old) File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddHours(-1));
        return path;
    }

    private static (CoordinatorFixture F, FakeCodex Fake, string Home) Rig()
    {
        var fake = new FakeCodex();
        var f = new CoordinatorFixture((runId, spec) => new CodexWorker(runId, fake.Create(spec.Exe, spec.Args, spec.Cwd, spec.Env), spec.Codex!), null, null, fake.Create);
        f.C.ApplyCodexDetection([new CodexInstall(@"C:\Tools\codex.exe", "Test", "0.174.0", null)]);
        fake.Reply = (m, _) => m is "thread/resume" or "thread/start" ? new JsonObject { ["thread"] = new JsonObject { ["id"] = Id } } : new JsonObject();
        return (f, fake, f.C.CodexUserHome);
    }

    [Fact]
    public void CodexChatsAreReadFromTheirFilesWithoutTheSetupText()
    {
        using var home = new TempDir();
        var path = Rollout(home.Path, Id, @"C:\work\app", "Fix the login bug");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(path)!, "notes.jsonl"), "{}");
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(path)!, $"rollout-x-{Other}.jsonl"), new JsonObject { ["type"] = "session_meta", ["payload"] = new JsonObject { ["id"] = Id, ["cwd"] = "C:\\x" } }.ToJsonString());
        var s = Assert.Single(CodexSessionFiles.Discover(home.Path));
        Assert.Equal((Id, @"C:\work\app", "Fix the login bug", "0.174.0"), (s.SessionId, s.Cwd, s.FirstPrompt, s.Version));
        Assert.False(s.PossiblyActive);
        Assert.Equal([path], CodexSessionFiles.FilesFor(home.Path, Id));
        Assert.Empty(CodexSessionFiles.FilesFor(home.Path, "../../x"));
    }

    [Fact]
    public void CodexChatsAppearInSessionsOnlyForCodexAccounts()
    {
        var (f, _, home) = Rig();
        using var __ = f;
        Rollout(home, Id, f.ProjectA.Path, "Fix the login bug");
        var claude = f.C.AddAccount(AccountKind.Subscription, "Claude").Id!;
        Assert.DoesNotContain(f.C.Search(claude, "", "all", out _), r => r.Id == Id);
        var codex = f.C.AddAccount(AccountKind.Subscription, "Codex", null, ProviderId.Codex).Id!;
        var row = Assert.Single(f.C.Search(claude, "login", "all", out _), r => r.Id == Id);
        Assert.Equal(("external", codex, "Started in Codex", true), (row.Kind, row.AccountId, row.State, row.CanResume));
        Assert.Equal("Codex chat · continues as a copy in this account", row.Note);
        Assert.Equal($"This chat was started in Codex. Open it with a Codex account.", f.C.ResumeExternal(claude, Id).Message);
    }

    [Fact]
    public void ContinuingCopiesTheChatIntoTheAccountAndLeavesTheOriginal()
    {
        var (f, fake, home) = Rig();
        using var __ = f;
        var original = Rollout(home, Id, f.ProjectA.Path, "Fix the login bug");
        var before = File.ReadAllBytes(original);
        var codex = f.C.AddAccount(AccountKind.Subscription, "Codex", null, ProviderId.Codex).Id!;
        f.C.Search(codex, "", "all", out _);
        var r = f.C.ResumeExternal(codex, Id);
        Assert.True(r.Ok, r.Message);
        Assert.Equal("Continues a copy of the Codex chat in this account. The original in Codex is not changed.", r.Message);
        var accountHome = f.C.GetAccount(codex)!.ConfigDir!;
        var copy = Assert.Single(CodexSessionFiles.FilesFor(accountHome, Id));
        Assert.Equal(Path.GetRelativePath(home, original), Path.GetRelativePath(accountHome, copy));
        Assert.Equal(before, File.ReadAllBytes(original));
        var m = f.C.Missions[r.Id!];
        Assert.Equal((ProviderId.Codex, Id, true), (m.Provider, m.ConversationId, m.Started));
        Assert.True(fake.WaitFor(() => fake.Methods().Contains("thread/resume")));
        Assert.Equal(Id, fake.Requests.Last(q => q.Method == "thread/resume").Params.GetProperty("threadId").GetString());
        Assert.Equal("This chat is already open in Agents To Tabs.", f.C.ResumeExternal(codex, Id).Message);
        Assert.DoesNotContain(f.C.Search(codex, "", "all", out _), x => x.Kind == "external" && x.Id == Id);
    }

    [Fact]
    public async Task DeletingAContinuedChatRemovesItEverywhereAfterTheUndoWindow()
    {
        var (f, _, home) = Rig();
        using var __ = f;
        var original = Rollout(home, Id, f.ProjectA.Path, "Fix the login bug");
        var keep = Rollout(home, Other, f.ProjectA.Path, "Another chat");
        var codex = f.C.AddAccount(AccountKind.Subscription, "Codex", null, ProviderId.Codex).Id!;
        f.C.Search(codex, "", "all", out _);
        var mission = f.C.ResumeExternal(codex, Id).Id!;
        var copy = Assert.Single(CodexSessionFiles.FilesFor(f.C.GetAccount(codex)!.ConfigDir!, Id));
        await f.C.RunFor(mission)!.Worker!.ShutdownAsync(TimeSpan.FromSeconds(1));
        Assert.True(SpinWait.SpinUntil(() => f.C.RunFor(mission) is null, 5000));
        var undo = f.C.DeleteSession("mission", mission);
        Assert.True(undo.Ok, undo.Message);
        Assert.True(f.C.UndoSessionDelete(undo.Id!).Ok);
        Assert.True(File.Exists(original) && File.Exists(copy));
        var token = f.C.DeleteSession("mission", mission).Id!;
        f.C.CommitSessionDelete(token);
        Assert.False(File.Exists(original));
        Assert.False(File.Exists(copy));
        Assert.True(File.Exists(keep));
        Assert.False(f.C.Missions.ContainsKey(mission));
    }

    [Fact]
    public void DeletingAnUnopenedCodexChatRemovesOnlyItsFile()
    {
        var (f, _, home) = Rig();
        using var __ = f;
        var target = Rollout(home, Id, f.ProjectA.Path, "Fix the login bug");
        var keep = Rollout(home, Other, f.ProjectA.Path, "Another chat");
        var busy = Rollout(home, "01a28f0a-0000-7000-8000-000000000002", f.ProjectA.Path, "Busy", old: false);
        var codex = f.C.AddAccount(AccountKind.Subscription, "Codex", null, ProviderId.Codex).Id!;
        f.C.Search(codex, "", "all", out _);
        Assert.Equal("This chat may be open in Codex. Close it there first.", f.C.DeleteSession("external", "01a28f0a-0000-7000-8000-000000000002").Message);
        var token = f.C.DeleteSession("external", Id).Id!;
        Assert.DoesNotContain(f.C.Search(codex, "", "all", out _), r => r.Id == Id);
        f.C.CommitSessionDelete(token);
        Assert.False(File.Exists(target));
        Assert.True(File.Exists(keep) && File.Exists(busy));
    }

    [Fact]
    public void CopyAndDeleteStayInsideTheirFolders()
    {
        using var a = new TempDir();
        using var b = new TempDir();
        using var outside = new TempDir();
        var stray = Path.Combine(outside.Path, $"rollout-x-{Id}.jsonl");
        File.WriteAllText(stray, "{}");
        Assert.Throws<InvalidOperationException>(() => CodexSessionFiles.CopyInto(stray, a.Path, b.Path));
        Assert.Equal(0, CodexSessionFiles.Delete(a.Path, Id).Removed);
        Assert.Equal(0, CodexSessionFiles.Delete(a.Path, "*").Removed);
        Assert.True(File.Exists(stray));
        Assert.Null(CodexSessionFiles.IdOf("rollout-nothing.jsonl"));
    }
}
