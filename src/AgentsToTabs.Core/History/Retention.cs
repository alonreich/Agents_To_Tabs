using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;

namespace AgentsToTabs.Core.History;

public sealed record CleanupReport(
    int ExpiredChanges, int EvictedChanges, int RemovedBlobs, long BytesBefore, long BytesAfter, long EffectiveLimit,
    bool EarlyExpiration, string? Cause, DateTimeOffset? OldestRemaining, DateTimeOffset? EvictedThrough, bool SkipNewCaptures);

public sealed record StorageItem(string Name, long Bytes, bool Protected, string Note);

public sealed class Retention
{
    private readonly Db _db;
    private readonly BlobStore _blobs;
    private readonly AppPaths _paths;
    public Func<string, long>? FreeSpaceProbe { get; set; }

    public Retention(Db db, BlobStore blobs, AppPaths paths)
    {
        _db = db;
        _blobs = blobs;
        _paths = paths;
    }

    public Func<IReadOnlySet<string>>? ActiveProjects { get; set; }
    private long _usedCache = -1;
    private long _limitCache = long.MaxValue;
    private DateTimeOffset _cacheAt;
    private readonly Lock _reserveLock = new();
    public bool CaptureStopped { get; private set; }

    public long UsedBytes() => Inventory().Where(i => !i.Protected).Sum(i => i.Bytes);

    public long ProtectedBytes() => Inventory().Where(i => i.Protected).Sum(i => i.Bytes);

    public Dictionary<string, long> Breakdown() => Inventory().ToDictionary(i => i.Name, i => i.Bytes);

    private long ProtectedBlobBytes() => Convert.ToInt64(_db.Scalar("SELECT COALESCE(SUM(stored),0) FROM blobs WHERE protected=1"));

    public List<StorageItem> Inventory()
    {
        var blobs = _blobs.StoredBytes();
        var protectedBlobs = ProtectedBlobBytes();
        return
        [
            new("Change history and checkpoints", blobs - protectedBlobs, false, "Removed after the retention time, oldest first when space runs short."),
            new("Recovery copies for unfinished restores", protectedBlobs, true, "Kept until the restore is finished or rolled back."),
            new("Database (sessions, queue, drafts, usage)", _db.FileBytes(), true, "Current work. Old rows inside it expire with history."),
            new("Notepad++ exchange files", DirBytes(_paths.Exchange), true, "May hold text not yet synced back."),
            new("Sign-in profiles", ProfileCredentialBytes(), true, "Never removed automatically."),
            new("Session runtime files", Math.Max(0, DirBytes(_paths.Profiles) - ProfileCredentialBytes()), false, "Claude Code's own caches inside the app's profiles."),
            new("Handover backups", DirBytes(Path.Combine(_paths.Root, "handover-backups")), false, "Previous versions of TASK-IN-PROGRESS.md, removed after the retention time."),
            new("Diagnostics logs", DirBytes(_paths.Diagnostics), false, "Removed after the retention time."),
            new("Temporary staging", DirBytes(_paths.Staging), false, "Removed after one hour."),
        ];
    }

    private long ProfileCredentialBytes()
    {
        try
        {
            return Directory.Exists(_paths.Profiles)
                ? Directory.EnumerateDirectories(_paths.Profiles).Sum(d => DirBytes(Path.Combine(d, "claude")))
                : 0;
        }
        catch { return 0; }
    }

    public bool TryReserve(long bytes, AppSettings s, DateTimeOffset now)
    {
        lock (_reserveLock)
        {
            if (_usedCache < 0 || now - _cacheAt > TimeSpan.FromMinutes(5))
            {
                _usedCache = UsedBytes();
                _limitCache = EffectiveLimit(s);
                _cacheAt = now;
            }
            if (_usedCache + bytes > _limitCache) { CaptureStopped = true; return false; }
            _usedCache += bytes;
            CaptureStopped = false;
            return true;
        }
    }

    private static long DirBytes(string dir)
    {
        try { return Directory.Exists(dir) ? new DirectoryInfo(dir).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0; }
        catch { return 0; }
    }

    public long EffectiveLimit(AppSettings s)
    {
        var limit = s.StorageBudgetBytes;
        if (!s.AdaptiveLowSpace) return limit;
        long free;
        try { free = FreeSpaceProbe?.Invoke(_paths.Root) ?? new DriveInfo(Path.GetPathRoot(_paths.Root)!).AvailableFreeSpace; }
        catch { return limit; }
        var headroom = free - s.LowSpaceReserveBytes;
        var used = UsedBytes();
        if (headroom < 0) return Math.Max(0, used + headroom);
        return Math.Min(limit, used + headroom);
    }

    public CleanupReport Run(AppSettings s, DateTimeOffset now)
    {
        var nowMs = now.ToUnixTimeMilliseconds();
        var before = UsedBytes();
        var expired = _db.Exec("DELETE FROM changes WHERE expires<=$n", ("$n", nowMs));
        var cutoff = now.AddHours(-s.RetentionHours).ToUnixTimeMilliseconds();
        expired += _db.Exec("DELETE FROM changes WHERE at<=$c", ("$c", cutoff));
        _db.Exec("""
            DELETE FROM draft_revs WHERE expires<=$n
              AND rev <> COALESCE((SELECT MAX(r2.rev) FROM draft_revs r2 WHERE r2.draft_id = draft_revs.draft_id AND r2.deliberate = 1), -1)
              AND rev <> (SELECT MAX(r3.rev) FROM draft_revs r3 WHERE r3.draft_id = draft_revs.draft_id)
            """, ("$n", nowMs));
        _db.Exec("DELETE FROM events WHERE expires<=$n", ("$n", nowMs));
        _db.Exec("DELETE FROM usage_obs WHERE at<=$c", ("$c", now.AddDays(-7).ToUnixTimeMilliseconds()));
        foreach (var f in Directory.Exists(Path.Combine(_paths.Root, "handover-backups")) ? Directory.GetFiles(Path.Combine(_paths.Root, "handover-backups"), "*", SearchOption.AllDirectories) : [])
            try { if (File.GetLastWriteTimeUtc(f) < now.UtcDateTime.AddHours(-s.RetentionHours)) File.Delete(f); } catch { }
        foreach (var f in Directory.Exists(_paths.Diagnostics) ? Directory.GetFiles(_paths.Diagnostics, "*", SearchOption.AllDirectories) : [])
            try { if (File.GetLastWriteTimeUtc(f) < now.UtcDateTime.AddHours(-s.RetentionHours)) File.Delete(f); } catch { }
        var removed = CollectBlobs(nowMs);

        var limit = EffectiveLimit(s);
        var target = (long)(limit * 0.85);
        var evicted = 0;
        DateTimeOffset? evictedThrough = null;
        string? cause = null;
        if (UsedBytes() > limit)
        {
            cause = limit < s.StorageBudgetBytes ? "low disk space" : "the configured storage limit";
            while (UsedBytes() > target)
            {
                var batch = _db.Query("SELECT id, at FROM changes ORDER BY at LIMIT 200", r => (r.GetInt64(0), r.GetInt64(1)));
                if (batch.Count == 0) break;
                foreach (var (id, at) in batch)
                {
                    _db.Exec("DELETE FROM changes WHERE id=$i", ("$i", id));
                    evicted++;
                    evictedThrough = DateTimeOffset.FromUnixTimeMilliseconds(at);
                }
                removed += CollectBlobs(long.MaxValue);
                if (removed == 0 && batch.Count < 200) break;
            }
            if (UsedBytes() > target && ActiveProjects?.Invoke() is { } active)
            {
                var idle = _db.Query("SELECT DISTINCT project_id FROM manifests WHERE hash IS NOT NULL", r => r.GetString(0)).Where(p => !active.Contains(p)).ToList();
                foreach (var pid in idle)
                {
                    if (UsedBytes() <= target) break;
                    _db.Exec("UPDATE manifests SET hash=NULL WHERE project_id=$p", ("$p", pid));
                    removed += CollectBlobs(long.MaxValue);
                    cause = (cause ?? "the storage limit") + " · saved bases of idle projects were released";
                }
            }
            try { _db.Checkpoint(); } catch { }
        }
        var oldest = _db.Query("SELECT MIN(at) FROM changes", r => r.IsDBNull(0) ? (long?)null : r.GetInt64(0)).FirstOrDefault();
        var skip = UsedBytes() > limit;
        lock (_reserveLock) { _usedCache = UsedBytes(); _limitCache = limit; _cacheAt = now; CaptureStopped = skip; }
        foreach (var f in Directory.Exists(_paths.Staging) ? Directory.GetFiles(_paths.Staging) : [])
            try { if (File.GetLastWriteTimeUtc(f) < now.UtcDateTime.AddHours(-1)) File.Delete(f); } catch { }
        return new(expired, evicted, removed, before, UsedBytes(), limit, evicted > 0, cause,
            oldest is null ? null : DateTimeOffset.FromUnixTimeMilliseconds(oldest.Value), evictedThrough, skip);
    }

    private int CollectBlobs(long expiredBeforeMs)
    {
        var orphans = _db.Query("""
            SELECT b.account_id, b.hash FROM blobs b
            WHERE b.protected=0 AND (b.expires<=$n OR $n=9223372036854775807)
              AND NOT EXISTS (SELECT 1 FROM changes c WHERE c.account_id=b.account_id AND (c.old_hash=b.hash OR c.new_hash=b.hash))
              AND NOT EXISTS (SELECT 1 FROM manifests m WHERE m.hash=b.hash)
            LIMIT 5000
            """, r => (r.GetString(0), r.GetString(1)), ("$n", expiredBeforeMs));
        foreach (var (a, h) in orphans) _blobs.Remove(a, h);
        return orphans.Count;
    }
}
