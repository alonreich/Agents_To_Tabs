using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.Handover;
using AgentsToTabs.Core.Model;
using Xunit;

namespace AgentsToTabs.Tests;

public class TransferIdentityTests
{
    [Theory]
    [InlineData("{}")]
    [InlineData("{")]
    [InlineData("""{"oauthAccount":{"accountUuid":"other"}}""")]
    public async Task ChangedReceiverCanRetryOnlyAfterFreshVerification(string replacement)
    {
        using var f = new CoordinatorFixture((_, _) => new FakeTerminal());
        var c = f.C;
        var source = c.AddAccount(AccountKind.Subscription, "Source").Id!;
        var target = c.AddAccount(AccountKind.Subscription, "Receiver").Id!;
        f.SignInProfile(source, source);
        f.SignInProfile(target, target);
        var mission = f.NewMission(source, f.ProjectA.Path);
        var project = c.Missions[mission].ProjectId;
        var old = c.PrepareTransfer(project, target, [mission], true);
        Assert.False(old.Blocked);
        File.WriteAllText(Path.Combine(c.Accounts[target].ConfigDir!, ".claude.json"), replacement);
        Assert.False((await c.CommitTransfer(old.Id, old.Hash, false, false)).Ok);
        Assert.Equal(source, c.Projects[project].OwnerAccountId);
        Assert.DoesNotContain(HoldKinds.Transfer, c.Missions[mission].Holds);
        Assert.False(File.Exists(Path.Combine(f.ProjectA.Path, HandoverDocument.FileName)));
        f.SignInProfile(target, target);
        Assert.False((await c.CommitTransfer(old.Id, old.Hash, false, false)).Ok);
        var fresh = c.PrepareTransfer(project, target, [mission], true);
        Assert.False(fresh.Blocked, fresh.BlockReason);
        Assert.True((await c.CommitTransfer(fresh.Id, fresh.Hash, false, false)).Ok);
        Assert.Equal(target, c.Projects[project].OwnerAccountId);
        var successor = Assert.Single(c.Missions.Values, m => m.TransferredFromMissionId == mission);
        Assert.Equal(target, successor.AccountId);
        Assert.Single(c.Queue.Values, q => q.MissionId == successor.Id);
    }
}
