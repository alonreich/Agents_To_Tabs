namespace AgentsToTabs.Core.Domain;

public sealed record MutationContext(string RunId, string AccountId, long OwnerGeneration, string ViewId, long LeaseGeneration, string OperationId);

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
                ControllerViewId = null;
                LastControllerViewId = null;
                Generation++;
            }
        }
    }

    public long TakeControl(string viewId)
    {
        lock (_lock)
        {
            if (!Views.Contains(viewId)) throw new InvalidOperationException("View is not attached to this run.");
            ControllerViewId = viewId;
            LastControllerViewId = null;
            Generation++;
            LastHeartbeat = DateTimeOffset.UtcNow;
            return Generation;
        }
    }

    public string? LastControllerViewId { get; private set; }

    public bool Heartbeat(string viewId)
    {
        lock (_lock)
        {
            if (ControllerViewId == viewId) { LastHeartbeat = DateTimeOffset.UtcNow; return false; }
            if (ControllerViewId is not null || LastControllerViewId != viewId || !Views.Contains(viewId)) return false;
            ControllerViewId = viewId;
            LastControllerViewId = null;
            Generation++;
            LastHeartbeat = DateTimeOffset.UtcNow;
            return true;
        }
    }

    public void Touch()
    {
        lock (_lock) LastHeartbeat = DateTimeOffset.UtcNow;
    }

    public bool ExpireIfSilent(DateTimeOffset now)
    {
        lock (_lock)
        {
            if (ControllerViewId is null || now - LastHeartbeat <= Grace) return false;
            LastControllerViewId = ControllerViewId;
            ControllerViewId = null;
            Generation++;
            return true;
        }
    }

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
