using System.Text.Json;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Providers;
using AgentsToTabs.Core.Providers.Codex;
using AgentsToTabs.Core.Storage;

namespace AgentsToTabs.Core.Coordinator;

public sealed record FinderResult(
    string Kind, string Id, string Title, string Folder, string FullPath, string State, DateTimeOffset LastActive, bool Pinned,
    int Queued, string? Preview, double Score, int? TabNumber, string? OpenViewId,
    string AccountId, string AccountAlias, string AccountColor, string? AccountEmail, bool CanResume, string? Note, string? UserNote = null, string Provider = "ClaudeCode");

public sealed partial class Coordinator
{
    private readonly Dictionary<string, (DateTimeOffset At, List<ExternalSession> Sessions)> _externalCache = new();

    private List<ExternalSession> DiscoverCached(string? configDir)
    {
        var key = configDir ?? "";
        lock (_gate)
            if (_externalCache.TryGetValue(key, out var c) && DateTimeOffset.UtcNow - c.At < TimeSpan.FromSeconds(15)) return c.Sessions;
        var list = ExternalSessions.Discover(configDir, 500);
        lock (_gate) _externalCache[key] = (DateTimeOffset.UtcNow, list);
        return list;
    }

    internal string CodexUserHome => _opt.CodexUserHome ?? CodexSessionFiles.DefaultHome();

    private List<ExternalSession> DiscoverCodexCached()
    {
        var key = "codex:" + CodexUserHome;
        lock (_gate)
            if (_externalCache.TryGetValue(key, out var c) && DateTimeOffset.UtcNow - c.At < TimeSpan.FromSeconds(15)) return c.Sessions;
        var list = CodexSessionFiles.Discover(CodexUserHome, 500);
        lock (_gate) _externalCache[key] = (DateTimeOffset.UtcNow, list);
        return list;
    }

    private ExternalSession? CodexExternal(string id) =>
        DiscoverCodexCached().FirstOrDefault(x => string.Equals(x.SessionId, id, StringComparison.OrdinalIgnoreCase));

    public List<FinderResult> Search(string? activeAccountId, string query, string filter, out int unverifiedExternal)
    {
        unverifiedExternal = 0;
        var results = new List<FinderResult>();
        var q = (query ?? "").Trim().ToLowerInvariant();
        HashSet<string> hidden;
        HashSet<string> known = [];
        List<(string Id, string Alias, string Color, string? Email, string? ConfigDir)> profiles = [];
        (string Id, string Alias, string Color, string? Email)? codexAccount = null;
        lock (_gate)
        {
            hidden = Settings.HiddenSessionIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
            var labels = TabLabels.Compute(Projects.Values.Select(p => p.Path).Distinct().ToList());
            var archivedOnly = filter == "archived";
            foreach (var m in Missions.Values.Where(m => archivedOnly
                         ? m.Status == MissionStatus.Archived
                         : m.Status != MissionStatus.Archived && !hidden.Contains(m.ConversationId)))
            {
                if (!Accounts.TryGetValue(m.AccountId, out var acc)) continue;
                var p = Projects[m.ProjectId];
                var run = RunFor(m.Id);
                var state = StateLabel(m, run);
                if (!archivedOnly && !FilterMatch(filter, m, run, state)) continue;
                var label = labels.GetValueOrDefault(p.Path) ?? p.Path;
                var score = Score(q, m.UserNote.Length > 0 ? m.Title + " " + m.UserNote : m.Title, label, m.KnownFiles, m.PromptKeywords, m.Pinned, m.LastActive);
                if (q.Length > 0 && score <= 0) continue;
                var view = Workspace(m.AccountId).Tabs.FirstOrDefault(t => t.MissionId == m.Id);
                var queued = Queue.Values.Count(x => x.MissionId == m.Id && QueueMachine.IsPending(x.State));
                results.Add(new("mission", m.Id, m.Title, label, p.Path, state, m.LastActive, m.Pinned, queued,
                    m.Activity.Length > 0 ? m.Activity : null, score, m.TabNumber, view?.ViewId,
                    acc.Id, acc.Alias, acc.Color, acc.Email, true, null, m.UserNote.Length > 0 ? m.UserNote : null, m.Provider.ToString()));
            }
            if (Settings.ExternalDiscovery && filter is "all" or "external" or "recent")
            {
                known = Missions.Values.Select(m => m.ConversationId).ToHashSet(StringComparer.OrdinalIgnoreCase);
                codexAccount = Accounts.Values.Where(a => a.Provider == ProviderId.Codex).OrderBy(a => a.Id == activeAccountId ? 0 : 1)
                    .Select(a => ((string, string, string, string?)?)(a.Id, a.Alias, a.Color, a.Email)).FirstOrDefault();
                profiles = Accounts.Values.Where(a => a.Provider == ProviderId.ClaudeCode).OrderBy(a => a.Id == activeAccountId ? 0 : 1)
                    .GroupBy(a => a.Kind == AccountKind.ExistingLogin ? "" : a.ConfigDir ?? "").Select(g => g.First())
                    .Select(acc => (acc.Id, acc.Alias, acc.Color, acc.Email, ConfigDir: acc.Kind == AccountKind.ExistingLogin ? null : acc.ConfigDir)).ToList();
            }
        }
        foreach (var acc in profiles)
        {
            var profileUuid = ExternalSessions.ProfileAccountUuid(acc.ConfigDir);
            foreach (var s in DiscoverCached(acc.ConfigDir))
            {
                if (s.Cwd is null || known.Contains(s.SessionId) || hidden.Contains(s.SessionId)) continue;
                var ownership = ExternalSessions.Ownership(profileUuid, s.OwnerAccountUuid);
                var mismatch = ownership != "verified";
                var quiet = ExternalSessions.Quiet(s.LastWrite, DateTimeOffset.UtcNow);
                if (mismatch) unverifiedExternal++;
                var title = s.Title ?? TitleDeriver.Derive(s.FirstPrompt);
                var score = Score(q, title, s.Cwd, [], TitleDeriver.Keywords(s.FirstPrompt ?? ""), false, s.LastWrite);
                if (q.Length > 0 && score <= 0) continue;
                var note = ownership == "different" ? "Started by a different sign-in · can only be opened as a copy"
                    : !quiet ? "May be open in another terminal · can only be opened as a copy" : null;
                results.Add(new("external", s.SessionId, title, TabLabels.Compute([s.Cwd]).Values.First(), s.Cwd,
                    "Started outside", s.LastWrite, false, 0, s.FirstPrompt is null ? null : Bound(s.FirstPrompt, 160), score, null, null,
                    acc.Id, acc.Alias, acc.Color, acc.Email, ownership != "different" && quiet, note));
            }
        }
        if (codexAccount is { } cx)
            foreach (var s in DiscoverCodexCached())
            {
                if (s.Cwd is null || known.Contains(s.SessionId) || hidden.Contains(s.SessionId)) continue;
                var quiet = ExternalSessions.Quiet(s.LastWrite, DateTimeOffset.UtcNow);
                var title = s.Title ?? TitleDeriver.Derive(s.FirstPrompt);
                var score = Score(q, title, s.Cwd, [], TitleDeriver.Keywords(s.FirstPrompt ?? ""), false, s.LastWrite);
                if (q.Length > 0 && score <= 0) continue;
                results.Add(new("external", s.SessionId, title, TabLabels.Compute([s.Cwd]).Values.First(), s.Cwd,
                    "Started in Codex", s.LastWrite, false, 0, s.FirstPrompt is null ? null : Bound(s.FirstPrompt, 160), score, null, null,
                    cx.Id, cx.Alias, cx.Color, cx.Email, quiet,
                    quiet ? "Codex chat · continues as a copy in this account" : "May be open in Codex · wait a few minutes, then continue it here", null, "Codex"));
            }
        return results
            .OrderByDescending(r => q.Length == 0 ? r.LastActive.ToUnixTimeSeconds() : r.Score)
            .ThenByDescending(r => r.LastActive)
            .Take(1000).ToList();
    }

    public const int SummaryBytes = 256 * 1024;

    public string? SessionSummary(string kind, string id)
    {
        string? path = null;
        lock (_gate)
        {
            if (kind == "mission")
            {
                if (Missions.TryGetValue(id, out var m) && Accounts.TryGetValue(m.AccountId, out var acc)) path = TranscriptFor(m, acc);
            }
            else if (kind == "external")
                path = _externalCache.Values.SelectMany(c => c.Sessions).FirstOrDefault(x => string.Equals(x.SessionId, id, StringComparison.OrdinalIgnoreCase))?.TranscriptPath;
        }
        return path is null ? null : SummaryFrom(ReadHistory(path, SummaryBytes));
    }

    internal static string? SummaryFrom(IEnumerable<string> history)
    {
        string? lastAssistant = null, lastUser = null;
        foreach (var line in history)
        {
            try
            {
                using var doc = JsonDocument.Parse(line);
                var r = doc.RootElement;
                var type = r.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
                if (type is not ("user" or "assistant") || !r.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object || !msg.TryGetProperty("content", out var content)) continue;
                var text = content.ValueKind == JsonValueKind.String ? content.GetString()
                    : content.ValueKind == JsonValueKind.Array ? string.Join("\n", content.EnumerateArray()
                        .Where(b => b.ValueKind == JsonValueKind.Object && b.TryGetProperty("type", out var bt) && bt.GetString() == "text" && b.TryGetProperty("text", out var tx) && tx.ValueKind == JsonValueKind.String)
                        .Select(b => b.GetProperty("text").GetString())) : null;
                if (string.IsNullOrWhiteSpace(text)) continue;
                if (type == "assistant") lastAssistant = text; else if (!text.TrimStart().StartsWith('<')) lastUser = text;
            }
            catch (JsonException) { }
        }
        var source = lastAssistant ?? lastUser;
        if (source is null) return null;
        var lines = source.Split('\n').Select(x => x.Trim().TrimStart('#', '>', '-', '*', ' ').Replace("**", "").Replace("`", "").Trim()).Where(x => x.Length > 0).ToList();
        if (lines.Count == 0) return null;
        var joined = string.Join("\n", lines.TakeLast(3).Select(x => Bound(x, 160)));
        return joined.Length <= 300 ? joined : joined[..300] + "…";
    }

    public TimeSpan SessionUndoWindow { get; set; } = TimeSpan.FromSeconds(60);

    public OpResult DeleteSession(string kind, string id)
    {
        PendingSessionDelete pending;
        lock (_gate)
        {
            if (kind == "mission")
            {
                if (!Missions.TryGetValue(id, out var m)) return OpResult.Fail("This session no longer exists.");
                if (RunFor(id) is { Live: true }) return OpResult.Fail("Stop the session first.");
                if (Db.All<PendingSessionDelete>("session-delete").Any(x => x.MissionId == id)) return OpResult.Fail("This session is already being deleted.");
                var acc = Accounts.GetValueOrDefault(m.AccountId);
                if (m.Provider == ProviderId.Codex)
                    pending = new PendingSessionDelete
                    {
                        Kind = "mission", MissionId = id, SessionId = m.ConversationId, AccountId = m.AccountId, PreviousStatus = m.Status, Provider = ProviderId.Codex,
                        ConfigDir = acc?.ConfigDir, ExtraDirs = m.ExternalTranscript is null ? [] : [CodexUserHome],
                    };
                else
                {
                    var transcript = acc is null ? null : TranscriptFor(m, acc);
                    pending = new PendingSessionDelete
                    {
                        Kind = "mission", MissionId = id, SessionId = m.ConversationId, AccountId = m.AccountId, PreviousStatus = m.Status,
                        ConfigDir = ClaudeSessionFiles.ConfigDirOfTranscript(transcript) ?? acc?.ConfigDir ?? ExternalSessions.DefaultConfigDir(),
                    };
                }
                m.Status = MissionStatus.Archived;
                SaveMission(m);
                var ws = Workspace(m.AccountId);
                ws.Tabs.RemoveAll(t => t.MissionId == id);
                ws.ClosedStack.RemoveAll(t => t.MissionId == id);
                if (ws.ActiveViewId is not null && ws.Tabs.All(t => t.ViewId != ws.ActiveViewId)) ws.ActiveViewId = ws.Tabs.FirstOrDefault()?.ViewId;
                SaveWorkspace(ws);
            }
            else
            {
                var codexKey = "codex:" + CodexUserHome;
                var found = _externalCache.SelectMany(c => c.Value.Sessions.Select(x => (Codex: c.Key == codexKey, Session: x)))
                    .FirstOrDefault(x => string.Equals(x.Session.SessionId, id, StringComparison.OrdinalIgnoreCase));
                if (found.Session is not { } s) return OpResult.Fail("This session was not found. Open Sessions again.");
                if (!ExternalSessions.Quiet(s.LastWrite, DateTimeOffset.UtcNow))
                    return OpResult.Fail(found.Codex ? "This chat may be open in Codex. Close it there first." : "This session may be open in another terminal. Close it there first.");
                pending = found.Codex
                    ? new PendingSessionDelete { Kind = "external", SessionId = s.SessionId, ConfigDir = CodexUserHome, Provider = ProviderId.Codex }
                    : new PendingSessionDelete { Kind = "external", SessionId = s.SessionId, ConfigDir = ClaudeSessionFiles.ConfigDirOfTranscript(s.TranscriptPath) };
            }
            var sid = pending.SessionId;
            SetSettingsLocked(s => { if (!s.HiddenSessionIds.Contains(sid)) s.HiddenSessionIds.Add(sid); });
            pending.Due = Now + SessionUndoWindow;
            Db.Put("session-delete", pending.Id, pending.AccountId, pending);
            _externalCache.Clear();
        }
        var token = pending.Id;
        _ = Task.Delay(SessionUndoWindow).ContinueWith(_ => { try { CommitSessionDelete(token); } catch { } }, TaskScheduler.Default);
        Changed();
        return OpResult.Success(token, "Session deleted.");
    }

    public OpResult UndoSessionDelete(string token)
    {
        lock (_gate)
        {
            var p = Db.Get<PendingSessionDelete>("session-delete", token);
            if (p is null) return OpResult.Fail("Too late to undo. The session is already deleted.");
            Db.Delete("session-delete", token);
            SetSettingsLocked(s => s.HiddenSessionIds.RemoveAll(x => string.Equals(x, p.SessionId, StringComparison.OrdinalIgnoreCase)));
            if (p.MissionId is { } mid && Missions.TryGetValue(mid, out var m))
            {
                m.Status = p.PreviousStatus == MissionStatus.Archived ? MissionStatus.Open : p.PreviousStatus;
                SaveMission(m);
            }
            _externalCache.Clear();
        }
        Changed();
        return OpResult.Success(message: "Session restored.");
    }

    private void SetSettingsLocked(Action<AppSettings> change)
    {
        var copy = Json.Clone(Settings);
        change(copy);
        Settings = copy;
        Db.Put("settings", "app", null, copy);
    }

    public int CommitPendingSessionDeletes(bool all)
    {
        List<string> due;
        lock (_gate) due = Db.All<PendingSessionDelete>("session-delete").Where(p => all || p.Due <= Now).Select(p => p.Id).ToList();
        foreach (var id in due) CommitSessionDelete(id);
        return due.Count;
    }

    internal void CommitSessionDelete(string token)
    {
        PendingSessionDelete? p;
        var drafts = new List<string>();
        lock (_gate)
        {
            p = Db.Get<PendingSessionDelete>("session-delete", token);
            if (p is null) return;
            Db.Delete("session-delete", token);
            if (p.MissionId is { } mid && Missions.TryGetValue(mid, out var m))
            {
                foreach (var q in Queue.Values.Where(q => q.MissionId == mid).ToList()) { Queue.Remove(q.Id); Db.Delete("queue", q.Id); }
                foreach (var d in Drafts.Values.Where(d => d.MissionId == mid).ToList()) { Drafts.Remove(d.Id); Db.Delete("draft", d.Id); drafts.Add(d.Id); }
                foreach (var c in Cards.Values.Where(c => c.FromMissionId == mid || c.ToMissionId == mid).ToList()) { Cards.Remove(c.Id); Db.Delete("card", c.Id); }
                foreach (var cp in Db.All<Checkpoint>("checkpoint", m.AccountId).Where(c => c.MissionId == mid)) Db.Delete("checkpoint", cp.Id);
                foreach (var other in Missions.Values.Where(x => x.DependsOn.Any(d => d.OnMissionId == mid)).ToList())
                {
                    other.DependsOn.RemoveAll(d => d.OnMissionId == mid);
                    SaveMission(other);
                }
                var ws = Workspace(m.AccountId);
                if (ws.Tabs.RemoveAll(t => t.MissionId == mid) + ws.ClosedStack.RemoveAll(t => t.MissionId == mid) > 0) SaveWorkspace(ws);
                Missions.Remove(mid);
                Db.Delete("mission", mid);
                LogEvent("session-delete", m.AccountId, mid, null, new { kind = p.Kind });
            }
            _externalCache.Clear();
        }
        if (p.MissionId is { } gone) try { File.Delete(MemoPath(gone)); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        if (p.Provider == ProviderId.Codex)
        {
            var failed = new List<string>();
            foreach (var home in new[] { p.ConfigDir }.Concat(p.ExtraDirs).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
                failed.AddRange(CodexSessionFiles.Delete(home, p.SessionId).Failed);
            if (failed.Count > 0 && p.AccountId is { } acc)
                lock (_gate) AddNotice(new Notice
                {
                    AccountId = acc, Kind = "failure", GroupKey = "session-delete-" + p.SessionId,
                    Headline = "Some Codex chat files were not deleted", Sentence = "Codex may still be using them. Close Codex and delete the session again.",
                    Detail = string.Join("\n", failed),
                });
        }
        else if (p.ConfigDir is { } dir && ClaudeSessionFiles.ValidId(p.SessionId))
        {
            var r = ClaudeSessionFiles.Delete(dir, p.SessionId);
            if (r.Failed.Count > 0 && p.AccountId is { } acc)
                lock (_gate) AddNotice(new Notice
                {
                    AccountId = acc, Kind = "failure", GroupKey = "session-delete-" + p.SessionId,
                    Headline = "Some session files were not deleted", Sentence = "Claude Code may still be using them. Close it and delete the session again.",
                    Detail = string.Join("\n", r.Failed),
                });
        }
        Changed();
    }
}

public sealed class PendingSessionDelete
{
    public string Id { get; set; } = Ids.New("del");
    public string Kind { get; set; } = "mission";
    public string? MissionId { get; set; }
    public string SessionId { get; set; } = "";
    public string? AccountId { get; set; }
    public string? ConfigDir { get; set; }
    public ProviderId Provider { get; set; }
    public List<string> ExtraDirs { get; set; } = [];
    public MissionStatus PreviousStatus { get; set; } = MissionStatus.Open;
    public DateTimeOffset Due { get; set; }
}
