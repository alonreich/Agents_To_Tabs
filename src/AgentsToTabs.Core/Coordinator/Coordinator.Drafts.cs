using System.Diagnostics;
using System.Text;
using AgentsToTabs.Core.Diff;
using AgentsToTabs.Core.History;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;

namespace AgentsToTabs.Core.Coordinator;

public sealed class ExternalWatch : IDisposable
{
    public required string DraftId { get; init; }
    public required string Path { get; init; }
    public FileSystemWatcher? Watcher { get; set; }
    public string? LastWrittenHash { get; set; }
    public bool Frozen { get; set; }
    public void Dispose() => Watcher?.Dispose();
}

public sealed record DraftView(string Id, string MissionId, string Text, long Revision, long SavedRevision, string SavedText, int Caret, int SelectionEnd,
    double Scroll, string ExternalState, bool BackedUpUnsaved, string Kind, string? Label, string? ExternalPath, string? ConflictMine = null, string? ConflictTheirs = null);

public sealed partial class Coordinator
{
    private string U(string accountId, string data) => Protector.UnprotectString(DraftScope(accountId), data);
    private string P(string accountId, string text) => Protector.ProtectString(DraftScope(accountId), text);

    public List<DraftView> GetDrafts(string missionId)
    {
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return [];
            var drafts = Drafts.Values.Where(d => d.MissionId == missionId).ToList();
            if (drafts.All(d => d.Kind != "main"))
            {
                var main = new Draft { MissionId = missionId, AccountId = m.AccountId };
                SaveDraft(main);
                drafts.Add(main);
            }
            return drafts.OrderBy(d => d.Kind == "main" ? 0 : 1).ThenBy(d => d.Updated).Select(ToView).ToList();
        }
    }

    private DraftView ToView(Draft d) => new(d.Id, d.MissionId, U(d.AccountId, d.ProtectedText), d.Revision, d.SavedRevision,
        U(d.AccountId, d.ProtectedSavedText), d.Caret, d.SelectionEnd, d.Scroll, d.ExternalState, d.BackedUpUnsaved, d.Kind, d.Label, d.ExternalPath,
        d.ProtectedConflictMine is null ? null : U(d.AccountId, d.ProtectedConflictMine), d.ProtectedConflictTheirs is null ? null : U(d.AccountId, d.ProtectedConflictTheirs));

    public OpResult SaveDraftText(string draftId, string text, long baseRevision, bool deliberate, int caret, int selectionEnd, double scroll, string? viewId = null)
    {
        ExternalWatch? watch = null;
        DraftView view;
        lock (_gate)
        {
            if (!Drafts.TryGetValue(draftId, out var d)) return OpResult.Fail("Unknown draft.");
            if (viewId is not null)
            {
                var (_, v) = FindView(viewId);
                if (v is not null && RunFor(v.MissionId) is { } run && !run.Lease.IsController(viewId))
                    return OpResult.Fail("This view is a live mirror. Take Control to edit.");
            }
            var current = U(d.AccountId, d.ProtectedText);
            if (baseRevision != d.Revision && current != text)
            {
                var merged = Merge3.Merge(RevisionText(d.Id, baseRevision) ?? "", text, current);
                text = merged.Text;
                if (!merged.Clean) d.ExternalState = "conflict";
            }
            if (text != current || deliberate)
            {
                d.Revision++;
                d.ProtectedText = P(d.AccountId, text);
                Db.Exec("INSERT INTO draft_revs(draft_id, account_id, rev, text, at, deliberate, expires) VALUES($d,$a,$r,$t,$at,$del,$x)",
                    ("$d", d.Id), ("$a", d.AccountId), ("$r", d.Revision), ("$t", d.ProtectedText), ("$at", Now.ToUnixTimeMilliseconds()),
                    ("$del", deliberate ? 1 : 0), ("$x", Now.AddHours(Settings.RetentionHours).ToUnixTimeMilliseconds()));
            }
            d.Caret = caret;
            d.SelectionEnd = selectionEnd;
            d.Scroll = scroll;
            d.Updated = Now;
            if (deliberate)
            {
                d.SavedRevision = d.Revision;
                d.ProtectedSavedText = d.ProtectedText;
                d.BackedUpUnsaved = false;
                if (ExternalWatches.TryGetValue(d.Id, out watch) && d.ExternalPath is not null && File.Exists(d.ExternalPath) && d.ExternalState != "conflict")
                {
                    var diskHash = ChangeCapture.StableRead(d.ExternalPath) is { } disk ? BlobStore.Hash(disk) : null;
                    if (diskHash is not null && diskHash == d.ExternalBaseHash)
                    {
                        try
                        {
                            d.ExternalBaseHash = WriteExchange(watch, text);
                            d.ExternalState = "synced";
                        }
                        catch (IOException) { d.ExternalState = "pending"; }
                        catch (UnauthorizedAccessException) { d.ExternalState = "pending"; }
                    }
                    else d.ExternalState = "pending";
                }
            }
            else d.BackedUpUnsaved = U(d.AccountId, d.ProtectedSavedText) != text;
            SaveDraft(d);
            view = ToView(d);
        }
        if (d0Pending(draftId) && watch is not null) OnExternalSave(watch);
        return OpResult.Success(draftId, deliberate ? "Saved" : "Backed up", view);
    }

    private bool d0Pending(string draftId)
    {
        lock (_gate) return Drafts.TryGetValue(draftId, out var d) && d.ExternalState == "pending";
    }

    private string? RevisionText(string draftId, long rev)
    {
        var row = Db.Query("SELECT account_id, text FROM draft_revs WHERE draft_id=$d AND rev=$r", r => (r.GetString(0), r.GetString(1)), ("$d", draftId), ("$r", rev)).FirstOrDefault();
        return row == default ? null : U(row.Item1, row.Item2);
    }

    public List<object> DraftHistory(string draftId)
    {
        return Db.Query("SELECT rev, text, at, deliberate, account_id FROM draft_revs WHERE draft_id=$d ORDER BY rev DESC LIMIT 200",
            r => (object)new { rev = r.GetInt64(0), text = U(r.GetString(4), r.GetString(1)), at = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(2)), deliberate = r.GetInt32(3) == 1 },
            ("$d", draftId));
    }

    public OpResult DiscardDraft(string draftId)
    {
        lock (_gate)
        {
            if (!Drafts.TryGetValue(draftId, out var d)) return OpResult.Fail("Unknown draft.");
            if (d.Kind == "main")
            {
                d.ProtectedText = P(d.AccountId, "");
                d.Revision++;
                SaveDraft(d);
            }
            else
            {
                Drafts.Remove(draftId);
                Db.Delete("draft", draftId);
            }
        }
        Changed();
        return OpResult.Success();
    }

    private void FreezeDraftAfterSend(Draft d)
    {
        if (ExternalWatches.TryGetValue(d.Id, out var w)) w.Frozen = true;
        if (d.Kind == "main")
        {
            Drafts.Remove(d.Id);
            Db.Delete("draft", d.Id);
            d.Kind = "sent";
            var next = new Draft { MissionId = d.MissionId, AccountId = d.AccountId };
            SaveDraft(next);
            if (w is not null) { Drafts[d.Id] = d; Db.Put("draft", d.Id, d.AccountId, d); }
        }
        else
        {
            Drafts.Remove(d.Id);
            Db.Delete("draft", d.Id);
        }
    }

    public static string? FindNotepadPlusPlus(string? configured)
    {
        foreach (var p in new[] { configured, @"C:\Program Files\Notepad++\notepad++.exe", @"C:\Program Files (x86)\Notepad++\notepad++.exe" })
            if (!string.IsNullOrEmpty(p) && File.Exists(p)) return p;
        return null;
    }

    public OpResult OpenInNotepadPlusPlus(string draftId)
    {
        var npp = FindNotepadPlusPlus(Settings.NotepadPlusPlusPath);
        if (npp is null) return OpResult.Fail("Notepad++ was not found. Install it from notepad-plus-plus.org or choose its location in Settings. The built-in editor stays fully usable.");
        string path;
        ExternalWatch? reconcile = null;
        lock (_gate)
        {
            if (!Drafts.TryGetValue(draftId, out var d)) return OpResult.Fail("Unknown draft.");
            var m = Missions[d.MissionId];
            var dir = Path.Combine(Paths.Exchange, d.AccountId);
            Directory.CreateDirectory(dir);
            path = d.ExternalPath ?? Path.Combine(dir, $"{SafeName(m.Title)}-tab{m.TabNumber}-{d.Id[^6..]}.md");
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) return OpResult.Fail("Exchange file was redirected. Refusing to open it.");
            var text = U(d.AccountId, d.ProtectedText);
            var watch = ExternalWatches.GetValueOrDefault(d.Id) ?? new ExternalWatch { DraftId = d.Id, Path = path };
            ExternalWatches[d.Id] = watch;
            var diskHash = File.Exists(path) && ChangeCapture.StableRead(path) is { } disk ? BlobStore.Hash(disk) : null;
            var editedWhileAway = diskHash is not null && d.ExternalBaseHash is not null && diskHash != d.ExternalBaseHash && diskHash != BlobStore.Hash(Encoding.UTF8.GetBytes(text));
            if (editedWhileAway) reconcile = watch;
            else if (diskHash is null || d.ExternalState is "none" or "synced" or "detached")
            {
                d.ExternalBaseHash = WriteExchange(watch, text);
                d.ExternalState = "synced";
            }
            d.ExternalPath = path;
            SaveDraft(d);
            StartExchangeWatch(watch);
        }
        if (reconcile is not null) OnExternalSave(reconcile);
        try { Process.Start(new ProcessStartInfo(npp) { ArgumentList = { path }, UseShellExecute = false }); }
        catch (Exception e) { return OpResult.Fail("Could not open Notepad++: " + e.Message); }
        Changed();
        return OpResult.Success(draftId, "Save in Notepad++ to sync");
    }

    private static string SafeName(string s)
    {
        var clean = new string(s.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-').ToArray()).Trim().Replace(' ', '-');
        return clean.Length == 0 ? "draft" : clean[..Math.Min(32, clean.Length)];
    }

    private static string WriteExchange(ExternalWatch w, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var hash = BlobStore.Hash(bytes);
        w.LastWrittenHash = hash;
        var tmp = w.Path + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, w.Path, overwrite: true);
        var check = ChangeCapture.StableRead(w.Path);
        if (check is null || BlobStore.Hash(check) != hash) throw new IOException("The Notepad++ file could not be verified after writing.");
        return hash;
    }

    internal void ReattachExchanges()
    {
        List<ExternalWatch> pending = [];
        lock (_gate)
        {
            foreach (var d in Drafts.Values.Where(d => d.ExternalPath is not null && d.Kind != "sent" && File.Exists(d.ExternalPath)))
            {
                var w = ExternalWatches.GetValueOrDefault(d.Id) ?? new ExternalWatch { DraftId = d.Id, Path = d.ExternalPath! };
                ExternalWatches[d.Id] = w;
                StartExchangeWatch(w);
                var disk = ChangeCapture.StableRead(d.ExternalPath!);
                if (disk is not null && BlobStore.Hash(disk) != d.ExternalBaseHash) pending.Add(w);
            }
        }
        foreach (var w in pending) OnExternalSave(w);
    }

    internal static string? DecodeExchange(byte[] bytes)
    {
        if (bytes is [0xFF, 0xFE, ..]) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes is [0xFE, 0xFF, ..]) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        var start = bytes is [0xEF, 0xBB, 0xBF, ..] ? 3 : 0;
        try { return new UTF8Encoding(false, true).GetString(bytes, start, bytes.Length - start); }
        catch (DecoderFallbackException) { return null; }
    }

    private void StartExchangeWatch(ExternalWatch w)
    {
        if (w.Watcher is not null) return;
        var fsw = new FileSystemWatcher(Path.GetDirectoryName(w.Path)!, Path.GetFileName(w.Path))
        {
            NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.FileName,
        };
        CancellationTokenSource? debounce = null;
        void Handler()
        {
            debounce?.Cancel();
            var cts = debounce = new CancellationTokenSource();
            Task.Delay(300, cts.Token).ContinueWith(t => { if (!t.IsCanceled) OnExternalSave(w); }, TaskScheduler.Default);
        }
        fsw.Changed += (_, _) => Handler();
        fsw.Created += (_, _) => Handler();
        fsw.Renamed += (_, _) => Handler();
        fsw.Deleted += (_, _) => Task.Delay(500).ContinueWith(_ => { if (!File.Exists(w.Path)) OnExchangeDeleted(w); else OnExternalSave(w); }, TaskScheduler.Default);
        fsw.EnableRaisingEvents = true;
        w.Watcher = fsw;
    }

    private void OnExchangeDeleted(ExternalWatch w)
    {
        lock (_gate)
        {
            if (!Drafts.TryGetValue(w.DraftId, out var d) || d.ExternalState == "detached") return;
            d.ExternalState = "detached";
            SaveDraft(d);
            AddNotice(new Notice
            {
                AccountId = d.AccountId, MissionId = d.MissionId, Kind = "info", GroupKey = "detached-" + d.Id,
                Headline = "Notepad++ file was deleted", Sentence = "Your draft is kept here. Open it in Notepad++ again to keep editing there.",
            }, toast: false);
        }
        Changed();
    }

    internal void OnExternalSave(ExternalWatch w)
    {
        var bytes = File.Exists(w.Path) ? ChangeCapture.StableRead(w.Path) : null;
        if (bytes is null) return;
        var hash = BlobStore.Hash(bytes);
        var external = DecodeExchange(bytes);
        lock (_gate)
        {
            if (!Drafts.TryGetValue(w.DraftId, out var d)) return;
            if (hash == d.ExternalBaseHash && d.ExternalState != "pending") return;
            if (external is null)
            {
                AddNotice(new Notice
                {
                    AccountId = d.AccountId, MissionId = d.MissionId, Kind = "failure", Actionable = true, GroupKey = "encoding-" + d.Id,
                    Headline = "Notepad++ saved in an unreadable encoding", Sentence = "Nothing was changed here. In Notepad++ choose Encoding › UTF-8 and save again.",
                    ActionLabel = "Go to tab", Action = "open:" + d.MissionId,
                }, toast: false);
                Changed();
                return;
            }
            if (w.Frozen || d.Kind == "sent")
            {
                var rec = new Draft
                {
                    MissionId = d.MissionId, AccountId = d.AccountId, Kind = "recovered", Label = "Recovered edit to a previous prompt",
                    ProtectedText = P(d.AccountId, external), Revision = 1,
                };
                SaveDraft(rec);
                w.LastWrittenHash = hash;
                AddNotice(new Notice
                {
                    AccountId = d.AccountId, MissionId = d.MissionId, Kind = "info", GroupKey = "recovered-" + d.Id,
                    Headline = "Recovered edit to a previous prompt", Sentence = "The sent request was not changed. Compare or start a new draft from it.",
                }, toast: false);
                Changed();
                return;
            }
            var current = U(d.AccountId, d.ProtectedText);
            if (current == external) { d.ExternalBaseHash = hash; d.ExternalState = "synced"; SaveDraft(d); Changed(); return; }
            var baseText = d.ExternalBaseHash is null ? current : (Db.Query("SELECT text FROM draft_revs WHERE draft_id=$d ORDER BY rev DESC LIMIT 400", r => r.GetString(0), ("$d", d.Id))
                .Select(t => U(d.AccountId, t)).FirstOrDefault(t => BlobStore.Hash(Encoding.UTF8.GetBytes(t)) == d.ExternalBaseHash) ?? U(d.AccountId, d.ProtectedSavedText));
            string result;
            if (current == baseText) { result = external; d.ExternalState = "synced"; }
            else
            {
                var merged = Merge3.Merge(baseText, current, external);
                result = merged.Clean ? merged.Text : current;
                d.ExternalState = merged.Clean ? "synced" : "conflict";
                if (!merged.Clean)
                {
                    d.ProtectedConflictMine = P(d.AccountId, current);
                    d.ProtectedConflictTheirs = P(d.AccountId, external);
                }
                AddNotice(new Notice
                {
                    AccountId = d.AccountId, MissionId = d.MissionId, Kind = merged.Clean ? "info" : "coordination", Actionable = !merged.Clean,
                    GroupKey = "merge-" + d.Id, Headline = merged.Clean ? "Changes merged" : "Draft conflict with Notepad++",
                    Sentence = merged.Clean ? "Independent edits from Notepad++ were merged. Review or undo." : "Both versions are kept. Choose Keep mine, Keep Notepad++'s, or merge them by hand.",
                    ActionLabel = "Review", Action = "draft:" + d.Id,
                }, toast: false);
            }
            d.Revision++;
            d.ProtectedText = P(d.AccountId, result);
            d.ExternalBaseHash = hash;
            Db.Exec("INSERT INTO draft_revs(draft_id, account_id, rev, text, at, deliberate, expires) VALUES($d,$a,$r,$t,$at,0,$x)",
                ("$d", d.Id), ("$a", d.AccountId), ("$r", d.Revision), ("$t", d.ProtectedText), ("$at", Now.ToUnixTimeMilliseconds()),
                ("$x", Now.AddHours(Settings.RetentionHours).ToUnixTimeMilliseconds()));
            d.Updated = Now;
            SaveDraft(d);
        }
        try { DraftChanged?.Invoke(w.DraftId); } catch { }
        Changed();
    }

    public event Action<string>? DraftChanged;

    public OpResult ResolveDraftConflict(string draftId, string resolvedText)
    {
        lock (_gate)
        {
            if (!Drafts.TryGetValue(draftId, out var d)) return OpResult.Fail("Unknown draft.");
            d.ExternalState = "resolving";
            d.ProtectedConflictMine = null;
            d.ProtectedConflictTheirs = null;
            if (d.ExternalPath is not null && File.Exists(d.ExternalPath) && ChangeCapture.StableRead(d.ExternalPath) is { } disk) d.ExternalBaseHash = BlobStore.Hash(disk);
            SaveDraft(d);
        }
        var r = SaveDraftText(draftId, resolvedText, Drafts[draftId].Revision, deliberate: true, 0, 0, 0);
        lock (_gate) if (Drafts.TryGetValue(draftId, out var d2) && d2.ExternalState == "resolving") { d2.ExternalState = "synced"; SaveDraft(d2); }
        return r;
    }
}
