using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Terminal;

namespace AgentsToTabs.Core.Providers.Codex;

public sealed record CodexIdentity(bool LoggedIn, string Method, string? Email, string? Plan, string? UserId, string? Problem);

public static partial class CodexAppServer
{
    public static readonly string[] ForbiddenArguments =
    [
        "--dangerously-bypass-approvals-and-sandbox", "--dangerously-bypass-hook-trust", "--approve-for-me", "--trust",
        "--cyber-access-program", "--yolo",
    ];

    public static readonly string[] HiddenPrefixes = ["ANTHROPIC_", "CLAUDE_", "OPENAI_", "CODEX_", "AGENTSTOTABS_"];

    public static List<string> Arguments(bool keyInMemory) =>
        ["app-server", "--strict-config", "-c", keyInMemory ? "cli_auth_credentials_store=\"ephemeral\"" : "cli_auth_credentials_store=\"file\""];

    public static Dictionary<string, string> Environment(string codexHome)
    {
        var env = LaunchBuilder.CuratedEnvironment();
        foreach (var k in env.Keys.Where(k => HiddenPrefixes.Any(p => k.StartsWith(p, StringComparison.OrdinalIgnoreCase))).ToList()) env.Remove(k);
        env.Remove("NODE_OPTIONS");
        env["CODEX_HOME"] = codexHome;
        return env;
    }

    [GeneratedRegex(@"(sk-[A-Za-z0-9*_-]{6,}|eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_.-]+|(?i:(bearer|token|api[_-]?key)\s*[=:]?\s*)\S{8,})")]
    private static partial Regex SecretPattern();

    public static string Redact(string line) => SecretPattern().Replace(line, "[redacted]");

    public static JsonObject ClientInfo(string version) => new() { ["name"] = "agents_to_tabs", ["title"] = "Agents To Tabs", ["version"] = version };

    public static string AppVersion => typeof(CodexAppServer).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";

    public static CodexIdentity ParseAccount(JsonElement result)
    {
        if (result.ValueKind != JsonValueKind.Object) return new(false, "unknown", null, null, null, "Codex did not report its sign-in state.");
        var userId = result.TryGetProperty("userId", out var u) && u.ValueKind == JsonValueKind.String ? u.GetString() : null;
        if (!result.TryGetProperty("account", out var a) || a.ValueKind != JsonValueKind.Object) return new(false, "none", null, null, userId, null);
        string? S(string n) => a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        return new(true, S("type") ?? "unknown", S("email"), S("planType"), userId, null);
    }
}

public sealed class CodexConnection : IDisposable
{
    private readonly PipeProcess? _proc;
    private int _disposed;
    public JsonRpcPeer Peer { get; }
    public int ProcessId => _proc?.ProcessId ?? 0;
    public string LastError { get; private set; } = "";
    public bool Exited { get; private set; }
    public int? ExitCode { get; private set; }
    public event Action<string>? ErrorLine;
    public event Action<int?>? ExitedEvent;

    private CodexConnection(PipeProcess? proc, Action<byte[]> write)
    {
        _proc = proc;
        Peer = new JsonRpcPeer(write);
    }

    public static CodexConnection Start(string exe, IReadOnlyList<string> args, string cwd, IDictionary<string, string> env, string name)
    {
        if (args.Any(a => CodexAppServer.ForbiddenArguments.Contains(a, StringComparer.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Refusing an unsafe Codex option.");
        var proc = PipeProcess.Start(exe, args, cwd, env);
        var c = new CodexConnection(proc, b => proc.Write(b));
        new Thread(() =>
        {
            c.Peer.ReadAll(proc.Output);
            proc.WaitForExit(TimeSpan.FromSeconds(3));
            c.ExitCode = proc.ExitCode;
            c.Exited = true;
            try { c.ExitedEvent?.Invoke(c.ExitCode); } catch { }
        }) { IsBackground = true, Name = "codex-out-" + name }.Start();
        new Thread(() =>
        {
            try
            {
                using var reader = new StreamReader(proc.Error, new UTF8Encoding(false));
                while (reader.ReadLine() is { } line)
                {
                    var clean = Regex.Replace(line, @"\x1B\[[0-?]*[ -/]*[@-~]", "").Trim();
                    if (clean.Length == 0) continue;
                    clean = CodexAppServer.Redact(clean.Length > 2000 ? clean[..2000] : clean);
                    c.LastError = clean;
                    try { c.ErrorLine?.Invoke(clean); } catch { }
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        }) { IsBackground = true, Name = "codex-err-" + name }.Start();
        return c;
    }

    public static CodexConnection ForTests(Action<byte[]> sink) => new(null, sink);

    public void EndForTests(int? code)
    {
        Peer.Close();
        ExitCode = code;
        Exited = true;
        try { ExitedEvent?.Invoke(code); } catch { }
    }

    public async Task InitializeAsync(TimeSpan timeout)
    {
        await Peer.RequestAsync("initialize", new JsonObject { ["clientInfo"] = CodexAppServer.ClientInfo(CodexAppServer.AppVersion) }, timeout).ConfigureAwait(false);
        Peer.Notify("initialized");
    }

    public async Task<CodexIdentity> ReadAccountAsync(TimeSpan timeout) =>
        CodexAppServer.ParseAccount(await Peer.RequestAsync("account/read", new JsonObject(), timeout).ConfigureAwait(false));

    public async Task LoginWithKeyAsync(string apiKey, TimeSpan timeout) =>
        await Peer.RequestAsync("account/login/start", new JsonObject { ["type"] = "apiKey", ["apiKey"] = apiKey }, timeout).ConfigureAwait(false);

    public void CloseInput() { _proc?.CloseInput(); if (_proc is null && !Exited) EndForTests(0); }

    public bool WaitForExit(TimeSpan t) => _proc is null || _proc.WaitForExit(t);

    public void Kill() { _proc?.TerminateTree(); if (_proc is null && !Exited) EndForTests(1); }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _proc?.TerminateTree();
        _proc?.Dispose();
    }
}
