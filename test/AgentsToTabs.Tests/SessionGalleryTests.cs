using System.Text.Json;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Model;
using Xunit;

namespace AgentsToTabs.Tests;

public class SessionGalleryTests
{
    private static string Line(string type, object content) =>
        JsonSerializer.Serialize(new { type, message = new { role = type, content } });

    [Fact]
    public void SummaryShowsTheLastLinesOfClaudesLastReplyWithoutMarkdown()
    {
        var s = Coordinator.SummaryFrom([
            Line("user", "Fix the checkout"),
            Line("assistant", new object[] { new { type = "text", text = "Looking now." } }),
            Line("assistant", new object[] { new { type = "tool_use", name = "Read" }, new { type = "text", text = "## Done\n\n- **Fixed** the `total`\nline three\nline four" } }),
            Line("user", new object[] { new { type = "tool_result", content = "ok" } }),
        ]);
        Assert.Equal("Fixed the total\nline three\nline four", s);
    }

    [Fact]
    public void SummaryFallsBackToTheLastPromptAndIgnoresBrokenLines()
    {
        Assert.Equal("Only a question", Coordinator.SummaryFrom(["{broken", Line("user", "<command-name>/x</command-name>"), Line("user", "Only a question")]));
        Assert.Null(Coordinator.SummaryFrom([]));
    }

    [Fact]
    public void SessionSummaryReadsTheSessionTranscript()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        f.C.SwitchAccount(a);
        var m = f.NewMission(a, f.ProjectA.Path);
        var path = f.C.TranscriptPathForTests(m);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, [Line("user", "hi"), Line("assistant", new object[] { new { type = "text", text = "All tests pass." } })]);
        Assert.Equal("All tests pass.", f.C.SessionSummary("mission", m));
        Assert.Null(f.C.SessionSummary("mission", "msn-missing"));
        Assert.Null(f.C.SessionSummary("external", "not-discovered"));
    }

    [Fact]
    public async Task PickingAModeForOneTabNeverChangesTheDefault()
    {
        using var f = new CoordinatorFixture((_, _) => throw new InvalidOperationException("no terminal in this test"));
        var a = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        f.C.SwitchAccount(a);
        Assert.Equal(PermissionMode.Project, f.C.Settings.DefaultMode);
        var m = f.NewMission(a, f.ProjectA.Path);
        var set = await f.C.SetMode(m, PermissionMode.Restricted);
        Assert.True(set.Ok, set.Message);
        Assert.Equal(PermissionMode.Restricted, f.C.Missions[m].Mode);
        Assert.Equal(PermissionMode.Project, f.C.Settings.DefaultMode);
        var refused = await f.C.SetMode(m, PermissionMode.Turbo);
        Assert.False(refused.Ok);
        Assert.Equal(PermissionMode.Project, f.C.Settings.DefaultMode);
        Assert.True(f.C.AcceptRisk("turbo").Ok);
        Assert.True((await f.C.SetMode(m, PermissionMode.Turbo)).Ok);
        Assert.Equal(PermissionMode.Turbo, f.C.Missions[m].Mode);
        Assert.Equal(PermissionMode.Project, f.C.Settings.DefaultMode);
    }

    [Fact]
    public void TwoAccountsWorkInTheSameFolderWithSeparateProjects()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        var b = f.C.AddAccount(AccountKind.Subscription, "Work").Id!;
        f.C.SwitchAccount(a);
        var ma = f.NewMission(a, f.ProjectA.Path);
        var pa = f.C.Missions[ma].ProjectId;
        var genA = f.C.Projects[pa].OwnerGeneration;
        var sub = Directory.CreateDirectory(Path.Combine(f.ProjectA.Path, "sub")).FullName;
        f.C.SwitchAccount(b);
        var rb = f.C.NewSession(b, f.ProjectA.Path, Priority.Normal, null);
        Assert.True(rb.Ok, rb.Message);
        var pb = f.C.Missions[rb.Id!].ProjectId;
        Assert.NotEqual(pa, pb);
        Assert.Equal(b, f.C.Projects[pb].OwnerAccountId);
        Assert.Equal(a, f.C.Projects[pa].OwnerAccountId);
        Assert.Equal(genA, f.C.Projects[pa].OwnerGeneration);
        Assert.True(f.C.NewSession(b, sub, Priority.Normal, null).Ok);
        Assert.Equal(pb, f.C.ClaimProject(f.ProjectA.Path, b).ProjectId);
        Assert.Equal(pa, f.C.ClaimProject(f.ProjectA.Path, a).ProjectId);
    }

    [Fact]
    public void SharedFolderHandoverSectionsDoNotCollideAndTransferIntoAnOwnCopyIsRefused()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        var b = f.C.AddAccount(AccountKind.Subscription, "Work").Id!;
        f.C.SwitchAccount(a);
        var ma = f.NewMission(a, f.ProjectA.Path);
        f.C.SwitchAccount(b);
        var mb = f.C.NewSession(b, f.ProjectA.Path, Priority.Normal, null).Id!;
        Assert.Equal(f.C.Missions[ma].TabNumber, f.C.Missions[mb].TabNumber);
        var planA = f.C.PrepareHandover(f.C.Missions[ma].ProjectId, [ma], null);
        var planB = f.C.PrepareHandover(f.C.Missions[mb].ProjectId, [mb], null);
        Assert.Contains("agentstotabs:mission M01 begin", planA.Text);
        Assert.Contains($"agentstotabs:mission M01-{b[^4..]} begin", planB.Text);
        f.C.Accounts[b].VerifiedPrincipal = "work-principal";
        f.C.Accounts[a].VerifiedPrincipal = "personal-principal";
        var t = f.C.PrepareTransfer(f.C.Missions[ma].ProjectId, b, [ma], true);
        Assert.Contains("already has its own sessions in this folder", t.BlockReason);
    }

    [Fact]
    public void SummaryRequestsNeedAKindAndAnId()
    {
        Assert.Equal("kind", AgentsToTabs.Core.Domain.RequestSchema.Missing("finder.summary", JsonDocument.Parse("{}").RootElement));
        Assert.Equal("id", AgentsToTabs.Core.Domain.RequestSchema.Missing("finder.summary", JsonDocument.Parse("{\"kind\":\"mission\"}").RootElement));
    }
}
