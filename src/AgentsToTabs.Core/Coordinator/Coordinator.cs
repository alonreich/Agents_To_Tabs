using System.Collections.Concurrent;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.History;
using AgentsToTabs.Core.Ipc;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;
using AgentsToTabs.Core.Terminal;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AgentsToTabs.Core.Coordinator;

public sealed class CoordinatorOptions
{
    public AppPaths Paths { get; init; } = new();
    public string HookExePath { get; init; } = "";
    public bool StartTimers { get; init; } = true;
    public string? ClaudeExeOverride { get; init; }
    public string? CodexExeOverride { get; init; }
    public string? CodexUserHome { get; init; }
    public Func<string, IReadOnlyList<string>, string, IDictionary<string, string>, Providers.Codex.CodexConnection>? CodexConnectionFactory { get; init; }
    public Func<DateTimeOffset>? Clock { get; init; }
    public bool HardenFolders { get; init; } = true;
    public Func<string, LaunchSpec, ITerminal>? TerminalFactory { get; init; }
    public bool AllowSharedStorage { get; init; }
    public TimeZoneInfo? TimeZone { get; init; }
    public Func<IReadOnlyCollection<int>, int?>? ForeignClaudeProcesses { get; init; }
    public Func<ReviseCall, CancellationToken, Task<string>>? ReviseRunner { get; init; }
}

public sealed partial class Coordinator : IDisposable
{
    private readonly Lock _gate = new();
    internal Lock GateForTests => _gate;
    private readonly CoordinatorOptions _opt;
    public AppPaths Paths => _opt.Paths;
    public Db Db { get; }
    public Protector Protector { get; }
    public BlobStore Blobs { get; }
    public HistoryStore History { get; }
    public Retention Retention { get; }
    public HookServer Hooks { get; }
    public Scheduler Scheduler { get; } = new();

    internal readonly Dictionary<string, Account> Accounts = new();
    internal readonly Dictionary<string, Project> Projects = new();
    internal readonly Dictionary<string, Mission> Missions = new();
    internal readonly Dictionary<string, QueueItem> Queue = new();
    internal readonly Dictionary<string, Draft> Drafts = new();
    internal readonly Dictionary<string, Notice> Notices = new();
    internal readonly Dictionary<string, Card> Cards = new();
    internal readonly Dictionary<string, AccountWorkspace> Workspaces = new();
    internal readonly List<UsageDecision> UsageDecisions = [];
    internal readonly Dictionary<string, UsageObservation> LatestUsage = new();
    internal readonly Dictionary<string, UsageEvaluation> UsageState = new();
    internal readonly ConcurrentDictionary<string, Run> Runs = new();
    internal readonly Dictionary<string, ChangeCapture> Captures = new();
    internal readonly List<WriteEvidence> RecentWrites = [];
    internal readonly Dictionary<string, FileReservation> Reservations = new(StringComparer.OrdinalIgnoreCase);
    internal readonly Dictionary<string, long> PeerRevision = new();
    internal readonly Dictionary<string, string> PeerDigest = new();
    internal readonly Dictionary<string, ExternalWatch> ExternalWatches = new();

    public AppSettings Settings { get; private set; } = new();
    public string? ActiveAccountId { get; private set; }
    public ClaudeInstall? Claude { get; private set; }
    public List<Capability> Capabilities { get; private set; } = [];
    public DateTimeOffset? LastStagger { get; private set; }
    public bool ShuttingDown { get; private set; }
    private bool _uncleanExit;
    public CleanupReport? LastCleanup { get; private set; }

    private Timer? _tick;
    private Timer? _cleanupTimer;
    private int _stateVersion;
    private int _ticking;

    public event Action? StateChanged;
    public event Action<string, OutputChunk>? TerminalOutput;
    public event Action<string, int?>? TerminalExited;
    public event Action<Notice>? Toast;
    public event Action<string, string>? NavigateSuggestion;

    public DateTimeOffset Now => _opt.Clock?.Invoke() ?? DateTimeOffset.UtcNow;
    internal TimeZoneInfo Zone => _opt.TimeZone ?? TimeZoneInfo.Local;

    public IReadOnlyCollection<Run> LiveRuns => Runs.Values.ToList();
    public Mission? GetMission(string id) { lock (_gate) return Missions.GetValueOrDefault(id); }
    public Project? GetProject(string id) { lock (_gate) return Projects.GetValueOrDefault(id); }
    public Account? GetAccount(string id) { lock (_gate) return Accounts.GetValueOrDefault(id); }

    public Coordinator(CoordinatorOptions opt)
    {
        _opt = opt;
        if (opt.Paths.EnsureCreated(opt.HardenFolders) is { } notPrivate && !opt.AllowSharedStorage) throw new StorageNotPrivateException(notPrivate);
        _instanceLock = opt.Paths.TryLockInstance() ?? throw new InstanceLockedException("Agents To Tabs is already using this data folder, possibly in another Windows session of your account. Close it there first.");
        Db = new Db(opt.Paths.Database);
        Protector = new Protector(opt.Paths.Keys);
        Blobs = new BlobStore(opt.Paths, Db, Protector);
        History = new HistoryStore(Db, Blobs);
        Retention = new Retention(Db, Blobs, opt.Paths);
        Retention.ActiveProjects = () => { lock (_gate) return Captures.Keys.Concat(Missions.Values.Where(m => m.Status == MissionStatus.Open).Select(m => m.ProjectId)).ToHashSet(); };
        Hooks = new HookServer(HandleHookAsync);
    }

    public void Start()
    {
        lock (_gate)
        {
            Settings = Db.Get<AppSettings>("settings", "app") ?? new AppSettings();
            if (Settings.NeverStartAutomatically) UpdateSettings(_ => { });
            foreach (var a in Db.All<Account>("account")) Accounts[a.Id] = a;
            foreach (var p in Db.All<Project>("project")) Projects[p.Id] = p;
            foreach (var m in Db.All<Mission>("mission")) Missions[m.Id] = m;
            foreach (var q in Db.All<QueueItem>("queue")) Queue[q.Id] = q;
            foreach (var d in Db.All<Draft>("draft")) Drafts[d.Id] = d;
            foreach (var n in Db.All<Notice>("notice")) Notices[n.Id] = n;
            foreach (var c in Db.All<Card>("card")) Cards[c.Id] = c;
            foreach (var w in Db.All<AccountWorkspace>("workspace")) Workspaces[w.AccountId] = w;
            LoadUsageLocked();
            UsageDecisions.AddRange(Db.All<UsageDecision>("usage-decision"));
            foreach (var b in Db.All<ProviderBlock>("provider-block")) ProviderBlocks[b.AccountId] = b;
            ActiveAccountId = Db.Get<string[]>("ui", "active-account")?.FirstOrDefault() is { Length: > 0 } saved && Accounts.ContainsKey(saved) ? saved : null;
            if (ActiveAccountId is null || !Accounts.ContainsKey(ActiveAccountId)) ActiveAccountId = Accounts.Keys.FirstOrDefault();
            RecoverAfterRestart();
            ReconcileTransfers();
            ReconcileRestores();
            if (!Settings.RestoreTabs && !PickedUpAfterSystemStop) CloseRestoredTabs();
            Scheduler.Stagger = TimeSpan.FromSeconds(Settings.StaggerSeconds);
            Scheduler.MaxConcurrentStarts = Settings.MaxConcurrentStarts;
        }
        Hooks.Start();
        _ = Task.Run(() => { try { CommitPendingSessionDeletes(all: true); } catch { } });
        _ = Task.Run(DetectClaude);
        _ = Task.Run(DetectCodex);
        _ = Task.Run(() => { try { ReattachExchanges(); } catch { } });
        if (_opt.StartTimers)
        {
            _tick = new Timer(_ => Tick(), null, 1000, 500);
            _cleanupTimer = new Timer(_ => RunCleanup(), null, TimeSpan.FromSeconds(20), TimeSpan.FromMinutes(15));
        }
        Changed();
    }

    private volatile bool _claudeDetected;

    public ClaudeInstall? ClaudeBroken { get; private set; }

    public string? UpdatingComponent { get; private set; }

    public string ClaudeMissingMessage => ClaudeBroken is not null
        ? "Claude Code's last update did not finish, so it cannot start. Open Settings › Updates and tools and choose Repair Claude Code."
        : "Claude Code was not found. Open Settings › Updates and tools to choose the installation.";

    public void DetectClaude()
    {
        if (_opt.ClaudeExeOverride is { } o) { ApplyClaudeDetection([new ClaudeInstall(o, "Test override", "test", false, null)]); return; }
        ApplyClaudeDetection(ClaudeLocator.FindAll(Settings.ClaudePath).Select(ClaudeLocator.Probe).ToList());
    }

    internal void ApplyClaudeDetection(List<ClaudeInstall> all)
    {
        var best = ClaudeLocator.Pick(all);
        lock (_gate)
        {
            Claude = best;
            ClaudeBroken = best is null ? ClaudeLocator.Broken(all) : null;
            Capabilities = ClaudeLocator.Capabilities(_opt.ClaudeExeOverride is null ? best?.Version : "999.0.0");
            _claudeDetected = true;
            if (!ShuttingDown) ScheduleUsageLocked();
        }
        Changed();
    }

    public Providers.CodexInstall? Codex { get; private set; }

    private volatile bool _codexDetected;

    public void DetectCodex()
    {
        if (_opt.CodexExeOverride is { } o) { ApplyCodexDetection(o.Length == 0 ? [] : [Providers.CodexLocator.Probe(new Providers.CodexInstall(o, "Test override", null, null))]); return; }
        if (_opt.ClaudeExeOverride is not null) { ApplyCodexDetection([]); return; }
        ApplyCodexDetection(Providers.CodexLocator.FindAll(Settings.CodexPath).Select(Providers.CodexLocator.Probe).ToList());
    }

    internal void ApplyCodexDetection(List<Providers.CodexInstall> all)
    {
        lock (_gate)
        {
            Codex = Providers.CodexLocator.Pick(all) ?? all.FirstOrDefault();
            _codexDetected = true;
        }
        Changed();
    }

    public sealed record RecoverySummary(int Unfinished, int Queued, int Uncertain, bool Unclean);

    public RecoverySummary? RecoveryFor(string accountId)
    {
        lock (_gate)
        {
            var mine = Missions.Values.Where(m => m.AccountId == accountId && m.Status == MissionStatus.Open).ToList();
            var held = mine.Where(m => m.Holds.Contains(HoldKinds.Restart)).Select(m => m.Id).ToHashSet();
            var ids = mine.Select(m => m.Id).ToHashSet();
            var unfinished = mine.Count(m => m.Interrupted && held.Contains(m.Id));
            var queued = Queue.Values.Count(q => held.Contains(q.MissionId) && QueueMachine.IsPending(q.State));
            var uncertain = Queue.Values.Count(q => ids.Contains(q.MissionId) && q.State == QueueState.DeliveryUncertain);
            return unfinished + queued + uncertain == 0 ? null : new RecoverySummary(unfinished, queued, uncertain, _uncleanExit);
        }
    }

    private void CloseRestoredTabs()
    {
        foreach (var ws in Workspaces.Values)
        {
            if (ws.Tabs.Count == 0) continue;
            ws.ClosedStack.AddRange(ws.Tabs);
            if (ws.ClosedStack.Count > 50) ws.ClosedStack.RemoveRange(0, ws.ClosedStack.Count - 50);
            ws.Tabs.Clear();
            ws.ActiveViewId = null;
            SaveWorkspace(ws);
        }
    }

    private void RecoverAfterRestart()
    {
        var clean = Db.Get<string[]>("ui", "clean-exit")?.FirstOrDefault() == "1";
        var exitKind = Db.Get<string[]>("ui", "exit-kind")?.FirstOrDefault();
        Db.Put("ui", "clean-exit", null, new[] { "0" });
        Db.Put("ui", "exit-kind", null, new[] { ExitRunning });
        var systemStop = !clean || exitKind == ExitWindows;
        PickedUpAfterSystemStop = systemStop && Settings.ResumeAfterWindowsRestart;
        int unfinished = 0, queued = 0, uncertain = 0, continued = 0;
        foreach (var q in Queue.Values)
        {
            if (q.State is QueueState.Reserved) { q.State = QueueState.Approved; SaveQueue(q); }
            if (q.State is QueueState.DispatchAttempted) { q.State = QueueState.DeliveryUncertain; SaveQueue(q); uncertain++; Hold(q.MissionId, HoldKinds.DeliveryUncertain); }
            if (q.State is QueueState.Submitted or QueueState.Processing)
            {
                q.State = QueueState.Interrupted;
                q.Outcome = "Interrupted by app restart · outcome unknown";
                q.FinishedAt = Now;
                SaveQueue(q);
            }
        }
        foreach (var m in Missions.Values)
        {
            if (m.LastRunState is "Busy" or "AwaitingInput" or "Stopping")
            {
                m.Interrupted = true;
                m.InterruptedNote = !systemStop ? "Stopped at exit while working" : exitKind == ExitWindows ? "Windows restarted while Claude was working" : "Workspace interrupted while working";
                unfinished++;
                if (PickedUpAfterSystemStop && m.Status == MissionStatus.Open && m.Started && !m.Holds.Contains(HoldKinds.DeliveryUncertain))
                {
                    EnqueueContinueLocked(m, ContinueAfterRestartText, "pickup");
                    continued++;
                }
            }
            m.LastRunState = "Stopped";
            m.TurboRunId = null;
            var pending = Queue.Values.Count(q => q.MissionId == m.Id && QueueMachine.IsPending(q.State));
            queued += pending;
            if ((pending > 0 || m.Interrupted) && !Settings.AutoResumeAfterRestart && !PickedUpAfterSystemStop) m.Holds.Add(HoldKinds.Restart);
            SaveMission(m);
        }
        _uncleanExit = systemStop;
        if (PickedUpAfterSystemStop && (unfinished > 0 || queued > 0) && ActiveAccountId is { } pickAcc)
        {
            AddNotice(new Notice
            {
                AccountId = pickAcc, Kind = "info", GroupKey = "recovery",
                Headline = exitKind == ExitWindows ? "Picked up after Windows restarted" : "Picked up after an unexpected stop",
                Sentence = Plural(continued, "session continues", "sessions continue") + " where it stopped · " + Plural(queued, "waiting message is", "waiting messages are") + " sent as usual."
                    + (uncertain > 0 ? $" {Plural(uncertain, "message needs", "messages need")} your check first." : ""),
            });
        }
        else if (systemStop && (unfinished > 0 || queued > 0 || uncertain > 0) && ActiveAccountId is { } acc)
        {
            AddNotice(new Notice
            {
                AccountId = acc, Kind = "safety", Actionable = true,
                Headline = $"Workspace interrupted · {unfinished} unfinished · {queued} queued",
                Sentence = "Nothing was sent after the restart. Review before resuming.",
                ActionLabel = "Review & Resume", Action = "recovery", GroupKey = "recovery",
            });
        }
    }

    public async Task ShutdownAsync()
    {
        List<Run> runs;
        lock (_gate)
        {
            ShuttingDown = true;
            foreach (var q in Queue.Values.Where(q => q.State == QueueState.Reserved)) { q.State = QueueState.Approved; SaveQueue(q); }
            runs = Runs.Values.ToList();
            foreach (var r in runs)
            {
                if (Missions.TryGetValue(r.MissionId, out var m))
                {
                    m.LastRunState = r.State.ToString();
                    SaveMission(m);
                }
            }
        }
        _usageStop.Cancel();
        _tick?.Dispose();
        _cleanupTimer?.Dispose();
        await Task.WhenAll(runs.Select(r => StopRunAsync(r, "Explicit exit")));
        try { CommitPendingSessionDeletes(all: true); } catch { }
        for (var i = 0; i < 40 && !Runs.IsEmpty; i++) await Task.Delay(75);
        foreach (var r in Runs.Values.ToList())
        {
            try { r.Worker?.Kill(); } catch { }
            Runs.TryRemove(r.RunId, out _);
        }
        lock (_gate)
        {
            foreach (var c in Captures.Values) c.Dispose();
            Captures.Clear();
            foreach (var w in ExternalWatches.Values) w.Dispose();
            ExternalWatches.Clear();
            Db.Put("ui", "clean-exit", null, new[] { "1" });
            Db.Put("ui", "exit-kind", null, new[] { ExitUser });
        }
        Hooks.Dispose();
        _instanceLock.Dispose();
    }

    private readonly FileStream _instanceLock;

    public void Dispose()
    {
        try { ShutdownAsync().Wait(TimeSpan.FromSeconds(15)); } catch { }
        Db.Dispose();
        _instanceLock.Dispose();
    }

    internal void SaveMission(Mission m) { Missions[m.Id] = m; Db.Put("mission", m.Id, m.AccountId, m); }
    internal void SaveQueue(QueueItem q) => Db.Put("queue", q.Id, MissionAccount(q.MissionId), q);
    internal void SaveDraft(Draft d) { Drafts[d.Id] = d; Db.Put("draft", d.Id, d.AccountId, d); }
    internal void SaveProject(Project p) { Projects[p.Id] = p; Db.Put("project", p.Id, p.OwnerAccountId, p); }
    internal void SaveAccount(Account a) { Accounts[a.Id] = a; Db.Put("account", a.Id, a.Id, a); }
    internal void SaveWorkspace(AccountWorkspace w) { Workspaces[w.AccountId] = w; Db.Put("workspace", w.AccountId, w.AccountId, w); }
    internal void SaveNotice(Notice n) { Notices[n.Id] = n; Db.Put("notice", n.Id, n.AccountId, n); }
    internal void SaveCard(Card c) { Cards[c.Id] = c; Db.Put("card", c.Id, c.AccountId, c); }
    internal void SaveDecision(UsageDecision d) => Db.Put("usage-decision", d.Id, d.AccountId, d);
    internal static void CopyInto<T>(T target, T source) where T : class
    {
        foreach (var pi in typeof(T).GetProperties().Where(x => x.CanRead && x.CanWrite && x.GetIndexParameters().Length == 0))
            pi.SetValue(target, pi.GetValue(source));
    }

    internal string? MissionAccount(string missionId) => Missions.TryGetValue(missionId, out var m) ? m.AccountId : null;

    public void Changed()
    {
        Interlocked.Increment(ref _stateVersion);
        try { StateChanged?.Invoke(); } catch { }
    }

    public int StateVersion => _stateVersion;

    internal void Hold(string missionId, string hold)
    {
        if (Missions.TryGetValue(missionId, out var m) && m.Holds.Add(hold)) SaveMission(m);
    }

    internal void Release(string missionId, string hold)
    {
        if (Missions.TryGetValue(missionId, out var m) && m.Holds.Remove(hold)) SaveMission(m);
    }

    internal void LogEvent(string kind, string? accountId, string? missionId, string? runId, object data)
    {
        try
        {
            Db.Exec("INSERT INTO events(at,account_id,mission_id,run_id,kind,json,expires) VALUES($a,$acc,$m,$r,$k,$j,$x)",
                ("$a", Now.ToUnixTimeMilliseconds()), ("$acc", accountId), ("$m", missionId), ("$r", runId), ("$k", kind),
                ("$j", Json.Serialize(data)), ("$x", Now.AddHours(Settings.RetentionHours).ToUnixTimeMilliseconds()));
        }
        catch { }
    }

    internal Notice AddNotice(Notice n, bool toast = true)
    {
        if (n.GroupKey is not null)
        {
            var existing = Notices.Values.FirstOrDefault(x => x.GroupKey == n.GroupKey && x.AccountId == n.AccountId && !x.Resolved);
            if (existing is not null)
            {
                existing.Count++;
                existing.Created = Now;
                existing.Read = false;
                existing.Detail = n.Detail ?? existing.Detail;
                existing.Sentence = n.Sentence;
                SaveNotice(existing);
                return existing;
            }
        }
        n.Created = Now;
        SaveNotice(n);
        if (toast) try { Toast?.Invoke(n); } catch { }
        return n;
    }

    public void MarkNoticesRead()
    {
        lock (_gate)
            foreach (var n in Notices.Values.Where(n => !n.Read)) { n.Read = true; SaveNotice(n); }
        Changed();
    }

    public int ClearNotices()
    {
        int removed;
        lock (_gate)
        {
            var gone = Notices.Values.Where(n => !n.Actionable || n.Resolved).ToList();
            foreach (var n in gone) { Notices.Remove(n.Id); Db.Delete("notice", n.Id); }
            removed = gone.Count;
        }
        Changed();
        return removed;
    }

    public void ResolveNotice(string id)
    {
        lock (_gate)
            if (Notices.TryGetValue(id, out var n)) { n.Resolved = true; n.Read = true; SaveNotice(n); }
        Changed();
    }

    public void UpdateSettings(Action<AppSettings> change)
    {
        lock (_gate)
        {
            var copy = Json.Clone(Settings);
            change(copy);
            if (copy.NeverStartAutomatically)
            {
                copy.StartWithWindows = false;
                copy.ResumeAfterWindowsRestart = false;
                copy.NeverStartAutomatically = false;
            }
            copy.RetentionHours = Math.Clamp(copy.RetentionHours, 1, 168);
            copy.StorageBudgetBytes = Math.Max(64L * 1024 * 1024, copy.StorageBudgetBytes);
            copy.FiveHourThreshold = Math.Clamp(copy.FiveHourThreshold, 50, 99);
            copy.WeeklyThreshold = Math.Clamp(copy.WeeklyThreshold, 50, 99.5);
            copy.FiveHourMinRemainingHours = Math.Clamp(copy.FiveHourMinRemainingHours, 0, 5);
            copy.StaggerSeconds = Math.Clamp(copy.StaggerSeconds, 0, 60);
            copy.MaxConcurrentStarts = Math.Clamp(copy.MaxConcurrentStarts, 1, 10);
            copy.IdleNavigateSeconds = Math.Clamp(copy.IdleNavigateSeconds, 0, 120);
            copy.EditorFontSize = Math.Clamp(copy.EditorFontSize, 10, 28);
            if (copy.NoteKind is not ("audio" or "text")) copy.NoteKind = "audio";
            if (!SpellingDialects.Contains(copy.SpellingDialect)) copy.SpellingDialect = "american";
            if (!ReviseEngines.Contains(copy.ReviseWith)) copy.ReviseWith = "auto";
            copy.ExcludePatterns = (copy.ExcludePatterns ?? []).Select(AgentsToTabs.Core.History.ChangeCapture.NormalizeExclude).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            Db.Put("settings", "app", null, copy);
            Settings = copy;
            Scheduler.Stagger = TimeSpan.FromSeconds(copy.StaggerSeconds);
            Scheduler.MaxConcurrentStarts = copy.MaxConcurrentStarts;
        }
        Changed();
    }

    public static readonly string[] MachineSettings =
        [nameof(AppSettings.ClaudePath), nameof(AppSettings.CodexPath), nameof(AppSettings.NotepadPlusPlusPath), nameof(AppSettings.OnboardingComplete), nameof(AppSettings.HiddenSessionIds)];

    public OpResult AcceptRisk(string kind)
    {
        switch (kind)
        {
            case "turbo": UpdateSettings(s => s.TurboRiskAccepted = true); return OpResult.Success();
            default: return OpResult.Fail("Unknown risk.");
        }
    }

    private List<AgentsToTabs.Core.Claude.UpdateItem> _updates = [];
    public string[] UpdateFailures { get; private set; } = [];
    public DateTimeOffset? UpdatesCheckedAt { get; private set; }

    public List<AgentsToTabs.Core.Claude.UpdateItem> Updates { get { lock (_gate) return _updates.ToList(); } }

    public async Task<List<AgentsToTabs.Core.Claude.UpdateItem>> CheckUpdatesAsync(AgentsToTabs.Core.Claude.InstalledVersions installed, Func<string, Task<string?>> fetch)
    {
        Dictionary<string, string> skipped;
        lock (_gate) skipped = new(Settings.SkippedVersions, StringComparer.OrdinalIgnoreCase);
        var failures = new List<string>();
        var found = await AgentsToTabs.Core.Claude.UpdateCheck.FindAsync(installed, fetch, skipped, failures);
        lock (_gate) { _updates = found; UpdateFailures = failures.ToArray(); UpdatesCheckedAt = Now; }
        Changed();
        return found;
    }

    public OpResult SkipUpdate(string component, string version)
    {
        if (AgentsToTabs.Core.Claude.UpdateCheck.Parse(version) is null) return OpResult.Fail("Unknown version.");
        UpdateSettings(s => s.SkippedVersions[component] = version);
        lock (_gate) _updates.RemoveAll(u => string.Equals(u.Component, component, StringComparison.OrdinalIgnoreCase));
        Changed();
        return OpResult.Success(message: $"Version {version} is skipped. You hear again when a newer one is out.");
    }

    public void SetUpdating(string? component)
    {
        lock (_gate) UpdatingComponent = component;
        Changed();
    }

    public void ReportUpdate(string name, bool ok, string sentence)
    {
        lock (_gate)
        {
            AddNotice(new Notice
            {
                AccountId = ActiveAccountId ?? "", Kind = ok ? "update" : "failure", GroupKey = "update-" + name,
                Headline = ok ? $"{name} updated" : $"{name} update failed", Sentence = sentence,
                ActionLabel = ok ? null : "Open Updates and tools", Action = ok ? null : "settings:components",
            });
        }
        Changed();
    }
    public void RestoreUpdate(string component) => UpdateSettings(s => s.SkippedVersions.Remove(component));

    public void DismissUpdate(string component)
    {
        lock (_gate) _updates.RemoveAll(u => string.Equals(u.Component, component, StringComparison.OrdinalIgnoreCase));
        Changed();
    }

    public OpResult SetAutoUpdateCheck(bool on, bool acceptRisk)
    {
        if (!on && !acceptRisk) return new(false, "Accept the risks of turning off update checks first.", null, new { needsWaiver = true });
        UpdateSettings(s => s.CheckUpdates = on);
        return OpResult.Success(message: on ? "Update checks are on." : "Update checks are off. Check by hand in Settings › Updates and tools.");
    }

    public void ResetAllSettings()
    {
        var keep = MachineSettings.Concat([nameof(AppSettings.StartWithWindows), nameof(AppSettings.NeverStartAutomatically), nameof(AppSettings.ResumeAfterWindowsRestart), nameof(AppSettings.StartMinimized)]).Concat(UserWordLists).ToHashSet(StringComparer.OrdinalIgnoreCase);
        UpdateSettings(s =>
        {
            var defaults = new AppSettings();
            foreach (var p in typeof(AppSettings).GetProperties().Where(p => p.CanWrite && !keep.Contains(p.Name)))
                p.SetValue(s, p.GetValue(defaults));
        });
    }

    public sealed record SettingsLayout(string Section, int Width, int Height, int? Left = null, int? Top = null);

    private SettingsLayout? _layout;
    public SettingsLayout ReadLayout()
    {
        lock (_gate)
        {
            if (_layout is not null) return _layout;
            var saved = Db.Get<SettingsLayout>("ui", "settings-layout") ?? new("General", 0, 0);
            return _layout = saved with { Section = SectionName(saved.Section) };
        }
    }

    public void SaveLayout(string section, int width, int height, int? left = null, int? top = null)
    {
        section = SectionName(section);
        if (!Groups.ContainsKey(section) && section != "Accounts") return;
        lock (_gate)
        {
            if (left is null or < 0 || top is null or < 0) left = top = null;
            var layout = new SettingsLayout(section, Math.Clamp(width, 0, 4000), Math.Clamp(height, 0, 3000), left, top);
            if (_layout == layout) return;
            Db.Put("ui", "settings-layout", null, layout);
            _layout = layout;
        }
    }

    public int SkippedHistoryFiles { get { lock (_gate) return Captures.Values.Sum(c => c.SkippedFiles); } }

    private static readonly Dictionary<string, string[]> Groups = new()
    {
        ["General"] = ["DefaultMode", "SimpleMode", "NoteKind", "CloseToTray", "RestoreTabs", "AutoResumeAfterRestart", "IdleNavigateSeconds", "StaggerSeconds", "MaxConcurrentStarts", "ExternalDiscovery", "WindowsNotifications", "OfferOwnCopy", "ReviseWith"],
        [LookSection] = ["Theme", "AmberWorkspace", "ReducedMotion", "CtrlEnterToSend", "WordWrap", "EditorFontSize", "LearnPhrases"],
        [SpellingSection] = ["GrammarCheck", "AutoCorrect", "SpellingDialect", "SpellingWords", "IgnoredIssues", "DisabledGrammarRules"],
        ["Usage"] = ["UsageDecisionsEnabled", "FiveHourThreshold", "FiveHourMinRemainingHours", "WeeklyThreshold", "EarlyHint90"],
        ["Storage"] = ["RetentionHours", "StorageBudgetBytes", "AdaptiveLowSpace", "ExcludePatterns"],
        [ToolsSection] = ["CheckUpdates", "SkippedVersions"]
    };

    public const string LookSection = "Look and typing";
    public const string SpellingSection = "Spelling";
    public const string ToolsSection = "Updates and tools";

    public static string SectionName(string section) => section switch
    {
        "Appearance" => LookSection,
        "Components" => ToolsSection,
        _ => section,
    };

    private static readonly HashSet<string> LocalEditable = new(StringComparer.OrdinalIgnoreCase)
    {
        nameof(AppSettings.StartWithWindows), nameof(AppSettings.StartMinimized), nameof(AppSettings.ResumeAfterWindowsRestart),
    };

    public static string ResetGroupPrompt(string section) => SectionName(section) switch
    {
        "General" => "Reset General to its defaults? This replaces your choices in this section. Start with Windows, Reopen after Windows restarts and Start minimized stay as they are.",
        SpellingSection => "Reset Spelling to its defaults? Spelling and grammar checks and typo fixes turn on, English goes back to American, and every grammar rule turns back on. Your dictionary and ignored items stay.",
        ToolsSection => "Reset Updates and tools to its defaults? Update checks turn on and skipped versions are shown again. The chosen Claude Code and Notepad++ stay, and so does the chosen Codex.",
        var name => $"Reset {name} to its defaults? This replaces your choices in this section.",
    };

    public OpResult ResetGroup(string section)
    {
        if (!Groups.TryGetValue(SectionName(section), out var names)) return OpResult.Fail("Unknown section.");
        var defaults = new AppSettings();
        UpdateSettings(s =>
        {
            foreach (var name in names.Except(UserWordLists))
            {
                var property = typeof(AppSettings).GetProperty(name)!;
                property.SetValue(s, property.GetValue(defaults));
            }
        });
        return OpResult.Success();
    }

    public static readonly string[] UserWordLists = [nameof(AppSettings.SpellingWords), nameof(AppSettings.IgnoredIssues)];
    public const string SpellCheckRule = "SpellCheck";

    public OpResult ClearSpellingLists()
    {
        UpdateSettings(s => { s.SpellingWords = []; s.IgnoredIssues = []; });
        return OpResult.Success(message: "Your dictionary and ignored items are cleared.");
    }

    private static readonly HashSet<string> Portable = Groups.Where(g => g.Key != ToolsSection).SelectMany(g => g.Value).ToHashSet(StringComparer.OrdinalIgnoreCase);

    public static bool ValidFolders(List<string>? folders) =>
        folders is { Count: <= 500 } && folders.All(f => !string.IsNullOrWhiteSpace(f) && f.Length <= 255 && f == f.Trim()
            && AgentsToTabs.Core.History.ChangeCapture.NormalizeExclude(f) is { } n && n.Split('/').All(seg => !seg.EndsWith('.') && seg.IndexOfAny(Path.GetInvalidFileNameChars()) < 0));

    public static bool ValidPreferences(AppSettings s) => PreferenceProblem(s) is null;

    public static string? PreferenceProblem(AppSettings s)
    {
        if (s.SpellingWords is null || s.SpellingWords.Count > MaxSpellingWords) return $"Your dictionary is full ({MaxSpellingWords} words). Remove some words first.";
        if (s.SpellingWords.Any(w => w is null || w.Length > MaxWordChars)) return $"Words can be up to {MaxWordChars} letters.";
        if (s.SpellingWords.Any(w => w is not null && w.Any(char.IsWhiteSpace))) return "Add one word at a time, without spaces.";
        if (s.SpellingWords.Distinct(StringComparer.Ordinal).Count() != s.SpellingWords.Count) return "That word is already in your dictionary.";
        if (!ValidWords(s.SpellingWords, MaxSpellingWords, MaxWordChars, true)) return "A word has characters that are not allowed.";
        if (!ValidWords(s.IgnoredIssues, MaxIgnoredIssues, 300, false)) return $"Up to {MaxIgnoredIssues} items can be ignored everywhere. Show some again first.";
        if (!ValidWords(s.DisabledGrammarRules, 500, 100, true)) return "That grammar rule list is not valid.";
        if (s.DisabledGrammarRules.Contains(SpellCheckRule, StringComparer.OrdinalIgnoreCase)) return "Spelling is turned off with Check spelling and grammar, not as a rule.";
        if (!ValidFolders(s.ExcludePatterns)) return "Check the folder names: use a name or a path inside the project, without wildcards.";
        return LegacyValid(s) ? null : "Check the allowed values.";
    }

    public static readonly string[] SpellingDialects = ["american", "british", "australian", "canadian", "indian"];
    public static readonly string[] ReviseEngines = ["auto", "claude", "codex"];

    private static bool LegacyValid(AppSettings s) =>
        Enum.IsDefined(s.DefaultMode) && s.Theme is "system" or "light" or "dark" or "contrast" &&
        s.NoteKind is "text" or "audio" && SpellingDialects.Contains(s.SpellingDialect) && ReviseEngines.Contains(s.ReviseWith) && ValidFolders(s.ExcludePatterns) &&
        s.RetentionHours is >= 1 and <= 168 && s.StorageBudgetBytes is >= 107374182 and <= 214748364800 &&
        s.StaggerSeconds is >= 0 and <= 60 && s.MaxConcurrentStarts is >= 1 and <= 10 &&
        s.IdleNavigateSeconds is >= 0 and <= 120 && s.EditorFontSize is >= 10 and <= 28 &&
        s.FiveHourThreshold is >= 50 and <= 99 && s.WeeklyThreshold is >= 50 and <= 99.5 &&
        s.FiveHourMinRemainingHours is >= 0 and <= 5;

    public const int MaxSpellingWords = 5000, MaxWordChars = 64, MaxIgnoredIssues = 2000;

    public static bool ValidWords(List<string>? list, int max, int chars, bool noSpaces) =>
        list is not null && list.Count <= max && list.Distinct(StringComparer.Ordinal).Count() == list.Count &&
        list.All(w => w is { Length: > 0 } && w.Length <= chars && w == w.Trim() && !w.Any(c => char.IsControl(c) && (noSpaces || c != '\u0001')) && (!noSpaces || !w.Any(char.IsWhiteSpace)));

    public static bool Editable(string name) => Portable.Contains(name) || LocalEditable.Contains(name);

    public string ExportSettingsJson()
    {
        var doc = JsonSerializer.SerializeToNode(Json.Clone(Settings), Json.Options)!.AsObject();
        foreach (var name in doc.Select(x => x.Key).Where(n => !Portable.Contains(n)).ToList()) doc.Remove(name);
        doc["format"] = "agentstotabs-settings-1";
        return doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
    }

    public OpResult ImportSettingsJson(string json, Func<string, bool>? confirm = null)
    {
        JsonElement root;
        try { root = JsonDocument.Parse(json).RootElement.Clone(); }
        catch (JsonException) { return OpResult.Fail("This file is not a settings file."); }
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("format", out var f) || f.ValueKind != JsonValueKind.String || f.GetString() != "agentstotabs-settings-1")
            return OpResult.Fail("This file is not an Agents To Tabs settings file.");
        var before = Settings;
        var trial = Json.Clone(before);
        var changes = new List<string>();
        var skipped = 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in root.EnumerateObject())
        {
            if (item.Name == "format") continue;
            if (!Portable.Contains(item.Name)) { skipped++; continue; }
            if (!seen.Add(item.Name)) return OpResult.Fail("Duplicate setting: " + item.Name);
            var pi = typeof(AppSettings).GetProperty(item.Name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.IgnoreCase)!;
            try
            {
                var value = JsonSerializer.Deserialize(item.Value.GetRawText(), pi.PropertyType, Json.Options);
                if (value is null || value is PermissionMode mode && (!Enum.IsDefined(mode) || item.Value.ValueKind != JsonValueKind.String))
                    return OpResult.Fail("Invalid setting: " + pi.Name);
                if (pi.Name == nameof(AppSettings.MaxConcurrentStarts) && value is int count) value = Math.Clamp(count, 1, 10);
                if (value is List<string> folders && ValidFolders(folders)) value = folders.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                pi.SetValue(trial, value);
                if (Json.Serialize(pi.GetValue(before)) != Json.Serialize(value))
                {
                    var label = System.Text.RegularExpressions.Regex.Replace(pi.Name, "(?<!^)[A-Z]", " $0");
                    changes.Add(label + " → " + (value is List<string> list ? list.Count + " folder exclusions" : value.ToString()));
                }
            }
            catch (JsonException) { return OpResult.Fail("Invalid setting: " + pi.Name); }
        }
        if (trial.DefaultMode == PermissionMode.Turbo && !before.TurboRiskAccepted)
            return OpResult.Fail("Review and accept Turbo in General before importing this file.");
        if (!ValidPreferences(trial)) return OpResult.Fail("This backup contains invalid values. Check the ranges and folder names.");
        if (changes.Count == 0) return OpResult.Success(message: $"No changes. Skipped {skipped} unsupported settings.");
        if (confirm != null && !confirm(string.Join("\n", changes) + $"\n\nSkipped {skipped} unsupported settings. Shorter history or smaller storage limits can permanently remove older versions."))
            return OpResult.Fail("Nothing was imported.");
        lock (_gate)
        {
            if (Settings != before) return OpResult.Fail("Settings changed. Review the import again.");
            UpdateSettings(s =>
            {
                foreach (var p in typeof(AppSettings).GetProperties().Where(p => Portable.Contains(p.Name))) p.SetValue(s, p.GetValue(trial));
            });
        }
        return OpResult.Success(message: $"Imported {changes.Count} changes. Skipped {skipped} unsupported settings.");
    }

    public object? ResetSetting(string name)
    {
        var defaults = new AppSettings();
        var prop = typeof(AppSettings).GetProperties().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
        if (prop is null || !prop.CanWrite) return null;
        var value = prop.GetValue(defaults);
        UpdateSettings(s => prop.SetValue(s, value));
        return value;
    }

    public CleanupReport RunCleanup()
    {
        CleanupReport report;
        try { SweepAttachments(TimeSpan.FromDays(2)); } catch (IOException) { }
        try { report = Retention.Run(Settings, Now); }
        catch (Exception e)
        {
            report = new(0, 0, 0, 0, 0, 0, false, "Cleanup failed: " + e.Message, null, null, false);
        }
        lock (_gate)
        {
            LastCleanup = report;
            if (report.EarlyExpiration && ActiveAccountId is { } acc)
            {
                AddNotice(new Notice
                {
                    AccountId = acc, Kind = "info", GroupKey = "cleanup-" + Now.ToString("yyyyMMddHH"),
                    Headline = "History expired early",
                    Sentence = $"Removed {report.EvictedChanges} older saves through {report.EvictedThrough?.ToLocalTime():g} because of {report.Cause}.",
                    ActionLabel = "Storage settings", Action = "settings:storage",
                });
            }
            foreach (var n in Notices.Values.Where(n => n.Resolved && Now - n.Created > TimeSpan.FromHours(Settings.RetentionHours)).ToList())
            {
                Notices.Remove(n.Id);
                Db.Delete("notice", n.Id);
            }
        }
        Changed();
        return report;
    }
}

public sealed class StorageNotPrivateException(string message) : Exception(message);

public sealed class InstanceLockedException(string message) : Exception(message);
