using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentsToTabs.Core.Providers.Codex;

public sealed class JsonRpcException(string message, int code = 0) : Exception(message)
{
    public int Code { get; } = code;
}

public sealed class JsonRpcPeer
{
    private readonly Action<byte[]> _write;
    private readonly Lock _writeLock = new();
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonElement>> _pending = new();
    private long _next;
    private volatile bool _closed;

    public event Action<string, JsonElement>? Notification;
    public event Action<JsonElement, string, JsonElement>? ServerRequest;
    public event Action<string>? Unparsed;
    public event Action? Closed;

    public JsonRpcPeer(Action<byte[]> write) => _write = write;

    public bool IsClosed => _closed;

    public void ReadAll(Stream output)
    {
        try
        {
            using var reader = new StreamReader(output, new UTF8Encoding(false), false, 64 * 1024);
            while (reader.ReadLine() is { } line) HandleLine(line);
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        Close();
    }

    public void Close()
    {
        if (_closed) return;
        _closed = true;
        foreach (var (id, tcs) in _pending.ToArray())
            if (_pending.TryRemove(id, out _)) tcs.TrySetException(new JsonRpcException("Codex has ended."));
        try { Closed?.Invoke(); } catch { }
    }

    public void HandleLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        JsonElement root;
        try { root = JsonDocument.Parse(line).RootElement.Clone(); }
        catch (JsonException) { try { Unparsed?.Invoke(line); } catch { } return; }
        if (root.ValueKind != JsonValueKind.Object) return;
        var hasId = root.TryGetProperty("id", out var id) && id.ValueKind is JsonValueKind.Number or JsonValueKind.String;
        var method = root.TryGetProperty("method", out var m) && m.ValueKind == JsonValueKind.String ? m.GetString() : null;
        var prms = root.TryGetProperty("params", out var p) ? p : default;
        if (method is not null && hasId) { try { ServerRequest?.Invoke(id, method, prms); } catch { } return; }
        if (method is not null) { try { Notification?.Invoke(method, prms); } catch { } return; }
        if (!hasId || id.ValueKind != JsonValueKind.Number || !id.TryGetInt64(out var n) || !_pending.TryRemove(n, out var tcs)) return;
        if (root.TryGetProperty("error", out var err) && err.ValueKind == JsonValueKind.Object)
        {
            var msg = err.TryGetProperty("message", out var em) && em.ValueKind == JsonValueKind.String ? em.GetString() ?? "Codex refused the request." : "Codex refused the request.";
            var code = err.TryGetProperty("code", out var ec) && ec.TryGetInt32(out var c) ? c : 0;
            tcs.TrySetException(new JsonRpcException(msg, code));
        }
        else tcs.TrySetResult(root.TryGetProperty("result", out var r) ? r : default);
    }

    private void Send(JsonObject o)
    {
        if (_closed) throw new JsonRpcException("Codex has ended.");
        var bytes = Encoding.UTF8.GetBytes(o.ToJsonString() + "\n");
        lock (_writeLock) _write(bytes);
    }

    public async Task<JsonElement> RequestAsync(string method, JsonNode? prms, TimeSpan timeout)
    {
        var id = Interlocked.Increment(ref _next);
        var tcs = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = tcs;
        try { Send(new JsonObject { ["id"] = id, ["method"] = method, ["params"] = prms ?? new JsonObject() }); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { _pending.TryRemove(id, out _); throw new JsonRpcException("Codex has ended."); }
        catch (JsonRpcException) { _pending.TryRemove(id, out _); throw; }
        var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout)).ConfigureAwait(false);
        if (done != tcs.Task) { _pending.TryRemove(id, out _); throw new JsonRpcException($"Codex did not answer {method} in time."); }
        return await tcs.Task.ConfigureAwait(false);
    }

    public bool Notify(string method, JsonNode? prms = null)
    {
        try { Send(new JsonObject { ["method"] = method, ["params"] = prms }); return true; }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException or JsonRpcException) { return false; }
    }

    public bool Respond(JsonElement id, JsonNode? result)
    {
        try { Send(new JsonObject { ["id"] = JsonNode.Parse(id.GetRawText()), ["result"] = result ?? new JsonObject() }); return true; }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException or JsonRpcException) { return false; }
    }

    public bool RespondError(JsonElement id, int code, string message)
    {
        try { Send(new JsonObject { ["id"] = JsonNode.Parse(id.GetRawText()), ["error"] = new JsonObject { ["code"] = code, ["message"] = message } }); return true; }
        catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException or JsonRpcException) { return false; }
    }
}
