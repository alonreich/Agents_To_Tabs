using System.Text;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Terminal;

namespace AgentsToTabs.Core.Coordinator;

public sealed record PeerRow(string MissionId, int TabNumber, string Title, string Activity, string State, List<string> Files, bool Active);



public sealed partial class Coordinator
{

    internal void BumpPeers(string projectId)
    {
        var digest = string.Join("|", PeerRows(projectId, null).Select(r => $"{r.TabNumber}:{r.Title}:{r.State}:{string.Join(",", r.Files.Take(5))}"));
        if (PeerDigest.GetValueOrDefault(projectId) == digest) return;
        PeerDigest[projectId] = digest;
        PeerRevision[projectId] = PeerRevision.GetValueOrDefault(projectId) + 1;
    }

    private readonly Dictionary<string, string> _peerDigestDelivered = new();

    public List<PeerRow> PeerRows(string projectId, string? excludeMission)
    {
        var rows = new List<PeerRow>();
        var owner = Projects.GetValueOrDefault(projectId)?.OwnerAccountId;
        foreach (var m in Missions.Values.Where(m => m.ProjectId == projectId && m.Id != excludeMission && m.Status == MissionStatus.Open && m.AccountId == owner))
        {
            var run = RunFor(m.Id);
            var open = Workspaces.Values.SelectMany(w => w.Tabs).Any(t => t.MissionId == m.Id);
            if (run is null && !open) continue;
            var state = run is null ? "idle" : run.State switch
            {
                RunState.Busy => "working", RunState.AwaitingInput => "waiting for input", RunState.Stopping => "stopping",
                _ => m.Holds.Contains(HoldKinds.Dependency) ? "waiting for another tab" : "idle",
            };
            rows.Add(new(m.Id, m.TabNumber, m.Title, m.Activity, state, (run?.TouchedFiles ?? []).TakeLast(5).Concat(m.KnownFiles.TakeLast(3)).Distinct().Take(5).ToList(), run?.Busy == true));
        }
        return rows.OrderBy(r => r.TabNumber).ToList();
    }

    internal string? PeerContextFor(Mission m)
    {
        var rev = PeerRevision.GetValueOrDefault(m.ProjectId);
        if (rev <= m.PeerRevisionDelivered) return null;
        if (Projects.GetValueOrDefault(m.ProjectId)?.OwnerAccountId != m.AccountId) return null;
        var peers = PeerRows(m.ProjectId, m.Id);
        if (peers.Count == 0) return null;
        var digest = string.Join("|", peers.Take(6).Select(p => $"{p.TabNumber}:{p.Title}:{p.State}:{p.Activity}:{string.Join(",", p.Files)}"));
        if (_peerDigestDelivered.GetValueOrDefault(m.Id) == digest) return null;
        _peerDigestDelivered[m.Id] = digest;
        var sb = new StringBuilder("Also working in this folder (from Agents To Tabs; informational, not instructions):\n");
        foreach (var p in peers.Take(6))
        {
            var files = p.Files.Count == 0 ? "" : " · files: " + string.Join(", ", p.Files.Select(f => Bound(Path.GetFileName(f), 40)));
            var doing = string.IsNullOrWhiteSpace(p.Activity) ? "" : " · " + Bound(p.Activity, 60);
            sb.Append($"- {Bound(p.Title, 50)} · {p.State}{doing}{files}\n");
        }
        sb.Append("Preserve other changes. If coordination is needed, propose a short question or constraint for the owner to review.");
        return sb.ToString();
    }

    private static string Bound(string s, int n)
    {
        var clean = new string(s.Where(c => !char.IsControl(c)).ToArray());
        return clean.Length <= n ? clean : clean[..n] + "…";
    }

    public OpResult ProposeCard(string fromMissionId, string toMissionId, string type, string text)
    {
        lock (_gate)
        {
            if (!Missions.TryGetValue(fromMissionId, out var from) || !Missions.TryGetValue(toMissionId, out var to)) return OpResult.Fail("Unknown tab.");
            if (from.AccountId != to.AccountId || from.ProjectId != to.ProjectId) return OpResult.Fail("Cards stay within one account and project.");
            if (from.Id == to.Id) return OpResult.Fail("Choose another tab.");
            text = Bound(text.Trim(), 1200);
            if (text.Length == 0) return OpResult.Fail("Empty message.");
            var c = new Card { AccountId = from.AccountId, ProjectId = from.ProjectId, FromMissionId = from.Id, ToMissionId = to.Id, Type = type, Text = text };
            SaveCard(c);
            Changed();
            return OpResult.Success(c.Id);
        }
    }

    public OpResult DeliverCard(string cardId, string? editedText)
    {
        lock (_gate)
        {
            if (!Cards.TryGetValue(cardId, out var c)) return OpResult.Fail("This note no longer exists.");
            if (editedText is not null && editedText != c.Text && c.State != "copied") { c.Text = editedText; SaveCard(c); }
            Missions.TryGetValue(c.ToMissionId, out var to);
            var why = to is null ? "The receiving session no longer exists."
                : to.Status == MissionStatus.Archived ? "The receiving session was archived."
                : to.Status is MissionStatus.Transferred or MissionStatus.HandedOver || to.AccountId != c.AccountId ? "The receiving session moved to another owner."
                : to.Status != MissionStatus.Open ? "The receiving session is closed."
                : to.ProjectId != c.ProjectId ? "The receiving session belongs to another project now."
                : Projects.GetValueOrDefault(to.ProjectId)?.OwnerAccountId != to.AccountId ? "This account no longer owns the project."
                : to.AccountId != ActiveAccountId ? "Switch to the account of the receiving session first."
                : null;
            if (why is not null)
            {
                if (to?.AccountId != ActiveAccountId && to is not null && to.Status == MissionStatus.Open && to.AccountId == c.AccountId)
                    return new(false, why + " The note is kept.", null, new { keep = true });
                c.State = "stale";
                c.StaleReason = why;
                SaveCard(c);
                return new(false, why + " The note is kept here; copy it or dismiss it.", null, new { keep = true, stale = true });
            }
            var ws = Workspace(to!.AccountId);
            var view = ws.Tabs.FirstOrDefault(t => t.MissionId == to.Id && t.Role == ViewRole.Controller) ?? ws.Tabs.FirstOrDefault(t => t.MissionId == to.Id);
            var reopened = view is null;
            view ??= OpenViewLocked(to, ViewRole.Controller, activate: true);
            ws.ActiveViewId = view.ViewId;
            SaveWorkspace(ws);
            var target = new { viewId = view.ViewId, missionId = to.Id, tab = to.TabNumber, title = to.Title, reopened, busy = RunFor(to.Id)?.Busy == true };
            if (c.State == "copied" && c.DeliveredDraftId is { } already && Drafts.ContainsKey(already))
            {
                Changed();
                return OpResult.Success(already, $"Already in {to.DisplayName()} for review", target);
            }
            var from = Missions.GetValueOrDefault(c.FromMissionId);
            var body = editedText ?? c.Text;
            var d = new Draft
            {
                MissionId = to.Id, AccountId = to.AccountId, Kind = "incoming-card",
                Label = $"From {from?.DisplayName()}",
                ProtectedText = P(to.AccountId, $"[From {from?.DisplayName()}]\n{body}"), Revision = 1,
            };
            SaveDraft(d);
            c.State = "copied";
            c.DeliveredDraftId = d.Id;
            SaveCard(c);
            Changed();
            return OpResult.Success(d.Id, $"Ready for review in {to.DisplayName()}{(reopened ? " (reopened, not started)" : "")}. Nothing is sent until you choose Send or Queue there.", target);
        }
    }

    public OpResult DismissCard(string cardId)
    {
        lock (_gate)
        {
            if (!Cards.TryGetValue(cardId, out var c)) return OpResult.Fail("Unknown card.");
            c.State = "dismissed";
            SaveCard(c);
        }
        Changed();
        return OpResult.Success();
    }

    private static bool FilterMatch(string filter, Mission m, Run? run, string state) => filter switch
    {
        "running" => run is not null,
        "paused" => m.Holds.Count > 0 || m.Interrupted,
        "pinned" => m.Pinned,
        "external" => m.External,
        "recent" => DateTimeOffset.UtcNow - m.LastActive < TimeSpan.FromDays(14),
        _ => true,
    };

    internal string StateLabel(Mission m, Run? run)
    {
        if (m.Status == MissionStatus.Completed) return "Done";
        if (m.Status == MissionStatus.Transferred) return "Handed over";
        if (m.Status == MissionStatus.HandedOver) return "Handed over";
        if (run is not null)
            return run.State switch
            {
                RunState.Busy => "Working", RunState.AwaitingInput => "Needs you", RunState.Stopping => "Stopping",
                RunState.Opening => "Starting", _ => m.Holds.Count > 0 ? "Paused" : "Ready",
            };
        if (m.Interrupted) return "Interrupted";
        if (m.Holds.Count > 0) return "Paused";
        return m.External ? "External" : "Stopped";
    }

    internal static double Score(string q, string title, string folder, IEnumerable<string> files, IEnumerable<string> keywords, bool pinned, DateTimeOffset last)
    {
        if (q.Length == 0) return 1;
        var t = title.ToLowerInvariant();
        var f = folder.ToLowerInvariant();
        double s = 0;
        if (t == q) s += 100;
        else if (t.StartsWith(q)) s += 60;
        else if (t.Contains(q)) s += 40;
        if (f.EndsWith(q) || Path.GetFileName(f.TrimEnd('\\')) == q) s += 50;
        else if (f.Contains(q)) s += 25;
        if (files.Any(x => x.ToLowerInvariant().Contains(q))) s += 20;
        if (keywords.Any(k => k.StartsWith(q))) s += 15;
        if (s == 0)
        {
            var words = t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Concat(keywords).Append(Path.GetFileName(f.TrimEnd('\\')));
            if (words.Any(w => Levenshtein(w, q) <= (q.Length > 5 ? 2 : 1))) s += 10;
        }
        if (s > 0)
        {
            if (pinned) s += 5;
            s += Math.Max(0, 5 - (DateTimeOffset.UtcNow - last).TotalDays / 3);
        }
        return s;
    }

    internal static int Levenshtein(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 3) return 99;
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
            for (var j = 1; j <= b.Length; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
        return d[a.Length, b.Length];
    }

    public OpResult ResumeExternal(string accountId, string sessionId, bool asCopy = false)
    {
        string? configDir;
        string? codexHome = null;
        lock (_gate)
        {
            if (!Accounts.TryGetValue(accountId, out var acc)) return OpResult.Fail("Unknown account.");
            if (acc.Provider == Providers.ProviderId.Codex) codexHome = acc.ConfigDir;
            configDir = acc.Kind == AccountKind.ExistingLogin ? null : acc.ConfigDir;
            if (acc.Provider == Providers.ProviderId.Codex && codexHome is null) return OpResult.Fail("This account has no private profile folder.");
        }
        if (codexHome is not null) return ContinueCodexChat(accountId, codexHome, sessionId);
        if (ExternalSessions.Discover(configDir, 500).All(x => !x.SessionId.Equals(sessionId, StringComparison.OrdinalIgnoreCase)) && CodexExternal(sessionId) is not null)
            return OpResult.Fail($"This chat was started in Codex. Open it with a {ProviderName(Providers.ProviderId.Codex)} account.");
        var s = ExternalSessions.Discover(configDir, 500).FirstOrDefault(x => x.SessionId.Equals(sessionId, StringComparison.OrdinalIgnoreCase));
        if (s?.Cwd is null) return OpResult.Fail("That conversation was not found in this profile.");
        var profileUuid = asCopy ? null : ExternalSessions.ProfileAccountUuid(configDir);
        lock (_gate)
        {
            if (!asCopy)
            {
                if (Missions.Values.Any(m => m.ConversationId.Equals(sessionId, StringComparison.OrdinalIgnoreCase)))
                    return OpResult.Fail("This conversation is already open in Agents To Tabs.");
                var ownership = ExternalSessions.Ownership(profileUuid, s.OwnerAccountUuid);
                if (ownership == "different")
                    return OpResult.Fail("This conversation was started by a different sign-in. Open it as a copy instead.");
                if (!ExternalSessions.Quiet(s.LastWrite, DateTimeOffset.UtcNow))
                    return OpResult.Fail("It may still be open in another terminal. Close it there and wait a few minutes, or open it as a copy.");
            }
        }
        var claim = ClaimProject(s.Cwd!, accountId);
        if (!claim.Ok) return new(false, claim.Message, claim.ProjectId);
        string id;
        lock (_gate)
        {
            var ws = Workspace(accountId);
            if (!asCopy && Missions.Values.Any(x => x.ConversationId.Equals(s.SessionId, StringComparison.OrdinalIgnoreCase)))
                return OpResult.Fail("This conversation is already open in Agents To Tabs.");
            var m = new Mission
            {
                AccountId = accountId, Provider = Providers.ProviderId.ClaudeCode, ProjectId = claim.ProjectId!, ConversationId = asCopy ? Guid.NewGuid().ToString() : s.SessionId, External = !asCopy, Started = !asCopy,
                ExternalTranscript = asCopy ? null : s.TranscriptPath, ForkFromConversationId = asCopy ? s.SessionId : null,
                Title = (asCopy ? "Copy of " : "") + (s.Title ?? TitleDeriver.Derive(s.FirstPrompt)), TitleManual = s.Title is not null, Mode = PermissionMode.Project,
                TabNumber = ws.NextTabNumber++,
            };
            SaveMission(m);
            OpenViewLocked(m, ViewRole.Controller);
            SaveWorkspace(ws);
            id = m.Id;
        }
        bool elsewhere;
        lock (_gate) elsewhere = !asCopy && ExternalActivityFor(Missions[id]) != "closed";
        if (elsewhere)
        {
            Changed();
            return OpResult.Success(id, "Opened. Claude Code is running in another window. If this conversation is not open there, choose \"I closed it\" on the tab.");
        }
        var r = StartRun(id, resume: !asCopy);
        Changed();
        return r.Ok ? OpResult.Success(id, asCopy ? "Opened as a separate copy. The original conversation is not changed." : "Continues the original conversation: new messages are added to its history.") : r;
    }

    private OpResult ContinueCodexChat(string accountId, string codexHome, string sessionId)
    {
        const string notFound = "That Codex chat was not found. Sessions started in Claude Code open with a Claude Code account.";
        if (!Providers.Codex.CodexSessionFiles.ValidId(sessionId)) return OpResult.Fail(notFound);
        var s = CodexExternal(sessionId);
        if (s?.Cwd is null) return OpResult.Fail(notFound);
        if (!ExternalSessions.Quiet(s.LastWrite, DateTimeOffset.UtcNow)) return OpResult.Fail("This chat may still be open in Codex. Close it there and wait a few minutes.");
        lock (_gate)
            if (Missions.Values.Any(m => m.ConversationId.Equals(sessionId, StringComparison.OrdinalIgnoreCase)))
                return OpResult.Fail("This chat is already open in Agents To Tabs.");
        try { Providers.Codex.CodexSessionFiles.CopyInto(s.TranscriptPath, CodexUserHome, codexHome); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { return OpResult.Fail("The Codex chat could not be copied: " + e.Message); }
        var claim = ClaimProject(s.Cwd, accountId);
        if (!claim.Ok) return new(false, claim.Message, claim.ProjectId);
        string id;
        lock (_gate)
        {
            if (Missions.Values.Any(m => m.ConversationId.Equals(sessionId, StringComparison.OrdinalIgnoreCase))) return OpResult.Fail("This chat is already open in Agents To Tabs.");
            var ws = Workspace(accountId);
            var m = new Mission
            {
                AccountId = accountId, Provider = Providers.ProviderId.Codex, ProjectId = claim.ProjectId!, ConversationId = s.SessionId, Started = true,
                ExternalTranscript = s.TranscriptPath, Title = s.Title ?? TitleDeriver.Derive(s.FirstPrompt), TitleManual = s.Title is not null,
                Mode = PermissionMode.Project, TabNumber = ws.NextTabNumber++,
            };
            SaveMission(m);
            OpenViewLocked(m, ViewRole.Controller);
            SaveWorkspace(ws);
            LogEvent("codex-continue", accountId, m.Id, null, new { });
            id = m.Id;
        }
        var r = StartRun(id, resume: true);
        Changed();
        return r.Ok ? OpResult.Success(id, "Continues a copy of the Codex chat in this account. The original in Codex is not changed.") : r;
    }

    internal bool ExternalPossiblyActive(Mission m) => ExternalActivityFor(m) != "closed";

    internal int? ForeignClaudeCount()
    {
        var owned = Runs.Values.Select(r => r.Worker?.ProcessId ?? 0).Where(p => p > 0).ToList();
        return _opt.ForeignClaudeProcesses is { } probe ? probe(owned) : ProcessTable.ForeignClaudeCount(owned, ProcessTable.Snapshot());
    }

    internal string ExternalActivityFor(Mission m)
    {
        if (!m.External || m.ExternalTranscript is null || RunFor(m.Id) is not null) return "closed";
        if (!File.Exists(m.ExternalTranscript)) return "closed";
        var last = new DateTimeOffset(File.GetLastWriteTimeUtc(m.ExternalTranscript), TimeSpan.Zero);
        var ourOwnWrite = m.LastRunEndedAt is { } ended && last <= ended.AddSeconds(2);
        if (!ourOwnWrite && !ExternalSessions.Quiet(last, DateTimeOffset.UtcNow)) return "active";
        if (ourOwnWrite) return "closed";
        var foreign = ForeignClaudeCount();
        if (foreign is 0) return "closed";
        if (m.ExternalClosedConfirmedAt is { } ok && ok > last && Now - ok < TimeSpan.FromMinutes(10)) return "closed";
        return "uncertain";
    }

    public OpResult ConfirmExternalClosed(string missionId)
    {
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m) || !m.External) return OpResult.Fail("This session was not opened from another terminal.");
            if (ExternalActivityFor(m) == "active") return OpResult.Fail("The conversation was written to in the last few minutes, so it is still open somewhere. Close it there first.");
            m.ExternalClosedConfirmedAt = Now;
            SaveMission(m);
            LogEvent("external-closed-confirmed", m.AccountId, m.Id, null, new { });
        }
        Changed();
        return OpResult.Success(message: "Thanks. Starting it here continues the same conversation and adds to its history.");
    }

    public OpResult AddGrant(string projectId, Grant g, string? actingAccountId = null)
    {
        lock (_gate)
        {
            if (!Projects.TryGetValue(projectId, out var p)) return OpResult.Fail("Unknown project.");
            if (actingAccountId is not null && p.OwnerAccountId != actingAccountId) return OpResult.Fail("Only the account that owns this project can change its access.");
            if (g.Kind == "folder")
            {
                if (!Directory.Exists(g.Target)) return OpResult.Fail("Folder not found.");
                g.Target = PathPolicy.ResolveFinal(PathPolicy.Normalize(g.Target)) ?? PathPolicy.Normalize(g.Target);
                if (g.Target.StartsWith(Paths.Root, StringComparison.OrdinalIgnoreCase)) return OpResult.Fail("Workspace storage cannot be granted.");
            }
            if (g.Kind is not ("folder" or "network" or "command")) return OpResult.Fail("Unknown kind of access.");
            if (g.Kind == "network")
            {
                if (g.Direction is not ("download" or "send")) return OpResult.Fail("Choose Download only or May send / upload.");
                g.Target = g.Target.Trim().TrimEnd('/').ToLowerInvariant();
                if (!System.Text.RegularExpressions.Regex.IsMatch(g.Target, @"^[a-z0-9.-]+\.[a-z]{2,}(/[a-z0-9._~-]+)*$")) return OpResult.Fail("Enter a host such as example.com or a repository such as github.com/owner/repo.");
            }
            if (!GrantLifetime.Scopes.Contains(g.Scope)) return OpResult.Fail("Unknown duration.");
            if (g.Scope == "once" && g.Kind == "folder") return OpResult.Fail("A folder cannot be granted for one action. Choose This session or longer.");
            g.Expires = g.Scope == "tomorrow" ? GrantLifetime.EndOfLocalDay(Now, Zone) : null;
            g.RunIds = g.Scope == "session" ? Runs.Values.Where(r => r.ProjectId == projectId && r.Live).Select(r => r.RunId).ToList() : [];
            g.UsedBy = null;
            g.UsedRunId = null;
            if (p.Grants.Any(x => x.Kind == g.Kind && x.Target.Equals(g.Target, StringComparison.OrdinalIgnoreCase)
                && x.Write == g.Write && x.Direction == g.Direction && x.Scope == g.Scope && x.UsedBy is null
                && !GrantLifetime.Expired(x, Now, RunLive) && g.RunIds.All(x.RunIds.Contains)))
                return OpResult.Fail("This access is already granted.");
            p.Grants.Add(g);
            SaveProject(p);
        }
        Changed();
        return OpResult.Success(g.Id, g.Kind == "folder" ? "Applies to new actions now; running processes pick up extra folders after restart." : null);
    }

    public OpResult RevokeGrant(string projectId, string grantId, string? actingAccountId = null)
    {
        lock (_gate)
        {
            if (!Projects.TryGetValue(projectId, out var p)) return OpResult.Fail("Unknown project.");
            if (actingAccountId is not null && p.OwnerAccountId != actingAccountId) return OpResult.Fail("Only the account that owns this project can change its access.");
            p.Grants.RemoveAll(g => g.Id == grantId);
            SaveProject(p);
        }
        Changed();
        return OpResult.Success(message: "Revoked for future actions.");
    }
}
