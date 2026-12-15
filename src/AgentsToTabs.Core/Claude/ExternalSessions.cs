using System.Text.Json;

namespace AgentsToTabs.Core.Claude;

public sealed record ExternalSession(
    string SessionId, string? Cwd, string? FirstPrompt, DateTimeOffset? Started, DateTimeOffset LastWrite,
    string TranscriptPath, string? OwnerAccountUuid, bool PossiblyActive, string? GitBranch, string? Version, string? Title = null);

public static class ExternalSessions
{
    public const int AdapterVersion = 1;
    public static readonly TimeSpan ActiveWindow = TimeSpan.FromMinutes(3);

    public static bool Quiet(DateTimeOffset lastWrite, DateTimeOffset now) => now - lastWrite >= ActiveWindow;

    public static string Ownership(string? profileUuid, string? ownerUuid) =>
        profileUuid is null || ownerUuid is null ? "unknown" : profileUuid.Equals(ownerUuid, StringComparison.OrdinalIgnoreCase) ? "verified" : "different";

    public static string DefaultConfigDir() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");

    public static string? ProfileAccountUuid(string? configDir)
    {
        var candidates = configDir is null
            ? new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json"), Path.Combine(DefaultConfigDir(), ".claude.json") }
            : new[] { Path.Combine(configDir, ".claude.json") };
        foreach (var f in candidates)
        {
            try
            {
                if (!File.Exists(f)) continue;
                using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var doc = JsonDocument.Parse(fs);
                if (doc.RootElement.TryGetProperty("oauthAccount", out var oa) && oa.TryGetProperty("accountUuid", out var u))
                    return u.GetString();
            }
            catch { }
        }
        return null;
    }

    public static string? ProfileEmail(string? configDir)
    {
        var candidates = configDir is null
            ? new[] { Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude.json"), Path.Combine(DefaultConfigDir(), ".claude.json") }
            : new[] { Path.Combine(configDir, ".claude.json") };
        foreach (var f in candidates)
        {
            try
            {
                if (!File.Exists(f)) continue;
                using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var doc = JsonDocument.Parse(fs);
                if (doc.RootElement.TryGetProperty("oauthAccount", out var oa) && oa.TryGetProperty("emailAddress", out var e) && e.GetString() is { Length: > 0 } s)
                    return s;
            }
            catch { }
        }
        return null;
    }

    public static List<ExternalSession> Discover(string? configDir, int max = 500)
    {
        var root = Path.Combine(configDir ?? DefaultConfigDir(), "projects");
        var result = new List<ExternalSession>();
        if (!Directory.Exists(root)) return result;
        IEnumerable<FileInfo> files;
        try
        {
            files = new DirectoryInfo(root).EnumerateFiles("*.jsonl", SearchOption.AllDirectories)
                .Where(f => !f.FullName.Contains(Path.DirectorySeparatorChar + "subagents" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(f => f.LastWriteTimeUtc).Take(max).ToList();
        }
        catch { return result; }
        foreach (var f in files)
        {
            var s = ReadHead(f);
            if (s is not null) result.Add(s);
        }
        return result;
    }

    public static ExternalSession? ReadHead(FileInfo f, int maxLines = 200)
    {
        try
        {
            using var fs = new FileStream(f.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var sr = new StreamReader(fs);
            string? sessionId = Path.GetFileNameWithoutExtension(f.Name), cwd = null, prompt = null, owner = null, branch = null, version = null;
            DateTimeOffset? started = null;
            for (var i = 0; i < maxLines; i++)
            {
                var line = sr.ReadLine();
                if (line is null) break;
                if (line.Length > 200_000) continue;
                JsonDocument doc;
                try { doc = JsonDocument.Parse(line); } catch { continue; }
                using (doc)
                {
                    var r = doc.RootElement;
                    if (r.ValueKind != JsonValueKind.Object) continue;
                    var type = r.TryGetProperty("type", out var t) ? t.GetString() : null;
                    if (type == "session-owner" && r.TryGetProperty("accountUuid", out var au)) owner = au.GetString();
                    if (cwd is null && r.TryGetProperty("cwd", out var c)) cwd = c.GetString();
                    if (branch is null && r.TryGetProperty("gitBranch", out var gb)) branch = gb.GetString();
                    if (version is null && r.TryGetProperty("version", out var vv)) version = vv.GetString();
                    if (started is null && r.TryGetProperty("timestamp", out var ts) && DateTimeOffset.TryParse(ts.GetString(), out var dto)) started = dto;
                    if (prompt is null && type == "user" && r.TryGetProperty("message", out var msg))
                        prompt = ExtractText(msg);
                }
                if (cwd is not null && prompt is not null && owner is not null) break;
            }
            var possiblyActive = DateTimeOffset.UtcNow - f.LastWriteTimeUtc < ActiveWindow;
            return new(sessionId!, cwd, prompt, started, f.LastWriteTimeUtc, f.FullName, owner, possiblyActive, branch, version, CustomTitle(f.FullName));
        }
        catch { return null; }
    }

    public static string? CustomTitle(string path, int tailBytes = 512 * 1024)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fs.Length > tailBytes) fs.Seek(-tailBytes, SeekOrigin.End);
            using var sr = new StreamReader(fs);
            if (fs.Position > 0) sr.ReadLine();
            string? title = null;
            while (sr.ReadLine() is { } line)
            {
                if (!line.Contains("\"custom-title\"", StringComparison.Ordinal)) continue;
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    if (doc.RootElement.TryGetProperty("customTitle", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() is { Length: > 0 } v) title = v.Trim();
                }
                catch (JsonException) { }
            }
            return title;
        }
        catch { return null; }
    }

    private static string? ExtractText(JsonElement msg)
    {
        if (!msg.TryGetProperty("content", out var content)) return null;
        string? text = content.ValueKind switch
        {
            JsonValueKind.String => content.GetString(),
            JsonValueKind.Array => content.EnumerateArray()
                .Where(p => p.TryGetProperty("type", out var pt) && pt.GetString() == "text" && p.TryGetProperty("text", out _))
                .Select(p => p.GetProperty("text").GetString()).FirstOrDefault(),
            _ => null,
        };
        if (text is null) return null;
        text = text.Trim();
        if (text.StartsWith('<')) return null;
        return text.Length > 300 ? text[..300] : text;
    }
}
