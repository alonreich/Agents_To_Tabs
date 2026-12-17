using System.Text.Json;
using System.Text.RegularExpressions;

namespace AgentsToTabs.Core.Claude;

public sealed record InstalledVersions(string? Node, string? Npm, string? Claude, bool ClaudeIsNpm);

public sealed record UpdateItem(string Component, string Name, string Installed, string Latest, string Command, string Detail);

public static partial class UpdateCheck
{
    public const string NodeIndexUrl = "https://nodejs.org/dist/index.json";
    public const string NpmLatestUrl = "https://registry.npmjs.org/npm/latest";
    public const string ClaudeLatestUrl = "https://registry.npmjs.org/@anthropic-ai/claude-code/latest";

    [GeneratedRegex(@"(\d+)\.(\d+)(?:\.(\d+))?")]
    private static partial Regex VersionPattern();

    public static Version? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = VersionPattern().Match(text);
        if (!m.Success) return null;
        return new Version(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), m.Groups[3].Success ? int.Parse(m.Groups[3].Value) : 0);
    }

    public static bool IsNewer(string? latest, string? installed)
    {
        var l = Parse(latest);
        var i = Parse(installed);
        return l is not null && i is not null && l > i;
    }

    public static string? LatestNodeLts(string json, string? installed)
    {
        using var doc = JsonDocument.Parse(json);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) return null;
        var major = Parse(installed)?.Major;
        string? newestLts = null;
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty("version", out var v) || v.ValueKind != JsonValueKind.String) continue;
            var lts = e.TryGetProperty("lts", out var l) && l.ValueKind == JsonValueKind.String;
            if (!lts) continue;
            var ver = v.GetString();
            newestLts ??= ver;
            if (major is not null && Parse(ver)?.Major == major) return ver;
        }
        return newestLts;
    }

    public static string? NpmLatest(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    public static bool IsSkipped(IReadOnlyDictionary<string, string> skipped, string component, string latest) =>
        skipped.TryGetValue(component, out var s) && !IsNewer(latest, s);

    public static async Task<List<UpdateItem>> FindAsync(InstalledVersions installed, Func<string, Task<string?>> fetch, IReadOnlyDictionary<string, string> skipped, List<string>? failures = null)
    {
        var found = new List<UpdateItem>();
        async Task<string?> Get(string url) { try { return await fetch(url); } catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException) { return null; } }
        async Task<string?> Latest(string name, string url, Func<string, string?> parse)
        {
            try
            {
                if (await Get(url) is { } body && parse(body) is { } version && Parse(version) != null) return version;
            }
            catch (Exception e) when (e is JsonException or InvalidOperationException or OverflowException) { }
            failures?.Add(name);
            return null;
        }
        if (installed.Claude is null && installed.Node is null && installed.Npm is null) failures?.Add("installed versions");
        if (installed.Claude is { } claude && await Latest("Claude Code", ClaudeLatestUrl, NpmLatest) is { } cl && IsNewer(cl, claude))
            found.Add(new("claude", "Claude Code", Clean(claude), Clean(cl),
                installed.ClaudeIsNpm ? "npm install -g @anthropic-ai/claude-code@latest" : "claude update",
                "Sessions you start after the update use the new version."));
        if (installed.Node is { } node && await Latest("Node.js", NodeIndexUrl, json => LatestNodeLts(json, node)) is { } nl && IsNewer(nl, node))
            found.Add(new("node", "Node.js", Clean(node), Clean(nl), "winget upgrade --id OpenJS.NodeJS.LTS --exact --source winget",
                "Needed for the npm version of Claude Code. Restart the app after the update."));
        if (installed.Npm is { } npm && await Latest("npm", NpmLatestUrl, NpmLatest) is { } pl && IsNewer(pl, npm))
            found.Add(new("npm", "npm", Clean(npm), Clean(pl), "npm install -g npm@latest", "Installs and updates the npm version of Claude Code."));
        return found.Where(u => !IsSkipped(skipped, u.Component, u.Latest)).ToList();
    }

    private static string Clean(string v) => Parse(v)?.ToString(3) ?? v.Trim();
}
