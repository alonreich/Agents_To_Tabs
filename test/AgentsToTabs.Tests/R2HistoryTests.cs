using System.Text;
using AgentsToTabs.Core;
using AgentsToTabs.Core.Coordinator;
using AgentsToTabs.Core.Domain;
using AgentsToTabs.Core.History;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;
using Xunit;

namespace AgentsToTabs.Tests;

public class R2HistoryTests
{
    private static Coordinator Reopen(CoordinatorFixture f)
    {
        var c = new Coordinator(new CoordinatorOptions
        {
            Paths = new AppPaths(f.Data.Path), StartTimers = false, HardenFolders = false,
            ClaudeExeOverride = Path.Combine(Environment.SystemDirectory, "cmd.exe"), Clock = () => f.Clock, TimeZone = TimeZoneInfo.Utc,
            ForeignClaudeProcesses = _ => 0,
        });
        c.Start();
        return c;
    }

    private static ChangeRecord Change(Coordinator c, string accountId, string missionId, string rel, string? before, string? after, string kind = "modify", string attribution = "confirmed", string? oldPath = null)
    {
        var m = c.GetMission(missionId)!;
        var p = c.GetProject(m.ProjectId)!;
        var exp = DateTimeOffset.UtcNow.AddDays(1);
        var rec = new ChangeRecord
        {
            ProjectId = p.Id, AccountId = accountId, OwnerGeneration = p.OwnerGeneration, At = DateTimeOffset.UtcNow, Path = rel, OldPath = oldPath,
            OldHash = before is null ? null : c.Blobs.Put(accountId, Encoding.UTF8.GetBytes(before), exp),
            NewHash = after is null ? null : c.Blobs.Put(accountId, Encoding.UTF8.GetBytes(after), exp),
            Kind = kind, Attribution = attribution, MissionId = missionId, PromptId = "prompt-1",
        };
        rec.Id = HistoryStore.Insert(c.Db, rec, exp);
        return rec;
    }

    [Fact]
    public void R2_33_SameContentSavedBeforeTheToolStartedIsNotConfirmed()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var pid = f.C.GetMission(m)!.ProjectId;
        var full = PathPolicy.Normalize(Path.Combine(f.ProjectA.Path, "a.txt"));
        lock (f.C.GateForTests)
            f.C.RecentWrites.Add(new WriteEvidence(pid, "run-1", m, "p1", full, f.Clock, "Write", true, "hash-x", Started: f.Clock));
        Assert.NotEqual("confirmed", f.C.Attribute(pid, "a.txt", f.Clock.AddSeconds(-30), "hash-x").Kind);
        Assert.Equal("confirmed", f.C.Attribute(pid, "a.txt", f.Clock.AddSeconds(1), "hash-x").Kind);
        Assert.NotEqual("confirmed", f.C.Attribute(pid, "a.txt", f.Clock.AddSeconds(1), "other-hash").Kind);
    }

    [Fact]
    public void R2_33_TwoSessionsWithTheSameContentAreOnlyPossibleAndNoSessionMeansOutside()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m1 = f.NewMission(a, f.ProjectA.Path);
        var m2 = f.NewMission(a, f.ProjectA.Path);
        var pid = f.C.GetMission(m1)!.ProjectId;
        Assert.Equal("external", f.C.Attribute(pid, "b.txt", f.Clock, "h").Kind);
        var full = PathPolicy.Normalize(Path.Combine(f.ProjectA.Path, "b.txt"));
        lock (f.C.GateForTests)
        {
            f.C.RecentWrites.Add(new WriteEvidence(pid, "r1", m1, null, full, f.Clock, "Edit", true, "h"));
            f.C.RecentWrites.Add(new WriteEvidence(pid, "r2", m2, null, full, f.Clock, "Edit", true, "h"));
        }
        Assert.Equal("possible", f.C.Attribute(pid, "b.txt", f.Clock, "h").Kind);
    }

    [Fact]
    public void R2_33_UndoSetsUseOnlyConfirmedChanges()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        Change(f.C, a, m, "x.txt", "1", "2");
        Change(f.C, a, m, "y.txt", "1", "2", attribution: "possible");
        Change(f.C, a, m, "z.txt", "1", "2", attribution: "external");
        Assert.Equal(["x.txt"], f.C.History.ForSet(m, null).Select(c => c.Path).ToList());
    }

    [Fact]
    public void R2_35_LinkToTheOldNameFollowsTheRename()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        Change(f.C, a, m, "old name.txt", "1", "2");
        Change(f.C, a, m, "new name.txt", "2", "2", kind: "rename", oldPath: "old name.txt");
        Change(f.C, a, m, "new name.txt", "2", "3");
        var r = f.C.ResolveFileLink(m, "`old name.txt:12`,")!;
        Assert.Equal("new name.txt", r.Path);
        Assert.Equal(12, r.Line);
        Assert.Null(r.Ambiguous);
        Assert.True((r.Choose?.Count ?? 0) >= 2);
    }

    [Fact]
    public void R2_35_LatestIsNotClaimedWhenSomeoneElseChangedTheFileLater()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var m2 = f.NewMission(a, f.ProjectA.Path);
        Change(f.C, a, m, "s.txt", "1", "2");
        Change(f.C, a, m, "s.txt", "2", "3", attribution: "possible");
        var later = Change(f.C, a, m2, "s.txt", "3", "4");
        var r = f.C.ResolveFileLink(m, "s.txt")!;
        Assert.Equal(later.Id, r.NewestInProject);
        Assert.DoesNotContain(r.Choose!, c => c.Id == r.NewestInProject);
    }

    [Fact]
    public void R2_36_CursorPagingReachesEveryRetainedChangeOnceWhileNewOnesArrive()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var pid = f.C.GetMission(m)!.ProjectId;
        var p = f.C.GetProject(pid)!;
        var exp = DateTimeOffset.UtcNow.AddDays(1);
        lock (f.C.GateForTests)
            f.C.Db.InTransaction(() =>
            {
                for (var i = 0; i < 2501; i++)
                    HistoryStore.Insert(f.C.Db, new ChangeRecord { ProjectId = pid, AccountId = a, OwnerGeneration = p.OwnerGeneration, At = DateTimeOffset.UtcNow, Path = $"f{i}.txt", MissionId = m, Attribution = "confirmed" }, exp);
            });
        var seen = new List<long>();
        long? before = null;
        var (first, _) = f.C.History.Page(m, null, a, null, null, 200);
        var newest = first.Max(c => c.Id);
        while (true)
        {
            var (items, more) = f.C.History.Page(m, null, a, before, null, 200);
            seen.AddRange(items.Select(c => c.Id));
            if (seen.Count == 400)
                HistoryStore.Insert(f.C.Db, new ChangeRecord { ProjectId = pid, AccountId = a, OwnerGeneration = p.OwnerGeneration, At = DateTimeOffset.UtcNow, Path = "late.txt", MissionId = m, Attribution = "confirmed" }, exp);
            if (!more) break;
            before = items.Min(c => c.Id);
        }
        Assert.Equal(2501, seen.Count);
        Assert.Equal(seen.Count, seen.Distinct().Count());
        var (fresh, _) = f.C.History.Page(m, null, a, null, newest, 200);
        Assert.Single(fresh, c => c.Path == "late.txt");
        Assert.True(f.C.History.ForMission(m, -1).Count > 2000);
    }

    private static (CoordinatorFixture F, string A, string M, string[] Files) ThreeFileSet()
    {
        var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var files = new[] { "one.txt", "two.txt", "three.txt" };
        foreach (var n in files)
        {
            File.WriteAllText(Path.Combine(f.ProjectA.Path, n), "new " + n + "\n");
            Change(f.C, a, m, n, "old " + n + "\n", "new " + n + "\n");
        }
        return (f, a, m, files);
    }

    private static Dictionary<string, string?> Hashes(Coordinator c, string m)
    {
        var (_, items, err) = c.BuildRestoreSet(m, null);
        Assert.Null(err);
        return items.ToDictionary(i => i.Preview.Path, i => i.Preview.CurrentHash, StringComparer.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void R2_38_CrashMidRestoreIsFinishedOrRolledBackAfterRestart(bool finish)
    {
        var (f, a, m, files) = ThreeFileSet();
        using var _f = f;
        var hashes = Hashes(f.C, m);
        f.C.FailRestoreAfter = 1;
        Assert.Throws<IOException>(() => f.C.ApplyRestoreSet(m, null, hashes));
        f.C.Dispose();
        var restored = files.Count(n => File.ReadAllText(Path.Combine(f.ProjectA.Path, n)) == "old " + n + "\n");
        Assert.Equal(1, restored);
        using var c2 = Reopen(f);
        var j = Assert.Single(c2.RestoreJournals("review"));
        Assert.Contains(HoldKinds.Review, c2.GetMission(m)!.Holds);
        Assert.Equal(1, j.Steps.Count(s => s.Outcome == "restored"));
        Assert.True(c2.ResolveInterruptedRestore(j.Id, finish).Ok);
        foreach (var n in files)
            Assert.Equal((finish ? "old " : "new ") + n + "\n", File.ReadAllText(Path.Combine(f.ProjectA.Path, n)));
        Assert.DoesNotContain(HoldKinds.Review, c2.GetMission(m)!.Holds);
        Assert.False(c2.ResolveInterruptedRestore(j.Id, finish).Ok);
    }

    [Fact]
    public void R2_38_ExternalEditAfterTheCrashIsKept()
    {
        var (f, a, m, files) = ThreeFileSet();
        using var _f = f;
        var hashes = Hashes(f.C, m);
        f.C.FailRestoreAfter = 2;
        Assert.Throws<IOException>(() => f.C.ApplyRestoreSet(m, null, hashes));
        f.C.Dispose();
        File.WriteAllText(Path.Combine(f.ProjectA.Path, "one.txt"), "edited by hand\n");
        using var c2 = Reopen(f);
        var j = Assert.Single(c2.RestoreJournals("review"));
        var r = c2.ResolveInterruptedRestore(j.Id, false);
        Assert.True(r.Ok);
        Assert.Contains("one.txt", r.Message);
        Assert.Equal("edited by hand\n", File.ReadAllText(Path.Combine(f.ProjectA.Path, "one.txt")));
        Assert.Equal("new two.txt\n", File.ReadAllText(Path.Combine(f.ProjectA.Path, "two.txt")));
        Assert.Equal("new three.txt\n", File.ReadAllText(Path.Combine(f.ProjectA.Path, "three.txt")));
        c2.Dispose();
        using var c3 = Reopen(f);
        Assert.Empty(c3.RestoreJournals("running", "review"));
    }

    [Fact]
    public void R2_38_CompletedRestoreLeavesNoProtectedCopies()
    {
        var (f, a, m, files) = ThreeFileSet();
        using var _f = f;
        var applied = f.C.ApplyRestoreSet(m, null, Hashes(f.C, m));
        Assert.True(applied.Ok, applied.Message);
        Assert.Single(f.C.RestoreJournals("done"));
        Assert.Equal(0L, Convert.ToInt64(f.C.Db.Scalar("SELECT COUNT(*) FROM blobs WHERE protected=1")));
    }

    [Fact]
    public void R2_39_InventorySeparatesKeptDataAndCleanupRemovesOldLogsButNotProtectedCopies()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var hash = f.C.Blobs.Put(a, Encoding.UTF8.GetBytes(new string('k', 5000)), DateTimeOffset.UtcNow.AddDays(-1));
        f.C.Blobs.SetProtected(a, hash, true);
        var inv = f.C.Retention.Inventory();
        Assert.Contains(inv, i => i.Protected && i.Name.StartsWith("Recovery") && i.Bytes > 0);
        Assert.Contains(inv, i => i.Protected && i.Name.StartsWith("Sign-in"));
        Assert.Equal(inv.Where(i => !i.Protected).Sum(i => i.Bytes), f.C.Retention.UsedBytes());
        Directory.CreateDirectory(f.C.Paths.Diagnostics);
        var oldLog = Path.Combine(f.C.Paths.Diagnostics, "old.log");
        File.WriteAllText(oldLog, "x");
        File.SetLastWriteTimeUtc(oldLog, f.Clock.UtcDateTime.AddDays(-8));
        var newLog = Path.Combine(f.C.Paths.Diagnostics, "new.log");
        File.WriteAllText(newLog, "x");
        File.SetLastWriteTimeUtc(newLog, f.Clock.UtcDateTime.AddDays(-1));
        f.C.Retention.Run(f.C.Settings, f.Clock);
        Assert.False(File.Exists(oldLog));
        Assert.True(File.Exists(newLog));
        Assert.NotNull(f.C.Blobs.Get(a, hash));
    }

    [Fact]
    public void R2_37_TwoSeparateLinesInOneBlockAreUndoneAndLaterEditsSurvive()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var file = Path.Combine(f.ProjectA.Path, "r.txt");
        var c = Change(f.C, a, m, "r.txt", "x\nx\nx\nx\n", "y1\ny2\ny3\ny4\n");
        File.WriteAllText(file, "y1\ny2\ny3\ny4\nlater line\n");
        var lines = f.C.History.DiffFor(c).Diff.Lines;
        var pick = new List<int>();
        foreach (var text in new[] { "y1", "y3" }) pick.Add(lines.FindIndex(l => l.Op == AgentsToTabs.Core.Diff.LineOp.Insert && l.Text == text));
        var deletes = lines.Select((l, i) => (l, i)).Where(x => x.l.Op == AgentsToTabs.Core.Diff.LineOp.Delete).Select(x => x.i).ToList();
        pick.Add(deletes[0]);
        pick.Add(deletes[2]);
        var pv = f.C.History.PreviewRestore(c, f.ProjectA.Path, null, pick);
        Assert.True(pv.CanApply, pv.Reason);
        Assert.Contains("later line", pv.Proposed);
        Assert.Contains("y2", pv.Proposed);
        Assert.Contains("y4", pv.Proposed);
        Assert.DoesNotContain("y1", pv.Proposed);
        Assert.DoesNotContain("y3", pv.Proposed);
        var bad = f.C.History.PreviewRestore(c, f.ProjectA.Path, null, [lines.FindIndex(l => l.Op == AgentsToTabs.Core.Diff.LineOp.Equal) is var eq and >= 0 ? eq : 999]);
        Assert.False(bad.CanApply);
    }

    [Fact]
    public void R2_37_RestoreKeepsTheByteOrderMark()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var file = Path.Combine(f.ProjectA.Path, "bom.txt");
        var c = Change(f.C, a, m, "bom.txt", "old\n", "new\n");
        File.WriteAllBytes(file, [0xEF, 0xBB, 0xBF, .. Encoding.UTF8.GetBytes("new\n")]);
        var pv = f.C.History.PreviewRestore(c, f.ProjectA.Path, wholeFile: true);
        Assert.True(f.C.RestoreChange(c.Id, null, pv.CurrentHash, whole: true).Ok);
        var bytes = File.ReadAllBytes(file);
        Assert.Equal([0xEF, 0xBB, 0xBF], bytes[..3]);
        Assert.Equal("old\n", Encoding.UTF8.GetString(bytes[3..]));
    }

    [Fact]
    public void R2_37_NamedCheckpointOverThreeFilesRestoresAndLeavesNoJunk()
    {
        using var f = new CoordinatorFixture();
        var a = f.C.AddAccount(AccountKind.Subscription, "A").Id!;
        var m = f.NewMission(a, f.ProjectA.Path);
        var names = new[] { "a.txt", "sub\\b.txt", "c d.txt" };
        Directory.CreateDirectory(Path.Combine(f.ProjectA.Path, "sub"));
        foreach (var n in names) File.WriteAllText(Path.Combine(f.ProjectA.Path, n), "v1 " + n);
        var cp = f.C.CreateCheckpoint(m, "Before refactor", names.ToList());
        Assert.True(cp.Ok, cp.Message);
        foreach (var n in names) File.WriteAllText(Path.Combine(f.ProjectA.Path, n), "v2 " + n);
        var (err, items) = f.C.PreviewCheckpoint(cp.Id!);
        Assert.Null(err);
        Assert.Equal(3, items.Count);
        var r = f.C.ApplyCheckpoint(cp.Id!, items.ToDictionary(i => i.Path, i => i.Preview.CurrentHash));
        Assert.True(r.Ok, r.Message);
        foreach (var n in names) Assert.Equal("v1 " + n, File.ReadAllText(Path.Combine(f.ProjectA.Path, n)));
        var all = Directory.GetFiles(f.ProjectA.Path, "*", SearchOption.AllDirectories).Select(x => Path.GetRelativePath(f.ProjectA.Path, x)).OrderBy(x => x).ToList();
        Assert.Equal(names.OrderBy(x => x).ToList(), all);
        Assert.Single(f.C.RestoreJournals("done"));
    }
}
