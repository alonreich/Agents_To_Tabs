using System.Text;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Providers;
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
        var cts = new CancellationTokenSource(ReviseTimeout);
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m) || !Accounts.TryGetValue(m.AccountId, out a!)) { cts.Dispose(); return OpResult.Fail("This session no longer exists."); }
            if ((CapabilityProblem(m, c => c.Revise, "Revise with AI") ?? (ProviderFor(m) is null || m.Provider == ProviderId.Codex ? $"Revise with AI for {ProviderName(m.Provider)} sessions comes in a later version." : null)) is { } noRevise)
            { cts.Dispose(); return OpResult.Fail(noRevise); }
            if (Claude is null) { cts.Dispose(); return OpResult.Fail(ClaudeMissingMessage); }
            if (_revisions.ContainsKey(a.Id)) { cts.Dispose(); return OpResult.Fail("A revision is already running for this account. Wait for it or cancel it."); }
            exe = Claude.Path;
            _revisions[a.Id] = cts;
        }
        try
        {
            var call = new ReviseCall(exe, ReviseArgs, RevisePrompt.Build(draft, answers), AuthEnvironment(a), Paths.Runtime);
            string stdout;
            try { stdout = await (_opt.ReviseRunner ?? RunReviseProcessAsync)(call, cts.Token); }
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
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return OpResult.Fail("Claude Code could not be started for the revision: " + e.Message);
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
