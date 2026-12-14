using System.Text.Json;
using System.Text.RegularExpressions;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Core.Coordinator;

public sealed record InstructionStatus(string Path, string Scope, string Status, string Explanation);

public sealed record InstructionReport(List<InstructionStatus> Files, List<string> Limits);

public sealed partial class Coordinator
{
    public InstructionReport Instructions(string missionId)
    {
        Mission m;
        Project p;
        Run? run;
        List<(string Path, string Scope, string Reason)> loaded;
        List<Capability> caps;
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out m!)) return new([], ["This session no longer exists."]);
            p = Projects[m.ProjectId];
            run = RunFor(m.Id);
            loaded = run?.Instructions.ToList() ?? [];
            caps = Capabilities.ToList();
        }
        bool Has(string name) => caps.Any(c => c.Name.StartsWith(name, StringComparison.Ordinal) && c.Available);
        var eventSupported = Has("Hooks: PreToolUse");
        var agentsNative = Has("AGENTS.md loaded directly");
        var agentsEvent = Has("InstructionsLoaded event for AGENTS.md");
        var profile = Paths.ProfileConfigDir(m.AccountId);
        var excludes = ReadExcludes(p.Path, profile);

        var candidates = new List<(string Path, string Scope)>
        {
            (Path.Combine(profile, "CLAUDE.md"), "Your Claude Code profile"),
            (Path.Combine(p.Path, "CLAUDE.md"), "Project"),
            (Path.Combine(p.Path, ".claude", "CLAUDE.md"), "Project"),
            (Path.Combine(p.Path, "AGENTS.md"), "Project"),
            (Path.Combine(p.Path, "CLAUDE.local.md"), "Project, private"),
        };
        try
        {
            var rules = Path.Combine(p.Path, ".claude", "rules");
            if (Directory.Exists(rules))
                candidates.AddRange(Directory.EnumerateFiles(rules, "*.md", SearchOption.AllDirectories).Take(50).Select(f => (f, "Project rule")));
        }
        catch { }
        foreach (var l in loaded)
            if (!candidates.Any(c => SamePath(c.Path, l.Path))) candidates.Add((l.Path, "Loaded by Claude Code"));

        var rootClaude = Path.Combine(p.Path, "CLAUDE.md");
        var importsAgents = SafeRead(rootClaude)?.Contains("@AGENTS.md", StringComparison.OrdinalIgnoreCase) == true;
        var sessionStarted = run is { Live: true, IdentityVerified: true };
        var files = new List<InstructionStatus>();
        foreach (var (path, scope) in candidates)
        {
            var exists = File.Exists(path);
            var isAgents = System.IO.Path.GetFileName(path).Equals("AGENTS.md", StringComparison.OrdinalIgnoreCase);
            var hit = loaded.FirstOrDefault(l => SamePath(l.Path, path));
            if (hit.Path is not null)
            {
                files.Add(new(path, scope, "confirmed loaded", $"Claude Code reported loading it ({hit.Reason})."));
                continue;
            }
            if (!exists) continue;
            if (excludes.Any(rx => rx.IsMatch(path.Replace('\\', '/'))))
            {
                files.Add(new(path, scope, "excluded", "Listed in claudeMdExcludes in your Claude Code settings, so Claude Code skips it."));
                continue;
            }
            if (isAgents && !agentsNative && !importsAgents)
            {
                files.Add(new(path, scope, "not loaded", "This Claude Code version does not read AGENTS.md by itself, and CLAUDE.md does not import it with @AGENTS.md."));
                continue;
            }
            if (run is null || !run.Live)
            {
                files.Add(new(path, scope, "detected", "Found on disk. Its load is confirmed only after the session starts."));
                continue;
            }
            if (!sessionStarted)
            {
                files.Add(new(path, scope, "pending", "Found on disk. Waiting for Claude Code to start the conversation."));
                continue;
            }
            if (!eventSupported || !run.HooksObserved || (isAgents && !agentsEvent))
            {
                files.Add(new(path, scope, "unknown", isAgents && !agentsEvent
                    ? "This Claude Code version does not report AGENTS.md loads, so the app cannot confirm it."
                    : "Claude Code has not sent load reports in this session, so the app cannot confirm it."));
                continue;
            }
            files.Add(new(path, scope, scope == "Project rule" ? "pending" : "unknown", scope == "Project rule"
                ? "Rules with a path filter load only when Claude Code works on matching files."
                : "Claude Code did not report loading it in this session. It may have been skipped."));
        }

        var limits = new List<string>
        {
            "Claude Code decides what to load and in which order. Agents To Tabs only reads these files and never adds or changes instructions.",
            "Files in subfolders load only when Claude Code works in that folder.",
        };
        if (!agentsEvent) limits.Add("This Claude Code version does not report AGENTS.md loads.");
        if (!agentsNative) limits.Add("This Claude Code version reads AGENTS.md only when CLAUDE.md imports it with @AGENTS.md.");
        if (run is { Live: true } && !run.HooksObserved) limits.Add("No hook reports arrived yet in this session.");
        return new(files, limits);
    }

    private static bool SamePath(string a, string b)
    {
        try { return string.Equals(System.IO.Path.GetFullPath(a).TrimEnd('\\', '/'), System.IO.Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase); }
        catch { return string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }
    }

    private static string? SafeRead(string path)
    {
        try { return File.Exists(path) && new FileInfo(path).Length < 1_000_000 ? File.ReadAllText(path) : null; }
        catch { return null; }
    }

    internal static List<Regex> ReadExcludes(string projectRoot, string profileDir)
    {
        var result = new List<Regex>();
        foreach (var f in new[] { Path.Combine(profileDir, "settings.json"), Path.Combine(projectRoot, ".claude", "settings.json"), Path.Combine(projectRoot, ".claude", "settings.local.json") })
        {
            try
            {
                if (SafeRead(f) is not { } text) continue;
                using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (!doc.RootElement.TryGetProperty("claudeMdExcludes", out var arr) || arr.ValueKind != JsonValueKind.Array) continue;
                foreach (var e in arr.EnumerateArray())
                    if (e.ValueKind == JsonValueKind.String && e.GetString() is { Length: > 0 } g)
                        result.Add(GlobRegex(g));
            }
            catch { }
        }
        return result;
    }

    internal static Regex GlobRegex(string glob)
    {
        var g = glob.Replace('\\', '/');
        var rx = Regex.Escape(g).Replace(@"\*\*/", "(.*/)?").Replace(@"\*\*", ".*").Replace(@"\*", "[^/]*").Replace(@"\?", "[^/]");
        return new Regex((g.StartsWith('/') || Regex.IsMatch(g, "^[A-Za-z]:") ? "^" : "(^|/)") + rx + "$", RegexOptions.IgnoreCase);
    }
}
