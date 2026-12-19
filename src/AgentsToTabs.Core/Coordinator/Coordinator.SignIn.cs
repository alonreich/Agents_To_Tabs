using System.Text;
using System.Text.Json;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Terminal;

namespace AgentsToTabs.Core.Coordinator;

public sealed record AuthStatus(bool LoggedIn, string Method, string? Email, string? Problem);

public interface ISignInSession : IDisposable
{
    string AccountId { get; }
    bool Exited { get; }
    event Action<string>? Line;
    event Action<int?>? Ended;
    List<string> Lines();
    void Input(string text);
    void Cancel();
}

public sealed class SignInSession : ISignInSession
{
    private readonly PipeProcess _proc;
    private readonly List<string> _lines = [];
    private readonly Lock _lock = new();

    public string AccountId { get; }
    public bool Exited { get; private set; }
    public int? ExitCode { get; private set; }
    public event Action<string>? Line;
    public event Action<int?>? Ended;

    private SignInSession(string accountId, PipeProcess proc)
    {
        AccountId = accountId;
        _proc = proc;
    }

    public static SignInSession Start(string accountId, string exe, IReadOnlyList<string> args, string cwd, IDictionary<string, string> env)
    {
        var s = new SignInSession(accountId, PipeProcess.Start(exe, args, cwd, env));
        var outDone = new Thread(() => s.Pump(s._proc.Output)) { IsBackground = true };
        var errDone = new Thread(() => s.Pump(s._proc.Error)) { IsBackground = true };
        outDone.Start();
        errDone.Start();
        new Thread(() =>
        {
            outDone.Join();
            errDone.Join();
            s._proc.WaitForExit(TimeSpan.FromSeconds(5));
            s.ExitCode = s._proc.ExitCode;
            s.Exited = true;
            try { s.Ended?.Invoke(s.ExitCode); } catch { }
        }) { IsBackground = true }.Start();
        return s;
    }

    public static string Clean(string line) =>
        System.Text.RegularExpressions.Regex.Replace(line, @"\x1B\[[0-?]*[ -/]*[@-~]|\x1B\][^\x07]*\x07|[\x00-\x08\x0B-\x1F]", "").TrimEnd();

    public static readonly TimeSpan PartialLineWait = TimeSpan.FromMilliseconds(300);

    private void Emit(string raw)
    {
        var line = Clean(raw);
        if (line.Length == 0) return;
        lock (_lock) { _lines.Add(line); if (_lines.Count > 200) _lines.RemoveAt(0); }
        try { Line?.Invoke(line); } catch { }
    }

    private void Pump(Stream s)
    {
        var decoder = new UTF8Encoding(false).GetDecoder();
        var bytes = new byte[4096];
        var chars = new char[8192];
        var pending = new StringBuilder();
        try
        {
            while (true)
            {
                var read = s.ReadAsync(bytes, 0, bytes.Length);
                if (pending.Length > 0 && !read.Wait(PartialLineWait))
                {
                    Emit(pending.ToString());
                    pending.Clear();
                }
                var n = read.GetAwaiter().GetResult();
                if (n <= 0) break;
                pending.Append(chars, 0, decoder.GetChars(bytes, 0, n, chars, 0));
                for (var i = 0; i < pending.Length; i++)
                {
                    if (pending[i] != '\n') continue;
                    Emit(pending.ToString(0, i));
                    pending.Remove(0, i + 1);
                    i = -1;
                }
            }
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        catch (AggregateException) { }
        if (pending.Length > 0) Emit(pending.ToString());
    }

    public List<string> Lines() { lock (_lock) return [.. _lines]; }

    public void Input(string text) => _proc.Write(Encoding.UTF8.GetBytes(text.Trim() + "\n"));

    public void Cancel() => _proc.TerminateTree();

    public void Dispose() => _proc.Dispose();
}

public sealed partial class Coordinator
{
    internal readonly Dictionary<string, ISignInSession> SignIns = new();
    public event Action<string, string>? SignInLine;
    public event Action<string, bool, string>? SignInEnded;
    public event Action<string, string>? SignInBrowser;
    private readonly Dictionary<string, string> _codexPrincipals = new();

    private string? SignInProblem(Account a) => a.Provider == Providers.ProviderId.Codex ? CodexSignInProblem(a) : a.Kind switch
    {
        AccountKind.ApiKey => "This account uses an API key. Change the key in Settings › Accounts instead.",
        AccountKind.ExistingLogin => "This account uses your own Claude Code sign-in, which the app never changes. Sign in once with Claude Code itself, or add a separate account here.",
        _ when a.ConfigDir is null => "This account has no private profile folder.",
        _ when Claude is null => ClaudeMissingMessage,
        _ => null,
    };

    private Dictionary<string, string> AuthEnvironment(Account a)
    {
        var env = LaunchBuilder.CuratedEnvironment();
        if (a.ConfigDir is not null) { Directory.CreateDirectory(a.ConfigDir); env["CLAUDE_CONFIG_DIR"] = a.ConfigDir; }
        if (a.Kind == AccountKind.ApiKey && ApiKeyFor(a) is { Length: > 0 } key) env["ANTHROPIC_API_KEY"] = key;
        return env;
    }

    internal static AuthStatus ParseAuthStatus(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("loggedIn", out var l) || l.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                return new AuthStatus(false, "unknown", null, "Claude Code did not report its sign-in state.");
            var logged = l.ValueKind == JsonValueKind.True;
            return new AuthStatus(logged, Str(r, "authMethod") ?? "none", Str(r, "email") ?? Str(r, "emailAddress"), null);
        }
        catch (JsonException) { return new AuthStatus(false, "unknown", null, "Claude Code did not report its sign-in state."); }
    }

    private readonly HashSet<string> _signedOut = new();

    public async Task<AuthStatus> AuthStatusAsync(string accountId, bool checkOnly = false)
    {
        Account a;
        string exe;
        lock (_gate)
        {
            if (!Accounts.TryGetValue(accountId, out a!)) return new AuthStatus(false, "none", null, "This account no longer exists.");
        }
        if (a.Provider == Providers.ProviderId.Codex) return await CodexAuthStatusAsync(a, checkOnly);
        lock (_gate)
        {
            if (Claude is null) return new AuthStatus(false, "none", null, ClaudeMissingMessage);
            exe = Claude.Path;
        }
        var env = AuthEnvironment(a);
        try
        {
            using var p = PipeProcess.Start(exe, ["auth", "status", "--json"], Path.GetTempPath(), env);
            p.CloseInput();
            var read = Task.Run(() => new StreamReader(p.Output).ReadToEnd());
            var finished = await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(20))) == read;
            if (!finished) { p.TerminateTree(); return new AuthStatus(false, "unknown", null, "Claude Code did not answer in time."); }
            var status = ParseAuthStatus(await read);
            if (!checkOnly && status.Problem is null)
            {
                lock (_gate)
                {
                    if (ShuttingDown || !Accounts.ContainsKey(a.Id)) return status;
                    if (status.LoggedIn)
                    {
                        _signedOut.Remove(a.Id);
                        VerifyAccountLocked(a);
                        if (ProviderBlocks.GetValueOrDefault(a.Id)?.Kind == Domain.RefusalKind.Authentication)
                            ReleaseProviderBlockLocked(a.Id, "signed in");
                        _usageChecks.Remove(a.Id);
                        if (_opt.StartTimers && a.Kind != AccountKind.ApiKey) _ = Task.Run(() => RefreshAccountUsageAsync(a.Id));
                    }
                    else _signedOut.Add(a.Id);
                }
                Changed();
            }
            return status with { Email = status.Email ?? a.Email };
        }
        catch (Exception e) { return new AuthStatus(false, "unknown", null, e.Message); }
    }

    public OpResult StartSignIn(string accountId, string method)
    {
        Account a;
        string exe;
        lock (_gate)
        {
            if (!Accounts.TryGetValue(accountId, out a!)) return OpResult.Fail("This account no longer exists.");
            if (SignInProblem(a) is { } problem) return OpResult.Fail(problem);
            if (SignIns.TryGetValue(accountId, out var running) && !running.Exited) return OpResult.Success(message: "Sign-in is already open.");
            exe = a.Provider == Providers.ProviderId.Codex ? Codex!.Path : Claude!.Path;
        }
        if (a.Provider == Providers.ProviderId.Codex) return StartCodexSignIn(a, exe, method);
        var flag = method switch { "console" => "--console", "sso" => "--sso", _ => "--claudeai" };
        SignInSession s;
        try { s = SignInSession.Start(accountId, exe, ["auth", "login", flag], Path.GetTempPath(), AuthEnvironment(a)); }
        catch (Exception e) { return OpResult.Fail("Could not start the sign-in: " + e.Message); }
        lock (_gate) SignIns[accountId] = s;
        s.Line += line => { try { SignInLine?.Invoke(accountId, line); } catch { } };
        s.Ended += code => _ = FinishSignInAsync(s, code);
        LogEvent("signin-start", accountId, null, null, new { method = flag });
        return OpResult.Success(message: "Your browser opens the sign-in page. Finish there, or paste the code shown in the browser here.");
    }

    private async Task FinishSignInAsync(ISignInSession s, int? code)
    {
        var status = await AuthStatusAsync(s.AccountId);
        lock (_gate)
        {
            if (SignIns.TryGetValue(s.AccountId, out var cur) && cur == s) SignIns.Remove(s.AccountId);
            LogEvent("signin-end", s.AccountId, null, null, new { code, status.LoggedIn });
        }
        s.Dispose();
        try { SignInEnded?.Invoke(s.AccountId, status.LoggedIn, status.LoggedIn ? "Signed in" + (status.Email is null ? "." : " as " + status.Email + ".") : status.Problem ?? "Sign-in did not finish."); } catch { }
        Changed();
    }

    public OpResult SignInInput(string accountId, string text)
    {
        ISignInSession? s;
        lock (_gate) SignIns.TryGetValue(accountId, out s);
        if (s is null || s.Exited) return OpResult.Fail("No sign-in is waiting.");
        if (s is Providers.Codex.CodexSignInSession) return OpResult.Fail("Codex finishes the sign-in in the browser. Nothing needs to be pasted.");
        if (string.IsNullOrWhiteSpace(text) || text.Length > 4096) return OpResult.Fail("Paste the code from the browser.");
        try { s.Input(text); return OpResult.Success(); }
        catch (Exception e) { return OpResult.Fail(e.Message); }
    }

    public OpResult CancelSignIn(string accountId)
    {
        ISignInSession? s;
        lock (_gate) SignIns.TryGetValue(accountId, out s);
        if (s is null) return OpResult.Success();
        s.Cancel();
        return OpResult.Success(message: "Sign-in cancelled.");
    }

    public List<string> SignInLines(string accountId)
    {
        lock (_gate) return SignIns.TryGetValue(accountId, out var s) ? s.Lines() : [];
    }
}
