using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Text.Json;

namespace AgentsToTabs.Core.Ipc;

public sealed record HookRequest(string Run, string Nonce, string Kind, JsonElement Payload);
public sealed record HookResponse(string Stdout, string Stderr, int Exit)
{
    public static readonly HookResponse Empty = new("", "", 0);
}

/// <summary>
/// Private local channel for hook and status-line events. Named pipe restricted to the current Windows user
/// (PipeOptions.CurrentUserOnly), remote clients rejected, bounded payload size. Events are evidence, never authority.
/// </summary>
public sealed class HookServer : IDisposable
{
    public const int MaxPayloadBytes = 1024 * 1024;
    private readonly Func<HookRequest, Task<HookResponse>> _handler;
    private readonly CancellationTokenSource _cts = new();
    private readonly List<Task> _listeners = [];

    public string PipeName { get; }

    public HookServer(Func<HookRequest, Task<HookResponse>> handler, string? pipeName = null)
    {
        _handler = handler;
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? "user";
        var generated = $"agentstotabs-{sid}-{Environment.ProcessId}-{Guid.NewGuid():N}";
        PipeName = pipeName ?? generated[..Math.Min(90, generated.Length)];
    }

    public void Start(int listeners = 4)
    {
        for (var i = 0; i < listeners; i++) _listeners.Add(Task.Run(ListenLoop));
    }

    private async Task ListenLoop()
    {
        while (!_cts.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(PipeName, PipeDirection.InOut, NamedPipeServerStream.MaxAllowedServerInstances,
                    // CurrentUserOnly restricts the ACL to this user and verifies the owner; .NET always rejects remote clients.
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(_cts.Token);
                var s = server;
                server = null;
                _ = Task.Run(() => Serve(s));
            }
            catch (OperationCanceledException) { break; }
            catch (Exception) { await Task.Delay(200); }
            finally { server?.Dispose(); }
        }
    }

    private async Task Serve(NamedPipeServerStream s)
    {
        await using (s)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
                cts.CancelAfter(TimeSpan.FromSeconds(70));
                var line = await ReadLineBounded(s, cts.Token);
                if (line is null) return;
                HookRequest? req;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var r = doc.RootElement;
                    req = new HookRequest(
                        r.GetProperty("run").GetString() ?? "",
                        r.GetProperty("nonce").GetString() ?? "",
                        r.GetProperty("kind").GetString() ?? "",
                        r.GetProperty("payload").Clone());
                }
                catch
                {
                    return;
                }
                HookResponse resp;
                try { resp = await _handler(req); }
                catch (Exception e) { resp = new("", "Agents To Tabs could not evaluate this event: " + e.Message, 1); }
                var outJson = JsonSerializer.Serialize(new { stdout = resp.Stdout, stderr = resp.Stderr, exit = resp.Exit }) + "\n";
                var bytes = Encoding.UTF8.GetBytes(outJson);
                await s.WriteAsync(bytes, cts.Token);
                await s.FlushAsync(cts.Token);
            }
            catch { /* client disconnected */ }
        }
    }

    private static async Task<string?> ReadLineBounded(Stream s, CancellationToken ct)
    {
        var buf = new byte[8192];
        using var ms = new MemoryStream();
        while (ms.Length <= MaxPayloadBytes)
        {
            var n = await s.ReadAsync(buf, ct);
            if (n == 0) break;
            var nl = Array.IndexOf(buf, (byte)'\n', 0, n);
            if (nl >= 0) { ms.Write(buf, 0, nl); return Encoding.UTF8.GetString(ms.ToArray()); }
            ms.Write(buf, 0, n);
        }
        return ms.Length > 0 && ms.Length <= MaxPayloadBytes ? Encoding.UTF8.GetString(ms.ToArray()) : null;
    }

    public void Dispose()
    {
        _cts.Cancel();
        try { Task.WaitAll(_listeners.ToArray(), TimeSpan.FromSeconds(2)); } catch { }
    }
}
