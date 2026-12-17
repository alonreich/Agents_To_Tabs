using System.Diagnostics;
using System.Text.RegularExpressions;

namespace AgentsToTabs.Core.Claude;

public sealed record ClaudeInstall(string Path, string Source, string? Version, bool IsNpm, string? Problem);

public sealed record Capability(string Name, bool Available, string Evidence);

public static partial class ClaudeLocator
{
    public const string PlaceholderProblem = "Its last update did not finish: claude.exe is only a placeholder";

    public static bool IsRunnable(string path)
    {
        try
        {
            using var f = File.OpenRead(path);
            if (f.Length < 4096) return false;
            return f.ReadByte() == 'M' && f.ReadByte() == 'Z';
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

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
        if (!IsRunnable(install.Path)) return install with { Problem = PlaceholderProblem };
        try
        {
            var psi = new ProcessStartInfo(install.Path, "--version")
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            };
            using var p = Process.Start(psi)!;
            var stdout = p.StandardOutput.ReadToEndAsync();
            var stderr = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(15000)) { try { p.Kill(true); } catch { } return install with { Problem = "Version check timed out" }; }
            if (!Task.WaitAll([stdout, stderr], 1000)) return install with { Problem = "Version check timed out" };
            var v = Regex.Match(stdout.Result, @"\d+\.\d+\.\d+").Value;
            return install with { Version = v.Length > 0 ? v : null, Problem = v.Length > 0 ? null : "Unrecognized version output" };
        }
        catch (Exception e)
        {
            return install with { Problem = e.Message };
        }
    }

    public static ClaudeInstall? Best(string? configured = null) => Pick(FindAll(configured).Select(Probe).ToList());

    public static ClaudeInstall? Broken(IEnumerable<ClaudeInstall> all) => all.FirstOrDefault(i => i.Problem == PlaceholderProblem && i.IsNpm) ?? all.FirstOrDefault(i => i.Problem == PlaceholderProblem);

    public static ClaudeInstall? Pick(List<ClaudeInstall> all)
    {
        return all.FirstOrDefault(i => i.Problem is null && i.Source == "Chosen in settings")
               ?? all.FirstOrDefault(i => i.Problem is null && i.IsNpm)
               ?? all.FirstOrDefault(i => i.Problem is null);
    }

    public static int Compare(string? version, string min)
    {
        static int[]? Parse(string? v)
        {
            var parts = (v ?? "").Split('.');
            if (parts.Length < 3) return null;
            var r = new int[3];
            for (var i = 0; i < 3; i++) if (!int.TryParse(parts[i], out r[i])) return null;
            return r;
        }
        var a = Parse(version);
        var b = Parse(min);
        if (a is null || b is null) return -1;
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
