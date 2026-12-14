using System.Text;
using AgentsToTabs.Core.Diff;
using AgentsToTabs.Core.Handover;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;
using AgentsToTabs.Core.Terminal;
using Xunit;

namespace AgentsToTabs.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = Directory.CreateTempSubdirectory("att-test-").FullName;
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(Path, true); } catch { }
    }
}

public class DiffTests
{
    [Fact]
    public void ComputesInsertsAndDeletes()
    {
        var d = LineDiff.Compute("a\nb\nc\n", "a\nB\nc\nd\n");
        Assert.Equal(2, d.Added);
        Assert.Equal(1, d.Removed);
        Assert.False(d.Truncated);
        Assert.Equal(2, d.Hunks(0).Count);
    }

    [Fact]
    public void IdenticalHasNoChanges()
    {
        var d = LineDiff.Compute("x\ny", "x\ny");
        Assert.Equal(0, d.Added + d.Removed);
    }

    [Fact]
    public void IntralineEmphasisOnReplacement()
    {
        var d = LineDiff.Compute("var speed = 10;", "var speed = 20;");
        Assert.Contains(d.Lines, l => l.Emphasis is not null);
    }

    [Fact]
    public void HugeDivergentInputFallsBackWithReason()
    {
        var a = string.Join('\n', Enumerable.Range(0, 9000).Select(i => "a" + i));
        var b = string.Join('\n', Enumerable.Range(0, 9000).Select(i => "b" + i));
        var d = LineDiff.Compute(a, b);
        Assert.True(d.Truncated);
        Assert.NotNull(d.Reason);
        Assert.Equal(9000, d.Added);
    }

    [Fact]
    public void MergeIndependentEdits()
    {
        var m = Merge3.Merge("1\n2\n3\n4\n", "1-ours\n2\n3\n4\n", "1\n2\n3\n4-theirs\n");
        Assert.True(m.Clean);
        Assert.Equal("1-ours\n2\n3\n4-theirs\n", m.Text);
    }

    [Fact]
    public void MergeOverlapConflicts()
    {
        var m = Merge3.Merge("x\n", "ours\n", "theirs\n");
        Assert.False(m.Clean);
        Assert.Contains("ours", m.Text);
        Assert.Contains("theirs", m.Text);
    }

    [Fact]
    public void RevertKeepsLaterUnrelatedEdits()
    {
        var before = "a\nb\nc\nd\n";
        var after = "a\nB\nc\nd\n";     // the change to undo
        var current = "a\nB\nc\nD\n";   // someone edited later
        var r = Merge3.Revert(before, after, current);
        Assert.True(r.Clean);
        Assert.Equal("a\nb\nc\nD\n", r.Text);
    }
}

public class StorageTests
{
    [Fact]
    public void DbMigratesAndStoresDocuments()
    {
        using var t = new TempDir();
        using (var db = new Db(System.IO.Path.Combine(t.Path, "s.db")))
        {
            Assert.True(Convert.ToInt64(db.Scalar("PRAGMA user_version")) >= 3);
            Assert.True(db.IntegrityOk());
            db.Put("mission", "m1", "acc", new Mission { Title = "Hello" });
            Assert.Equal("Hello", db.Get<Mission>("mission", "m1")!.Title);
            db.Delete("mission", "m1");
            Assert.Null(db.Get<Mission>("mission", "m1"));
        }
        using var db2 = new Db(System.IO.Path.Combine(t.Path, "s.db"));
        Assert.True(Convert.ToInt64(db2.Scalar("PRAGMA user_version")) >= 3);
    }

    [Fact]
    public void TransactionRollsBack()
    {
        using var t = new TempDir();
        using var db = new Db(System.IO.Path.Combine(t.Path, "s.db"));
        Assert.ThrowsAny<Exception>(() => db.InTransaction(() =>
        {
            db.Put("mission", "m1", "acc", new Mission());
            throw new InvalidOperationException("boom");
        }));
        Assert.Null(db.Get<Mission>("mission", "m1"));
    }

    [Fact]
    public void ProtectorRoundTripsAndSeparatesScopes()
    {
        using var t = new TempDir();
        var p = new Protector(System.IO.Path.Combine(t.Path, "keys"));
        var enc = p.ProtectString("acc1", "secret prompt");
        Assert.DoesNotContain("secret", enc);
        Assert.Equal("secret prompt", p.UnprotectString("acc1", enc));
        Assert.ThrowsAny<Exception>(() => p.UnprotectString("acc2", enc));
    }

    [Fact]
    public void DpapiSecretRoundTrip()
    {
        var e = Protector.ProtectSecret("value-123");
        Assert.NotEqual("value-123", e);
        Assert.Equal("value-123", Protector.UnprotectSecret(e));
    }

    [Fact]
    public void BlobStoreDedupesEncryptsAndVerifies()
    {
        using var t = new TempDir();
        var paths = new AppPaths(t.Path);
        paths.EnsureCreated(harden: false);
        using var db = new Db(System.IO.Path.Combine(paths.Data, "state.db"));
        var blobs = new BlobStore(paths, db, new Protector(paths.Keys));
        var content = Encoding.UTF8.GetBytes(string.Concat(Enumerable.Repeat("hello world ", 200)));
        var h1 = blobs.Put("acc", content, DateTimeOffset.UtcNow.AddDays(1));
        var h2 = blobs.Put("acc", content, DateTimeOffset.UtcNow.AddDays(2));
        Assert.Equal(h1, h2);
        Assert.Equal(content, blobs.Get("acc", h1));
        var files = Directory.GetFiles(paths.Blobs, "*", SearchOption.AllDirectories);
        Assert.NotEmpty(files);
        Assert.All(files, f => Assert.DoesNotContain("hello world", File.ReadAllText(f)));
        Assert.True(blobs.StoredBytes() < content.Length);
    }
}

public class HandoverTests
{
    private static HandoverInput Input(string root, params HandoverMission[] ms) => new() { ProjectName = "demo", ProjectRoot = root, Missions = ms.ToList() };
    private static HandoverMission M(string id, string title, string next = "Continue") => new() { StableId = id, MissionId = "mid-" + id, Title = title, NextStep = next };

    [Fact]
    public void CheckpointReplacesOnlyOwnSectionAndKeepsUserText()
    {
        using var t = new TempDir();
        var first = HandoverDocument.BuildCheckpoint(null, Input(t.Path, M("M01", "Alpha"), M("M02", "Beta")));
        var withUser = first.Text + "\nMy own note that must survive.\n";
        var second = HandoverDocument.BuildCheckpoint(withUser, Input(t.Path, M("M01", "Alpha v2", "New step")));
        Assert.Contains("Alpha v2", second.Text);
        Assert.Contains("Beta", second.Text);
        Assert.Contains("My own note that must survive.", second.Text);
        Assert.DoesNotContain("Alpha\n", second.Text.Replace("Alpha v2", ""));
    }

    [Fact]
    public void TransferEditionContainsOnlySelected()
    {
        using var t = new TempDir();
        var existing = HandoverDocument.BuildCheckpoint(null, Input(t.Path, M("M01", "Alpha"), M("M02", "Beta"))).Text;
        var ed = HandoverDocument.BuildTransferEdition(existing, Input(t.Path, M("M02", "Beta")), userContentReviewed: true);
        Assert.Contains("Beta", ed.Text);
        Assert.DoesNotContain("Alpha", ed.Text);
    }

    [Fact]
    public void TransferBlockedUntilUserContentReviewed()
    {
        using var t = new TempDir();
        var existing = HandoverDocument.BuildCheckpoint(null, Input(t.Path, M("M01", "Alpha"))).Text + "\nUser paragraph.\n";
        var ed = HandoverDocument.BuildTransferEdition(existing, Input(t.Path, M("M01", "Alpha")), userContentReviewed: false);
        Assert.True(ed.Blocked);
    }

    [Fact]
    public void SecretsAreFlagged()
    {
        Assert.NotEmpty(HandoverDocument.ScanSecrets("token: ghp_abcdefghijklmnopqrstuv"));
        Assert.Empty(HandoverDocument.ScanSecrets("Fix the timeline view"));
    }

    [Fact]
    public void PublishVerifiesExpectedVersionAndBacksUp()
    {
        using var t = new TempDir();
        var backup = System.IO.Path.Combine(t.Path, "_bak");
        var r1 = HandoverPublisher.Publish(t.Path, "one", null, backup);
        Assert.True(r1.Ok, r1.Error);
        Assert.Equal("one", File.ReadAllText(System.IO.Path.Combine(t.Path, HandoverDocument.FileName)));
        // A stale expected hash must refuse and leave the file untouched.
        var r2 = HandoverPublisher.Publish(t.Path, "two", "deadbeef", backup);
        Assert.False(r2.Ok);
        Assert.Equal("one", File.ReadAllText(System.IO.Path.Combine(t.Path, HandoverDocument.FileName)));
        var r3 = HandoverPublisher.Publish(t.Path, "two", r1.NewHash, backup);
        Assert.True(r3.Ok, r3.Error);
        Assert.Equal("two", File.ReadAllText(System.IO.Path.Combine(t.Path, HandoverDocument.FileName)));
        Assert.Equal(0, HandoverPublisher.CleanupStaging(t.Path));
    }
}

public class TerminalTests
{
    [Fact]
    public void CommandLineQuoting()
    {
        var cl = ConPtyProcess.BuildCommandLine(@"C:\Program Files\x\claude.exe", ["--name", "a b", "q\"uote", @"trail\"]);
        Assert.StartsWith("\"C:\\Program Files\\x\\claude.exe\"", cl);
        Assert.Contains("\"a b\"", cl);
        Assert.Contains("\"q\\\"uote\"", cl);
    }

    [Fact]
    public void EnvironmentBlockSortedAndDoubleNullTerminated()
    {
        var b = ConPtyProcess.BuildEnvironmentBlock(new Dictionary<string, string> { ["B"] = "2", ["a"] = "1" });
        Assert.EndsWith("\0\0", b);
        Assert.True(b.IndexOf("a=1", StringComparison.Ordinal) < b.IndexOf("B=2", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ConPtyRunsCmdCapturesOutputAndKillsTree()
    {
        using var t = new TempDir();
        var env = Environment.GetEnvironmentVariables().Cast<System.Collections.DictionaryEntry>().ToDictionary(e => (string)e.Key, e => (string)e.Value!);
        var cmd = System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe");
        using var w = TerminalWorker.Start("run-test", cmd, ["/k", "echo agentstotabs-ready"], t.Path, env, 100, 30);
        var deadline = DateTime.UtcNow.AddSeconds(15);
        string text = "";
        while (DateTime.UtcNow < deadline)
        {
            text = Encoding.UTF8.GetString(w.Snapshot().Data);
            if (text.Contains("agentstotabs-ready")) break;
            await Task.Delay(100);
        }
        Assert.Contains("agentstotabs-ready", text);
        var owned = w.OwnedProcessCount(); Assert.True(owned >= 1, $"owned={owned} err={System.Runtime.InteropServices.Marshal.GetLastPInvokeError()}");
        w.WriteUserInput("echo second-line\r");
        deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline && !Encoding.UTF8.GetString(w.Snapshot().Data).Contains("second-line")) await Task.Delay(100);
        Assert.Contains("second-line", Encoding.UTF8.GetString(w.Snapshot().Data));
        var stopped = await w.ShutdownAsync(TimeSpan.FromSeconds(3));
        var left = w.OwnedProcessCount(); Assert.True(stopped || left == 0, $"stopped={stopped} left={left}");
    }
}

public class RestoreSetTests
{
    [Fact]
    public void UndoPromptAcrossFilesKeepsLaterIndependentEdits()
    {
        using var t = new TempDir();
        var paths = new AppPaths(System.IO.Path.Combine(t.Path, "app"));
        paths.EnsureCreated(harden: false);
        var proj = System.IO.Path.Combine(t.Path, "proj");
        Directory.CreateDirectory(proj);
        using var db = new Db(paths.Database);
        var blobs = new BlobStore(paths, db, new Protector(paths.Keys));
        var history = new AgentsToTabs.Core.History.HistoryStore(db, blobs);
        var exp = DateTimeOffset.UtcNow.AddDays(1);
        string Put(string s) => blobs.Put("acc", Encoding.UTF8.GetBytes(s), exp);
        void Rec(string path, string? oldText, string? newText, string kind, string prompt) =>
            AgentsToTabs.Core.History.HistoryStore.Insert(db, new ChangeRecord
            {
                ProjectId = "p", AccountId = "acc", OwnerGeneration = 1, At = DateTimeOffset.UtcNow, Path = path, Kind = kind,
                OldHash = oldText is null ? null : Put(oldText), NewHash = newText is null ? null : Put(newText),
                Attribution = "confirmed", MissionId = "m", PromptId = prompt,
            }, exp);

        // Prompt P edits a.txt twice and creates b.txt; prompt Q then appends to a.txt independently.
        Rec("a.txt", "1\n2\n", "1\nX\n2\n", "modify", "P");
        Rec("a.txt", "1\nX\n2\n", "1\nX\nY\n2\n", "modify", "P");
        Rec("b.txt", null, "new\n", "create", "P");
        Rec("a.txt", "1\nX\nY\n2\n", "1\nX\nY\n2\n3\n", "modify", "Q");
        File.WriteAllText(System.IO.Path.Combine(proj, "a.txt"), "1\nX\nY\n2\n3\n");
        File.WriteAllText(System.IO.Path.Combine(proj, "b.txt"), "new\n");

        var set = history.PreviewRestoreSet(history.ForSet("m", "P"), proj);
        Assert.Equal(2, set.Count);
        Assert.All(set, i => Assert.True(i.Preview.CanApply, i.Preview.Reason));
        foreach (var (net, pv) in set) Assert.True(history.ApplyRestore(pv, proj, net, exp).Ok);

        Assert.Equal("1\n2\n3\n", File.ReadAllText(System.IO.Path.Combine(proj, "a.txt")));
        Assert.False(File.Exists(System.IO.Path.Combine(proj, "b.txt")));
        Assert.Equal(2, history.ForSet("m", null).Count(c => c.Kind == "restore"));
    }

    [Fact]
    public void FullRemovalOnlyForRecognizedAppFolder()
    {
        using var t = new TempDir();
        Assert.False(AgentsToTabs.Core.Coordinator.Coordinator.LooksLikeAppRoot(t.Path)); // empty folder
        var paths = new AppPaths(t.Path);
        paths.EnsureCreated(harden: false);
        using (new Db(paths.Database)) { }
        Assert.True(AgentsToTabs.Core.Coordinator.Coordinator.LooksLikeAppRoot(t.Path));
        File.WriteAllText(System.IO.Path.Combine(t.Path, "someone-elses-file.txt"), "x");
        Assert.False(AgentsToTabs.Core.Coordinator.Coordinator.LooksLikeAppRoot(t.Path));
        Assert.False(AgentsToTabs.Core.Coordinator.Coordinator.LooksLikeAppRoot(System.IO.Path.GetPathRoot(t.Path)!));
    }
}

public class RetentionTests
{
    [Fact]
    public void ExpiredHistoryIsRemovedAndRecentKept()
    {
        using var t = new TempDir();
        var paths = new AppPaths(t.Path);
        paths.EnsureCreated(harden: false);
        using var db = new Db(paths.Database);
        var blobs = new BlobStore(paths, db, new Protector(paths.Keys));
        var now = DateTimeOffset.UtcNow;
        void Rec(DateTimeOffset at, DateTimeOffset expires, string text) => AgentsToTabs.Core.History.HistoryStore.Insert(db, new ChangeRecord
        {
            ProjectId = "p", AccountId = "acc", At = at, Path = "a.txt", Kind = "modify", Attribution = "confirmed", MissionId = "m",
            NewHash = blobs.Put("acc", Encoding.UTF8.GetBytes(text), expires),
        }, expires);
        Rec(now.AddDays(-10), now.AddDays(-3), "old version");
        Rec(now.AddMinutes(-5), now.AddDays(7), "new version");
        var retention = new AgentsToTabs.Core.History.Retention(db, blobs, paths) { FreeSpaceProbe = _ => long.MaxValue / 4 };
        var report = retention.Run(new AppSettings(), now);
        Assert.True(report.ExpiredChanges >= 1);
        Assert.Equal(1L, Convert.ToInt64(db.Scalar("SELECT COUNT(*) FROM changes")));
        Assert.Equal(1L, Convert.ToInt64(db.Scalar("SELECT COUNT(*) FROM blobs")));
    }

    [Fact]
    public void LowDiskShrinksTheEffectiveLimit()
    {
        using var t = new TempDir();
        var paths = new AppPaths(t.Path);
        paths.EnsureCreated(harden: false);
        using var db = new Db(paths.Database);
        var blobs = new BlobStore(paths, db, new Protector(paths.Keys));
        var s = new AppSettings();
        var plenty = new AgentsToTabs.Core.History.Retention(db, blobs, paths) { FreeSpaceProbe = _ => 500L * 1024 * 1024 * 1024 };
        Assert.Equal(s.StorageBudgetBytes, plenty.EffectiveLimit(s));
        var scarce = new AgentsToTabs.Core.History.Retention(db, blobs, paths) { FreeSpaceProbe = _ => s.LowSpaceReserveBytes / 2 };
        Assert.True(scarce.EffectiveLimit(s) < s.StorageBudgetBytes);
    }
}

public class PerformanceBudgetTests
{
    [Fact]
    public void LargeDiffStaysWithinBudget()
    {
        var a = string.Join("\n", Enumerable.Range(0, 20000).Select(i => $"line {i} some content here"));
        var b = string.Join("\n", Enumerable.Range(0, 20000).Select(i => i % 97 == 0 ? $"changed {i}" : $"line {i} some content here"));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var d = LineDiff.Compute(a, b);
        sw.Stop();
        Assert.True(d.Added > 0);
        Assert.True(sw.ElapsedMilliseconds < 2000, $"20k-line diff took {sw.ElapsedMilliseconds} ms");
    }
}
