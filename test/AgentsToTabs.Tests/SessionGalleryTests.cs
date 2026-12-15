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
    public async Task PickingAModeMakesItTheDefaultExceptTurbo()
    {
        using var f = new CoordinatorFixture((_, _) => throw new InvalidOperationException("no terminal in this test"));
        var a = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        f.C.SwitchAccount(a);
        Assert.Equal(PermissionMode.Project, f.C.Settings.DefaultMode);
        var m = f.NewMission(a, f.ProjectA.Path);
        var set = await f.C.SetMode(m, PermissionMode.Restricted);
        Assert.True(set.Ok, set.Message);
        Assert.Equal(PermissionMode.Restricted, f.C.Settings.DefaultMode);
        await f.C.SetMode(m, PermissionMode.Turbo);
        Assert.Equal(PermissionMode.Restricted, f.C.Settings.DefaultMode);
    }

    [Fact]
    public void AFolderOfAnotherAccountNamesItsOwnerSoTheUiCanStartThere()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        var b = f.C.AddAccount(AccountKind.Subscription, "Work").Id!;
        f.C.SwitchAccount(a);
        f.NewMission(a, f.ProjectA.Path);
        var sub = Directory.CreateDirectory(Path.Combine(f.ProjectA.Path, "sub")).FullName;
        f.C.SwitchAccount(b);
        var r = f.C.NewSession(b, sub, Priority.Normal, null);
        Assert.False(r.Ok);
        var data = JsonSerializer.SerializeToElement(r.Data);
        Assert.True(data.GetProperty("needsTransfer").GetBoolean());
        Assert.Equal(a, data.GetProperty("ownerId").GetString());
        Assert.Equal("Personal", data.GetProperty("owner").GetString());
        f.C.SwitchAccount(a);
        Assert.True(f.C.NewSession(a, sub, Priority.Normal, null).Ok);
    }

    [Fact]
    public void SummaryRequestsNeedAKindAndAnId()
    {
        Assert.Equal("kind", AgentsToTabs.Core.Domain.RequestSchema.Missing("finder.summary", JsonDocument.Parse("{}").RootElement));
        Assert.Equal("id", AgentsToTabs.Core.Domain.RequestSchema.Missing("finder.summary", JsonDocument.Parse("{\"kind\":\"mission\"}").RootElement));
    }
}
