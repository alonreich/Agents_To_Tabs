using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Core.Coordinator;

public sealed partial class Coordinator
{
    public static readonly string[] DataCategories = ["history", "draftRevisions", "notices", "usage", "diagnostics"];

    public bool FullRemovalScheduled { get; private set; }

    public object DataSummary()
    {
        lock (_gate)
        {
            long Count(string sql) => Convert.ToInt64(Db.Scalar(sql) ?? 0L);
            return new
            {
                root = Paths.Root,
                history = new { changes = Count("SELECT COUNT(*) FROM changes"), bytes = Blobs.StoredBytes() },
                draftRevisions = Count("SELECT COUNT(*) FROM draft_revs"),
                notices = Notices.Count + Count("SELECT COUNT(*) FROM events"),
                usage = Count("SELECT COUNT(*) FROM usage_obs"),
                diagnostics = DirSize(Paths.Diagnostics),
                fullRemovalScheduled = FullRemovalScheduled,
            };
        }
    }

    public OpResult RemoveAppData(IReadOnlyCollection<string> categories)
    {
        var unknown = categories.Where(c => !DataCategories.Contains(c)).ToList();
        if (unknown.Count > 0) return OpResult.Fail("Unknown data category: " + string.Join(", ", unknown));
        if (categories.Count == 0) return OpResult.Fail("Choose what to remove.");
        var done = new List<string>();
        lock (_gate)
        {
            if (categories.Contains("history"))
            {
                if (Runs.Values.Any(r => r.Live)) return OpResult.Fail("Stop all running sessions before removing change history.");
                var keep = new HashSet<(string, string)>(Db.Query("SELECT b.account_id, b.hash FROM blobs b WHERE b.protected=1 OR EXISTS (SELECT 1 FROM manifests m WHERE m.hash=b.hash)",
                    r => (r.GetString(0), r.GetString(1))));
                var all = Db.Query("SELECT account_id, hash FROM blobs", r => (r.GetString(0), r.GetString(1)));
                foreach (var b in all.Where(b => !keep.Contains(b))) Blobs.Remove(b.Item1, b.Item2);
                Db.Exec("DELETE FROM changes");
                done.Add("change history");
            }
            if (categories.Contains("draftRevisions"))
            {
                Db.Exec("DELETE FROM draft_revs");
                done.Add("draft revisions (current drafts kept)");
            }
            if (categories.Contains("notices"))
            {
                foreach (var n in Notices.Values.Where(n => !n.Actionable || n.Resolved).ToList()) { Notices.Remove(n.Id); Db.Delete("notice", n.Id); }
                Db.Exec("DELETE FROM events");
                done.Add("notifications and activity log (open actions kept)");
            }
            if (categories.Contains("usage"))
            {
                Db.Exec("DELETE FROM usage_obs");
                _savedUsage.Clear();
                done.Add("usage readings history");
            }
        }
        if (categories.Contains("diagnostics"))
        {
            foreach (var f in SafeFiles(Paths.Diagnostics)) { try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            done.Add("diagnostic logs");
        }
        try { Db.Checkpoint(); Db.Exec("VACUUM;"); } catch {  }
        Changed();
        return OpResult.Success(message: "Removed " + string.Join(", ", done) + ".");
    }

    public OpResult ScheduleFullRemoval(bool on)
    {
        if (on && !LooksLikeAppRoot(Paths.Root)) return OpResult.Fail("The data folder does not look like an Agents To Tabs folder; remove it manually.");
        FullRemovalScheduled = on;
        Changed();
        return OpResult.Success(message: on ? "All app data will be removed when you choose Exit." : "Full removal canceled.");
    }

    public static bool LooksLikeAppRoot(string root)
    {
        try
        {
            var full = Path.GetFullPath(root).TrimEnd('\\', '/');
            if (Path.GetPathRoot(full)?.TrimEnd('\\', '/') == full) return false;
            return File.Exists(Path.Combine(full, "data", "agentstotabs.db")) && Directory.Exists(Path.Combine(full, "keys"))
                && Directory.GetFileSystemEntries(full).Select(Path.GetFileName)
                    .All(n => n is "data" or "profiles" or "renderer" or "exchange" or "blobs" or "diagnostics" or "runtime" or "keys" or "staging" or "ownership-ledger.json" or "handover-backups" or "attachments" or "memos" or "instance.lock");
        }
        catch { return false; }
    }

    private static IEnumerable<string> SafeFiles(string dir) =>
        Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories) : [];

    private static long DirSize(string dir) => SafeFiles(dir).Sum(f => { try { return new FileInfo(f).Length; } catch { return 0L; } });
}
