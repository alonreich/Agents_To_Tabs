using System.Text.RegularExpressions;

namespace AgentsToTabs.Core.Domain;

public static partial class GitRemotes
{
    [GeneratedRegex(@"^\s*\[remote\s+""([^""]+)""\]\s*$")] private static partial Regex RemoteHeader();
    [GeneratedRegex(@"^\s*\[")] private static partial Regex AnyHeader();
    [GeneratedRegex(@"^\s*url\s*=\s*(.+?)\s*$", RegexOptions.IgnoreCase)] private static partial Regex UrlLine();
    [GeneratedRegex(@"^(?:[a-z+]+://)?(?:[^@/]+@)?([^/:]+)(?::\d+)?[:/](.+?)(?:\.git)?/?$", RegexOptions.IgnoreCase)] private static partial Regex UrlParts();

    public static Dictionary<string, string> Read(string projectRoot)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var gitDir = Path.Combine(projectRoot, ".git");
            if (File.Exists(gitDir))
            {
                var pointer = File.ReadAllText(gitDir).Trim();
                if (!pointer.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase)) return result;
                gitDir = Path.GetFullPath(Path.Combine(projectRoot, pointer[7..].Trim()));
                var common = Path.Combine(gitDir, "commondir");
                if (File.Exists(common)) gitDir = Path.GetFullPath(Path.Combine(gitDir, File.ReadAllText(common).Trim()));
            }
            var config = Path.Combine(gitDir, "config");
            if (!File.Exists(config)) return result;
            string? current = null;
            foreach (var line in File.ReadLines(config))
            {
                var h = RemoteHeader().Match(line);
                if (h.Success) { current = h.Groups[1].Value; continue; }
                if (AnyHeader().IsMatch(line)) { current = null; continue; }
                if (current is null) continue;
                var u = UrlLine().Match(line);
                if (u.Success && Canonical(u.Groups[1].Value) is { } c) result.TryAdd(current, c);
            }
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
        return result;
    }

    public static string? Canonical(string url)
    {
        url = url.Trim().Trim('"', '\'');
        if (url.Length == 0 || url.StartsWith("file:", StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(url) || url.StartsWith('.')) return null;
        var m = UrlParts().Match(url);
        return m.Success ? (m.Groups[1].Value + "/" + m.Groups[2].Value.Trim('/')).ToLowerInvariant() : null;
    }

    public static string Host(string canonical) => canonical.Split('/')[0];
}
