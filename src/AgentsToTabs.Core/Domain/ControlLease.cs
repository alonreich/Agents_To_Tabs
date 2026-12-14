namespace AgentsToTabs.Core.Domain;

public sealed record MutationContext(string RunId, string AccountId, long OwnerGeneration, string ViewId, long LeaseGeneration, string OperationId);

/// <summary>
/// One controller, many views. A renewable lease with a monotonically increasing generation. Each mutation
/// supplies run, account, owner generation, view and lease generation; stale, replayed or misdirected commands fail.
/// </summary>
public sealed class ControlLease
{
    private readonly Lock _lock = new();
    private readonly HashSet<string> _seenOps = [];
    private readonly Queue<string> _opOrder = new();

    public string RunId { get; }
    public string AccountId { get; }
    public string? ControllerViewId { get; private set; }
    public long Generation { get; private set; }
    public DateTimeOffset LastHeartbeat { get; private set; } = DateTimeOffset.UtcNow;
    public TimeSpan Grace { get; set; } = TimeSpan.FromSeconds(20);
    public HashSet<string> Views { get; } = [];

    public ControlLease(string runId, string accountId)
    {
        RunId = runId;
        AccountId = accountId;
    }

    public bool IsController(string viewId) { lock (_lock) return ControllerViewId == viewId; }

    /// <summary>Adds a view. The first view (or a view reclaiming an unoccupied slot) becomes controller; others mirror.</summary>
    public bool Attach(string viewId)
    {
        lock (_lock)
        {
            Views.Add(viewId);
            if (ControllerViewId is null)
            {
                ControllerViewId = viewId;
                Generation++;
                LastHeartbeat = DateTimeOffset.UtcNow;
                return true;
            }
            return ControllerViewId == viewId;
        }
    }

    public void Detach(string viewId)
    {
        lock (_lock)
        {
            Views.Remove(viewId);
            if (ControllerViewId == viewId)
            {
                // Background keeps the controller slot available; a mirror can explicitly take control.
                ControllerViewId = null;
                Generation++;
            }
        }
    }

    /// <summary>
    /// Take Control: the caller must have already frozen the prior writer and saved its drafts.
    /// Advances the generation and revokes the old writer in one step. Never presses Enter.
    /// </summary>
    public long TakeControl(string viewId)
    {
        lock (_lock)
        {
            if (!Views.Contains(viewId)) throw new InvalidOperationException("View is not attached to this run.");
            ControllerViewId = viewId;
            Generation++;
            LastHeartbeat = DateTimeOffset.UtcNow;
            return Generation;
        }
    }

    public void Heartbeat(string viewId)
    {
        lock (_lock) if (ControllerViewId == viewId) LastHeartbeat = DateTimeOffset.UtcNow;
    }

    /// <summary>Revokes control after the grace interval without heartbeat. Returns true if revoked.</summary>
    public bool ExpireIfSilent(DateTimeOffset now)
    {
        lock (_lock)
        {
            if (ControllerViewId is null || now - LastHeartbeat <= Grace) return false;
            ControllerViewId = null;
            Generation++;
            return true;
        }
    }

    /// <summary>Validates a mutation. Rejects stale generation, wrong view/run/account and replayed operation IDs.</summary>
    public string? Validate(MutationContext ctx, long currentOwnerGeneration)
    {
        lock (_lock)
        {
            if (ctx.RunId != RunId) return "Command targets a different run.";
            if (ctx.AccountId != AccountId) return "Command targets a different account.";
            if (ctx.OwnerGeneration != currentOwnerGeneration) return "Project ownership changed.";
            if (ControllerViewId != ctx.ViewId) return "This view is a live mirror. Take Control first.";
            if (ctx.LeaseGeneration != Generation) return "Control moved to another view.";
            if (!_seenOps.Add(ctx.OperationId)) return "Duplicate operation ignored.";
            _opOrder.Enqueue(ctx.OperationId);
            while (_opOrder.Count > 4096) _seenOps.Remove(_opOrder.Dequeue());
            LastHeartbeat = DateTimeOffset.UtcNow;
            return null;
        }
    }
}
