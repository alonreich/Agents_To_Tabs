using System.Text;
using System.Text.Json;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Terminal;
using Xunit;

namespace AgentsToTabs.Tests;

public class HeadlessTests
{
    private sealed class Written
    {
        public List<JsonElement> Lines { get; } = [];
        public void Add(byte[] b)
        {
            foreach (var l in Encoding.UTF8.GetString(b).Split('\n', StringSplitOptions.RemoveEmptyEntries)) Lines.Add(JsonDocument.Parse(l).RootElement.Clone());
        }
    }

    private static (CoordinatorFixture F, string Account, string Mission, string Run, StreamWorker W, Written Out) Running()
    {
        var written = new Written();
        StreamWorker? w = null;
        var f = new CoordinatorFixture((runId, _) => w = StreamWorker.ForTests(runId, written.Add));
        f.C.DetectClaude();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var r = f.C.StartRun(m, resume: false);
        Assert.True(r.Ok, r.Message);
        return (f, a, m, r.Id!, w!, written);
    }

    private static string Text(StreamWorker w) => Encoding.UTF8.GetString(w.Snapshot().Data);

    private static Task SessionStart(CoordinatorFixture f, string run, string mission) =>
        f.C.HookForTests(run, new { hook_event_name = "SessionStart", session_id = f.C.GetMission(mission)!.ConversationId, source = "startup", cwd = f.ProjectA.Path });

    [Fact]
    public void WorkerKeepsTranscriptAndDropsPartialTextOnceTheFullMessageArrives()
    {
        var w = StreamWorker.ForTests("r", _ => { });
        w.FeedForTests("""{"type":"system","subtype":"init","session_id":"s"}""");
        w.FeedForTests("""{"type":"stream_event","event":{"type":"content_block_delta","delta":{"type":"text_delta","text":"Hel"}}}""");
        Assert.Contains("text_delta", Text(w));
        w.FeedForTests("""{"type":"assistant","message":{"id":"m1","content":[{"type":"text","text":"Hello"}]}}""");
        var text = Text(w);
        Assert.DoesNotContain("text_delta", text);
        Assert.Contains("\"init\"", text);
        Assert.Contains("Hello", text);
        w.FeedForTests("not json");
        Assert.Contains("app_note", Text(w));
        w.FeedForTests("""{"type":"keep_alive"}""");
        Assert.DoesNotContain("keep_alive", Text(w));
    }

    [Fact]
    public void WorkerSendsUserMessagesAsStreamJsonAndRefusesTerminalKeystrokes()
    {
        var written = new Written();
        var w = StreamWorker.ForTests("r", written.Add);
        Assert.False(w.SubmitPrompt("held", () => false));
        Assert.Empty(written.Lines);
        Assert.True(w.SubmitPrompt("line one\r\nline two", () => true));
        var msg = written.Lines.Single();
        Assert.Equal("user", msg.GetProperty("type").GetString());
        Assert.Equal("line one\nline two", msg.GetProperty("message").GetProperty("content")[0].GetProperty("text").GetString());
        Assert.Throws<InvalidOperationException>(() => w.WriteUserInput("x"));
        Assert.False(w.TerminalLineDirty);
    }

    [Fact]
    public async Task WorkerControlRequestsWaitForTheirMatchingResponse()
    {
        var written = new Written();
        var w = StreamWorker.ForTests("r", written.Add);
        var task = w.RequestAsync("interrupt");
        var req = written.Lines.Single();
        Assert.Equal("control_request", req.GetProperty("type").GetString());
        Assert.Equal("interrupt", req.GetProperty("request").GetProperty("subtype").GetString());
        var id = req.GetProperty("request_id").GetString();
        w.FeedForTests("""{"type":"control_response","response":{"subtype":"success","request_id":"other","response":{}}}""");
        Assert.False(task.IsCompleted);
        w.FeedForTests("""{"type":"control_response","response":{"subtype":"success","request_id":"ID","response":{"still_queued":[]}}}""".Replace("ID", id));
        var res = await task;
        Assert.NotNull(res);
        Assert.Equal(JsonValueKind.Array, res!.Value.GetProperty("still_queued").ValueKind);
    }

    [Fact]
    public async Task PermissionQuestionIsAnsweredByTheControllerThroughTheApp()
    {
        var (f, a, m, run, w, written) = Running();
        using var _f = f;
        await SessionStart(f, run, m);
        w.FeedForTests("""{"type":"control_request","request_id":"perm-1","request":{"subtype":"can_use_tool","tool_name":"Bash","input":{"command":"npm test"}}}""");
        var r = f.C.Runs[run];
        Assert.Equal(RunState.AwaitingInput, r.State);
        Assert.Equal("perm-1", r.PendingAsk?.RequestId);
        Assert.Contains("npm test", r.PendingQuestion);
        var view = f.C.Workspace(a).Tabs.Single().ViewId;
        Assert.False(f.C.AnswerAsk(m, view, r.Lease.Generation, "op1", "perm-other", true, default, null).Ok);
        Assert.False(f.C.AnswerAsk(m, view, r.Lease.Generation + 5, "op2", "perm-1", true, default, null).Ok);
        Assert.DoesNotContain(written.Lines, l => l.GetProperty("type").GetString() == "control_response");
        Assert.True(f.C.AnswerAsk(m, view, r.Lease.Generation, "op3", "perm-1", true, default, null).Ok);
        var resp = written.Lines.Single(l => l.GetProperty("type").GetString() == "control_response").GetProperty("response");
        Assert.Equal("perm-1", resp.GetProperty("request_id").GetString());
        Assert.Equal("allow", resp.GetProperty("response").GetProperty("behavior").GetString());
        Assert.Equal("npm test", resp.GetProperty("response").GetProperty("updatedInput").GetProperty("command").GetString());
        Assert.Null(r.PendingAsk);
        Assert.Equal(RunState.Busy, r.State);
        Assert.Contains("app_answer", Text(w));
        Assert.False(f.C.AnswerAsk(m, view, r.Lease.Generation, "op4", "perm-1", false, default, null).Ok);
    }

    [Fact]
    public async Task QuestionsToolCarriesTheChosenAnswersAndDenyCarriesTheNote()
    {
        var (f, a, m, run, w, written) = Running();
        using var _f = f;
        await SessionStart(f, run, m);
        w.FeedForTests("""{"type":"control_request","request_id":"q1","request":{"subtype":"can_use_tool","tool_name":"AskUserQuestion","input":{"questions":[{"question":"Which DB?","header":"DB","options":[{"label":"SQLite","description":""},{"label":"Postgres","description":""}]}]}}}""");
        var r = f.C.Runs[run];
        Assert.Equal("Which DB?", r.PendingQuestion);
        var view = f.C.Workspace(a).Tabs.Single().ViewId;
        var answers = JsonDocument.Parse("""{"Which DB?":"Postgres"}""").RootElement;
        Assert.True(f.C.AnswerAsk(m, view, r.Lease.Generation, "op1", "q1", true, answers, null).Ok);
        var input = written.Lines.Last().GetProperty("response").GetProperty("response").GetProperty("updatedInput");
        Assert.Equal("Postgres", input.GetProperty("answers").GetProperty("Which DB?").GetString());
        Assert.Equal(1, input.GetProperty("questions").GetArrayLength());

        w.FeedForTests("""{"type":"control_request","request_id":"p2","request":{"subtype":"can_use_tool","tool_name":"Write","input":{"file_path":"x.txt"}}}""");
        Assert.True(f.C.AnswerAsk(m, view, r.Lease.Generation, "op2", "p2", false, default, "use y.txt").Ok);
        var deny = written.Lines.Last().GetProperty("response").GetProperty("response");
        Assert.Equal("deny", deny.GetProperty("behavior").GetString());
        Assert.Equal("use y.txt", deny.GetProperty("message").GetString());
    }

    [Fact]
    public async Task UnsupportedControlRequestsAreRefusedAndStoppedSessionsDenyTools()
    {
        var (f, _, m, run, w, written) = Running();
        using var _f = f;
        await SessionStart(f, run, m);
        w.FeedForTests("""{"type":"control_request","request_id":"h1","request":{"subtype":"hook_callback","callback_id":"x"}}""");
        Assert.Equal("error", written.Lines.Last().GetProperty("response").GetProperty("subtype").GetString());
        f.C.Runs[run].StopRequested = true;
        w.FeedForTests("""{"type":"control_request","request_id":"p1","request":{"subtype":"can_use_tool","tool_name":"Bash","input":{"command":"ls"}}}""");
        Assert.Equal("deny", written.Lines.Last().GetProperty("response").GetProperty("response").GetProperty("behavior").GetString());
        Assert.Null(f.C.Runs[run].PendingAsk);
    }

    [Fact]
    public async Task WithdrawnQuestionClearsTheWait()
    {
        var (f, _, m, run, w, _) = Running();
        using var _f = f;
        await SessionStart(f, run, m);
        w.FeedForTests("""{"type":"control_request","request_id":"p1","request":{"subtype":"can_use_tool","tool_name":"Bash","input":{"command":"ls"}}}""");
        w.FeedForTests("""{"type":"control_cancel_request","request_id":"p1"}""");
        Assert.Null(f.C.Runs[run].PendingAsk);
        Assert.Null(f.C.Runs[run].PendingQuestion);
        Assert.NotEqual(RunState.AwaitingInput, f.C.Runs[run].State);
    }

    [Fact]
    public async Task ResultEndsATurnWhoseHooksNeverArrivedButNotOneTheHooksAlreadyEnded()
    {
        var (f, a, m, run, w, written) = Running();
        using var _f = f;
        await SessionStart(f, run, m);
        var view = f.C.Workspace(a).Tabs.Single().ViewId;
        Assert.True(f.C.Submit(view, f.C.Runs[run].Lease.Generation, "first", null).Ok);
        f.C.TickForTests();
        Assert.Contains(written.Lines, l => l.GetProperty("type").GetString() == "user");
        var item = f.C.Queue.Values.Single(q => q.MissionId == m);
        Assert.Equal(QueueState.DispatchAttempted, item.State);
        w.FeedForTests("""{"type":"result","subtype":"success","is_error":false,"duration_ms":1200,"num_turns":1,"total_cost_usd":0.5,"session_id":"s"}""");
        Assert.Equal(QueueState.Finished, item.State);
        Assert.Equal(RunState.Ready, f.C.Runs[run].State);

        f.C.Runs[run].State = RunState.Busy;
        await f.C.HookForTests(run, new { hook_event_name = "Stop", session_id = f.C.GetMission(m)!.ConversationId });
        f.C.Runs[run].State = RunState.Busy;
        w.FeedForTests("""{"type":"result","subtype":"success","is_error":false,"duration_ms":10,"num_turns":1,"session_id":"s"}""");
        Assert.Equal(RunState.Busy, f.C.Runs[run].State);
    }

    [Fact]
    public void RateLimitEventsBecomeUsageReadings()
    {
        var (f, a, _, _, w, _) = Running();
        using var _f = f;
        w.FeedForTests("""{"type":"rate_limit_event","rate_limit_info":{"status":"allowed_warning","rateLimitType":"five_hour","utilization":0.82,"resetsAt":1778000000}}""");
        var obs = f.C.LatestUsage[a];
        Assert.Equal("stream", obs.Source);
        Assert.Equal(82, obs.FiveHourPct!.Value, 3);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1778000000), obs.FiveHourReset);
    }

    [Fact]
    public void HistoryReadsOnlyConversationMessagesFromTheTranscript()
    {
        using var t = new TempDir();
        var file = Path.Combine(t.Path, "s.jsonl");
        File.WriteAllLines(file,
        [
            """{"type":"user","message":{"role":"user","content":"hi"},"uuid":"u1"}""",
            """{"type":"assistant","message":{"id":"m1","content":[{"type":"text","text":"hello"}]},"uuid":"a1"}""",
            """{"type":"user","isMeta":true,"message":{"role":"user","content":"meta"},"uuid":"u2"}""",
            """{"type":"assistant","isSidechain":true,"message":{"id":"m2","content":[]},"uuid":"a2"}""",
            """{"type":"summary","summary":"x"}""",
            """{"type":"system","subtype":"compact_boundary","uuid":"c1"}""",
            "garbage",
        ]);
        var lines = Coordinator.ReadHistory(file, 1024 * 1024);
        Assert.Equal(3, lines.Count);
        Assert.Contains("hello", lines[1]);
        Assert.Contains("compact_boundary", lines[2]);
        Assert.Single(Coordinator.ReadHistory(file, 120));
    }

    [Fact]
    public async Task PipeProcessRunsInsideItsJobWithRedirectedStreams()
    {
        using var t = new TempDir();
        var env = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        using var p = PipeProcess.Start(cmd, ["/q", "/k"], t.Path, env);
        p.Write(Encoding.UTF8.GetBytes("echo pipe-ok\r\nexit 3\r\n"));
        var read = Task.Run(() => new StreamReader(p.Output).ReadToEnd());
        Assert.True(p.WaitForExit(TimeSpan.FromSeconds(10)));
        Assert.Contains("pipe-ok", await read);
        Assert.Equal(3, p.ExitCode);
    }

    [Fact]
    public async Task ModelChoiceIsCheckedSavedSentToTheRunningSessionAndUsedAtTheNextStart()
    {
        var (f, _, m, run, w, written) = Running();
        using var _f = f;
        Assert.False((await f.C.SetModel(m, "bad model; rm")).Ok);
        var pending = f.C.SetModel(m, "claude-sonnet-5-5");
        var req = written.Lines.Last();
        Assert.Equal("set_model", req.GetProperty("request").GetProperty("subtype").GetString());
        Assert.Equal("claude-sonnet-5-5", req.GetProperty("request").GetProperty("model").GetString());
        w.FeedForTests("""{"type":"control_response","response":{"subtype":"success","request_id":"ID","response":{}}}""".Replace("ID", req.GetProperty("request_id").GetString()));
        Assert.True((await pending).Ok);
        Assert.Equal("claude-sonnet-5-5", f.C.GetMission(m)!.Model);
        var spec = AgentsToTabs.Core.Claude.LaunchBuilder.Build("claude.exe", "hook.exe", f.C.GetAccount(f.C.GetMission(m)!.AccountId)!, null, f.C.GetMission(m)!, f.ProjectA.Path, true,
            PermissionMode.Project, [], "run-x", "pipe", Path.Combine(f.Data.Path, "rt"), null);
        var at = spec.Args.IndexOf("--model");
        Assert.True(at >= 0 && spec.Args[at + 1] == "claude-sonnet-5-5");
        var reset = f.C.SetModel(m, "default");
        var req2 = written.Lines.Last();
        Assert.Equal(JsonValueKind.Null, req2.GetProperty("request").GetProperty("model").ValueKind);
        w.FeedForTests("""{"type":"control_response","response":{"subtype":"success","request_id":"ID","response":{}}}""".Replace("ID", req2.GetProperty("request_id").GetString()));
        Assert.True((await reset).Ok);
        Assert.Null(f.C.GetMission(m)!.Model);
    }

    [Fact]
    public async Task ContextUsageIsAskedAfterEachTurn()
    {
        var (f, _, m, run, w, written) = Running();
        using var _f = f;
        await SessionStart(f, run, m);
        w.FeedForTests("""{"type":"result","subtype":"success","is_error":false,"duration_ms":10,"num_turns":1,"session_id":"s"}""");
        var req = written.Lines.Last(l => l.GetProperty("type").GetString() == "control_request");
        Assert.Equal("get_context_usage", req.GetProperty("request").GetProperty("subtype").GetString());
        w.FeedForTests("""{"type":"control_response","response":{"subtype":"success","request_id":"ID","response":{"percentage":37.5,"totalTokens":1,"maxTokens":2}}}""".Replace("ID", req.GetProperty("request_id").GetString()));
        for (var i = 0; i < 50 && !f.C.RunContext.ContainsKey(m); i++) await Task.Delay(20);
        Assert.Equal(37.5, f.C.RunContext[m].Context);
    }

    [Fact]
    public void SignInIsOnlyRunForTheAppsOwnSubscriptionProfiles()
    {
        using var f = new CoordinatorFixture();
        f.C.DetectClaude();
        var existing = f.C.AddAccount(AccountKind.ExistingLogin, "Mine").Id!;
        var api = f.C.AddAccount(AccountKind.ApiKey, "Api", "sk-test-0000000000").Id!;
        Assert.Contains("never changes", f.C.StartSignIn(existing, "claudeai").Message);
        Assert.Contains("API key", f.C.StartSignIn(api, "claudeai").Message);
        Assert.False(f.C.SignInInput(existing, "code").Ok);
    }

    [Fact]
    public void AuthStatusJsonIsRead()
    {
        var s = Coordinator.ParseAuthStatus("""{"loggedIn":true,"authMethod":"claude.ai","email":"x@example.org"}""");
        Assert.True(s.LoggedIn);
        Assert.Equal("x@example.org", s.Email);
        Assert.False(Coordinator.ParseAuthStatus("""{"loggedIn":false,"authMethod":"none"}""").LoggedIn);
        Assert.NotNull(Coordinator.ParseAuthStatus("not json").Problem);
    }

    [Fact]
    public async Task SignInSessionStreamsCleanLinesAndAcceptsACode()
    {
        using var t = new TempDir();
        var env = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        using var s = SignInSession.Start("acc", cmd, ["/q", "/v:on", "/c", "echo Open https://example.org/login&set /p CODE=Paste code:&echo got !CODE!"], t.Path, env);
        var lines = new List<string>();
        var ended = new TaskCompletionSource<int?>();
        s.Line += l => { lock (lines) lines.Add(l); };
        s.Ended += c => ended.TrySetResult(c);
        await Task.Delay(500);
        s.Input("abc123");
        Assert.Same(ended.Task, await Task.WhenAny(ended.Task, Task.Delay(10000)));
        var all = string.Join("\n", s.Lines());
        Assert.Contains("https://example.org/login", all);
        Assert.Contains("got abc123", all);
        Assert.Equal("text", SignInSession.Clean("\u001b[1mtext\u001b[0m"));
    }
}
