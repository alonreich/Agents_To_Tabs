using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AgentsToTabs.Core.Providers.Codex;

namespace AgentsToTabs.Tests;

public sealed class FakeCodex
{
    public sealed record Launch(string Exe, IReadOnlyList<string> Args, string Cwd, IDictionary<string, string> Env, CodexConnection Conn);

    public ConcurrentQueue<(string Method, JsonElement Params)> Requests { get; } = new();
    public ConcurrentQueue<JsonElement> Responses { get; } = new();
    public ConcurrentQueue<string> Notes { get; } = new();
    public List<Launch> Launches { get; } = [];
    public Func<string, JsonElement, JsonNode?> Reply { get; set; } = (_, _) => new JsonObject();
    public Func<string, JsonElement, string?> Fail { get; set; } = (_, _) => null;
    public CodexConnection? Last => Launches.Count == 0 ? null : Launches[^1].Conn;

    public CodexConnection Create(string exe, IReadOnlyList<string> args, string cwd, IDictionary<string, string> env)
    {
        CodexConnection? conn = null;
        conn = CodexConnection.ForTests(bytes =>
        {
            foreach (var line in Encoding.UTF8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var root = JsonDocument.Parse(line).RootElement.Clone();
                var method = root.TryGetProperty("method", out var m) ? m.GetString() : null;
                var hasId = root.TryGetProperty("id", out var id);
                var prms = root.TryGetProperty("params", out var p) ? p : default;
                if (method is null) { Responses.Enqueue(root); continue; }
                Requests.Enqueue((method, prms));
                if (!hasId) { Notes.Enqueue(method); continue; }
                var idNode = JsonNode.Parse(id.GetRawText());
                var fail = Fail(method, prms);
                var reply = fail is not null
                    ? new JsonObject { ["id"] = idNode, ["error"] = new JsonObject { ["code"] = -32000, ["message"] = fail } }
                    : new JsonObject { ["id"] = idNode, ["result"] = Reply(method, prms) ?? new JsonObject() };
                var c = conn!;
                Task.Run(() => c.Peer.HandleLine(reply.ToJsonString()));
            }
        });
        lock (Launches) Launches.Add(new Launch(exe, args, cwd, env, conn));
        return conn;
    }

    public static void Push(CodexConnection c, string method, JsonNode prms) =>
        c.Peer.HandleLine(new JsonObject { ["method"] = method, ["params"] = prms }.ToJsonString());

    public static void Ask(CodexConnection c, int id, string method, JsonNode prms) =>
        c.Peer.HandleLine(new JsonObject { ["id"] = id, ["method"] = method, ["params"] = prms }.ToJsonString());

    public bool WaitFor(Func<bool> condition, int ms = 5000)
    {
        for (var i = 0; i < ms / 10; i++) { if (condition()) return true; Thread.Sleep(10); }
        return condition();
    }

    public List<string> Methods() => Requests.Select(r => r.Method).ToList();
}
