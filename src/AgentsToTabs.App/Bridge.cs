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
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Providers;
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
    private (string Token, string Folder)? _lastExport;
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
    public string? BoundMissionId { get; init; }
    public string? BoundViewId { get; init; }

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
            _c.SignInLine += OnSignInLine;
            _c.SignInEnded += OnSignInEnded;
            _c.SignInBrowser += OnSignInBrowser;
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

    private object ThemeOnly() => new { settings = new { theme = _c.Settings.Theme, amberWorkspace = _c.Settings.AmberWorkspace, reducedMotion = _c.Settings.ReducedMotion } };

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
    private void OnSignInLine(string accountId, string line) => _owner.Dispatcher.BeginInvoke(() => { if (_isMain) Post(new { t = "signin", accountId, line }); });
    private void OnSignInBrowser(string accountId, string url) => _owner.Dispatcher.BeginInvoke(() =>
    {
        if (!_isMain || ExternalLinks.Allowed(url) is not { } safe) return;
        try { Process.Start(new ProcessStartInfo(safe) { UseShellExecute = true }); } catch { }
    });

    private void OnSignInEnded(string accountId, bool ok, string message) => _owner.Dispatcher.BeginInvoke(() => { if (_isMain) Post(new { t = "signinEnd", accountId, ok, message }); });
    private void OnToast(Notice n) => _owner.Dispatcher.BeginInvoke(() => { if (n.AccountId == _c.ActiveAccountId) Post(new { t = "toast", notice = n }); });
    private void OnNavigate(string missionId, string message) => _owner.Dispatcher.BeginInvoke(() => { if (_c.ActiveAccountId is { } acc && _c.BelongsTo(acc, "mission", missionId)) Post(new { t = "navigate", missionId, message }); });
    private void OnDraftChanged(string draftId) => _owner.Dispatcher.BeginInvoke(() => { if (_c.ActiveAccountId is { } acc && _c.BelongsTo(acc, "draft", draftId)) Post(new { t = "draftChanged", draftId }); });
    private void OnChange(ChangeRecord c) => _owner.Dispatcher.BeginInvoke(() =>
    {
        if (BoundAccountId is not null && c.AccountId != BoundAccountId) return;
        if (BoundAccountId is null && c.AccountId != _c.ActiveAccountId) return;
        Post(new { t = "change", change = c });
    });

    private readonly Dictionary<string, TaskCompletionSource<bool>> _flushes = new();

    public async Task<bool> FlushDraftsAsync(TimeSpan timeout)
    {
        var token = Guid.NewGuid().ToString("N");
        var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_flushes) _flushes[token] = tcs;
        Post(new { t = "flushDrafts", token });
        var done = await Task.WhenAny(tcs.Task, Task.Delay(timeout));
        lock (_flushes) _flushes.Remove(token);
        return done == tcs.Task && tcs.Task.Result;
    }

    private Task<bool> FlushBeforeSwitchAsync() => _isMain ? FlushDraftsAsync(TimeSpan.FromSeconds(3)) : Task.FromResult(true);

    private const string UnsavedDraftsMessage = "A draft could not be saved. Your text is still in the editor. Try again once saving works; nothing was switched.";

    private void FlushAcknowledged(string token, bool ok)
    {
        lock (_flushes) if (_flushes.Remove(token, out var t)) t.TrySetResult(ok);
    }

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
            var accountAtRequest = _c.ActiveAccountId;
            try { result = RequestSchema.Missing(name, args) is { } missing ? OpResult.Fail($"This request is missing {missing}. Nothing was changed.") : await Handle(name, args); }
            catch (Exception ex)
            {
                result = null;
                error = "Something went wrong. Details are in the diagnostic log.";
                App.Log("bridge:" + name, ex);
            }
            if (id != 0)
            {
                if (_isMain && !RequestSchema.SwitchesAccount(name) && accountAtRequest != _c.ActiveAccountId)
                {
                    Post(new { t = "res", id, ok = false, error = "The account changed while this was loading. Nothing from the other account is shown.", stale = true });
                    return;
                }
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
    private static Dictionary<string, string>? Choices(JsonElement a) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty("choices", out var v) && v.ValueKind == JsonValueKind.Object
            ? v.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String && p.Value.GetString() is "mine" or "new").ToDictionary(p => p.Name, p => p.Value.GetString()!)
            : null;

    private static List<ReviseAnswer> ReviseAnswers(JsonElement a) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty("answers", out var v) && v.ValueKind == JsonValueKind.Array
            ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object).Select(x => new ReviseAnswer(S(x, "question"), S(x, "answer"))).Take(RevisePrompt.MaxAnswers + 1).ToList()
            : [];

    private static long? LN(JsonElement a, string n) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var l) ? l : null;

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

    private readonly ConcurrentDictionary<string, bool> _offeredExecutables = new(StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> HostOnlySettings = new(StringComparer.OrdinalIgnoreCase)
    {
        nameof(AppSettings.ClaudePath), nameof(AppSettings.CodexPath), nameof(AppSettings.NotepadPlusPlusPath), nameof(AppSettings.OnboardingComplete), nameof(AppSettings.HiddenSessionIds),
        nameof(AppSettings.TurboRiskAccepted), nameof(AppSettings.CheckUpdates), nameof(AppSettings.SkippedVersions),
    };

    private bool ConfirmNative(string title, string text) =>
        System.Windows.MessageBox.Show(_owner, text, title, System.Windows.MessageBoxButton.OKCancel, System.Windows.MessageBoxImage.Warning, System.Windows.MessageBoxResult.Cancel) == System.Windows.MessageBoxResult.OK;

    private static readonly HashSet<string> Unscoped = ["finder.open", "finder.remove", "finder.summary", "session.undoDelete", "risk.accept", "updates.check", "updates.skip", "updates.dismiss", "updates.install", "updates.setAuto", "accounts.switch", "accounts.remove", "accounts.removalPlan", "accounts.confirmBilling", "reclaim", "state", "theme", "drafts.flushed", "spelling.import", "spelling.export", "spelling.clear"];

    private string? Guard(string name, JsonElement a)
    {
        if (Unscoped.Contains(name) || a.ValueKind != JsonValueKind.Object) return null;
        var acc = _isMain ? _c.ActiveAccountId : BoundAccountId ?? _c.ActiveAccountId;
        if (acc is null) return name.StartsWith("accounts.") || name.StartsWith("onboarding") || name.StartsWith("components") || name.StartsWith("settings") || name.StartsWith("updates") || name is "risk.accept" or "pickFolder" or "openExternal" or "hide" or "exit" ? null : "Add an account first.";
        foreach (var (arg, kind) in Owned)
            if (SN(a, arg) is { Length: > 0 } id && !(name == "removeWait" && arg == "onMissionId" && id.StartsWith(Dependencies.LeftBehind + "-", StringComparison.Ordinal))
                && !_c.BelongsTo(acc, kind, id)) return "This item belongs to another account or no longer exists.";
        if (L(a, "changeId") is var ch && ch != 0 && !_c.BelongsTo(acc, "change", ch.ToString())) return "This change belongs to another account or expired.";
        if (!Coordinator.MissionMutations.Contains(name)) return null;
        var target = _c.MissionOf(SN(a, "missionId"), SN(a, "draftId"), SN(a, "queueId"), a.TryGetProperty("changeId", out var chProp) && chProp.TryGetInt64(out var chId) ? chId : null, SN(a, "checkpointId"));
        if (_isMain) return _c.MutationProblem(acc, name, target, SN(a, "viewId"));
        if (BoundMissionId is null) return "Open this from the session's tab to change files.";
        if (SN(a, "missionId") is { } asked && asked != BoundMissionId) return "This window belongs to another session. Nothing was changed.";
        return _c.MutationProblem(acc, name, BoundMissionId, BoundViewId);
    }

    private async Task<object?> Handle(string name, JsonElement a)
    {
        if (!_isMain && !(name.StartsWith("diff") || name is "fileVersions" or "sessionChanges" or "restorePreview" or "restoreApply" or "markReviewed" or "clipboard.write" or "clipboard.read" or "closeWindow" or "liveChanges" or "state" or "theme"))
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
            case "answer": return _c.AnswerAsk(S(a, "missionId"), S(a, "viewId"), L(a, "leaseGen"), SN(a, "opId") ?? Guid.NewGuid().ToString("N"), S(a, "requestId"), B(a, "allow"), a.TryGetProperty("answers", out var answers) ? answers : default, SN(a, "message"), B(a, "session"));
            case "history": return await Task.Run(() => _c.ConversationHistory(S(a, "missionId")));
            case "setModel": return await _c.SetModel(S(a, "missionId"), SN(a, "model"));
            case "accounts.rename": return _c.RenameAccount(S(a, "accountId"), S(a, "alias"));
            case "accounts.setKey": return _c.ReplaceApiKey(S(a, "accountId"), S(a, "apiKey"));
            case "accounts.openLogin":
            {
                var id = S(a, "accountId");
                if (_c.GetAccount(id)?.Kind != AccountKind.ExistingLogin || _c.Claude?.Path is not { } cli)
                    return OpResult.Fail("Choose the regular Claude Code login and check that Claude Code is installed.");
                if (!ConfirmNative("Sign in with Claude Code", "Open Claude Code to sign in? This also changes the login used outside Agents To Tabs."))
                    return OpResult.Fail("Sign-in canceled.");
                var login = new ProcessStartInfo(cli) { UseShellExecute = false, WorkingDirectory = Path.GetTempPath(), ArgumentList = { "auth", "login" } };
                foreach (var key in LaunchBuilder.SanitizedVariables) login.Environment.Remove(key);
                login.Environment.Remove("NODE_OPTIONS");
                using var external = Process.Start(login);
                return external is null ? OpResult.Fail("Could not open Claude Code.") : OpResult.Success();
            }
            case "accounts.authStatus": return await _c.AuthStatusAsync(S(a, "accountId"));
            case "accounts.signin": return _c.StartSignIn(S(a, "accountId"), SN(a, "method") ?? "claudeai");
            case "accounts.signinInput": return _c.SignInInput(S(a, "accountId"), S(a, "text"));
            case "accounts.signinCancel": return _c.CancelSignIn(S(a, "accountId"));
            case "accounts.signinLines": return _c.SignInLines(S(a, "accountId"));
            case "heartbeat": _c.Heartbeat(S(a, "viewId")); return null;
            case "activate": return _c.ActivateView(S(a, "viewId"));
            case "reorder": return _c.ReorderTabs(SL(a, "viewIds"));
            case "layout": return _c.UpdateViewLayout(S(a, "viewId"), DN(a, "editorHeight"), BN(a, "changesOpen"), DN(a, "changesWidth"), SN(a, "focus"));

            case "finder.search":
            {
                var activeAccount = _c.ActiveAccountId;
                return await Task.Run(() =>
                {
                    var results = _c.Search(activeAccount, S(a, "query"), SN(a, "filter") ?? "all", out var unverified);
                    return (object)new { results, unverified };
                });
            }
            case "finder.remove": return _c.DeleteSession(S(a, "kind"), S(a, "id"));
            case "session.undoDelete": return _c.UndoSessionDelete(S(a, "token"));
            case "risk.accept": return _c.AcceptRisk(S(a, "kind"));
            case "updates.restore":
                _c.RestoreUpdate(S(a, "component"));
                goto case "updates.check";
            case "updates.check":
                await UpdateProbe.RunAsync(_c);
                if (_c.UpdateFailures.Length > 0) return OpResult.Fail("Could not check " + string.Join(", ", _c.UpdateFailures) + ". Check your connection and retry.");
                return OpResult.Success(message: _c.Updates.Count == 0 ? "No new updates to show." : "Updates available.");
            case "updates.skip": return _c.SkipUpdate(S(a, "component"), S(a, "version"));
            case "updates.dismiss": _c.DismissUpdate(S(a, "component")); return OpResult.Success();
            case "updates.install": return UpdateProbe.Install(_c, S(a, "component"));
            case "updates.setAuto": return _c.SetAutoUpdateCheck(B(a, "on"), B(a, "acceptRisk"));
            case "finder.summary": return _isMain ? await Task.Run(() => _c.SessionSummary(S(a, "kind"), S(a, "id"))) : null;
            case "finder.open":
            {
                var target = S(a, "accountId");
                var switched = false;
                if (target != _c.ActiveAccountId)
                {
                    if (!await FlushBeforeSwitchAsync()) return OpResult.Fail(UnsavedDraftsMessage);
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
                if (_isMain && !B(a, "noCopy") && await Task.Run(() => _c.CopyOffer(Acc, S(a, "folder"))) is { } top)
                {
                    var (copyPath, copyBranch) = _c.PlanCopy(top);
                    var pick = System.Windows.MessageBox.Show(_owner,
                        $"Another session is already working in this folder.\n\nYes: give this session its own copy. Agents To Tabs runs\n  git worktree add -b {copyBranch} \"{copyPath}\"\nYour folder and branch stay as they are.\n\nNo: work in the same folder.",
                        "Separate copy for this session?", System.Windows.MessageBoxButton.YesNoCancel, System.Windows.MessageBoxImage.Question, System.Windows.MessageBoxResult.Cancel);
                    if (pick == System.Windows.MessageBoxResult.Cancel) return OpResult.Cancelled("No session was started.");
                    if (pick == System.Windows.MessageBoxResult.Yes)
                        return await Task.Run(() => _c.NewSessionInCopy(Acc, top, copyPath, copyBranch, E(a, "priority", Priority.Normal), null, SN(a, "title"), folder: S(a, "folder")));
                }
                return _c.NewSession(Acc, S(a, "folder"), E(a, "priority", Priority.Normal), SN(a, "mode") is { } md && Enum.TryParse<PermissionMode>(md, true, out var pm) && Enum.IsDefined(pm) ? pm : null, SN(a, "title"));
            case "openMission": return _c.OpenMission(S(a, "missionId"), B(a, "mirror"), !(a.TryGetProperty("start", out var startProp) && startProp.ValueKind == JsonValueKind.False));
            case "resumeExternal": return _c.ResumeExternal(Acc, S(a, "sessionId"));
            case "queryClose": return _c.QueryClose(S(a, "viewId"));
            case "close": return await _c.CloseView(S(a, "viewId"), SN(a, "choice") ?? "auto");
            case "reopenClosed": return _c.ReopenClosed();
            case "rename": return _c.Rename(S(a, "missionId"), S(a, "title"));
            case "note": return _c.SetNote(S(a, "missionId"), SN(a, "note"));
            case "memo.start":
                if (!_isMain) return OpResult.Fail("Record memos from the main window.");
                return MemoRecorder.Start(S(a, "missionId")) ? OpResult.Success() : OpResult.Fail("The microphone could not start. Check that a microphone is connected and that Windows lets desktop apps use it (Settings › Privacy › Microphone).");
            case "memo.stop":
            {
                if (B(a, "cancel")) { if (MemoRecorder.RecordingFor == S(a, "missionId")) MemoRecorder.Cancel(); return OpResult.Success(); }
                var wav = MemoRecorder.Stop(S(a, "missionId"), Path.Combine(_c.Paths.Root, "memos", "tmp"));
                return _c.SaveMemo(S(a, "missionId"), wav);
            }
            case "memo.play":
            {
                if (B(a, "stop")) { MemoRecorder.StopPlaying(); return OpResult.Success(); }
                if (!_isMain) return OpResult.Fail("Play memos from the main window.");
                if (_c.ReadMemo(S(a, "missionId")) is not { } wav) return OpResult.Fail("This memo could not be read.");
                MemoRecorder.Play(wav);
                return OpResult.Success(data: Coordinator.WaveSeconds(wav));
            }
            case "memo.delete": return _c.DeleteMemo(S(a, "missionId"));
            case "dictate": return _isMain && Dictation.StartVoiceTyping() ? OpResult.Success() : OpResult.Fail("Windows voice typing did not start. Press Win+H yourself, or turn it on in Windows Settings.");
            case "attention": if (_isMain) Attention.Signal(_owner, S(a, "kind")); return null;
            case "priority": return _c.SetPriority(S(a, "missionId"), E(a, "priority", Priority.Normal));
            case "pin": return _c.SetPinned(S(a, "missionId"), B(a, "pinned"));
            case "mode": return await _c.SetMode(S(a, "missionId"), E(a, "mode", PermissionMode.Project));
            case "complete": return _c.MarkComplete(S(a, "missionId"), SN(a, "note"), B(a, "override"));
            case "reopenMission": return _c.Reopen(S(a, "missionId"));
            case "waitFor": return _c.WaitFor(S(a, "missionId"), S(a, "onMissionId"));
            case "removeWait": return _c.RemoveWait(S(a, "missionId"), S(a, "onMissionId"));
            case "archive": return _c.DeleteSession("mission", S(a, "missionId"));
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
            case "draftConflict": return _c.DraftConflictParts(S(a, "draftId"));
            case "drafts.flushed": FlushAcknowledged(S(a, "token"), BN(a, "ok") == true); return OpResult.Success();
            case "submit": return _c.Submit(S(a, "viewId"), L(a, "leaseGen"), S(a, "text"), SN(a, "draftId"), B(a, "correction"), SL(a, "attachments"));
            case "attach.add": return _c.AddAttachment(S(a, "missionId"), SN(a, "data"));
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
            case "external.confirmClosed": return _c.ConfirmExternalClosed(S(a, "missionId"));
            case "provider.recheck": return _c.RecheckProvider(Acc);
            case "retryStart": return await Task.Run(() => _c.RetryStart(S(a, "missionId")));
            case "stopEdit.resume": return _c.ResumeAfterStopEdit(S(a, "missionId"));
            case "stopEdit.cancel": return _c.CancelCorrection(S(a, "missionId"));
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
                var (list, more) = _c.History.Page(projectId is null ? missionId ?? "" : null, projectId, Acc, LN(a, "before"), LN(a, "after"), IN(a, "limit") ?? 200);
                return new
                {
                    items = list.Select(c => new { c.Id, c.Path, c.OldPath, c.Kind, c.Attribution, c.MissionId, c.PromptId, c.At, c.Added, c.Removed, c.Evidence, c.Reviewed, tab = c.MissionId is null ? null : _c.GetMission(c.MissionId)?.TabNumber }).ToList(),
                    more,
                };
            }
            case "liveChanges": return ToggleLiveChanges(S(a, "missionId"), SN(a, "viewId"), B(a, "close"));
            case "closeWindow":
                if (!_isMain) await _owner.Dispatcher.InvokeAsync(_owner.Close);
                return null;
            case "openChange":
                OpenDiffWindow(L(a, "changeId"), S(a, "missionId"), SN(a, "viewId"));
                return null;
            case "resolveFileLink": return ResolveFileLink(S(a, "missionId"), S(a, "text"), SN(a, "viewId"));
            case "diff": return await Task.Run(() => DiffFor(L(a, "changeId")));
            case "fileVersions":
                return await Task.Run(() => _c.History.FileVersions(S(a, "missionId"), S(a, "path")).Select(c => new { c.Id, c.At, c.Added, c.Removed, c.Kind }).ToList());
            case "sessionChanges":
                return await Task.Run(() => _c.History.ForMission(S(a, "missionId"), -1).Where(c => c.Attribution == "confirmed")
                    .Select(c => new { c.Id, c.Path, c.At, c.Added, c.Removed, c.Kind }).ToList());
            case "restorePreview": return await Task.Run(() => RestorePreview(L(a, "changeId"), IN(a, "hunk"), IL(a, "lines"), B(a, "whole")));
            case "restoreApply": return await Task.Run(() => _c.RestoreChange(L(a, "changeId"), IN(a, "hunk"), SN(a, "currentHash"), IL(a, "lines"), B(a, "whole")));
            case "restore.recover": { var recoverAccount = Acc; return await Task.Run(() => _c.ResolveInterruptedRestore(S(a, "journalId"), B(a, "finish"), recoverAccount)); }
            case "restoreSets": return await Task.Run(() => RestoreSets(S(a, "missionId"), IN(a, "skip") ?? 0));
            case "checkpoint.create": return await Task.Run(() => _c.CreateCheckpoint(S(a, "missionId"), SN(a, "name") ?? "", SL(a, "paths")));
            case "checkpoint.list": return await Task.Run(() => _c.ListCheckpoints(S(a, "missionId")));
            case "checkpoint.preview": return await Task.Run(() => CheckpointPreview(S(a, "checkpointId")));
            case "checkpoint.apply": return await Task.Run(() => _c.ApplyCheckpoint(S(a, "checkpointId"), SD(a, "hashes")));
            case "restoreSet.preview": return await Task.Run(() => RestoreSetPreview(S(a, "missionId"), SN(a, "promptId")));
            case "restoreSet.apply":
                var hashes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                if (a.TryGetProperty("hashes", out var hv) && hv.ValueKind == JsonValueKind.Object)
                    foreach (var kv in hv.EnumerateObject()) hashes[kv.Name] = kv.Value.ValueKind == JsonValueKind.String ? kv.Value.GetString() : null;
                return await Task.Run(() => _c.ApplyRestoreSet(S(a, "missionId"), SN(a, "promptId"), hashes));
            case "markReviewed": _c.History.MarkReviewed(L(a, "changeId")); return null;
            case "rescan": _c.RescanProject(S(a, "projectId")); return null;

            case "accounts.add":
            {
                var provider = E(a, "provider", ProviderId.ClaudeCode);
                var addKind = E(a, "kind", AccountKind.Subscription);
                if (addKind == AccountKind.ApiKey && (provider == ProviderId.Codex ? Coordinator.CodexKeyProblem(SN(a, "apiKey")) : Coordinator.ApiKeyProblem(SN(a, "apiKey"))) is { } keyProblem) return OpResult.Fail(keyProblem);
                return _c.AddAccount(addKind, S(a, "alias"), SN(a, "apiKey"), provider);
            }
            case "accounts.switch":
                if (S(a, "accountId") != _c.ActiveAccountId && !await FlushBeforeSwitchAsync()) return OpResult.Fail(UnsavedDraftsMessage);
                var sw = _c.SwitchAccount(S(a, "accountId"));
                if (sw.Ok && _owner is MainWindow mw) await mw.OnAccountSwitched();
                return sw;
            case "accounts.remove": return _c.RemoveAccount(S(a, "accountId"), B(a, "removeCredentials"));
            case "accounts.removalPlan": return _c.PlanRemoval(S(a, "accountId"));
            case "projects.release":
            {
                var projectId = S(a, "projectId");
                var owner = Acc;
                var impact = _c.PreviewRelease(projectId, owner);
                if (impact == null) return OpResult.Fail("You no longer own this project.");
                if (!ConfirmNative("Release project", $"Release {_c.GetProject(projectId)?.Path}?\n\nArchive {impact.Sessions} sessions, cancel {impact.Messages} queued messages and remove {impact.Grants} permissions. Files stay in place. This cannot be undone."))
                    return OpResult.Fail("Project kept.");
                return _c.ReleaseProject(projectId, owner, impact.Stamp);
            }
            case "accounts.confirmBilling": return _c.ConfirmBilling(S(a, "accountId"), a.TryGetProperty("revision", out var rv) && rv.TryGetInt64(out var rev) ? rev : null);
            case "usage.refresh": return await _c.RefreshAccountUsageAsync(S(a, "accountId"));
            case "usage.answer": return _c.AnswerUsage(Acc, S(a, "answer"), B(a, "autoResume"), SN(a, "decisionId"));

            case "handover.prepare": return _c.PrepareHandover(S(a, "projectId"), SL(a, "missionIds"), Choices(a));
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
            case "transfer.prepare": return _c.PrepareTransfer(S(a, "projectId"), SN(a, "destAccountId"), SL(a, "missionIds"), B(a, "reviewed"), Choices(a));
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

            case "clipboard.read":
                try { return System.Windows.Clipboard.ContainsText() ? System.Windows.Clipboard.GetText() : ""; }
                catch (Exception ex) { return OpResult.Fail("Clipboard unavailable: " + ex.Message); }
            case "clipboard.readImage":
                try
                {
                    if (!System.Windows.Clipboard.ContainsImage()) return null;
                    var img = System.Windows.Clipboard.GetImage();
                    if (img is null) return null;
                    var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
                    enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(img));
                    using var ms = new MemoryStream();
                    enc.Save(ms);
                    if (ms.Length > 5 * 1024 * 1024) return OpResult.Fail("The image is larger than 5 MB.");
                    return new { mediaType = "image/png", data = Convert.ToBase64String(ms.ToArray()), width = img.PixelWidth, height = img.PixelHeight };
                }
                catch (Exception ex) { return OpResult.Fail("Clipboard unavailable: " + ex.Message); }
            case "notices.read": _c.MarkNoticesRead(); return null;
            case "notices.clear": { var removed = _c.ClearNotices(); return OpResult.Success(message: removed == 0 ? "Nothing to clear. Decisions still waiting stay." : $"Cleared {removed} notification{(removed == 1 ? "" : "s")}. Decisions still waiting stay."); }
            case "notices.resolve": _c.ResolveNotice(S(a, "id")); return null;

            case "settings.layout":
            {
                int? Coordinate(string name) => a.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var value) ? value : null;
                _c.SaveLayout(S(a, "section"), (int)L(a, "width"), (int)L(a, "height"), Coordinate("left"), Coordinate("top"));
                return null;
            }
            case "settings.startup":
                return App.Current.RetryStartup() ? OpResult.Success() : OpResult.Fail("Windows could not register startup. Check your Windows permissions.");
            case "settings.resetGroup":
            {
                var group = S(a, "section");
                if (!ConfirmNative("Reset section", Coordinator.ResetGroupPrompt(group))) return OpResult.Cancelled("Nothing changed.");
                return _c.ResetGroup(group);
            }
            case "settings.update":
                var patch = a.TryGetProperty("patch", out var pv) ? pv : default;
                var trial = Json.Clone(_c.Settings);
                try { ApplyPatch(trial, patch); }
                catch (Exception ex) when (ex is InvalidOperationException or JsonException or NotSupportedException) { return OpResult.Fail("That setting cannot be changed here."); }
                if (Coordinator.PreferenceProblem(trial) is { } problem) return OpResult.Fail(problem);
                if (trial.RetentionHours < _c.Settings.RetentionHours && !ConfirmNative("Shorten history", $"Cleanup permanently removes versions older than {trial.RetentionHours} hours. Continue?")) return OpResult.Cancelled("History length unchanged.");
                if (trial.DefaultMode == PermissionMode.Turbo && _c.Settings.DefaultMode != PermissionMode.Turbo && !_c.Settings.TurboRiskAccepted)
                    return new OpResult(false, "Accept the Turbo risks first.", null, new { needsWaiver = true });
                _c.UpdateSettings(s => ApplyPatch(s, patch));
                return OpResult.Success();
            case "spelling.clear":
                {
                    var words = _c.Settings.SpellingWords.Count; var ignored = _c.Settings.IgnoredIssues.Count;
                    if (words + ignored == 0) return OpResult.Success(message: "Nothing to clear.");
                    if (!ConfirmNative("Clear dictionary", $"Remove {words} word(s) from your dictionary and show {ignored} ignored item(s) again? This cannot be undone. Export words first to keep a copy.")) return OpResult.Cancelled("Nothing was cleared.");
                    return _c.ClearSpellingLists();
                }
            case "settings.reset":
                if (!Coordinator.Editable(S(a, "name")) || HostOnlySettings.Contains(S(a, "name"))) return OpResult.Fail("That setting cannot be changed here.");
                if (S(a, "name").Equals("excludePatterns", StringComparison.OrdinalIgnoreCase) && !ConfirmNative("Reset exclusions", "Replace the list with the default folders? Custom folders may be recorded again.")) return OpResult.Cancelled("Folder list unchanged.");
                return OpResult.Success(data: _c.ResetSetting(S(a, "name")));
            case "settings.resetAll":
                if (!ConfirmNative("Reset all settings", "Agents To Tabs will put every setting back to its default.\n\nKept: accounts, tabs, drafts, history, the chosen Claude Code and Notepad++, your dictionary and ignored spelling items, and Windows startup and recovery choices.")) return OpResult.Cancelled("Nothing was changed.");
                _c.ResetAllSettings();
                return OpResult.Success(message: "All settings are back to their defaults.");
            case "settings.export":
            {
                var sd = new Microsoft.Win32.SaveFileDialog { Title = "Export settings", Filter = "Settings file|*.json", FileName = "AgentsToTabs-settings.json", AddExtension = true };
                if (sd.ShowDialog(_owner) != true) return OpResult.Cancelled("Nothing was exported.");
                try { File.WriteAllText(sd.FileName, _c.ExportSettingsJson()); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return OpResult.Fail("The file could not be written: " + ex.Message); }
                var token = Guid.NewGuid().ToString("N");
                _lastExport = (token, Path.GetDirectoryName(sd.FileName)!);
                return OpResult.Success(token, $"Settings exported to {sd.FileName}. Accounts and keys are not included.");
            }
            case "settings.openExport":
            {
                if (!_isMain || _lastExport is not { } saved || saved.Token != S(a, "token") || !Directory.Exists(saved.Folder))
                    return OpResult.Fail("The export folder is unavailable. Check the saved location.");
                Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { saved.Folder }, UseShellExecute = false });
                return OpResult.Success();
            }
            case "settings.import":
            {
                var od = new Microsoft.Win32.OpenFileDialog { Title = "Import settings", Filter = "Settings file|*.json" };
                if (od.ShowDialog(_owner) != true) return OpResult.Cancelled("Nothing was imported.");
                string text;
                try
                {
                    if (new FileInfo(od.FileName).Length > 256 * 1024) return OpResult.Fail("This file is too large to be a settings file.");
                    text = File.ReadAllText(od.FileName);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return OpResult.Fail("The file could not be read: " + ex.Message); }
                return _c.ImportSettingsJson(text, summary => ConfirmNative("Import settings", summary));
            }
            case "components": return await Task.Run(Components);
            case "components.chooseClaude":
                var path = S(a, "path");
                if (!_offeredExecutables.ContainsKey(path)) return OpResult.Fail("Choose Claude Code from the list or with Choose another….");
                if (!File.Exists(path)) return OpResult.Fail("File not found.");
                if (!Path.GetFileName(path).Equals("claude.exe", StringComparison.OrdinalIgnoreCase) && !ClaudeLocator.FindAll().Any(i => i.Path == path))
                    return OpResult.Fail("Choose a Claude Code executable.");
                var candidate = await Task.Run(() => ClaudeLocator.Best(path));
                if (!string.Equals(candidate?.Path, path, StringComparison.OrdinalIgnoreCase)) return OpResult.Fail("Claude Code could not report its version. Choose a working installation.");
                var previousPath = _c.Settings.ClaudePath;
                _c.UpdateSettings(s => s.ClaudePath = path);
                await Task.Run(_c.DetectClaude);
                if (!string.Equals(_c.Claude?.Path, path, StringComparison.OrdinalIgnoreCase))
                {
                    _c.UpdateSettings(s => s.ClaudePath = previousPath);
                    await Task.Run(_c.DetectClaude);
                    return OpResult.Fail("The selected installation is unavailable. The previous choice was restored.");
                }
                return OpResult.Success();
            case "components.browseClaude":
                var ofd = new Microsoft.Win32.OpenFileDialog { Filter = "Claude Code|claude.exe", Title = "Choose the Claude Code executable" };
                if (ofd.ShowDialog(_owner) != true) return null;
                _offeredExecutables[ofd.FileName] = true;
                return ofd.FileName;
            case "settings.browseNotepad":
            {
                var nd = new Microsoft.Win32.OpenFileDialog { Filter = "Notepad++|notepad++.exe", Title = "Choose Notepad++" };
                if (nd.ShowDialog(_owner) != true) return OpResult.Cancelled("Nothing chosen.");
                var chosen = nd.FileName;
                if (!File.Exists(chosen) || !Path.GetFileName(chosen).Equals("notepad++.exe", StringComparison.OrdinalIgnoreCase)) return OpResult.Fail("Choose notepad++.exe.");
                _c.UpdateSettings(s => s.NotepadPlusPlusPath = chosen);
                return OpResult.Success(message: "Notepad++ selected");
            }
            case "settings.clearNotepad": _c.UpdateSettings(s => s.NotepadPlusPlusPath = null); return OpResult.Success(message: "Notepad++ is detected automatically again");
            case "components.recheck": await Task.WhenAll(Task.Run(_c.DetectClaude), Task.Run(_c.DetectCodex)); return await Task.Run(Components);
            case "components.chooseCodex":
            {
                var codexPath = S(a, "path");
                if (!_offeredExecutables.ContainsKey(codexPath)) return OpResult.Fail("Choose Codex from the list or with Choose another….");
                if (!File.Exists(codexPath) || !Path.GetFileName(codexPath).Equals("codex.exe", StringComparison.OrdinalIgnoreCase)) return OpResult.Fail("Choose codex.exe.");
                var probed = await Task.Run(() => CodexLocator.Probe(new CodexInstall(codexPath, "Chosen in settings", null, null)));
                if (probed.Problem is not null) return OpResult.Fail("Codex could not report its version: " + probed.Problem);
                var previousCodex = _c.Settings.CodexPath;
                _c.UpdateSettings(s => s.CodexPath = codexPath);
                await Task.Run(_c.DetectCodex);
                if (!string.Equals(_c.Codex?.Path, codexPath, StringComparison.OrdinalIgnoreCase))
                {
                    _c.UpdateSettings(s => s.CodexPath = previousCodex);
                    await Task.Run(_c.DetectCodex);
                    return OpResult.Fail("The selected installation is unavailable. The previous choice was restored.");
                }
                return OpResult.Success();
            }
            case "components.browseCodex":
            {
                var cfd = new Microsoft.Win32.OpenFileDialog { Filter = "Codex|codex.exe", Title = "Choose the Codex executable" };
                if (cfd.ShowDialog(_owner) != true) return null;
                _offeredExecutables[cfd.FileName] = true;
                return cfd.FileName;
            }
            case "components.installNode":
                try
                {
                    Process.Start(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/k", "winget install --id OpenJS.NodeJS.LTS --exact --source winget && echo. && echo Done. Restart Agents To Tabs, then Recheck." }, UseShellExecute = true });
                    return OpResult.Success(message: "The Node.js installer is running in a separate window. Recheck when it finishes.");
                }
                catch (Exception ex) { return OpResult.Fail("Could not start winget: " + ex.Message + ". Download Node.js from nodejs.org instead."); }
            case "components.installClaude": return UpdateProbe.InstallClaude(_c);
            case "components.repairClaude": return await UpdateProbe.RepairClaude(_c);
            case "grants.add":
                var g = new Grant
                {
                    Kind = SN(a, "kind") ?? "folder", Target = S(a, "target"), Write = B(a, "write"), Scope = SN(a, "scope") ?? "persistent", Direction = SN(a, "direction"),
                };
                return _c.AddGrant(S(a, "projectId"), g, Acc);
            case "grants.revoke": return _c.RevokeGrant(S(a, "projectId"), S(a, "grantId"), Acc);
            case "phrases": return _c.Phrases();
            case "grammar.projectWords": return await Task.Run(() => _c.ProjectWords(S(a, "missionId")));
            case "spelling.import":
            {
                var od = new Microsoft.Win32.OpenFileDialog { Title = "Import dictionary words", Filter = "Word list|*.txt;*.dic|All files|*.*" };
                if (od.ShowDialog(_owner) != true) return OpResult.Cancelled("Nothing was imported.");
                var file = od.FileName;
                return await Task.Run(() =>
                {
                    try
                    {
                        if (new FileInfo(file).Length > 1024 * 1024) return OpResult.Fail("This file is too large for a word list.");
                        return _c.ImportSpellingWords(File.ReadAllText(file));
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return OpResult.Fail("The file could not be read: " + ex.Message); }
                });
            }
            case "spelling.export":
            {
                var sd = new Microsoft.Win32.SaveFileDialog { Title = "Export dictionary words", Filter = "Word list|*.txt", FileName = "AgentsToTabs-words.txt", AddExtension = true };
                if (sd.ShowDialog(_owner) != true) return OpResult.Cancelled("Nothing was exported.");
                var text = _c.ExportSpellingWords();
                var file = sd.FileName;
                try { await Task.Run(() => File.WriteAllText(file, text)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return OpResult.Fail("The file could not be written: " + ex.Message); }
                return OpResult.Success(message: "Dictionary exported.");
            }
            case "revise": return await _c.ReviseAsync(S(a, "missionId"), S(a, "text"), ReviseAnswers(a));
            case "revise.cancel": return _c.CancelRevise(S(a, "missionId"));
            case "phrases.forget":
                if (!ConfirmNative("Forget learned phrases", "Agents To Tabs will forget the sentences it learned from your messages. Suggestions start again from new messages.")) return OpResult.Cancelled("Nothing was forgotten.");
                return _c.ForgetPhrases();
            case "ship.openPullRequest":
                {
                    if (_c.PullRequestUrl(S(a, "missionId")) is not { } prUrl) return OpResult.Fail("No pull request was opened from this session yet.");
                    Process.Start(new ProcessStartInfo(prUrl) { UseShellExecute = true });
                    return OpResult.Success();
                }
            case "ship.preview": return await Task.Run(() => _c.ShipPreview(S(a, "missionId")));
            case "ship.run":
                {
                    var push = B(a, "push"); var pr = B(a, "pullRequest");
                    var prev = _c.ShipReview(S(a, "missionId"));
                    if (!prev.Ok) return prev;
                    var d = System.Text.Json.JsonSerializer.SerializeToElement(prev.Data);
                    var folder = d.GetProperty("Folder").GetString(); var branch = d.GetProperty("Branch").GetString(); var files = d.GetProperty("Files").GetArrayLength() + d.GetProperty("more").GetInt32();
                    var lines = new List<string>();
                    if (files > 0) lines.Add($"git add -A and git commit ({files} file(s)) on branch {branch}");
                    if (push || pr) lines.Add($"git push -u {d.GetProperty("Remote").GetString() ?? "(no remote)"} {branch}");
                    if (pr) lines.Add("gh pr create --fill");
                    if (lines.Count == 0) return OpResult.Fail("There is nothing to commit.");
                    if (!ConfirmNative("Commit and share these changes", $"Agents To Tabs will run in\n{folder}:\n\n  " + string.Join("\n  ", lines) + "\n\nThis changes the project's Git history" + (push || pr ? " and sends the branch to the remote." : "."))) return OpResult.Cancelled("Nothing was committed.");
                    return await Task.Run(() => _c.Ship(S(a, "missionId"), S(a, "message"), push, pr));
                }
            case "worktree.remove":
                if (!ConfirmNative("Remove this session's copy", "Agents To Tabs will run git worktree remove on this session's separate folder. Git refuses if it has changes that are not committed. The branch is kept.")) return OpResult.Cancelled("The copy was kept.");
                return await Task.Run(() => _c.RemoveCopy(S(a, "missionId")));
            case "recipes": return _c.Recipes();
            case "recipes.save": return _c.SaveRecipe(SN(a, "label"), S(a, "text"));
            case "recipes.delete": return _c.DeleteRecipe(S(a, "id"));
            case "cleanupNow":
                var report = await Task.Run(_c.RunCleanup);
                return report.Cause?.StartsWith("Cleanup failed", StringComparison.Ordinal) == true
                    ? OpResult.Fail("Cleanup failed. Check available space and try again.")
                    : OpResult.Success(data: new { bytesFreed = Math.Max(0, report.BytesBefore - report.BytesAfter) });
            case "data.summary": return _c.DataSummary();
            case "data.remove":
            {
                var cats = SL(a, "categories");
                if (cats.Count == 0) return OpResult.Fail("Choose what to remove.");
                var names = cats.Select(category => category switch
                {
                    "history" => "Change history",
                    "draftRevisions" => "Draft revisions",
                    "notices" => "Notifications and activity log",
                    "usage" => "Usage reading history",
                    "diagnostics" => "Diagnostic logs",
                    _ => throw new ArgumentException("Unknown removal category.")
                });
                if (!ConfirmNative("Remove app data", "Agents To Tabs will permanently remove:\n\n• " + string.Join("\n• ", names) + "\n\nfrom " + _c.Paths.Root + "\n\nYour project files are not touched. This cannot be undone.")) return OpResult.Cancelled("Nothing was removed.");
                return await Task.Run(() => _c.RemoveAppData(cats));
            }
            case "data.removeAll":
                if (B(a, "on") && !ConfirmNative("Remove all app data", "When you choose Exit, Agents To Tabs will delete this folder and everything in it:\n\n" + _c.Paths.Root + "\n\nSettings, tabs, queues, drafts, history and the sign-in profiles of added accounts are removed. Your project files are not touched."))
                    return OpResult.Cancelled("Nothing was scheduled.");
                return _c.ScheduleFullRemoval(B(a, "on"));
            case "storage":
                var parts = _c.Retention.Inventory();
                return new { skippedFiles = _c.SkippedHistoryFiles, used = parts.Where(p => !p.Protected).Sum(p => p.Bytes), protectedBytes = parts.Where(p => p.Protected).Sum(p => p.Bytes), parts = parts.Select(p => new { name = p.Name, bytes = p.Bytes, @protected = p.Protected, note = p.Note }).ToList(), captureStopped = _c.Retention.CaptureStopped, limit = _c.Retention.EffectiveLimit(_c.Settings), budget = _c.Settings.StorageBudgetBytes, last = _c.LastCleanup, root = _c.Paths.Root };
            case "openExternal":
                var url = S(a, "url");
                if (ExternalLinks.Allowed(url) is { } safe)
                    Process.Start(new ProcessStartInfo(safe) { UseShellExecute = true });
                return null;
            case "openFolder":
                var proj = _c.GetProject(S(a, "projectId"));
                if (proj is not null && Directory.Exists(proj.Path)) Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { proj.Path }, UseShellExecute = false });
                return null;
            case "hide": if (_owner is MainWindow h) h.HideToTray(); return null;
            case "exit": _ = App.Current.ExitCompletely(); return null;
            case "onboarding.complete":
                if (_c.OnboardingProblem() is { } notReady) return OpResult.Fail(notReady);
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
            if (pi is null || !pi.CanWrite || !Coordinator.Editable(pi.Name) || HostOnlySettings.Contains(pi.Name)) throw new InvalidOperationException("Setting not allowed: " + prop.Name);
            if (pi.PropertyType.IsEnum && (prop.Value.ValueKind != JsonValueKind.String || !Enum.TryParse(pi.PropertyType, prop.Value.GetString(), true, out _)))
                throw new InvalidOperationException("Invalid value for " + prop.Name);
            var value = JsonSerializer.Deserialize(prop.Value.GetRawText(), pi.PropertyType, JsonOpts);
            if (value is null) throw new InvalidOperationException();
            pi.SetValue(s, value);
        }
    }

    private object Components()
    {
        static string? Ver(string exe, string args) => UpdateProbe.Version(exe, args);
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
            claudeInstalls = ClaudeLocator.FindAll(_c.Settings.ClaudePath).Select(i => { _offeredExecutables[i.Path] = true; return ClaudeLocator.Probe(i); }).ToList(),
            selected = _c.Claude,
            codexInstalls = CodexLocator.FindAll(_c.Settings.CodexPath).Select(i => { _offeredExecutables[i.Path] = true; return CodexLocator.Probe(i); }).ToList(),
            codexSelected = _c.Codex,
            capabilities = _c.Capabilities,
            inherited = LaunchBuilder.InheritedCustomizations(_c.ActiveAccountId is { } id && _c.GetAccount(id) is { Kind: not AccountKind.ExistingLogin } acc ? acc.ConfigDir : null),
        };
    }

    private object? ResolveFileLink(string missionId, string text, string? viewId)
    {
        var r = _c.ResolveFileLink(missionId, text);
        if (r is null) return null;
        if (r.Ambiguous is not null) return new { ambiguous = r.Ambiguous };
        if (r.None) return new { none = true, message = "No change to this file was recorded for this session." };
        if (r.OpenId is { } id)
        {
            OpenDiffWindow(id, missionId, viewId, r.Line, exact: false);
            return new { opened = id };
        }
        return new { path = r.Path, choose = r.Choose!.Select(c => new { c.Id, c.At, c.Added, c.Removed, c.Attribution, latest = c.Id == r.Choose![0].Id && (r.NewestInProject is null || r.NewestInProject == c.Id) }).ToList() };
    }

    private object CheckpointPreview(string checkpointId)
    {
        var (cpErr, cpItems) = _c.PreviewCheckpoint(checkpointId);
        if (cpErr is not null) return new { error = cpErr };
        return new
        {
            files = cpItems.Select(i => new
            {
                path = i.Path, i.Preview.CanApply, i.Preview.Reason, i.Preview.CurrentHash, i.Preview.Scope,
                lines = i.Preview.Scope is "none" ? [] : LineDiff.Compute(i.Preview.Current, i.Preview.Proposed).Lines.Where(l => l.Op != LineOp.Equal).Select(l => new { op = l.Op.ToString(), l.Text }).ToList(),
            }).ToList(),
        };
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
            lines = diff.Lines.Select(l => new { op = l.Op.ToString(), l.Text, l.OldNo, l.NewNo, em = l.Emphasis is { } e ? new[] { e.Start, e.End } : null }).ToList(),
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
            lines = d.Lines.Select(l => new { op = l.Op.ToString(), l.Text, l.OldNo, l.NewNo }).ToList(),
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

    private object RestoreSetPreview(string missionId, string? promptId)
    {
        var (_, items, error) = _c.BuildRestoreSet(missionId, promptId);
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
            reason = files.Count == 0 ? "Nothing to undo: the files already match." : blocked.Count > 0 ? $"{Coordinator.Plural(blocked.Count, "file", "files")} cannot be restored automatically; nothing will change until they are resolved." : null,
            files,
        };
    }

    private object? ToggleLiveChanges(string missionId, string? viewId, bool closeOnly)
    {
        var m = _c.GetMission(missionId);
        if (m is null) return OpResult.Fail("This session no longer exists.");
        if (DiffWindow.LiveFor(missionId) is { } open)
        {
            _owner.Dispatcher.BeginInvoke(() => open.Close());
            return OpResult.Success(message: "closed");
        }
        if (closeOnly) return OpResult.Success(message: "closed");
        if (viewId is not null && _c.ControlProblem(m.AccountId, missionId, viewId) is not null) viewId = null;
        _owner.Dispatcher.BeginInvoke(() =>
        {
            var w = new DiffWindow(_c, m.AccountId, 0, missionId, viewId, null, true, live: true, beside: _owner);
            if (_owner is MainWindow main) main.TrackChild(w);
            w.Show();
        });
        return OpResult.Success(message: "opened");
    }

    public void OpenDiffWindow(long changeId, string missionId, string? viewId, int? line = null, bool exact = true)
    {
        var m = _c.GetMission(missionId);
        var accountId = m?.AccountId ?? _c.ActiveAccountId ?? "";
        if (viewId is not null && _c.ControlProblem(accountId, missionId, viewId) is "This tab is no longer open." or "This tab shows a different session. Nothing was changed.") viewId = null;
        _owner.Dispatcher.BeginInvoke(() =>
        {
            var w = new DiffWindow(_c, accountId, changeId, missionId, viewId, line, exact);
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
        _c.SignInLine -= OnSignInLine;
        _c.SignInEnded -= OnSignInEnded;
        _c.SignInBrowser -= OnSignInBrowser;
        _c.NavigateSuggestion -= OnNavigate;
        _c.DraftChanged -= OnDraftChanged;
        _c.ChangeRecorded -= OnChange;
        _web.WebMessageReceived -= OnMessage;
    }
}
