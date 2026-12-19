using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Terminal;

namespace AgentsToTabs.Core.Providers.Codex;

public sealed record CodexSessionPlan(
    PermissionMode Mode, string ProjectPath, string? ThreadId, string? ForkFrom, string? Model, string? ApiKey, string? Title, IReadOnlyList<string> AddDirs);

public interface IHookedSession
{
    void Begin(Func<string, JsonObject, Task<string?>> hook);
}

public sealed class CodexWorker : ITerminal, IStructuredSession, IHookedSession
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);
    private readonly CodexConnection _conn;
    private readonly CodexSessionPlan _plan;
    private readonly StreamWorker _view;
    private readonly ConcurrentDictionary<string, PendingApproval> _asks = new();
    private readonly ConcurrentDictionary<string, JsonArray> _fileItems = new();
    private readonly ConcurrentDictionary<string, bool> _streaming = new();
    private readonly TaskCompletionSource<bool> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private Func<string, JsonObject, Task<string?>> _hook = (_, _) => Task.FromResult<string?>(null);
    private int _askCounter;
    private int _promptCounter;
    private int _begun;
    private string? _model;
    private string? _turnId;

    private sealed record PendingApproval(JsonElement CodexId, string Kind, JsonElement Params);

    public string RunId { get; }
    public string? ThreadId { get; private set; }
    public int ProcessId => _conn.ProcessId;
    public bool TerminalLineDirty => false;

    public event Action<OutputChunk>? Output { add => _view.Output += value; remove => _view.Output -= value; }
    public event Action<int?>? ExitedEvent;
    public event Action<string, JsonElement>? ControlRequest { add => _view.ControlRequest += value; remove => _view.ControlRequest -= value; }
    public event Action<JsonElement>? Message { add => _view.Message += value; remove => _view.Message -= value; }

    public CodexWorker(string runId, CodexConnection conn, CodexSessionPlan plan)
    {
        RunId = runId;
        _conn = conn;
        _plan = plan;
        _model = plan.Model;
        _view = StreamWorker.Virtual(runId);
        conn.Peer.Notification += OnNotification;
        conn.Peer.ServerRequest += OnServerRequest;
        conn.ErrorLine += line => _view.AppendNote("stderr", line);
        conn.ExitedEvent += code =>
        {
            _view.MarkExited(code);
            _ready.TrySetResult(false);
            try { ExitedEvent?.Invoke(code); } catch { }
        };
    }

    public static JsonObject ThreadPolicy(PermissionMode mode) => mode == PermissionMode.Turbo
        ? new JsonObject { ["approvalPolicy"] = "never", ["sandbox"] = "danger-full-access" }
        : new JsonObject { ["approvalPolicy"] = "untrusted", ["sandbox"] = "read-only" };

    public JsonObject ThreadParams()
    {
        var p = ThreadPolicy(_plan.Mode);
        p["cwd"] = _plan.ProjectPath;
        if (!string.IsNullOrWhiteSpace(_plan.Model)) p["model"] = _plan.Model;
        if (_plan.ThreadId is { } id) p["threadId"] = id;
        else if (_plan.ForkFrom is { } source) p["threadId"] = source;
        return p;
    }

    public void Begin(Func<string, JsonObject, Task<string?>> hook)
    {
        if (Interlocked.Exchange(ref _begun, 1) != 0) return;
        _hook = hook;
        _ = Task.Run(StartThreadAsync);
    }

    private async Task StartThreadAsync()
    {
        try
        {
            await _conn.InitializeAsync(Wait);
            if (!string.IsNullOrEmpty(_plan.ApiKey)) await _conn.LoginWithKeyAsync(_plan.ApiKey, Wait);
            var method = _plan.ThreadId is not null ? "thread/resume" : _plan.ForkFrom is not null ? "thread/fork" : "thread/start";
            var r = await _conn.Peer.RequestAsync(method, ThreadParams(), Wait);
            var thread = r.TryGetProperty("thread", out var t) ? t : default;
            ThreadId = Str(thread, "id") ?? throw new JsonRpcException("Codex did not open a conversation.");
            _model = Str(r, "model") ?? Str(thread, "model") ?? _model;
            if (_plan.Title is { Length: > 0 } title && method != "thread/resume")
                _ = _conn.Peer.RequestAsync("thread/name/set", new JsonObject { ["threadId"] = ThreadId, ["name"] = title }, Wait).ContinueWith(_ => { });
            _view.Feed(new JsonObject
            {
                ["type"] = "system", ["subtype"] = "init", ["session_id"] = ThreadId, ["model"] = _model, ["cwd"] = Str(r, "cwd") ?? _plan.ProjectPath,
                ["permissionMode"] = _plan.Mode == PermissionMode.Turbo ? "bypassPermissions" : "default", ["tools"] = new JsonArray(), ["slash_commands"] = new JsonArray(),
                ["agent"] = "codex",
            }.ToJsonString());
            await _hook("SessionStart", new JsonObject { ["session_id"] = ThreadId, ["source"] = method == "thread/resume" ? "resume" : method == "thread/fork" ? "fork" : "startup", ["cwd"] = _plan.ProjectPath });
            _ = Task.Run(LoadModelsAsync);
            _ready.TrySetResult(true);
        }
        catch (Exception e)
        {
            _view.AppendNote("error", "Codex could not open the conversation: " + CodexAppServer.Redact(e.Message));
            _ready.TrySetResult(false);
            _conn.Kill();
        }
    }

    private async Task LoadModelsAsync()
    {
        try
        {
            var r = await _conn.Peer.RequestAsync("model/list", new JsonObject(), Wait);
            var models = new JsonArray();
            if (r.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                foreach (var m in data.EnumerateArray())
                {
                    if (m.TryGetProperty("hidden", out var h) && h.ValueKind == JsonValueKind.True) continue;
                    if ((Str(m, "model") ?? Str(m, "id")) is not { } value) continue;
                    models.Add(new JsonObject { ["value"] = value, ["displayName"] = Str(m, "displayName") ?? value, ["description"] = Str(m, "description") ?? "" });
                }
            _view.Feed(new JsonObject { ["type"] = "app_init", ["data"] = new JsonObject { ["models"] = models, ["commands"] = new JsonArray() } }.ToJsonString());
        }
        catch (JsonRpcException) { }
    }

    private static string? Str(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static JsonNode? Node(JsonElement e) => e.ValueKind == JsonValueKind.Undefined ? null : JsonNode.Parse(e.GetRawText());

    private void Feed(JsonObject o) => _view.Feed(o.ToJsonString());

    private static JsonObject Assistant(string id, params JsonNode[] blocks) => new()
    {
        ["type"] = "assistant", ["message"] = new JsonObject { ["id"] = id, ["role"] = "assistant", ["content"] = new JsonArray(blocks) }, ["parent_tool_use_id"] = null,
    };

    private static JsonObject ToolUse(string id, string name, JsonObject input) => new() { ["type"] = "tool_use", ["id"] = id, ["name"] = name, ["input"] = input };

    private static JsonObject ToolResult(string id, string text, bool error) => new()
    {
        ["type"] = "user", ["message"] = new JsonObject
        {
            ["role"] = "user", ["content"] = new JsonArray(new JsonObject { ["type"] = "tool_result", ["tool_use_id"] = id, ["content"] = text, ["is_error"] = error }),
        },
        ["parent_tool_use_id"] = null,
    };

    private static readonly System.Text.RegularExpressions.Regex ShellWrap = new(@"^\s*""?(?:[^""]*[\\/])?(?<sh>pwsh|powershell|cmd|bash)(?:\.exe)?""?\s+(?<rest>.*)$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);

    private static string Unquote(string s)
    {
        s = s.Trim();
        return s.Length >= 2 && (s[0] == '"' && s[^1] == '"' || s[0] == '\'' && s[^1] == '\'') ? s[1..^1] : s;
    }

    public static (string Tool, string Command) Shell(string command)
    {
        var m = ShellWrap.Match(command);
        if (!m.Success) return ("Bash", command);
        var sh = m.Groups["sh"].Value.ToLowerInvariant();
        var rest = m.Groups["rest"].Value.Trim();
        var flag = sh switch { "pwsh" or "powershell" => @"(?:^|\s)-(?:Command|c)\s+(?<cmd>.*)$", "bash" => @"(?:^|\s)-l?c\s+(?<cmd>.*)$", _ => @"(?:^|\s)/[cCkK]\s+(?<cmd>.*)$" };
        var inner = System.Text.RegularExpressions.Regex.Match(rest, flag, System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Singleline);
        return (sh is "pwsh" or "powershell" ? "PowerShell" : "Bash", inner.Success ? Unquote(inner.Groups["cmd"].Value) : rest);
    }

    public static string FileTool(JsonElement change) =>
        change.TryGetProperty("kind", out var k) && Str(k, "type") is { } t ? t switch { "add" => "Write", "delete" => "Delete", _ => "Edit" } : "Edit";

    private void OnNotification(string method, JsonElement p)
    {
        switch (method)
        {
            case "turn/started":
                _turnId = p.TryGetProperty("turn", out var ts) ? Str(ts, "id") : _turnId;
                break;
            case "item/agentMessage/delta":
            {
                var id = Str(p, "itemId") ?? "codex-message";
                if (_streaming.TryAdd(id, true))
                    Feed(new JsonObject { ["type"] = "stream_event", ["event"] = new JsonObject { ["type"] = "message_start", ["message"] = new JsonObject { ["id"] = id } } });
                Feed(new JsonObject { ["type"] = "stream_event", ["event"] = new JsonObject { ["type"] = "content_block_delta", ["index"] = 0, ["delta"] = new JsonObject { ["type"] = "text_delta", ["text"] = Str(p, "delta") ?? "" } } });
                break;
            }
            case "item/started":
                if (p.TryGetProperty("item", out var started)) ItemStarted(started);
                break;
            case "item/completed":
                if (p.TryGetProperty("item", out var done)) _ = ItemCompletedAsync(done);
                break;
            case "turn/completed":
                _ = TurnCompletedAsync(p);
                break;
            case "error":
            {
                var retry = p.TryGetProperty("willRetry", out var w) && w.ValueKind == JsonValueKind.True;
                var msg = p.TryGetProperty("error", out var e) ? Str(e, "message") : null;
                _view.AppendNote(retry ? "info" : "error", CodexAppServer.Redact(msg ?? "Codex reported an error.") + (retry ? " Retrying…" : ""));
                break;
            }
            case "serverRequest/resolved":
            {
                var rid = p.TryGetProperty("requestId", out var r) ? r.GetRawText() : null;
                foreach (var (key, ask) in _asks.ToArray())
                    if (rid is not null && ask.CodexId.GetRawText() == rid && _asks.TryRemove(key, out _))
                        Feed(new JsonObject { ["type"] = "control_cancel_request", ["request_id"] = key });
                break;
            }
            case "account/rateLimits/updated":
                if (p.TryGetProperty("rateLimits", out var limits)) Feed(new JsonObject { ["type"] = "codex_rate_limits", ["rate_limits"] = Node(limits) });
                break;
            case "thread/tokenUsage/updated":
                if (p.TryGetProperty("tokenUsage", out var usage)) Feed(new JsonObject { ["type"] = "codex_token_usage", ["usage"] = Node(usage) });
                break;
        }
    }

    private void ItemStarted(JsonElement item)
    {
        var id = Str(item, "id") ?? "";
        switch (Str(item, "type"))
        {
            case "commandExecution":
            {
                var (tool, command) = Shell(Str(item, "command") ?? "");
                Feed(Assistant("tool-" + id, ToolUse(id, tool, new JsonObject { ["command"] = command, ["cwd"] = Str(item, "cwd") })));
                break;
            }
            case "fileChange":
            {
                var changes = item.TryGetProperty("changes", out var c) && c.ValueKind == JsonValueKind.Array ? c : default;
                var list = new JsonArray();
                var blocks = new List<JsonNode>();
                var n = 0;
                if (changes.ValueKind == JsonValueKind.Array)
                    foreach (var ch in changes.EnumerateArray())
                    {
                        var path = Str(ch, "path") ?? "";
                        list.Add(new JsonObject { ["path"] = path, ["tool"] = FileTool(ch) });
                        blocks.Add(ToolUse($"{id}#{n++}", FileTool(ch), new JsonObject { ["file_path"] = path, ["diff"] = Str(ch, "diff") ?? "" }));
                    }
                _fileItems[id] = list;
                if (blocks.Count > 0) Feed(Assistant("tool-" + id, [.. blocks]));
                break;
            }
            case "mcpToolCall":
                Feed(Assistant("tool-" + id, ToolUse(id, $"mcp__{Str(item, "server")}__{Str(item, "tool")}", Node(item.TryGetProperty("arguments", out var a) ? a : default) as JsonObject ?? new JsonObject())));
                break;
            case "webSearch":
                Feed(Assistant("tool-" + id, ToolUse(id, "WebSearch", new JsonObject { ["query"] = Str(item, "query") ?? "" })));
                break;
        }
    }

    private async Task ItemCompletedAsync(JsonElement item)
    {
        var id = Str(item, "id") ?? "";
        var status = Str(item, "status");
        switch (Str(item, "type"))
        {
            case "agentMessage":
                _streaming.TryRemove(id, out _);
                Feed(Assistant(id, new JsonObject { ["type"] = "text", ["text"] = Str(item, "text") ?? "" }));
                break;
            case "reasoning":
            {
                var text = item.TryGetProperty("summary", out var s) && s.ValueKind == JsonValueKind.Array
                    ? string.Join("\n\n", s.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : Str(x, "text")).Where(x => !string.IsNullOrWhiteSpace(x)))
                    : "";
                if (text.Length > 0) Feed(Assistant(id, new JsonObject { ["type"] = "thinking", ["thinking"] = text }));
                break;
            }
            case "commandExecution":
            {
                var exit = item.TryGetProperty("exitCode", out var ec) && ec.TryGetInt32(out var code) ? code : (int?)null;
                var failed = status != "completed" || exit is not null and not 0;
                var output = Str(item, "aggregatedOutput") ?? (status == "declined" ? "Declined." : "");
                Feed(ToolResult(id, output.Length > 20000 ? output[..20000] + "…" : output, failed));
                var (shellTool, shellCommand) = Shell(Str(item, "command") ?? "");
                await _hook(failed ? "PostToolUseFailure" : "PostToolUse", new JsonObject
                {
                    ["session_id"] = ThreadId, ["tool_name"] = shellTool, ["tool_use_id"] = id, ["tool_input"] = new JsonObject { ["command"] = shellCommand },
                    ["error"] = failed ? $"exit {exit?.ToString() ?? status}" : null,
                });
                break;
            }
            case "fileChange":
            {
                var failed = status != "completed";
                var changes = item.TryGetProperty("changes", out var c) && c.ValueKind == JsonValueKind.Array ? c.EnumerateArray().ToList() : [];
                for (var n = 0; n < changes.Count; n++)
                {
                    var tool = FileTool(changes[n]);
                    var path = Str(changes[n], "path") ?? "";
                    Feed(ToolResult($"{id}#{n}", failed ? (status == "declined" ? "Declined." : "The change was not applied.") : "Applied.", failed));
                    await _hook(failed ? "PostToolUseFailure" : "PostToolUse", new JsonObject
                    {
                        ["session_id"] = ThreadId, ["tool_name"] = tool == "Delete" ? "Edit" : tool, ["tool_use_id"] = $"{id}#{n}", ["tool_input"] = new JsonObject { ["file_path"] = path },
                        ["error"] = failed ? status : null,
                    });
                }
                _fileItems.TryRemove(id, out _);
                break;
            }
            case "mcpToolCall" or "webSearch":
                Feed(ToolResult(id, status == "completed" ? "Done." : status ?? "", status is "failed"));
                break;
        }
    }

    private async Task TurnCompletedAsync(JsonElement p)
    {
        var turn = p.TryGetProperty("turn", out var t) ? t : default;
        var status = Str(turn, "status") ?? "completed";
        var error = turn.ValueKind == JsonValueKind.Object && turn.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.Object ? CodexAppServer.Redact(Str(e, "message") ?? "Codex stopped with an error.") : null;
        var duration = turn.ValueKind == JsonValueKind.Object && turn.TryGetProperty("durationMs", out var d) && d.TryGetInt64(out var ms) ? ms : 0;
        _turnId = null;
        foreach (var key in _asks.Keys.ToList())
            if (_asks.TryRemove(key, out _)) Feed(new JsonObject { ["type"] = "control_cancel_request", ["request_id"] = key });
        var outcome = status switch { "completed" => "Stop", "interrupted" => "Interrupt", _ => "StopFailure" };
        await _hook(outcome, new JsonObject { ["session_id"] = ThreadId, ["error"] = error });
        Feed(new JsonObject
        {
            ["type"] = "result", ["subtype"] = status switch { "completed" => "success", "interrupted" => "error_during_execution", _ => "error" },
            ["is_error"] = status != "completed", ["result"] = error ?? (status == "interrupted" ? "Interrupted" : null), ["duration_ms"] = duration, ["session_id"] = ThreadId,
        });
    }

    private void OnServerRequest(JsonElement id, string method, JsonElement p)
    {
        switch (method)
        {
            case "item/commandExecution/requestApproval":
            {
                var (tool, command) = Shell(Str(p, "command") ?? "");
                _ = ApproveAsync(id, method, p, [(tool, new JsonObject { ["command"] = command, ["description"] = Str(p, "reason") }, (Str(p, "approvalId") ?? Str(p, "itemId") ?? ""))], Str(p, "cwd"), command.Length == 0);
                break;
            }
            case "item/fileChange/requestApproval":
            {
                var itemId = Str(p, "itemId") ?? "";
                var targets = new List<(string, JsonObject, string)>();
                if (_fileItems.TryGetValue(itemId, out var files))
                    for (var n = 0; n < files.Count; n++)
                        targets.Add(((string?)files[n]?["tool"] == "Write" ? "Write" : "Edit", new JsonObject { ["file_path"] = (string?)files[n]?["path"] ?? "" }, $"{itemId}#{n}"));
                _ = ApproveAsync(id, method, p, targets, null, Str(p, "grantRoot") is { Length: > 0 } || targets.Count == 0);
                break;
            }
            case "item/tool/requestUserInput":
                AskUser(id, method, p, "AskUserQuestion", QuestionsInput(p));
                break;
            case "mcpServer/elicitation/request":
                _conn.Peer.Respond(id, new JsonObject { ["action"] = "decline" });
                _view.AppendNote("denied", "A Codex tool asked for extra input. Agents To Tabs declined it.");
                break;
            default:
                _conn.Peer.RespondError(id, -32601, "Agents To Tabs does not support this request.");
                _view.AppendNote("denied", "Codex asked for something Agents To Tabs does not support, so it was refused.");
                break;
        }
    }

    public static JsonObject QuestionsInput(JsonElement p)
    {
        var questions = new JsonArray();
        if (p.TryGetProperty("questions", out var qs) && qs.ValueKind == JsonValueKind.Array)
            foreach (var q in qs.EnumerateArray())
            {
                var options = new JsonArray();
                if (q.TryGetProperty("options", out var os) && os.ValueKind == JsonValueKind.Array)
                    foreach (var o in os.EnumerateArray())
                        options.Add(new JsonObject { ["label"] = Str(o, "label") ?? "", ["description"] = Str(o, "description") ?? "" });
                questions.Add(new JsonObject { ["id"] = Str(q, "id"), ["question"] = Str(q, "question") ?? "", ["header"] = Str(q, "header") ?? "", ["options"] = options, ["multiSelect"] = false });
            }
        return new JsonObject { ["questions"] = questions };
    }

    private static string? Decision(string? stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout)) return null;
        try
        {
            using var doc = JsonDocument.Parse(stdout);
            return doc.RootElement.TryGetProperty("hookSpecificOutput", out var o) ? Str(o, "permissionDecision") : null;
        }
        catch (JsonException) { return null; }
    }

    private static string? Reason(string? stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout)) return null;
        try
        {
            using var doc = JsonDocument.Parse(stdout);
            return doc.RootElement.TryGetProperty("hookSpecificOutput", out var o) ? Str(o, "permissionDecisionReason") : null;
        }
        catch (JsonException) { return null; }
    }

    private async Task ApproveAsync(JsonElement id, string method, JsonElement p, List<(string Tool, JsonObject Input, string ToolUseId)> targets, string? cwd, bool mustAsk = false)
    {
        var allowed = targets.Count > 0;
        string? denied = null;
        try
        {
            foreach (var (tool, input, toolUseId) in targets)
            {
                var stdout = await _hook("PreToolUse", new JsonObject
                {
                    ["session_id"] = ThreadId, ["tool_name"] = tool, ["tool_input"] = input.DeepClone(), ["tool_use_id"] = toolUseId, ["cwd"] = cwd ?? _plan.ProjectPath,
                });
                switch (Decision(stdout))
                {
                    case "deny": denied ??= Reason(stdout) ?? "Blocked by Agents To Tabs."; break;
                    case "allow": break;
                    default: allowed = false; break;
                }
            }
        }
        catch (Exception) { denied = "Agents To Tabs could not check this action, so it was blocked."; }
        if (denied is not null)
        {
            _conn.Peer.Respond(id, new JsonObject { ["decision"] = "decline" });
            _view.AppendNote("denied", CodexAppServer.Redact(denied));
            return;
        }
        if (allowed && !mustAsk) { _conn.Peer.Respond(id, new JsonObject { ["decision"] = "accept" }); return; }
        var first = targets.FirstOrDefault();
        var shown = first.Input?.DeepClone() as JsonObject ?? new JsonObject { ["file_path"] = Str(p, "grantRoot") ?? "files outside the project" };
        if (targets.Count > 1) shown["files"] = new JsonArray(targets.Select(x => (JsonNode)JsonValue.Create((string?)x.Input["file_path"] ?? "")!).ToArray());
        if (Str(p, "reason") is { Length: > 0 } why) shown["reason"] = why;
        AskUser(id, method, p, first.Tool ?? "Edit", shown, first.ToolUseId);
    }

    private void AskUser(JsonElement id, string method, JsonElement p, string tool, JsonObject input, string? toolUseId = null)
    {
        var key = "codex-" + Interlocked.Increment(ref _askCounter);
        _asks[key] = new PendingApproval(id, method, p.Clone());
        Feed(new JsonObject
        {
            ["type"] = "control_request", ["request_id"] = key,
            ["request"] = new JsonObject { ["subtype"] = "can_use_tool", ["tool_name"] = tool, ["input"] = input, ["tool_use_id"] = toolUseId },
        });
    }

    public bool Respond(string requestId, JsonNode? response, string? error = null)
    {
        if (!_asks.TryRemove(requestId, out var ask)) return false;
        var allow = error is null && (string?)response?["behavior"] == "allow";
        JsonObject result;
        if (ask.Kind == "item/tool/requestUserInput")
        {
            var answers = new JsonObject();
            var given = response?["updatedInput"]?["answers"] as JsonObject;
            if (allow && ask.Params.TryGetProperty("questions", out var qs) && qs.ValueKind == JsonValueKind.Array)
                foreach (var q in qs.EnumerateArray())
                {
                    var text = Str(q, "question") ?? "";
                    var picked = given?[text] ?? given?[Str(q, "id") ?? ""];
                    var values = picked is JsonArray arr ? arr.Select(x => x?.ToString() ?? "").ToArray() : picked is null ? [] : [picked.ToString()];
                    answers[Str(q, "id") ?? text] = new JsonObject { ["answers"] = new JsonArray(values.Select(v => (JsonNode)JsonValue.Create(v)!).ToArray()) };
                }
            result = new JsonObject { ["answers"] = answers };
        }
        else result = new JsonObject { ["decision"] = allow ? "accept" : "decline" };
        var sent = _conn.Peer.Respond(ask.CodexId, result);
        _view.Respond(requestId, response, error);
        return sent;
    }

    public async Task<JsonElement?> RequestAsync(string subtype, JsonObject? fields = null, TimeSpan? timeout = null)
    {
        try
        {
            switch (subtype)
            {
                case "interrupt":
                    if (ThreadId is null || _turnId is null) return null;
                    return await _conn.Peer.RequestAsync("turn/interrupt", new JsonObject { ["threadId"] = ThreadId, ["turnId"] = _turnId }, timeout ?? Wait);
                case "set_model":
                    _model = (string?)fields?["model"] is { Length: > 0 } m ? m : null;
                    return JsonDocument.Parse("{}").RootElement.Clone();
                case "rename_session":
                    if (ThreadId is null) return null;
                    return await _conn.Peer.RequestAsync("thread/name/set", new JsonObject { ["threadId"] = ThreadId, ["name"] = (string?)fields?["title"] ?? "" }, timeout ?? Wait);
                default:
                    return null;
            }
        }
        catch (JsonRpcException) { return null; }
    }

    public void AppendNote(string kind, string text) => _view.AppendNote(kind, text);

    public (byte[] Data, long LastSeq, bool Truncated) Snapshot() => _view.Snapshot();

    public List<OutputChunk>? Since(long seq) => _view.Since(seq);

    public void WriteUserInput(string data) => throw new InvalidOperationException("This session has no terminal. Type in the message box.");

    public bool SubmitPrompt(string text, Func<bool> safeToEnter) => SubmitPrompt(text, [], safeToEnter);

    public bool SubmitPrompt(string text, IReadOnlyList<Coordinator.ImageAttachment> images, Func<bool> safeToEnter)
    {
        if (_conn.Exited || !safeToEnter()) return false;
        var prompt = Domain.PromptPayload.Canonical(text);
        var promptId = "codex-prompt-" + Interlocked.Increment(ref _promptCounter);
        _view.Feed(StreamWorker.UserMessage(prompt, images).ToJsonString());
        _ = Task.Run(() => SendTurnAsync(prompt, images, promptId));
        return true;
    }

    private async Task SendTurnAsync(string prompt, IReadOnlyList<Coordinator.ImageAttachment> images, string promptId)
    {
        try
        {
            if (!await _ready.Task) return;
            var hook = await _hook("UserPromptSubmit", new JsonObject { ["session_id"] = ThreadId, ["prompt"] = prompt, ["prompt_id"] = promptId });
            var input = new JsonArray();
            if (AdditionalContext(hook) is { Length: > 0 } context) input.Add(new JsonObject { ["type"] = "text", ["text"] = context });
            input.Add(new JsonObject { ["type"] = "text", ["text"] = prompt });
            foreach (var img in images)
                input.Add(new JsonObject { ["type"] = "image", ["url"] = $"data:{img.MediaType};base64,{Convert.ToBase64String(img.Data)}" });
            var turn = new JsonObject { ["threadId"] = ThreadId, ["input"] = input };
            if (_model is { Length: > 0 } model) turn["model"] = model;
            var r = await _conn.Peer.RequestAsync("turn/start", turn, Wait);
            if (r.TryGetProperty("turn", out var t) && Str(t, "id") is { } id) _turnId = id;
        }
        catch (Exception e)
        {
            _view.AppendNote("error", "Codex did not accept the message: " + CodexAppServer.Redact(e.Message));
            await _hook("StopFailure", new JsonObject { ["session_id"] = ThreadId, ["error"] = CodexAppServer.Redact(e.Message) });
            Feed(new JsonObject { ["type"] = "result", ["subtype"] = "error", ["is_error"] = true, ["result"] = CodexAppServer.Redact(e.Message), ["session_id"] = ThreadId });
        }
    }

    private static string? AdditionalContext(string? stdout)
    {
        if (string.IsNullOrWhiteSpace(stdout)) return null;
        try
        {
            using var doc = JsonDocument.Parse(stdout);
            return doc.RootElement.TryGetProperty("hookSpecificOutput", out var o) ? Str(o, "additionalContext") : null;
        }
        catch (JsonException) { return null; }
    }

    public void Interrupt() => _ = RequestAsync("interrupt", null, TimeSpan.FromSeconds(10));

    public void Resize(short cols, short rows) { }

    public async Task<bool> ShutdownAsync(TimeSpan grace)
    {
        if (!_conn.Exited)
        {
            try { await RequestAsync("interrupt", null, TimeSpan.FromSeconds(1)); } catch { }
            _conn.CloseInput();
        }
        var deadline = DateTimeOffset.UtcNow + grace;
        while (!_conn.Exited && DateTimeOffset.UtcNow < deadline) await Task.Delay(100);
        var graceful = _conn.Exited;
        _conn.Kill();
        return graceful;
    }

    public void Kill() => _conn.Kill();

    public void Dispose() => _conn.Dispose();
}
