using System.Text.Json;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Model;
using Xunit;

namespace AgentsToTabs.Tests;

public class SessionNoteTests
{
    [Fact]
    public void ANoteIsSavedTidiedAndShownInTabsAndSessions()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        f.C.SwitchAccount(a);
        var m = f.NewMission(a, f.ProjectA.Path);
        Assert.True(f.C.SetNote(m, "  Mobile tap bug\r\n next: add a test  ").Ok);
        Assert.Equal("Mobile tap bug next: add a test", f.C.Missions[m].UserNote);
        Assert.Contains("\"note\":\"Mobile tap bug next: add a test\"", JsonSerializer.Serialize(f.C.Snapshot()));
        var row = f.C.Search(a, "", "all", out _).Single(r => r.Id == m);
        Assert.Equal("Mobile tap bug next: add a test", row.UserNote);
        Assert.Contains(f.C.Search(a, "tap bug", "all", out _), r => r.Id == m);
    }

    [Fact]
    public void ALongNoteIsCutAndAnEmptyNoteClearsIt()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        f.C.SwitchAccount(a);
        var m = f.NewMission(a, f.ProjectA.Path);
        Assert.True(f.C.SetNote(m, new string('x', 500)).Ok);
        Assert.Equal(Coordinator.NoteMaxLength, f.C.Missions[m].UserNote.Length);
        Assert.True(f.C.SetNote(m, "   ").Ok);
        Assert.Equal("", f.C.Missions[m].UserNote);
        Assert.Null(f.C.Search(a, "", "all", out _).Single(r => r.Id == m).UserNote);
        Assert.False(f.C.SetNote("msn-missing", "x").Ok);
    }

    [Fact]
    public void NoteChangesAreCheckedLikeOtherSessionChanges()
    {
        Assert.Contains("note", Coordinator.MissionMutations);
        Assert.Equal("missionId", AgentsToTabs.Core.Domain.RequestSchema.Missing("note", JsonDocument.Parse("{}").RootElement));
    }
}
