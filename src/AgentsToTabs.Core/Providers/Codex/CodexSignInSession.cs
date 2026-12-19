using System.Text.Json;
using System.Text.Json.Nodes;
using AgentsToTabs.Core.Coordinator;

namespace AgentsToTabs.Core.Providers.Codex;

public sealed class CodexSignInSession : ISignInSession
{
    private readonly CodexConnection _conn;
    private readonly List<string> _lines = [];
    private readonly Lock _lock = new();
    private string? _loginId;
    private int _ended;

    public string AccountId { get; }
    public bool Exited { get; private set; }
    public event Action<string>? Line;
    public event Action<int?>? Ended;
    public event Action<string>? BrowserUrl;

    private CodexSignInSession(string accountId, CodexConnection conn)
    {
        AccountId = accountId;
        _conn = conn;
        conn.Peer.Notification += OnNotification;
        conn.ExitedEvent += _ => Finish(null, "Codex closed before the sign-in finished.");
    }

    public static CodexSignInSession Create(string accountId, CodexConnection conn) => new(accountId, conn);

    public async Task BeginAsync(bool deviceCode, TimeSpan timeout)
    {
        await _conn.InitializeAsync(timeout).ConfigureAwait(false);
        var r = await _conn.Peer.RequestAsync("account/login/start", new JsonObject { ["type"] = deviceCode ? "chatgptDeviceCode" : "chatgpt" }, timeout).ConfigureAwait(false);
        _loginId = Str(r, "loginId");
        if (Str(r, "authUrl") is { } url)
        {
            Emit("Your browser opens the ChatGPT sign-in page. If it does not, open: " + url);
            try { BrowserUrl?.Invoke(url); } catch { }
        }
        else if (Str(r, "verificationUrl") is { } verify)
        {
            Emit($"Open {verify} and enter the code {Str(r, "userCode") ?? "shown here"}.");
            try { BrowserUrl?.Invoke(verify); } catch { }
        }
        else throw new JsonRpcException("Codex did not start a sign-in.");
    }

    private static string? Str(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private void OnNotification(string method, JsonElement p)
    {
        if (method != "account/login/completed") return;
        var id = Str(p, "loginId");
        if (_loginId is not null && id is not null && id != _loginId) return;
        var ok = p.ValueKind == JsonValueKind.Object && p.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True;
        Finish(ok ? 0 : 1, ok ? "Codex confirmed the sign-in." : CodexAppServer.Redact(Str(p, "error") ?? "The sign-in did not finish."));
    }

    private void Finish(int? code, string message)
    {
        if (Interlocked.Exchange(ref _ended, 1) != 0) return;
        Emit(message);
        if (code is not null)
        {
            _conn.CloseInput();
            _conn.WaitForExit(TimeSpan.FromSeconds(3));
        }
        _conn.Kill();
        Exited = true;
        try { Ended?.Invoke(code); } catch { }
    }

    private void Emit(string line)
    {
        lock (_lock) { _lines.Add(line); if (_lines.Count > 200) _lines.RemoveAt(0); }
        try { Line?.Invoke(line); } catch { }
    }

    public List<string> Lines() { lock (_lock) return [.. _lines]; }

    public void Input(string text) => throw new InvalidOperationException("Codex finishes the sign-in in the browser. Nothing needs to be pasted.");

    public void Cancel()
    {
        if (_loginId is { } id && !_conn.Peer.IsClosed)
            _ = _conn.Peer.RequestAsync("account/login/cancel", new JsonObject { ["loginId"] = id }, TimeSpan.FromSeconds(3)).ContinueWith(_ => { });
        Finish(null, "Sign-in cancelled.");
    }

    public void Abort(string message) => Finish(1, CodexAppServer.Redact(message));

    public void Dispose() => _conn.Dispose();
}
