using System.Text;
using AgentsToTabs.Core.Diff;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;
using Microsoft.Data.Sqlite;

namespace AgentsToTabs.Core.History;

public sealed record RestorePreview(
    long ChangeId, string Path, string Current, string Proposed, string? CurrentHash, bool Clean, int Conflicts,
    string Scope, bool CanApply, string? Reason, string? RecoveryHash = null);

/// <summary>Change records, exact-version lookups and reversible restoration.</summary>
public sealed class HistoryStore
{
    private readonly Db _db;
    private readonly BlobStore _blobs;

    public HistoryStore(Db db, BlobStore blobs)
    {
        _db = db;
        _blobs = blobs;
    }

    public static long Insert(Db db, ChangeRecord c, DateTimeOffset expires)
    {
        db.Exec("""
            INSERT INTO changes(project_id,account_id,owner_gen,at,path,old_path,old_hash,new_hash,size,kind,attribution,mission_id,run_id,prompt_id,evidence,added,removed,note,expires)
            VALUES($p,$a,$g,$at,$path,$op,$oh,$nh,$s,$k,$attr,$m,$r,$pr,$e,$ad,$rm,$n,$x)
            """,
            ("$p", c.ProjectId), ("$a", c.AccountId), ("$g", c.OwnerGeneration), ("$at", c.At.ToUnixTimeMilliseconds()), ("$path", c.Path),
            ("$op", c.OldPath), ("$oh", c.OldHash), ("$nh", c.NewHash), ("$s", c.Size), ("$k", c.Kind), ("$attr", c.Attribution),
            ("$m", c.MissionId), ("$r", c.RunId), ("$pr", c.PromptId), ("$e", c.Evidence), ("$ad", c.Added), ("$rm", c.Removed),
            ("$n", c.Note), ("$x", expires.ToUnixTimeMilliseconds()));
        return Convert.ToInt64(db.Scalar("SELECT last_insert_rowid()"));
    }

    private static ChangeRecord Map(SqliteDataReader r) => new()
    {
        Id = r.GetInt64(0), ProjectId = r.GetString(1), AccountId = r.GetString(2), OwnerGeneration = r.GetInt64(3),
        At = DateTimeOffset.FromUnixTimeMilliseconds(r.GetInt64(4)), Path = r.GetString(5),
        OldPath = r.IsDBNull(6) ? null : r.GetString(6), OldHash = r.IsDBNull(7) ? null : r.GetString(7), NewHash = r.IsDBNull(8) ? null : r.GetString(8),
        Size = r.IsDBNull(9) ? 0 : r.GetInt64(9), Kind = r.GetString(10), Attribution = r.GetString(11),
        MissionId = r.IsDBNull(12) ? null : r.GetString(12), RunId = r.IsDBNull(13) ? null : r.GetString(13), PromptId = r.IsDBNull(14) ? null : r.GetString(14),
        Evidence = r.IsDBNull(15) ? null : r.GetString(15), Added = r.IsDBNull(16) ? 0 : r.GetInt32(16), Removed = r.IsDBNull(17) ? 0 : r.GetInt32(17),
        Reviewed = !r.IsDBNull(18) && r.GetInt32(18) == 1, Note = r.IsDBNull(19) ? null : r.GetString(19),
    };

    private const string Cols = "id,project_id,account_id,owner_gen,at,path,old_path,old_hash,new_hash,size,kind,attribution,mission_id,run_id,prompt_id,evidence,added,removed,reviewed,note";

    private long Now => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    public ChangeRecord? Get(long id) =>
        _db.Query($"SELECT {Cols} FROM changes WHERE id=$i AND expires>$now", Map, ("$i", id), ("$now", Now)).FirstOrDefault();

    public bool Expired(long id) =>
        _db.Scalar("SELECT 1 FROM changes WHERE id=$i AND expires<=$now", ("$i", id), ("$now", Now)) is not null
        || _db.Scalar("SELECT 1 FROM changes WHERE id=$i", ("$i", id)) is null;

    public List<ChangeRecord> ForMission(string missionId, int limit = 2000) =>
        _db.Query($"SELECT {Cols} FROM changes WHERE mission_id=$m AND expires>$now ORDER BY id DESC LIMIT $l", Map, ("$m", missionId), ("$now", Now), ("$l", limit));

    public List<ChangeRecord> ForProject(string projectId, string accountId, int limit = 2000) =>
        _db.Query($"SELECT {Cols} FROM changes WHERE project_id=$p AND account_id=$a AND expires>$now ORDER BY id DESC LIMIT $l", Map,
            ("$p", projectId), ("$a", accountId), ("$now", Now), ("$l", limit));

    /// <summary>Attributable versions of one file within one conversation, oldest first (Previous/Next navigation).</summary>
    public List<ChangeRecord> FileVersions(string missionId, string path) =>
        _db.Query($"SELECT {Cols} FROM changes WHERE mission_id=$m AND (path=$p OR old_path=$p) AND attribution='confirmed' AND expires>$now ORDER BY id", Map,
            ("$m", missionId), ("$p", path), ("$now", Now));

    public ChangeRecord? LatestConfirmed(string missionId, string path) =>
        _db.Query($"SELECT {Cols} FROM changes WHERE mission_id=$m AND path=$p AND attribution='confirmed' AND expires>$now ORDER BY id DESC LIMIT 1", Map,
            ("$m", missionId), ("$p", path), ("$now", Now)).FirstOrDefault();

    public void MarkReviewed(long id) => _db.Exec("UPDATE changes SET reviewed=1 WHERE id=$i", ("$i", id));

    public string? Text(string accountId, string? hash) =>
        hash is null ? null : _blobs.Get(accountId, hash) is { } b ? Encoding.UTF8.GetString(b) : null;

    public (string Before, string After, DiffResult Diff, string? Missing) DiffFor(ChangeRecord c)
    {
        string? missing = null;
        var before = c.OldHash is null ? "" : Text(c.AccountId, c.OldHash);
        var after = c.NewHash is null ? "" : Text(c.AccountId, c.NewHash);
        if (before is null) { missing = "Earlier version expired or unavailable"; before = ""; }
        if (after is null) { missing = (missing is null ? "" : missing + " · ") + "This version expired or unavailable"; after = ""; }
        return (before, after, LineDiff.Compute(before, after), missing);
    }

    /// <summary>
    /// Builds the current → proposed preview for undoing a change (whole change, or a single hunk), using a three-way
    /// inverse patch so later independent edits are preserved.
    /// </summary>
    public RestorePreview PreviewRestore(ChangeRecord c, string projectRoot, int? hunkIndex = null)
    {
        var full = Path.Combine(projectRoot, c.Path);
        if (c.Kind == "gap") return new(c.Id, c.Path, "", "", null, false, 0, "gap", false, "A capture gap cannot be restored.");
        var before = c.OldHash is null ? "" : Text(c.AccountId, c.OldHash);
        var after = c.NewHash is null ? "" : Text(c.AccountId, c.NewHash);
        if (before is null || after is null)
            return new(c.Id, c.Path, "", "", null, false, 0, "file", false, "A required version expired. Restore is disabled; copy what remains instead.");
        var exists = File.Exists(full);
        var currentBytes = exists ? ChangeCapture.StableRead(full) : null;
        if (exists && currentBytes is null) return new(c.Id, c.Path, "", "", null, false, 0, "file", false, "The current file could not be read.");
        var current = currentBytes is null ? "" : Encoding.UTF8.GetString(currentBytes);
        var curHash = currentBytes is null ? null : BlobStore.Hash(currentBytes);

        if (c.Kind == "create" && hunkIndex is null)
        {
            // Undo a creation = delete, only if unchanged since.
            var unchanged = curHash == c.NewHash;
            return new(c.Id, c.Path, current, "", curHash, unchanged, unchanged ? 0 : 1, "delete-file", unchanged && exists,
                unchanged ? null : "The file changed after it was created. Review manually.");
        }
        var target = before;
        if (hunkIndex is { } hi)
        {
            var hunks = LineDiff.Compute(before, after).Hunks(0);
            if (hi < 0 || hi >= hunks.Count) return new(c.Id, c.Path, current, current, curHash, false, 0, "block", false, "Unknown change block.");
            target = ApplyInverseHunk(after, hunks[hi]);
        }
        var merge = Merge3.Revert(target, after, current);
        return new(c.Id, c.Path, current, merge.Text, curHash, merge.Clean, merge.Conflicts.Count, hunkIndex is null ? "file" : "block",
            merge.Clean, merge.Clean ? null : "Later edits overlap this change. Resolve manually or restore independent parts.");
    }

    /// <summary>Confirmed changes made by one prompt of a conversation (or the whole conversation when promptId is null), oldest first.</summary>
    public List<ChangeRecord> ForSet(string missionId, string? promptId) =>
        _db.Query($"SELECT {Cols} FROM changes WHERE mission_id=$m AND attribution='confirmed' AND kind<>'gap' AND expires>$now" +
                  (promptId is null ? "" : " AND prompt_id=$p") + " ORDER BY id", Map,
            ("$m", missionId), ("$p", (object?)promptId ?? DBNull.Value), ("$now", Now));

    /// <summary>
    /// Multi-file restore set: per file, the net change from the first "before" to the last "after" in the set is
    /// reverted with the same three-way inverse patch as a single change, so later independent edits survive.
    /// Files created and deleted again inside the set have no net effect and are omitted.
    /// </summary>
    public List<(ChangeRecord Net, RestorePreview Preview)> PreviewRestoreSet(IEnumerable<ChangeRecord> changes, string projectRoot)
    {
        var result = new List<(ChangeRecord, RestorePreview)>();
        foreach (var g in changes.OrderBy(c => c.Id).GroupBy(c => c.Path, StringComparer.OrdinalIgnoreCase))
        {
            var first = g.First();
            var last = g.Last();
            if (g.Any(c => c.Kind == "rename"))
            {
                result.Add((last, new RestorePreview(last.Id, last.Path, "", "", null, false, 0, "file", false, "Renamed files must be restored one by one.")));
                continue;
            }
            var createdHere = first.OldHash is null && first.Kind == "create";
            if (createdHere && last.NewHash is null) continue;
            var net = new ChangeRecord
            {
                Id = last.Id, ProjectId = last.ProjectId, AccountId = last.AccountId, OwnerGeneration = last.OwnerGeneration, At = last.At,
                Path = last.Path, OldHash = first.OldHash, NewHash = last.NewHash, MissionId = last.MissionId, PromptId = last.PromptId,
                Kind = createdHere ? "create" : last.NewHash is null ? "delete" : "modify", Attribution = "confirmed",
            };
            result.Add((net, PreviewRestore(net, projectRoot)));
        }
        return result;
    }

    private static string ApplyInverseHunk(string after, Hunk h)
    {
        var lines = LineDiff.SplitLines(after).ToList();
        var nl = after.Contains("\r\n") ? "\r\n" : "\n";
        var start = h.NewStart > 0 ? h.NewStart - 1 : 0;
        var inserted = h.Lines.Where(l => l.Op == LineOp.Insert).Select(l => l.Text).ToList();
        var deleted = h.Lines.Where(l => l.Op == LineOp.Delete).Select(l => l.Text).ToList();
        // Locate inserted run at its recorded position (fallback: search).
        var idx = start;
        if (inserted.Count > 0 && !(idx + inserted.Count <= lines.Count && lines.Skip(idx).Take(inserted.Count).SequenceEqual(inserted)))
            idx = Enumerable.Range(0, Math.Max(0, lines.Count - inserted.Count + 1)).FirstOrDefault(i => lines.Skip(i).Take(inserted.Count).SequenceEqual(inserted), -1);
        if (idx < 0) return after;
        lines.RemoveRange(idx, inserted.Count);
        if (inserted.Count == 0 && h.OldStart > 0) idx = Math.Min(lines.Count, h.NewStart);
        lines.InsertRange(Math.Min(idx, lines.Count), deleted);
        var text = string.Join(nl, lines);
        return after.EndsWith('\n') && lines.Count > 0 ? text + nl : text;
    }

    /// <summary>
    /// Applies an exact, confirmed preview: revalidates the current hash, creates a verified recovery snapshot first,
    /// replaces the file and records the restoration as another undoable change.
    /// </summary>
    public (bool Ok, string Message, string? RecoveryHash) ApplyRestore(RestorePreview p, string projectRoot, ChangeRecord source, DateTimeOffset expires)
    {
        if (!p.CanApply) return (false, p.Reason ?? "Restore is not available.", null);
        var full = Path.Combine(projectRoot, p.Path);
        var nowBytes = File.Exists(full) ? ChangeCapture.StableRead(full) : null;
        var nowHash = nowBytes is null ? null : BlobStore.Hash(nowBytes);
        if (nowHash != p.CurrentHash) return (false, "The file changed after the preview. Review again.", null);
        string? recovery = null;
        if (nowBytes is not null)
        {
            recovery = _blobs.Put(source.AccountId, nowBytes, expires);
            if (_blobs.Get(source.AccountId, recovery) is null) return (false, "Could not verify a recovery snapshot. Restore disabled.", null);
        }
        try
        {
            if (p.Scope == "delete-file") File.Delete(full);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                var tmp = full + ".agentstotabs-restore";
                File.WriteAllText(tmp, p.Proposed, new UTF8Encoding(nowBytes is { Length: >= 3 } b && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF));
                if (File.Exists(full)) File.Replace(tmp, full, null, true);
                else File.Move(tmp, full);
            }
        }
        catch (Exception e)
        {
            return (false, "Restore failed: " + e.Message + (recovery is null ? "" : " · recovery snapshot kept"), recovery);
        }
        var newBytes = File.Exists(full) ? File.ReadAllBytes(full) : null;
        var newHash = newBytes is null ? null : _blobs.Put(source.AccountId, newBytes, expires);
        var record = new ChangeRecord
        {
            ProjectId = source.ProjectId, AccountId = source.AccountId, OwnerGeneration = source.OwnerGeneration, At = DateTimeOffset.UtcNow,
            Path = p.Path, OldHash = recovery, NewHash = newHash, Kind = "restore", Attribution = "confirmed", MissionId = source.MissionId,
            Evidence = $"Restored change #{source.Id} ({p.Scope}) · undo by restoring this entry",
        };
        var d = LineDiff.Compute(nowBytes is null ? "" : Encoding.UTF8.GetString(nowBytes), newBytes is null ? "" : Encoding.UTF8.GetString(newBytes));
        record.Added = d.Added;
        record.Removed = d.Removed;
        Insert(_db, record, expires);
        return (true, "Restored. The restoration itself can be undone from the timeline.", recovery);
    }
}
