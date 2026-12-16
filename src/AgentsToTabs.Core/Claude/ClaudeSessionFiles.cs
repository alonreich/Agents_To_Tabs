using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentsToTabs.Core.Claude;

public sealed record SessionWipeResult(int Removed, List<string> Failed);

public static partial class ClaudeSessionFiles
{
    [GeneratedRegex("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$")]
    private static partial Regex IdPattern();

    public static bool ValidId(string? sessionId) => sessionId is not null && IdPattern().IsMatch(sessionId);

    public static string? ConfigDirOfTranscript(string? transcriptPath)
    {
        if (string.IsNullOrEmpty(transcriptPath)) return null;
        var slug = Path.GetDirectoryName(transcriptPath);
        var projects = slug is null ? null : Path.GetDirectoryName(slug);
        if (projects is null || !string.Equals(Path.GetFileName(projects), "projects", StringComparison.OrdinalIgnoreCase)) return null;
        return Path.GetDirectoryName(projects);
    }

    public static List<string> Targets(string configDir, string sessionId)
    {
        var list = new List<string>();
        if (!ValidId(sessionId) || string.IsNullOrWhiteSpace(configDir) || !Directory.Exists(configDir)) return list;
        void Add(string p) { if (File.Exists(p) || Directory.Exists(p)) list.Add(p); }
        var projects = Path.Combine(configDir, "projects");
        if (Directory.Exists(projects))
            foreach (var d in SafeDirs(projects))
            {
                Add(Path.Combine(d, sessionId + ".jsonl"));
                Add(Path.Combine(d, sessionId));
            }
        var todos = Path.Combine(configDir, "todos");
        if (Directory.Exists(todos))
            foreach (var f in SafeFiles(todos, sessionId + "*.json")) list.Add(f);
        Add(Path.Combine(configDir, "file-history", sessionId));
        Add(Path.Combine(configDir, "session-env", sessionId));
        Add(Path.Combine(configDir, "tasks", sessionId));
        Add(Path.Combine(configDir, "debug", sessionId + ".txt"));
        return list;
    }

    public static SessionWipeResult Delete(string configDir, string sessionId)
    {
        var failed = new List<string>();
        var removed = 0;
        if (!ValidId(sessionId)) return new(0, failed);
        var root = Path.GetFullPath(configDir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        foreach (var t in Targets(configDir, sessionId))
        {
            var full = Path.GetFullPath(t);
            if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                if (Directory.Exists(full)) Directory.Delete(full, recursive: true); else File.Delete(full);
                removed++;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed.Add(full); }
        }
        var history = Path.Combine(configDir, "history.jsonl");
        try { if (File.Exists(history) && FilterHistory(history, sessionId)) removed++; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { failed.Add(history); }
        return new(removed, failed);
    }

    internal static bool FilterHistory(string path, string sessionId)
    {
        var lines = File.ReadAllLines(path);
        var kept = lines.Where(l => !LineBelongsTo(l, sessionId)).ToArray();
        if (kept.Length == lines.Length) return false;
        var tmp = path + ".att-tmp";
        File.WriteAllLines(tmp, kept);
        File.Move(tmp, path, overwrite: true);
        return true;
    }

    private static bool LineBelongsTo(string line, string sessionId)
    {
        if (line.IndexOf(sessionId, StringComparison.OrdinalIgnoreCase) < 0) return false;
        try
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("sessionId", out var s)
                && s.ValueKind == JsonValueKind.String && string.Equals(s.GetString(), sessionId, StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException) { return false; }
    }

    private static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.GetDirectories(dir); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }

    private static IEnumerable<string> SafeFiles(string dir, string pattern)
    {
        try { return Directory.GetFiles(dir, pattern); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
