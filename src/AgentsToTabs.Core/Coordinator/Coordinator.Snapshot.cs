using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Core.Coordinator;

public sealed partial class Coordinator
{
    private static readonly AppSettings SettingsDefaults = new();

    public object Snapshot()
    {
        lock (_gate)
        {
            var accId = ActiveAccountId is { } active && Accounts.ContainsKey(active) ? active : null;
            var accounts = Accounts.Values.OrderBy(a => a.Created).Select(a =>
            {
                var runs = Runs.Values.Where(r => r.AccountId == a.Id).ToList();
                var au = DisplayUsageLocked(a.Id);
                UsageState.TryGetValue(a.Id, out var ev);
                return new
                {
                    a.Id, a.Alias, a.Color, kind = a.Kind.ToString(), provider = a.Provider.ToString(), providerName = ProviderName(a.Provider), billing = a.BillingKind, email = a.Email,
                    running = runs.Count(r => r.Busy), waiting = runs.Count(r => r.State == RunState.AwaitingInput),
                    attention = Notices.Values.Count(n => n.AccountId == a.Id && n.Actionable && !n.Resolved),
                    limitHeld = ev is not null && ev.Holds.Count > 0,
                    live = runs.Count,
                    weeklyPct = au?.WeeklyReset <= Now ? null : au?.WeeklyPct, weeklyReset = au?.WeeklyReset, fiveHourPct = au?.FiveHourReset <= Now ? null : au?.FiveHourPct, fiveHourReset = au?.FiveHourReset,
                    fiveHourAt = au?.FiveHourSeenAt, weeklyAt = au?.WeeklySeenAt,
                    usageChecking = _checkingUsage.Contains(a.Id), usageProblem = _usageProblems.GetValueOrDefault(a.Id), usageSaved = au?.Source == "saved",
                    costUsd = au?.CostUsd, usageAt = au?.ObservedAt, usageStale = ev?.Stale ?? true,
                    bandW = ev?.WeeklyBand ?? "unknown", band5 = ev?.FiveHourBand ?? "unknown", exhausted = ev?.Exhausted ?? false,
                    identityChanged = a.IdentityChangedAt is not null, identityRevision = a.IdentityRevision, previousEmail = a.IdentityChangedAt is null ? null : a.PreviousEmail,
                    billingScope = a.VerifiedPrincipal is null ? "unverified" : SameIdentity(a.Id).Any() ? "shared" : "verified", signIn = SignInState(a), sharesWith = SameIdentity(a.Id).Select(id => Accounts[id].Alias).ToList(),
                };
            }).ToList();
            if (accId is null) return new { accounts, activeAccountId = (string?)null, onboarding = !Settings.OnboardingComplete, settings = Settings, settingsDefaults = SettingsDefaults, settingsLayout = ReadLayout(), updatesCheckedAt = UpdatesCheckedAt, updateFailures = UpdateFailures, claude = ClaudeDto(), codex = CodexDto() };

            var ws = Workspace(accId);
            var tabMissions = ws.Tabs.Select(t => Missions.GetValueOrDefault(t.MissionId)).Where(m => m is not null).ToList();
            var labels = TabLabels.Compute(tabMissions.Select(m => Projects[m!.ProjectId].Path).Distinct().ToList());
            var tabs = ws.Tabs.Where(t => Missions.ContainsKey(t.MissionId)).Select(t =>
            {
                var m = Missions[t.MissionId];
                var p = Projects[m.ProjectId];
                var run = RunFor(m.Id);
                var role = ViewIsControllerLocked(t) ? ViewRole.Controller : ViewRole.Mirror;
                var queue = Queue.Values.Where(q => q.MissionId == m.Id && (QueueMachine.IsPending(q.State) || QueueMachine.IsInFlight(q.State) || q.State == QueueState.DeliveryUncertain))
                    .OrderBy(q => q.Order).Select(q => new { q.Id, preview = Preview(QueueText(q)), state = q.State.ToString(), q.Revision, q.Priority, q.Origin }).ToList();
                var recent = Queue.Values.Where(q => q.MissionId == m.Id && QueueMachine.IsTerminal(q.State)).OrderByDescending(q => q.FinishedAt).Take(8)
                    .Select(q => new { q.Id, preview = Preview(QueueText(q)), state = q.State.ToString(), q.Outcome, at = q.FinishedAt }).ToList();
                RunContext.TryGetValue(m.Id, out var ctx);
                return new
                {
                    t.ViewId, missionId = m.Id, provider = m.Provider.ToString(), agent = Providers.ProviderCatalog.Info(m.Provider).AgentName, caps = Providers.ProviderCatalog.Info(m.Provider).Capabilities, number = m.TabNumber, label = labels.GetValueOrDefault(p.Path) ?? p.Path, fullPath = p.Path, projectId = p.Id,
                    m.Title, m.TitleManual, m.Activity, role = role.ToString(), runId = run?.RunId, leaseGen = run?.Lease.Generation ?? 0,
                    runState = run?.State.ToString() ?? (m.Interrupted ? "Interrupted" : "Stopped"), state = StateLabel(m, run),
                    mode = (run?.Mode ?? m.Mode).ToString(), turbo = (run?.Mode ?? m.Mode) == PermissionMode.Turbo,
                    priority = m.Priority.ToString(), priorityTip = Scheduler.Tooltip(m.Priority),
                    holds = HoldKinds.DisplayOrder.Where(m.Holds.Contains).Select(h => new { kind = h, text = HoldKinds.Describe(h) }).ToList(),
                    stopEdit = m.Holds.Contains(HoldKinds.StopEdit) ? new
                    {
                        draftId = m.StopEditDraftId,
                        original = m.StopEditQueueId is { } sq && Queue.TryGetValue(sq, out var sqi) ? Preview(QueueText(sqi)) : null,
                        waiting = Queue.Values.Count(q => q.MissionId == m.Id && q.State == QueueState.Approved && !q.Priority),
                        correctionQueued = Queue.Values.Any(q => q.MissionId == m.Id && q.Priority && QueueMachine.IsPending(q.State)),
                    } : null,
                    waitReason = WaitReason(m, run), queue, recent,
                    waitFor = m.DependsOn.Select(d => new { d.OnMissionId, tab = Missions.GetValueOrDefault(d.OnMissionId)?.TabNumber, d.Satisfied, d.Reason }).ToList(),
                    status = m.Status.ToString(), m.Pinned, m.Interrupted, m.InterruptedNote, m.External, m.AutoResumeOnReset, note = m.UserNote, memo = m.NoteMemoSeconds > 0 ? new { seconds = Math.Round(m.NoteMemoSeconds, 1), at = m.NoteMemoAt } : null,
                    pendingQuestion = run?.PendingQuestion, askId = run?.PendingAsk?.RequestId, model = run?.Model ?? m.Model, modelChoice = m.Model, identityProblem = run?.IdentityProblem, hooks = run?.HooksObserved ?? false, protection = ProtectionState(run), identityVerified = run?.IdentityVerified ?? false, stopUnconfirmed = run?.StopUnconfirmed ?? false, stillStopping = StillStopping(run), externalState = m.External && run is null ? ExternalActivityFor(m) : null,
                    terminalDirty = run?.Worker?.TerminalLineDirty ?? false,
                    git = GitOps.IsRepo(p.Path), worktree = m.WorktreeOf is null ? null : new { of = m.WorktreeOf, branch = m.WorktreeBranch },
                    editorHeight = t.EditorHeight, changesOpen = t.ChangesOpen, changesWidth = t.ChangesWidth, focus = t.Focus,
                    instructions = run?.Instructions.Select(i => new { path = i.Path, scope = i.Scope, reason = i.Reason }).ToList(),
                    context = ctx.Context, cost = ctx.Cost,
                    peers = PeerRows(m.ProjectId, m.Id),
                    suggestions = Dependencies.Suggest(m, Missions.Values).Select(s => new { missionId = s.Other.Id, tab = s.Other.TabNumber, s.Reason }).Take(3).ToList(),
                    owner = Accounts.GetValueOrDefault(p.OwnerAccountId ?? "")?.Alias, transferState = p.TransferState,
                    grants = p.Grants.Where(g => !GrantLifetime.Expired(g, Now, RunLive)).Select(g => new { g.Id, g.Kind, g.Target, g.Write, g.Scope, g.Direction, g.Expires, until = GrantLifetime.Describe(g, Now, RunLive, Zone) }).ToList(),
                };
            }).ToList();

            var u = DisplayUsageLocked(accId);
            UsageState.TryGetValue(accId, out var uev);
            var acc = Accounts[accId];
            var usage = new
            {
                kind = acc.Kind == AccountKind.ApiKey ? "api" : "subscription",
                fiveHourPct = u?.FiveHourReset <= Now ? null : u?.FiveHourPct, fiveHourReset = u?.FiveHourReset, weeklyPct = u?.WeeklyReset <= Now ? null : u?.WeeklyPct, weeklyReset = u?.WeeklyReset,
                checking = _checkingUsage.Contains(accId), problem = _usageProblems.GetValueOrDefault(accId),
                costUsd = u?.CostUsd, spendPct = u?.SpendPct, observedAt = u?.ObservedAt, source = u?.Source,
                fiveHourAt = u?.FiveHourSeenAt, weeklyAt = u?.WeeklySeenAt,
                fiveHourRunsOut = acc.Kind == AccountKind.ApiKey ? null : ForecastLocked(accId).five, weeklyRunsOut = acc.Kind == AccountKind.ApiKey ? null : ForecastLocked(accId).week,
                providerBlock = ProviderBlocks.TryGetValue(accId, out var pb) ? new { kind = pb.Kind.ToString(), text = Refusals.Explain(pb.Kind), retryAt = pb.RetryAt, manual = !pb.ClearsByTime } : null,
                cost = acc.Kind == AccountKind.ApiKey ? CostFor(accId, ActiveProjectLocked(ws), ActiveRunLocked(ws)) : null,
                stale = uev?.Stale ?? true, band5 = uev?.FiveHourBand ?? "unknown", bandW = uev?.WeeklyBand ?? "unknown", hint90 = uev?.Hint90 ?? false,
                exhausted = uev?.Exhausted ?? false, explanations = uev?.Explanations ?? [],
                needsDecision = (uev?.NeedsAnswer ?? []).OrderBy(d => d == UsageEvaluator.Shown(uev!.NeedsAnswer) ? 0 : 1)
                    .Select(d => new { d.Id, kind = d.Kind == "week" ? "weekly" : d.Kind, d.ResetAt, d.TriggerPct }).ToList(),
                affected = Missions.Values.Count(m => m.AccountId == accId && m.Status == MissionStatus.Open && m.Holds.Any(h => h.StartsWith("usage"))),
                affectedProjects = Missions.Values.Where(m => m.AccountId == accId && m.Status == MissionStatus.Open && m.Holds.Any(h => h.StartsWith("usage")))
                    .GroupBy(m => m.ProjectId).Select(g => new
                    {
                        projectId = g.Key, name = Path.GetFileName(Projects[g.Key].Path.TrimEnd('\\')), owned = Projects[g.Key].OwnerAccountId == accId,
                        tabs = g.OrderBy(m => m.TabNumber).Select(m => new { missionId = m.Id, tab = m.TabNumber, title = m.Title, background = Workspace(accId).Tabs.All(t => t.MissionId != m.Id), running = RunFor(m.Id) is not null }).ToList(),
                    }).ToList(),
            };
            var others = accounts.Where(a => a.Id != accId).Select(a => new { a.Id, a.Alias, a.Color, a.email, a.running, a.waiting, a.attention, a.weeklyPct, a.fiveHourPct, a.bandW }).ToList();
            var notices = Notices.Values.Where(n => !(n.Resolved && Now - n.Created > TimeSpan.FromDays(2)))
                .OrderByDescending(n => n.Created).Take(150).ToList();
            var cards = Cards.Values.Where(c => c.AccountId == accId && c.State == "proposed").Select(c => new
            {
                c.Id, c.Type, c.Text, from = Missions.GetValueOrDefault(c.FromMissionId)?.TabNumber, fromTitle = Missions.GetValueOrDefault(c.FromMissionId)?.Title,
                to = Missions.GetValueOrDefault(c.ToMissionId)?.TabNumber, toTitle = Missions.GetValueOrDefault(c.ToMissionId)?.Title, c.ToMissionId, c.FromMissionId,
            }).ToList();
            return new
            {
                accounts, activeAccountId = accId, tabs, activeViewId = ws.ActiveViewId, closedCount = ws.ClosedStack.Count, usage, others,
                notices, unread = notices.Count(n => !n.Read), cards, settings = Settings, settingsDefaults = SettingsDefaults, settingsLayout = ReadLayout(), updatesCheckedAt = UpdatesCheckedAt, updateFailures = UpdateFailures, claude = ClaudeDto(), codex = CodexDto(), updates = _updates.ToList(), updating = UpdatingComponent,
                onboarding = !Settings.OnboardingComplete, recovery = RecoveryFor(accId),
                storage = LastCleanup is null ? null : new { used = LastCleanup.BytesAfter, limit = LastCleanup.EffectiveLimit, oldest = LastCleanup.OldestRemaining },
                version = StateVersion,
            };
        }
    }

    private object CodexDto() => new
    {
        path = Codex?.Path, version = Codex?.Version, source = Codex?.Source, problem = Codex?.Problem, readiness = CodexReadiness(),
        testedFrom = Providers.CodexLocator.TestedFrom, testedBefore = Providers.CodexLocator.TestedBefore,
    };

    private object ClaudeDto() => new
    {
        path = Claude?.Path, version = Claude?.Version, source = Claude?.Source, npm = Claude?.IsNpm, problem = Claude?.Problem,
        capabilities = Capabilities.Select(c => new { c.Name, c.Available, c.Evidence }).ToList(),
        readiness = ClaudeReadiness(),
    };

    private string? ActiveProjectLocked(AccountWorkspace ws) =>
        ws.Tabs.FirstOrDefault(t => t.ViewId == ws.ActiveViewId) is { } v && Missions.TryGetValue(v.MissionId, out var m) ? m.ProjectId : null;

    private string? ActiveRunLocked(AccountWorkspace ws) =>
        ws.Tabs.FirstOrDefault(t => t.ViewId == ws.ActiveViewId) is { } v ? RunFor(v.MissionId)?.RunId : null;

    public sealed record Readiness(string State, string Message);

    public Readiness ClaudeReadinessFor() { lock (_gate) return ClaudeReadiness(); }

    public Readiness CodexReadinessFor() { lock (_gate) return CodexReadiness(); }

    internal Readiness CodexReadiness()
    {
        if (!_codexDetected) return new("checking", "Looking for Codex…");
        if (Codex is null) return new("missing", "Codex is not installed, or the app cannot find it. Install it from OpenAI, or choose codex.exe in Settings › Updates and tools, then press Recheck.");
        if (Codex.Problem is { Length: > 0 } problem) return new("unverified", $"Codex was found but could not be checked: {problem}. Press Recheck, or choose another copy.");
        return Providers.CodexLocator.Support(Codex.Version) switch
        {
            "too-old" => new("incompatible", $"Codex {Codex.Version} is too old. Agents To Tabs is tested with {Providers.CodexLocator.TestedFrom} and later. Update Codex, then press Recheck."),
            "too-new" => new("unsupported", $"Codex {Codex.Version} is newer than the versions Agents To Tabs is tested with (before {Providers.CodexLocator.TestedBefore}). It is not supported yet."),
            "unknown" => new("unverified", "Codex was found but did not report its version. Press Recheck."),
            _ => new("ready", $"Codex {Codex.Version} is ready."),
        };
    }

    public string? OnboardingProblem()
    {
        lock (_gate)
        {
            var claude = ClaudeReadiness();
            if (claude.State == "ready") return null;
            if (Accounts.Values.Any(a => a.Provider == Providers.ProviderId.Codex) && CodexReadiness().State == "ready") return null;
            return claude.Message;
        }
    }

    internal Readiness ClaudeReadiness()
    {
        if (!_claudeDetected) return new("checking", "Looking for Claude Code…");
        if ((Claude is null || Claude.Path is null) && ClaudeBroken is not null) return new("broken", "Claude Code's last update did not finish, so claude.exe cannot start. Press Repair Claude Code.");
        if (Claude is null || Claude.Path is null) return new("missing", "Claude Code is not installed, or the app cannot find it. Install it, or choose claude.exe in Settings › Updates and tools, then press Retry.");
        if (Claude.Problem is { Length: > 0 } problem) return new("unverified", $"Claude Code was found but could not be checked: {problem}. Press Retry, or choose another copy.");
        if (Claude.Version is null && _opt.ClaudeExeOverride is null) return new("unverified", "Claude Code was found but did not report its version, so its safety features cannot be confirmed. Press Retry.");
        if (ProtectionProblem(PermissionMode.Project) is { } why) return new("incompatible", $"This Claude Code version cannot be protected by the app: {why} Update Claude Code, then press Retry.");
        return new("ready", $"Claude Code {Claude.Version} is ready.");
    }

    internal string SignInState(Account a)
    {
        if (a.Kind == AccountKind.ApiKey) return a.ProtectedApiKey is null ? "missing" : "key-saved";
        if (ProviderBlocks.GetValueOrDefault(a.Id)?.Kind == RefusalKind.Authentication) return "expired";
        if (_signedOut.Contains(a.Id)) return "not-signed-in";
        if (_usageProblems.ContainsKey(a.Id)) return "unverified";
        return a.VerifiedPrincipal is not null || ExternalSessions.ProfileAccountUuid(a.ConfigDir) is not null ? "signed-in" : "not-signed-in";
    }

    public string? PromptPreview(string promptId)
    {
        lock (_gate)
        {
            var q = Queue.Values.FirstOrDefault(x => x.HookPromptId == promptId || x.Id == promptId);
            if (q is null) return null;
            try { return Preview(QueueText(q)); } catch { return null; }
        }
    }

    private static string Preview(string s)
    {
        var line = s.Replace("\r", "").Split('\n').FirstOrDefault(l => l.Trim().Length > 0)?.Trim() ?? "";
        return line.Length > 90 ? line[..90] + "…" : line;
    }

    public object? MissionDetails(string missionId)
    {
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return null;
            var p = Projects[m.ProjectId];
            return new
            {
                m.Id, m.Title, m.ConversationId, project = p.Path, account = Accounts[m.AccountId].Alias, created = m.Created, m.LastActive,
                files = m.KnownFiles, queue = Queue.Values.Where(q => q.MissionId == m.Id).OrderBy(q => q.Order).Select(q => new { q.Id, text = QueueText(q), state = q.State.ToString(), q.Outcome }).ToList(),
            };
        }
    }

    public List<object> ProjectMissions(string projectId)
    {
        lock (_gate)
            return Missions.Values.Where(m => m.ProjectId == projectId && m.Status == MissionStatus.Open)
                .Select(m => (object)new { m.Id, m.Title, number = m.TabNumber, state = StateLabel(m, RunFor(m.Id)), account = Accounts[m.AccountId].Alias, m.AccountId, notes = m.Notes }).ToList();
    }
}
