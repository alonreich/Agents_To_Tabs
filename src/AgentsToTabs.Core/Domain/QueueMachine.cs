using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Core.Domain;

public enum Actor { User, Scheduler, Evidence, Recovery }

public static class QueueMachine
{
    private static readonly Dictionary<(QueueState From, QueueState To), Actor[]> Allowed = new()
    {
        [(QueueState.Draft, QueueState.Approved)] = [Actor.User],
        [(QueueState.Approved, QueueState.Reserved)] = [Actor.Scheduler],
        [(QueueState.Approved, QueueState.Canceled)] = [Actor.User],
        [(QueueState.Approved, QueueState.Blocked)] = [Actor.Scheduler, Actor.Recovery],
        [(QueueState.Blocked, QueueState.Approved)] = [Actor.User],
        [(QueueState.Blocked, QueueState.Canceled)] = [Actor.User],
        [(QueueState.Reserved, QueueState.Approved)] = [Actor.Scheduler, Actor.Recovery],
        [(QueueState.Reserved, QueueState.DispatchAttempted)] = [Actor.Scheduler],
        [(QueueState.Reserved, QueueState.Canceled)] = [Actor.User],
        [(QueueState.DispatchAttempted, QueueState.Submitted)] = [Actor.Evidence, Actor.User],
        [(QueueState.DispatchAttempted, QueueState.Approved)] = [Actor.Recovery],
        [(QueueState.Submitted, QueueState.ResultUnknown)] = [Actor.User, Actor.Recovery],
        [(QueueState.DispatchAttempted, QueueState.DeliveryUncertain)] = [Actor.Scheduler, Actor.Recovery],
        [(QueueState.DispatchAttempted, QueueState.Interrupted)] = [Actor.User, Actor.Evidence],
        [(QueueState.Submitted, QueueState.Processing)] = [Actor.Evidence],
        [(QueueState.Submitted, QueueState.Finished)] = [Actor.Evidence],
        [(QueueState.Submitted, QueueState.Failed)] = [Actor.Evidence],
        [(QueueState.Submitted, QueueState.Interrupted)] = [Actor.User, Actor.Evidence, Actor.Recovery],
        [(QueueState.Processing, QueueState.Finished)] = [Actor.Evidence],
        [(QueueState.Processing, QueueState.Failed)] = [Actor.Evidence],
        [(QueueState.Processing, QueueState.Interrupted)] = [Actor.User, Actor.Evidence, Actor.Recovery],
        [(QueueState.DeliveryUncertain, QueueState.Submitted)] = [Actor.User, Actor.Evidence],
        [(QueueState.DeliveryUncertain, QueueState.Canceled)] = [Actor.User],
        [(QueueState.DeliveryUncertain, QueueState.Finished)] = [Actor.Evidence],
    };

    public static bool CanTransition(QueueState from, QueueState to, Actor actor) =>
        Allowed.TryGetValue((from, to), out var actors) && actors.Contains(actor);

    public static void Transition(QueueItem item, QueueState to, Actor actor, string? outcome = null)
    {
        if (!CanTransition(item.State, to, actor))
            throw new InvalidOperationException($"{actor} may not move {item.Id} from {item.State} to {to}.");
        item.State = to;
        var now = DateTimeOffset.UtcNow;
        switch (to)
        {
            case QueueState.DispatchAttempted: item.DispatchAttemptAt = now; break;
            case QueueState.Submitted: item.SubmittedAt ??= now; break;
            case QueueState.Finished or QueueState.Failed or QueueState.Interrupted or QueueState.Canceled or QueueState.ResultUnknown:
                item.FinishedAt = now; break;
        }
        if (outcome is not null) item.Outcome = outcome;
    }

    public static bool IsPending(QueueState s) => s is QueueState.Approved or QueueState.Blocked or QueueState.Reserved;
    public static bool IsInFlight(QueueState s) => s is QueueState.DispatchAttempted or QueueState.Submitted or QueueState.Processing;
    public static bool IsTerminal(QueueState s) => s is QueueState.Finished or QueueState.Failed or QueueState.Interrupted or QueueState.Canceled or QueueState.ResultUnknown;

    public static QueueItem Revise(QueueItem item, string newProtectedText, string newHash)
    {
        if (!IsPending(item.State))
            throw new InvalidOperationException("Only queued entries can be edited. Use Stop & Edit once dispatch has begun.");
        item.Revision++;
        item.ProtectedText = newProtectedText;
        item.TextHash = newHash;
        item.State = QueueState.Approved;
        return item;
    }
}
