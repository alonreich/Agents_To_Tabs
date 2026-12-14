using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Diff;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;
using Microsoft.Web.WebView2.Core;

namespace AgentsToTabs.App;

public sealed class Bridge : IDisposable
{
    public const string Origin = "https://agentstotabs.app";
    private readonly CoreWebView2 _web;
    private readonly Coordinator _c;
    private readonly Window _owner;
    private readonly bool _isMain;
    private readonly ConcurrentDictionary<string, OutBatch> _pendingOut = new();

    private sealed class OutBatch
    {
        public readonly MemoryStream Buf = new();
        public readonly List<int> Lens = [];
        public long First;
        public long Last;
    }
    private readonly DispatcherTimer _flush;
    private readonly DispatcherTimer _stateTimer;
    private int _stateDirty;
    private bool _disposed;
    public string? BoundAccountId { get; init; }

    public static readonly JsonSerializerOptions JsonOpts = Json.Options;

    public Bridge(CoreWebView2 web, Coordinator c, Window owner, bool isMain)
    {
        _web = web;
        _c = c;
        _owner = owner;
        _isMain = isMain;
        _web.WebMessageReceived += OnMessage;
        _flush = new DispatcherTimer(TimeSpan.FromMilliseconds(16), DispatcherPriority.Background, (_, _) => FlushOutput(), owner.Dispatcher);
        _stateTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(120), DispatcherPriority.Background, (_, _) => FlushState(), owner.Dispatcher);
        _flush.Start();
        _stateTimer.Start();
        _c.StateChanged += OnStateChanged;
        if (isMain)
        {
            _c.TerminalOutput += OnTerminalOutput;
            _c.TerminalExited += OnTerminalExited;
            _c.Toast += OnToast;
            _c.NavigateSuggestion += OnNavigate;
            _c.DraftChanged += OnDraftChanged;
        }
        _c.ChangeRecorded += OnChange;
    }

    private void OnStateChanged() => Interlocked.Exchange(ref _stateDirty, 1);

    private void FlushState()
    {
        if (_disposed || Interlocked.Exchange(ref _stateDirty, 0) == 0) return;
        Post(new { t = "state", data = _isMain ? _c.Snapshot() : ThemeOnly() });
    }

    private object ThemeOnly() => new { settings = new { theme = _c.Settings.Theme } };

    private bool ForActiveAccount(string runId) => _c.ActiveAccountId is { } acc && _c.RunAccount(runId) == acc;

    private void OnTerminalOutput(string runId, AgentsToTabs.Core.Terminal.OutputChunk chunk)
    {
        var entry = _pendingOut.GetOrAdd(runId, _ => new OutBatch());
        lock (entry)
        {
            if (entry.Buf.Length > 8 * 1024 * 1024) { entry.Buf.SetLength(0); entry.Lens.Clear(); }
            if (entry.Lens.Count == 0) entry.First = chunk.Seq;
            entry.Buf.Write(chunk.Data);
            entry.Lens.Add(chunk.Data.Length);
            entry.Last = chunk.Seq;
        }
    }

    private void FlushOutput()
    {
        if (_disposed) return;
        foreach (var key in _pendingOut.Keys)
        {
            if (!_pendingOut.TryGetValue(key, out var entry)) continue;
            byte[] data;
            long first, last;
            int[] lens;
            lock (entry)
            {
                if (entry.Lens.Count == 0) continue;
                data = entry.Buf.ToArray();
                lens = entry.Lens.ToArray();
                first = entry.First;
                last = entry.Last;
                entry.Buf.SetLength(0);
                entry.Lens.Clear();
            }
            if (!ForActiveAccount(key)) continue;
            Post(new { t = "out", runId = key, first, seq = last, lens, data = Convert.ToBase64String(data) });
        }
    }

    private void OnTerminalExited(string runId, int? code) => _owner.Dispatcher.BeginInvoke(() =>
    {
        FlushOutput();
        _pendingOut.TryRemove(runId, out _);
        if (ForActiveAccount(runId)) Post(new { t = "exit", runId, code });
    });
    private void OnToast(Notice n) => _owner.Dispatcher.BeginInvoke(() => { if (n.AccountId == _c.ActiveAccountId) Post(new { t = "toast", notice = n }); });
    private void OnNavigate(string missionId, string message) => _owner.Dispatcher.BeginInvoke(() => { if (_c.ActiveAccountId is { } acc && _c.BelongsTo(acc, "mission", missionId)) Post(new { t = "navigate", missionId, message }); });
    private void OnDraftChanged(string draftId) => _owner.Dispatcher.BeginInvoke(() => { if (_c.ActiveAccountId is { } acc && _c.BelongsTo(acc, "draft", draftId)) Post(new { t = "draftChanged", draftId }); });
    private void OnChange(ChangeRecord c) => _owner.Dispatcher.BeginInvoke(() =>
    {
        if (BoundAccountId is not null && c.AccountId != BoundAccountId) return;
        if (BoundAccountId is null && c.AccountId != _c.ActiveAccountId) return;
        Post(new { t = "change", change = c });
    });

    public void Post(object message)
    {
        if (_disposed) return;
        try { _web.PostWebMessageAsJson(JsonSerializer.Serialize(message, JsonOpts)); }
        catch (Exception e) { App.Log("post", e); }
    }

    private async void OnMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (!e.Source.StartsWith(Origin + "/", StringComparison.Ordinal)) return;
        JsonDocument doc;
        try { doc = JsonDocument.Parse(e.WebMessageAsJson); } catch { return; }
        using (doc)
        {
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("name", out var nameEl)) return;
            var id = r.TryGetProperty("id", out var idEl) ? idEl.GetInt64() : 0;
            var name = nameEl.GetString() ?? "";
            var args = r.TryGetProperty("args", out var a) ? a.Clone() : default;
            object? result;
            string? error = null;
            try { result = await Handle(name, args); }
            catch (Exception ex)
            {
                result = null;
                error = "Something went wrong. Details are in the diagnostic log.";
                App.Log("bridge:" + name, ex);
            }
            if (id != 0)
            {
                if (result is OpResult op) Post(new { t = "res", id, ok = op.Ok, error = op.Message is not null && !op.Ok ? op.Message : null, message = op.Ok ? op.Message : null, data = op.Data, resultId = op.Id });
                else Post(new { t = "res", id, ok = error is null, error, data = result });
            }
        }
    }

    private static string S(JsonElement a, string n) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";
    private static string? SN(JsonElement a, string n) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static long L(JsonElement a, string n) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt64() : 0;
    private static double D(JsonElement a, string n) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : 0;
    private static double? DN(JsonElement a, string n) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
    private static bool B(JsonElement a, string n) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
    private static bool? BN(JsonElement a, string n) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
    private static int? IN(JsonElement a, string n) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;
    private static List<int> IL(JsonElement a, string n) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Array
        ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out _)).Select(x => x.GetInt32()).Distinct().ToList() : [];
    private static Dictionary<string, string?> SD(JsonElement a, string n)
    {
        var d = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Object)
            foreach (var kv in v.EnumerateObject()) d[kv.Name] = kv.Value.ValueKind == JsonValueKind.String ? kv.Value.GetString() : null;
        return d;
    }
    private static List<string> SL(JsonElement a, string n) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Array
        ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : [];
    private static T E<T>(JsonElement a, string n, T fallback) where T : struct, Enum => Enum.TryParse<T>(S(a, n), true, out var v) ? v : fallback;

    private string Acc => _c.ActiveAccountId ?? throw new InvalidOperationException("Add an account first.");

    private static readonly (string Arg, string Kind)[] Owned =
    [
        ("missionId", "mission"), ("fromMissionId", "mission"), ("toMissionId", "mission"), ("onMissionId", "mission"), ("queueId", "queue"),
        ("draftId", "draft"), ("viewId", "view"), ("cardId", "card"), ("projectId", "project"), ("checkpointId", "checkpoint"),
    ];

    private readonly HashSet<string> _offeredExecutables = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> HostOnlySettings = new(StringComparer.OrdinalIgnoreCase)
    {
        nameof(AppSettings.ClaudePath), nameof(AppSettings.NotepadPlusPlusPath), nameof(AppSettings.OnboardingComplete), nameof(AppSettings.HiddenSessionIds),
    };

    private bool ConfirmNative(string title, string text) =>
        System.Windows.MessageBox.Show(_owner, text, title, System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Warning, System.Windows.MessageBoxResult.Cancel) == System.Windows.MessageBoxResult.OK;

    private static readonly HashSet<string> Unscoped = ["finder.open", "finder.remove", "accounts.switch", "accounts.remove", "accounts.confirmBilling", "reclaim", "state", "theme"];

    private static readonly HashSet<string> ControllerOnly =
    [
        "stop", "complete", "mode", "stopProcess", "startProcess", "resumeQueue", "reopenMission", "waitFor", "removeWait", "archive",
        "restoreApply", "restoreSet.apply", "checkpoint.create", "checkpoint.apply",
    ];

    private static readonly HashSet<string> QueueControllerOnly = ["editQueued", "cancelQueued", "resolveDelivery", "restoreQueued"];

    private string? Guard(string name, JsonElement a)
    {
        if (Unscoped.Contains(name) || a.ValueKind != JsonValueKind.Object) return null;
        var acc = _isMain ? _c.ActiveAccountId : BoundAccountId ?? _c.ActiveAccountId;
        if (acc is null) return name.StartsWith("accounts.") || name.StartsWith("onboarding") || name.StartsWith("components") || name.StartsWith("settings") || name is "pickFolder" or "openExternal" or "hide" or "exit" ? null : "Add an account first.";
        foreach (var (arg, kind) in Owned)
            if (SN(a, arg) is { Length: > 0 } id && !_c.BelongsTo(acc, kind, id)) return "This item belongs to another account or no longer exists.";
        if (L(a, "changeId") is var ch && ch != 0 && !_c.BelongsTo(acc, "change", ch.ToString())) return "This change belongs to another account or expired.";
        if (_isMain && ControllerOnly.Contains(name) && SN(a, "missionId") is { } mid) return _c.ControlProblem(acc, mid, SN(a, "viewId"));
        if (_isMain && QueueControllerOnly.Contains(name)) return _c.QueueControlProblem(acc, S(a, "queueId"), SN(a, "viewId"));
        if (_isMain && name == "reorderQueue") return _c.ControlProblem(acc, S(a, "missionId"), SN(a, "viewId"));
        if (_isMain && name is "saveDraft" or "discardDraft" or "resolveConflict") return _c.DraftControlProblem(acc, S(a, "draftId"), SN(a, "viewId"));
        return null;
    }

    private async Task<object?> Handle(string name, JsonElement a)
    {
        if (!_isMain && !(name.StartsWith("diff") || name is "fileVersions" or "sessionChanges" or "restorePreview" or "restoreApply" or "markReviewed" or "clipboard.write" or "state" or "theme"))
            throw new UnauthorizedAccessException("Not available in this window.");
        if (Guard(name, a) is { } denied) return OpResult.Fail(denied);
        switch (name)
        {
            case "theme": WindowTheme.Apply(_owner, WindowTheme.Resolve(SN(a, "theme"))); return null;
            case "state": return _isMain ? _c.Snapshot() : ThemeOnly();
            case "snapshot":
                var snap = _c.TerminalSnapshot(S(a, "runId"));
                return snap is null ? null : new { data = Convert.ToBase64String(snap.Value.Data), seq = snap.Value.Seq, truncated = snap.Value.Truncated };
            case "since":
            {
                var rid = S(a, "runId");
                if (!ForActiveAccount(rid)) return null;
                var (chunks, evicted) = _c.TerminalSince(rid, L(a, "seq"));
                return new { evicted, chunks = chunks.Select(c => new { c.Seq, data = Convert.ToBase64String(c.Data) }).ToList() };
            }
            case "input": return _c.TerminalInput(S(a, "viewId"), L(a, "leaseGen"), S(a, "opId"), S(a, "data"));
            case "resize": return _c.TerminalResize(S(a, "viewId"), L(a, "leaseGen"), (short)L(a, "cols"), (short)L(a, "rows"));
            case "heartbeat": _c.Heartbeat(S(a, "viewId")); return null;
            case "activate": return _c.ActivateView(S(a, "viewId"));
            case "reorder": return _c.ReorderTabs(SL(a, "viewIds"));
            case "layout": return _c.UpdateViewLayout(S(a, "viewId"), DN(a, "editorHeight"), BN(a, "changesOpen"), DN(a, "changesWidth"), SN(a, "focus"));

            case "finder.search":
                var results = _c.Search(_c.ActiveAccountId, S(a, "query"), SN(a, "filter") ?? "all", out var unverified);
                return new { results, unverified };
            case "finder.remove": return _c.RemoveFromList(S(a, "kind"), S(a, "id"));
            case "finder.open":
            {
                var target = S(a, "accountId");
                var switched = false;
                if (target != _c.ActiveAccountId)
                {
                    var swr = _c.SwitchAccount(target);
                    if (!swr.Ok) return swr;
                    switched = true;
                }
                OpResult res = S(a, "kind") == "external" ? await Task.Run(() => _c.ResumeExternal(target, S(a, "id"), B(a, "copy")))
                    : SN(a, "viewId") is { } vid && !switched ? _c.ActivateView(vid) : _c.OpenMission(S(a, "id"));
                if (switched && _owner is MainWindow mw2) await mw2.OnAccountSwitched();
                return res;
            }
            case "pickFolder":
                var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a project folder", Multiselect = false };
                if (SN(a, "initial") is { } initial && Directory.Exists(initial)) dlg.InitialDirectory = initial;
                return dlg.ShowDialog(_owner) == true ? dlg.FolderName : null;
            case "newSession":
                return _c.NewSession(Acc, S(a, "folder"), E(a, "priority", Priority.Normal), SN(a, "mode") is { } md && Enum.TryParse<PermissionMode>(md, true, out var pm) && Enum.IsDefined(pm) ? pm : null, SN(a, "title"));
            case "openMission": return _c.OpenMission(S(a, "missionId"), B(a, "mirror"));
            case "resumeExternal": return _c.ResumeExternal(Acc, S(a, "sessionId"));
            case "queryClose": return _c.QueryClose(S(a, "viewId"));
            case "close": return await _c.CloseView(S(a, "viewId"), SN(a, "choice") ?? "auto");
            case "reopenClosed": return _c.ReopenClosed();
            case "rename": return _c.Rename(S(a, "missionId"), S(a, "title"));
            case "priority": return _c.SetPriority(S(a, "missionId"), E(a, "priority", Priority.Normal));
            case "pin": return _c.SetPinned(S(a, "missionId"), B(a, "pinned"));
            case "mode": return await _c.SetMode(S(a, "missionId"), E(a, "mode", PermissionMode.Project));
            case "complete": return _c.MarkComplete(S(a, "missionId"), SN(a, "note"));
            case "reopenMission": return _c.Reopen(S(a, "missionId"));
            case "waitFor": return _c.WaitFor(S(a, "missionId"), S(a, "onMissionId"));
            case "removeWait": return _c.RemoveWait(S(a, "missionId"), S(a, "onMissionId"));
            case "archive": return _c.RemoveFromList("mission", S(a, "missionId"));
            case "stopProcess": return await _c.StopMissionProcess(S(a, "missionId"));
            case "startProcess":
                var mm = _c.GetMission(S(a, "missionId"));
                return mm is null ? OpResult.Fail("This session no longer exists.") : _c.StartRun(mm.Id, mm.Started);
            case "takeControl": return _c.TakeControl(S(a, "viewId"));
            case "missionDetails": return _c.MissionDetails(S(a, "missionId"));
            case "instructions": return _c.Instructions(S(a, "missionId"));

            case "drafts": return _c.GetDrafts(S(a, "missionId"));
            case "saveDraft":
                return _c.SaveDraftText(S(a, "draftId"), S(a, "text"), L(a, "baseRevision"), B(a, "deliberate"), (int)L(a, "caret"), (int)L(a, "selectionEnd"), D(a, "scroll"), SN(a, "viewId"));
            case "draftHistory": return _c.DraftHistory(S(a, "draftId"));
            case "discardDraft": return _c.DiscardDraft(S(a, "draftId"));
            case "openNpp": return _c.OpenInNotepadPlusPlus(S(a, "draftId"));
            case "resolveConflict": return _c.ResolveDraftConflict(S(a, "draftId"), S(a, "text"));
            case "submit": return _c.Submit(S(a, "viewId"), L(a, "leaseGen"), S(a, "text"), SN(a, "draftId"), B(a, "correction"));
            case "editQueued": return _c.EditQueued(S(a, "queueId"), S(a, "text"));
            case "queuedText":
                var qd = _c.MissionDetails(S(a, "missionId"));
                return qd;
            case "cancelQueued": return _c.CancelQueued(S(a, "queueId"));
            case "restoreQueued": return _c.RestoreQueued(S(a, "queueId"));
            case "reorderQueue": return _c.ReorderQueue(S(a, "missionId"), SL(a, "ids"));
            case "resolveDelivery": return _c.ResolveDelivery(S(a, "queueId"), S(a, "choice"));
            case "stop": return _c.Stop(S(a, "missionId"), B(a, "edit"));
            case "resumeQueue": return _c.ResumeQueue(S(a, "missionId"));
            case "confirmStopped": return _c.ConfirmStopped(S(a, "missionId"));
            case "pauseAll": return _c.PauseAll(Acc);
            case "resumeEligible": return _c.ResumeEligible(Acc, SL(a, "missionIds") is { Count: > 0 } sel ? sel : null);
            case "resumeAll": return _c.ResumeAll(Acc);
            case "clearReview": return _c.ClearReviewHold(S(a, "missionId"));
            case "autoResume": return _c.SetAutoResume(S(a, "missionId"), B(a, "on"));

            case "changes":
            {
                var missionId = SN(a, "missionId");
                var projectId = SN(a, "projectId");
                var list = projectId is not null ? _c.History.ForProject(projectId, Acc) : _c.History.ForMission(missionId ?? "");
                return list.Select(c => new { c.Id, c.Path, c.OldPath, c.Kind, c.Attribution, c.MissionId, c.PromptId, c.At, c.Added, c.Removed, c.Evidence, c.Reviewed, tab = c.MissionId is null ? null : _c.GetMission(c.MissionId)?.TabNumber }).ToList();
            }
            case "openChange":
                OpenDiffWindow(L(a, "changeId"), S(a, "missionId"));
                return null;
            case "resolveFileLink": return ResolveFileLink(S(a, "missionId"), S(a, "text"));
            case "diff": return DiffFor(L(a, "changeId"));
            case "fileVersions":
                return _c.History.FileVersions(S(a, "missionId"), S(a, "path")).Select(c => new { c.Id, c.At, c.Added, c.Removed, c.Kind }).ToList();
            case "sessionChanges":
                return _c.History.ForMission(S(a, "missionId")).Where(c => c.Attribution == "confirmed")
                    .Select(c => new { c.Id, c.Path, c.At, c.Added, c.Removed, c.Kind }).ToList();
            case "restorePreview": return RestorePreview(L(a, "changeId"), IN(a, "hunk"), IL(a, "lines"), B(a, "whole"));
            case "restoreApply": return RestoreApply(L(a, "changeId"), IN(a, "hunk"), SN(a, "currentHash"), IL(a, "lines"), B(a, "whole"));
            case "restoreSets": return RestoreSets(S(a, "missionId"), IN(a, "skip") ?? 0);
            case "checkpoint.create": return _c.CreateCheckpoint(S(a, "missionId"), SN(a, "name") ?? "", SL(a, "paths"));
            case "checkpoint.list": return _c.ListCheckpoints(S(a, "missionId"));
            case "checkpoint.preview":
            {
                var (cpErr, cpItems) = _c.PreviewCheckpoint(S(a, "checkpointId"));
                if (cpErr is not null) return new { error = cpErr };
                return new
                {
                    files = cpItems.Select(i => new
                    {
                        path = i.Path, i.Preview.CanApply, i.Preview.Reason, i.Preview.CurrentHash, i.Preview.Scope,
                        lines = i.Preview.Scope is "none" ? [] : LineDiff.Compute(i.Preview.Current, i.Preview.Proposed).Lines.Where(l => l.Op != LineOp.Equal).Take(400).Select(l => new { op = l.Op.ToString(), l.Text }).ToList(),
                    }).ToList(),
                };
            }
            case "checkpoint.apply": return _c.ApplyCheckpoint(S(a, "checkpointId"), SD(a, "hashes"));
            case "restoreSet.preview": return RestoreSetPreview(S(a, "missionId"), SN(a, "promptId"));
            case "restoreSet.apply":
                var hashes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                if (a.TryGetProperty("hashes", out var hv) && hv.ValueKind == JsonValueKind.Object)
                    foreach (var kv in hv.EnumerateObject()) hashes[kv.Name] = kv.Value.ValueKind == JsonValueKind.String ? kv.Value.GetString() : null;
                return RestoreSetApply(S(a, "missionId"), SN(a, "promptId"), hashes);
            case "markReviewed": _c.History.MarkReviewed(L(a, "changeId")); return null;
            case "rescan": _c.RescanProject(S(a, "projectId")); return null;

            case "accounts.add":
                if (E(a, "kind", AccountKind.Subscription) == AccountKind.ApiKey && Coordinator.ApiKeyProblem(SN(a, "apiKey")) is { } keyProblem) return OpResult.Fail(keyProblem);
                return _c.AddAccount(E(a, "kind", AccountKind.Subscription), S(a, "alias"), SN(a, "apiKey"));
            case "accounts.switch":
                var sw = _c.SwitchAccount(S(a, "accountId"));
                if (sw.Ok && _owner is MainWindow mw) await mw.OnAccountSwitched();
                return sw;
            case "accounts.remove": return _c.RemoveAccount(S(a, "accountId"), B(a, "removeCredentials"));
            case "accounts.confirmBilling": _c.ConfirmBilling(S(a, "accountId")); return OpResult.Success();
            case "usage.answer": return _c.AnswerUsage(Acc, S(a, "answer"), B(a, "autoResume"), SN(a, "decisionId"));

            case "handover.prepare": return _c.PrepareHandover(S(a, "projectId"), SL(a, "missionIds"));
            case "handover.publish": return _c.PublishHandover(S(a, "planId"), S(a, "hash"));
            case "handover.open":
            {
                var p = _c.GetProject(S(a, "projectId"));
                if (p is null) return OpResult.Fail("Unknown project.");
                var f = Path.Combine(p.Path, AgentsToTabs.Core.Handover.HandoverDocument.FileName);
                if (!File.Exists(f)) return OpResult.Fail("No handover file yet.");
                var npp = Coordinator.FindNotepadPlusPlus(_c.Settings.NotepadPlusPlusPath);
                Process.Start(new ProcessStartInfo(npp ?? "notepad.exe") { ArgumentList = { f }, UseShellExecute = false });
                return OpResult.Success();
            }
            case "continuationPrompt": return SL(a, "missionIds") is { Count: > 0 } cids ? _c.ContinuationPrompt(cids) : _c.ContinuationPrompt(S(a, "missionId"));
            case "handover.notes":
                return _c.SetHandoverNotes(S(a, "missionId"), new HandoverNotes
                {
                    ExpectedOutcome = SN(a, "expectedOutcome") ?? "", CompletionCriteria = SL(a, "completionCriteria"), Decisions = SL(a, "decisions"), NextSteps = SL(a, "nextSteps"),
                });
            case "transfer.prepare": return _c.PrepareTransfer(S(a, "projectId"), SN(a, "destAccountId"), SL(a, "missionIds"), B(a, "reviewed"));
            case "transfer.commit": return await _c.CommitTransfer(S(a, "planId"), S(a, "hash"), B(a, "resumeSelected"), B(a, "resumeRemaining"));
            case "transfer.cancel": return _c.CancelTransfer(S(a, "planId"));
            case "reclaim": return await _c.Reclaim(S(a, "projectId"), Acc);
            case "projectMissions": return _c.ProjectMissions(S(a, "projectId"));

            case "cards.propose": return _c.ProposeCard(S(a, "fromMissionId"), S(a, "toMissionId"), SN(a, "type") ?? "question", S(a, "text"));
            case "cards.deliver": return _c.DeliverCard(S(a, "cardId"), SN(a, "text"));
            case "cards.dismiss": return _c.DismissCard(S(a, "cardId"));
            case "clipboard.write":
                try
                {
                    System.Windows.Clipboard.SetText(S(a, "text"));
                    return OpResult.Success();
                }
                catch (Exception ex) { return OpResult.Fail("Clipboard unavailable: " + ex.Message); }

            case "notices.read": _c.MarkNoticesRead(Acc); return null;
            case "notices.resolve": _c.ResolveNotice(S(a, "id")); return null;

            case "settings.update":
                var patch = a.TryGetProperty("patch", out var pv) ? pv : default;
                try { ApplyPatch(Json.Clone(_c.Settings), patch); }
                catch (Exception ex) when (ex is InvalidOperationException or JsonException or NotSupportedException) { return OpResult.Fail("That setting cannot be changed here."); }
                _c.UpdateSettings(s => ApplyPatch(s, patch));
                return OpResult.Success();
            case "settings.reset": return OpResult.Success(data: _c.ResetSetting(S(a, "name")));
            case "components": return await Task.Run(Components);
            case "components.chooseClaude":
                var path = S(a, "path");
                if (!_offeredExecutables.Contains(path)) return OpResult.Fail("Choose Claude Code from the list or with Choose another….");
                if (!File.Exists(path)) return OpResult.Fail("File not found.");
                _c.UpdateSettings(s => s.ClaudePath = path);
                await Task.Run(_c.DetectClaude);
                return OpResult.Success();
            case "components.browseClaude":
                var ofd = new Microsoft.Win32.OpenFileDialog { Filter = "Claude Code|claude.exe", Title = "Choose the Claude Code executable" };
                if (ofd.ShowDialog(_owner) != true) return null;
                _offeredExecutables.Add(ofd.FileName);
                return ofd.FileName;
            case "settings.browseNotepad":
            {
                var nd = new Microsoft.Win32.OpenFileDialog { Filter = "Notepad++|notepad++.exe", Title = "Choose Notepad++" };
                if (nd.ShowDialog(_owner) != true) return OpResult.Fail("Nothing chosen.");
                var chosen = nd.FileName;
                _c.UpdateSettings(s => s.NotepadPlusPlusPath = chosen);
                return OpResult.Success(message: "Notepad++ selected");
            }
            case "settings.clearNotepad": _c.UpdateSettings(s => s.NotepadPlusPlusPath = null); return OpResult.Success(message: "Notepad++ is detected automatically again");
            case "components.recheck": await Task.Run(_c.DetectClaude); return await Task.Run(Components);
            case "components.installNode":
                try
                {
                    Process.Start(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/k", "winget install --id OpenJS.NodeJS.LTS --exact --source winget && echo. && echo Done. Restart Agents To Tabs, then Recheck." }, UseShellExecute = true });
                    return OpResult.Success(message: "The Node.js installer is running in a separate window. Recheck when it finishes.");
                }
                catch (Exception ex) { return OpResult.Fail("Could not start winget: " + ex.Message + ". Download Node.js from nodejs.org instead."); }
            case "components.installClaude":
                Process.Start(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/k", "npm install -g @anthropic-ai/claude-code" }, UseShellExecute = true });
                return OpResult.Success(message: "The official installer is running in a separate window. Recheck when it finishes.");
            case "grants.add":
                var g = new Grant
                {
                    Kind = SN(a, "kind") ?? "folder", Target = S(a, "target"), Write = B(a, "write"), Scope = SN(a, "scope") ?? "persistent", Direction = SN(a, "direction"),
                };
                return _c.AddGrant(S(a, "projectId"), g);
            case "grants.revoke": return _c.RevokeGrant(S(a, "projectId"), S(a, "grantId"));
            case "cleanupNow": return await Task.Run(_c.RunCleanup);
            case "data.summary": return _c.DataSummary();
            case "data.remove":
            {
                var cats = SL(a, "categories");
                if (cats.Count == 0) return OpResult.Fail("Choose what to remove.");
                if (!ConfirmNative("Remove app data", "Agents To Tabs will permanently remove:\n\n• " + string.Join("\n• ", cats) + "\n\nfrom " + _c.Paths.Root + "\n\nYour project files are not touched. This cannot be undone.")) return OpResult.Fail("Nothing was removed.");
                return await Task.Run(() => _c.RemoveAppData(cats));
            }
            case "data.removeAll":
                if (B(a, "on") && !ConfirmNative("Remove all app data", "When you choose Exit, Agents To Tabs will delete this folder and everything in it:\n\n" + _c.Paths.Root + "\n\nSettings, tabs, queues, drafts, history and the sign-in profiles of added accounts are removed. Your project files are not touched."))
                    return OpResult.Fail("Nothing was scheduled.");
                return _c.ScheduleFullRemoval(B(a, "on"));
            case "storage":
                var parts = _c.Retention.Breakdown();
                return new { used = parts.Values.Sum(), parts = parts.Select(kv => new { name = kv.Key, bytes = kv.Value }).ToList(), captureStopped = _c.Retention.CaptureStopped, limit = _c.Retention.EffectiveLimit(_c.Settings), budget = _c.Settings.StorageBudgetBytes, last = _c.LastCleanup, root = _c.Paths.Root };
            case "openExternal":
                var url = S(a, "url");
                if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == "https" &&
                    (u.Host.EndsWith("claude.com") || u.Host.EndsWith("anthropic.com") || u.Host.EndsWith("notepad-plus-plus.org") || u.Host.EndsWith("nodejs.org") || u.Host.EndsWith("microsoft.com")))
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
                return null;
            case "openFolder":
                var proj = _c.GetProject(S(a, "projectId"));
                if (proj is not null && Directory.Exists(proj.Path)) Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { proj.Path }, UseShellExecute = false });
                return null;
            case "hide": if (_owner is MainWindow h) h.HideToTray(); return null;
            case "exit": _ = App.Current.ExitCompletely(); return null;
            case "onboarding.complete":
                if (_c.ClaudeReadinessFor() is { State: not "ready" } notReady) return OpResult.Fail(notReady.Message);
                _c.UpdateSettings(s => s.OnboardingComplete = true);
                return OpResult.Success();
            case "recovery.resumeEligible": return _c.ResumeEligible(Acc, SL(a, "missionIds") is { Count: > 0 } rsel ? rsel : null);
            default: throw new InvalidOperationException("Unknown request " + name);
        }
    }

    private static void ApplyPatch(AppSettings s, JsonElement patch)
    {
        if (patch.ValueKind != JsonValueKind.Object) return;
        foreach (var prop in patch.EnumerateObject())
        {
            var pi = typeof(AppSettings).GetProperties().FirstOrDefault(p => string.Equals(p.Name, prop.Name, StringComparison.OrdinalIgnoreCase));
            if (pi is null || !pi.CanWrite || HostOnlySettings.Contains(pi.Name)) throw new InvalidOperationException("Setting not allowed: " + prop.Name);
            if (pi.PropertyType.IsEnum && (prop.Value.ValueKind != JsonValueKind.String || !Enum.TryParse(pi.PropertyType, prop.Value.GetString(), true, out _)))
                throw new InvalidOperationException("Invalid value for " + prop.Name);
            var value = JsonSerializer.Deserialize(prop.Value.GetRawText(), pi.PropertyType, JsonOpts);
            pi.SetValue(s, value);
        }
    }

    private object Components()
    {
        string? Ver(string exe, string args)
        {
            try
            {
                var psi = new ProcessStartInfo(exe, args) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
                using var p = Process.Start(psi)!;
                var o = p.StandardOutput.ReadToEnd().Trim();
                return p.WaitForExit(8000) ? o : null;
            }
            catch { return null; }
        }
        string? webview = null;
        try { webview = CoreWebView2Environment.GetAvailableBrowserVersionString(); } catch { }
        var npm = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "nodejs", "npm.cmd");
        return new
        {
            os = Environment.OSVersion.VersionString, arch = System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString(),
            supported = Environment.OSVersion.Version.Build >= 22000 && System.Runtime.InteropServices.RuntimeInformation.OSArchitecture == System.Runtime.InteropServices.Architecture.X64,
            webview2 = webview,
            node = Ver("node", "--version"),
            npm = File.Exists(npm) ? Ver("cmd.exe", "/c npm --version") : Ver("cmd.exe", "/c npm --version"),
            git = Ver("git", "--version"),
            notepadpp = Coordinator.FindNotepadPlusPlus(_c.Settings.NotepadPlusPlusPath),
            claudeInstalls = ClaudeLocator.FindAll(_c.Settings.ClaudePath).Select(i => { _offeredExecutables.Add(i.Path); return ClaudeLocator.Probe(i); }).ToList(),
            selected = _c.Claude,
            capabilities = _c.Capabilities,
            inherited = LaunchBuilder.InheritedCustomizations(_c.ActiveAccountId is { } id && _c.GetAccount(id) is { Kind: not AccountKind.ExistingLogin } acc ? acc.ConfigDir : null),
        };
    }

    private object? ResolveFileLink(string missionId, string text)
    {
        var r = _c.ResolveFileLink(missionId, text);
        if (r is null) return null;
        if (r.Ambiguous is not null) return new { ambiguous = r.Ambiguous };
        if (r.None) return new { none = true, message = "No change to this file was recorded for this session." };
        if (r.OpenId is { } id)
        {
            OpenDiffWindow(id, missionId, r.Line, exact: false);
            return new { opened = id };
        }
        return new { path = r.Path, choose = r.Choose!.Select(c => new { c.Id, c.At, c.Added, c.Removed, c.Attribution, latest = c.Id == r.Choose![0].Id }).ToList() };
    }

    private object DiffFor(long changeId)
    {
        var c = _c.History.Get(changeId);
        if (c is null) return new { expired = true, message = "This version expired or is unavailable." };
        if (BoundAccountId is not null && c.AccountId != BoundAccountId) throw new UnauthorizedAccessException("Different account.");
        var (_, _, diff, missing) = _c.History.DiffFor(c);
        var m = c.MissionId is null ? null : _c.GetMission(c.MissionId);
        var versions = c.MissionId is null ? [] : _c.History.FileVersions(c.MissionId, c.Path);
        var idx = versions.FindIndex(v => v.Id == c.Id);
        return new
        {
            change = c, mission = m is null ? null : new { m.Id, m.Title, m.TabNumber }, account = _c.GetAccount(c.AccountId)?.Alias,
            lines = diff.Lines.Select(l => new { op = l.Op.ToString(), l.Text, l.OldNo, l.NewNo, em = l.Emphasis is { } e ? new[] { e.Start, e.End } : null }),
            truncated = diff.Truncated, reason = diff.Reason, missing, added = diff.Added, removed = diff.Removed,
            index = idx, total = versions.Count, prev = idx > 0 ? versions[idx - 1].Id : (long?)null, next = idx >= 0 && idx < versions.Count - 1 ? versions[idx + 1].Id : (long?)null,
            hunks = diff.Hunks(0).Count,
        };
    }

    private object RestorePreview(long changeId, int? hunk, List<int>? lines = null, bool whole = false)
    {
        var c = _c.History.Get(changeId);
        if (c is null) return new { canApply = false, reason = "This version expired." };
        var p = _c.GetProject(c.ProjectId)!;
        if (p.OwnerAccountId != c.AccountId || p.OwnerGeneration != c.OwnerGeneration)
            return new { canApply = false, reason = "Ownership changed since this change. Restore is disabled." };
        var pv = _c.History.PreviewRestore(c, p.Path, hunk, lines, whole);
        var d = LineDiff.Compute(pv.Current, pv.Proposed);
        return new
        {
            pv.CanApply, pv.Reason, pv.CurrentHash, pv.Scope, pv.Conflicts, pv.Path,
            lines = d.Lines.Select(l => new { op = l.Op.ToString(), l.Text, l.OldNo, l.NewNo }),
        };
    }

    private object RestoreSets(string missionId, int skip = 0)
    {
        var all = _c.History.ForSet(missionId, null);
        var groups = all.Where(c => c.PromptId is not null).GroupBy(c => c.PromptId!).OrderByDescending(g => g.First().At).ToList();
        var prompts = groups.Skip(Math.Max(0, skip)).Take(30)
            .Select(g => new { promptId = g.Key, at = g.First().At, files = g.Select(c => c.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                added = g.Sum(c => c.Added), removed = g.Sum(c => c.Removed), preview = _c.PromptPreview(g.Key) }).ToList();
        var more = groups.Count > skip + prompts.Count;
        return new { prompts, more, nextSkip = skip + prompts.Count, sessionFiles = all.Select(c => c.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() };
    }

    private (Project? P, List<(ChangeRecord Net, Core.History.RestorePreview Preview)> Items, string? Error) BuildSet(string missionId, string? promptId)
    {
        var set = _c.History.ForSet(missionId, promptId);
        if (set.Count == 0) return (null, [], "No restorable changes in this selection.");
        var p = _c.GetProject(set[0].ProjectId)!;
        if (set.Any(c => p.OwnerAccountId != c.AccountId || p.OwnerGeneration != c.OwnerGeneration))
            return (p, [], "Ownership changed since some of these changes. Restore is disabled.");
        return (p, _c.History.PreviewRestoreSet(set, p.Path), null);
    }

    private object RestoreSetPreview(string missionId, string? promptId)
    {
        var (_, items, error) = BuildSet(missionId, promptId);
        if (error is not null) return new { canApply = false, reason = error, files = Array.Empty<object>() };
        var files = items.Select(i =>
        {
            var d = LineDiff.Compute(i.Preview.Current, i.Preview.Proposed);
            return new { i.Preview.Path, i.Preview.CanApply, i.Preview.Reason, i.Preview.Scope, i.Preview.CurrentHash, added = d.Added, removed = d.Removed, unchanged = d.Added + d.Removed == 0 && i.Preview.Scope != "delete-file" };
        }).ToList();
        var blocked = files.Where(f => !f.CanApply).ToList();
        return new
        {
            canApply = files.Count > 0 && blocked.Count == 0,
            reason = files.Count == 0 ? "Nothing to undo: the files already match." : blocked.Count > 0 ? $"{blocked.Count} file(s) cannot be restored automatically; nothing will change until they are resolved." : null,
            files,
        };
    }

    private object RestoreSetApply(string missionId, string? promptId, Dictionary<string, string?> hashes)
    {
        var (p, items, error) = BuildSet(missionId, promptId);
        if (error is not null) return OpResult.Fail(error);
        if (items.Count == 0 || items.Any(i => !i.Preview.CanApply)) return OpResult.Fail("Some files cannot be restored. Review the preview again.");
        foreach (var i in items)
            if (!hashes.TryGetValue(i.Preview.Path, out var h) || h != i.Preview.CurrentHash)
                return OpResult.Fail($"{i.Preview.Path} changed after the preview. Review again.");
        if (hashes.Count != items.Count) return OpResult.Fail("The set of files changed after the preview. Review again.");
        var expires = DateTimeOffset.UtcNow.AddHours(_c.Settings.RetentionHours);
        var done = new List<(string Path, string? Recovery)>();
        foreach (var i in items)
        {
            var (ok, msg, recovery) = _c.History.ApplyRestore(i.Preview, p!.Path, i.Net, expires);
            if (!ok)
            {
                var unrolled = done.AsEnumerable().Reverse().Where(x => !_c.History.RevertRestore(i.Net.AccountId, p.Path, x.Path, x.Recovery)).Select(x => x.Path).ToList();
                _c.RescanProject(p.Id);
                return OpResult.Fail(unrolled.Count == 0
                    ? $"Stopped at {i.Preview.Path}: {msg} Nothing was changed: the {done.Count} file(s) restored before it were put back."
                    : $"Stopped at {i.Preview.Path}: {msg} These files could not be put back and are restored: {string.Join(", ", unrolled)}. Each restore can be undone from the timeline.");
            }
            done.Add((i.Preview.Path, recovery));
        }
        _c.RescanProject(p!.Id);
        return OpResult.Success(message: $"Restored {done.Count} file(s). Each restoration can be undone from the timeline.");
    }

    private object RestoreApply(long changeId, int? hunk, string? currentHash, List<int>? lines = null, bool whole = false)
    {
        var c = _c.History.Get(changeId);
        if (c is null) return OpResult.Fail("This version expired.");
        var p = _c.GetProject(c.ProjectId)!;
        if (p.OwnerAccountId != c.AccountId || p.OwnerGeneration != c.OwnerGeneration) return OpResult.Fail("Ownership changed. Restore is disabled.");
        var pv = _c.History.PreviewRestore(c, p.Path, hunk, lines, whole);
        if (pv.CurrentHash != currentHash) return OpResult.Fail("The file changed after the preview. Review again.");
        var (ok, msg, _) = _c.History.ApplyRestore(pv, p.Path, c, DateTimeOffset.UtcNow.AddHours(_c.Settings.RetentionHours));
        _c.RescanProject(p.Id);
        return ok ? OpResult.Success(message: msg) : OpResult.Fail(msg);
    }

    public void OpenDiffWindow(long changeId, string missionId, int? line = null, bool exact = true)
    {
        var m = _c.GetMission(missionId);
        var accountId = m?.AccountId ?? _c.ActiveAccountId ?? "";
        _owner.Dispatcher.BeginInvoke(() =>
        {
            var w = new DiffWindow(_c, accountId, changeId, missionId, line, exact);
            if (_owner is MainWindow main) main.TrackChild(w);
            w.Show();
        });
    }

    public void Dispose()
    {
        _disposed = true;
        _flush.Stop();
        _stateTimer.Stop();
        _c.StateChanged -= OnStateChanged;
        _c.TerminalOutput -= OnTerminalOutput;
        _c.TerminalExited -= OnTerminalExited;
        _c.Toast -= OnToast;
        _c.NavigateSuggestion -= OnNavigate;
        _c.DraftChanged -= OnDraftChanged;
        _c.ChangeRecorded -= OnChange;
        _web.WebMessageReceived -= OnMessage;
    }
}
