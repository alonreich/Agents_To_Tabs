using System.Text.Json;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Model;
using Xunit;

namespace AgentsToTabs.Tests;

public class MemoTests
{
    private static byte[] Wave(double seconds)
    {
        const int rate = 32000;
        var data = (int)(seconds * rate);
        var b = new byte[44 + data];
        "RIFF"u8.CopyTo(b);
        BitConverter.GetBytes(36 + data).CopyTo(b, 4);
        "WAVEfmt "u8.CopyTo(b.AsSpan(8));
        BitConverter.GetBytes(16).CopyTo(b, 16);
        BitConverter.GetBytes((short)1).CopyTo(b, 20);
        BitConverter.GetBytes((short)1).CopyTo(b, 22);
        BitConverter.GetBytes(16000).CopyTo(b, 24);
        BitConverter.GetBytes(rate).CopyTo(b, 28);
        BitConverter.GetBytes((short)2).CopyTo(b, 32);
        BitConverter.GetBytes((short)16).CopyTo(b, 34);
        "data"u8.CopyTo(b.AsSpan(36));
        BitConverter.GetBytes(data).CopyTo(b, 40);
        for (var i = 44; i < b.Length; i++) b[i] = (byte)(i * 7);
        return b;
    }

    [Fact]
    public void AMemoIsSealedOnDiskReadBackAndShownInTheSnapshot()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        f.C.SwitchAccount(a);
        var m = f.NewMission(a, f.ProjectA.Path);
        var wav = Wave(3);
        var r = f.C.SaveMemo(m, wav);
        Assert.True(r.Ok, r.Message);
        Assert.Equal(3, f.C.Missions[m].NoteMemoSeconds, 1);
        Assert.Equal(wav, f.C.ReadMemo(m));
        var onDisk = File.ReadAllBytes(Path.Combine(f.C.Paths.Root, "memos", m + ".bin"));
        Assert.False(onDisk.AsSpan().IndexOf(wav.AsSpan(44, 64)) >= 0);
        Assert.Contains("\"memo\":{\"seconds\":3", JsonSerializer.Serialize(f.C.Snapshot()));
        Assert.True(f.C.DeleteMemo(m).Ok);
        Assert.Null(f.C.ReadMemo(m));
        Assert.False(File.Exists(Path.Combine(f.C.Paths.Root, "memos", m + ".bin")));
        Assert.Contains("\"memo\":null", JsonSerializer.Serialize(f.C.Snapshot()));
    }

    [Fact]
    public void BadShortOrLongRecordingsAreRefused()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        f.C.SwitchAccount(a);
        var m = f.NewMission(a, f.ProjectA.Path);
        Assert.False(f.C.SaveMemo(m, null).Ok);
        Assert.False(f.C.SaveMemo(m, [1, 2, 3]).Ok);
        Assert.False(f.C.SaveMemo(m, Wave(0.1)).Ok);
        Assert.False(f.C.SaveMemo(m, Wave(Coordinator.MaxMemoSeconds + 10)).Ok);
        Assert.False(f.C.SaveMemo("msn-missing", Wave(2)).Ok);
        Assert.Equal(0, f.C.Missions[m].NoteMemoSeconds);
    }

    [Fact]
    public void AMemoFromAnotherSessionIsNotPlayedHere()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "Personal").Id!;
        f.C.SwitchAccount(a);
        var m1 = f.NewMission(a, f.ProjectA.Path);
        var m2 = f.NewMission(a, f.ProjectA.Path);
        Assert.True(f.C.SaveMemo(m1, Wave(2)).Ok);
        Assert.True(f.C.SaveMemo(m2, Wave(2)).Ok);
        File.Copy(Path.Combine(f.C.Paths.Root, "memos", m1 + ".bin"), Path.Combine(f.C.Paths.Root, "memos", m2 + ".bin"), true);
        Assert.Null(f.C.ReadMemo(m2));
    }

    [Fact]
    public void MemoRequestsAreCheckedAndSettingsDefaultToVoiceMemos()
    {
        foreach (var n in new[] { "memo.start", "memo.stop", "memo.delete" }) Assert.Contains(n, Coordinator.MissionMutations);
        foreach (var n in new[] { "memo.start", "memo.stop", "memo.play", "memo.delete" })
            Assert.Equal("missionId", AgentsToTabs.Core.Domain.RequestSchema.Missing(n, JsonDocument.Parse("{}").RootElement));
        using var f = new CoordinatorFixture();
        Assert.Equal("audio", f.C.Settings.NoteKind);
        Assert.True(f.C.Settings.SimpleMode);
        f.C.UpdateSettings(s => s.NoteKind = "video");
        Assert.Equal("audio", f.C.Settings.NoteKind);
        f.C.UpdateSettings(s => s.NoteKind = "text");
        Assert.Equal("text", f.C.Settings.NoteKind);
    }
}
