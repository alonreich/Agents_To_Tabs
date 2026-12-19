using System.Text;
using System.Text.Json;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.History;
using AgentsToTabs.Core.Ipc;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Providers;
using AgentsToTabs.Core.Providers.Codex;
using AgentsToTabs.Core.Terminal;

namespace AgentsToTabs.Core.Coordinator;

public sealed partial class Coordinator
{

    public OpResult StartRun(string missionId, bool resume)
    {
        Run run;
        Mission m;
        Project p;
        Account acc;
        lock (_gate)
        {
            if (ShuttingDown) return OpResult.Fail("The workspace is exiting.");
            if (!Missions.TryGetValue(missionId, out m!)) return OpResult.Fail("This session no longer exists.");
            if (RunFor(missionId) is { } existing) return OpResult.Success(existing.RunId, "Reconnected");
            p = Projects[m.ProjectId];
            acc = Accounts[m.AccountId];
            if (VerifyProjectIdentity(p) is { } problem) return OpResult.Fail(problem);
            if (p.OwnerAccountId != m.AccountId) return OpResult.Fail("This project is owned by another account.");
            if (p.TransferState != "None") return OpResult.Fail("This project is in a transfer or handover. Reclaim it first.");
            if (ProviderProblem(m, acc) is { } providerProblem) return OpResult.Fail(providerProblem);
            if (m.Provider == ProviderId.Codex) { if (CodexProblem() is { } codexProblem) return OpResult.Fail(codexProblem); }
            else if (Claude is null) return OpResult.Fail(ClaudeMissingMessage);
            if (m.External && ExternalActivityFor(m) is var ext && ext != "closed")
                return OpResult.Fail(ext == "active"
                    ? "This conversation was written to in the last few minutes, so it is open in another terminal. Close it there, then try again."
                    : "Claude Code is running in another window and it might be this conversation. Close it there, or choose \"I closed it\" on the tab.");
            if (m.Mode == PermissionMode.Turbo && !m.TurboLaunchApproved) { m.Mode = PermissionMode.Project; SaveMission(m); }
            if (m.Provider == ProviderId.ClaudeCode && ProtectionProblem(m.Mode) is { } unsupported) return OpResult.Fail(unsupported);
            m.TurboLaunchApproved = false;
            var runId = Ids.New("run");
            var lease = new ControlLease(runId, m.AccountId);
            run = new Run
            {
                RunId = runId, MissionId = m.Id, AccountId = m.AccountId, ProjectId = p.Id, Nonce = "", Mode = m.Mode,
                Lease = lease, OwnerGeneration = p.OwnerGeneration, Provider = ProviderFor(m)!,
            };
            Runs[runId] = run;
            foreach (var v in Workspace(m.AccountId).Tabs.Where(t => t.MissionId == m.Id).OrderBy(t => t.Role == ViewRole.Controller ? 0 : 1).ToList())
                v.Role = lease.Attach(v.ViewId) ? ViewRole.Controller : ViewRole.Mirror;
            if (m.Mode == PermissionMode.Turbo) m.TurboRunId = runId;
            m.Interrupted = false;
            m.Holds.Remove(HoldKinds.Restart);
            m.LastActive = Now;
            SaveMission(m);
            StartCaptureLocked(p.Id);
        }
        try
        {
            PruneGrantsLocked(p);
            foreach (var g in p.Grants.Where(g => g.Scope == "session" && g.RunIds.Count == 0)) g.RunIds.Add(run.RunId);
            SaveProject(p);
            var addDirs = p.Grants.Where(g => g.Kind == "folder" && GrantLifetime.UsableAtLaunch(g, Now, RunLive) && (g.Scope != "session" || g.RunIds.Contains(run.RunId))).Select(g => g.Target).ToList();
            var runtime = Paths.ProfileRuntimeDir(acc.Id);
            var codex = run.Provider.Id == ProviderId.Codex;
            var spec = run.Provider.BuildLaunch(new LaunchRequest(codex ? Codex!.Path : Claude!.Path, _opt.HookExePath, acc, ApiKeyFor(acc), m, p.Path, resume, m.Mode, addDirs,
                run.RunId, Hooks.PipeName, runtime, codex ? null : LaunchBuilder.ExistingStatusLine(acc.Kind == AccountKind.ExistingLogin ? null : acc.ConfigDir)));
            run.SettingsPath = spec.SettingsPath;
            run.Nonce = spec.Nonce;
            var worker = _opt.TerminalFactory?.Invoke(run.RunId, spec) ?? run.Provider.Start(run.RunId, spec);
            run.Worker = worker;
            worker.Output += chunk => { try { TerminalOutput?.Invoke(run.RunId, chunk); } catch { } };
            worker.ExitedEvent += code => OnRunExited(run, code);
            AttachStructured(run, worker);
            if (worker is IHookedSession hooked)
                hooked.Begin(async (name, payload) =>
                {
                    payload["hook_event_name"] = name;
                    var resp = await HandleHookAsync(new HookRequest(run.RunId, run.Nonce, "hook", JsonSerializer.SerializeToElement(payload)));
                    return resp.Stdout;
                });
            LogEvent("run-start", run.AccountId, run.MissionId, run.RunId, new { resume, mode = run.Mode.ToString(), pid = worker.ProcessId, cli = codex ? Codex!.Version : Claude!.Version, provider = run.Provider.Id.ToString() });
        }
        catch (Exception e)
        {
            lock (_gate)
            {
                run.State = RunState.Failed;
                Runs.TryRemove(run.RunId, out _);
                if (m.TurboRunId == run.RunId)
                {
                    m.TurboRunId = null;
                    if (m.Mode == PermissionMode.Turbo) m.Mode = PermissionMode.Project;
                    SaveMission(m);
                }
                AddNotice(new Notice
                {
                    AccountId = m.AccountId, MissionId = m.Id, Kind = "failure", Actionable = true, GroupKey = "launch-" + m.Id,
                    Headline = $"Could not start {ProviderName(m.Provider)}", Sentence = e.Message, ActionLabel = "Updates and tools", Action = "settings:components",
                });
            }
            Changed();
            return OpResult.Fail($"Could not start {ProviderName(m.Provider)}: " + e.Message);
        }
        if (m.StartCommit is null && GitOps.IsRepo(p.Path))
            _ = Task.Run(() =>
            {
                var (_, commit, _) = GitInfo(p.Path);
                if (commit is null) return;
                lock (_gate) if (m.StartCommit is null) { m.StartCommit = commit; SaveMission(m); }
            });
        Changed();
        return OpResult.Success(run.RunId, resume ? "Restored" : "Started");
    }

    private void OnRunExited(Run run, int? code)
    {
        lock (_gate)
        {
            var wasStopping = run.StopRequested || run.Retiring || ShuttingDown;
            run.State = code == 0 || wasStopping ? RunState.Stopped : RunState.Failed;
            run.StateSince = Now;
            if (Missions.TryGetValue(run.MissionId, out var m))
            {
                if (m.TurboRunId == run.RunId) { m.TurboRunId = null; if (m.Mode == PermissionMode.Turbo) m.Mode = PermissionMode.Project; }
                foreach (var q in Queue.Values.Where(q => q.MissionId == m.Id && QueueMachine.IsInFlight(q.State)).ToList())
                {
                    if (q.State == QueueState.DispatchAttempted) { q.State = QueueState.DeliveryUncertain; Hold(m.Id, HoldKinds.DeliveryUncertain); }
                    else { q.State = QueueState.Interrupted; q.FinishedAt = Now; q.Outcome = "Process ended · outcome unknown"; }
                    SaveQueue(q);
                }
                if (!wasStopping)
                {
                    m.Interrupted = true;
                    m.InterruptedNote = $"{ProviderName(m.Provider)} exited unexpectedly (code {code?.ToString() ?? "unknown"})";
                    AddNotice(new Notice
                    {
                        AccountId = m.AccountId, MissionId = m.Id, Kind = "failure", Actionable = true, GroupKey = "exit-" + m.Id,
                        Headline = $"{m.DisplayName()} stopped", Sentence = m.InterruptedNote, ActionLabel = "Review", Action = "open:" + m.Id,
                    });
                }
                m.LastRunState = "Stopped";
                m.LastRunEndedAt = Now;
                SaveMission(m);
                BumpPeers(m.ProjectId);
            }
            foreach (var (key, res) in Reservations.Where(kv => kv.Value.RunId == run.RunId).ToList())
            {
                if (wasStopping) Reservations.Remove(key);
                else Reservations[key] = res with { Uncertain = true, Expires = Now.AddMinutes(1) };
            }
            Runs.TryRemove(run.RunId, out _);
            if (Projects.TryGetValue(run.ProjectId, out var exitedProject)) PruneGrantsLocked(exitedProject);
            var keep = run.Lease.ControllerViewId;
            var views = Workspaces.Values.SelectMany(w => w.Tabs).Where(t => t.MissionId == run.MissionId).ToList();
            if (keep is null || views.All(t => t.ViewId != keep)) keep = views.FirstOrDefault()?.ViewId;
            foreach (var v in views) v.Role = v.ViewId == keep ? ViewRole.Controller : ViewRole.Mirror;
            try { if (run.SettingsPath is not null) File.Delete(run.SettingsPath); } catch { }
            StopCaptureIfUnusedLocked(run.ProjectId);
        }
        run.Worker?.Dispose();
        LogEvent("run-exit", run.AccountId, run.MissionId, run.RunId, new { code });
        try { TerminalExited?.Invoke(run.RunId, code); } catch { }
        Changed();
    }

    public async Task StopRunAsync(Run run, string reason)
    {
        lock (_gate)
        {
            run.StopRequested = true;
            run.StopRequestedAt = Now;
            if (run.State != RunState.Stopped) run.State = RunState.Stopping;
        }
        Changed();
        if (run.Worker is { } w)
        {
            var graceful = await w.ShutdownAsync(TimeSpan.FromSeconds(ShuttingDown ? 4 : 6));
            LogEvent("run-stop", run.AccountId, run.MissionId, run.RunId, new { reason, graceful });
        }
    }

    public Task<OpResult> StopMissionProcess(string missionId)
    {
        var run = RunFor(missionId);
        if (run is null) return Task.FromResult(OpResult.Fail("Not running."));
        return StopRunAsync(run, "User stopped process").ContinueWith(_ => OpResult.Success());
    }

    public OpResult TerminalInput(string viewId, long leaseGen, string opId, string data)
    {
        Run? run;
        lock (_gate)
        {
            var (_, v) = FindView(viewId);
            if (v is null) return OpResult.Fail("Unknown view.");
            run = RunFor(v.MissionId);
            if (run?.Worker is null) return OpResult.Fail("Not running.");
            var err = run.Lease.Validate(new MutationContext(run.RunId, run.AccountId, Projects[run.ProjectId].OwnerGeneration, viewId, leaseGen, opId),
                Projects[run.ProjectId].OwnerGeneration);
            if (err is not null) return OpResult.Fail(err);
        }
        lock (run.InputLock)
        {
            try { run.Worker.WriteUserInput(data); }
            catch (Exception e) { return OpResult.Fail(e.Message); }
        }
        return OpResult.Success();
    }

    public OpResult TerminalResize(string viewId, long leaseGen, short cols, short rows)
    {
        lock (_gate)
        {
            var (_, v) = FindView(viewId);
            if (v is null) return OpResult.Fail("Unknown view.");
            var run = RunFor(v.MissionId);
            if (run?.Worker is null) return OpResult.Fail("Not running.");
            if (!run.Lease.IsController(viewId) || run.Lease.Generation != leaseGen) return OpResult.Fail("Mirror cannot resize.");
            run.Worker.Resize(cols, rows);
        }
        return OpResult.Success();
    }

    public (byte[] Data, long Seq, bool Truncated)? TerminalSnapshot(string runId) =>
        Runs.TryGetValue(runId, out var r) && r.Worker is { } w ? w.Snapshot() : null;

    public (List<OutputChunk> Chunks, bool Evicted) TerminalSince(string runId, long seq)
    {
        if (!Runs.TryGetValue(runId, out var r) || r.Worker is not { } w) return ([], false);
        return w.Since(seq) is { } list ? (list, false) : (AllRetained(w), true);
    }

    private static List<OutputChunk> AllRetained(ITerminal w)
    {
        var (data, last, _) = w.Snapshot();
        return data.Length == 0 ? [] : [new OutputChunk(last, data)];
    }

    public void Heartbeat(string viewId)
    {
        lock (_gate)
        {
            var (_, v) = FindView(viewId);
            if (v is null || RunFor(v.MissionId) is not { } r || !r.Lease.Heartbeat(viewId)) return;
        }
        Changed();
    }

    public OpResult TakeControl(string viewId)
    {
        lock (_gate)
        {
            var (ws, v) = FindView(viewId);
            if (v is null) return OpResult.Fail("Unknown view.");
            var run = RunFor(v.MissionId);
            if (run is null)
            {
                foreach (var t in ws!.Tabs.Where(t => t.MissionId == v.MissionId)) t.Role = t.ViewId == viewId ? ViewRole.Controller : ViewRole.Mirror;
                SaveWorkspace(ws);
                Changed();
                return OpResult.Success(viewId);
            }
            var gen = run.Lease.TakeControl(viewId);
            foreach (var t in ws!.Tabs.Where(t => t.MissionId == v.MissionId))
                t.Role = t.ViewId == viewId ? ViewRole.Controller : ViewRole.Mirror;
            SaveWorkspace(ws);
            LogEvent("take-control", run.AccountId, run.MissionId, run.RunId, new { viewId, gen });
        }
        Changed();
        return OpResult.Success(viewId);
    }

    public async Task<OpResult> SetMode(string missionId, PermissionMode mode)
    {
        Run? restart = null;
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return OpResult.Fail("This session no longer exists.");
            if (mode == PermissionMode.Turbo && CapabilityProblem(m, c => c.Turbo, "Turbo") is { } noTurbo) return OpResult.Fail(noTurbo);
            var run = RunFor(missionId);
            if (run is not null && (run.Busy || run.State == RunState.AwaitingInput))
                return OpResult.Fail("Finish or stop the current turn before changing mode.");
            if (ProtectionProblem(mode) is { } unsupported) return OpResult.Fail(unsupported);
            if (mode == PermissionMode.Turbo && !Settings.TurboRiskAccepted) return new(false, "Accept the Turbo risks first.", null, new { needsWaiver = true });
            m.Mode = mode;
            m.TurboRunId = null;
            m.TurboLaunchApproved = mode == PermissionMode.Turbo;
            SaveMission(m);
            restart = run;
        }
        if (restart is null)
        {
            Changed();
            return OpResult.Success(message: mode == PermissionMode.Turbo ? "Turbo applies to the next start of this session only." : $"{ModeName(mode)} applies from the next start.");
        }
        await StopRunAsync(restart, "Mode change");
        for (var i = 0; i < 50 && RunFor(missionId) is not null; i++) await Task.Delay(100);
        var started = RunFor(missionId) is null ? StartRun(missionId, resume: Missions[missionId].Started) : OpResult.Fail("The previous process did not stop.");
        PermissionMode effective;
        lock (_gate)
        {
            var m = Missions[missionId];
            if (!started.Ok)
            {
                if (m.Mode == PermissionMode.Turbo) m.Mode = PermissionMode.Project;
                m.TurboLaunchApproved = false;
                SaveMission(m);
            }
            effective = RunFor(missionId)?.Mode ?? m.Mode;
        }
        Changed();
        if (!started.Ok) return OpResult.Fail($"The session could not restart in {ModeName(mode)}: {started.Message} Mode is now {ModeName(effective)}.");
        return OpResult.Success(message: effective == PermissionMode.Turbo
            ? "Turbo: maximum native autonomy under your Windows account. It can reach other profiles and send data outside approved destinations. Expires when this process ends."
            : $"Running in {ModeName(effective)}.");
    }

    internal static string? ProtectionState(Run? run) => run switch
    {
        null => null,
        { Mode: PermissionMode.Turbo } => "Turbo · no workspace protection",
        { ProtectionVerified: true } => "Protection verified · a workspace check answered",
        { HooksObserved: true } => "Protection connected · not yet exercised by a tool",
        _ => "Protection not confirmed yet · nothing is sent automatically",
    };

    internal static IAgentProvider? ProviderFor(Mission m) => AgentProviders.TryFor(m.Provider);

    internal static string ProviderName(ProviderId id) => ProviderCatalog.Info(id).DisplayName;

    internal static string? CapabilityProblem(Mission m, Func<ProviderCapabilities, bool> has, string feature) =>
        has(ProviderCatalog.Info(m.Provider).Capabilities) ? null : $"{feature} is not available for {ProviderName(m.Provider)} sessions.";

    internal static string? ProviderProblem(Mission m, Account acc) =>
        m.Provider != acc.Provider
            ? $"This session runs on {ProviderName(m.Provider)}, but its account uses {ProviderName(acc.Provider)}. Open it with a {ProviderName(m.Provider)} account."
            : ProviderFor(m) is null ? $"{ProviderName(m.Provider)} sessions cannot run in this version yet." : null;

    private static string ModeName(PermissionMode m) => m switch { PermissionMode.Turbo => "Turbo", PermissionMode.Restricted => "Restricted Mode", _ => "Project Mode" };

    internal string? ProtectionProblem(PermissionMode mode)
    {
        if (mode == PermissionMode.Turbo) return null;
        if (_opt.TerminalFactory is null && !File.Exists(_opt.HookExePath))
            return "The protection helper is missing, so this mode cannot be enforced. Reinstall Agents To Tabs, or choose Turbo knowingly.";
        bool Has(string prefix) => Capabilities.Any(c => c.Name.StartsWith(prefix, StringComparison.Ordinal) && c.Available);
        if (!Has("Hooks: PreToolUse"))
            return "This Claude Code version cannot run the workspace checks. Update Claude Code (Settings › Updates and tools).";
        if (mode == PermissionMode.Project && !Has("Hooks: fail-closed"))
            return "This Claude Code version cannot block a tool when the workspace check fails, so Project Mode is unavailable. Update Claude Code, or use Restricted Mode.";
        return null;
    }

    internal Task<HookResponse> HookForTests(string runId, object payload)
    {
        var run = Runs[runId];
        return HandleHookAsync(new HookRequest(runId, run.Nonce, "hook", JsonSerializer.SerializeToElement(payload)));
    }

    internal Task<HookResponse> StatusForTests(string runId, object payload)
    {
        var run = Runs[runId];
        return HandleHookAsync(new HookRequest(runId, run.Nonce, "statusline", JsonSerializer.SerializeToElement(payload)));
    }

    private async Task<HookResponse> HandleHookAsync(HookRequest req)
    {
        if (!Runs.TryGetValue(req.Run, out var run) || run.Nonce.Length == 0 || !CryptoEquals(run.Nonce, req.Nonce))
        {
            var ev = req.Payload.ValueKind == JsonValueKind.Object && req.Payload.TryGetProperty("hook_event_name", out var e) ? e.GetString() : null;
            return ev == "PreToolUse"
                ? new HookResponse("", "Agents To Tabs could not match this session; action held.", 2)
                : HookResponse.Empty;
        }
        if (req.Kind == "statusline") return HandleStatusLine(run, req.Payload);
        var name = req.Payload.ValueKind == JsonValueKind.Object && req.Payload.TryGetProperty("hook_event_name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() ?? "" : "";
        if (name.Length == 0) return HookResponse.Empty;
        run.HooksObserved = true;
        run.LastEventAt = Now;
        var written = name == "PostToolUse" ? WrittenFileHash(run, req.Payload) : null;
        HookResponse resp;
        lock (_gate)
        {
            resp = name switch
            {
                "PreToolUse" => OnPreToolUse(run, req.Payload),
                "PostToolUse" => OnPostToolUse(run, req.Payload, failed: false, written),
                "PostToolUseFailure" => OnPostToolUse(run, req.Payload, failed: true),
                "UserPromptSubmit" => OnUserPromptSubmit(run, req.Payload),
                "SessionStart" => OnSessionStart(run, req.Payload),
                "Stop" => OnTurnEnd(run, req.Payload, "Finished"),
                "StopFailure" => OnTurnEnd(run, req.Payload, "Failed"),
                "Interrupt" => OnTurnEnd(run, req.Payload, "Interrupted"),
                "Notification" => OnNotification(run, req.Payload),
                "InstructionsLoaded" => OnInstructionsLoaded(run, req.Payload),
                "CwdChanged" or "ConfigChange" => OnTargetChange(run, name, req.Payload),
                "PermissionDenied" => HookResponse.Empty,
                "SessionEnd" => HookResponse.Empty,
                _ => HookResponse.Empty,
            };
        }
        Changed();
        await Task.CompletedTask;
        return resp;
    }

    private static bool CryptoEquals(string a, string b) =>
        System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private HookResponse OnSessionStart(Run run, JsonElement p)
    {
        var sid = Str(p, "session_id");
        run.ObservedSessionId = sid;
        run.ObservedCwd = Str(p, "cwd");
        var m = Missions[run.MissionId];
        if (run.Provider.Id == ProviderId.Codex && sid is not null && Str(p, "source") is "startup" or "fork" && !m.Started && !sid.Equals(m.ConversationId, StringComparison.OrdinalIgnoreCase))
        {
            LogEvent("codex-thread", run.AccountId, run.MissionId, run.RunId, new { source = Str(p, "source") });
            m.ConversationId = sid;
            SaveMission(m);
        }
        if (sid is null)
        {
            run.IdentityVerified = false;
            run.IdentityProblem = "Claude did not report which conversation it opened. Assisted sends are held.";
        }
        else if (!sid.Equals(m.ConversationId, StringComparison.OrdinalIgnoreCase) && Str(p, "source") is "startup" or "resume")
        {
            run.IdentityVerified = false;
            run.IdentityProblem = "Session identity differs from the recorded conversation. Assisted sends are held.";
            Hold(m.Id, HoldKinds.Review);
        }
        else if (sid.Equals(m.ConversationId, StringComparison.OrdinalIgnoreCase))
        {
            run.IdentityVerified = true;
            if (m.ForkFromConversationId is not null && !m.Started) { m.Started = true; SaveMission(m); }
        }
        else if (Str(p, "source") is "clear" or "fork" or "compact")
        {
            if (Str(p, "source") is "clear" or "fork")
            {
                Hold(m.Id, HoldKinds.Review);
                AddNotice(new Notice
                {
                    AccountId = m.AccountId, MissionId = m.Id, Kind = "info", Actionable = true, GroupKey = "switch-" + m.Id,
                    Headline = $"{m.DisplayName()} changed conversation", Sentence = "Queued work is held under the original session until you review it.",
                    ActionLabel = "Review queue", Action = "open:" + m.Id,
                });
            }
        }
        SetRunState(run, RunState.Ready);
        return HookResponse.Empty;
    }

    private HookResponse OnTargetChange(Run run, string name, JsonElement p)
    {
        var m = Missions[run.MissionId];
        var project = Projects[run.ProjectId];
        if (name == "CwdChanged")
        {
            var cwd = Str(p, "new_cwd") ?? Str(p, "cwd");
            run.ObservedCwd = cwd;
            if (cwd is not null && !PathPolicy.IsUnder(PathPolicy.Normalize(cwd), project.Path) && run.Mode != PermissionMode.Turbo)
            {
                Hold(m.Id, HoldKinds.Review);
                AddNotice(new Notice
                {
                    AccountId = m.AccountId, MissionId = m.Id, Kind = "safety", GroupKey = "cwd-" + m.Id, Actionable = true,
                    Headline = "Working folder left the project", Sentence = "Queued sends are held until you review.", ActionLabel = "Open tab", Action = "open:" + m.Id,
                });
            }
        }
        else
        {
            AddNotice(new Notice
            {
                AccountId = m.AccountId, MissionId = m.Id, Kind = "info", GroupKey = "config-" + m.Id,
                Headline = "Claude settings reloaded", Sentence = "Effective permissions were re-checked at the next action.",
            }, toast: false);
        }
        return HookResponse.Empty;
    }

    internal void SetRunState(Run run, RunState state)
    {
        if (run.State == state) return;
        run.State = state;
        run.StateSince = Now;
        if (Missions.TryGetValue(run.MissionId, out var m))
        {
            m.LastRunState = state.ToString();
            m.LastActive = Now;
            SaveMission(m);
        }
        BumpPeers(run.ProjectId);
    }

    private PolicyContext PolicyFor(Run run, string? cwd)
    {
        var project = Projects[run.ProjectId];
        var acc = Accounts[run.AccountId];
        var runtimeRead = new List<string>();
        if (acc.ConfigDir is not null) runtimeRead.Add(acc.ConfigDir);
        var runtimeWrite = new List<string> { Path.GetTempPath() };
        return new PolicyContext
        {
            Mode = run.Mode, ProjectRoot = project.Path, Grants = project.Grants.Where(g => g.Scope != "once" && GrantLifetime.InEffectForRun(g, Now, run.RunId, null, RunLive)).ToList(),
            Cwd = cwd ?? project.Path, RuntimeReadRoots = runtimeRead, RuntimeWriteRoots = runtimeWrite, GitRemotes = GitRemotes.Read(project.Path),
        };
    }

    private HookResponse OnPreToolUse(Run run, JsonElement p)
    {
        var tool = Str(p, "tool_name") ?? "";
        var input = p.TryGetProperty("tool_input", out var ti) ? ti : default;
        var m = Missions[run.MissionId];
        var project = Projects[run.ProjectId];
        if (project.OwnerGeneration != run.OwnerGeneration || project.OwnerAccountId != run.AccountId)
            return Deny("Project ownership changed. This session may not write anymore.");
        if (run.StopRequested) return Deny("The owner stopped this session.");

        run.LastTool = tool;
        if (run.Mode != PermissionMode.Turbo) run.ProtectionVerified = true;
        var toolUseId = Str(p, "tool_use_id");
        var policy = PolicyFor(run, Str(p, "cwd"));
        var result = HookPolicy.Decide(tool, input, policy);
        if (result.Verdict != Verdict.Allow && toolUseId is not null)
            foreach (var once in project.Grants.Where(g => g.Scope == "once" && GrantLifetime.InEffectForRun(g, Now, run.RunId, toolUseId, RunLive)).ToList())
            {
                var withOnce = HookPolicy.Decide(tool, input, policy.WithGrant(once));
                if (withOnce.Verdict != Verdict.Allow) continue;
                once.UsedBy = toolUseId;
                once.UsedRunId = run.RunId;
                SaveProject(project);
                LogEvent("grant-once-used", run.AccountId, run.MissionId, run.RunId, new { grant = once.Id, toolUseId });
                result = withOnce;
                break;
            }
        LogEvent("pretool", run.AccountId, run.MissionId, run.RunId, new { tool, verdict = result.Verdict.ToString(), git = result.IsGit, reason = result.Reason });

        if (result.Verdict == Verdict.Deny)
        {
            if (!result.IsGit)
            {
                AddNotice(new Notice
                {
                    AccountId = m.AccountId, MissionId = m.Id, Kind = "denied", GroupKey = $"deny-{m.Id}-{result.Reason}",
                    Headline = $"{m.DisplayName()} · {Trim(result.Reason ?? "Blocked", 60)}",
                    Sentence = result.Alternative is null ? "Denied quietly in Project Mode. Claude was told why." : $"Try: {result.Alternative}.",
                    ActionLabel = result.MissingAccess?.Contains("folder") == true ? "Review folder access" : "Details",
                    Action = "grants:" + run.ProjectId, Detail = $"{tool}: {Trim(Redact(input.ValueKind == JsonValueKind.Undefined ? "" : input.ToString()), 400)}",
                }, toast: false);
            }
            return Deny(result.AgentMessage(Trim(result.Reason ?? tool, 120)));
        }

        if (result.WritePaths is { Count: > 0 } writes)
        {
            if (writes.FirstOrDefault(w => RestoreLockedFor(w) is not null) is { } restoring)
                return Deny($"The user is restoring {Path.GetFileName(restoring)} right now. Wait a moment, read the file again, then retry.");
            foreach (var w in writes)
            {
                if (Reservations.TryGetValue(w, out var res) && res.RunId != run.RunId && res.MissionId != m.Id && res.Expires > Now
                    && (res.Uncertain || Runs.TryGetValue(res.RunId, out var holder) && holder.Live))
                {
                    var om = Missions[res.MissionId];
                    AddNotice(new Notice
                    {
                        AccountId = m.AccountId, MissionId = m.Id, Kind = "coordination", Actionable = true, GroupKey = $"conflict-{m.Id}-{w}",
                        Headline = $"{m.DisplayName()} waiting · {Path.GetFileName(w)}",
                        Sentence = res.Uncertain
                            ? $"{om.DisplayName()} ({om.Title}) stopped while editing this file. Review its change before another tab writes it."
                            : $"{om.DisplayName()} ({om.Title}) is editing this file. Its work is protected.",
                        ActionLabel = "Coordinate", Action = $"coordinate:{m.Id}:{om.Id}",
                    });
                    if (run.Mode == PermissionMode.Restricted)
                        return new HookResponse(PreToolJson("ask", $"{om.DisplayName()} is editing {Path.GetFileName(w)}. Allow a conflicting write?"), "", 0);
                    return Deny($"{om.DisplayName()} is currently editing {Path.GetFileName(w)} (first writer protected). Do other independent work and retry after it finishes, or ask the user to coordinate.");
                }
            }
            foreach (var w in writes.OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                Reservations[w] = new FileReservation(run.ProjectId, w, m.Id, run.RunId, Now.AddMinutes(2), toolUseId, Started: Now);
            TrimEvidence();
            run.LastFile = writes[0];
        }

        return result.Verdict switch
        {
            Verdict.Allow => new HookResponse(PreToolJson("allow", "Verified in-scope operation"), "", 0),
            Verdict.Ask => new HookResponse(PreToolJson("ask", result.Reason ?? "Needs your approval"), "", 0),
            _ => HookResponse.Empty,
        };
    }

    private static HookResponse Deny(string reason) => new(PreToolJson("deny", reason), "", 0);

    private static string PreToolJson(string decision, string reason) => JsonSerializer.Serialize(new
    {
        hookSpecificOutput = new { hookEventName = "PreToolUse", permissionDecision = decision, permissionDecisionReason = reason },
    });

    private static string Trim(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    internal void TrimEvidence()
    {
        var cutoff = Now.AddMinutes(-10);
        RecentWrites.RemoveAll(w => w.At < cutoff);
        foreach (var (k, res) in Reservations.ToList())
        {
            var holder = Runs.GetValueOrDefault(res.RunId);
            if (!res.Uncertain && holder is { Live: true, Busy: true } && res.Expires - Now < TimeSpan.FromMinutes(1))
                Reservations[k] = res with { Expires = Now.AddMinutes(2) };
            else if (res.Expires < Now || !res.Uncertain && holder is not { Live: true }) Reservations.Remove(k);
        }
    }

    private void ReleaseReservation(Run run, string full, string? toolUseId)
    {
        if (Reservations.TryGetValue(full, out var res) && res.RunId == run.RunId && (res.ToolUseId is null || res.ToolUseId == toolUseId))
            Reservations.Remove(full);
    }

    private static readonly string[] WriteTools = ["Write", "Edit", "MultiEdit", "NotebookEdit"];

    private (string Path, string? Hash)? WrittenFileHash(Run run, JsonElement p)
    {
        if (!WriteTools.Contains(Str(p, "tool_name") ?? "")) return null;
        var input = p.TryGetProperty("tool_input", out var ti) ? ti : default;
        var path = input.ValueKind == JsonValueKind.Object ? Str(input, "file_path") ?? Str(input, "notebook_path") : null;
        if (path is null) return null;
        string root;
        lock (_gate)
        {
            if (!Projects.TryGetValue(run.ProjectId, out var project)) return null;
            root = project.Path;
        }
        var full = PathPolicy.Normalize(Path.IsPathRooted(path) ? path : Path.Combine(root, path));
        return (full, File.Exists(full) ? ChangeCapture.StableHash(full) : null);
    }

    private HookResponse OnPostToolUse(Run run, JsonElement p, bool failed, (string Path, string? Hash)? written = null)
    {
        var tool = Str(p, "tool_name") ?? "";
        var input = p.TryGetProperty("tool_input", out var ti) ? ti : default;
        var path = input.ValueKind == JsonValueKind.Object ? Str(input, "file_path") ?? Str(input, "notebook_path") : null;
        var m = Missions[run.MissionId];
        var toolUseId = Str(p, "tool_use_id");
        string? changedRel = null;
        if (path is not null)
        {
            var full = PathPolicy.Normalize(Path.IsPathRooted(path) ? path : Path.Combine(Projects[run.ProjectId].Path, path));
            if (!failed && tool is "Write" or "Edit" or "MultiEdit" or "NotebookEdit")
            {
                var afterHash = written is { } w && string.Equals(w.Path, full, StringComparison.OrdinalIgnoreCase) ? w.Hash
                    : File.Exists(full) ? ChangeCapture.StableHash(full) : null;
                var started = Reservations.TryGetValue(full, out var intent) && intent.RunId == run.RunId && (intent.ToolUseId is null || intent.ToolUseId == toolUseId) ? intent.Started : null;
                RecentWrites.Add(new WriteEvidence(run.ProjectId, run.RunId, m.Id, run.ActivePromptId, full, Now, tool, true, afterHash, started));
                var rel = Path.GetRelativePath(Projects[run.ProjectId].Path, full);
                changedRel = rel;
                if (afterHash is not null) History.ConfirmRecent(run.ProjectId, rel, afterHash, m.Id, run.RunId, run.ActivePromptId, (started ?? Now.AddMinutes(-2)).AddSeconds(-1));
                if (!m.KnownFiles.Contains(rel, StringComparer.OrdinalIgnoreCase)) { m.KnownFiles.Add(rel); if (m.KnownFiles.Count > 200) m.KnownFiles.RemoveAt(0); SaveMission(m); BumpPeers(run.ProjectId); }
                if (!run.TouchedFiles.Contains(rel)) run.TouchedFiles.Add(rel);
                if (Captures.TryGetValue(run.ProjectId, out var cap)) _ = Task.Run(() => { try { cap.Observe(full); } catch { } });
            }
            ReleaseReservation(run, full, toolUseId);
        }
        if (run.Mode == PermissionMode.Turbo && tool is not ("Read" or "Glob" or "Grep" or "LS"))
        {
            var cmd = input.ValueKind == JsonValueKind.Object ? Str(input, "command") : null;
            var isGit = cmd?.TrimStart().StartsWith("git", StringComparison.OrdinalIgnoreCase) == true;
            if (!isGit)
            {
                run.ActionCounter++;
                AddNotice(new Notice
                {
                    AccountId = m.AccountId, MissionId = m.Id, Kind = failed ? "failure" : "success", GroupKey = $"turbo-{run.RunId}-{toolUseId ?? run.ActionCounter.ToString()}",
                    Headline = $"Turbo · {m.DisplayName()} · {tool} {(failed ? "failed" : "completed")}",
                    Sentence = $"{Now.ToLocalTime():HH:mm:ss} · {tool}{(path is null ? "" : " " + Path.GetFileName(path))}{(cmd is null ? "" : ": " + Trim(Redact(cmd), 80))}",
                    Detail = changedRel is null ? (path is null ? "No file diff: this action did not name a file." : "No file diff: the change was not captured.") : Redact(changedRel),
                    Action = changedRel is null ? null : $"file:{m.Id}:{changedRel}", ActionLabel = changedRel is null ? null : "View before / after",
                }, toast: false);
            }
        }
        var shell = input.ValueKind == JsonValueKind.Object ? Str(input, "command") : null;
        LogEvent(failed ? "posttool-failed" : "posttool", run.AccountId, run.MissionId, run.RunId,
            new { tool, path, command = shell is null ? null : Trim(Redact(shell), 200), error = failed ? Trim(Redact(Str(p, "error") ?? ""), 200) : null });
        return HookResponse.Empty;
    }

    internal static string Redact(string s) =>
        System.Text.RegularExpressions.Regex.Replace(s, @"(sk-[A-Za-z0-9_-]{8,}|ghp_[A-Za-z0-9]{10,}|(?i:(password|token|secret|api[_-]?key)\s*[=:]\s*)\S+)", "[redacted]");

    private HookResponse OnUserPromptSubmit(Run run, JsonElement p)
    {
        var prompt = Str(p, "prompt") ?? "";
        var m = Missions[run.MissionId];
        run.ActivePromptId = Str(p, "prompt_id");
        QueueItem? matched = null;
        var sid = Str(p, "session_id");
        var sameConversation = sid is null || sid.Equals(m.ConversationId, StringComparison.OrdinalIgnoreCase);
        if (run.OutstandingOpId is { } current && Queue.TryGetValue(current, out var cur) && cur.State == QueueState.Processing && cur.RunId == run.RunId && sameConversation
            && (run.ActivePromptId is not null && cur.HookPromptId == run.ActivePromptId
                || run.ActivePromptId is null && PromptPayload.SameAsReceived(Protector.UnprotectString("draft-" + m.AccountId, cur.ProtectedText), prompt)))
        {
            LogEvent("prompt-submit-repeated", run.AccountId, run.MissionId, run.RunId, new { item = cur.Id });
            return HookResponse.Empty;
        }
        if (run.OutstandingOpId is { } op && Queue.TryGetValue(op, out var q) && q.State == QueueState.DispatchAttempted && q.RunId == run.RunId && sameConversation)
        {
            var sent = Protector.UnprotectString("draft-" + m.AccountId, q.ProtectedText);
            if (PromptPayload.SameAsReceived(sent, prompt))
            {
                QueueMachine.Transition(q, QueueState.Submitted, Actor.Evidence);
                QueueMachine.Transition(q, QueueState.Processing, Actor.Evidence);
                SaveQueue(q);
                matched = q;
            }
        }
        if (matched is null && run.OutstandingOpId is { } pendingOp && Queue.TryGetValue(pendingOp, out var pendingQ) && pendingQ.State == QueueState.DispatchAttempted)
        {
            QueueMachine.Transition(pendingQ, QueueState.DeliveryUncertain, Actor.Recovery, "Claude received a different message while this one was being sent");
            SaveQueue(pendingQ);
            Hold(m.Id, HoldKinds.DeliveryUncertain);
            run.OutstandingOpId = null;
        }
        if (matched is null && !prompt.StartsWith('/'))
        {
            var t = new QueueItem
            {
                MissionId = m.Id, ProtectedText = Protector.ProtectString("draft-" + m.AccountId, prompt), State = QueueState.Processing,
                Origin = "terminal", SubmittedAt = Now, RunId = run.RunId, TextHash = Hash(prompt), Order = NextOrder(m.Id),
            };
            Queue[t.Id] = t;
            SaveQueue(t);
            matched = t;
            run.OutstandingOpId ??= t.Id;
        }
        if (matched is not null)
        {
            run.OutstandingOpId = matched.Id;
            run.ActivePromptId ??= matched.Id;
            matched.HookPromptId = run.ActivePromptId;
            SaveQueue(matched);
        }
        if (!m.Started) m.Started = true;
        if (!m.TitleManual && m.Title == TitleDeriver.Neutral && !prompt.StartsWith('/'))
            m.Title = TitleDeriver.Derive(prompt);
        m.PromptKeywords = m.PromptKeywords.Concat(TitleDeriver.Keywords(prompt)).Distinct().TakeLast(120).ToList();
        m.Activity = Trim(TitleDeriver.Derive(prompt), 60);
        SaveMission(m);
        SetRunState(run, RunState.Busy);

        var context = PeerContextFor(m);
        if (context is null) return HookResponse.Empty;
        m.PeerRevisionDelivered = PeerRevision.GetValueOrDefault(m.ProjectId);
        SaveMission(m);
        return new HookResponse(JsonSerializer.Serialize(new { hookSpecificOutput = new { hookEventName = "UserPromptSubmit", additionalContext = context } }), "", 0);
    }

    internal static string Normalize(string s) => string.Join(' ', s.Replace("\r", "").Split((char[])[' ', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries));
    internal static string Hash(string s) => Storage.BlobStore.Hash(Encoding.UTF8.GetBytes(Normalize(s)));

    private HookResponse OnTurnEnd(Run run, JsonElement p, string outcome)
    {
        var m = Missions[run.MissionId];
        var sid = Str(p, "session_id");
        if (sid is not null && m.ConversationId is not null && !sid.Equals(m.ConversationId, StringComparison.OrdinalIgnoreCase))
        {
            LogEvent("turn-end-ignored", run.AccountId, run.MissionId, run.RunId, new { reason = "other conversation" });
            return HookResponse.Empty;
        }
        run.TurnEndsSeen = Math.Max(run.TurnEndsSeen + 1, run.ResultsSeen);
        if (run.OutstandingOpId is { } op && Queue.TryGetValue(op, out var q) && QueueMachine.IsInFlight(q.State))
        {
            if (q.State == QueueState.DispatchAttempted)
            {
                QueueMachine.Transition(q, QueueState.DeliveryUncertain, Actor.Recovery, "A turn ended before Claude confirmed this message");
                Hold(m.Id, HoldKinds.DeliveryUncertain);
            }
            else
            {
                var target = outcome switch { "Failed" => QueueState.Failed, "Interrupted" => QueueState.Interrupted, _ => QueueState.Finished };
                if (QueueMachine.CanTransition(q.State, target, Actor.Evidence)) QueueMachine.Transition(q, target, Actor.Evidence, outcome);
            }
            SaveQueue(q);
        }
        run.StopUnconfirmed = false;
        run.OutstandingOpId = null;
        run.ActivePromptId = null;
        run.PendingQuestion = null;
        run.PendingAsk = null;
        if (outcome == "Failed")
        {
            var err = Str(p, "error") ?? Str(p, "error_message") ?? p.ToString();
            var (kind, retry) = Refusals.Classify(err, Accounts[run.AccountId].Kind == AccountKind.ApiKey);
            if (kind == RefusalKind.SubscriptionLimit)
                RecordUsage(new UsageObservation { AccountId = run.AccountId, ObservedAt = Now, Source = "provider-refusal", ProviderRefused = true });
            else if (kind != RefusalKind.None)
                BlockProviderLocked(run.AccountId, kind, retry);
            ContinueAfterNetworkDropLocked(run, kind);
        }
        if (run.StopRequested && outcome == "Interrupted") { }
        SetRunState(run, RunState.Ready);
        foreach (var (k, res) in Reservations.Where(kv => kv.Value.RunId == run.RunId).ToList()) Reservations[k] = res with { Expires = Now.AddSeconds(5) };
        return HookResponse.Empty;
    }

    private HookResponse OnNotification(Run run, JsonElement p)
    {
        var type = Str(p, "notification_type") ?? "";
        var m = Missions[run.MissionId];
        switch (type)
        {
            case "permission_prompt" or "elicitation_dialog" or "elicitation_url_dialog" or "agent_needs_input":
                run.PendingQuestion = Str(p, "message") ?? "Claude needs your input";
                SetRunState(run, RunState.AwaitingInput);
                AddNotice(new Notice
                {
                    AccountId = m.AccountId, MissionId = m.Id, Kind = "info", Actionable = true, GroupKey = "input-" + m.Id,
                    Headline = $"{m.DisplayName()} needs your input", Sentence = Trim(run.PendingQuestion, 140), ActionLabel = "Go to tab", Action = "open:" + m.Id,
                }, toast: m.AccountId == ActiveAccountId);
                break;
            case "idle_prompt":
                run.PendingQuestion = null;
                if (run.State is RunState.AwaitingInput or RunState.Opening) SetRunState(run, RunState.Ready);
                break;
            case "auth_success":
                if (Accounts.TryGetValue(run.AccountId, out var a)) VerifyAccountLocked(a);
                break;
            case "quota_auto_resume_fired" or "quota_auto_resume_stale" or "quota_auto_resume_disabled":
                LogEvent("quota-notification", run.AccountId, run.MissionId, run.RunId, new { type });
                break;
        }
        return HookResponse.Empty;
    }

    private HookResponse OnInstructionsLoaded(Run run, JsonElement p)
    {
        var path = Str(p, "file_path");
        if (path is not null && !run.Instructions.Any(i => i.Path.Equals(path, StringComparison.OrdinalIgnoreCase)))
            run.Instructions.Add((path, Str(p, "memory_type") ?? "?", Str(p, "load_reason") ?? "?"));
        return HookResponse.Empty;
    }

    private HookResponse HandleStatusLine(Run run, JsonElement p)
    {
        var obs = new UsageObservation { AccountId = run.AccountId, ObservedAt = Now, Source = "statusline", SessionId = Str(p, "session_id") };
        if (p.TryGetProperty("rate_limits", out var rl) && rl.ValueKind == JsonValueKind.Object)
        {
            if (rl.TryGetProperty("five_hour", out var f) && f.ValueKind == JsonValueKind.Object)
            {
                obs.FiveHourPct = Num(f, "used_percentage");
                obs.FiveHourReset = Epoch(f, "resets_at");
            }
            if (rl.TryGetProperty("seven_day", out var w) && w.ValueKind == JsonValueKind.Object)
            {
                obs.WeeklyPct = Num(w, "used_percentage");
                obs.WeeklyReset = Epoch(w, "resets_at");
            }
            if (rl.TryGetProperty("spend_limit", out var s) && s.ValueKind == JsonValueKind.Object) obs.SpendPct = Num(s, "used_percentage");
        }
        if (p.TryGetProperty("context_window", out var cw) && cw.ValueKind == JsonValueKind.Object) obs.ContextPct = Num(cw, "used_percentage");
        if (p.TryGetProperty("cost", out var c) && c.ValueKind == JsonValueKind.Object) obs.CostUsd = Num(c, "total_cost_usd");
        lock (_gate)
        {
            run.StatusObserved = true;
            if (obs.ContextPct is not null && Missions.TryGetValue(run.MissionId, out var m)) RunContext[run.MissionId] = (obs.ContextPct, obs.CostUsd);
            if (obs.CostUsd is { } cumulative) RecordCostLocked(run, cumulative, obs.ObservedAt);
            RecordUsage(obs);
        }
        Changed();
        var parts = new List<string> { "Agents To Tabs" };
        if (obs.FiveHourPct is { } fp) parts.Add($"5h {fp:0}%");
        if (obs.WeeklyPct is { } wp) parts.Add($"wk {wp:0}%");
        if (obs.ContextPct is { } cp) parts.Add($"ctx {cp:0}%");
        return new HookResponse(string.Join(" · ", parts), "", 0);
    }

    internal readonly Dictionary<string, (double? Context, double? Cost)> RunContext = new();

    private static double? Num(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    private static DateTimeOffset? Epoch(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? DateTimeOffset.FromUnixTimeSeconds((long)v.GetDouble()) : null;

    internal Attribution Attribute(string projectId, string relPath, DateTimeOffset at, string? newHash = null)
    {
        lock (_gate)
        {
            if (!Projects.TryGetValue(projectId, out var p)) return new("unknown", null, null, null, null);
            var full = PathPolicy.Normalize(Path.Combine(p.Path, relPath));
            var window = TimeSpan.FromSeconds(8);
            var completed = RecentWrites.Where(w => w.Completed && w.ProjectId == projectId && w.FullPath.Equals(full, StringComparison.OrdinalIgnoreCase) && (at - w.At).Duration() <= TimeSpan.FromMinutes(2))
                .OrderByDescending(w => w.At).ToList();
            var exact = newHash is null ? [] : completed.Where(w => w.AfterHash == newHash && (w.Started is null || at >= w.Started.Value.AddSeconds(-1))).ToList();
            if (exact.Select(w => w.MissionId).Distinct().Count() == 1)
            {
                var w = exact[0];
                return new("confirmed", w.MissionId, w.RunId, w.PromptId, $"{w.Tool} by {Missions.GetValueOrDefault(w.MissionId)?.DisplayName()} · content matches");
            }
            if (exact.Count > 0) return new("possible", null, null, null, "Several sessions wrote the same content");
            var near = completed.Where(w => (at - w.At).Duration() <= window).Select(w => w.MissionId).Distinct().ToList();
            if (near.Count == 1)
            {
                var w = completed.First(x => x.MissionId == near[0]);
                return new("possible", w.MissionId, w.RunId, w.PromptId, "Timing only · the saved content differs from what the session wrote");
            }
            if (near.Count > 1) return new("possible", null, null, null, "Several sessions wrote this file at the same time");
            if (Reservations.TryGetValue(full, out var res) && res.ProjectId == projectId)
                return new("possible", res.MissionId, res.RunId, null, "Timing only · the session was about to write this file");
            var busy = Runs.Values.Where(r => r.ProjectId == projectId && r.Busy).ToList();
            if (busy.Count == 1)
                return new("possible", busy[0].MissionId, busy[0].RunId, busy[0].ActivePromptId, "Timing only · one session was working");
            if (!Runs.Values.Any(r => r.ProjectId == projectId && r.Live) && completed.Count == 0)
                return new("external", null, null, null, "No session of this app was running in this project · changed outside the app");
            return new("unknown", null, null, null, "Author unknown");
        }
    }

    private void StartCaptureLocked(string projectId)
    {
        if (Captures.ContainsKey(projectId) || !Projects.TryGetValue(projectId, out var p) || !p.MonitoringEnabled) return;
        if (p.OwnerAccountId is null || !Directory.Exists(p.Path)) return;
        var cap = new ChangeCapture(Db, Blobs, () => Settings, p, p.OwnerAccountId, p.OwnerGeneration, (rel, at, hash) => Attribute(projectId, rel, at, hash));
        cap.Recorded += c => OnChangeRecorded(c);
        cap.Reserve = n => Retention.TryReserve(n, Settings, Now);
        Captures[projectId] = cap;
        _ = Task.Run(() =>
        {
            try
            {
                cap.Reconcile("startup reconciliation");
                cap.Start();
            }
            catch (Exception e)
            {
                lock (_gate) AddNotice(new Notice { AccountId = p.OwnerAccountId, Kind = "failure", Headline = "Change history unavailable", Sentence = e.Message, GroupKey = "capture-" + p.Id });
            }
            Changed();
        });
    }

    private void StopCaptureIfUnusedLocked(string projectId)
    {
        var used = Runs.Values.Any(r => r.ProjectId == projectId && r.Live)
                   || Workspaces.Values.SelectMany(w => w.Tabs).Any(t => Missions.TryGetValue(t.MissionId, out var m) && m.ProjectId == projectId);
        if (used || !Captures.Remove(projectId, out var cap)) return;
        cap.Dispose();
    }

    internal void RestartCaptureLocked(string projectId)
    {
        if (Captures.Remove(projectId, out var cap)) cap.Dispose();
        StartCaptureLocked(projectId);
    }

    public event Action<ChangeRecord>? ChangeRecorded;

    private void OnChangeRecorded(ChangeRecord c)
    {
        lock (_gate)
        {
            if (Projects.TryGetValue(c.ProjectId, out var p) && p.OwnerGeneration != c.OwnerGeneration) return;
            if (c.MissionId is not null && Missions.TryGetValue(c.MissionId, out var m) && c.Kind != "gap")
            {
                if (!m.KnownFiles.Contains(c.Path, StringComparer.OrdinalIgnoreCase)) { m.KnownFiles.Add(c.Path); SaveMission(m); }
            }
        }
        try { ChangeRecorded?.Invoke(c); } catch { }
        Changed();
    }

    public void RescanProject(string projectId)
    {
        ChangeCapture? cap;
        lock (_gate) Captures.TryGetValue(projectId, out cap);
        if (cap is not null) _ = Task.Run(() => { try { cap.Reconcile("manual rescan"); } catch { } Changed(); });
    }

    internal void RecordCostLocked(Run run, double cumulative, DateTimeOffset at)
    {
        var existing = Db.Get<CostSegment>("cost", run.RunId);
        var seg = CostLedger.Observe(existing, run.AccountId, run.ProjectId, run.MissionId, run.RunId, cumulative, at);
        Db.Put("cost", seg.Key, seg.AccountId, seg);
    }

    internal CostTotals CostFor(string accountId, string? projectId, string? runId) =>
        CostLedger.Totals(Db.All<CostSegment>("cost", accountId), accountId, projectId, runId, Now);

    private bool RunLive(string runId) => Runs.TryGetValue(runId, out var r) && r.Live;

    internal void PruneGrantsLocked(Project p)
    {
        foreach (var g in p.Grants) GrantLifetime.Normalize(g);
        var ended = p.Grants.Where(g => GrantLifetime.Expired(g, Now, RunLive)).ToList();
        if (ended.Count == 0) return;
        p.Grants.RemoveAll(ended.Contains);
        SaveProject(p);
        LogEvent("grants-ended", p.OwnerAccountId, null, null, new { ids = ended.Select(g => g.Id).ToList() });
    }

    internal readonly Dictionary<string, ProviderBlock> ProviderBlocks = new();

    internal void BlockProviderLocked(string accountId, RefusalKind kind, TimeSpan? retry)
    {
        var prior = ProviderBlocks.GetValueOrDefault(accountId);
        var attempts = prior is not null && prior.Kind == kind ? prior.Attempts + 1 : 1;
        var b = new ProviderBlock { AccountId = accountId, Kind = kind, Since = prior?.Since ?? Now, Attempts = attempts };
        if (b.ClearsByTime) b.RetryAt = Now + Refusals.Backoff(retry ?? TimeSpan.FromSeconds(60), attempts);
        ProviderBlocks[accountId] = b;
        Db.Put("provider-block", accountId, accountId, b);
        foreach (var m in Missions.Values.Where(m => m.AccountId == accountId && m.Status == MissionStatus.Open)) Hold(m.Id, HoldKinds.ProviderRefused);
        AddNotice(new Notice
        {
            AccountId = accountId, Kind = b.ClearsByTime ? "info" : "failure", Actionable = !b.ClearsByTime, GroupKey = "provider-" + accountId,
            Headline = b.ClearsByTime ? "Provider asked to wait · work paused briefly" : "Provider refused requests · work paused",
            Sentence = Refusals.Explain(kind) + (b.RetryAt is { } at ? $" Next try at {TimeZoneInfo.ConvertTime(at, Zone):HH:mm:ss}." : ""),
            ActionLabel = b.ClearsByTime ? null : kind == RefusalKind.Authentication ? "Reconnect" : "Recheck",
            Action = b.ClearsByTime ? null : kind == RefusalKind.Authentication ? "accounts" : "recheck-provider:" + accountId,
        }, toast: accountId == ActiveAccountId);
        LogEvent("provider-refused", accountId, null, null, new { kind = kind.ToString(), b.RetryAt, attempts });
    }

    internal void ReleaseProviderBlockLocked(string accountId, string why)
    {
        if (!ProviderBlocks.Remove(accountId)) return;
        Db.Delete("provider-block", accountId);
        foreach (var m in Missions.Values.Where(m => m.AccountId == accountId)) Release(m.Id, HoldKinds.ProviderRefused);
        foreach (var n in Notices.Values.Where(n => n.GroupKey == "provider-" + accountId && !n.Resolved)) { n.Resolved = true; SaveNotice(n); }
        LogEvent("provider-block-cleared", accountId, null, null, new { why });
    }

    internal void ExpireProviderBlocksLocked()
    {
        foreach (var b in ProviderBlocks.Values.Where(b => b.ClearsByTime && b.RetryAt <= Now).ToList()) ReleaseProviderBlockLocked(b.AccountId, "retry time reached");
    }

    public OpResult RecheckProvider(string accountId)
    {
        lock (_gate)
        {
            if (!ProviderBlocks.TryGetValue(accountId, out var b)) return OpResult.Success(message: "Nothing is blocked for this account.");
            if (b.Kind == RefusalKind.Authentication && Accounts.TryGetValue(accountId, out var acc) && acc.Kind == AccountKind.ApiKey && ApiKeyFor(acc) is null)
                return OpResult.Fail("No API key is saved for this account. Use Replace key… in Settings › Accounts.");
            ReleaseProviderBlockLocked(accountId, "owner recheck");
        }
        Changed();
        return OpResult.Success(message: "Resumed. If the provider refuses again, the work pauses again and nothing is lost.");
    }
}
