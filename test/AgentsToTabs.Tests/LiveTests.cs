using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Terminal;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;
using Xunit;

namespace AgentsToTabs.Tests;

public sealed class LiveFactAttribute : FactAttribute
{
    public LiveFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("AGENTSTOTABS_LIVE") != "1") Skip = "Live check: set AGENTSTOTABS_LIVE=1 to run it against the real Claude Code CLI.";
    }
}

public class LiveTests
{

    private static string HookExe()
    {
        var dir = AppContext.BaseDirectory;
        var built = Path.Combine(dir, "agentstotabs-hook.exe");
        if (File.Exists(built)) return built;
        for (var i = 0; i < 8 && dir is not null; i++, dir = Path.GetDirectoryName(dir))
        {
            var candidate = Path.Combine(dir, "src", "AgentsToTabs.Hook", "bin", "Debug", "net11.0-windows", "agentstotabs-hook.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return "";
    }

    [LiveFact]
    public void ClaudeIsDiscoverable()
    {
        var best = ClaudeLocator.Best(null);
        Assert.NotNull(best);
        Assert.False(string.IsNullOrEmpty(best!.Version));
    }

    [LiveFact]
    public async Task LaunchesRealClaudeInIsolatedProfileWithoutPrompting()
    {
        using var data = new TempDir();
        using var project = new TempDir();
        var hook = HookExe();
        Assert.True(File.Exists(hook), "Build the Hook project first.");
        using var api = new FakeAnthropic();
        using var c = new Coordinator(new CoordinatorOptions
        {
            Paths = new AppPaths(data.Path), StartTimers = false, HardenFolders = false, HookExePath = hook,
            TerminalFactory = api.StartWorker,
        });
        c.Start();
        c.DetectClaude();
        Assert.NotNull(c.Claude);
        var acc = c.AddAccount(AccountKind.Subscription, "LiveSmoke").Id!;
        c.SwitchAccount(acc);
        var r = c.NewSession(acc, project.Path, Priority.Normal, PermissionMode.Project, "Smoke", start: true);
        Assert.True(r.Ok, r.Message);
        var run = c.RunFor(r.Id!);
        Assert.NotNull(run);
        string text = "";
        var deadline = DateTime.UtcNow.AddSeconds(25);
        while (DateTime.UtcNow < deadline)
        {
            var snap = c.TerminalSnapshot(run!.RunId);
            text = snap is null ? "" : Encoding.UTF8.GetString(snap.Value.Data);
            if (text.Contains("\"app_init\"") && run!.HooksObserved) break;
            await Task.Delay(250);
        }
        var settingsFile = run!.SettingsPath;
        try
        {
            Assert.True(text.Contains("\"app_init\""), "Claude Code did not answer the initialize request in stream mode.");
            Assert.True(run.HooksObserved, "The SessionStart hook did not reach the app.");
            Assert.Equal(RunState.Ready, run.State);
            Assert.True(settingsFile is not null && File.Exists(settingsFile), "Generated settings file missing.");
            Assert.StartsWith(data.Path, c.GetAccount(acc)!.ConfigDir ?? "");
            Assert.Equal(0, api.Calls);
        }
        finally
        {
            await c.ShutdownAsync();
        }
        Assert.Empty(c.LiveRuns);
    }

    private sealed class FakeAnthropic : IDisposable
    {
        private readonly HttpListener _http = new();
        public string Url { get; }
        public int Calls;
        public System.Collections.Concurrent.ConcurrentQueue<string> Bodies { get; } = new();

        public StreamWorker StartWorker(string runId, LaunchSpec spec)
        {
            var profile = spec.Env["CLAUDE_CONFIG_DIR"];
            var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in new[] { "SystemRoot", "WINDIR", "SystemDrive", "ComSpec", "PATH", "PATHEXT",
                "ProgramFiles", "ProgramFiles(x86)", "ProgramW6432", "PROCESSOR_ARCHITECTURE", "DOTNET_ROOT",
                "CLAUDE_CODE_GIT_BASH_PATH", "CLAUDE_CONFIG_DIR", "AGENTSTOTABS_PIPE", "AGENTSTOTABS_RUN",
                "AGENTSTOTABS_NONCE", "AGENTSTOTABS_FAILCLOSED", "COLORTERM", "FORCE_HYPERLINK" })
                if (spec.Env.TryGetValue(key, out var value)) env[key] = value;
            env["HOME"] = env["USERPROFILE"] = profile;
            foreach (var key in new[] { "APPDATA", "LOCALAPPDATA", "TEMP", "TMP" })
                env[key] = Directory.CreateDirectory(Path.Combine(profile, key)).FullName;
            env["ANTHROPIC_BASE_URL"] = Url;
            env["ANTHROPIC_API_KEY"] = "fake-key-for-local-test";
            env["DISABLE_TELEMETRY"] = env["DISABLE_AUTOUPDATER"] = env["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1";
            env["HTTP_PROXY"] = env["HTTPS_PROXY"] = Url;
            env["NO_PROXY"] = "127.0.0.1,localhost";
            return StreamWorker.Start(runId, spec.Exe, spec.Args, spec.Cwd, env);
        }

        public FakeAnthropic()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            Url = $"http://127.0.0.1:{port}";
            _http.Prefixes.Add(Url + "/");
            _http.Start();
            _ = Task.Run(Loop);
        }

        private async Task Loop()
        {
            while (_http.IsListening)
            {
                HttpListenerContext ctx;
                try { ctx = await _http.GetContextAsync(); } catch { return; }
                try { await Handle(ctx); } catch { }
            }
        }

        private static string Sse(string ev, object data) => $"event: {ev}\ndata: {JsonSerializer.Serialize(data)}\n\n";

        private async Task Handle(HttpListenerContext ctx)
        {
            var body = await new StreamReader(ctx.Request.InputStream).ReadToEndAsync();
            var path = ctx.Request.Url!.AbsolutePath;
            ctx.Response.ContentType = "application/json";
            if (path.EndsWith("/count_tokens")) { await Write(ctx, """{"input_tokens":12}"""); return; }
            if (!path.EndsWith("/v1/messages")) { ctx.Response.StatusCode = 404; await Write(ctx, """{"type":"error","error":{"type":"not_found_error","message":"fake"}}"""); return; }
            Interlocked.Increment(ref Calls);
            Bodies.Enqueue(body);
            using var doc = JsonDocument.Parse(body);
            var root = doc.RootElement;
            var stream = root.TryGetProperty("stream", out var st) && st.ValueKind == JsonValueKind.True;
            var hasResult = body.Contains("\"tool_result\"");
            var hasBash = root.TryGetProperty("tools", out var tools) && tools.ValueKind == JsonValueKind.Array && tools.EnumerateArray().Any(t => t.TryGetProperty("name", out var n) && n.GetString() == "Bash");
            var useTool = hasBash && !hasResult && body.Contains("say hi");
            var text = hasResult ? "All done." : body.Contains("\"type\":\"image\"") ? "I see the image." : "ok";
            var model = root.TryGetProperty("model", out var mm) ? mm.GetString() : "fake";
            if (!stream)
            {
                object content = useTool ? new object[] { new { type = "tool_use", id = "toolu_fake1", name = "Bash", input = new { command = "mkdir fake-made && echo fake-hi", description = "Say hi" } } } : new object[] { new { type = "text", text } };
                await Write(ctx, JsonSerializer.Serialize(new { id = "msg_fake", type = "message", role = "assistant", model, content, stop_reason = useTool ? "tool_use" : "end_turn", stop_sequence = (string?)null, usage = new { input_tokens = 12, output_tokens = 3 } }));
                return;
            }
            ctx.Response.ContentType = "text/event-stream";
            var sb = new StringBuilder();
            sb.Append(Sse("message_start", new { type = "message_start", message = new { id = "msg_fake" + Calls, type = "message", role = "assistant", model, content = Array.Empty<object>(), stop_reason = (string?)null, stop_sequence = (string?)null, usage = new { input_tokens = 12, output_tokens = 1 } } }));
            if (useTool)
            {
                sb.Append(Sse("content_block_start", new { type = "content_block_start", index = 0, content_block = new { type = "tool_use", id = "toolu_fake1", name = "Bash", input = new { } } }));
                sb.Append(Sse("content_block_delta", new { type = "content_block_delta", index = 0, delta = new { type = "input_json_delta", partial_json = JsonSerializer.Serialize(new { command = "mkdir fake-made && echo fake-hi", description = "Say hi" }) } }));
            }
            else
            {
                sb.Append(Sse("content_block_start", new { type = "content_block_start", index = 0, content_block = new { type = "text", text = "" } }));
                sb.Append(Sse("content_block_delta", new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text } }));
            }
            sb.Append(Sse("content_block_stop", new { type = "content_block_stop", index = 0 }));
            sb.Append(Sse("message_delta", new { type = "message_delta", delta = new { stop_reason = useTool ? "tool_use" : "end_turn", stop_sequence = (string?)null }, usage = new { output_tokens = 5 } }));
            sb.Append(Sse("message_stop", new { type = "message_stop" }));
            await Write(ctx, sb.ToString());
        }

        private static async Task Write(HttpListenerContext ctx, string s)
        {
            var b = Encoding.UTF8.GetBytes(s);
            ctx.Response.ContentLength64 = b.Length;
            await ctx.Response.OutputStream.WriteAsync(b);
            ctx.Response.Close();
        }

        public void Dispose() { try { _http.Stop(); _http.Close(); } catch { } }
    }

    [LiveFact]
    public async Task PermissionQuestionRoundTripsThroughTheAppAgainstALocalFakeApi()
    {
        using var data = new TempDir();
        using var project = new TempDir();
        using var api = new FakeAnthropic();
        var hook = HookExe();
        Assert.True(File.Exists(hook), "Build the Hook project first.");
        using var c = new Coordinator(new CoordinatorOptions
        {
            Paths = new AppPaths(data.Path), StartTimers = false, HardenFolders = false, HookExePath = hook,
            TerminalFactory = api.StartWorker,
        });
        c.Start();
        c.DetectClaude();
        var acc = c.AddAccount(AccountKind.Subscription, "LiveFake").Id!;
        c.SwitchAccount(acc);
        var r = c.NewSession(acc, project.Path, Priority.Normal, PermissionMode.Restricted, "Fake", start: true);
        Assert.True(r.Ok, r.Message);
        var mission = r.Id!;
        var run = c.RunFor(mission)!;
        string Transcript() => c.TerminalSnapshot(run.RunId) is { } s ? Encoding.UTF8.GetString(s.Data) : "";
        async Task<bool> Until(Func<bool> cond, int seconds)
        {
            var end = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < end) { if (cond()) return true; c.TickForTests(); await Task.Delay(200); }
            return cond();
        }
        try
        {
            Assert.True(await Until(() => run.State == RunState.Ready && run.IdentityVerified, 30), "Run did not become ready. " + Transcript());
            var view = c.Workspace(acc).Tabs.Single().ViewId;
            Assert.True(c.Submit(view, run.Lease.Generation, "say hi", null).Ok);
            Assert.True(await Until(() => run.PendingAsk is not null, 60), "No permission question arrived. Calls=" + api.Calls + " " + Transcript());
            Assert.Equal("Bash", run.PendingAsk!.Tool);
            Assert.Equal(RunState.AwaitingInput, run.State);
            Assert.True(c.AnswerAsk(mission, view, run.Lease.Generation, "live-op", run.PendingAsk.RequestId, true, default, null).Ok);
            Assert.True(await Until(() => Transcript().Contains("All done."), 60), "No final reply. " + Transcript());
            var full = Transcript();
            Assert.Contains("fake-hi", full);
            Assert.True(Directory.Exists(Path.Combine(project.Path, "fake-made")), "The allowed command did not run.");
            Assert.Contains("app_answer", full);
            var item = c.Queue.Values.Single(q => q.MissionId == mission);
            Assert.True(await Until(() => item.State == QueueState.Finished && run.State == RunState.Ready, 30), $"Turn did not finish: {item.State} {run.State}");
        }
        finally
        {
            await c.ShutdownAsync();
        }
        Assert.Empty(c.LiveRuns);
    }

    [LiveFact]
    public async Task PastedImageAndSessionNameReachTheRealClaudeCodeAgainstALocalFakeApi()
    {
        using var data = new TempDir();
        using var project = new TempDir();
        using var api = new FakeAnthropic();
        var hook = HookExe();
        Assert.True(File.Exists(hook), "Build the Hook project first.");
        using var c = new Coordinator(new CoordinatorOptions
        {
            Paths = new AppPaths(data.Path), StartTimers = false, HardenFolders = false, HookExePath = hook,
            TerminalFactory = api.StartWorker,
        });
        c.Start();
        c.DetectClaude();
        var acc = c.AddAccount(AccountKind.Subscription, "LiveFake").Id!;
        c.SwitchAccount(acc);
        var r = c.NewSession(acc, project.Path, Priority.Normal, PermissionMode.Project, "Image", start: true);
        Assert.True(r.Ok, r.Message);
        var mission = r.Id!;
        var run = c.RunFor(mission)!;
        string Transcript() => c.TerminalSnapshot(run.RunId) is { } s ? Encoding.UTF8.GetString(s.Data) : "";
        async Task<bool> Until(Func<bool> cond, int seconds)
        {
            var end = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < end) { if (cond()) return true; c.TickForTests(); await Task.Delay(200); }
            return cond();
        }
        try
        {
            Assert.True(await Until(() => run.State == RunState.Ready && run.IdentityVerified, 30), "Run did not become ready.");
            var view = c.Workspace(acc).Tabs.Single().ViewId;
            var png = "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==";
            var img = c.AddAttachment(mission, png);
            Assert.True(img.Ok, img.Message);
            Assert.True(c.Submit(view, run.Lease.Generation, "what is in this picture", null, attachments: [img.Id!]).Ok);
            Assert.True(await Until(() => api.Bodies.Any(b => b.Contains("\"type\":\"image\"") && b.Contains(png[..40])), 60), "The image did not reach the API. Calls=" + api.Calls);
            Assert.True(await Until(() => Transcript().Contains("I see the image."), 60), "No reply.");
            var item = c.Queue.Values.Single(q => q.MissionId == mission);
            Assert.True(await Until(() => item.State == QueueState.Finished && run.State == RunState.Ready, 30), $"Turn did not finish: {item.State} {run.State}");
            Assert.True(c.Rename(mission, "Live named session").Ok);
            var conv = c.GetMission(mission)!.ConversationId;
            var projects = Path.Combine(c.GetAccount(acc)!.ConfigDir!, "projects");
            string? File1() => Directory.Exists(projects) ? Directory.GetFiles(projects, conv + ".jsonl", SearchOption.AllDirectories).FirstOrDefault() : null;
            Assert.True(await Until(() => File1() is { } f && ExternalSessions.CustomTitle(f) == "Live named session", 30), "Claude Code did not record the new name.");
        }
        finally
        {
            await c.ShutdownAsync();
        }
        Assert.Empty(c.LiveRuns);
    }
}
