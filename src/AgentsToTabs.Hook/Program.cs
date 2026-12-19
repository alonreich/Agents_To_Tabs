using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

var kind = args.Length > 0 ? args[0] : "hook";
var stdin = await ReadStdinAsync();
var pipe = Environment.GetEnvironmentVariable("AGENTSTOTABS_PIPE");
var run = Environment.GetEnvironmentVariable("AGENTSTOTABS_RUN") ?? "";
var nonce = Environment.GetEnvironmentVariable("AGENTSTOTABS_NONCE") ?? "";
var failClosed = Environment.GetEnvironmentVariable("AGENTSTOTABS_FAILCLOSED") == "1";
var eventName = TryEventName(stdin);
var unreadable = kind == "hook" && eventName is null;
var isGate = kind == "hook" && eventName == "PreToolUse";

JsonElement payload;
try { payload = JsonDocument.Parse(string.IsNullOrWhiteSpace(stdin) ? "{}" : stdin).RootElement; }
catch { payload = JsonDocument.Parse("{}").RootElement; }

(string Stdout, string Stderr, int Exit)? response = null;
if (unreadable && failClosed)
{
    Console.Error.Write("Agents To Tabs could not read this hook event (it may be too large), so the action was held. Tell the user, then continue independent work.");
    return 2;
}

if (!string.IsNullOrEmpty(pipe))
{
    try
    {
        using var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(isGate ? 5000 : 2000);
        var req = JsonSerializer.Serialize(new { run, nonce, kind, payload }) + "\n";
        await client.WriteAsync(Encoding.UTF8.GetBytes(req));
        await client.FlushAsync();
        using var cts = new CancellationTokenSource(isGate ? TimeSpan.FromSeconds(55) : TimeSpan.FromSeconds(10));
        var line = await ReadLineAsync(client, cts.Token);
        if (line is not null)
        {
            using var doc = JsonDocument.Parse(line);
            var r = doc.RootElement;
            response = (r.GetProperty("stdout").GetString() ?? "", r.GetProperty("stderr").GetString() ?? "", r.GetProperty("exit").GetInt32());
        }
    }
    catch
    {
        response = null;
    }
}

if (kind == "statusline")
{
    var chain = Environment.GetEnvironmentVariable("AGENTSTOTABS_CHAIN_STATUSLINE");
    if (!string.IsNullOrWhiteSpace(chain))
    {
        var chained = RunChained(chain, stdin);
        if (chained is not null) { Console.Out.Write(chained); return 0; }
    }
    Console.Out.Write(response?.Stdout is { Length: > 0 } s ? s : "Agents To Tabs");
    return 0;
}

if (response is null)
{
    if (isGate && failClosed)
    {
        Console.Error.Write("Agents To Tabs could not verify this action (workspace unreachable), so it was held. Tell the user the workspace must be running, then continue independent work.");
        return 2;
    }
    return 0;
}

if (response.Value.Stdout.Length > 0) Console.Out.Write(response.Value.Stdout);
if (response.Value.Stderr.Length > 0) Console.Error.Write(response.Value.Stderr);
return response.Value.Exit;

static async Task<string> ReadStdinAsync()
{
    try
    {
        if (!Console.IsInputRedirected) return "";
        using var reader = new StreamReader(Console.OpenStandardInput(), Encoding.UTF8);
        var buf = new char[1024 * 1024];
        var sb = new StringBuilder();
        int n;
        while ((n = await reader.ReadAsync(buf, 0, buf.Length)) > 0)
        {
            sb.Append(buf, 0, n);
            if (sb.Length > 1024 * 1024) break;
        }
        return sb.ToString();
    }
    catch { return ""; }
}

static string? TryEventName(string json)
{
    try
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("hook_event_name", out var e) ? e.GetString() : null;
    }
    catch { return null; }
}

static async Task<string?> ReadLineAsync(Stream s, CancellationToken ct)
{
    var buf = new byte[8192];
    using var ms = new MemoryStream();
    while (true)
    {
        var n = await s.ReadAsync(buf, ct);
        if (n == 0) break;
        var nl = Array.IndexOf(buf, (byte)'\n', 0, n);
        if (nl >= 0) { ms.Write(buf, 0, nl); break; }
        ms.Write(buf, 0, n);
        if (ms.Length > 1024 * 1024) return null;
    }
    return ms.Length > 0 ? Encoding.UTF8.GetString(ms.ToArray()) : null;
}

static string? RunChained(string command, string input)
{
    try
    {
        var bash = new[] { @"C:\Program Files\Git\bin\bash.exe", @"C:\Program Files (x86)\Git\bin\bash.exe" }.FirstOrDefault(File.Exists);
        var psi = bash is not null
            ? new ProcessStartInfo(bash) { ArgumentList = { "-c", command } }
            : new ProcessStartInfo("powershell.exe") { ArgumentList = { "-NoProfile", "-Command", command } };
        psi.RedirectStandardInput = true;
        psi.RedirectStandardOutput = true;
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        using var p = Process.Start(psi)!;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        _ = Task.Run(async () =>
        {
            try { await p.StandardInput.WriteAsync(input.AsMemory(), cts.Token); p.StandardInput.Close(); } catch { }
        });
        var read = p.StandardOutput.ReadToEndAsync(cts.Token);
        try
        {
            read.Wait(cts.Token);
            p.WaitForExitAsync(cts.Token).Wait(cts.Token);
        }
        catch (Exception)
        {
            try { p.Kill(entireProcessTree: true); } catch { }
            return null;
        }
        var output = read.Result;
        return p.ExitCode == 0 && output.Length > 0 ? output : null;
    }
    catch { return null; }
}
