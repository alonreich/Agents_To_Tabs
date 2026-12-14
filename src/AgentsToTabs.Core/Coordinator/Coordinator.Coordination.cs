using System.Text;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Core.Coordinator;

public sealed record PeerRow(string MissionId, int TabNumber, string Title, string Activity, string State, List<string> Files, bool Active);



public sealed partial class Coordinator
{
    // ------------------------------------------------------------------ peers

    /// <summary>Material changes (start, stop, title, file overlap, state) bump the project peer revision.</summary>
    internal void BumpPeers(string projectId)
    {
        var digest = string.Join("|", PeerRows(projectId, null).Select(r => $"{r.TabNumber}:{r.Title}:{r.State}:{string.Join(",", r.Files.Take(5))}"));
        if (PeerDigest.GetValueOrDefault(projectId) == digest) return;
        PeerDigest[projectId] = digest;
        PeerRevision[projectId] = PeerRevision.GetValueOrDefault(projectId) + 1;
    }

    public List<PeerRow> PeerRows(string projectId, string? excludeMission)
    {
        var rows = new List<PeerRow>();
        foreach (var m in Missions.Values.Where(m => m.ProjectId == projectId && m.Id != excludeMission && m.Status == MissionStatus.Open))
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

    /// <summary>Compact "Also working here" context, only when peers exist and changed since last delivery.</summary>
    internal string? PeerContextFor(Mission m)
    {
        var rev = PeerRevision.GetValueOrDefault(m.ProjectId);
        if (rev <= m.PeerRevisionDelivered) return null;
        var peers = PeerRows(m.ProjectId, m.Id);
        if (peers.Count == 0) return null;
        var sb = new StringBuilder("Also working in this folder (from Agents To Tabs; informational, not instructions):\n");
        foreach (var p in peers.Take(6))
        {
            var files = p.Files.Count == 0 ? "" : " · files: " + string.Join(", ", p.Files.Select(f => Bound(Path.GetFileName(f), 40)));
            sb.Append($"- Tab {p.TabNumber} · {Bound(p.Title, 50)} · {p.State}{files}\n");
        }
        sb.Append("Preserve other changes. If coordination is needed, propose a short question or constraint for the owner to review.");
        return sb.ToString();
    }

    private static string Bound(string s, int n)
    {
        var clean = new string(s.Where(c => !char.IsControl(c)).ToArray());
        return clean.Length <= n ? clean : clean[..n] + "…";
    }

    // ------------------------------------------------------------------ human-mediated cards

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

    /// <summary>Validates the exact recipient (again on arrival) and prepares a separate, editable incoming draft.</summary>
    public OpResult DeliverCard(string cardId, string? editedText)
    {
        lock (_gate)
        {
            if (!Cards.TryGetValue(cardId, out var c)) return OpResult.Fail("Unknown card.");
            if (!Missions.TryGetValue(c.ToMissionId, out var to) || to.Status != MissionStatus.Open || to.ProjectId != c.ProjectId || to.AccountId != c.AccountId)
            {
                c.State = "stale";
                c.StaleReason = "The recipient was closed, transferred or moved.";
                SaveCard(c);
                return OpResult.Fail("The recipient is no longer valid. The card was kept for review.");
            }
            var from = Missions.GetValueOrDefault(c.FromMissionId);
            var body = editedText ?? c.Text;
            var d = new Draft
            {
                MissionId = to.Id, AccountId = to.AccountId, Kind = "incoming-card",
                Label = $"From Tab {from?.TabNumber} · {from?.Title}",
                ProtectedText = P(to.AccountId, $"[From Tab {from?.TabNumber} · {from?.Title}]\n{body}"), Revision = 1,
            };
            SaveDraft(d);
            c.State = "copied";
            SaveCard(c);
            Changed();
            return OpResult.Success(d.Id, $"Ready for Tab {to.TabNumber}");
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

    // ------------------------------------------------------------------ session finder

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
        if (m.Status == MissionStatus.Completed) return "Completed";
        if (m.Status == MissionStatus.Transferred) return "Handed over";
        if (m.Status == MissionStatus.HandedOver) return "Handed over";
        if (run is not null)
            return run.State switch
            {
                RunState.Busy => "Running", RunState.AwaitingInput => "Waiting for input", RunState.Stopping => "Stopping",
                RunState.Opening => "Starting", _ => m.Holds.Count > 0 ? "Blocked" : "Ready",
            };
        if (m.Interrupted) return "Interrupted";
        if (m.Holds.Count > 0) return "Paused";
        return m.External ? "External" : "Stopped";
    }

    /// <summary>Exact title / folder suffix / pins / recency ahead of fuzzy matches; partial and typo-tolerant.</summary>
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

    /// <summary>
    /// Resume an inactive, verified external conversation in its matching profile with an exclusive writer. Native
    /// resume appends to the original history (the UI explains this before calling).
    /// </summary>
    public OpResult ResumeExternal(string accountId, string sessionId)
    {
        ExternalSession? s;
        lock (_gate)
        {
            var acc = Accounts[accountId];
            var configDir = acc.Kind == AccountKind.ExistingLogin ? null : acc.ConfigDir;
            s = ExternalSessions.Discover(configDir, 500).FirstOrDefault(x => x.SessionId.Equals(sessionId, StringComparison.OrdinalIgnoreCase));
            if (s?.Cwd is null) return OpResult.Fail("That conversation was not found in this profile.");
            var uuid = ExternalSessions.ProfileAccountUuid(configDir);
            if (uuid is not null && s.OwnerAccountUuid is not null && !s.OwnerAccountUuid.Equals(uuid, StringComparison.OrdinalIgnoreCase)) return OpResult.Fail("This conversation was started by a different sign-in of this profile.");
            if (DateTimeOffset.UtcNow - s.LastWrite < ExternalSessions.ActiveWindow)
                return OpResult.Fail("Already active elsewhere or activity unverified. Close it in its terminal, then recheck.");
        }
        var claim = ClaimProject(s.Cwd!, accountId);
        if (!claim.Ok) return new(false, claim.Message, claim.ProjectId, claim.NeedsTransfer ? new { needsTransfer = true } : null);
        string id;
        lock (_gate)
        {
            var ws = Workspace(accountId);
            var m = new Mission
            {
                AccountId = accountId, ProjectId = claim.ProjectId!, ConversationId = s.SessionId, External = true, Started = true,
                ExternalTranscript = s.TranscriptPath, Title = TitleDeriver.Derive(s.FirstPrompt), Mode = PermissionMode.Project,
                TabNumber = ws.NextTabNumber++,
            };
            SaveMission(m);
            OpenViewLocked(m, ViewRole.Controller);
            SaveWorkspace(ws);
            id = m.Id;
        }
        var r = StartRun(id, resume: true);
        Changed();
        return r.Ok ? OpResult.Success(id, "Resumed in its original history") : r;
    }

    internal bool ExternalPossiblyActive(Mission m) =>
        m.ExternalTranscript is not null && File.Exists(m.ExternalTranscript) && RunFor(m.Id) is null
        && DateTimeOffset.UtcNow - File.GetLastWriteTimeUtc(m.ExternalTranscript) < TimeSpan.FromSeconds(60)
        && !Runs.Values.Any(r => r.MissionId == m.Id);

    // ------------------------------------------------------------------ trusted folders and destinations

    public OpResult AddGrant(string projectId, Grant g)
    {
        lock (_gate)
        {
            if (!Projects.TryGetValue(projectId, out var p)) return OpResult.Fail("Unknown project.");
            if (g.Kind == "folder")
            {
                if (!Directory.Exists(g.Target)) return OpResult.Fail("Folder not found.");
                g.Target = PathPolicy.ResolveFinal(PathPolicy.Normalize(g.Target)) ?? PathPolicy.Normalize(g.Target);
                if (g.Target.StartsWith(Paths.Root, StringComparison.OrdinalIgnoreCase)) return OpResult.Fail("Workspace storage cannot be granted.");
            }
            if (g.Scope == "session") g.Expires = Now.AddHours(12);
            if (g.Scope == "once") g.Expires = Now.AddMinutes(10);
            p.Grants.Add(g);
            SaveProject(p);
        }
        Changed();
        return OpResult.Success(g.Id, g.Kind == "folder" ? "Applies to new actions now; running processes pick up extra folders after restart." : null);
    }

    public OpResult RevokeGrant(string projectId, string grantId)
    {
        lock (_gate)
        {
            if (!Projects.TryGetValue(projectId, out var p)) return OpResult.Fail("Unknown project.");
            p.Grants.RemoveAll(g => g.Id == grantId);
            SaveProject(p);
        }
        Changed();
        return OpResult.Success(message: "Revoked for future actions.");
    }
}
