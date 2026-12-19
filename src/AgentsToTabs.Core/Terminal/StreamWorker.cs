using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentsToTabs.Core.Terminal;

public interface IStructuredSession
{
    event Action<string, JsonElement>? ControlRequest;
    event Action<JsonElement>? Message;
    bool Respond(string requestId, JsonNode? response, string? error = null);
    Task<JsonElement?> RequestAsync(string subtype, JsonObject? fields = null, TimeSpan? timeout = null);
    void AppendNote(string kind, string text);
}

public sealed class StreamWorker : ITerminal, IStructuredSession
{
    private readonly PipeProcess? _proc;
    private readonly Action<byte[]>? _sink;
    private readonly Lock _bufLock = new();
    private readonly LinkedList<(OutputChunk Chunk, bool Transient)> _buffer = new();
    private readonly long _maxBufferBytes;
    private readonly Lock _writeLock = new();
    private readonly ConcurrentDictionary<string, TaskCompletionSource<JsonElement?>> _pending = new();
    private long _bufferBytes;
    private long _seq;
    private int _disposed;
    private int _requestCounter;

    internal Task<JsonElement?> Initialized { get; private set; } = Task.FromResult<JsonElement?>(null);
    public string RunId { get; }
    public int ProcessId => _proc?.ProcessId ?? 0;
    public bool TerminalLineDirty => false;
    public bool Exited { get; private set; }
    public int? ExitCode { get; private set; }
    public DateTimeOffset LastOutput { get; private set; } = DateTimeOffset.UtcNow;
    public string LastError { get; private set; } = "";

    public event Action<OutputChunk>? Output;
    public event Action<int?>? ExitedEvent;
    public event Action<string, JsonElement>? ControlRequest;
    public event Action<JsonElement>? Message;

    public static readonly string[] StreamArgs =
    [
        "--print", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
        "--include-partial-messages", "--replay-user-messages", "--permission-prompt-tool", "stdio",
    ];

    private StreamWorker(string runId, PipeProcess? proc, Action<byte[]>? sink, long maxBufferBytes)
    {
        RunId = runId;
        _proc = proc;
        _sink = sink;
        _maxBufferBytes = maxBufferBytes;
    }

    public static StreamWorker Start(string runId, string exe, IReadOnlyList<string> args, string cwd, IDictionary<string, string> env, long maxBufferBytes = 8 * 1024 * 1024)
    {
        var proc = PipeProcess.Start(exe, ProcessArguments(args), cwd, ProcessEnvironment(env));
        var w = new StreamWorker(runId, proc, null, maxBufferBytes);
        new Thread(w.ReadLoop) { IsBackground = true, Name = $"stream-out-{runId}" }.Start();
        new Thread(w.ErrorLoop) { IsBackground = true, Name = $"stream-err-{runId}" }.Start();
        w.Initialized = w.RequestAsync("initialize", InitializeFields(), TimeSpan.FromSeconds(30));
        return w;
    }

    public static List<string> ProcessArguments(IReadOnlyList<string> args) => StreamArgs.Concat(args).ToList();

    public static Dictionary<string, string> ProcessEnvironment(IDictionary<string, string> env)
    {
        var e = new Dictionary<string, string>(env, StringComparer.OrdinalIgnoreCase) { ["CLAUDE_CODE_ENTRYPOINT"] = "sdk-ts" };
        e.Remove("NODE_OPTIONS");
        return e;
    }

    public static JsonObject InitializeFields() => new() { ["promptSuggestions"] = true };

    public static StreamWorker ForTests(string runId, Action<byte[]> sink) => new(runId, null, sink, 1024 * 1024);

    public static StreamWorker Virtual(string runId, long maxBufferBytes = 8 * 1024 * 1024) => new(runId, null, null, maxBufferBytes);

    public void FeedForTests(string line) => HandleLine(line);

    public void Feed(string line) => HandleLine(line);

    public void MarkExited(int? code)
    {
        Exited = true;
        ExitCode = code;
        foreach (var p in _pending.Values) p.TrySetResult(null);
    }

    private void ReadLoop()
    {
        try
        {
            using var reader = new StreamReader(_proc!.Output, new UTF8Encoding(false), false, 64 * 1024);
            while (reader.ReadLine() is { } line) HandleLine(line);
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        Exited = true;
        _proc!.WaitForExit(TimeSpan.FromSeconds(3));
        ExitCode = _proc.ExitCode;
        foreach (var p in _pending.Values) p.TrySetResult(null);
        try { ExitedEvent?.Invoke(ExitCode); } catch { }
    }

    private void ErrorLoop()
    {
        try
        {
            using var reader = new StreamReader(_proc!.Error, new UTF8Encoding(false));
            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;
                LastError = line.Length > 2000 ? line[..2000] : line;
                AppendNote("stderr", LastError);
            }
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
    }

    internal void HandleLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        LastOutput = DateTimeOffset.UtcNow;
        JsonElement root;
        try { root = JsonDocument.Parse(line).RootElement.Clone(); }
        catch (JsonException) { AppendNote("stdout", line.Length > 2000 ? line[..2000] : line); return; }
        if (root.ValueKind != JsonValueKind.Object) return;
        var type = root.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
        switch (type)
        {
            case "control_response":
                if (root.TryGetProperty("response", out var resp) && resp.ValueKind == JsonValueKind.Object
                    && resp.TryGetProperty("request_id", out var rid) && rid.GetString() is { } id && _pending.TryRemove(id, out var tcs))
                {
                    var ok = resp.TryGetProperty("subtype", out var st) && st.GetString() == "success";
                    var body = ok && resp.TryGetProperty("response", out var b) ? b : (JsonElement?)null;
                    tcs.TrySetResult(ok ? body ?? default(JsonElement) : null);
                    if (id.StartsWith("init-", StringComparison.Ordinal) && body is { } init) Retain(Line(new JsonObject { ["type"] = "app_init", ["data"] = JsonNode.Parse(init.GetRawText()) }), false);
                }
                return;
            case "keep_alive":
                return;
            case "control_request":
                Retain(line, false);
                var requestId = root.TryGetProperty("request_id", out var r) ? r.GetString() : null;
                if (requestId is not null && root.TryGetProperty("request", out var req))
                    try { ControlRequest?.Invoke(requestId, req); } catch { }
                return;
            case "stream_event":
                Retain(line, true);
                return;
            case "assistant" or "result":
                DropTransient();
                break;
        }
        Retain(type == "user" ? SlimImages(line) : line, false);
        try { Message?.Invoke(root); } catch { }
    }

    private static string Line(JsonObject o) => o.ToJsonString();

    public static string SlimImages(string line)
    {
        if (line.Length < 4096 || !line.Contains("\"base64\"", StringComparison.Ordinal)) return line;
        try
        {
            if (JsonNode.Parse(line) is not JsonObject o || o["message"]?["content"] is not JsonArray content) return line;
            var changed = false;
            foreach (var block in content)
            {
                if (block is not JsonObject b || (string?)b["type"] != "image" || b["source"] is not JsonObject src || (string?)src["type"] != "base64") continue;
                var bytes = ((string?)src["data"])?.Length * 3 / 4 ?? 0;
                b["source"] = new JsonObject { ["type"] = "omitted", ["media_type"] = (string?)src["media_type"], ["bytes"] = bytes };
                changed = true;
            }
            return changed ? o.ToJsonString() : line;
        }
        catch (JsonException) { return line; }
    }

    public void AppendNote(string kind, string text) => Retain(Line(new JsonObject { ["type"] = "app_note", ["kind"] = kind, ["text"] = text }), false);

    private void Retain(string line, bool transient)
    {
        var data = Encoding.UTF8.GetBytes(line + "\n");
        OutputChunk chunk;
        lock (_bufLock)
        {
            chunk = new OutputChunk(++_seq, data);
            _buffer.AddLast((chunk, transient));
            _bufferBytes += data.Length;
            while (_bufferBytes > _maxBufferBytes && _buffer.First is { } first)
            {
                _bufferBytes -= first.Value.Chunk.Data.Length;
                _buffer.RemoveFirst();
            }
        }
        try { Output?.Invoke(chunk); } catch { }
    }

    private void DropTransient()
    {
        lock (_bufLock)
        {
            var node = _buffer.First;
            while (node is not null)
            {
                var next = node.Next;
                if (node.Value.Transient && node != _buffer.First) { _bufferBytes -= node.Value.Chunk.Data.Length; _buffer.Remove(node); }
                node = next;
            }
        }
    }

    public (byte[] Data, long LastSeq, bool Truncated) Snapshot()
    {
        lock (_bufLock)
        {
            var ms = new MemoryStream();
            foreach (var c in _buffer) ms.Write(c.Chunk.Data);
            var truncated = _buffer.First is { } f && f.Value.Chunk.Seq > 1;
            return (ms.ToArray(), _seq, truncated);
        }
    }

    public List<OutputChunk>? Since(long seq)
    {
        lock (_bufLock)
        {
            if (_buffer.First is { } f && f.Value.Chunk.Seq > seq + 1) return null;
            return _buffer.Where(c => c.Chunk.Seq > seq).Select(c => c.Chunk).ToList();
        }
    }

    private void WriteJson(JsonNode node)
    {
        if (Exited) throw new InvalidOperationException("Claude Code has ended.");
        var bytes = Encoding.UTF8.GetBytes(node.ToJsonString() + "\n");
        lock (_writeLock)
        {
            if (_proc is null) { _sink?.Invoke(bytes); return; }
            _proc.Write(bytes);
        }
    }

    public static JsonObject UserMessage(string text, IReadOnlyList<Coordinator.ImageAttachment>? images = null)
    {
        var content = new JsonArray();
        foreach (var img in images ?? [])
            content.Add(new JsonObject { ["type"] = "image", ["source"] = new JsonObject { ["type"] = "base64", ["media_type"] = img.MediaType, ["data"] = Convert.ToBase64String(img.Data) } });
        content.Add(new JsonObject { ["type"] = "text", ["text"] = text });
        return new()
        {
            ["type"] = "user",
            ["message"] = new JsonObject { ["role"] = "user", ["content"] = content },
            ["parent_tool_use_id"] = null,
        };
    }

    public void WriteUserInput(string data) => throw new InvalidOperationException("This session has no terminal. Type in the message box.");

    public bool SubmitPrompt(string text, Func<bool> safeToEnter)
    {
        if (!safeToEnter()) return false;
        WriteJson(UserMessage(Domain.PromptPayload.Canonical(text)));
        return true;
    }

    public bool SubmitPrompt(string text, IReadOnlyList<Coordinator.ImageAttachment> images, Func<bool> safeToEnter)
    {
        if (!safeToEnter()) return false;
        WriteJson(UserMessage(Domain.PromptPayload.Canonical(text), images));
        return true;
    }

    public void Interrupt() => _ = RequestAsync("interrupt", null, TimeSpan.FromSeconds(10));

    public Task<JsonElement?> RequestAsync(string subtype, JsonObject? fields = null, TimeSpan? timeout = null)
    {
        var id = (subtype == "initialize" ? "init-" : "app-") + Interlocked.Increment(ref _requestCounter);
        var request = fields ?? new JsonObject();
        request["subtype"] = subtype;
        var tcs = new TaskCompletionSource<JsonElement?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try { WriteJson(new JsonObject { ["type"] = "control_request", ["request_id"] = id, ["request"] = request }); }
        catch { _pending.TryRemove(id, out _); return Task.FromResult<JsonElement?>(null); }
        var wait = timeout ?? TimeSpan.FromSeconds(30);
        _ = Task.Delay(wait).ContinueWith(_ => { if (_pending.TryRemove(id, out var p)) p.TrySetResult(null); });
        return tcs.Task;
    }

    public bool Respond(string requestId, JsonNode? response, string? error = null)
    {
        var body = error is null
            ? new JsonObject { ["subtype"] = "success", ["request_id"] = requestId, ["response"] = response }
            : new JsonObject { ["subtype"] = "error", ["request_id"] = requestId, ["error"] = error };
        try { WriteJson(new JsonObject { ["type"] = "control_response", ["response"] = body }); }
        catch { return false; }
        Retain(Line(new JsonObject { ["type"] = "app_answer", ["request_id"] = requestId, ["allowed"] = error is null && response?["behavior"]?.GetValue<string>() == "allow" }), false);
        return true;
    }

    public void Resize(short cols, short rows) { }

    public async Task<bool> ShutdownAsync(TimeSpan grace)
    {
        if (_proc is null) return true;
        if (!Exited)
        {
            try { await RequestAsync("interrupt", null, TimeSpan.FromSeconds(1)); } catch { }
            _proc.CloseInput();
        }
        var deadline = DateTimeOffset.UtcNow + grace;
        while (!_proc.HasExited && DateTimeOffset.UtcNow < deadline) await Task.Delay(100);
        var graceful = _proc.HasExited;
        _proc.TerminateTree();
        return graceful;
    }

    public void Kill() => _proc?.TerminateTree();

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _proc?.Dispose();
    }
}
