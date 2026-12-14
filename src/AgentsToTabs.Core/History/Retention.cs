using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;

namespace AgentsToTabs.Core.History;

public sealed record CleanupReport(
    int ExpiredChanges, int EvictedChanges, int RemovedBlobs, long BytesBefore, long BytesAfter, long EffectiveLimit,
    bool EarlyExpiration, string? Cause, DateTimeOffset? OldestRemaining, DateTimeOffset? EvictedThrough, bool SkipNewCaptures);

/// <summary>
/// Seven-day ceiling (from original capture) plus an adaptive budget across all accounts and projects. Reclaims expired
/// data first, then the oldest unprotected history, targeting ~85% of the reduced cap with hysteresis.
/// Protected state (current drafts, queue, journals, manifest bases) is never sacrificed.
/// </summary>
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

    public long UsedBytes() => _blobs.StoredBytes() + _db.FileBytes() + DirBytes(_paths.Diagnostics) + DirBytes(_paths.Staging);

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
        // Start reducing before the reserve is reached: keep (free - reserve) headroom for history at most.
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
        // A shortened user setting applies retroactively: nothing older than RetentionHours survives.
        var cutoff = now.AddHours(-s.RetentionHours).ToUnixTimeMilliseconds();
        expired += _db.Exec("DELETE FROM changes WHERE at<=$c", ("$c", cutoff));
        _db.Exec("DELETE FROM draft_revs WHERE expires<=$n AND deliberate=0", ("$n", nowMs));
        _db.Exec("DELETE FROM events WHERE expires<=$n", ("$n", nowMs));
        _db.Exec("DELETE FROM usage_obs WHERE at<=$c", ("$c", now.AddDays(-8).ToUnixTimeMilliseconds()));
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
            try { _db.Checkpoint(); } catch { }
        }
        var oldest = _db.Query("SELECT MIN(at) FROM changes", r => r.IsDBNull(0) ? (long?)null : r.GetInt64(0)).FirstOrDefault();
        var skip = UsedBytes() > limit;
        foreach (var f in Directory.Exists(_paths.Staging) ? Directory.GetFiles(_paths.Staging) : [])
            try { if (File.GetLastWriteTimeUtc(f) < now.UtcDateTime.AddHours(-1)) File.Delete(f); } catch { }
        return new(expired, evicted, removed, before, UsedBytes(), limit, evicted > 0, cause,
            oldest is null ? null : DateTimeOffset.FromUnixTimeMilliseconds(oldest.Value), evictedThrough, skip);
    }

    /// <summary>Removes blobs that are not referenced by live changes, manifests (current bases) or protection flags.</summary>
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
