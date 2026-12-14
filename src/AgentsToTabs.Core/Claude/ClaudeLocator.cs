using System.Diagnostics;
using System.Text.RegularExpressions;

namespace AgentsToTabs.Core.Claude;

public sealed record ClaudeInstall(string Path, string Source, string? Version, bool IsNpm, string? Problem);

public sealed record Capability(string Name, bool Available, string Evidence);

/// <summary>
/// Detects the official npm installation of Claude Code (never substitutes another distribution) and records a
/// capability matrix from the installed version. Running --version spends no usage and reads no credentials.
/// </summary>
public static partial class ClaudeLocator
{
    public static List<ClaudeInstall> FindAll(string? configured = null)
    {
        var found = new List<ClaudeInstall>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? p, string source, bool npm)
        {
            if (string.IsNullOrEmpty(p) || !File.Exists(p) || !seen.Add(Path.GetFullPath(p))) return;
            found.Add(new(Path.GetFullPath(p), source, null, npm, null));
        }

        Add(configured, "Chosen in settings", configured?.Contains(@"node_modules\@anthropic-ai", StringComparison.OrdinalIgnoreCase) == true);
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var npmPrefixes = new List<string> { Path.Combine(appData, "npm") };
        var prefix = Environment.GetEnvironmentVariable("NPM_CONFIG_PREFIX");
        if (!string.IsNullOrEmpty(prefix)) npmPrefixes.Insert(0, prefix);
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
            if (File.Exists(Path.Combine(dir, "claude.cmd"))) npmPrefixes.Add(dir);
        foreach (var pre in npmPrefixes.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            Add(Path.Combine(pre, "node_modules", "@anthropic-ai", "claude-code", "bin", "claude.exe"), "npm global (" + pre + ")", true);
            var shim = Path.Combine(pre, "claude.cmd");
            if (File.Exists(shim) && ResolveShim(shim) is { } target) Add(target, "npm shim " + shim, true);
        }
        var native = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "bin", "claude.exe");
        Add(native, "Native installer (not the npm distribution)", false);
        return found;
    }

    [GeneratedRegex(@"""%dp0%\\(?<rel>[^""]+\.exe)""", RegexOptions.IgnoreCase)]
    private static partial Regex ShimExe();

    public static string? ResolveShim(string shimPath)
    {
        try
        {
            var m = ShimExe().Match(File.ReadAllText(shimPath));
            return m.Success ? Path.GetFullPath(Path.Combine(Path.GetDirectoryName(shimPath)!, m.Groups["rel"].Value)) : null;
        }
        catch { return null; }
    }

    public static ClaudeInstall Probe(ClaudeInstall install)
    {
        try
        {
            var psi = new ProcessStartInfo(install.Path, "--version")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            };
            using var p = Process.Start(psi)!;
            var output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(15000)) { try { p.Kill(true); } catch { } return install with { Problem = "Version check timed out" }; }
            var v = Regex.Match(output, @"\d+\.\d+\.\d+").Value;
            return install with { Version = v.Length > 0 ? v : null, Problem = v.Length > 0 ? null : "Unrecognized version output" };
        }
        catch (Exception e)
        {
            return install with { Problem = e.Message };
        }
    }

    public static ClaudeInstall? Best(string? configured = null)
    {
        var all = FindAll(configured).Select(Probe).ToList();
        return all.FirstOrDefault(i => i.Problem is null && i.Source == "Chosen in settings")
               ?? all.FirstOrDefault(i => i.Problem is null && i.IsNpm)
               ?? all.FirstOrDefault(i => i.Problem is null);
    }

    public static int Compare(string? version, string min)
    {
        if (version is null) return -1;
        var a = version.Split('.').Select(int.Parse).ToArray();
        var b = min.Split('.').Select(int.Parse).ToArray();
        for (var i = 0; i < 3; i++) if (a[i] != b[i]) return a[i].CompareTo(b[i]);
        return 0;
    }

    public static List<Capability> Capabilities(string? version) =>
    [
        new("Session binding (--session-id / --resume)", Compare(version, "1.0.0") >= 0, "CLI reference"),
        new("Session-scoped settings (--settings)", Compare(version, "1.0.0") >= 0, "CLI reference"),
        new("Hooks: PreToolUse / PostToolUse / UserPromptSubmit / Stop / Notification", Compare(version, "1.0.0") >= 0, "Hooks reference"),
        new("Hooks: fail-closed onFailure", Compare(version, "2.1.295") >= 0, "Hooks reference: v2.1.295+"),
        new("Hooks: exec form (no shell)", Compare(version, "2.1.0") >= 0, "Hooks reference"),
        new("AGENTS.md loaded directly", Compare(version, "2.1.277") >= 0, "Memory docs: 2.1.277+"),
        new("InstructionsLoaded event for AGENTS.md", Compare(version, "2.1.346") >= 0, "Hooks docs: 2.1.346+"),
        new("Status line rate_limits (subscription)", Compare(version, "2.1.0") >= 0, "Status line docs · only after first API response"),
        new("Status line refreshInterval", Compare(version, "2.1.0") >= 0, "Status line docs"),
        new("Interrupt event", Compare(version, "2.1.0") >= 0, "Hooks reference"),
    ];
}
