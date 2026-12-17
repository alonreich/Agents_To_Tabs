using System.Diagnostics;
using System.IO;
using System.Net.Http;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Coordinator;

namespace AgentsToTabs.App;

public static class UpdateProbe
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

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
        try
        {
            Process.Start(new ProcessStartInfo("cmd.exe") { ArgumentList = { "/k", item.Command + " && echo. && echo Done. Restart Agents To Tabs to use the new version." }, UseShellExecute = true });
            c.DismissUpdate(component);
            return OpResult.Success(message: $"Updating {item.Name} in a separate window. Restart the app when it finishes.");
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException) { return OpResult.Fail("The update could not start: " + ex.Message); }
    }
}
