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

/// <summary>
/// Narrow typed channel between a renderer and the coordinator. Validates the source origin of every message.
/// The renderer has no host objects, no Node access and no authority: every request is rechecked by the coordinator.
/// </summary>
public sealed class Bridge : IDisposable
{
    public const string Origin = "https://agentstotabs.app";
    private readonly CoreWebView2 _web;
    private readonly Coordinator _c;
    private readonly Window _owner;
    private readonly bool _isMain;
    private readonly ConcurrentDictionary<string, (MemoryStream Buf, long Seq)> _pendingOut = new();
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
        Post(new { t = "state", data = _c.Snapshot() });
    }

    private void OnTerminalOutput(string runId, AgentsToTabs.Core.Terminal.OutputChunk chunk)
    {
        var entry = _pendingOut.GetOrAdd(runId, _ => (new MemoryStream(), 0));
        lock (entry.Buf)
        {
            entry.Buf.Write(chunk.Data);
            _pendingOut[runId] = (entry.Buf, chunk.Seq);
        }
    }

    private void FlushOutput()
    {
        if (_disposed) return;
        foreach (var key in _pendingOut.Keys)
        {
            if (!_pendingOut.TryGetValue(key, out var entry)) continue;
            byte[] data;
            long seq;
            lock (entry.Buf)
            {
                if (entry.Buf.Length == 0) continue;
                data = entry.Buf.ToArray();
                entry.Buf.SetLength(0);
                seq = _pendingOut[key].Seq;
            }
            Post(new { t = "out", runId = key, seq, data = Convert.ToBase64String(data) });
        }
    }

    private void OnTerminalExited(string runId, int? code) => _owner.Dispatcher.BeginInvoke(() => Post(new { t = "exit", runId, code }));
    private void OnToast(Notice n) => _owner.Dispatcher.BeginInvoke(() => { if (n.AccountId == _c.ActiveAccountId) Post(new { t = "toast", notice = n }); });
    private void OnNavigate(string missionId, string message) => _owner.Dispatcher.BeginInvoke(() => Post(new { t = "navigate", missionId, message }));
    private void OnDraftChanged(string draftId) => _owner.Dispatcher.BeginInvoke(() => Post(new { t = "draftChanged", draftId }));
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
        // Validate the source frame: only our packaged local origin.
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
                // Internal exception text is logged, never shown: it means nothing to the user.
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
    private static List<string> SL(JsonElement a, string n) => a.ValueKind == JsonValueKind.Object && a.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Array
        ? v.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToList() : [];
    private static T E<T>(JsonElement a, string n, T fallback) where T : struct, Enum => Enum.TryParse<T>(S(a, n), true, out var v) ? v : fallback;

    private string Acc => _c.ActiveAccountId ?? throw new InvalidOperationException("Add an account first.");

    private async Task<object?> Handle(string name, JsonElement a)
    {
        // Diff/file windows may only read history and perform their bound restore operations.
        if (!_isMain && !(name.StartsWith("diff") || name is "fileVersions" or "sessionChanges" or "restorePreview" or "restoreApply" or "markReviewed" or "clipboard.write" or "state" or "theme"))
            throw new UnauthorizedAccessException("Not available in this window.");
        switch (name)
        {
            case "theme": WindowTheme.Apply(_owner, WindowTheme.Resolve(SN(a, "theme"))); return null;
            case "state": return _c.Snapshot();
            case "snapshot":
                var snap = _c.TerminalSnapshot(S(a, "runId"));
                return snap is null ? null : new { data = Convert.ToBase64String(snap.Value.Data), seq = snap.Value.Seq, truncated = snap.Value.Truncated };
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
                // Opening a session of another account switches the window to that account first.
                var target = S(a, "accountId");
                var switched = false;
                if (target != _c.ActiveAccountId)
                {
                    var swr = _c.SwitchAccount(target);
                    if (!swr.Ok) return swr;
                    switched = true;
                }
                OpResult res = S(a, "kind") == "external" ? await Task.Run(() => _c.ResumeExternal(target, S(a, "id")))
                    : SN(a, "viewId") is { } vid && !switched ? _c.ActivateView(vid) : _c.OpenMission(S(a, "id"));
                if (switched && _owner is MainWindow mw2) await mw2.OnAccountSwitched();
                return res;
            }
            case "pickFolder":
                var dlg = new Microsoft.Win32.OpenFolderDialog { Title = "Choose a project folder", Multiselect = false };
                // Start where the user last worked, so a second session in the same area is a short pick.
                if (SN(a, "initial") is { } initial && Directory.Exists(initial)) dlg.InitialDirectory = initial;
                return dlg.ShowDialog(_owner) == true ? dlg.FolderName : null;
            case "newSession":
                return _c.NewSession(Acc, S(a, "folder"), E(a, "priority", Priority.Normal), SN(a, "mode") is { } md ? Enum.Parse<PermissionMode>(md, true) : null, SN(a, "title"));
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
                return mm is null ? OpResult.Fail("Unknown mission.") : _c.StartRun(mm.Id, mm.Started);
            case "takeControl": return _c.TakeControl(S(a, "viewId"));
            case "missionDetails": return _c.MissionDetails(S(a, "missionId"));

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
            case "reorderQueue": return _c.ReorderQueue(S(a, "missionId"), SL(a, "ids"));
            case "resolveDelivery": return _c.ResolveDelivery(S(a, "queueId"), S(a, "choice"));
            case "stop": return _c.Stop(S(a, "missionId"), B(a, "edit"));
            case "resumeQueue": return _c.ResumeQueue(S(a, "missionId"));
            case "pauseAll": return _c.PauseAll(Acc);
            case "resumeEligible": return _c.ResumeEligible(Acc);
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
            case "restorePreview": return RestorePreview(L(a, "changeId"), IN(a, "hunk"));
            case "restoreApply": return RestoreApply(L(a, "changeId"), IN(a, "hunk"), SN(a, "currentHash"));
            case "restoreSets": return RestoreSets(S(a, "missionId"));
            case "restoreSet.preview": return RestoreSetPreview(S(a, "missionId"), SN(a, "promptId"));
            case "restoreSet.apply":
                var hashes = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
                if (a.TryGetProperty("hashes", out var hv) && hv.ValueKind == JsonValueKind.Object)
                    foreach (var kv in hv.EnumerateObject()) hashes[kv.Name] = kv.Value.ValueKind == JsonValueKind.String ? kv.Value.GetString() : null;
                return RestoreSetApply(S(a, "missionId"), SN(a, "promptId"), hashes);
            case "markReviewed": _c.History.MarkReviewed(L(a, "changeId")); return null;
            case "rescan": _c.RescanProject(S(a, "projectId")); return null;

            case "accounts.add":
                return _c.AddAccount(E(a, "kind", AccountKind.Subscription), S(a, "alias"), SN(a, "apiKey"));
            case "accounts.switch":
                var sw = _c.SwitchAccount(S(a, "accountId"));
                if (sw.Ok && _owner is MainWindow mw) await mw.OnAccountSwitched();
                return sw;
            case "accounts.remove": return _c.RemoveAccount(S(a, "accountId"), B(a, "removeCredentials"));
            case "accounts.confirmBilling": _c.ConfirmBilling(S(a, "accountId")); return OpResult.Success();
            case "usage.answer": return _c.AnswerUsage(Acc, S(a, "answer"), B(a, "autoResume"));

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
            case "continuationPrompt": return _c.ContinuationPrompt(S(a, "missionId"));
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
                _c.UpdateSettings(s => ApplyPatch(s, patch));
                return OpResult.Success();
            case "settings.reset": return OpResult.Success(data: _c.ResetSetting(S(a, "name")));
            case "components": return Components();
            case "components.chooseClaude":
                var path = S(a, "path");
                if (!File.Exists(path)) return OpResult.Fail("File not found.");
                _c.UpdateSettings(s => s.ClaudePath = path);
                await Task.Run(_c.DetectClaude);
                return OpResult.Success();
            case "components.browseClaude":
                var ofd = new Microsoft.Win32.OpenFileDialog { Filter = "Claude Code|claude.exe", Title = "Choose the Claude Code executable" };
                return ofd.ShowDialog(_owner) == true ? ofd.FileName : null;
            case "components.recheck": await Task.Run(_c.DetectClaude); return Components();
            case "components.installNode":
                // Visible, user-started install of Node.js LTS via winget (official package id). Never silent.
                try
                {
                    Process.Start(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/k", "winget install --id OpenJS.NodeJS.LTS --exact --source winget && echo. && echo Done. Restart Agents To Tabs, then Recheck." }, UseShellExecute = true });
                    return OpResult.Success(message: "The Node.js installer is running in a separate window. Recheck when it finishes.");
                }
                catch (Exception ex) { return OpResult.Fail("Could not start winget: " + ex.Message + ". Download Node.js from nodejs.org instead."); }
            case "components.installClaude":
                // Visible, consented install through the official npm package. Never silent, never system-wide elevation.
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
            case "data.remove": var cats = SL(a, "categories"); return await Task.Run(() => _c.RemoveAppData(cats));
            case "data.removeAll": return _c.ScheduleFullRemoval(B(a, "on"));
            case "storage":
                return new { used = _c.Retention.UsedBytes(), limit = _c.Retention.EffectiveLimit(_c.Settings), budget = _c.Settings.StorageBudgetBytes, last = _c.LastCleanup, root = _c.Paths.Root };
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
            case "onboarding.complete": _c.UpdateSettings(s => s.OnboardingComplete = true); return OpResult.Success();
            case "recovery.resumeEligible":
                _c.ResumeEligible(Acc);
                return OpResult.Success();
            default: throw new InvalidOperationException("Unknown request " + name);
        }
    }

    private static void ApplyPatch(AppSettings s, JsonElement patch)
    {
        if (patch.ValueKind != JsonValueKind.Object) return;
        foreach (var prop in patch.EnumerateObject())
        {
            var pi = typeof(AppSettings).GetProperties().FirstOrDefault(p => string.Equals(p.Name, prop.Name, StringComparison.OrdinalIgnoreCase));
            if (pi is null || !pi.CanWrite) continue;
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
            claudeInstalls = ClaudeLocator.FindAll(_c.Settings.ClaudePath).Select(ClaudeLocator.Probe).ToList(),
            selected = _c.Claude,
            capabilities = _c.Capabilities,
            inherited = LaunchBuilder.InheritedCustomizations(_c.ActiveAccountId is { } id && _c.GetAccount(id) is { Kind: not AccountKind.ExistingLogin } acc ? acc.ConfigDir : null),
        };
    }

    private object? ResolveFileLink(string missionId, string text)
    {
        var m = _c.GetMission(missionId);
        if (m is null) return null;
        var p = _c.GetProject(m.ProjectId)!;
        var cleaned = text.Trim().Trim('"', '\'', '`', '(', ')', ',', '.');
        var lineMatch = System.Text.RegularExpressions.Regex.Match(cleaned, @"^(.*?)(?::(\d+))?(?::\d+)?$");
        var pathPart = lineMatch.Groups[1].Value;
        int? line = lineMatch.Groups[2].Success ? int.Parse(lineMatch.Groups[2].Value) : null;
        var changes = _c.History.ForMission(missionId);
        var rel = Path.IsPathRooted(pathPart) ? Path.GetRelativePath(p.Path, pathPart) : pathPart.Replace('/', '\\');
        var candidates = changes.Where(c => c.Path.Equals(rel, StringComparison.OrdinalIgnoreCase)).ToList();
        if (candidates.Count == 0)
            candidates = changes.Where(c => Path.GetFileName(c.Path).Equals(Path.GetFileName(rel), StringComparison.OrdinalIgnoreCase)).ToList();
        var paths = candidates.Select(c => c.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (paths.Count > 1) return new { ambiguous = paths };
        var latest = candidates.Where(c => c.Attribution == "confirmed").OrderByDescending(c => c.Id).FirstOrDefault();
        if (latest is null) return new { none = true, message = "No attributable modification of this file in this session." };
        OpenDiffWindow(latest.Id, missionId, line, exact: false);
        return new { opened = latest.Id };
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

    private object RestorePreview(long changeId, int? hunk)
    {
        var c = _c.History.Get(changeId);
        if (c is null) return new { canApply = false, reason = "This version expired." };
        var p = _c.GetProject(c.ProjectId)!;
        if (p.OwnerAccountId != c.AccountId || p.OwnerGeneration != c.OwnerGeneration)
            return new { canApply = false, reason = "Ownership changed since this change. Restore is disabled." };
        var pv = _c.History.PreviewRestore(c, p.Path, hunk);
        var d = LineDiff.Compute(pv.Current, pv.Proposed);
        return new
        {
            pv.CanApply, pv.Reason, pv.CurrentHash, pv.Scope, pv.Conflicts, pv.Path,
            lines = d.Lines.Select(l => new { op = l.Op.ToString(), l.Text, l.OldNo, l.NewNo }),
        };
    }

    /// <summary>Sets available for "undo a prompt": confirmed changes grouped by prompt, newest first.</summary>
    private object RestoreSets(string missionId)
    {
        var all = _c.History.ForSet(missionId, null);
        var prompts = all.Where(c => c.PromptId is not null).GroupBy(c => c.PromptId!)
            .Select(g => new { promptId = g.Key, at = g.First().At, files = g.Select(c => c.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
                added = g.Sum(c => c.Added), removed = g.Sum(c => c.Removed), preview = _c.PromptPreview(g.Key) })
            .OrderByDescending(x => x.at).Take(30).ToList();
        return new { prompts, sessionFiles = all.Select(c => c.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() };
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
        // All-or-nothing preflight: every file must still be exactly what the preview showed.
        foreach (var i in items)
            if (!hashes.TryGetValue(i.Preview.Path, out var h) || h != i.Preview.CurrentHash)
                return OpResult.Fail($"{i.Preview.Path} changed after the preview. Review again.");
        var expires = DateTimeOffset.UtcNow.AddHours(_c.Settings.RetentionHours);
        var done = 0;
        foreach (var i in items)
        {
            var (ok, msg, _) = _c.History.ApplyRestore(i.Preview, p!.Path, i.Net, expires);
            if (!ok)
            {
                _c.RescanProject(p.Id);
                return OpResult.Fail($"Stopped at {i.Preview.Path}: {msg} {done} file(s) were restored before this; each restore can be undone from the timeline.");
            }
            done++;
        }
        _c.RescanProject(p!.Id);
        return OpResult.Success(message: $"Restored {done} file(s). Each restoration can be undone from the timeline.");
    }

    private object RestoreApply(long changeId, int? hunk, string? currentHash)
    {
        var c = _c.History.Get(changeId);
        if (c is null) return OpResult.Fail("This version expired.");
        var p = _c.GetProject(c.ProjectId)!;
        if (p.OwnerAccountId != c.AccountId || p.OwnerGeneration != c.OwnerGeneration) return OpResult.Fail("Ownership changed. Restore is disabled.");
        var pv = _c.History.PreviewRestore(c, p.Path, hunk);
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
