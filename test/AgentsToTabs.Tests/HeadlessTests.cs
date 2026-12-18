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

    [Fact]
    public async Task UsageCanRefreshWithoutSendingAnyPrompt()
    {
        var (f, a, _, _, worker, written) = Running();
        using var fixture = f;
        f.SignInProfile(a, "test-profile");
        var refresh = f.C.RefreshAccountUsageAsync(a);
        Assert.False((await f.C.RefreshAccountUsageAsync(a)).Ok);
        for (var i = 0; i < 100 && !written.Lines.Any(l => l.GetProperty("type").GetString() == "control_request"); i++) await Task.Delay(20);
        var request = written.Lines.Single(l => l.GetProperty("type").GetString() == "control_request" && l.GetProperty("request").GetProperty("subtype").GetString() == "get_usage");
        worker.FeedForTests("""{"type":"control_response","response":{"subtype":"success","request_id":"ID","response":{"rate_limits":{"five_hour":{"utilization_precise":0.6,"utilization":1},"seven_day":{"utilization_precise":93.9}}}}}""".Replace("ID", request.GetProperty("request_id").GetString()));
        Assert.True((await refresh).Ok);
        Assert.DoesNotContain(written.Lines, l => l.GetProperty("type").GetString() == "user");
        Assert.Equal(0.6, f.C.LatestUsage[a].FiveHourPct);
        Assert.Equal(93.9, f.C.LatestUsage[a].WeeklyPct);
        f.Clock = f.Clock.AddMinutes(1);
        var second = f.C.RefreshAccountUsageAsync(a);
        for (var i = 0; i < 100 && written.Lines.Count(l => l.GetProperty("type").GetString() == "control_request") < 2; i++) await Task.Delay(20);
        f.SignInProfile(a, "changed-profile");
        worker.FeedForTests("""{"type":"control_response","response":{"subtype":"success","request_id":"ID","response":{"five_hour":{"used_percentage":60},"seven_day":{"used_percentage":98}}}}""".Replace("ID", written.Lines.Last().GetProperty("request_id").GetString()));
        Assert.False((await second).Ok);
        Assert.False(f.C.LatestUsage.ContainsKey(a));
    }

    [Fact]
    public async Task CachedUsageIsDisplayOnlyAndBoundToTheVerifiedAccount()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var b = f.C.AddAccount(AccountKind.Subscription, "B").Id!;
        f.SignInProfile(a, "first");
        f.SignInProfile(b, "second");
        foreach (var id in new[] { a, b })
            f.C.RecordUsage(new UsageObservation { AccountId = id, ObservedAt = f.Clock, FiveHourPct = 21.5, WeeklyPct = 76, FiveHourReset = f.Clock.AddHours(1), WeeklyReset = f.Clock.AddDays(2) });
        f.SignInProfile(b, "third");
        await f.C.ShutdownAsync();
        using var app = new Coordinator(new CoordinatorOptions
        {
            Paths = new(f.Data.Path), StartTimers = false, HardenFolders = false, Clock = () => f.Clock,
            ClaudeExeOverride = Path.Combine(Environment.SystemDirectory, "cmd.exe")
        });
        app.Start();
        JsonElement Card(string id) => JsonSerializer.SerializeToElement(app.Snapshot(), AgentsToTabs.Core.Storage.Json.Options).GetProperty("accounts").EnumerateArray().Single(x => x.GetProperty("id").GetString() == id);
        Assert.Empty(app.LatestUsage);
        Assert.True(Card(a).GetProperty("usageSaved").GetBoolean());
        Assert.Equal(21.5, Card(a).GetProperty("fiveHourPct").GetDouble());
        Assert.False(Card(b).TryGetProperty("weeklyPct", out _));
        f.Clock = f.Clock.AddHours(2);
        Assert.False(Card(a).TryGetProperty("fiveHourPct", out _));
        Assert.Equal(76, Card(a).GetProperty("weeklyPct").GetDouble());
        Assert.True(app.RemoveAppData(["usage"]).Ok);
        Assert.False(Card(a).TryGetProperty("weeklyPct", out _));
    }

    [Fact]
    public void SignInFailureOverridesStoredProfileAndInvalidResponsesStayUnknown()
    {
        using var f = new CoordinatorFixture();
        var id = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        f.SignInProfile(id, "cached-profile");
        f.C.ProviderBlocks[id] = new ProviderBlock { AccountId = id, Kind = RefusalKind.Authentication };
        Assert.Equal("expired", f.C.SignInState(f.C.GetAccount(id)!));
        Assert.NotNull(Coordinator.ParseAuthStatus("{}").Problem);
        Assert.False(Coordinator.ParseAuthStatus("""{"loggedIn":false}""").LoggedIn);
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
    public async Task NotificationDenyGoesThroughTheControllerAndQuestionsNeedTheApp()
    {
        var (f, a, m, run, w, written) = Running();
        using var _f = f;
        await SessionStart(f, run, m);
        w.FeedForTests("""{"type":"control_request","request_id":"perm-9","request":{"subtype":"can_use_tool","tool_name":"Bash","input":{"command":"rm -rf build"}}}""");
        var item = f.C.AttentionItems().Single();
        Assert.True(item.Waiting);
        Assert.Equal(("perm-9", "Bash"), (item.RequestId, item.Tool));
        Assert.False(f.C.AnswerFromNotification(m, "perm-other", true).Ok);
        Assert.True(f.C.AnswerFromNotification(m, "perm-9", false).Ok);
        var resp = written.Lines.Single(l => l.GetProperty("type").GetString() == "control_response").GetProperty("response");
        Assert.Equal("deny", resp.GetProperty("response").GetProperty("behavior").GetString());
        Assert.False(f.C.AnswerFromNotification(m, "perm-9", true).Ok);
        w.FeedForTests("""{"type":"control_request","request_id":"ask-1","request":{"subtype":"can_use_tool","tool_name":"AskUserQuestion","input":{"questions":[{"question":"Which?","options":[{"label":"A"},{"label":"B"}]}]}}}""");
        Assert.False(f.C.AnswerFromNotification(m, "ask-1", true).Ok);
        Assert.Equal("ask-1", f.C.Runs[run].PendingAsk?.RequestId);
    }

    [Fact]
    public async Task AllowForThisSessionSendsOnlySessionScopedAllowRules()
    {
        var (f, a, m, run, w, written) = Running();
        using var _f = f;
        await SessionStart(f, run, m);
        var view = f.C.Workspace(a).Tabs.Single().ViewId;
        var r = f.C.Runs[run];
        w.FeedForTests("""{"type":"control_request","request_id":"s0","request":{"subtype":"can_use_tool","tool_name":"Bash","input":{"command":"ls"}}}""");
        Assert.False(f.C.AnswerAsk(m, view, r.Lease.Generation, "op0", "s0", true, default, null, true).Ok);
        Assert.Equal("s0", r.PendingAsk?.RequestId);
        Assert.True(f.C.AnswerAsk(m, view, r.Lease.Generation, "op0b", "s0", true, default, null).Ok);
        Assert.False(written.Lines.Last().GetProperty("response").GetProperty("response").TryGetProperty("updatedPermissions", out _));

        w.FeedForTests("""{"type":"control_request","request_id":"s1","request":{"subtype":"can_use_tool","tool_name":"Bash","input":{"command":"npm test"},"permission_suggestions":[{"type":"addRules","rules":[{"toolName":"Bash","ruleContent":"npm test:*"}],"behavior":"allow","destination":"userSettings"},{"type":"setMode","mode":"bypassPermissions","destination":"session"},{"type":"addRules","rules":[{"toolName":"Bash"}],"behavior":"deny","destination":"session"},{"type":"addDirectories","directories":["D:/Other"],"destination":"localSettings"}]}}""");
        Assert.True(f.C.AnswerAsk(m, view, r.Lease.Generation, "op1", "s1", true, default, null, true).Ok);
        var resp = written.Lines.Last().GetProperty("response").GetProperty("response");
        Assert.Equal("allow", resp.GetProperty("behavior").GetString());
        var rules = resp.GetProperty("updatedPermissions").EnumerateArray().ToList();
        Assert.Equal(2, rules.Count);
        Assert.All(rules, x => Assert.Equal("session", x.GetProperty("destination").GetString()));
        Assert.Equal("addRules", rules[0].GetProperty("type").GetString());
        Assert.Equal("allow", rules[0].GetProperty("behavior").GetString());
        Assert.Equal("addDirectories", rules[1].GetProperty("type").GetString());

        w.FeedForTests("""{"type":"control_request","request_id":"s2","request":{"subtype":"can_use_tool","tool_name":"Bash","input":{"command":"npm test"},"permission_suggestions":[{"type":"addRules","rules":[{"toolName":"Bash","ruleContent":"npm test:*"}],"behavior":"allow","destination":"session"}]}}""");
        Assert.True(f.C.AnswerAsk(m, view, r.Lease.Generation, "op2", "s2", false, default, "no", true).Ok);
        var deny = written.Lines.Last().GetProperty("response").GetProperty("response");
        Assert.Equal("deny", deny.GetProperty("behavior").GetString());
        Assert.False(deny.TryGetProperty("updatedPermissions", out _));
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
    public async Task AfterATurnTheFiveHourAndWeeklyLimitsAreReadWithGetUsage()
    {
        var (f, a, m, run, w, written) = Running();
        using var _f = f;
        await SessionStart(f, run, m);
        w.FeedForTests("""{"type":"rate_limit_event","rate_limit_info":{"status":"allowed","rateLimitType":"seven_day","utilization":0.87,"resetsAt":1797660000}}""");
        Assert.Null(f.C.LatestUsage[a].FiveHourPct);
        w.FeedForTests("""{"type":"result","subtype":"success","is_error":false,"duration_ms":10}""");
        JsonElement req = default;
        for (var i = 0; i < 100 && req.ValueKind == JsonValueKind.Undefined; i++)
        {
            req = written.Lines.LastOrDefault(l => l.GetProperty("type").GetString() == "control_request" && l.GetProperty("request").GetProperty("subtype").GetString() == "get_usage");
            if (req.ValueKind == JsonValueKind.Undefined) await Task.Delay(20);
        }
        Assert.NotEqual(JsonValueKind.Undefined, req.ValueKind);
        var id = req.GetProperty("request_id").GetString();
        w.FeedForTests("""{"type":"control_response","response":{"subtype":"success","request_id":"ID","response":{"rate_limits":{"five_hour":{"utilization":41.5,"resets_at":"2026-12-16T12:00:00Z"},"seven_day":{"used_percentage":87,"resets_at":1797660000}}}}}""".Replace("ID", id));
        for (var i = 0; i < 100 && f.C.LatestUsage[a].FiveHourPct is null; i++) await Task.Delay(20);
        var obs = f.C.LatestUsage[a];
        Assert.Equal(41.5, obs.FiveHourPct!.Value, 3);
        Assert.Equal(DateTimeOffset.Parse("2026-12-16T12:00:00Z"), obs.FiveHourReset);
        Assert.Equal(87, obs.WeeklyPct!.Value, 3);
        w.FeedForTests("""{"type":"rate_limit_event","rate_limit_info":{"status":"allowed","rateLimitType":"seven_day_opus","utilization":0.02}}""");
        Assert.Equal(87, f.C.LatestUsage[a].WeeklyPct);
        Assert.Equal(41.5, f.C.LatestUsage[a].FiveHourPct);
        var before = written.Lines.Count(l => l.GetProperty("type").GetString() == "control_request" && l.GetProperty("request").GetProperty("subtype").GetString() == "get_usage");
        w.FeedForTests("""{"type":"result","subtype":"success","is_error":false,"duration_ms":10}""");
        await Task.Delay(100);
        Assert.Equal(before, written.Lines.Count(l => l.GetProperty("type").GetString() == "control_request" && l.GetProperty("request").GetProperty("subtype").GetString() == "get_usage"));
    }

    [Fact]
    public void UsageRepliesAcceptFractionsPercentagesAndNestedWindows()
    {
        var now = DateTimeOffset.Parse("2026-12-16T08:00:00Z");
        var nested = JsonDocument.Parse("""{"usage":{"windows":[{"five_hour":{"utilization":0.25,"resetsAt":1797500000}}]}}""").RootElement;
        var o = Coordinator.UsageFromReply("a", nested, now)!;
        Assert.Equal(25, o.FiveHourPct!.Value, 3);
        Assert.Null(o.WeeklyPct);
        Assert.Equal("get_usage", o.Source);
        Assert.Null(Coordinator.UsageFromReply("a", JsonDocument.Parse("""{"session":{"cost":1}}""").RootElement, now));
        var both = Coordinator.UsageFromReply("a", JsonDocument.Parse("""{"fiveHour":{"usedPercentage":1},"sevenDay":{"usedPercentage":69}}""").RootElement, now)!;
        Assert.Equal(1, both.FiveHourPct);
        Assert.Equal(69, both.WeeklyPct);
        Assert.True(StreamWorker.InitializeFields()["promptSuggestions"]!.GetValue<bool>());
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
        var req = written.Lines.Last(l => l.GetProperty("type").GetString() == "control_request" && l.GetProperty("request").GetProperty("subtype").GetString() == "get_context_usage");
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
        var existing = f.C.AddAccount(AccountKind.Subscription, "Mine").Id!;
        lock (f.C.GateForTests)
        {
            var isolated = f.C.Accounts[existing];
            Assert.NotNull(isolated.ConfigDir);
            isolated.Kind = AccountKind.ExistingLogin;
            f.C.SaveAccount(isolated);
        }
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

    [Fact]
    public async Task SignInPromptWithoutANewLineIsShownBeforeTheCodeIsSent()
    {
        using var t = new TempDir();
        var env = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
        var cmd = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        using var s = SignInSession.Start("acc", cmd, ["/q", "/v:on", "/c", "set /p CODE=Paste code here if prompted ^> &echo got !CODE!"], t.Path, env);
        var seen = new TaskCompletionSource<bool>();
        s.Line += l => { if (l.Contains("Paste code here")) seen.TrySetResult(true); };
        Assert.Same(seen.Task, await Task.WhenAny(seen.Task, Task.Delay(10000)));
        s.Input("abc123");
        for (var i = 0; i < 100 && !s.Lines().Any(l => l.Contains("got abc123")); i++) await Task.Delay(100);
        Assert.Contains(s.Lines(), l => l.Contains("got abc123"));
    }

    private static readonly byte[] Png = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4];

    [Fact]
    public async Task PastedImagesAreStoredSealedAndSentToClaudeAsImageBlocks()
    {
        var (f, a, m, run, w, written) = Running();
        using var _f = f;
        await SessionStart(f, run, m);
        Assert.False(f.C.AddAttachment(m, Convert.ToBase64String(Encoding.UTF8.GetBytes("not an image"))).Ok);
        Assert.False(f.C.AddAttachment(m, Convert.ToBase64String(new byte[Coordinator.MaxImageBytes + 1])).Ok);
        Assert.False(f.C.AddAttachment(m, "%%%").Ok);
        var added = f.C.AddAttachment(m, Convert.ToBase64String(Png));
        Assert.True(added.Ok, added.Message);
        Assert.Equal("image/png", added.Message);
        var stored = Directory.GetFiles(Path.Combine(f.Data.Path, "attachments"));
        Assert.Single(stored);
        Assert.DoesNotContain(Png[..8], File.ReadAllBytes(stored[0]).Chunk(8).Select(c => c.ToArray()), new ByteSeq());
        var view = f.C.Workspace(a).Tabs.Single().ViewId;
        Assert.False(f.C.Submit(view, f.C.Runs[run].Lease.Generation, "look", null, attachments: ["img_doesnotexist0"]).Ok);
        var sent = f.C.Submit(view, f.C.Runs[run].Lease.Generation, "", null, attachments: [added.Id!]);
        Assert.True(sent.Ok, sent.Message);
        f.C.Runs[run].State = RunState.Ready;
        f.C.TickForTests();
        var user = written.Lines.Last(l => l.GetProperty("type").GetString() == "user");
        var content = user.GetProperty("message").GetProperty("content");
        Assert.Equal("image", content[0].GetProperty("type").GetString());
        Assert.Equal("image/png", content[0].GetProperty("source").GetProperty("media_type").GetString());
        Assert.Equal(Png, Convert.FromBase64String(content[0].GetProperty("source").GetProperty("data").GetString()!));
        Assert.Equal("Here is an image.", content[1].GetProperty("text").GetString());
    }

    private sealed class ByteSeq : IEqualityComparer<byte[]>
    {
        public bool Equals(byte[]? x, byte[]? y) => x is not null && y is not null && x.SequenceEqual(y);
        public int GetHashCode(byte[] o) => o.Length;
    }

    [Fact]
    public void AnAttachmentOfAnotherSessionCannotBeSent()
    {
        var (f, a, m, run, _, _) = Running();
        using var _f = f;
        var other = f.NewMission(a, f.ProjectA.Path);
        var added = f.C.AddAttachment(other, Convert.ToBase64String(Png));
        Assert.True(added.Ok);
        var view = f.C.Workspace(a).Tabs.First(t => t.MissionId == m).ViewId;
        Assert.False(f.C.Submit(view, f.C.Runs[run].Lease.Generation, "x", null, attachments: [added.Id!]).Ok);
        Assert.False(f.C.Submit(view, f.C.Runs[run].Lease.Generation, "x", null, attachments: Enumerable.Repeat(added.Id!, Coordinator.MaxImagesPerMessage + 1).ToList()).Ok);
    }

    [Fact]
    public void ImagesAreTrimmedFromTheKeptConversationButTheirSizeStays()
    {
        var big = Convert.ToBase64String(new byte[30_000]);
        var line = """{"type":"user","message":{"role":"user","content":[{"type":"image","source":{"type":"base64","media_type":"image/png","data":"BIG"}},{"type":"text","text":"hi"}]}}""".Replace("BIG", big);
        var slim = StreamWorker.SlimImages(line);
        Assert.DoesNotContain(big, slim);
        var src = JsonDocument.Parse(slim).RootElement.GetProperty("message").GetProperty("content")[0].GetProperty("source");
        Assert.Equal("omitted", src.GetProperty("type").GetString());
        Assert.Equal(30_000, src.GetProperty("bytes").GetInt32());
        Assert.Equal("small", StreamWorker.SlimImages("small"));
        var w = StreamWorker.ForTests("r", _ => { });
        w.FeedForTests(line);
        Assert.DoesNotContain(big, Text(w));
    }

    [Fact]
    public async Task RenamingASessionAlsoNamesItInClaudeCode()
    {
        var (f, _, m, run, w, written) = Running();
        using var _f = f;
        await SessionStart(f, run, m);
        Assert.True(f.C.Rename(m, "  Fix the login page  ").Ok);
        var req = written.Lines.Last(l => l.GetProperty("type").GetString() == "control_request").GetProperty("request");
        Assert.Equal("rename_session", req.GetProperty("subtype").GetString());
        Assert.Equal("Fix the login page", req.GetProperty("title").GetString());
        Assert.Equal("host", req.GetProperty("source").GetString());
        Assert.Equal(f.C.GetMission(m)!.ConversationId, req.GetProperty("session_id").GetString());
        var spec = AgentsToTabs.Core.Claude.LaunchBuilder.Build("claude.exe", "hook.exe", f.C.GetAccount(f.C.GetMission(m)!.AccountId)!, null, f.C.GetMission(m)!, f.ProjectA.Path, true,
            PermissionMode.Project, [], "run-x", "pipe", Path.Combine(f.Data.Path, "rt"), null);
        var at = spec.Args.IndexOf("--name");
        Assert.True(at >= 0 && spec.Args[at + 1] == "Fix the login page");
    }

    [Fact]
    public void ClaudeCodeSessionNamesAreReadFromTheTranscript()
    {
        using var t = new TempDir();
        var file = Path.Combine(t.Path, "3f2a.jsonl");
        File.WriteAllLines(file,
        [
            """{"type":"user","cwd":"CWD","message":{"role":"user","content":"please fix the parser"},"timestamp":"2026-01-01T00:00:00Z"}""".Replace("CWD", t.Path.Replace("\\", "\\\\")),
            """{"type":"custom-title","customTitle":"Old name","sessionId":"3f2a"}""",
            """{"type":"assistant","message":{"id":"m1","content":[{"type":"text","text":"ok"}]}}""",
            """{"type":"custom-title","customTitle":"Parser fix","sessionId":"3f2a"}""",
        ]);
        Assert.Equal("Parser fix", AgentsToTabs.Core.Claude.ExternalSessions.CustomTitle(file));
        Assert.Equal("Parser fix", AgentsToTabs.Core.Claude.ExternalSessions.ReadHead(new FileInfo(file))!.Title);
        File.WriteAllText(file, """{"type":"user","message":{"role":"user","content":"x"}}""");
        Assert.Null(AgentsToTabs.Core.Claude.ExternalSessions.CustomTitle(file));
    }

    [Fact]
    public void ANameGivenInClaudeCodeIsTakenOverButDoesNotOverwriteTheAppNameAtFirstSight()
    {
        var (f, a, m, _, _, _) = Running();
        using var _f = f;
        var mission = f.C.GetMission(m)!;
        var transcript = f.C.TranscriptPathForTests(m);
        Directory.CreateDirectory(Path.GetDirectoryName(transcript)!);
        File.WriteAllLines(transcript, ["""{"type":"custom-title","customTitle":"Old name in Claude","sessionId":"x"}"""]);
        Assert.True(mission.TitleManual);
        var named = mission.Title;
        f.C.SyncTitleFromClaude(m);
        Assert.Equal(named, f.C.GetMission(m)!.Title);
        File.AppendAllLines(transcript, ["""{"type":"custom-title","customTitle":"From Claude","sessionId":"x"}"""]);
        f.C.SyncTitleFromClaude(m);
        Assert.Equal("From Claude", f.C.GetMission(m)!.Title);
        Assert.True(f.C.Rename(m, "Mine").Ok);
        f.C.SyncTitleFromClaude(m);
        Assert.Equal("Mine", f.C.GetMission(m)!.Title);
        File.AppendAllLines(transcript, ["""{"type":"custom-title","customTitle":"Renamed in Claude","sessionId":"x"}"""]);
        f.C.SyncTitleFromClaude(m);
        Assert.Equal("Renamed in Claude", f.C.GetMission(m)!.Title);
    }

    [Fact]
    public void AccountNamesCanBeChangedAndTheNewNameShowsEverywhere()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        f.C.AddAccount(AccountKind.Subscription, "Work");
        Assert.False(f.C.RenameAccount(a, " ").Ok);
        Assert.False(f.C.RenameAccount(a, "work").Ok);
        Assert.False(f.C.RenameAccount("acc_missing", "X").Ok);
        Assert.True(f.C.RenameAccount(a, "  Home  ").Ok);
        Assert.Equal("Home", f.C.GetAccount(a)!.Alias);
        Assert.Contains("\"Home\"", JsonSerializer.Serialize(f.C.Snapshot()));
        Assert.True(f.C.RenameAccount(a, new string('x', 60)).Ok);
        Assert.Equal(40, f.C.GetAccount(a)!.Alias.Length);
    }
}
