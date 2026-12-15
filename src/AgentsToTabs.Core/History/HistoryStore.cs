using System.Text;
using AgentsToTabs.Core.Diff;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;
using Microsoft.Data.Sqlite;

namespace AgentsToTabs.Core.History;

public sealed record RestorePreview(
    long ChangeId, string Path, string Current, string Proposed, string? CurrentHash, bool Clean, int Conflicts,
    string Scope, bool CanApply, string? Reason, string? RecoveryHash = null);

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

    public int ConfirmRecent(string projectId, string relPath, string newHash, string missionId, string runId, string? promptId, DateTimeOffset since) =>
        _db.Exec("""
            UPDATE changes SET attribution='confirmed', mission_id=$m, run_id=$r, prompt_id=$pr, evidence=COALESCE(evidence,'') || ' · confirmed: content matches the session''s write'
            WHERE id = (SELECT id FROM changes WHERE project_id=$p AND path=$path COLLATE NOCASE AND new_hash=$h AND attribution<>'confirmed' AND kind<>'gap' AND at>=$since ORDER BY id DESC LIMIT 1)
            """, ("$m", missionId), ("$r", runId), ("$pr", promptId), ("$p", projectId), ("$path", relPath), ("$h", newHash), ("$since", since.ToUnixTimeMilliseconds()));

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

    public (List<ChangeRecord> Items, bool More) Page(string? missionId, string? projectId, string accountId, long? before, long? after, int limit)
    {
        limit = Math.Clamp(limit, 1, 1000);
        var scope = projectId is not null ? "project_id=$p AND account_id=$a" : "mission_id=$m";
        var order = after is not null ? "ASC" : "DESC";
        var rows = _db.Query($"SELECT {Cols} FROM changes WHERE {scope} AND expires>$now AND ($b IS NULL OR id<$b) AND ($af IS NULL OR id>$af) ORDER BY id {order} LIMIT $l", Map,
            ("$p", (object?)projectId ?? DBNull.Value), ("$a", accountId), ("$m", (object?)missionId ?? DBNull.Value), ("$now", Now),
            ("$b", (object?)before ?? DBNull.Value), ("$af", (object?)after ?? DBNull.Value), ("$l", limit + 1));
        var more = rows.Count > limit;
        return (rows.Take(limit).ToList(), more);
    }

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

    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static string? SafeTarget(string projectRoot, string relative)
    {
        var root = Path.GetFullPath(projectRoot).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, relative));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
        for (var dir = new DirectoryInfo(Path.GetDirectoryName(full)!); dir is not null && dir.FullName.Length >= root.Length - 1; dir = dir.Parent)
            if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0) return null;
        if (File.Exists(full) && (File.GetAttributes(full) & FileAttributes.ReparsePoint) != 0) return null;
        return full;
    }

    private static string? DecodeText(byte[] bytes)
    {
        try
        {
            var start = bytes is [0xEF, 0xBB, 0xBF, ..] ? 3 : 0;
            return StrictUtf8.GetString(bytes, start, bytes.Length - start);
        }
        catch (DecoderFallbackException) { return null; }
    }

    internal (string? Text, bool Exists, string? Hash, string? Problem) ReadCurrent(string projectRoot, string relative)
    {
        var full = SafeTarget(projectRoot, relative);
        if (full is null) return (null, false, null, "The file path leaves the project folder or goes through a link. Restore is disabled.");
        if (!File.Exists(full)) return ("", false, null, null);
        var bytes = ChangeCapture.StableRead(full);
        if (bytes is null) return (null, true, null, "The current file could not be read.");
        var text = DecodeText(bytes);
        if (text is null) return (null, true, null, "This file is not UTF-8 text. Restore it manually.");
        return (text, true, BlobStore.Hash(bytes), null);
    }

    public RestorePreview PreviewRestore(ChangeRecord c, string projectRoot, int? hunkIndex = null, IReadOnlyCollection<int>? lineIndexes = null, bool wholeFile = false)
    {
        if (c.Kind == "gap") return new(c.Id, c.Path, "", "", null, false, 0, "gap", false, "A capture gap cannot be restored.");
        if (c.Kind == "rename") return new(c.Id, c.Path, "", "", null, false, 0, "file", false, "Renames are not undone automatically. Rename the file back yourself, then undo its content changes.");
        if (c.OldHash is null && !IsCreation(c))
            return new(c.Id, c.Path, "", "", null, false, 0, "file", false, "The earlier version of this file was not recorded, so it cannot be restored.");
        var before = c.OldHash is null ? "" : Text(c.AccountId, c.OldHash);
        var after = c.NewHash is null ? "" : Text(c.AccountId, c.NewHash);
        if (before is null || after is null)
            return new(c.Id, c.Path, "", "", null, false, 0, "file", false, "A required version expired. Restore is disabled; copy what remains instead.");
        var (currentText, exists, curHash, problem) = ReadCurrent(projectRoot, c.Path);
        if (problem is not null) return new(c.Id, c.Path, "", "", null, false, 0, "file", false, problem);
        var current = currentText!;

        if (wholeFile)
        {
            if (IsCreation(c)) return new(c.Id, c.Path, current, "", curHash, true, 0, "delete-file", exists, exists ? null : "The file no longer exists.");
            var lost = curHash != c.NewHash;
            return new(c.Id, c.Path, current, before, curHash, true, 0, "whole-file", true,
                lost ? "The whole file goes back to the earlier version. Edits made after this change are also removed (a recovery copy is kept)." : null);
        }
        if (lineIndexes is { Count: > 0 })
        {
            var diff = LineDiff.Compute(before, after);
            if (diff.Truncated) return new(c.Id, c.Path, current, current, curHash, false, 0, "lines", false, "This file is too large to pick single lines. Undo the whole change or a block.");
            if (lineIndexes.Any(i => i < 0 || i >= diff.Lines.Count || diff.Lines[i].Op == LineOp.Equal))
                return new(c.Id, c.Path, current, current, curHash, false, 0, "lines", false, "Select only added or removed lines.");
            var kept = new List<string>();
            for (var i = 0; i < diff.Lines.Count; i++)
            {
                var l = diff.Lines[i];
                if (l.Op == LineOp.Equal || l.Op == LineOp.Insert && !lineIndexes.Contains(i) || l.Op == LineOp.Delete && lineIndexes.Contains(i)) kept.Add(l.Text);
            }
            var nl = after.Contains("\r\n") ? "\r\n" : "\n";
            var partial = string.Join(nl, kept);
            if (kept.Count > 0 && (after.EndsWith('\n') || after.Length == 0 && before.EndsWith('\n'))) partial += nl;
            var lm = Merge3.Revert(partial, after, current);
            return new(c.Id, c.Path, current, lm.Text, curHash, lm.Clean, lm.Conflicts.Count, "lines", lm.Clean,
                lm.Clean ? null : "Later edits overlap the selected lines. Resolve manually.");
        }
        if (IsCreation(c) && hunkIndex is null)
        {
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

    private static bool IsCreation(ChangeRecord c) => c.Kind == "create" || c.Kind == "restore" && c.OldHash is null && c.NewHash is not null;

    public List<ChangeRecord> ForSet(string missionId, string? promptId) =>
        _db.Query($"SELECT {Cols} FROM changes WHERE mission_id=$m AND attribution='confirmed' AND kind<>'gap' AND expires>$now" +
                  (promptId is null ? "" : " AND prompt_id=$p") + " ORDER BY id", Map,
            ("$m", missionId), ("$p", (object?)promptId ?? DBNull.Value), ("$now", Now));

    public List<(ChangeRecord Net, RestorePreview Preview)> PreviewRestoreSet(IEnumerable<ChangeRecord> changes, string projectRoot)
    {
        var result = new List<(ChangeRecord, RestorePreview)>();
        foreach (var g in changes.OrderBy(c => c.Id).GroupBy(c => c.Path, StringComparer.OrdinalIgnoreCase))
        {
            var steps = g.ToList();
            var first = steps[0];
            var last = steps[^1];
            var createdHere = first.OldHash is null && IsCreation(first);
            if (createdHere && last.NewHash is null) continue;
            var net = new ChangeRecord
            {
                Id = last.Id, ProjectId = last.ProjectId, AccountId = last.AccountId, OwnerGeneration = last.OwnerGeneration, At = last.At,
                Path = last.Path, OldHash = first.OldHash, NewHash = last.NewHash, MissionId = last.MissionId, PromptId = last.PromptId,
                Kind = createdHere ? "create" : last.NewHash is null ? "delete" : "modify", Attribution = "confirmed",
            };
            RestorePreview Blocked(string why, string current = "", string? hash = null) => new(last.Id, last.Path, current, current, hash, false, 0, "file", false, why);
            if (steps.Any(c => c.Kind == "rename")) { result.Add((net, Blocked("Renamed files must be restored one by one."))); continue; }
            if (steps.Any(c => c.OldHash is null && !IsCreation(c))) { result.Add((net, Blocked("An earlier version of this file was not recorded, so it cannot be restored."))); continue; }
            var (currentText, exists, curHash, problem) = ReadCurrent(projectRoot, last.Path);
            if (problem is not null) { result.Add((net, Blocked(problem))); continue; }
            var text = currentText!;
            var clean = true;
            var conflicts = 0;
            var deleteFile = false;
            string? missing = null;
            for (var i = steps.Count - 1; i >= 0; i--)
            {
                var s = steps[i];
                var before = s.OldHash is null ? "" : Text(s.AccountId, s.OldHash);
                var after = s.NewHash is null ? "" : Text(s.AccountId, s.NewHash);
                if (before is null || after is null) { missing = "A required version expired. Restore is disabled; copy what remains instead."; break; }
                if (i == 0 && createdHere)
                {
                    if (text == after) deleteFile = true;
                    else { clean = false; conflicts++; }
                    break;
                }
                var merge = Merge3.Revert(before, after, text);
                text = merge.Text;
                if (!merge.Clean) { clean = false; conflicts += merge.Conflicts.Count; }
            }
            if (missing is not null) { result.Add((net, Blocked(missing, currentText!, curHash))); continue; }
            var reason = clean ? null : "Later edits overlap these changes. Nothing is applied for this file; undo it from its own history or edit it manually.";
            result.Add((net, deleteFile
                ? new RestorePreview(last.Id, last.Path, currentText!, "", curHash, true, 0, "delete-file", exists, exists ? null : "The file is already gone.")
                : new RestorePreview(last.Id, last.Path, currentText!, text, curHash, clean, conflicts, "file", clean, reason)));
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

    public bool RevertRestore(string accountId, string projectRoot, string path, string? recoveryHash)
    {
        var full = SafeTarget(projectRoot, path);
        if (full is null) return false;
        try
        {
            if (recoveryHash is null) { if (File.Exists(full)) File.Delete(full); return true; }
            if (_blobs.Get(accountId, recoveryHash) is not { } bytes) return false;
            var tmp = full + "." + Guid.NewGuid().ToString("N")[..12] + ".agentstotabs-rollback";
            using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { fs.Write(bytes); fs.Flush(true); }
            try
            {
                ReplaceWithRetry(tmp, full);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
            return true;
        }
        catch { return false; }
    }

    public static byte[]? ProposedBytes(RestorePreview p, byte[]? nowBytes)
    {
        if (p.Scope == "delete-file") return null;
        var bom = nowBytes is [0xEF, 0xBB, 0xBF, ..];
        return new UTF8Encoding(bom).GetPreamble().Concat(new UTF8Encoding(false).GetBytes(p.Proposed)).ToArray();
    }

    public static void WriteAtomic(string full, byte[]? bytes)
    {
        if (bytes is null) { if (File.Exists(full)) File.Delete(full); return; }
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        var tmp = full + "." + Guid.NewGuid().ToString("N")[..12] + ".agentstotabs-restore";
        using (var fs = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { fs.Write(bytes); fs.Flush(true); }
        try
        {
            ReplaceWithRetry(tmp, full);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    public static void ReplaceWithRetry(string staged, string target, int attempts = 6)
    {
        for (var i = 1; ; i++)
        {
            try
            {
                if (File.Exists(target)) File.Replace(staged, target, null, true);
                else File.Move(staged, target);
                return;
            }
            catch (Exception e) when (i < attempts && e is IOException or UnauthorizedAccessException && File.Exists(staged))
            {
                Thread.Sleep(25 * i);
            }
        }
    }

    public (bool Ok, string Message, string? RecoveryHash) ApplyRestore(RestorePreview p, string projectRoot, ChangeRecord source, DateTimeOffset expires)
    {
        if (!p.CanApply) return (false, p.Reason ?? "Restore is not available.", null);
        var full = SafeTarget(projectRoot, p.Path);
        if (full is null) return (false, "The file path leaves the project folder or goes through a link. Nothing was changed.", null);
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
            WriteAtomic(full, ProposedBytes(p, nowBytes));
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
