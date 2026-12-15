using AgentsToTabs.Core.Model;
using Xunit;

namespace AgentsToTabs.Tests;

public class SubmissionReceiptTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void OnlyIdenticalAttachmentsCanReuseAReceipt(bool withImage)
    {
        using var f = new CoordinatorFixture((_, _) => new FakeTerminal());
        var c = f.C;
        var account = c.AddAccount(AccountKind.Subscription, "Source").Id!;
        var mission = f.NewMission(account, f.ProjectA.Path);
        var view = c.Workspace(account).Tabs.Single().ViewId;
        var draft = c.GetDrafts(mission).Single();
        var image = c.AddAttachment(mission, "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+jR5kAAAAASUVORK5CYII=");
        Assert.True(image.Ok);
        string[] attachments = [image.Id!];
        var first = c.Submit(view, 0, "read this", draft.Id, attachments: withImage ? attachments : null);
        Assert.True(first.Ok, first.Message);
        var retry = c.Submit(view, 0, "read this", draft.Id, attachments: withImage ? attachments : []);
        Assert.True(retry.Ok, retry.Message);
        Assert.Equal(first.Id, retry.Id);
        var changed = c.Submit(view, 0, "read this", draft.Id, attachments: withImage ? null : attachments);
        Assert.False(changed.Ok, "The old receipt accepted a different set of images.");
        Assert.Single(c.Queue);
        Assert.Equal(withImage ? 1 : 0, c.Queue[first.Id!].Attachments?.Count ?? 0);
    }
}
