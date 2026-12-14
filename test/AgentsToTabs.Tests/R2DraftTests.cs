using System.Text;
using AgentsToTabs.Core;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;
using Xunit;

namespace AgentsToTabs.Tests;

public class R2DraftTests
{
    private static (CoordinatorFixture F, string M, string Draft, string File) Synced(string text)
    {
        var f = new CoordinatorFixture();
        f.C.LaunchExternalEditor = _ => { };
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var d = f.C.GetDrafts(m).Single(x => x.Kind == "main");
        Assert.True(f.C.SaveDraftText(d.Id, text, d.Revision, true, 0, 0, 0).Ok);
        var r = f.C.OpenInNotepadPlusPlus(d.Id);
        Assert.True(r.Ok, r.Message);
        Assert.Contains("plain text", r.Message);
        var path = f.C.Drafts[d.Id].ExternalPath!;
        Assert.Equal(text, File.ReadAllText(path));
        return (f, m, d.Id, path);
    }

    private static string Text(CoordinatorFixture f, string draftId) => f.C.GetDrafts(f.C.Drafts[draftId].MissionId).Single(x => x.Id == draftId).Text;

    private static void Save(CoordinatorFixture f, string draftId, string text)
    {
        var rev = f.C.Drafts[draftId].Revision;
        Assert.True(f.C.SaveDraftText(draftId, text, rev, true, 0, 0, 0).Ok);
    }

    [Fact]
    public void R2_40_ExternalEditAfterThreeAppSavesMergesAgainstTheExactBase()
    {
        var (f, _, id, path) = Synced("one\ntwo\nthree\n");
        using var _f = f;
        Save(f, id, "one\ntwo\nthree v1\n");
        Save(f, id, "one\ntwo\nthree v2\n");
        Save(f, id, "one\ntwo\nthree v3\n");
        Assert.Equal("one\ntwo\nthree v3\n", File.ReadAllText(path));
        File.WriteAllText(path, "ONE from npp\ntwo\nthree v3\n");
        f.C.OnExternalSave(f.C.ExternalWatches[id]);
        Assert.Equal("ONE from npp\ntwo\nthree v3\n", Text(f, id));
        Assert.Equal("synced", f.C.Drafts[id].ExternalState);
        f.C.OnExternalSave(f.C.ExternalWatches[id]);
        Assert.Equal("ONE from npp\ntwo\nthree v3\n", Text(f, id));
    }

    [Fact]
    public void R2_40_AppSaveNeverOverwritesAnUnprocessedExternalSave()
    {
        var (f, _, id, path) = Synced("a\nb\nc\n");
        using var _f = f;
        File.WriteAllText(path, "a\nb\nc from npp\n");
        Save(f, id, "a from app\nb\nc\n");
        var disk = File.ReadAllText(path);
        Assert.Contains("c from npp", Text(f, id));
        Assert.Contains("a from app", Text(f, id));
        Assert.Contains("c from npp", disk);
    }

    [Fact]
    public void R2_40_EditWhileTheAppWasClosedIsMergedOnTheNextStart()
    {
        var (f, _, id, path) = Synced("x\ny\n");
        using var _f = f;
        f.C.Dispose();
        File.WriteAllText(path, "x\ny\nadded while closed\n");
        using var c2 = new Coordinator(new CoordinatorOptions
        {
            Paths = new AppPaths(f.Data.Path), StartTimers = false, HardenFolders = false,
            ClaudeExeOverride = Path.Combine(Environment.SystemDirectory, "cmd.exe"), Clock = () => f.Clock, TimeZone = TimeZoneInfo.Utc, ForeignClaudeProcesses = _ => 0,
        });
        c2.Start();
        var mission = c2.Drafts[id].MissionId;
        for (var i = 0; i < 50 && !c2.GetDrafts(mission).Single(x => x.Id == id).Text.Contains("added while closed"); i++) Thread.Sleep(100);
        Assert.Contains("added while closed", c2.GetDrafts(mission).Single(x => x.Id == id).Text);
    }

    [Fact]
    public void R2_40_LateSaveAfterSendBecomesARecoveryDraft()
    {
        var (f, m, id, path) = Synced("send me\n");
        using var _f = f;
        var view = f.C.Workspace(f.C.Drafts[id].AccountId).Tabs.Single(t => t.MissionId == m).ViewId;
        Assert.True(f.C.Submit(view, 0, "send me\n", id).Ok);
        File.WriteAllText(path, "send me\nlate words\n");
        f.C.OnExternalSave(f.C.ExternalWatches[id]);
        Assert.Contains(f.C.GetDrafts(m), d => d.Kind == "recovered" && d.Text.Contains("late words"));
        Assert.DoesNotContain(f.C.GetDrafts(m), d => d.Kind == "main" && d.Text.Contains("late words"));
    }

    [Fact]
    public void R2_41_ConflictShowsPartsKeepsBothVersionsAndBlocksMarkers()
    {
        var (f, m, id, path) = Synced("same\nline\n");
        using var _f = f;
        Assert.True(f.C.SaveDraftText(id, "same\nline from app\n", f.C.Drafts[id].Revision, false, 0, 0, 0).Ok);
        File.WriteAllText(path, "same\nline from npp\n");
        f.C.OnExternalSave(f.C.ExternalWatches[id]);
        Assert.Equal("conflict", f.C.Drafts[id].ExternalState);
        var info = System.Text.Json.JsonSerializer.SerializeToElement(f.C.DraftConflictParts(id));
        Assert.True(info.GetProperty("hasBase").GetBoolean());
        Assert.Equal(1, info.GetProperty("parts").GetArrayLength());
        var merged = info.GetProperty("merged").GetString()!;
        Assert.False(f.C.ResolveDraftConflict(id, merged).Ok);
        var view = f.C.Workspace(f.C.Drafts[id].AccountId).Tabs.Single(t => t.MissionId == m).ViewId;
        Assert.False(f.C.Submit(view, 0, merged, id).Ok);
        Assert.True(f.C.ResolveDraftConflict(id, "same\nline from app\nline from npp\n").Ok);
        var history = f.C.DraftHistory(id).Select(x => System.Text.Json.JsonSerializer.SerializeToElement(x).GetProperty("text").GetString()).ToList();
        Assert.Contains("same\nline from app\n", history);
        Assert.Contains("same\nline from npp\n", history);
        Assert.Equal("same\nline from app\nline from npp\n", File.ReadAllText(path));
    }

    [Fact]
    public void R2_42_LastAcknowledgedTextSurvivesARestartAndStaleBaseMerges()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var d = f.C.GetDrafts(m).Single(x => x.Kind == "main");
        Assert.True(f.C.SaveDraftText(d.Id, "first\nsecond\n", d.Revision, false, 3, 5, 12.5).Ok);
        var stale = f.C.Drafts[d.Id].Revision;
        Assert.True(f.C.SaveDraftText(d.Id, "first\nsecond\nthird\n", stale, false, 0, 0, 0).Ok);
        Assert.True(f.C.SaveDraftText(d.Id, "zero\nfirst\nsecond\n", stale, false, 0, 0, 0).Ok);
        var text = f.C.GetDrafts(m).Single(x => x.Id == d.Id).Text;
        Assert.Contains("zero", text);
        Assert.Contains("third", text);
        f.C.Dispose();
        using var c2 = new Coordinator(new CoordinatorOptions
        {
            Paths = new AppPaths(f.Data.Path), StartTimers = false, HardenFolders = false,
            ClaudeExeOverride = Path.Combine(Environment.SystemDirectory, "cmd.exe"), Clock = () => f.Clock, TimeZone = TimeZoneInfo.Utc, ForeignClaudeProcesses = _ => 0,
        });
        c2.Start();
        Assert.Equal(text, c2.GetDrafts(m).Single(x => x.Id == d.Id).Text);
    }
}
