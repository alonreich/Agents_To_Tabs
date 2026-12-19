using System.Diagnostics;
using System.Text.RegularExpressions;
using AgentsToTabs.Core.Claude;

namespace AgentsToTabs.Core.Providers;

public sealed record CodexInstall(string Path, string Source, string? Version, string? Problem);

public static class CodexLocator
{
    public const string TestedFrom = "0.174.0";
    public const string TestedBefore = "0.175.0";

    public static List<CodexInstall> FindAll(string? configured = null)
    {
        var found = new List<CodexInstall>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? p, string source)
        {
            if (string.IsNullOrEmpty(p) || !File.Exists(p)) return;
            var full = System.IO.Path.GetFullPath(p);
            if (full.Contains(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) || !seen.Add(full)) return;
            found.Add(new(full, source, null, null));
        }

        Add(configured, "Chosen in settings");
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        Add(System.IO.Path.Combine(local, "Programs", "OpenAI", "Codex", "bin", "codex.exe"), "Codex installer");
        var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        var prefixes = new List<string> { System.IO.Path.Combine(appData, "npm") };
        if (Environment.GetEnvironmentVariable("NPM_CONFIG_PREFIX") is { Length: > 0 } prefix) prefixes.Insert(0, prefix);
        foreach (var pre in prefixes.Distinct(StringComparer.OrdinalIgnoreCase))
            Add(System.IO.Path.Combine(pre, "node_modules", "@openai", "codex", "vendor", "x86_64-pc-windows-msvc", "codex", "codex.exe"), "npm global (" + pre + ")");
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            try { Add(System.IO.Path.Combine(dir.Trim(), "codex.exe"), "PATH (" + dir.Trim() + ")"); }
            catch (ArgumentException) { }
        }
        return found;
    }

    public static string? ParseVersion(string output)
    {
        var m = Regex.Match(output, @"\b(\d+\.\d+\.\d+)\b");
        return m.Success ? m.Groups[1].Value : null;
    }

    public static CodexInstall Probe(CodexInstall install)
    {
        if (!ClaudeLocator.IsRunnable(install.Path)) return install with { Problem = "Not a Windows program" };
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
            var v = ParseVersion(stdout.Result);
            return install with { Version = v, Problem = v is null ? "Unrecognized version output" : null };
        }
        catch (Exception e)
        {
            return install with { Problem = e.Message };
        }
    }

    public static CodexInstall? Pick(List<CodexInstall> all) =>
        all.FirstOrDefault(i => i.Problem is null && i.Source == "Chosen in settings") ?? all.FirstOrDefault(i => i.Problem is null);

    public static CodexInstall? Best(string? configured = null) => Pick(FindAll(configured).Select(Probe).ToList());

    public static string Support(string? version) =>
        version is null ? "unknown"
        : ClaudeLocator.Compare(version, TestedFrom) < 0 ? "too-old"
        : ClaudeLocator.Compare(version, TestedBefore) >= 0 ? "too-new"
        : "tested";
}
