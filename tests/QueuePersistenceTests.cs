using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Domain;
using Xunit;

namespace AgentsToTabs.Tests;

public sealed class QueuePersistenceTests : IDisposable
{
    private readonly CoordinatorFixture fixture = new((_, _) => new FakeTerminal());
    private Coordinator C => fixture.C;
    private readonly QueueItem original;

    public QueuePersistenceTests()
    {
        fixture.Clock = DateTimeOffset.UtcNow;
        var account = C.AddAccount(AccountKind.Subscription, "Source").Id!;
        fixture.NewMission(account, fixture.ProjectA.Path);
        var view = C.Workspace(account).Tabs.Single();
        var result = C.Submit(view.ViewId, 0, "original", null);
        Assert.True(result.Ok, result.Message);
        original = C.Queue[result.Id!];
    }

    public void Dispose() => fixture.Dispose();

    private void FailWrite(Action attempt, bool replacement = false)
    {
        var negate = replacement ? "NOT" : "";
        C.Db.Exec($"CREATE TEMP TRIGGER unavailable BEFORE INSERT ON docs WHEN NEW.kind='queue' AND {negate} EXISTS(SELECT 1 FROM docs WHERE kind='queue' AND id=NEW.id) BEGIN SELECT RAISE(ABORT,'write refused'); END");
        try { attempt(); }
        finally { C.Db.Exec("DROP TRIGGER unavailable"); }
    }

    [Fact]
    public void FailedCancellationCanBeRetried()
    {
        FailWrite(() => Assert.False(C.CancelQueued(original.Id).Ok));
        Assert.Equal(QueueState.Approved, original.State);
        Assert.Equal(original.State, Assert.Single(C.Db.All<QueueItem>("queue")).State);
        Assert.True(C.CancelQueued(original.Id).Ok);
        Assert.Equal(QueueState.Canceled, original.State);
    }

    [Fact]
    public void FailedUndoCannotLeaveAnApprovedMessage()
    {
        Assert.True(C.CancelQueued(original.Id).Ok);
        FailWrite(() => Assert.False(C.RestoreQueued(original.Id).Ok), true);
        Assert.Single(C.Queue);
        Assert.Single(C.Db.All<QueueItem>("queue"));
        Assert.True(C.RestoreQueued(original.Id).Ok);
        Assert.True(C.RestoreQueued(original.Id).Ok);
        var replacement = Assert.Single(C.Queue.Values, x => x.State == QueueState.Approved);
        Assert.Equal(original.Id, replacement.SupersedesId);
        Assert.Equal(2, C.Db.All<QueueItem>("queue").Count);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ResendIsAtomicWhenEitherWriteFails(bool replacement)
    {
        lock (C.GateForTests)
        {
            original.State = QueueState.DeliveryUncertain;
            C.SaveQueue(original);
            C.Hold(original.MissionId, HoldKinds.DeliveryUncertain);
        }
        FailWrite(() => Assert.False(C.ResolveDelivery(original.Id, "resend").Ok), replacement);
        Assert.Equal(QueueState.DeliveryUncertain, Assert.Single(C.Queue.Values).State);
        Assert.Equal(QueueState.DeliveryUncertain, Assert.Single(C.Db.All<QueueItem>("queue")).State);
        Assert.Contains(HoldKinds.DeliveryUncertain, C.Missions[original.MissionId].Holds);
        Assert.True(C.ResolveDelivery(original.Id, "resend").Ok);
        Assert.False(C.ResolveDelivery(original.Id, "resend").Ok);
        Assert.Single(C.Db.All<QueueItem>("queue"), x => x.State == QueueState.Approved);
    }

    [Fact]
    public void FailedEditDoesNotReplaceTheApprovedMessage()
    {
        FailWrite(() => Assert.False(C.EditQueued(original.Id, "changed").Ok));
        Assert.Equal("original", C.QueueText(C.Queue[original.Id]));
        Assert.Equal("original", C.QueueText(Assert.Single(C.Db.All<QueueItem>("queue"))));
        Assert.True(C.EditQueued(original.Id, "retry").Ok);
        Assert.Equal("retry", C.QueueText(Assert.Single(C.Db.All<QueueItem>("queue"))));
    }
}
