using System.Collections.Concurrent;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Storage;

namespace AgentsToTabs.Core.History;

public sealed record Attribution(string Kind, string? MissionId, string? RunId, string? PromptId, string? Evidence);

public sealed class ChangeCapture : IDisposable
{
    private readonly Db _db;
    private readonly BlobStore _blobs;
    private readonly Func<AppSettings> _getSettings;
    private AppSettings Cfg => _getSettings();
    private readonly Func<string, DateTimeOffset, string?, Attribution> _attribute;
    public Func<long, bool>? Reserve { get; set; }
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _pending = new(StringComparer.OrdinalIgnoreCase);
    private FileSystemWatcher? _watcher;
    private readonly Lock _gate = new();

    public Project Project { get; }
    public string AccountId { get; }
    public long OwnerGeneration { get; }
    public DateTimeOffset? LastScan { get; private set; }
    public int SkippedFiles { get; private set; }
    public int BaselineFiles { get; private set; }
    public bool Active => _watcher is not null;
    public List<(DateTimeOffset At, string Reason)> Gaps { get; } = [];

    public event Action<ChangeRecord>? Recorded;

    public TimeSpan Debounce { get; set; } = TimeSpan.FromMilliseconds(350);

    public ChangeCapture(Db db, BlobStore blobs, Func<AppSettings> settings, Project project, string accountId, long ownerGeneration,
        Func<string, DateTimeOffset, string?, Attribution> attribute)
    {
        _db = db;
        _blobs = blobs;
        _getSettings = settings;
        Project = project;
        AccountId = accountId;
        OwnerGeneration = ownerGeneration;
        _attribute = attribute;
    }

    public string Rel(string full) => Path.GetRelativePath(Project.Path, full);

    public static string? NormalizeExclude(string entry)
    {
        var e = entry.Trim().Replace('\\', '/').Trim('/');
        if (e.Length == 0 || e.Contains(':') || e.Split('/').Any(p => p is "" or "." or "..")) return null;
        return e;
    }

    private static bool Excluded(string[] parts, List<string> excluded)
    {
        foreach (var entry in excluded)
        {
            if (NormalizeExclude(entry) is not { } e) continue;
            if (!e.Contains('/'))
            {
                if (parts.Contains(e, StringComparer.OrdinalIgnoreCase)) return true;
                continue;
            }
            var segs = e.Split('/');
            if (segs.Length <= parts.Length && segs.Select((s, i) => string.Equals(s, parts[i], StringComparison.OrdinalIgnoreCase)).All(x => x)) return true;
        }
        return false;
    }

    public bool IsExcluded(string relPath)
    {
        var parts = relPath.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (Cfg.ExcludePatterns is { } excluded && Excluded(parts, excluded)) return true;
        var name = parts.LastOrDefault() ?? "";
        if (name.Equals("TASK-IN-PROGRESS.md", StringComparison.OrdinalIgnoreCase)) return false;
        if (name.StartsWith(".TASK-IN-PROGRESS.md.", StringComparison.OrdinalIgnoreCase)) return true;
        if (name.EndsWith(".agentstotabs-restore", StringComparison.OrdinalIgnoreCase)) return true;
        var ext = Path.GetExtension(name).ToLowerInvariant();
        if (ext is ".exe" or ".dll" or ".pdb" or ".obj" or ".lib" or ".so" or ".dylib" or ".zip" or ".7z" or ".rar" or ".gz" or ".tar"
            or ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".ico" or ".webp" or ".mp3" or ".mp4" or ".wav" or ".mov" or ".avi" or ".mkv"
            or ".pdf" or ".psd" or ".iso" or ".msi" or ".nupkg" or ".class" or ".jar" or ".pyc" or ".db" or ".sqlite" or ".lock" or ".tmp" or ".swp")
            return true;
        if (name.StartsWith(".env", StringComparison.OrdinalIgnoreCase) || ext is ".pem" or ".key" or ".pfx" or ".p12" || name.Contains("credentials", StringComparison.OrdinalIgnoreCase))
            return true;
        return false;
    }

    public static bool LooksBinary(ReadOnlySpan<byte> data)
    {
        var n = Math.Min(data.Length, 8000);
        for (var i = 0; i < n; i++) if (data[i] == 0) return true;
        return false;
    }

    private DateTimeOffset Expires(DateTimeOffset at) => at.AddHours(Cfg.RetentionHours);

    public List<ChangeRecord> Reconcile(string reason)
    {
        var recorded = new List<ChangeRecord>();
        var manifest = _db.Query("SELECT rel_path, hash, size, mtime FROM manifests WHERE project_id=$p",
                r => (Rel: r.GetString(0), Hash: r.IsDBNull(1) ? null : r.GetString(1), Size: r.GetInt64(2), MTime: r.GetInt64(3)), ("$p", Project.Id))
            .ToDictionary(x => x.Rel, StringComparer.OrdinalIgnoreCase);
        var firstBaseline = manifest.Count == 0;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var count = 0;
        SkippedFiles = 0;
        foreach (var file in SafeEnumerate(Project.Path))
        {
            var rel = Rel(file);
            if (IsExcluded(rel)) continue;
            if (++count > Cfg.MaxBaselineFiles) { SkippedFiles++; continue; }
            seen.Add(rel);
            FileInfo fi;
            try { fi = new FileInfo(file); } catch { continue; }
            if (fi.Length > Cfg.MaxCaptureFileBytes) { SkippedFiles++; UpsertManifest(rel, null, fi.Length, fi.LastWriteTimeUtc.Ticks); continue; }
            if (manifest.TryGetValue(rel, out var m) && m.Size == fi.Length && m.MTime == fi.LastWriteTimeUtc.Ticks) continue;
            var bytes = StableRead(file, Cfg.MaxCaptureFileBytes);
            if (bytes is null || LooksBinary(bytes)) { SkippedFiles++; continue; }
            var now = DateTimeOffset.UtcNow;
            var known = manifest.TryGetValue(rel, out var prev);
            if (!(known && prev.Hash == BlobStore.Hash(bytes)) && Reserve is { } reserve && !reserve(bytes.Length))
            {
                UpsertManifest(rel, null, fi.Length, fi.LastWriteTimeUtc.Ticks);
                if (firstBaseline) SkippedFiles++;
                else recorded.Add(Record(new ChangeRecord
                {
                    Path = rel, Kind = "gap", At = now, Attribution = "gap",
                    Evidence = $"Capture gap: storage limit reached during {reason} · this version was not saved. Free space or raise the limit in Settings › History.",
                }));
                continue;
            }
            var hash = _blobs.Put(AccountId, bytes, Expires(now));
            if (known && prev.Hash != hash && !firstBaseline)
            {
                recorded.Add(Record(new ChangeRecord
                {
                    Path = rel, OldHash = prev.Hash, NewHash = hash, Size = bytes.Length, Kind = "modify", At = now,
                    Attribution = "unknown", Evidence = $"Net change found by {reason} · intermediate saves unknown",
                }));
            }
            else if (!manifest.ContainsKey(rel) && !firstBaseline)
            {
                recorded.Add(Record(new ChangeRecord
                {
                    Path = rel, NewHash = hash, Size = bytes.Length, Kind = "create", At = now, Attribution = "unknown",
                    Evidence = $"New file found by {reason}",
                }));
            }
            UpsertManifest(rel, hash, fi.Length, fi.LastWriteTimeUtc.Ticks);
        }
        if (!firstBaseline)
        {
            foreach (var (rel, m) in manifest)
            {
                if (seen.Contains(rel) || IsExcluded(rel)) continue;
                if (File.Exists(Path.Combine(Project.Path, rel))) continue;
                recorded.Add(Record(new ChangeRecord
                {
                    Path = rel, OldHash = m.Hash, Kind = "delete", At = DateTimeOffset.UtcNow, Attribution = "unknown",
                    Evidence = $"Deletion found by {reason}",
                }));
                _db.Exec("DELETE FROM manifests WHERE project_id=$p AND rel_path=$r", ("$p", Project.Id), ("$r", rel));
            }
        }
        BaselineFiles = seen.Count;
        LastScan = DateTimeOffset.UtcNow;
        return recorded;
    }

    private static IEnumerable<string> SafeEnumerate(string root)
    {
        var stack = new Stack<string>([root]);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            string[] files = [], dirs = [];
            try
            {
                var di = new DirectoryInfo(dir);
                if (dir != root && (di.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                files = Directory.GetFiles(dir);
                dirs = Directory.GetDirectories(dir);
            }
            catch { }
            foreach (var f in files) yield return f;
            foreach (var d in dirs)
            {
                var name = Path.GetFileName(d);
                if (name is ".git" or "node_modules") continue;
                stack.Push(d);
            }
        }
    }

    public static byte[]? StableRead(string path) => StableRead(path, long.MaxValue);

    public static byte[]? StableRead(string path, long maxBytes)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                var before = new FileInfo(path);
                if (!before.Exists || before.Length > maxBytes || before.Length > Array.MaxLength) return null;
                byte[] data;
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    if (fs.Length > maxBytes || fs.Length > Array.MaxLength) return null;
                    data = new byte[fs.Length];
                    fs.ReadExactly(data);
                }
                var after = new FileInfo(path);
                if (after.Length == before.Length && after.LastWriteTimeUtc == before.LastWriteTimeUtc) return data;
            }
            catch (FileNotFoundException) { return null; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { return null; }
            Thread.Sleep(80 * (attempt + 1));
        }
        return null;
    }

    public static string? StableHash(string path)
    {
        var buf = new byte[81920];
        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                var before = new FileInfo(path);
                if (!before.Exists) return null;
                using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, buf.Length, FileOptions.SequentialScan))
                {
                    int n;
                    while ((n = fs.Read(buf, 0, buf.Length)) > 0) sha.AppendData(buf, 0, n);
                }
                var after = new FileInfo(path);
                if (after.Length == before.Length && after.LastWriteTimeUtc == before.LastWriteTimeUtc) return Convert.ToHexStringLower(sha.GetHashAndReset());
            }
            catch (FileNotFoundException) { return null; }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { return null; }
            Thread.Sleep(80 * (attempt + 1));
        }
        return null;
    }

    private void UpsertManifest(string rel, string? hash, long size, long mtime) =>
        _db.Exec("INSERT INTO manifests(project_id, rel_path, hash, size, mtime) VALUES($p,$r,$h,$s,$m) " +
                 "ON CONFLICT(project_id, rel_path) DO UPDATE SET hash=$h, size=$s, mtime=$m",
            ("$p", Project.Id), ("$r", rel), ("$h", hash), ("$s", size), ("$m", mtime));

    public void Start()
    {
        if (_watcher is not null) return;
        _watcher = new FileSystemWatcher(Project.Path)
        {
            IncludeSubdirectories = true,
            InternalBufferSize = 64 * 1024,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.DirectoryName,
        };
        _watcher.Changed += (_, e) => Schedule(e.FullPath, null);
        _watcher.Created += (_, e) => Schedule(e.FullPath, null);
        _watcher.Deleted += (_, e) => Schedule(e.FullPath, null);
        _watcher.Renamed += (_, e) => Schedule(e.FullPath, e.OldFullPath);
        _watcher.Error += (_, e) => { if (_watcher is not null) try { OnOverflow(e.GetException()?.Message ?? "Watcher error"); } catch { } };
        _watcher.EnableRaisingEvents = true;
    }

    public void Stop()
    {
        var w = _watcher;
        _watcher = null;
        w?.Dispose();
        foreach (var c in _pending.Values) c.Cancel();
        _pending.Clear();
    }

    private void OnOverflow(string reason)
    {
        var now = DateTimeOffset.UtcNow;
        lock (_gate) Gaps.Add((now, reason));
        Record(new ChangeRecord { Path = "", Kind = "gap", At = now, Attribution = "gap", Evidence = "Capture gap: " + reason + " · reconciled from last manifest" });
        _ = Task.Run(() => { try { Reconcile("overflow reconciliation"); } catch { } });
    }

    private void Schedule(string fullPath, string? oldFullPath)
    {
        var rel = Rel(fullPath);
        if (rel.StartsWith("..") || IsExcluded(rel)) return;
        if (Directory.Exists(fullPath)) return;
        var cts = new CancellationTokenSource();
        var prev = _pending.AddOrUpdate(fullPath, cts, (_, old) => { old.Cancel(); return cts; });
        _ = Task.Delay(Debounce, cts.Token).ContinueWith(t =>
        {
            if (t.IsCanceled) return;
            _pending.TryRemove(new KeyValuePair<string, CancellationTokenSource>(fullPath, cts));
            try { Observe(fullPath, oldFullPath); } catch { OnOverflow("Unreadable change for " + rel); }
        }, TaskScheduler.Default);
    }

    public ChangeRecord? Observe(string fullPath, string? oldFullPath = null)
    {
        lock (_gate)
        {
            if (_watcher is null && oldFullPath is null && !Active) {  }
            var rel = Rel(fullPath);
            var oldRel = oldFullPath is null ? null : Rel(oldFullPath);
            var prev = ManifestEntry(oldRel ?? rel);
            var now = DateTimeOffset.UtcNow;
            if (!File.Exists(fullPath))
            {
                if (prev is null) return null;
                _db.Exec("DELETE FROM manifests WHERE project_id=$p AND rel_path=$r", ("$p", Project.Id), ("$r", rel));
                return Record(new ChangeRecord { Path = rel, OldHash = prev.Value.Hash, Kind = "delete", At = now, Evidence = "Observed deletion" });
            }
            var fi = new FileInfo(fullPath);
            if (fi.Length > Cfg.MaxCaptureFileBytes)
            {
                UpsertManifest(rel, null, fi.Length, fi.LastWriteTimeUtc.Ticks);
                return Record(new ChangeRecord { Path = rel, Kind = "modify", At = now, Size = fi.Length, Evidence = "Metadata only · file exceeds capture size limit" });
            }
            var bytes = StableRead(fullPath, Cfg.MaxCaptureFileBytes);
            if (bytes is null) { OnOverflow("Could not read a stable version of " + rel); return null; }
            if (LooksBinary(bytes)) { UpsertManifest(rel, null, fi.Length, fi.LastWriteTimeUtc.Ticks); return null; }
            var hash = BlobStore.Hash(bytes);
            if (oldRel is not null)
            {
                _db.Exec("DELETE FROM manifests WHERE project_id=$p AND rel_path=$r", ("$p", Project.Id), ("$r", oldRel));
                if (prev?.Hash != hash && Reserve is { } full && !full(bytes.Length))
                {
                    UpsertManifest(rel, null, fi.Length, fi.LastWriteTimeUtc.Ticks);
                    return Record(new ChangeRecord { Path = rel, OldPath = oldRel, Kind = "gap", At = now, Attribution = "gap", Evidence = "Capture gap: storage limit reached · this renamed version was not saved. Free space or raise the limit in Settings › History." });
                }
                _blobs.Put(AccountId, bytes, Expires(now));
                UpsertManifest(rel, hash, fi.Length, fi.LastWriteTimeUtc.Ticks);
                return Record(new ChangeRecord
                {
                    Path = rel, OldPath = oldRel, OldHash = prev?.Hash, NewHash = hash, Size = bytes.Length, At = now,
                    Kind = string.Equals(rel, oldRel, StringComparison.OrdinalIgnoreCase) ? "rename" : "rename",
                    Evidence = prev?.Hash == hash ? "Observed rename" : "Observed rename with content change",
                });
            }
            if (prev?.Hash == hash) { UpsertManifest(rel, hash, fi.Length, fi.LastWriteTimeUtc.Ticks); return null; }
            if (Reserve is { } reserve && !reserve(bytes.Length))
            {
                UpsertManifest(rel, null, fi.Length, fi.LastWriteTimeUtc.Ticks);
                return Record(new ChangeRecord { Path = rel, Kind = "gap", At = now, Attribution = "gap", Evidence = "Capture gap: storage limit reached · this version was not saved. Free space or raise the limit in Settings › History." });
            }
            _blobs.Put(AccountId, bytes, Expires(now));
            UpsertManifest(rel, hash, fi.Length, fi.LastWriteTimeUtc.Ticks);
            return Record(new ChangeRecord
            {
                Path = rel, OldHash = prev?.Hash, NewHash = hash, Size = bytes.Length, At = now,
                Kind = prev is null ? "create" : "modify", Evidence = "Observed save",
            });
        }
    }

    private (string? Hash, long Size)? ManifestEntry(string rel)
    {
        var rows = _db.Query("SELECT hash, size FROM manifests WHERE project_id=$p AND rel_path=$r",
            r => (r.IsDBNull(0) ? null : r.GetString(0), r.GetInt64(1)), ("$p", Project.Id), ("$r", rel));
        return rows.Count == 0 ? null : rows[0];
    }

    private ChangeRecord Record(ChangeRecord c)
    {
        c.ProjectId = Project.Id;
        c.AccountId = AccountId;
        c.OwnerGeneration = OwnerGeneration;
        if (c.Kind != "gap" && c.Attribution is "unknown" && !(c.Evidence?.Contains("found by") ?? false))
        {
            var a = _attribute(c.Path, c.At, c.NewHash);
            c.Attribution = a.Kind;
            c.MissionId = a.MissionId;
            c.RunId = a.RunId;
            c.PromptId = a.PromptId;
            if (a.Evidence is not null) c.Evidence = $"{c.Evidence} · {a.Evidence}";
        }
        (c.Added, c.Removed) = LineCounts(c);
        c.Id = HistoryStore.Insert(_db, c, Expires(c.At));
        try { Recorded?.Invoke(c); } catch { }
        return c;
    }

    private (int, int) LineCounts(ChangeRecord c)
    {
        try
        {
            var before = c.OldHash is null ? "" : System.Text.Encoding.UTF8.GetString(_blobs.Get(AccountId, c.OldHash) ?? []);
            var after = c.NewHash is null ? "" : System.Text.Encoding.UTF8.GetString(_blobs.Get(AccountId, c.NewHash) ?? []);
            if (c.Kind == "gap") return (0, 0);
            var d = Diff.LineDiff.Compute(before, after);
            return (d.Added, d.Removed);
        }
        catch { return (0, 0); }
    }

    public void Dispose() => Stop();
}
