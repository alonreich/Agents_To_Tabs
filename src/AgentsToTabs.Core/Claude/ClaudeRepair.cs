using System.Diagnostics;

namespace AgentsToTabs.Core.Claude;

public static class ClaudeRepair
{
    public const string NpmPackage = "@anthropic-ai/claude-code";

    public static string NpmInstallCommand => $"npm install -g {NpmPackage}@latest --allow-scripts={NpmPackage}";

    public static string WindowCommand(string command) =>
        command + " || (echo. & echo The update failed. Read the messages above, then close this window. & pause & exit /b 1)";

    public static string? PackageDir(string exePath)
    {
        var bin = Path.GetDirectoryName(exePath);
        var dir = bin is null ? null : Path.GetDirectoryName(bin);
        return dir is not null && string.Equals(Path.GetFileName(bin), "bin", StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(dir, "install.cjs")) && File.Exists(Path.Combine(dir, "package.json")) ? dir : null;
    }

    public static async Task<string?> RunPostinstallAsync(string exePath, string node = "node", TimeSpan? timeout = null)
    {
        if (PackageDir(exePath) is not { } dir) return "The Claude Code package folder was not found.";
        try
        {
            using var p = Process.Start(new ProcessStartInfo(node) { ArgumentList = { "install.cjs" }, WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
            var err = p.StandardError.ReadToEndAsync();
            _ = p.StandardOutput.ReadToEndAsync();
            using var cts = new CancellationTokenSource(timeout ?? TimeSpan.FromMinutes(2));
            try { await p.WaitForExitAsync(cts.Token); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch (InvalidOperationException) { } return "The repair step took too long."; }
            if (ClaudeLocator.IsRunnable(exePath)) return null;
            var text = (await err).Trim();
            return text.Length > 0 ? text.Split('\n').Last().Trim() : "The repair step did not produce a working claude.exe.";
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return "Node.js could not run the repair step: " + e.Message; }
    }
}
