using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Core.Coordinator;

public sealed partial class Coordinator
{
    public const string ExitUser = "user";
    public const string ExitWindows = "windows";
    public const string ExitRunning = "running";

    public const string ContinueAfterRestartText =
        "The app was closed by Windows (a restart, an update or a power loss) while you were working. Continue the task from where you stopped. Check the last step first, because it may not have finished.";

    public const string ContinueAfterNetworkText =
        "The connection dropped while you were working (for example the computer went to sleep). Continue the task from where you stopped. Check the last step first, because it may not have finished.";

    public static readonly TimeSpan SleepGap = TimeSpan.FromSeconds(30);
    public const int MaxNetworkContinuesPerHour = 3;

    public bool PickedUpAfterSystemStop { get; private set; }
    public DateTimeOffset? LastWake { get; private set; }

    private long _lastTickMs;
    private readonly Dictionary<string, List<DateTimeOffset>> _networkContinues = new();

    public static string Plural(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";

    public bool LastExitByUser()
    {
        var clean = Db.Get<string[]>("ui", "clean-exit")?.FirstOrDefault() == "1";
        var kind = Db.Get<string[]>("ui", "exit-kind")?.FirstOrDefault();
        return clean && kind != ExitWindows;
    }

    public void PrepareForSystemShutdown()
    {
        lock (_gate)
        {
            foreach (var r in Runs.Values)
                if (Missions.TryGetValue(r.MissionId, out var m)) { m.LastRunState = r.State.ToString(); SaveMission(m); }
            foreach (var q in Queue.Values.Where(q => q.State == QueueState.Reserved)) { q.State = QueueState.Approved; SaveQueue(q); }
            Db.Put("ui", "exit-kind", null, new[] { ExitWindows });
            LogEvent("system-shutdown", ActiveAccountId, null, null, new { runs = Runs.Count });
        }
    }

    internal QueueItem EnqueueContinueLocked(Mission m, string text, string origin)
    {
        var item = new QueueItem
        {
            MissionId = m.Id, ProtectedText = Protector.ProtectString(DraftScope(m.AccountId), text),
            TextHash = Hash(text), Origin = origin, State = QueueState.Approved,
            Order = Queue.Values.Where(q => q.MissionId == m.Id).Select(q => q.Order).DefaultIfEmpty(1).Min() - 1,
            PeerRevision = PeerRevision.GetValueOrDefault(m.ProjectId),
        };
        Queue[item.Id] = item;
        SaveQueue(item);
        LogEvent("auto-continue", m.AccountId, m.Id, null, new { origin, item = item.Id });
        return item;
    }

    private void CheckForSleepLocked()
    {
        var now = Environment.TickCount64;
        var prior = _lastTickMs;
        _lastTickMs = now;
        if (prior == 0) return;
        var gap = TimeSpan.FromMilliseconds(now - prior);
        if (gap > SleepGap) ResumedAfterPauseLocked(gap);
    }

    internal void ResumedAfterPauseLocked(TimeSpan gap)
    {
        foreach (var q in Queue.Values.Where(q => q.State == QueueState.DispatchAttempted && q.DispatchAttemptAt is not null))
        {
            q.DispatchAttemptAt = q.DispatchAttemptAt!.Value + gap;
            SaveQueue(q);
        }
        foreach (var r in Runs.Values) r.Lease.Touch();
        LastWake = Now;
        LogEvent("system-resumed", ActiveAccountId, null, null, new { seconds = (int)gap.TotalSeconds });
    }

    internal void ResumedAfterPauseForTests(TimeSpan gap) { lock (_gate) ResumedAfterPauseLocked(gap); }

    private void ContinueAfterNetworkDropLocked(Run run, RefusalKind kind)
    {
        if (kind != RefusalKind.Connectivity) return;
        if (!Missions.TryGetValue(run.MissionId, out var m) || m.Status != MissionStatus.Open || !m.Started) return;
        var list = _networkContinues.TryGetValue(m.Id, out var l) ? l : _networkContinues[m.Id] = [];
        list.RemoveAll(t => Now - t > TimeSpan.FromHours(1));
        if (list.Count >= MaxNetworkContinuesPerHour) return;
        if (Queue.Values.Any(q => q.MissionId == m.Id && q.Origin == "network" && !QueueMachine.IsTerminal(q.State))) return;
        list.Add(Now);
        EnqueueContinueLocked(m, ContinueAfterNetworkText, "network");
    }
}
