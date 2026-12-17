using System.Diagnostics;
using System.IO;
using System.Net.Http;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Coordinator;

namespace AgentsToTabs.App;

public static class UpdateProbe
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };
    private static int _busy;
    private static string? _busyName;

    static UpdateProbe() => Http.DefaultRequestHeaders.UserAgent.ParseAdd("AgentsToTabs");

    public static async Task<List<UpdateItem>> RunAsync(Coordinator c)
    {
        for (var i = 0; i < 120 && c.ClaudeReadinessFor().State == "checking"; i++) await Task.Delay(250);
        var installed = await Task.Run(() => new InstalledVersions(
            Version("node", "--version"), Version("cmd.exe", "/c npm --version"), c.Claude?.Version, c.Claude?.IsNpm ?? false));
        return await c.CheckUpdatesAsync(installed, async url =>
        {
            using var r = await Http.GetAsync(url);
            return r.IsSuccessStatusCode ? await r.Content.ReadAsStringAsync() : null;
        });
    }

    public static string? Version(string exe, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(8000)) { try { p.Kill(true); } catch { } return null; }
            return p.ExitCode == 0 && output.Wait(1000) && output.Result.Trim() is { Length: > 0 } value ? value : null;
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or AggregateException) { return null; }
    }

    public static OpResult Install(Coordinator c, string component)
    {
        var item = c.Updates.FirstOrDefault(u => string.Equals(u.Component, component, StringComparison.OrdinalIgnoreCase));
        if (item is null) return OpResult.Fail("This update is no longer offered. Check again in Settings › Components.");
        return Start(c, item.Component, item.Name, item.Command, $"Updating {item.Name} in a separate window. The app checks the result when it finishes.");
    }

    public static OpResult InstallClaude(Coordinator c) =>
        Start(c, "claude", "Claude Code", ClaudeRepair.NpmInstallCommand, "Installing Claude Code in a separate window. The app checks the result when it finishes.");

    public static async Task<OpResult> RepairClaude(Coordinator c)
    {
        if (c.ClaudeBroken is null) { await Task.Run(c.DetectClaude); if (c.ClaudeBroken is null) return OpResult.Success(message: c.Claude is null ? "Claude Code was not found. Install it first." : "Claude Code is working. Nothing to repair."); }
        if (Volatile.Read(ref _busy) != 0) return OpResult.Fail($"Wait for the {_busyName} update to finish first.");
        var broken = c.ClaudeBroken!;
        if (broken.IsNpm && await ClaudeRepair.RunPostinstallAsync(broken.Path) is null)
        {
            await Task.Run(c.DetectClaude);
            if (c.ClaudeBroken is null && c.Claude is not null) return OpResult.Success(message: $"Claude Code {c.Claude.Version} is repaired and ready.");
        }
        return InstallClaude(c);
    }

    private static OpResult Start(Coordinator c, string component, string name, string command, string message)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return OpResult.Fail($"Wait for the {_busyName} update to finish first.");
        _busyName = name;
        Process? p;
        try
        {
            p = Process.Start(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/d", "/s", "/c", ClaudeRepair.WindowCommand(command) }, UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Volatile.Write(ref _busy, 0);
            return OpResult.Fail("The update could not start: " + ex.Message);
        }
        if (p is null) { Volatile.Write(ref _busy, 0); return OpResult.Fail("The update could not start."); }
        c.SetUpdating(component);
        _ = Task.Run(() => FinishAsync(c, p, name));
        return OpResult.Success(message: message);
    }

    private static async Task FinishAsync(Coordinator c, Process p, string name)
    {
        try
        {
            int code;
            using (p) { await p.WaitForExitAsync(); code = p.ExitCode; }
            await Task.Run(c.DetectClaude);
            var repaired = false;
            if (c.ClaudeBroken is { IsNpm: true } broken && await ClaudeRepair.RunPostinstallAsync(broken.Path) is null)
            {
                await Task.Run(c.DetectClaude);
                repaired = c.ClaudeBroken is null;
            }
            try { await RunAsync(c); } catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException) { }
            if (c.ClaudeBroken is not null)
                c.ReportUpdate(name, false, "Claude Code cannot start after this update. Open Settings › Components and choose Repair Claude Code.");
            else if (code != 0)
                c.ReportUpdate(name, false, "The update window reported an error. Nothing else was changed. Try again, or read the messages in that window.");
            else
                c.ReportUpdate(name, true, (repaired ? "The missing install step was finished by the app. " : "") + "Sessions you start from now on use the new version.");
        }
        finally
        {
            c.SetUpdating(null);
            Volatile.Write(ref _busy, 0);
        }
    }
}
