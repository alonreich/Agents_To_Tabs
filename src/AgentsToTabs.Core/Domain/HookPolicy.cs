using System.Text.Json;
using System.Text.RegularExpressions;
using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Core.Domain;

public enum Verdict { NoDecision, Allow, Deny, Ask }

public sealed record PolicyResult(Verdict Verdict, string? Reason = null, string? Alternative = null, string? MissingAccess = null,
    bool IsGit = false, IReadOnlyList<string>? WritePaths = null)
{
    public string AgentMessage(string action) =>
        $"Blocked by Agents To Tabs (Project Mode): {action}. Missing access: {MissingAccess ?? Reason}. " +
        (Alternative is null ? "" : $"Permitted alternative: {Alternative}. ") +
        "Tell the user in at most two short lines what failed and the simplest fix or workaround, then continue independent work.";
}

public sealed class PolicyContext
{
    public required PermissionMode Mode { get; init; }
    public required string ProjectRoot { get; init; }
    public IReadOnlyList<Grant> Grants { get; init; } = [];
    public string? Cwd { get; init; }
    public IReadOnlyList<string> RuntimeReadRoots { get; init; } = [];
    public IReadOnlyList<string> RuntimeWriteRoots { get; init; } = [];
    public IReadOnlyList<string> TrustedDownloadHosts { get; init; } = DefaultDownloadHosts;
    public IReadOnlyDictionary<string, string> GitRemotes { get; init; } = new Dictionary<string, string>();

    public static readonly string[] DefaultDownloadHosts =
    [
        "registry.npmjs.org", "registry.yarnpkg.com", "pypi.org", "files.pythonhosted.org", "api.nuget.org",
        "globalcdn.nuget.org", "crates.io", "static.crates.io", "proxy.golang.org", "rubygems.org",
    ];

    public PolicyContext WithGrant(Grant extra) => new()
    {
        Mode = Mode, ProjectRoot = ProjectRoot, Grants = [.. Grants, extra], Cwd = Cwd, RuntimeReadRoots = RuntimeReadRoots,
        RuntimeWriteRoots = RuntimeWriteRoots, TrustedDownloadHosts = TrustedDownloadHosts, GitRemotes = GitRemotes,
    };

    public IEnumerable<string> ReadRoots() =>
        new[] { ProjectRoot }.Concat(Grants.Where(g => g.Kind == "folder").Select(g => g.Target)).Concat(RuntimeReadRoots).Concat(RuntimeWriteRoots);

    public IEnumerable<string> WriteRoots() =>
        new[] { ProjectRoot }.Concat(Grants.Where(g => g.Kind == "folder" && g.Write).Select(g => g.Target)).Concat(RuntimeWriteRoots);
}

public static partial class HookPolicy
{
    private static readonly HashSet<string> ReadTools = new(StringComparer.OrdinalIgnoreCase) { "Read", "Glob", "Grep", "LS", "NotebookRead" };
    private static readonly HashSet<string> WriteTools = new(StringComparer.OrdinalIgnoreCase) { "Write", "Edit", "MultiEdit", "NotebookEdit" };
    private static readonly HashSet<string> ShellTools = new(StringComparer.OrdinalIgnoreCase) { "Bash", "PowerShell" };
    private static readonly HashSet<string> InertTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "TodoWrite", "Task", "Agent", "ExitPlanMode", "EnterPlanMode", "AskUserQuestion", "TaskCreate", "TaskUpdate", "TaskGet", "TaskList",
        "TaskOutput", "TaskStop", "BashOutput", "KillShell", "KillBash", "SlashCommand", "Skill", "ToolSearch", "SendUserMessage",
        "WebSearch", "Monitor", "ScheduleWakeup", "CronCreate", "CronList", "CronDelete", "SendMessage", "ListAgents", "LSP",
    };

    public static PolicyResult Decide(string toolName, JsonElement input, PolicyContext ctx)
    {
        if (ctx.Mode == PermissionMode.Turbo) return new(Verdict.NoDecision);

        if (InertTools.Contains(toolName)) return new(Verdict.Allow);

        if (ReadTools.Contains(toolName))
        {
            var p = FirstString(input, "file_path", "path", "notebook_path") ?? ctx.Cwd ?? ctx.ProjectRoot;
            var v = PathPolicy.Check(p, ctx.ReadRoots().ToList(), ctx.Cwd ?? ctx.ProjectRoot);
            return v.Inside
                ? new(Verdict.Allow)
                : Refuse(ctx, $"Reading {Short(v.Canonical ?? p)}", v.Reason, "read-only access to that folder", "use files inside the project");
        }

        if (WriteTools.Contains(toolName))
        {
            var p = FirstString(input, "file_path", "notebook_path");
            if (p is null) return Refuse(ctx, "Writing a file", "No target path", "a file path inside the project", null);
            var v = PathPolicy.Check(p, ctx.WriteRoots().ToList(), ctx.Cwd ?? ctx.ProjectRoot);
            if (!v.Inside)
                return Refuse(ctx, $"Writing {Short(v.Canonical ?? p)}", v.Reason, "write access to that folder", "write inside the project folder");
            return ctx.Mode == PermissionMode.Restricted
                ? new(Verdict.NoDecision, WritePaths: [v.Canonical!])
                : new(Verdict.Allow, WritePaths: [v.Canonical!]);
        }

        if (ShellTools.Contains(toolName))
        {
            var cmd = FirstString(input, "command") ?? "";
            return DecideShell(cmd, ctx, toolName == "PowerShell");
        }

        if (toolName.Equals("WebFetch", StringComparison.OrdinalIgnoreCase))
        {
            var url = FirstString(input, "url") ?? "";
            var host = Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.Host : "";
            if (IsTrustedHost(host, ctx, "download")) return new(Verdict.Allow);
            return Refuse(ctx, $"Fetching {host}", "Destination not approved", $"a Download grant for {host}", "ask the owner to allow this site in the tab's More › Folder & website access");
        }

        if (toolName.StartsWith("mcp__", StringComparison.OrdinalIgnoreCase))
        {
            var server = toolName.Split("__").ElementAtOrDefault(1) ?? "";
            if (ctx.Grants.Any(g => g.Kind == "command" && g.Target.Equals("mcp:" + server, StringComparison.OrdinalIgnoreCase)))
                return new(Verdict.Allow);
            return Refuse(ctx, $"Tool server {server}", "Tool servers cannot be contained", $"a trusted grant for mcp:{server}", null);
        }

        return Refuse(ctx, $"Tool {toolName}", "Unrecognized tool cannot be verified", "a trusted grant for this tool", null);
    }

    private static PolicyResult Refuse(PolicyContext ctx, string action, string? reason, string missing, string? alt) =>
        ctx.Mode == PermissionMode.Restricted
            ? new(Verdict.NoDecision, reason)
            : new(Verdict.Deny, $"{action}: {reason}", alt, missing);

    [GeneratedRegex(@"(?:""([^""]*)""|'([^']*)'|(\S+))")] private static partial Regex Token();
    [GeneratedRegex(@"\s*(?:&&|\|\||;|\||\r?\n)\s*")] private static partial Regex SegmentSplit();
    [GeneratedRegex(@"https?://([^/\s""']+)", RegexOptions.IgnoreCase)] private static partial Regex UrlHost();

    private static readonly string[] ElevationMarkers = ["runas", "sudo", "-verb runas", "start-process -verb", "gsudo"];
    private static readonly string[] SystemMutators = ["reg ", "reg.exe", "setx", "set-itemproperty", "new-itemproperty", "remove-itemproperty", "bcdedit", "diskpart", "format ", "netsh", "sc.exe", "schtasks", "icacls", "takeown", "set-executionpolicy", "set-mppreference", "new-netfirewallrule"];
    private static readonly string[] NetworkCommands = ["curl", "wget", "invoke-webrequest", "iwr", "invoke-restmethod", "irm", "scp", "sftp", "ftp", "ssh", "nc", "ncat", "telnet"];
    private static readonly string[] PackageDownloaders = ["npm install", "npm i ", "npm ci", "yarn add", "yarn install", "pnpm install", "pnpm add", "pip install", "pip3 install", "dotnet restore", "dotnet add", "nuget install", "cargo build", "cargo fetch", "go get", "go mod download", "gem install", "uv pip install", "uv sync", "dotnet build", "dotnet test"];

    public static PolicyResult DecideShell(string command, PolicyContext ctx, bool powershell)
    {
        var lower = command.ToLowerInvariant();
        if (ElevationMarkers.Any(lower.Contains))
            return Refuse(ctx, "Elevated command", "Elevation is never requested by the workspace", "administrator rights", "run it yourself in an elevated terminal if intended");
        if (SystemMutators.Any(m => Regex.IsMatch(lower, $@"(^|[\s;&|(]){Regex.Escape(m.Trim())}\b")))
            return Refuse(ctx, "System configuration change", "Machine settings are outside the project", "system configuration rights", null);

        var segments = SegmentSplit().Split(command).Where(s => s.Length > 0).ToList();
        var allGit = segments.Count > 0 && segments.All(s => s.TrimStart().StartsWith("git ", StringComparison.OrdinalIgnoreCase) || s.Trim().Equals("git", StringComparison.OrdinalIgnoreCase));

        var readRoots = ctx.ReadRoots().ToList();
        var writeRoots = ctx.WriteRoots().ToList();
        var writes = new List<string>();
        foreach (Match m in Token().Matches(command))
        {
            var tok = m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value;
            tok = tok.TrimStart('>', '<', '(', '=').TrimEnd(')', ';', ',');
            if (!LooksLikeAbsolutePath(tok)) continue;
            if (IsRuntimeExecutable(tok)) continue;
            var v = PathPolicy.Check(tok, readRoots, ctx.Cwd ?? ctx.ProjectRoot);
            if (!v.Inside)
                return Refuse(ctx, $"Command touching {Short(v.Canonical ?? tok)}", v.Reason, "access to that folder", "use a path inside the project");
        }
        foreach (Match m in Regex.Matches(command, @">{1,2}\s*(""[^""]+""|'[^']+'|[^\s;&|]+)"))
        {
            var target = m.Groups[1].Value.Trim('"', '\'');
            if (target is "/dev/null" or "nul" or "NUL" or "$null" || target.StartsWith('&')) continue;
            var v = PathPolicy.Check(target, writeRoots, ctx.Cwd ?? ctx.ProjectRoot);
            if (!v.Inside)
                return Refuse(ctx, $"Writing {Short(v.Canonical ?? target)}", v.Reason, "write access to that folder", "write inside the project folder");
            writes.Add(v.Canonical!);
        }
        if (Regex.IsMatch(lower, @"(^|[\s;&|])cd\s+(\.\.(\\|/|\s|$)|[a-z]:\\|/)"))
        {
            var target = Regex.Match(command, @"cd\s+(""[^""]+""|\S+)", RegexOptions.IgnoreCase).Groups[1].Value.Trim('"');
            var v = PathPolicy.Check(target, readRoots, ctx.Cwd ?? ctx.ProjectRoot);
            if (!v.Inside) return Refuse(ctx, $"Changing directory to {Short(v.Canonical ?? target)}", v.Reason, "access to that folder", "stay inside the project");
        }

        if (allGit)
        {
            foreach (var seg in segments)
                if (CheckGit(seg, ctx) is { } refusal) return refusal with { IsGit = true };
            return new(ctx.Mode == PermissionMode.Restricted ? Verdict.NoDecision : Verdict.Allow, IsGit: true, WritePaths: writes);
        }

        var sending = Regex.IsMatch(lower, @"(-x\s*(post|put|patch)|--data|-d\s|--upload|-t\s|-f\s|--form|-method\s+(post|put|patch)|-infile|--post-file|--post-data|\bscp\b|\bsftp\b)");
        var follows = Regex.IsMatch(lower, @"(\s-l\b|--location|-maximumredirection)");
        foreach (Match m in UrlHost().Matches(command))
        {
            var host = m.Groups[1].Value.Split(':')[0];
            if (sending && follows)
                return Refuse(ctx, $"Sending to {host} with redirects", "A redirect could send the data to another site, which cannot be verified", "remove the redirect option", null);
            if (!IsTrustedHost(host, ctx, sending ? "send" : "download"))
                return Refuse(ctx, $"{(sending ? "Sending data to" : "Downloading from")} {host}", sending ? "Sending to this site is not approved" : "Destination not approved",
                    sending ? $"a \"May send / upload\" grant for {host}" : $"a Download grant for {host}", "ask the owner to allow this site in the tab's More › Folder & website access");
        }
        var first = segments.Select(s => s.TrimStart().Split(' ')[0].ToLowerInvariant()).ToList();
        if (first.Any(f => NetworkCommands.Contains(Path.GetFileNameWithoutExtension(f))) && UrlHost().Matches(command).Count == 0)
            return Refuse(ctx, "Network command without a verifiable destination", "Unverifiable destination", "an approved destination", null);
        if (PackageDownloaders.Any(lower.Contains) && !ctx.TrustedDownloadHosts.Any())
            return Refuse(ctx, "Package download", "Package registries not approved", "Download grant for the package registry", null);

        return new(ctx.Mode == PermissionMode.Restricted ? Verdict.NoDecision : Verdict.Allow, WritePaths: writes);
    }

    private static bool Sends(Grant g) => g.Direction is "send" or "upload";

    private static bool IsTrustedHost(string host, PolicyContext ctx, string direction) =>
        host.Length > 0 && (
            direction == "download" && ctx.TrustedDownloadHosts.Any(h => host.Equals(h, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + h, StringComparison.OrdinalIgnoreCase))
            || ctx.Grants.Any(g => g.Kind == "network" && (direction == "download" || Sends(g)) && !g.Target.Contains('/') &&
                (host.Equals(g.Target, StringComparison.OrdinalIgnoreCase) || host.EndsWith("." + g.Target, StringComparison.OrdinalIgnoreCase))));

    private static bool IsTrustedRemote(string canonical, PolicyContext ctx, string direction) =>
        IsTrustedHost(GitRemotes.Host(canonical), ctx, direction)
        || ctx.Grants.Any(g => g.Kind == "network" && (direction == "download" || Sends(g)) && g.Target.Contains('/')
            && GitRemotes.Canonical("https://" + g.Target.Trim().TrimEnd('/')) == canonical);

    private static readonly HashSet<string> GitDownload = new(StringComparer.OrdinalIgnoreCase) { "fetch", "pull", "clone", "ls-remote" };

    private static PolicyResult? CheckGit(string segment, PolicyContext ctx)
    {
        var words = Token().Matches(segment).Select(m => m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Success ? m.Groups[2].Value : m.Groups[3].Value).Skip(1).ToList();
        var i = 0;
        while (i < words.Count && words[i].StartsWith('-'))
            i += words[i] is "-C" or "-c" or "--git-dir" or "--work-tree" ? 2 : 1;
        if (i >= words.Count) return null;
        var sub = words[i].ToLowerInvariant();
        var args = words.Skip(i + 1).ToList();
        if (sub == "remote" && args.FirstOrDefault(a => !a.StartsWith('-')) is { } op && op is "add" or "set-url" or "rename" or "remove" or "rm")
            return Refuse(ctx, "Changing a Git remote", "Git destinations are approved per remote", "the owner's approval for the new remote", "ask the owner to change the remote");
        if (sub == "submodule" && args.Any(a => a is "update" or "add" or "sync")) sub = "fetch";
        if (sub != "push" && !GitDownload.Contains(sub)) return null;
        var direction = sub == "push" ? "send" : "download";
        var positional = args.Where(a => !a.StartsWith('-')).ToList();
        string? canonical = null;
        var explicitUrl = positional.FirstOrDefault(a => a.Contains("://") || Regex.IsMatch(a, @"^[^@\s]+@[^:\s]+:"));
        if (explicitUrl is not null) canonical = GitRemotes.Canonical(explicitUrl);
        else if (positional.FirstOrDefault() is { } name && ctx.GitRemotes.TryGetValue(name, out var named)) canonical = named;
        else if (positional.Count == 0 || sub == "clone") canonical = ctx.GitRemotes.TryGetValue("origin", out var o) ? o : ctx.GitRemotes.Count == 1 ? ctx.GitRemotes.Values.First() : null;
        else if (ctx.GitRemotes.TryGetValue("origin", out var fallback)) canonical = fallback;
        if (canonical is null)
            return Refuse(ctx, $"git {sub}", "The Git destination could not be identified", "a configured remote or an approved address", null);
        var configured = explicitUrl is null && ctx.GitRemotes.Values.Contains(canonical);
        if (direction == "download" && (configured || IsTrustedRemote(canonical, ctx, "download"))) return null;
        if (direction == "send" && IsTrustedRemote(canonical, ctx, "send")) return null;
        return Refuse(ctx, direction == "send" ? $"git push to {canonical}" : $"git {sub} from {canonical}",
            direction == "send" ? "Sending to this repository is not approved" : "This repository is not one of the project's remotes",
            direction == "send" ? $"a \"May send / upload\" grant for {canonical}" : $"a Download grant for {GitRemotes.Host(canonical)}",
            direction == "send" ? "ask the owner to allow sending to this repository in More › Folder & website access" : null);
    }

    private static bool LooksLikeAbsolutePath(string t) =>
        t.Length >= 3 && (char.IsLetter(t[0]) && t[1] == ':' && (t[2] == '\\' || t[2] == '/'))
        || t.StartsWith(@"\\") || t.StartsWith("~/") || t.StartsWith(@"~\")
        || (t.Length >= 3 && t[0] == '/' && char.IsLetter(t[1]) && t[2] == '/')
        || t.StartsWith("../") || t.StartsWith(@"..\") || t == "..";

    private static bool IsRuntimeExecutable(string t)
    {
        var l = t.Replace('/', '\\').ToLowerInvariant();
        return l.StartsWith(@"c:\program files") || l.StartsWith(@"c:\windows\system32\") && l.EndsWith(".exe")
            || l == "/dev/null";
    }

    private static string? FirstString(JsonElement e, params string[] names)
    {
        if (e.ValueKind != JsonValueKind.Object) return null;
        foreach (var n in names)
            if (e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: > 0 } s)
                return s;
        return null;
    }

    private static string Short(string p) => p.Length <= 60 ? p : "…" + p[^58..];
}
