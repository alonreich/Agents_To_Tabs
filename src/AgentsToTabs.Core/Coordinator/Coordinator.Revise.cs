using System.Text;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Providers;
using AgentsToTabs.Core.Providers.Codex;
using AgentsToTabs.Core.Terminal;

namespace AgentsToTabs.Core.Coordinator;

public sealed record ReviseCall(string Exe, IReadOnlyList<string> Args, string Input, IDictionary<string, string> Env, string Cwd);

public sealed partial class Coordinator
{
    public static readonly TimeSpan ReviseTimeout = TimeSpan.FromMinutes(3);
    public const int MaxReviseOutputBytes = 2 * 1024 * 1024;
    public static readonly string[] ReviseArgs = ["-p", "--output-format", "json", "--no-session-persistence", "--setting-sources", "", "--strict-mcp-config", "--tools", ""];
    private readonly Dictionary<string, CancellationTokenSource> _revisions = new();

    public async Task<OpResult> ReviseAsync(string missionId, string draft, IReadOnlyList<ReviseAnswer>? answers)
    {
        if (RevisePrompt.Problem(draft, answers) is { } problem) return OpResult.Fail(problem);
        Account a;
        string exe;
        string? codexKey = null;
        ProviderId engine;
        var cts = new CancellationTokenSource(ReviseTimeout);
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m) || !Accounts.TryGetValue(m.AccountId, out a!)) { cts.Dispose(); return OpResult.Fail("This session no longer exists."); }
            if ((CapabilityProblem(m, c => c.Revise, "Revise with AI") ?? (ProviderFor(m) is null ? $"Revise with AI for {ProviderName(m.Provider)} sessions comes in a later version." : null)) is { } noRevise)
            { cts.Dispose(); return OpResult.Fail(noRevise); }
            engine = ReviseEngineFor(m);
            if (a.Provider != engine)
            {
                var other = Accounts.Values.OrderBy(x => x.Alias, StringComparer.OrdinalIgnoreCase).FirstOrDefault(x => x.Provider == engine && !_signedOut.Contains(x.Id));
                if (other is null) { cts.Dispose(); return OpResult.Fail($"Add a {ProviderName(engine)} account to revise with {ProviderName(engine)}, or change Revise with AI in Settings › General."); }
                a = other;
            }
            if (engine == ProviderId.Codex)
            {
                if (CodexProblem() is { } codexProblem) { cts.Dispose(); return OpResult.Fail(codexProblem); }
                if (a.ConfigDir is null) { cts.Dispose(); return OpResult.Fail("This account has no private profile folder."); }
                if (a.Kind == AccountKind.ApiKey && (codexKey = ApiKeyFor(a)) is null) { cts.Dispose(); return OpResult.Fail("No API key is saved for this account."); }
                exe = Codex!.Path;
            }
            else
            {
                if (Claude is null) { cts.Dispose(); return OpResult.Fail(ClaudeMissingMessage); }
                exe = Claude.Path;
            }
            if (_revisions.ContainsKey(a.Id)) { cts.Dispose(); return OpResult.Fail("A revision is already running for this account. Wait for it or cancel it."); }
            _revisions[a.Id] = cts;
        }
        try
        {
            string stdout;
            try
            {
                stdout = engine == ProviderId.Codex
                    ? await ReviseWithCodexAsync(exe, a.ConfigDir!, codexKey, RevisePrompt.Build(draft, answers), cts.Token)
                    : await (_opt.ReviseRunner ?? RunReviseProcessAsync)(new ReviseCall(exe, ReviseArgs, RevisePrompt.Build(draft, answers), AuthEnvironment(a), Paths.Runtime), cts.Token);
            }
            catch (OperationCanceledException)
            {
                bool byUser;
                lock (_gate) byUser = _reviseCanceled.Remove(a.Id);
                return byUser ? OpResult.Cancelled("Revision canceled.") : OpResult.Fail("The AI did not answer in time. Try again.");
            }
            var revision = RevisePrompt.ParseCliOutput(stdout, out var error);
            if (revision is null) return OpResult.Fail(error ?? "The AI answer could not be read. Try again.");
            LogEvent("revise", a.Id, missionId, null, new { questions = revision.Questions.Count, final = answers is { Count: > 0 } });
            return OpResult.Success(data: new
            {
                corrected = revision.Corrected,
                questions = revision.Questions.Select(q => new { question = q.Question, options = q.Options }).ToList(),
                improved = revision.Improved,
                billed = a.Kind == AccountKind.ApiKey,
                account = a.Alias,
            });
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException or JsonRpcException or KeyNotFoundException)
        {
            return OpResult.Fail($"{ProviderName(engine)} could not be started for the revision: " + CodexAppServer.Redact(e.Message));
        }
        finally
        {
            lock (_gate)
            {
                if (_revisions.TryGetValue(a.Id, out var cur) && cur == cts) _revisions.Remove(a.Id);
                _reviseCanceled.Remove(a.Id);
            }
            cts.Dispose();
        }
    }

    private readonly HashSet<string> _reviseCanceled = new();

    internal ProviderId ReviseEngineFor(Mission m) => Settings.ReviseWith switch
    {
        "claude" => ProviderId.ClaudeCode,
        "codex" => ProviderId.Codex,
        _ => m.Provider,
    };

    private async Task<string> ReviseWithCodexAsync(string exe, string home, string? key, string prompt, CancellationToken ct)
    {
        using var c = OpenCodex(exe, home, key is not null, "revise");
        using var reg = ct.Register(c.Kill);
        var text = "";
        var done = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        c.Peer.Notification += (method, p) =>
        {
            if (method == "item/completed" && p.TryGetProperty("item", out var item) && Str(item, "type") == "agentMessage") text = Str(item, "text") ?? text;
            else if (method == "turn/completed") done.TrySetResult(p.TryGetProperty("turn", out var t) ? Str(t, "status") ?? "completed" : "completed");
        };
        c.Peer.ServerRequest += (id, method, _) =>
        {
            if (method.EndsWith("/requestApproval", StringComparison.Ordinal)) c.Peer.Respond(id, new System.Text.Json.Nodes.JsonObject { ["decision"] = "decline" });
            else c.Peer.RespondError(id, -32601, "Not available during a revision.");
        };
        c.ExitedEvent += _ => done.TrySetCanceled();
        await c.InitializeAsync(CodexAnswerWait);
        if (key is not null) await c.LoginWithKeyAsync(key, CodexAnswerWait);
        var thread = await c.Peer.RequestAsync("thread/start", new System.Text.Json.Nodes.JsonObject
        {
            ["cwd"] = Paths.Runtime, ["approvalPolicy"] = "untrusted", ["sandbox"] = "read-only", ["ephemeral"] = true,
        }, CodexAnswerWait);
        var threadId = thread.GetProperty("thread").GetProperty("id").GetString();
        await c.Peer.RequestAsync("turn/start", new System.Text.Json.Nodes.JsonObject
        {
            ["threadId"] = threadId, ["input"] = new System.Text.Json.Nodes.JsonArray(new System.Text.Json.Nodes.JsonObject { ["type"] = "text", ["text"] = prompt }),
        }, CodexAnswerWait);
        string status;
        try { status = await done.Task.WaitAsync(ct); }
        catch (TaskCanceledException) when (!ct.IsCancellationRequested) { throw new InvalidOperationException("Codex stopped before it answered."); }
        return System.Text.Json.JsonSerializer.Serialize(new { type = "result", is_error = status != "completed", result = status == "completed" ? text : "Codex could not finish the revision." });
    }

    public OpResult CancelRevise(string missionId)
    {
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m) || !_revisions.TryGetValue(m.AccountId, out var cts)) return OpResult.Success(message: "Nothing to cancel.");
            _reviseCanceled.Add(m.AccountId);
            try { cts.Cancel(); } catch (ObjectDisposedException) { }
        }
        return OpResult.Success(message: "Revision canceled.");
    }

    internal static async Task<string> RunReviseProcessAsync(ReviseCall call, CancellationToken ct)
    {
        Directory.CreateDirectory(call.Cwd);
        using var p = PipeProcess.Start(call.Exe, call.Args, call.Cwd, call.Env);
        using var kill = ct.Register(() => { try { p.TerminateTree(); } catch { } });
        var errors = Task.Run(async () => { try { await p.Error.CopyToAsync(Stream.Null, ct); } catch { } }, CancellationToken.None);
        var input = Encoding.UTF8.GetBytes(call.Input);
        await Task.Run(() => { p.Write(input); p.CloseInput(); }, ct);
        using var buffer = new MemoryStream();
        var chunk = new byte[16384];
        int n;
        while ((n = await p.Output.ReadAsync(chunk, ct)) > 0)
        {
            if (buffer.Length + n > MaxReviseOutputBytes) { p.TerminateTree(); throw new InvalidOperationException("the answer was too large."); }
            buffer.Write(chunk, 0, n);
        }
        ct.ThrowIfCancellationRequested();
        await errors;
        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
