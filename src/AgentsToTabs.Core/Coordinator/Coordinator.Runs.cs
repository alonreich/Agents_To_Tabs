using System.Text;
using System.Text.Json;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.History;
using AgentsToTabs.Core.Ipc;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Terminal;

namespace AgentsToTabs.Core.Coordinator;

public sealed partial class Coordinator
{
    // ------------------------------------------------------------------ starting and stopping runs

    /// <summary>
    /// Starts the one authoritative process for a conversation. Reserves the key first so concurrent opens converge
    /// on the same run. Rechecks project identity, ownership and permission mode before launch.
    /// </summary>
    public OpResult StartRun(string missionId, bool resume)
    {
        Run run;
        Mission m;
        Project p;
        Account acc;
        lock (_gate)
        {
            if (ShuttingDown) return OpResult.Fail("The workspace is exiting.");
            if (!Missions.TryGetValue(missionId, out m!)) return OpResult.Fail("Unknown mission.");
            if (RunFor(missionId) is { } existing) return OpResult.Success(existing.RunId, "Reconnected");
            p = Projects[m.ProjectId];
            acc = Accounts[m.AccountId];
            if (VerifyProjectIdentity(p) is { } problem) return OpResult.Fail(problem);
            if (p.OwnerAccountId != m.AccountId) return OpResult.Fail("This project is owned by another account.");
            if (p.TransferState != "None") return OpResult.Fail("This project is in a transfer or handover. Reclaim it first.");
            if (Claude is null) return OpResult.Fail("Claude Code was not found. Open Settings › Components to choose the installation.");
            if (m.External && ExternalPossiblyActive(m)) return OpResult.Fail("This conversation may be active in another terminal. Close it there, then recheck.");
            // Restored, resumed and transferred sessions never inherit Turbo; only a fresh session gets the general default.
            if (resume && m.Mode == PermissionMode.Turbo && m.TurboRunId is null) { m.Mode = PermissionMode.Project; SaveMission(m); }
            var runId = Ids.New("run");
            var lease = new ControlLease(runId, m.AccountId);
            run = new Run
            {
                RunId = runId, MissionId = m.Id, AccountId = m.AccountId, ProjectId = p.Id, Nonce = "", Mode = m.Mode,
                Lease = lease, OwnerGeneration = p.OwnerGeneration,
            };
            Runs[runId] = run;
            foreach (var v in Workspace(m.AccountId).Tabs.Where(t => t.MissionId == m.Id))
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
            var addDirs = p.Grants.Where(g => g.Kind == "folder").Select(g => g.Target).ToList();
            var runtime = Paths.ProfileRuntimeDir(acc.Id);
            var spec = LaunchBuilder.Build(Claude!.Path, _opt.HookExePath, acc, ApiKeyFor(acc), m, p.Path, resume, m.Mode, addDirs,
                run.RunId, Hooks.PipeName, runtime, LaunchBuilder.ExistingStatusLine(acc.Kind == AccountKind.ExistingLogin ? null : acc.ConfigDir));
            run.SettingsPath = spec.SettingsPath;
            run.Nonce = spec.Nonce;
            var worker = TerminalWorker.Start(run.RunId, spec.Exe, spec.Args, spec.Cwd, spec.Env);
            run.Worker = worker;
            worker.Output += chunk => { try { TerminalOutput?.Invoke(run.RunId, chunk); } catch { } };
            worker.ExitedEvent += code => OnRunExited(run, code);
            LogEvent("run-start", run.AccountId, run.MissionId, run.RunId, new { resume, mode = run.Mode.ToString(), pid = worker.ProcessId, cli = Claude.Version });
        }
        catch (Exception e)
        {
            lock (_gate)
            {
                run.State = RunState.Failed;
                Runs.TryRemove(run.RunId, out _);
                AddNotice(new Notice
                {
                    AccountId = m.AccountId, MissionId = m.Id, Kind = "failure", Actionable = true, GroupKey = "launch-" + m.Id,
                    Headline = "Could not start Claude Code", Sentence = e.Message, ActionLabel = "Components", Action = "settings:components",
                });
            }
            Changed();
            return OpResult.Fail("Could not start Claude Code: " + e.Message);
        }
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
                // In-flight work without an end event: outcome unknown, never assumed finished.
                foreach (var q in Queue.Values.Where(q => q.MissionId == m.Id && QueueMachine.IsInFlight(q.State)).ToList())
                {
                    if (q.State == QueueState.DispatchAttempted) { q.State = QueueState.DeliveryUncertain; Hold(m.Id, HoldKinds.DeliveryUncertain); }
                    else { q.State = QueueState.Interrupted; q.FinishedAt = Now; q.Outcome = "Process ended · outcome unknown"; }
                    SaveQueue(q);
                }
                if (!wasStopping)
                {
                    m.Interrupted = true;
                    m.InterruptedNote = $"Claude Code exited unexpectedly (code {code?.ToString() ?? "unknown"})";
                    AddNotice(new Notice
                    {
                        AccountId = m.AccountId, MissionId = m.Id, Kind = "failure", Actionable = true, GroupKey = "exit-" + m.Id,
                        Headline = $"Tab {m.TabNumber} stopped", Sentence = m.InterruptedNote, ActionLabel = "Review", Action = "open:" + m.Id,
                    });
                }
                m.LastRunState = "Stopped";
                SaveMission(m);
                BumpPeers(m.ProjectId);
            }
            foreach (var key in Reservations.Where(kv => kv.Value.RunId == run.RunId).Select(kv => kv.Key).ToList()) Reservations.Remove(key);
            Runs.TryRemove(run.RunId, out _);
            foreach (var v in Workspaces.Values.SelectMany(w => w.Tabs).Where(t => t.MissionId == run.MissionId)) v.Role = ViewRole.Controller;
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

    // ------------------------------------------------------------------ terminal I/O

    /// <summary>Keystrokes from a view. Only the current controller with the current lease generation may write.</summary>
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
        try { run.Worker.WriteUserInput(data); }
        catch (Exception e) { return OpResult.Fail(e.Message); }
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
            // Only the controller can change the shared grid's dimensions.
            if (!run.Lease.IsController(viewId) || run.Lease.Generation != leaseGen) return OpResult.Fail("Mirror cannot resize.");
            run.Worker.Resize(cols, rows);
        }
        return OpResult.Success();
    }

    public (byte[] Data, long Seq, bool Truncated)? TerminalSnapshot(string runId) =>
        Runs.TryGetValue(runId, out var r) && r.Worker is { } w ? w.Snapshot() : null;

    public void Heartbeat(string viewId)
    {
        lock (_gate)
        {
            var (_, v) = FindView(viewId);
            if (v is not null && RunFor(v.MissionId) is { } r) r.Lease.Heartbeat(viewId);
        }
    }

    /// <summary>
    /// Take Control: freezes the prior writer (its drafts are already server-side), advances the generation and
    /// revokes the old writer in one step. Never presses Enter or replays input.
    /// </summary>
    public OpResult TakeControl(string viewId)
    {
        lock (_gate)
        {
            var (ws, v) = FindView(viewId);
            if (v is null) return OpResult.Fail("Unknown view.");
            var run = RunFor(v.MissionId);
            if (run is null) { v.Role = ViewRole.Controller; return OpResult.Success(); }
            var gen = run.Lease.TakeControl(viewId);
            foreach (var t in ws!.Tabs.Where(t => t.MissionId == v.MissionId))
                t.Role = t.ViewId == viewId ? ViewRole.Controller : ViewRole.Mirror;
            SaveWorkspace(ws);
            LogEvent("take-control", run.AccountId, run.MissionId, run.RunId, new { viewId, gen });
        }
        Changed();
        return OpResult.Success(viewId);
    }

    /// <summary>
    /// Changes permission mode. Turbo is a per-run grant that expires with the process. A meaningful change of
    /// isolation requires a controlled restart of an idle process.
    /// </summary>
    public async Task<OpResult> SetMode(string missionId, PermissionMode mode)
    {
        Run? restart = null;
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return OpResult.Fail("Unknown mission.");
            var run = RunFor(missionId);
            if (run is not null && (run.Busy || run.State == RunState.AwaitingInput))
                return OpResult.Fail("Finish or stop the current turn before changing mode.");
            m.Mode = mode;
            m.TurboRunId = null;
            SaveMission(m);
            restart = run;
        }
        if (restart is not null)
        {
            await StopRunAsync(restart, "Mode change");
            for (var i = 0; i < 50 && RunFor(missionId) is not null; i++) await Task.Delay(100);
            StartRun(missionId, resume: Missions[missionId].Started);
        }
        Changed();
        return OpResult.Success(message: mode == PermissionMode.Turbo
            ? "Turbo: maximum native autonomy under your Windows account. It can reach other profiles and send data outside approved destinations. Expires when this process ends."
            : null);
    }

    // ------------------------------------------------------------------ hooks: evidence from the CLI

    private async Task<HookResponse> HandleHookAsync(HookRequest req)
    {
        if (!Runs.TryGetValue(req.Run, out var run) || run.Nonce.Length == 0 || !CryptoEquals(run.Nonce, req.Nonce))
        {
            // Unknown or forged run: gate events fail closed, others are ignored.
            var ev = req.Payload.ValueKind == JsonValueKind.Object && req.Payload.TryGetProperty("hook_event_name", out var e) ? e.GetString() : null;
            return ev == "PreToolUse"
                ? new HookResponse("", "Agents To Tabs could not match this session; action held.", 2)
                : HookResponse.Empty;
        }
        if (req.Kind == "statusline") return HandleStatusLine(run, req.Payload);
        var name = req.Payload.TryGetProperty("hook_event_name", out var n) ? n.GetString() ?? "" : "";
        run.HooksObserved = true;
        run.LastEventAt = Now;
        HookResponse resp;
        lock (_gate)
        {
            resp = name switch
            {
                "PreToolUse" => OnPreToolUse(run, req.Payload),
                "PostToolUse" => OnPostToolUse(run, req.Payload, failed: false),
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
        if (sid is not null && !sid.Equals(m.ConversationId, StringComparison.OrdinalIgnoreCase) && Str(p, "source") is "startup" or "resume")
        {
            run.IdentityProblem = "Session identity differs from the recorded conversation. Assisted sends are held.";
            Hold(m.Id, HoldKinds.Review);
        }
        else if (Str(p, "source") is "clear" or "fork" or "compact")
        {
            // A native conversation switch never retargets queued work.
            if (Str(p, "source") is "clear" or "fork")
            {
                Hold(m.Id, HoldKinds.Review);
                AddNotice(new Notice
                {
                    AccountId = m.AccountId, MissionId = m.Id, Kind = "info", Actionable = true, GroupKey = "switch-" + m.Id,
                    Headline = $"Tab {m.TabNumber} changed conversation", Sentence = "Queued work is held under the original mission until you review it.",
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
            Mode = run.Mode, ProjectRoot = project.Path, Grants = project.Grants.Where(g => g.Expires is null || g.Expires > Now).ToList(),
            Cwd = cwd ?? project.Path, RuntimeReadRoots = runtimeRead, RuntimeWriteRoots = runtimeWrite,
        };
    }

    private HookResponse OnPreToolUse(Run run, JsonElement p)
    {
        var tool = Str(p, "tool_name") ?? "";
        var input = p.TryGetProperty("tool_input", out var ti) ? ti : default;
        var m = Missions[run.MissionId];
        var project = Projects[run.ProjectId];
        // Ownership and stop beat everything.
        if (project.OwnerGeneration != run.OwnerGeneration || project.OwnerAccountId != run.AccountId)
            return Deny("Project ownership changed. This session may not write anymore.");
        if (run.StopRequested) return Deny("The owner stopped this session.");

        run.LastTool = tool;
        var result = HookPolicy.Decide(tool, input, PolicyFor(run, Str(p, "cwd")));
        LogEvent("pretool", run.AccountId, run.MissionId, run.RunId, new { tool, verdict = result.Verdict.ToString(), git = result.IsGit, reason = result.Reason });

        if (result.Verdict == Verdict.Deny)
        {
            if (!result.IsGit)
            {
                AddNotice(new Notice
                {
                    AccountId = m.AccountId, MissionId = m.Id, Kind = "denied", GroupKey = $"deny-{m.Id}-{result.Reason}",
                    Headline = $"Tab {m.TabNumber} · {Trim(result.Reason ?? "Blocked", 60)}",
                    Sentence = result.Alternative is null ? "Denied quietly in Project Mode. Claude was told why." : $"Try: {result.Alternative}.",
                    ActionLabel = result.MissingAccess?.Contains("folder") == true ? "Review folder access" : "Details",
                    Action = "grants:" + run.ProjectId, Detail = $"{tool}: {Trim(input.ValueKind == JsonValueKind.Undefined ? "" : input.ToString(), 400)}",
                }, toast: false);
            }
            return Deny(result.AgentMessage(Trim(result.Reason ?? tool, 120)));
        }

        // First writer protection: a write to a file reserved by another active mission is deferred.
        if (result.WritePaths is { Count: > 0 } writes)
        {
            foreach (var w in writes)
            {
                if (Reservations.TryGetValue(w, out var res) && res.MissionId != m.Id && res.Expires > Now && RunFor(res.MissionId) is { Busy: true } other)
                {
                    var om = Missions[res.MissionId];
                    AddNotice(new Notice
                    {
                        AccountId = m.AccountId, MissionId = m.Id, Kind = "coordination", Actionable = true, GroupKey = $"conflict-{m.Id}-{w}",
                        Headline = $"Tab {m.TabNumber} waiting · {Path.GetFileName(w)}",
                        Sentence = $"Tab {om.TabNumber} ({om.Title}) is editing this file. Its work is protected.",
                        ActionLabel = "Coordinate", Action = $"coordinate:{m.Id}:{om.Id}",
                    });
                    if (run.Mode == PermissionMode.Restricted)
                        return new HookResponse(PreToolJson("ask", $"Tab {om.TabNumber} is editing {Path.GetFileName(w)}. Allow a conflicting write?"), "", 0);
                    return Deny($"Tab {om.TabNumber} is currently editing {Path.GetFileName(w)} (first writer protected). Do other independent work and retry after it finishes, or ask the user to coordinate.");
                }
            }
            foreach (var w in writes)
                Reservations[w] = new FileReservation(run.ProjectId, w, m.Id, run.RunId, Now.AddMinutes(2));
            RecentWrites.Add(new WriteEvidence(run.ProjectId, run.RunId, m.Id, run.ActivePromptId, writes[0], Now, tool, false));
            TrimEvidence();
            run.LastFile = writes[0];
        }

        return result.Verdict switch
        {
            Verdict.Allow => new HookResponse(PreToolJson("allow", "Verified in-scope operation"), "", 0),
            Verdict.Ask => new HookResponse(PreToolJson("ask", result.Reason ?? "Needs your approval"), "", 0),
            _ => HookResponse.Empty, // native permission flow (Restricted) or Turbo
        };
    }

    private static HookResponse Deny(string reason) => new(PreToolJson("deny", reason), "", 0);

    private static string PreToolJson(string decision, string reason) => JsonSerializer.Serialize(new
    {
        hookSpecificOutput = new { hookEventName = "PreToolUse", permissionDecision = decision, permissionDecisionReason = reason },
    });

    private static string Trim(string s, int n) => s.Length <= n ? s : s[..n] + "…";

    private void TrimEvidence()
    {
        var cutoff = Now.AddMinutes(-10);
        RecentWrites.RemoveAll(w => w.At < cutoff);
        foreach (var k in Reservations.Where(kv => kv.Value.Expires < Now).Select(kv => kv.Key).ToList()) Reservations.Remove(k);
    }

    private HookResponse OnPostToolUse(Run run, JsonElement p, bool failed)
    {
        var tool = Str(p, "tool_name") ?? "";
        var input = p.TryGetProperty("tool_input", out var ti) ? ti : default;
        var path = input.ValueKind == JsonValueKind.Object ? Str(input, "file_path") ?? Str(input, "notebook_path") : null;
        var m = Missions[run.MissionId];
        if (path is not null)
        {
            var full = PathPolicy.Normalize(Path.IsPathRooted(path) ? path : Path.Combine(Projects[run.ProjectId].Path, path));
            RecentWrites.Add(new WriteEvidence(run.ProjectId, run.RunId, m.Id, run.ActivePromptId, full, Now, tool, true));
            if (!failed && tool is "Write" or "Edit" or "MultiEdit" or "NotebookEdit")
            {
                var rel = Path.GetRelativePath(Projects[run.ProjectId].Path, full);
                if (!m.KnownFiles.Contains(rel, StringComparer.OrdinalIgnoreCase)) { m.KnownFiles.Add(rel); if (m.KnownFiles.Count > 200) m.KnownFiles.RemoveAt(0); SaveMission(m); BumpPeers(run.ProjectId); }
                if (!run.TouchedFiles.Contains(rel)) run.TouchedFiles.Add(rel);
                // Observe immediately so the edit is attributed with confirmed evidence.
                if (Captures.TryGetValue(run.ProjectId, out var cap)) _ = Task.Run(() => { try { cap.Observe(full); } catch { } });
            }
            // Release the reservation after the write completes and the hash is captured.
            Reservations.Remove(full);
        }
        if (run.Mode == PermissionMode.Turbo && tool is not ("Read" or "Glob" or "Grep" or "LS"))
        {
            var cmd = input.ValueKind == JsonValueKind.Object ? Str(input, "command") : null;
            var isGit = cmd?.TrimStart().StartsWith("git", StringComparison.OrdinalIgnoreCase) == true;
            if (!isGit)
            {
                AddNotice(new Notice
                {
                    AccountId = m.AccountId, MissionId = m.Id, Kind = failed ? "failure" : "success", GroupKey = "turbo-" + run.RunId,
                    Headline = $"Turbo activity · Tab {m.TabNumber}",
                    Sentence = $"{tool}{(path is null ? "" : " " + Path.GetFileName(path))}{(cmd is null ? "" : ": " + Trim(Redact(cmd), 80))} · {(failed ? "failed" : "completed")}",
                    Action = "changes:" + m.Id, ActionLabel = "View before / after",
                }, toast: false);
            }
        }
        LogEvent(failed ? "posttool-failed" : "posttool", run.AccountId, run.MissionId, run.RunId, new { tool, path, error = failed ? Str(p, "error") : null });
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
        if (run.OutstandingOpId is { } op && Queue.TryGetValue(op, out var q) && q.State == QueueState.DispatchAttempted)
        {
            var sent = Normalize(Protector.UnprotectString("draft-" + m.AccountId, q.ProtectedText));
            if (Normalize(prompt) == sent || Normalize(prompt).Contains(sent[..Math.Min(sent.Length, 60)]))
            {
                QueueMachine.Transition(q, QueueState.Submitted, Actor.Evidence);
                QueueMachine.Transition(q, QueueState.Processing, Actor.Evidence);
                SaveQueue(q);
                matched = q;
            }
        }
        if (matched is null && !prompt.StartsWith('/'))
        {
            // A direct terminal submission enters the same activity model.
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
            // Without a CLI prompt_id, the queue item id identifies the prompt for change grouping.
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

        // Compact peer context accompanies the next normal prompt only after a material change.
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
        if (run.OutstandingOpId is { } op && Queue.TryGetValue(op, out var q) && QueueMachine.IsInFlight(q.State))
        {
            var target = outcome switch { "Failed" => QueueState.Failed, "Interrupted" => QueueState.Interrupted, _ => QueueState.Finished };
            if (q.State == QueueState.DispatchAttempted) { q.State = QueueState.Submitted; }
            if (QueueMachine.CanTransition(q.State, target, Actor.Evidence)) QueueMachine.Transition(q, target, Actor.Evidence, outcome);
            SaveQueue(q);
        }
        run.OutstandingOpId = null;
        run.ActivePromptId = null;
        run.PendingQuestion = null;
        if (outcome == "Failed")
        {
            var err = Str(p, "error") ?? Str(p, "error_message") ?? p.ToString();
            if (err.Contains("usage limit", StringComparison.OrdinalIgnoreCase) || err.Contains("rate limit", StringComparison.OrdinalIgnoreCase)
                || err.Contains("quota", StringComparison.OrdinalIgnoreCase) || err.Contains("limit reached", StringComparison.OrdinalIgnoreCase))
            {
                RecordUsage(new UsageObservation { AccountId = run.AccountId, ObservedAt = Now, Source = "provider-refusal", ProviderRefused = true });
            }
        }
        if (run.StopRequested && outcome == "Interrupted") { }
        SetRunState(run, RunState.Ready);
        foreach (var k in Reservations.Where(kv => kv.Value.RunId == run.RunId).Select(kv => kv.Key).ToList()) Reservations.Remove(k);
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
                    Headline = $"Tab {m.TabNumber} needs your input", Sentence = Trim(run.PendingQuestion, 140), ActionLabel = "Go to tab", Action = "open:" + m.Id,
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
            run.HooksObserved = true;
            if (obs.ContextPct is not null && Missions.TryGetValue(run.MissionId, out var m)) RunContext[run.MissionId] = (obs.ContextPct, obs.CostUsd);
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

    // ------------------------------------------------------------------ attribution and capture

    internal Attribution Attribute(string projectId, string relPath, DateTimeOffset at)
    {
        lock (_gate)
        {
            if (!Projects.TryGetValue(projectId, out var p)) return new("unknown", null, null, null, null);
            var full = PathPolicy.Normalize(Path.Combine(p.Path, relPath));
            var window = TimeSpan.FromSeconds(8);
            var confirmed = RecentWrites.Where(w => w.ProjectId == projectId && w.FullPath.Equals(full, StringComparison.OrdinalIgnoreCase) && (at - w.At).Duration() <= window)
                .OrderByDescending(w => w.At).ToList();
            var byMission = confirmed.Select(w => w.MissionId).Distinct().ToList();
            if (byMission.Count == 1)
            {
                var w = confirmed[0];
                return new("confirmed", w.MissionId, w.RunId, w.PromptId, $"{w.Tool} by Tab {Missions.GetValueOrDefault(w.MissionId)?.TabNumber}");
            }
            if (byMission.Count > 1) return new("possible", null, null, null, "Several sessions wrote this file at the same time");
            var busy = Runs.Values.Where(r => r.ProjectId == projectId && r.Busy).ToList();
            if (busy.Count == 1)
                return new("possible", busy[0].MissionId, busy[0].RunId, busy[0].ActivePromptId, "Timing only · one session was working");
            return new("unknown", null, null, null, "External or unknown author");
        }
    }

    private void StartCaptureLocked(string projectId)
    {
        if (Captures.ContainsKey(projectId) || !Projects.TryGetValue(projectId, out var p) || !p.MonitoringEnabled) return;
        if (p.OwnerAccountId is null || !Directory.Exists(p.Path)) return;
        var cap = new ChangeCapture(Db, Blobs, Settings, p, p.OwnerAccountId, p.OwnerGeneration, (rel, at) => Attribute(projectId, rel, at));
        cap.Recorded += c => OnChangeRecorded(c);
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

    /// <summary>Closes the prior owner's capture interval (permission change or transfer).</summary>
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
            // Late events from a stale owner generation are rejected.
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
}
