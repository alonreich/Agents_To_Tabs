using AgentsToTabs.Core.History;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;

namespace AgentsToTabs.Core.Coordinator;

public sealed class Checkpoint
{
    public string Id { get; set; } = Ids.New("cp");
    public string AccountId { get; set; } = "";
    public string ProjectId { get; set; } = "";
    public string MissionId { get; set; } = "";
    public long OwnerGeneration { get; set; }
    public string Name { get; set; } = "";
    public DateTimeOffset At { get; set; }
    public DateTimeOffset Expires { get; set; }
    public List<CheckpointFile> Files { get; set; } = [];
}

public sealed class CheckpointFile
{
    public string Path { get; set; } = "";
    public string? Hash { get; set; }
}

public sealed record CheckpointPreview(string Path, RestorePreview Preview);

public sealed partial class Coordinator
{
    public OpResult CreateCheckpoint(string missionId, string name, IReadOnlyList<string>? paths = null)
    {
        Checkpoint cp;
        string root;
        List<string> files;
        long maxBytes;
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return OpResult.Fail("This session no longer exists.");
            var p = Projects[m.ProjectId];
            files = (paths is { Count: > 0 } ? paths : m.KnownFiles).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (files.Count == 0) return OpResult.Fail("This session has not changed any files yet. Choose the files to include.");
            root = p.Path;
            maxBytes = Settings.MaxCaptureFileBytes;
            cp = new Checkpoint
            {
                AccountId = m.AccountId, ProjectId = p.Id, MissionId = m.Id, OwnerGeneration = p.OwnerGeneration,
                Name = string.IsNullOrWhiteSpace(name) ? $"Checkpoint {Now.ToLocalTime():HH:mm}" : name.Trim()[..Math.Min(name.Trim().Length, 80)],
                At = Now, Expires = Now.AddHours(Settings.RetentionHours),
            };
        }
        foreach (var rel in files)
        {
            var full = HistoryStore.SafeTarget(root, rel);
            if (full is null) return OpResult.Fail($"{rel} is outside the project or behind a link. It cannot be part of a checkpoint.");
            if (!File.Exists(full)) { cp.Files.Add(new CheckpointFile { Path = rel, Hash = null }); continue; }
            if (new FileInfo(full).Length > maxBytes) return OpResult.Fail($"{rel} is larger than the history file limit ({maxBytes / (1024 * 1024)} MB). Leave it out of the checkpoint.");
            var bytes = ChangeCapture.StableRead(full, maxBytes);
            if (bytes is null) return OpResult.Fail($"{rel} could not be read. Try again.");
            cp.Files.Add(new CheckpointFile { Path = rel, Hash = Blobs.Put(cp.AccountId, bytes, cp.Expires) });
        }
        lock (_gate)
        {
            if (!Missions.ContainsKey(missionId) || !Projects.TryGetValue(cp.ProjectId, out var now) || now.OwnerGeneration != cp.OwnerGeneration || now.OwnerAccountId != cp.AccountId)
                return OpResult.Fail("The session or project ownership changed while saving. No checkpoint was saved.");
            Db.Put("checkpoint", cp.Id, cp.AccountId, cp);
        }
        Changed();
        return OpResult.Success(cp.Id, $"Checkpoint \"{cp.Name}\" saved with {Plural(cp.Files.Count, "file", "files")}. It is kept until {cp.Expires.ToLocalTime():g}.");
    }

    public List<object> ListCheckpoints(string missionId)
    {
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m)) return [];
            return Db.All<Checkpoint>("checkpoint", m.AccountId).Where(c => c.MissionId == missionId).OrderByDescending(c => c.At)
                .Select(c => (object)new { c.Id, c.Name, c.At, c.Expires, files = c.Files.Select(f => f.Path).ToList(), expired = CheckpointExpired(c) }).ToList();
        }
    }

    private bool CheckpointExpired(Checkpoint c) =>
        c.Expires <= Now || c.Files.Any(f => f.Hash is not null && Blobs.Get(c.AccountId, f.Hash) is null);

    public (string? Error, List<CheckpointPreview> Items) PreviewCheckpoint(string checkpointId)
    {
        Checkpoint? c;
        Project p;
        lock (_gate)
        {
            c = Db.Get<Checkpoint>("checkpoint", checkpointId);
            if (c is null || !Projects.TryGetValue(c.ProjectId, out p!)) return ("This checkpoint no longer exists.", []);
            if (p.OwnerAccountId != c.AccountId || p.OwnerGeneration != c.OwnerGeneration) return ("Ownership changed since this checkpoint. Restore is disabled.", []);
            if (CheckpointExpired(c)) return ($"This checkpoint expired on {c.Expires.ToLocalTime():g}. Its saved versions are no longer kept.", []);
            if (VerifyProjectIdentity(p) is { } moved) return (moved, []);
        }
        var items = new List<CheckpointPreview>();
        foreach (var f in c.Files)
        {
            var (current, exists, curHash, problem) = History.ReadCurrent(p.Path, f.Path);
            if (problem is not null) { items.Add(new(f.Path, new RestorePreview(0, f.Path, "", "", null, false, 0, "file", false, problem))); continue; }
            if (f.Hash is null)
            {
                items.Add(new(f.Path, new RestorePreview(0, f.Path, current!, "", curHash, true, 0, exists ? "delete-file" : "none", true,
                    exists ? "This file did not exist at the checkpoint. It will be removed." : null)));
                continue;
            }
            var target = History.Text(c.AccountId, f.Hash);
            if (target is null) { items.Add(new(f.Path, new RestorePreview(0, f.Path, current!, "", curHash, false, 0, "file", false, "This saved version is not text or expired."))); continue; }
            items.Add(new(f.Path, new RestorePreview(0, f.Path, current!, target, curHash, true, 0, curHash == f.Hash ? "none" : "whole-file", true,
                !exists ? "This file is missing now (deleted or renamed). It will be created again." : null)));
        }
        return (null, items);
    }

    public OpResult ApplyCheckpoint(string checkpointId, IReadOnlyDictionary<string, string?> previewHashes)
    {
        var (error, items) = PreviewCheckpoint(checkpointId);
        if (error is not null) return OpResult.Fail(error);
        if (items.Any(i => !i.Preview.CanApply)) return OpResult.Fail("Some files cannot be restored. Review the preview again.");
        if (previewHashes.Count != items.Count || items.Any(i => !previewHashes.TryGetValue(i.Path, out var h) || h != i.Preview.CurrentHash))
            return OpResult.Fail("Files changed after the preview. Review again.");
        Checkpoint c;
        Project p;
        lock (_gate)
        {
            c = Db.Get<Checkpoint>("checkpoint", checkpointId)!;
            p = Projects[c.ProjectId];
        }
        if (BeginRestore(p.Id, items.Select(i => i.Path), out var token) is { } busy) return OpResult.Fail(busy);
        try { return ApplyCheckpointLocked(c, p, items); }
        finally { EndRestore(token); }
    }

    private OpResult ApplyCheckpointLocked(Checkpoint c, Project p, List<CheckpointPreview> items)
    {
        var source = new ChangeRecord { ProjectId = c.ProjectId, AccountId = c.AccountId, OwnerGeneration = c.OwnerGeneration, MissionId = c.MissionId };
        var r = ApplyJournaled(p, c.AccountId, c.MissionId, items.Select(i => (i.Preview, source)).ToList());
        RescanProject(p.Id);
        if (r.FailPath is not null)
            return OpResult.Fail(r.Unrolled.Count == 0
                ? $"Stopped at {r.FailPath}: {r.FailMessage} Nothing was changed."
                : $"Stopped at {r.FailPath}: {r.FailMessage} These files stay restored: {string.Join(", ", r.Unrolled)}. Each can be undone from the timeline.");
        var done = Enumerable.Range(0, r.Done).ToList();
        return OpResult.Success(message: done.Count == 0 ? "All files already match the checkpoint." : $"Restored {Plural(done.Count, "file", "files")} to \"{c.Name}\". Each can be undone from the timeline.");
    }

    public sealed record FileLinkResult(string? Path, int? Line, List<string>? Ambiguous, bool None, long? OpenId, List<ChangeRecord>? Choose, long? NewestInProject = null);

    public FileLinkResult? ResolveFileLink(string missionId, string text)
    {
        var m = GetMission(missionId);
        if (m is null) return null;
        var p = GetProject(m.ProjectId)!;
        var cleaned = text.Trim().Trim('"', '\'', '`', '(', ')', ',', '[', ']', '<', '>').TrimEnd('.', ',', ';');
        var lineMatch = System.Text.RegularExpressions.Regex.Match(cleaned, @"^(.*?)(?::(\d+))?(?::\d+)?$");
        var pathPart = lineMatch.Groups[1].Value;
        int? line = lineMatch.Groups[2].Success && int.TryParse(lineMatch.Groups[2].Value, out var ln) ? ln : null;
        var changes = History.ForMission(missionId);
        var rel = System.IO.Path.IsPathRooted(pathPart) ? System.IO.Path.GetRelativePath(p.Path, pathPart) : pathPart.Replace('/', '\\');
        var renamedTo = changes.Where(c => c.Kind == "rename" && rel.Equals(c.OldPath, StringComparison.OrdinalIgnoreCase)).OrderByDescending(c => c.Id).Select(c => c.Path).FirstOrDefault();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { rel };
        if (renamedTo is not null) names.Add(renamedTo);
        foreach (var r in changes.Where(c => c.Kind == "rename" && c.OldPath is not null && names.Contains(c.Path))) names.Add(r.OldPath!);
        var candidates = changes.Where(c => names.Contains(c.Path) || (c.OldPath is not null && names.Contains(c.OldPath))).ToList();
        if (candidates.Count == 0)
            candidates = changes.Where(c => System.IO.Path.GetFileName(c.Path).Equals(System.IO.Path.GetFileName(rel), StringComparison.OrdinalIgnoreCase)).ToList();
        var paths = candidates.Select(c => c.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (paths.Count > 1 && names.Count > 1) paths = [candidates.OrderByDescending(c => c.Id).First().Path];
        if (paths.Count > 1) return new(null, line, paths, false, null, null);
        var versions = candidates.Where(c => c.Kind != "gap" && c.Attribution is "confirmed" or "possible").OrderByDescending(c => c.Id).ToList();
        if (versions.Count == 0) return new(rel, line, null, true, null, null);
        if (versions.Count == 1 && versions[0].Attribution == "confirmed") return new(paths[0], line, null, false, versions[0].Id, null);
        var newest = Db.Query("SELECT MAX(id) FROM changes WHERE project_id=$p AND path=$path COLLATE NOCASE AND kind<>'gap'", r => r.IsDBNull(0) ? (long?)null : r.GetInt64(0),
            ("$p", p.Id), ("$path", paths[0])).FirstOrDefault();
        return new(paths[0], line, null, false, null, versions.Take(30).ToList(), newest);
    }
}
