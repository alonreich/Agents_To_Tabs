using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Providers;
using AgentsToTabs.Core.Storage;

namespace AgentsToTabs.Core.Coordinator;

public sealed record OpResult(bool Ok, string? Message = null, string? Id = null, object? Data = null)
{
    public static OpResult Fail(string message) => new(false, message);
    public static OpResult Cancelled(string message) => new(false, message, null, new { cancelled = true });
    public static OpResult Success(string? id = null, string? message = null, object? data = null) => new(true, message, id, data);
}

public sealed partial class Coordinator
{

    private static readonly string[] Palette = ["#6366f1", "#0ea5e9", "#10b981", "#f59e0b", "#ec4899", "#8b5cf6", "#14b8a6", "#ef4444"];

    public static string? CodexKeyProblem(string? key)
    {
        var k = key?.Trim() ?? "";
        if (k.Length == 0) return "Enter the API key.";
        if (k.StartsWith("sk-ant-", StringComparison.Ordinal)) return "This is an Anthropic key. A Codex account needs an OpenAI API key.";
        if (!System.Text.RegularExpressions.Regex.IsMatch(k, "^sk-[A-Za-z0-9_-]{20,}$"))
            return "The key looks incomplete. Copy the whole key from the OpenAI dashboard.";
        return null;
    }

    public static string? ApiKeyProblem(string? key)
    {
        var k = key?.Trim() ?? "";
        if (k.Length == 0) return "Enter the API key.";
        if (!System.Text.RegularExpressions.Regex.IsMatch(k, "^sk-ant-[A-Za-z0-9_-]{20,}$"))
            return "The key looks incomplete. Copy the whole key from the Anthropic Console.";
        return null;
    }

    public OpResult AddAccount(AccountKind kind, string alias, string? apiKey = null, ProviderId provider = ProviderId.ClaudeCode)
    {
        lock (_gate)
        {
            if (provider == ProviderId.Codex && kind == AccountKind.ExistingLogin)
                return OpResult.Fail("Codex accounts always sign in fresh inside the app. Choose ChatGPT sign-in or an OpenAI API key.");
            if (provider == ProviderId.Codex && kind == AccountKind.ApiKey && CodexKeyProblem(apiKey) is { } codexKey) return OpResult.Fail(codexKey);
            alias = string.IsNullOrWhiteSpace(alias) ? provider == ProviderId.Codex ? kind == AccountKind.ApiKey ? "OpenAI API" : "Codex" : kind == AccountKind.ApiKey ? "API" : "Personal" : alias.Trim();
            if (alias.Length > 40) alias = alias[..40];
            if (Accounts.Values.Any(a => a.Alias.Equals(alias, StringComparison.OrdinalIgnoreCase)))
                return OpResult.Fail("Choose a distinct alias for this account.");
            if (kind == AccountKind.ExistingLogin && Accounts.Values.Any(a => a.Kind == AccountKind.ExistingLogin))
                return OpResult.Fail("Your regular Claude Code login is already added.");
            if (kind == AccountKind.ApiKey && string.IsNullOrWhiteSpace(apiKey))
                return OpResult.Fail("Enter the API key.");
            var a = new Account
            {
                Alias = alias, Kind = kind, Provider = provider,
                Color = Palette.FirstOrDefault(c => Accounts.Values.All(o => o.Color != c)) ?? Palette[Accounts.Count % Palette.Length],
                BillingKind = provider == ProviderId.Codex ? kind == AccountKind.ApiKey ? "OpenAI API (pay as you go)" : "ChatGPT plan" : kind == AccountKind.ApiKey ? "API (pay as you go)" : "Subscription",
                DefaultMode = Settings.DefaultMode,
            };
            if (kind != AccountKind.ExistingLogin) a.ConfigDir = provider == ProviderId.Codex ? Paths.ProfileCodexDir(a.Id) : Paths.ProfileConfigDir(a.Id);
            if (kind == AccountKind.ApiKey) a.ProtectedApiKey = Protector.ProtectSecret(apiKey!.Trim());
            if (a.ConfigDir is not null) Directory.CreateDirectory(a.ConfigDir);
            SaveAccount(a);
            SaveWorkspace(new AccountWorkspace { AccountId = a.Id });
            if (ActiveAccountId is null) SetActiveAccountLocked(a.Id);
            VerifyAccountLocked(a);
            Changed();
            return OpResult.Success(a.Id);
        }
    }

    public string? VerifyAccountLocked(Account a)
    {
        var principal = a.Kind == AccountKind.ApiKey ? "api-key:" + (a.ProtectedApiKey is null ? "none" : BlobStore.Hash(System.Text.Encoding.UTF8.GetBytes(Protector.UnprotectSecret(a.ProtectedApiKey)))[..16])
            : a.Provider == ProviderId.Codex ? _codexPrincipals.GetValueOrDefault(a.Id) ?? a.VerifiedPrincipal
            : ExternalSessions.ProfileAccountUuid(a.ConfigDir);
        a.LastVerified = Now;
        if (principal is not null)
        {
            var dupe = Accounts.Values.FirstOrDefault(o => o.Id != a.Id && o.VerifiedPrincipal == principal);
            if (dupe is not null)
            {
                AddNotice(new Notice
                {
                    AccountId = a.Id, Kind = "safety", Actionable = true, GroupKey = "dupe-" + a.Id,
                    Headline = "Same account signed in twice",
                    Sentence = $"{a.Alias} resolved to the same identity as {dupe.Alias}. It is not a second allowance.",
                    ActionLabel = "Manage accounts", Action = "accounts",
                });
            }
            a.ConfirmedPrincipal ??= a.IdentityChangedAt is null ? a.VerifiedPrincipal ?? principal : "unconfirmed-before-upgrade";
            if (a.IdentityChangedAt is not null && principal == a.ConfirmedPrincipal)
            {
                a.IdentityChangedAt = null;
                a.IdentityRevision++;
                foreach (var m in Missions.Values.Where(m => m.AccountId == a.Id)) Release(m.Id, HoldKinds.Billing);
                foreach (var n in Notices.Values.Where(n => n.GroupKey == "billing-" + a.Id && !n.Resolved)) { n.Resolved = true; SaveNotice(n); }
                LogEvent("identity-restored", a.Id, null, null, new { a.IdentityRevision });
            }
            else if (principal != a.ConfirmedPrincipal && (a.IdentityChangedAt is null || a.VerifiedPrincipal != principal))
            {
                foreach (var m in Missions.Values.Where(m => m.AccountId == a.Id)) Hold(m.Id, HoldKinds.Billing);
                LatestUsage.Remove(a.Id);
                _savedUsage.Remove(a.Id);
                _usageChecks.Remove(a.Id);
                a.PreviousEmail ??= a.Email;
                a.IdentityChangedAt = Now;
                a.IdentityRevision++;
                LogEvent("identity-changed", a.Id, null, null, new { a.IdentityRevision });
                AddNotice(new Notice
                {
                    AccountId = a.Id, Kind = "safety", Actionable = true, GroupKey = "billing-" + a.Id,
                    Headline = "Signed-in identity changed",
                    Sentence = $"{a.Alias} now resolves to a different account{(ExternalSessions.ProfileEmail(a.ConfigDir) is { } em ? " (" + em + ")" : "")}. Usage figures from the old sign-in were dropped. Work is paused until you confirm in Settings › Accounts.",
                    ActionLabel = "Review", Action = "accounts",
                });
            }
            a.VerifiedPrincipal = principal;
        }
        else a.VerifiedPrincipal = null;
        RefreshEmailLocked(a);
        SaveAccount(a);
        return principal;
    }

    internal bool RefreshEmailLocked(Account a)
    {
        string? email = a.Kind == AccountKind.ApiKey ? null : a.Provider == ProviderId.Codex ? (a.VerifiedPrincipal is null ? null : a.Email) : ExternalSessions.ProfileEmail(a.ConfigDir);
        var billing = a.Provider == ProviderId.Codex
            ? a.Kind == AccountKind.ApiKey ? "OpenAI API key · billed per use" : a.VerifiedPrincipal is null ? "ChatGPT plan · sign in pending" : "ChatGPT plan"
            : a.Kind == AccountKind.ApiKey ? "API key · billed per use" : email is null ? "Subscription · sign in pending" : "Subscription";
        if (email == a.Email && billing == a.BillingKind) return false;
        a.Email = email;
        a.BillingKind = billing;
        return true;
    }

    private DateTimeOffset _lastEmailRefresh;

    private bool RefreshEmailsLocked()
    {
        if (Now - _lastEmailRefresh < TimeSpan.FromSeconds(20)) return false;
        _lastEmailRefresh = Now;
        var changed = false;
        foreach (var a in Accounts.Values)
        {
            if (a.Kind != AccountKind.ApiKey && ExternalSessions.ProfileAccountUuid(a.ConfigDir) is { } now && now != a.VerifiedPrincipal)
            {
                VerifyAccountLocked(a);
                changed = true;
            }
            if (RefreshEmailLocked(a)) { SaveAccount(a); changed = true; }
        }
        return changed;
    }

    public OpResult ConfirmBilling(string accountId, long? revision = null)
    {
        lock (_gate)
        {
            if (!Accounts.TryGetValue(accountId, out var a)) return OpResult.Fail("Unknown account.");
            if (a.IdentityChangedAt is null) return OpResult.Fail("There is no sign-in change to confirm.");
            if (revision is not null && revision != a.IdentityRevision) return OpResult.Fail("The sign-in changed again. Review the current one before confirming.");
            if (a.VerifiedPrincipal is null) return OpResult.Fail("This profile is not signed in. Sign in first.");
            a.ConfirmedPrincipal = a.VerifiedPrincipal;
            a.IdentityChangedAt = null;
            a.PreviousEmail = null;
            a.IdentityRevision++;
            SaveAccount(a);
            foreach (var m in Missions.Values.Where(m => m.AccountId == accountId)) Release(m.Id, HoldKinds.Billing);
            foreach (var n in Notices.Values.Where(n => n.AccountId == accountId && n.GroupKey == "billing-" + accountId && !n.Resolved)) { n.Resolved = true; SaveNotice(n); }
            LogEvent("identity-confirmed", a.Id, null, null, new { a.IdentityRevision });
        }
        Changed();
        return OpResult.Success(message: "New sign-in confirmed. Its sessions continue and are billed to it.");
    }

    internal IEnumerable<string> SameIdentity(string accountId) =>
        Accounts.TryGetValue(accountId, out var a) && a.VerifiedPrincipal is { } p
            ? Accounts.Values.Where(o => o.Id != accountId && o.VerifiedPrincipal == p).Select(o => o.Id).ToList()
            : [];

    public OpResult SwitchAccount(string accountId)
    {
        lock (_gate)
        {
            if (!Accounts.TryGetValue(accountId, out var a)) return OpResult.Fail("Unknown account.");
            SetActiveAccountLocked(accountId);
            VerifyAccountLocked(a);
            if (_opt.StartTimers && a.Kind != AccountKind.ApiKey) _ = Task.Run(() => RefreshAccountUsageAsync(accountId));
        }
        Changed();
        return OpResult.Success(accountId, "Switched to " + Accounts[accountId].Alias);
    }

    private void SetActiveAccountLocked(string? accountId)
    {
        ActiveAccountId = string.IsNullOrEmpty(accountId) ? null : accountId;
        Db.Put("ui", "active-account", null, new[] { ActiveAccountId ?? "" });
    }

    public sealed record RemovalPlan(
        string AccountId, string Alias, int RunningWorkers, int UncertainDeliveries, int QueuedPrompts, int Drafts, int OpenSessions,
        List<RemovalProject> OwnedProjects, bool PendingTransfer, string Credentials, string Keeps, List<string> Blockers);

    public sealed record RemovalProject(string ProjectId, string Name, int Sessions, bool Running);

    public RemovalPlan? PlanRemoval(string accountId)
    {
        lock (_gate)
        {
            if (!Accounts.TryGetValue(accountId, out var a)) return null;
            var missions = Missions.Values.Where(m => m.AccountId == accountId).ToList();
            var ids = missions.Select(m => m.Id).ToHashSet();
            var running = Runs.Values.Count(r => r.AccountId == accountId && r.Live);
            var uncertain = Queue.Values.Count(q => ids.Contains(q.MissionId) && q.State == QueueState.DeliveryUncertain);
            var queued = Queue.Values.Count(q => ids.Contains(q.MissionId) && QueueMachine.IsPending(q.State));
            var owned = Projects.Values.Where(p => p.OwnerAccountId == accountId)
                .Select(p => new RemovalProject(p.Id, Path.GetFileName(p.Path.TrimEnd('\\')), missions.Count(m => m.ProjectId == p.Id && m.Status == MissionStatus.Open), Runs.Values.Any(r => r.ProjectId == p.Id && r.Live)))
                .OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var pendingTransfer = Db.All<TransferRecord>("transfer").Any(t => (t.SourceAccountId == accountId || t.DestAccountId == accountId) && t.Stage is "prepared" or "publishing" or "committing");
            var blockers = new List<string>();
            if (running > 0) blockers.Add($"{Plural(running, "Claude Code session is", "Claude Code sessions are")} running. Stop them first.");
            if (uncertain > 0) blockers.Add($"{Plural(uncertain, "prompt has", "prompts have")} unknown delivery. Resolve them first.");
            if (owned.Count > 0) blockers.Add($"It owns {Plural(owned.Count, "project", "projects")}. Transfer or release each one first.");
            if (pendingTransfer) blockers.Add("A transfer involving this account is not finished.");
            var credentials = a.Kind switch
            {
                AccountKind.ApiKey => "The saved API key is deleted from this app.",
                AccountKind.ExistingLogin => "Your regular Claude Code login is not touched.",
                _ => "Its separate sign-in is deleted too, unless you untick the box below.",
            };
            return new RemovalPlan(a.Id, a.Alias, running, uncertain, queued, Drafts.Values.Count(d => d.AccountId == accountId), missions.Count(m => m.Status == MissionStatus.Open),
                owned, pendingTransfer, credentials,
                "Project files are never touched. This account's sessions are archived, its queued prompts are cancelled, and its drafts and history stay in local storage until normal cleanup removes them.",
                blockers);
        }
    }

    public sealed record ReleaseImpact(string Stamp, int Sessions, int Messages, int Grants);

    public ReleaseImpact? PreviewRelease(string projectId, string accountId)
    {
        lock (_gate)
        {
            if (!Projects.TryGetValue(projectId, out var p) || p.OwnerAccountId != accountId) return null;
            var ids = Missions.Values.Where(m => m.ProjectId == projectId && m.AccountId == accountId && m.Status == MissionStatus.Open).Select(m => m.Id).Order().ToArray();
            var pending = Queue.Values.Where(q => ids.Contains(q.MissionId) && QueueMachine.IsPending(q.State)).Select(q => new { q.Id, q.State }).OrderBy(q => q.Id).ToArray();
            var stamp = BlobStore.Hash(System.Text.Encoding.UTF8.GetBytes(Json.Serialize(new { p.OwnerGeneration, ids, pending, p.Grants })));
            return new(stamp, ids.Length, pending.Length, p.Grants.Count);
        }
    }

    public OpResult ReleaseProject(string projectId, string accountId, string? stamp = null)
    {
        lock (_gate)
        {
            if (!Projects.TryGetValue(projectId, out var p)) return OpResult.Fail("Unknown project.");
            if (p.OwnerAccountId != accountId) return OpResult.Fail("Only the account that owns this project can release it.");
            if (stamp != null && PreviewRelease(projectId, accountId)?.Stamp != stamp) return OpResult.Fail("Project work changed. Review the release again.");
            if (p.TransferState != "None") return OpResult.Fail("This project is in a transfer or handover. Finish or reclaim it first.");
            if (Runs.Values.Any(r => r.ProjectId == projectId && r.Live)) return OpResult.Fail("Stop the Claude Code sessions in this project first.");
            Db.InTransaction(() =>
            {
                p.OwnerAccountId = null;
                p.OwnerGeneration++;
                p.Grants.Clear();
                SaveProject(p);
                foreach (var m in Missions.Values.Where(m => m.ProjectId == projectId && m.AccountId == accountId && m.Status == MissionStatus.Open))
                {
                    m.Status = MissionStatus.Archived;
                    SaveMission(m);
                    foreach (var q in Queue.Values.Where(q => q.MissionId == m.Id && QueueMachine.IsPending(q.State)).ToList())
                    {
                        QueueMachine.Transition(q, QueueState.Canceled, Actor.User, "Project released");
                        SaveQueue(q);
                    }
                }
            });
            if (Captures.Remove(projectId, out var capture)) capture.Dispose();
            LogEvent("project-released", accountId, null, null, new { projectId });
        }
        Changed();
        return OpResult.Success(message: "Released. Any account can open this folder now; nothing in it was changed.");
    }

    public OpResult RemoveAccount(string accountId, bool removeCredentials)
    {
        lock (_gate)
        {
            if (!Accounts.TryGetValue(accountId, out var a)) return OpResult.Fail("Unknown account.");
            if (PlanRemoval(accountId) is { Blockers.Count: > 0 } plan) return OpResult.Fail(plan.Blockers[0]);
            Db.InTransaction(() =>
            {
                foreach (var m in Missions.Values.Where(m => m.AccountId == accountId && m.Status == MissionStatus.Open))
                {
                    m.Status = MissionStatus.Archived;
                    SaveMission(m);
                }
                var ids = Missions.Values.Where(m => m.AccountId == accountId).Select(m => m.Id).ToHashSet();
                foreach (var q in Queue.Values.Where(q => ids.Contains(q.MissionId) && QueueMachine.IsPending(q.State)).ToList())
                {
                    QueueMachine.Transition(q, QueueState.Canceled, Actor.User, "Account removed");
                    SaveQueue(q);
                }
                Db.Delete("account", accountId);
                Db.Delete("phrases", accountId);
                Db.Delete("recipes", accountId);
            });
            Accounts.Remove(accountId);
            ProviderBlocks.Remove(accountId);
            LatestUsage.Remove(accountId);
            _savedUsage.Remove(accountId);
            _usageChecks.Remove(accountId);
            _usageProblems.Remove(accountId);
            _signedOut.Remove(accountId);
            if (removeCredentials && a.ConfigDir is not null && Path.GetDirectoryName(a.ConfigDir) is { } profile
                && string.Equals(Path.GetFullPath(Path.GetDirectoryName(profile) ?? ""), Path.GetFullPath(Paths.Profiles), StringComparison.OrdinalIgnoreCase))
            {
                try { Directory.Delete(profile, true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            Workspaces.Remove(accountId);
            if (ActiveAccountId == accountId) SetActiveAccountLocked(Accounts.Keys.FirstOrDefault());
            LogEvent("account-removed", null, null, null, new { kind = a.Kind.ToString() });
        }
        Changed();
        return OpResult.Success(message: "Account removed from this app. Project files were not touched.");
    }

    internal string? ApiKeyFor(Account a) => a.ProtectedApiKey is null ? null : Protector.UnprotectSecret(a.ProtectedApiKey);

    internal AccountWorkspace Workspace(string accountId)
    {
        if (!Workspaces.TryGetValue(accountId, out var w))
        {
            w = new AccountWorkspace { AccountId = accountId };
            SaveWorkspace(w);
        }
        return w;
    }

    public sealed record ClaimResult(bool Ok, string? ProjectId, string? Message);

    public ClaimResult ClaimProject(string folder, string accountId)
    {
        lock (_gate)
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return new(false, null, "That folder does not exist. Locate the folder to continue.");
            string canonical;
            try { canonical = PathPolicy.ResolveFinal(PathPolicy.Normalize(folder)) ?? PathPolicy.Normalize(folder); }
            catch (Exception e) { return new(false, null, "Invalid folder: " + e.Message); }
            if (canonical.StartsWith(Paths.Root, StringComparison.OrdinalIgnoreCase))
                return new(false, null, "The workspace's own storage cannot be a project.");
            var identity = PathPolicy.Identity(canonical);
            var key = canonical.ToLowerInvariant();
            bool Same(Project p) => p.CanonicalKey == key || (identity is not null && p.FolderIdentity == identity);
            var existing = Projects.Values.Where(Same).OrderBy(p => p.Created).FirstOrDefault(p => p.OwnerAccountId == accountId)
                ?? Projects.Values.Where(Same).OrderBy(p => p.Created).FirstOrDefault(p => p.OwnerAccountId is null);
            if (existing is not null)
            {
                if (existing.FolderIdentity is not null && identity is not null && existing.FolderIdentity != identity)
                    return new(false, existing.Id, "A different folder now exists at this path. Verify it before restoring controls.");
                if (existing.TransferState == "ExternalOwner")
                    return new(false, existing.Id, "This project was handed over to another AI. Reclaim it first.");
                if (existing.OwnerAccountId is null)
                {
                    existing.OwnerAccountId = accountId;
                    existing.OwnerGeneration++;
                }
                existing.LastUsed = Now;
                existing.Path = canonical;
                SaveProject(existing);
                if (Captures.TryGetValue(existing.Id, out var watching) && (watching.AccountId != existing.OwnerAccountId || watching.OwnerGeneration != existing.OwnerGeneration))
                    RestartCaptureLocked(existing.Id);
                return new(true, existing.Id, null);
            }
            var p = new Project
            {
                Path = canonical, CanonicalKey = key, FolderIdentity = identity, OwnerAccountId = accountId, OwnerGeneration = 1,
            };
            SaveProject(p);
            return new(true, p.Id, PathPolicy.IsNetworkOrRemovable(canonical) ? "This folder is on a shared or removable drive; other users may be able to read it." : null);
        }
    }

    internal string? VerifyProjectIdentity(Project p)
    {
        if (!Directory.Exists(p.Path)) return "The project folder is missing. Locate the folder to continue.";
        var id = PathPolicy.Identity(p.Path);
        if (p.FolderIdentity is not null && id is not null && id != p.FolderIdentity)
            return "A different folder now exists at this path. Verify it before restoring controls.";
        return null;
    }

    public OpResult NewSession(string accountId, string folder, Priority priority, PermissionMode? mode, string? title = null, bool start = true)
    {
        var claim = ClaimProject(folder, accountId);
        if (!claim.Ok) return new(false, claim.Message, claim.ProjectId);
        string missionId;
        ProviderId provider;
        lock (_gate)
        {
            var acc = Accounts[accountId];
            provider = acc.Provider;
            var chosen = mode ?? Settings.DefaultMode;
            if (chosen == PermissionMode.Turbo && !Settings.TurboRiskAccepted) chosen = PermissionMode.Project;
            var m = new Mission
            {
                AccountId = accountId, Provider = acc.Provider, ProjectId = claim.ProjectId!, Priority = priority,
                Mode = chosen, TurboLaunchApproved = chosen == PermissionMode.Turbo, Title = string.IsNullOrWhiteSpace(title) ? TitleDeriver.Neutral : title.Trim(),
                TitleManual = !string.IsNullOrWhiteSpace(title),
            };
            var ws = Workspace(accountId);
            m.TabNumber = ws.NextTabNumber++;
            SaveMission(m);
            missionId = m.Id;
            OpenViewLocked(m, ViewRole.Controller);
            SaveWorkspace(ws);
            BumpPeers(m.ProjectId);
        }
        var started = start ? StartRun(missionId, resume: false) : null;
        Changed();
        return OpResult.Success(missionId, started is { Ok: false } ? $"The tab is open, but {ProviderName(provider)} did not start: {started.Message}" : claim.Message);
    }

    public OpResult OpenMission(string missionId, bool mirror = false, bool startIfStopped = true)
    {
        string? viewId;
        bool needsStart;
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return OpResult.Fail("This session no longer exists.");
            if (m.AccountId != ActiveAccountId) return OpResult.Fail("Switch to this session's account first.");
            if (Db.All<PendingSessionDelete>("session-delete").Any(x => x.MissionId == missionId)) return OpResult.Fail("This session is being deleted. Use Undo to keep it.");
            var p = Projects[m.ProjectId];
            if (p.OwnerAccountId != m.AccountId && m.Status == MissionStatus.Open)
                return new(false, "This project is owned by another account. Review the transfer first.", p.Id, new { needsTransfer = true });
            var ws = Workspace(m.AccountId);
            var existing = ws.Tabs.FirstOrDefault(t => t.MissionId == missionId);
            if (existing is not null && !mirror)
            {
                ws.ActiveViewId = existing.ViewId;
                SaveWorkspace(ws);
                Changed();
                return OpResult.Success(existing.ViewId, "Focused existing tab");
            }
            var run = RunFor(missionId);
            var view = OpenViewLocked(m, run is not null && run.Lease.ControllerViewId is not null ? ViewRole.Mirror : ViewRole.Controller);
            viewId = view.ViewId;
            SaveWorkspace(ws);
            needsStart = run is null && startIfStopped && m.Status == MissionStatus.Open && !m.Holds.Contains(HoldKinds.Ownership);
        }
        var started = needsStart ? StartRun(missionId, resume: Missions[missionId].Started) : null;
        Changed();
        return OpResult.Success(viewId, started is { Ok: false } ? $"Claude Code did not start: {started.Message}" : null);
    }

    private WorkspaceView OpenViewLocked(Mission m, ViewRole role, bool activate = true)
    {
        var ws = Workspace(m.AccountId);
        var v = new WorkspaceView { MissionId = m.Id, Role = role };
        if (RunFor(m.Id) is null && ws.Tabs.Any(t => t.MissionId == m.Id && t.Role == ViewRole.Controller)) v.Role = ViewRole.Mirror;
        ws.Tabs.Add(v);
        if (activate || ws.ActiveViewId is null) ws.ActiveViewId = v.ViewId;
        if (RunFor(m.Id) is { } run)
        {
            var isController = run.Lease.Attach(v.ViewId);
            v.Role = isController ? ViewRole.Controller : ViewRole.Mirror;
        }
        StartCaptureLocked(m.ProjectId);
        return v;
    }

    public OpResult ActivateView(string viewId)
    {
        lock (_gate)
        {
            if (ActiveAccountId is null) return OpResult.Fail("No account.");
            var ws = Workspace(ActiveAccountId);
            if (ws.Tabs.All(t => t.ViewId != viewId)) return OpResult.Fail("Unknown tab.");
            ws.ActiveViewId = viewId;
            SaveWorkspace(ws);
        }
        Changed();
        return OpResult.Success(viewId);
    }

    public OpResult ReorderTabs(List<string> viewIds)
    {
        lock (_gate)
        {
            if (ActiveAccountId is null) return OpResult.Fail("No account.");
            var ws = Workspace(ActiveAccountId);
            var map = ws.Tabs.ToDictionary(t => t.ViewId);
            var ordered = viewIds.Where(map.ContainsKey).Select(id => map[id]).ToList();
            ordered.AddRange(ws.Tabs.Where(t => !viewIds.Contains(t.ViewId)));
            ws.Tabs = ordered;
            SaveWorkspace(ws);
        }
        Changed();
        return OpResult.Success();
    }

    public OpResult UpdateViewLayout(string viewId, double? editorHeight, bool? changesOpen, double? changesWidth, string? focus)
    {
        lock (_gate)
        {
            var (ws, v) = FindView(viewId);
            if (v is null) return OpResult.Fail("Unknown view.");
            if (editorHeight is { } h) v.EditorHeight = Math.Clamp(h, 60, 2000);
            if (changesOpen is { } o) v.ChangesOpen = o;
            if (changesWidth is { } w) v.ChangesWidth = Math.Clamp(w, 200, 1400);
            if (focus is not null) v.Focus = focus;
            SaveWorkspace(ws!);
        }
        return OpResult.Success();
    }

    internal (AccountWorkspace? Ws, WorkspaceView? View) FindView(string viewId)
    {
        foreach (var ws in Workspaces.Values)
        {
            var v = ws.Tabs.FirstOrDefault(t => t.ViewId == viewId);
            if (v is not null) return (ws, v);
        }
        return (null, null);
    }

    public sealed record CloseQuery(bool NeedsChoice, int QueueCount, int MirrorCount, bool Active, bool IsMirror);

    public CloseQuery QueryClose(string viewId)
    {
        lock (_gate)
        {
            var (_, v) = FindView(viewId);
            if (v is null) return new(false, 0, 0, false, false);
            var run = RunFor(v.MissionId);
            var queue = Queue.Values.Count(q => q.MissionId == v.MissionId && QueueMachine.IsPending(q.State));
            var isMirror = run is not null && !run.Lease.IsController(viewId);
            var mirrors = run is null ? 0 : run.Lease.Views.Count - 1;
            var uncertain = Queue.Values.Any(q => q.MissionId == v.MissionId && q.State == QueueState.DeliveryUncertain);
            var active = queue > 0 || uncertain || (run is not null && (run.Busy || run.State == RunState.AwaitingInput || Queue.Values.Any(q => q.MissionId == v.MissionId && QueueMachine.IsInFlight(q.State))));
            return new(!isMirror && active, queue, mirrors, active, isMirror);
        }
    }

    public async Task<OpResult> CloseView(string viewId, string choice)
    {
        Run? stopRun = null;
        Run? retire = null;
        lock (_gate)
        {
            var (ws, v) = FindView(viewId);
            if (ws is null || v is null) return OpResult.Fail("Unknown tab.");
            var run = RunFor(v.MissionId);
            var wasController = ViewIsControllerLocked(v);
            var idx = ws.Tabs.IndexOf(v);
            ws.Tabs.Remove(v);
            if (run is null && wasController && ws.Tabs.FirstOrDefault(t => t.MissionId == v.MissionId) is { } heir) heir.Role = ViewRole.Controller;
            ws.ClosedStack.Add(Json.Clone(v));
            if (ws.ClosedStack.Count > 50) ws.ClosedStack.RemoveAt(0);
            if (ws.ActiveViewId == viewId)
                ws.ActiveViewId = ws.Tabs.Count == 0 ? null : ws.Tabs[Math.Clamp(idx - 1, 0, ws.Tabs.Count - 1)].ViewId;
            SaveWorkspace(ws);
            if (choice == "stop" && wasController && run is null) Hold(v.MissionId, HoldKinds.ManualPause);
            if (run is not null)
            {
                run.Lease.Detach(viewId);
                var stillViewed = run.Lease.Views.Count > 0;
                var hasWork = run.Busy || run.State == RunState.AwaitingInput
                    || Queue.Values.Any(q => q.MissionId == v.MissionId && (QueueMachine.IsPending(q.State) || QueueMachine.IsInFlight(q.State)));
                if (choice == "stop" && wasController) stopRun = run;
                else if (choice != "background" && !stillViewed && !hasWork) retire = run;
            }
        }
        if (stopRun is not null)
        {
            lock (_gate) Hold(stopRun.MissionId, HoldKinds.ManualPause);
            await StopRunAsync(stopRun, "Closed with Safely stop");
        }
        if (retire is not null)
        {
            retire.Retiring = true;
            await StopRunAsync(retire, "Idle tab closed");
        }
        Changed();
        return OpResult.Success();
    }

    public OpResult ReopenClosed()
    {
        string? missionId = null;
        lock (_gate)
        {
            if (ActiveAccountId is null) return OpResult.Fail("No account.");
            var ws = Workspace(ActiveAccountId);
            while (ws.ClosedStack.Count > 0)
            {
                var v = ws.ClosedStack[^1];
                ws.ClosedStack.RemoveAt(ws.ClosedStack.Count - 1);
                SaveWorkspace(ws);
                if (Missions.TryGetValue(v.MissionId, out var m) && m.Status != MissionStatus.Archived) { missionId = m.Id; break; }
            }
        }
        if (missionId is null) return OpResult.Fail("No closed tabs to reopen.");
        var already = Workspace(ActiveAccountId!).Tabs.Any(t => t.MissionId == missionId);
        return OpenMission(missionId, mirror: already, startIfStopped: true);
    }

    public OpResult Rename(string missionId, string title)
    {
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return OpResult.Fail("This session no longer exists.");
            title = title.Trim();
            if (title.Length == 0) return OpResult.Fail("Title cannot be empty.");
            m.Title = title.Length > 80 ? title[..80] : title;
            m.TitleManual = true;
            SaveMission(m);
            BumpPeers(m.ProjectId);
            if (RunFor(missionId) is { Worker: Terminal.IStructuredSession s })
                _ = s.RequestAsync("rename_session", new System.Text.Json.Nodes.JsonObject { ["title"] = m.Title, ["source"] = "host", ["session_id"] = m.ConversationId }, TimeSpan.FromSeconds(10));
            LogEvent("rename", m.AccountId, m.Id, null, new { length = m.Title.Length });
        }
        Changed();
        return OpResult.Success();
    }

    public const int NoteMaxLength = 280;

    public OpResult SetNote(string missionId, string? note)
    {
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return OpResult.Fail("This session no longer exists.");
            var text = string.Join(" ", (note ?? "").Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).Where(x => x.Length > 0));
            if (text.Length > NoteMaxLength) text = text[..NoteMaxLength];
            if (text == m.UserNote) return OpResult.Success();
            m.UserNote = text;
            SaveMission(m);
            LogEvent("note", m.AccountId, m.Id, null, new { length = text.Length });
        }
        Changed();
        return OpResult.Success();
    }

    public OpResult ReplaceApiKey(string accountId, string apiKey)
    {
        apiKey = (apiKey ?? "").Trim();
        lock (_gate)
        {
            if (!Accounts.TryGetValue(accountId, out var a)) return OpResult.Fail("This account no longer exists.");
            if ((a.Provider == ProviderId.Codex ? CodexKeyProblem(apiKey) : ApiKeyProblem(apiKey)) is { } error) return OpResult.Fail(error);
            if (a.Kind != AccountKind.ApiKey) return OpResult.Fail("Only API key accounts have a key.");
            a.ProtectedApiKey = Protector.ProtectSecret(apiKey);
            SaveAccount(a);
        }
        Changed();
        return OpResult.Success(message: "Key replaced. Sessions you start from now on use it.");
    }

    public OpResult RenameAccount(string accountId, string alias)
    {
        lock (_gate)
        {
            if (!Accounts.TryGetValue(accountId, out var a)) return OpResult.Fail("This account no longer exists.");
            alias = alias.Trim();
            if (alias.Length == 0) return OpResult.Fail("The name cannot be empty.");
            if (alias.Length > 40) alias = alias[..40];
            if (Accounts.Values.Any(o => o.Id != accountId && o.Alias.Equals(alias, StringComparison.OrdinalIgnoreCase))) return OpResult.Fail("Another account already has this name.");
            a.Alias = alias;
            SaveAccount(a);
        }
        Changed();
        return OpResult.Success(message: "Renamed to " + alias);
    }

    public OpResult SetPriority(string missionId, Priority p)
    {
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return OpResult.Fail("This session no longer exists.");
            m.Priority = p;
            SaveMission(m);
        }
        Changed();
        return OpResult.Success();
    }

    public OpResult SetPinned(string missionId, bool pinned)
    {
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return OpResult.Fail("This session no longer exists.");
            m.Pinned = pinned;
            SaveMission(m);
        }
        Changed();
        return OpResult.Success();
    }

    public OpResult SetAutoResume(string missionId, bool on)
    {
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return OpResult.Fail("This session no longer exists.");
            m.AutoResumeOnReset = on;
            SaveMission(m);
        }
        Changed();
        return OpResult.Success();
    }

    public OpResult ArchiveMission(string missionId)
    {
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return OpResult.Fail("This session no longer exists.");
            if (RunFor(missionId) is { Live: true }) return OpResult.Fail("Stop the session first.");
            m.Status = MissionStatus.Archived;
            SaveMission(m);
        }
        Changed();
        return OpResult.Success();
    }

    public Run? RunFor(string missionId) => Runs.Values.FirstOrDefault(r => r.MissionId == missionId && r.Live);
}
