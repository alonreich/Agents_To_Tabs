using System.Text.Json;
using System.Text.RegularExpressions;
using AgentsToTabs.Core.Claude;

namespace AgentsToTabs.Core.Providers.Codex;

public static partial class CodexSessionFiles
{
    private static readonly string[] Folders = ["sessions", "archived_sessions"];

    [GeneratedRegex("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$")]
    private static partial Regex IdPattern();

    public static bool ValidId(string? id) => id is not null && IdPattern().IsMatch(id);

    public static string DefaultHome() =>
        Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } home ? home : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");

    private static readonly EnumerationOptions Walk = new()
    {
        RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true, MaxRecursionDepth = 6,
    };

    private static string Root(string home) => Path.GetFullPath(home).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;

    public static IEnumerable<FileInfo> Rollouts(string home)
    {
        foreach (var folder in Folders)
        {
            var dir = new DirectoryInfo(Path.Combine(home, folder));
            if (!dir.Exists || dir.Attributes.HasFlag(FileAttributes.ReparsePoint)) continue;
            IEnumerable<FileInfo> files;
            try { files = dir.EnumerateFiles("rollout-*.jsonl", Walk).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var f in files) yield return f;
        }
    }

    public static string? IdOf(string fileName)
    {
        var stem = Path.GetFileNameWithoutExtension(fileName);
        return stem.Length >= 36 && ValidId(stem[^36..]) ? stem[^36..] : null;
    }

    public static List<ExternalSession> Discover(string home, int max = 500)
    {
        var result = new List<ExternalSession>();
        foreach (var f in Rollouts(home).OrderByDescending(f => f.LastWriteTimeUtc).Take(max))
            if (ReadHead(f) is { } s) result.Add(s);
        return result;
    }

    public static ExternalSession? ReadHead(FileInfo f, int maxLines = 400)
    {
        if (IdOf(f.Name) is not { } id) return null;
        try
        {
            using var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs);
            string? cwd = null, prompt = null, version = null, title = null;
            DateTimeOffset? started = null;
            for (var i = 0; i < maxLines && (cwd is null || prompt is null); i++)
            {
                var line = sr.ReadLine();
                if (line is null) break;
                if (line.Length > 400_000) continue;
                JsonDocument doc;
                try { doc = JsonDocument.Parse(line); } catch (JsonException) { continue; }
                using (doc)
                {
                    var r = doc.RootElement;
                    if (r.ValueKind != JsonValueKind.Object || !r.TryGetProperty("payload", out var p) || p.ValueKind != JsonValueKind.Object) continue;
                    var type = Str(r, "type");
                    if (type == "session_meta")
                    {
                        if (Str(p, "id") is { } metaId && !metaId.Equals(id, StringComparison.OrdinalIgnoreCase)) return null;
                        cwd ??= Str(p, "cwd");
                        version ??= Str(p, "cli_version");
                        if (started is null && DateTimeOffset.TryParse(Str(p, "timestamp"), out var ts)) started = ts;
                    }
                    else if (type == "event_msg" && Str(p, "type") == "user_message" && Str(p, "message") is { Length: > 0 } said) prompt ??= said;
                    else if (type == "event_msg" && Str(p, "type") == "thread_name_updated" && Str(p, "thread_name") is { Length: > 0 } name) title = name;
                    else if (prompt is null && type == "response_item" && Str(p, "type") == "message" && Str(p, "role") == "user" && UserText(p) is { } text) prompt = text;
                }
            }
            var possiblyActive = DateTimeOffset.UtcNow - f.LastWriteTimeUtc < ExternalSessions.ActiveWindow;
            return new(id, cwd, prompt, started, f.LastWriteTimeUtc, f.FullName, null, possiblyActive, null, version, title);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string? UserText(JsonElement p)
    {
        if (!p.TryGetProperty("content", out var c) || c.ValueKind != JsonValueKind.Array) return null;
        foreach (var part in c.EnumerateArray())
            if (Str(part, "text") is { Length: > 0 } t && !t.TrimStart().StartsWith('<') && !t.TrimStart().StartsWith("# AGENTS.md", StringComparison.Ordinal)) return t;
        return null;
    }

    private static string? Str(JsonElement e, string n) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    public static List<string> FilesFor(string home, string id) =>
        !ValidId(id) ? [] : Rollouts(home).Where(f => string.Equals(IdOf(f.Name), id, StringComparison.OrdinalIgnoreCase)).Select(f => f.FullName).ToList();

    public static SessionWipeResult Delete(string home, string id)
    {
        var failed = new List<string>();
        var removed = 0;
        if (!ValidId(id) || !Directory.Exists(home)) return new(0, failed);
        var root = Root(home);
        foreach (var file in FilesFor(home, id))
        {
            var full = Path.GetFullPath(file);
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            try { File.Delete(full); removed++; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed.Add(full); }
        }
        return new(removed, failed);
    }

    public static string CopyInto(string sourcePath, string sourceHome, string targetHome)
    {
        var source = Path.GetFullPath(sourcePath);
        var root = Root(sourceHome);
        if (!source.StartsWith(root, StringComparison.OrdinalIgnoreCase) || IdOf(source) is null) throw new InvalidOperationException("This Codex chat file is not inside the Codex folder.");
        var target = Path.GetFullPath(Path.Combine(targetHome, source[root.Length..]));
        if (!target.StartsWith(Root(targetHome), StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("This Codex chat cannot be copied.");
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        if (!File.Exists(target))
        {
            using var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write);
            input.CopyTo(output);
        }
        return target;
    }
}
