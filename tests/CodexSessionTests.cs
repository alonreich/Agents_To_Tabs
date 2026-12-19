using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Providers;
using AgentsToTabs.Core.Providers.Codex;
using AgentsToTabs.Core.Terminal;
using Xunit;

namespace AgentsToTabs.Tests;

public class CodexSessionTests
{
    private sealed class Rig : IDisposable
    {
        public readonly FakeCodex Fake = new();
        public readonly CoordinatorFixture F;
        public Coordinator C => F.C;
        public string Account = "";
        public CodexWorker? Worker;
        public CodexConnection? Session;
        public AgentsToTabs.Core.Claude.LaunchSpec? Spec;
        public string ThreadId = "thr-1";

        public Rig()
        {
            F = new CoordinatorFixture((runId, spec) =>
            {
                Spec = spec;
                Session = Fake.Create(spec.Exe, spec.Args, spec.Cwd, spec.Env);
                Worker = new CodexWorker(runId, Session, spec.Codex!);
                return Worker;
            });
            C.ApplyCodexDetection([new CodexInstall(@"C:\Tools\codex.exe", "Test", "0.174.0", null)]);
            Account = C.AddAccount(AccountKind.Subscription, "Codex", null, ProviderId.Codex).Id!;
            Fake.Reply = (m, p) => m switch
            {
                "thread/start" or "thread/resume" or "thread/fork" => JsonNode.Parse($$"""{"thread":{"id":"{{ThreadId}}"},"model":"gpt-test","cwd":"{{F.ProjectA.Path.Replace("\\", "\\\\")}}"}"""),
                "turn/start" => JsonNode.Parse("""{"turn":{"id":"turn-1","items":[],"status":"inProgress"}}"""),
                "model/list" => JsonNode.Parse("""{"data":[{"id":"gpt-test","model":"gpt-test","displayName":"GPT Test","description":"d","hidden":false,"isDefault":true,"defaultReasoningEffort":"medium","supportedReasoningEfforts":[]}]}"""),
                _ => new JsonObject(),
            };
        }

        public string Start(PermissionMode mode = PermissionMode.Project)
        {
            var r = C.NewSession(Account, F.ProjectA.Path, Priority.Normal, mode, "Codex work");
            Assert.True(r.Ok, r.Message);
            Assert.True(Fake.WaitFor(() => C.RunFor(r.Id!)?.State == RunState.Ready), string.Join(",", Fake.Methods()) + " " + Text());
            return r.Id!;
        }

        public CodexConnection Conn => Session!;

        public string Text() => Worker is null ? "" : Encoding.UTF8.GetString(Worker.Snapshot().Data);

        public List<JsonElement> Lines() => Text().Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => JsonDocument.Parse(l).RootElement.Clone()).ToList();

        public JsonElement Params(string method) => Fake.Requests.Last(q => q.Method == method).Params;

        public JsonElement? Answer(int id) =>
            Fake.Responses.Where(r => r.TryGetProperty("id", out var i) && i.ValueKind == JsonValueKind.Number && i.GetInt32() == id).Select(r => (JsonElement?)r).LastOrDefault();

        public void Dispose() => F.Dispose();
    }

    [Fact]
    public void ACodexSessionOpensAThreadInTheProjectAndAdoptsItsId()
    {
        using var rig = new Rig();
        var mission = rig.Start();
        Assert.Equal(["app-server", "--strict-config", "-c", "cli_auth_credentials_store=\"file\""], rig.Spec!.Args);
        Assert.Equal(rig.C.GetAccount(rig.Account)!.ConfigDir, rig.Spec.Env["CODEX_HOME"]);
        var methods = rig.Fake.Methods();
        Assert.True(methods.IndexOf("initialize") < methods.IndexOf("thread/start") && methods.Contains("initialized"), string.Join(",", methods));
        var start = rig.Params("thread/start");
        Assert.Equal(("untrusted", "read-only", rig.F.ProjectA.Path), (start.GetProperty("approvalPolicy").GetString(), start.GetProperty("sandbox").GetString(), start.GetProperty("cwd").GetString()));
        Assert.Equal("thr-1", rig.C.Missions[mission].ConversationId);
        var run = rig.C.RunFor(mission)!;
        Assert.Same(AgentProviders.Codex, run.Provider);
        Assert.True(run.IdentityVerified);
        Assert.True(rig.Fake.WaitFor(() => rig.Lines().Any(l => l.GetProperty("type").GetString() == "app_init")));
        Assert.Equal("gpt-test", run.Model);
        var init = rig.Lines().First(l => l.GetProperty("type").GetString() == "system");
        Assert.Equal(("thr-1", "codex"), (init.GetProperty("session_id").GetString(), init.GetProperty("agent").GetString()));
        Assert.Equal("GPT Test", rig.Lines().First(l => l.GetProperty("type").GetString() == "app_init").GetProperty("data").GetProperty("models")[0].GetProperty("displayName").GetString());
    }

    [Fact]
    public void PromptsBecomeTurnsAndTheTurnEndFinishesTheQueueItem()
    {
        using var rig = new Rig();
        var mission = rig.Start();
        var view = rig.C.Workspace(rig.Account).Tabs.Single().ViewId;
        Assert.True(rig.C.Submit(view, rig.C.RunFor(mission)!.Lease.Generation, "List the files please.", null).Ok);
        rig.C.TickForTests();
        Assert.True(rig.Fake.WaitFor(() => rig.Fake.Methods().Contains("turn/start")));
        var turn = rig.Params("turn/start");
        Assert.Equal("thr-1", turn.GetProperty("threadId").GetString());
        Assert.Equal("List the files please.", turn.GetProperty("input").EnumerateArray().Last().GetProperty("text").GetString());
        Assert.True(rig.Fake.WaitFor(() => rig.C.RunFor(mission)!.State == RunState.Busy));
        Assert.Equal("Processing", rig.C.Queue.Values.Single(q => q.MissionId == mission).State.ToString());
        FakeCodex.Push(rig.Conn, "item/agentMessage/delta", JsonNode.Parse("""{"itemId":"m1","delta":"Here ","threadId":"thr-1","turnId":"turn-1"}""")!);
        FakeCodex.Push(rig.Conn, "item/completed", JsonNode.Parse("""{"item":{"type":"agentMessage","id":"m1","text":"Here are the files."},"threadId":"thr-1","turnId":"turn-1","completedAtMs":1}""")!);
        FakeCodex.Push(rig.Conn, "turn/completed", JsonNode.Parse("""{"threadId":"thr-1","turn":{"id":"turn-1","items":[],"status":"completed","durationMs":1200}}""")!);
        Assert.True(rig.Fake.WaitFor(() => rig.C.Queue.Values.Single(q => q.MissionId == mission).State == QueueState.Finished));
        Assert.True(rig.Fake.WaitFor(() => rig.C.RunFor(mission)!.State == RunState.Ready));
        var lines = rig.Lines();
        Assert.Contains(lines, l => l.GetProperty("type").GetString() == "assistant" && l.GetProperty("message").GetProperty("content")[0].GetProperty("text").GetString() == "Here are the files.");
        Assert.Contains(lines, l => l.GetProperty("type").GetString() == "result" && l.GetProperty("subtype").GetString() == "success");
        Assert.Contains(lines, l => l.GetProperty("type").GetString() == "user" && l.GetProperty("message").GetProperty("content")[0].GetProperty("text").GetString() == "List the files please.");
    }

    [Fact]
    public void FileChangesInsideTheProjectAreApprovedByTheAppAndRecorded()
    {
        using var rig = new Rig();
        var mission = rig.Start();
        var file = Path.Combine(rig.F.ProjectA.Path, "notes.txt");
        var change = new JsonObject { ["type"] = "fileChange", ["id"] = "fc1", ["status"] = "inProgress", ["changes"] = new JsonArray(new JsonObject { ["path"] = file, ["kind"] = new JsonObject { ["type"] = "add" }, ["diff"] = "+hello" }) };
        FakeCodex.Push(rig.Conn, "item/started", new JsonObject { ["item"] = change.DeepClone(), ["threadId"] = "thr-1", ["turnId"] = "t" });
        FakeCodex.Ask(rig.Conn, 501, "item/fileChange/requestApproval", JsonNode.Parse("""{"itemId":"fc1","threadId":"thr-1","turnId":"t","startedAtMs":1}""")!);
        Assert.True(rig.Fake.WaitFor(() => rig.Answer(501) is not null));
        Assert.Equal("accept", rig.Answer(501)!.Value.GetProperty("result").GetProperty("decision").GetString());
        File.WriteAllText(file, "hello");
        change["status"] = "completed";
        FakeCodex.Push(rig.Conn, "item/completed", new JsonObject { ["item"] = change, ["threadId"] = "thr-1", ["turnId"] = "t", ["completedAtMs"] = 2 });
        Assert.True(rig.Fake.WaitFor(() => rig.C.Missions[mission].KnownFiles.Contains("notes.txt")));
        Assert.True(rig.C.RunFor(mission)!.ProtectionVerified);
    }

    [Fact]
    public void WritesOutsideTheProjectAreDeclinedAndNeverReachTheUser()
    {
        using var rig = new Rig();
        var mission = rig.Start();
        var outside = @"C:\Windows\System32\drivers\etc\hosts";
        FakeCodex.Push(rig.Conn, "item/started", JsonNode.Parse($$"""{"item":{"type":"fileChange","id":"fc2","status":"inProgress","changes":[{"path":"{{outside.Replace("\\", "\\\\")}}","kind":{"type":"update","move_path":null},"diff":"-a\n+b"}]},"threadId":"thr-1","turnId":"t"}""")!);
        FakeCodex.Ask(rig.Conn, 502, "item/fileChange/requestApproval", JsonNode.Parse("""{"itemId":"fc2","threadId":"thr-1","turnId":"t","startedAtMs":1}""")!);
        Assert.True(rig.Fake.WaitFor(() => rig.Answer(502) is not null));
        Assert.Equal("decline", rig.Answer(502)!.Value.GetProperty("result").GetProperty("decision").GetString());
        Assert.Null(rig.C.RunFor(mission)!.PendingAsk);
        Assert.Contains(rig.Lines(), l => l.GetProperty("type").GetString() == "app_note" && l.GetProperty("kind").GetString() == "denied");
        FakeCodex.Ask(rig.Conn, 503, "item/fileChange/requestApproval", JsonNode.Parse("""{"itemId":"unknown","threadId":"thr-1","turnId":"t","startedAtMs":1}""")!);
        Assert.True(rig.Fake.WaitFor(() => rig.C.RunFor(mission)!.PendingAsk is not null));
        Assert.Null(rig.Answer(503));
    }

    [Fact]
    public void RestrictedCommandsAskTheUserAndTheAnswerGoesBackToCodex()
    {
        using var rig = new Rig();
        var mission = rig.Start(PermissionMode.Restricted);
        FakeCodex.Ask(rig.Conn, 601, "item/commandExecution/requestApproval",
            JsonNode.Parse("""{"itemId":"c1","threadId":"thr-1","turnId":"t","startedAtMs":1,"command":"\"C:\\\\Windows\\\\System32\\\\WindowsPowerShell\\\\v1.0\\\\powershell.exe\" -NoProfile -Command \"npm install left-pad\"","cwd":"C:\\\\x"}""")!);
        Assert.True(rig.Fake.WaitFor(() => rig.C.RunFor(mission)!.PendingAsk is not null));
        var ask = rig.C.RunFor(mission)!.PendingAsk!;
        Assert.Equal("PowerShell", ask.Tool);
        Assert.Equal("Allow PowerShell: npm install left-pad?", ask.Question);
        var run = rig.C.RunFor(mission)!;
        var view = rig.C.Workspace(rig.Account).Tabs.Single().ViewId;
        Assert.True(rig.C.AnswerAsk(mission, view, run.Lease.Generation, "op1", ask.RequestId, true, default, null).Ok);
        Assert.True(rig.Fake.WaitFor(() => rig.Answer(601) is not null));
        Assert.Equal("accept", rig.Answer(601)!.Value.GetProperty("result").GetProperty("decision").GetString());
        FakeCodex.Ask(rig.Conn, 602, "item/commandExecution/requestApproval", JsonNode.Parse("""{"itemId":"c2","threadId":"thr-1","turnId":"t","startedAtMs":1,"command":"npm test"}""")!);
        Assert.True(rig.Fake.WaitFor(() => rig.C.RunFor(mission)!.PendingAsk is not null));
        Assert.True(rig.C.AnswerAsk(mission, view, run.Lease.Generation, "op2", rig.C.RunFor(mission)!.PendingAsk!.RequestId, false, default, "no").Ok);
        Assert.True(rig.Fake.WaitFor(() => rig.Answer(602) is not null));
        Assert.Equal("decline", rig.Answer(602)!.Value.GetProperty("result").GetProperty("decision").GetString());
        Assert.Equal("Allow for this session is not available for Codex sessions.",
            rig.C.AnswerAsk(mission, view, run.Lease.Generation, "op3", "x", true, default, null, rememberForSession: true).Message);
    }

    [Fact]
    public void QuestionsFromCodexAreAnsweredThroughTheQuestionCard()
    {
        using var rig = new Rig();
        var mission = rig.Start();
        FakeCodex.Ask(rig.Conn, 701, "item/tool/requestUserInput", JsonNode.Parse("""{"itemId":"q1","threadId":"thr-1","turnId":"t","isBlocking":true,"questions":[{"id":"pick","header":"Color","question":"Which color?","options":[{"label":"Red","description":"warm"},{"label":"Blue","description":"cool"}]}]}""")!);
        Assert.True(rig.Fake.WaitFor(() => rig.C.RunFor(mission)!.PendingAsk is not null));
        var ask = rig.C.RunFor(mission)!.PendingAsk!;
        Assert.Equal(("AskUserQuestion", "Which color?"), (ask.Tool, ask.Question));
        var run = rig.C.RunFor(mission)!;
        var view = rig.C.Workspace(rig.Account).Tabs.Single().ViewId;
        using var answers = JsonDocument.Parse("""{"Which color?":"Blue"}""");
        Assert.True(rig.C.AnswerAsk(mission, view, run.Lease.Generation, "op1", ask.RequestId, true, answers.RootElement, null).Ok);
        Assert.True(rig.Fake.WaitFor(() => rig.Answer(701) is not null));
        Assert.Equal("Blue", rig.Answer(701)!.Value.GetProperty("result").GetProperty("answers").GetProperty("pick").GetProperty("answers")[0].GetString());
    }

    [Fact]
    public void UnsupportedRequestsAreRefusedAndApprovalsCanBeWithdrawn()
    {
        using var rig = new Rig();
        var mission = rig.Start(PermissionMode.Restricted);
        FakeCodex.Ask(rig.Conn, 801, "item/permissions/requestApproval", JsonNode.Parse("""{"itemId":"p1","threadId":"thr-1","turnId":"t"}""")!);
        FakeCodex.Ask(rig.Conn, 802, "mcpServer/elicitation/request", JsonNode.Parse("""{"serverName":"x"}""")!);
        Assert.True(rig.Fake.WaitFor(() => rig.Answer(801) is not null && rig.Answer(802) is not null));
        Assert.Equal(-32601, rig.Answer(801)!.Value.GetProperty("error").GetProperty("code").GetInt32());
        Assert.Equal("decline", rig.Answer(802)!.Value.GetProperty("result").GetProperty("action").GetString());
        FakeCodex.Ask(rig.Conn, 803, "item/commandExecution/requestApproval", JsonNode.Parse("""{"itemId":"c3","threadId":"thr-1","turnId":"t","startedAtMs":1,"command":"npm publish"}""")!);
        Assert.True(rig.Fake.WaitFor(() => rig.C.RunFor(mission)!.PendingAsk is not null));
        FakeCodex.Push(rig.Conn, "serverRequest/resolved", JsonNode.Parse("""{"threadId":"thr-1","requestId":803}""")!);
        Assert.True(rig.Fake.WaitFor(() => rig.C.RunFor(mission)!.PendingAsk is null));
    }

    [Fact]
    public void TurboUsesNoPromptsOnlyAfterTheWaiverAndStopInterruptsTheTurn()
    {
        using var rig = new Rig();
        var mission = rig.Start();
        Assert.DoesNotContain(rig.Fake.Requests, q => q.Params.ValueKind == JsonValueKind.Object && q.Params.GetRawText() is var raw && (raw.Contains("\"never\"") || raw.Contains("danger-full-access") || raw.Contains("on-request")));
        rig.C.RunFor(mission)!.Worker!.SubmitPrompt("go", () => true);
        Assert.True(rig.Fake.WaitFor(() => rig.Fake.Methods().Contains("turn/start")));
        rig.C.RunFor(mission)!.Worker!.Interrupt();
        Assert.True(rig.Fake.WaitFor(() => rig.Fake.Methods().Contains("turn/interrupt")));
        Assert.Equal(("thr-1", "turn-1"), (rig.Params("turn/interrupt").GetProperty("threadId").GetString(), rig.Params("turn/interrupt").GetProperty("turnId").GetString()));
        Assert.Equal(new JsonObject { ["approvalPolicy"] = "never", ["sandbox"] = "danger-full-access" }.ToJsonString(), CodexWorker.ThreadPolicy(PermissionMode.Turbo).ToJsonString());
        foreach (var mode in new[] { PermissionMode.Restricted, PermissionMode.Project })
            Assert.Equal(new JsonObject { ["approvalPolicy"] = "untrusted", ["sandbox"] = "read-only" }.ToJsonString(), CodexWorker.ThreadPolicy(mode).ToJsonString());
    }

    [Fact]
    public void ResumingUsesTheSavedThreadAndAnUnexpectedExitNamesCodex()
    {
        using var rig = new Rig();
        var mission = rig.Start();
        rig.C.Missions[mission].Started = true;
        rig.Conn.EndForTests(3);
        Assert.True(rig.Fake.WaitFor(() => rig.C.RunFor(mission) is null));
        Assert.Equal("Codex exited unexpectedly (code 3)", rig.C.Missions[mission].InterruptedNote);
        Assert.True(rig.C.StartRun(mission, resume: true).Ok);
        Assert.True(rig.Fake.WaitFor(() => rig.Fake.Methods().Contains("thread/resume")));
        Assert.Equal("thr-1", rig.Params("thread/resume").GetProperty("threadId").GetString());
    }

    [Fact]
    public void CodexMustBeReadyToStartAndApiKeysGoInMemory()
    {
        using var rig = new Rig();
        rig.C.ApplyCodexDetection([]);
        var created = rig.C.NewSession(rig.Account, rig.F.ProjectA.Path, Priority.Normal, PermissionMode.Project, "x");
        Assert.Equal("The tab is open, but Codex did not start: " + rig.C.CodexReadinessFor().Message, created.Message);
        rig.C.ApplyCodexDetection([new CodexInstall(@"C:\Tools\codex.exe", "Test", "0.174.0", null)]);
        var key = rig.C.AddAccount(AccountKind.ApiKey, "Key", "sk-proj-abcdefghijklmnopqrstuvwxyz0123", ProviderId.Codex).Id!;
        var r = rig.C.NewSession(key, rig.F.ProjectB.Path, Priority.Normal, PermissionMode.Project, "Key work");
        Assert.True(rig.Fake.WaitFor(() => rig.C.RunFor(r.Id!)?.State == RunState.Ready));
        Assert.Equal("cli_auth_credentials_store=\"ephemeral\"", rig.Spec!.Args[3]);
        Assert.Equal("sk-proj-abcdefghijklmnopqrstuvwxyz0123", rig.Params("account/login/start").GetProperty("apiKey").GetString());
        Assert.DoesNotContain(rig.Spec.Env.Values, v => v.Contains("sk-proj-"));
    }

    [Theory]
    [InlineData("npm test", "Bash", "npm test")]
    [InlineData("\"C:\\Windows\\System32\\WindowsPowerShell\\v1.0\\powershell.exe\" -NoProfile -Command \"Get-ChildItem\"", "PowerShell", "Get-ChildItem")]
    [InlineData("pwsh -c 'Remove-Item x'", "PowerShell", "Remove-Item x")]
    [InlineData("cmd.exe /c del x", "Bash", "del x")]
    [InlineData("bash -lc \"ls -la\"", "Bash", "ls -la")]
    public void ShellWrappersAreUnwrappedForThePolicy(string command, string tool, string inner) => Assert.Equal((tool, inner), CodexWorker.Shell(command));
}
