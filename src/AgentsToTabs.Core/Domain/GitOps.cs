using System.Diagnostics;

namespace AgentsToTabs.Core.Domain;

public sealed record GitResult(int Code, string Out, string Err)
{
    public bool Ok => Code == 0;
    public string Problem => (Err.Trim().Length > 0 ? Err : Out).Trim() is { Length: > 0 } t ? t.Split('\n')[0].Trim() : $"git exited with code {Code}.";
}

public sealed record GitStatus(string Branch, List<string> Files, string? Remote, bool HasUpstream, int Ahead, bool IsWorktree);

public static class GitOps
{
    public static string Git = "git", Gh = "gh";

    public static bool IsRepo(string path) => Directory.Exists(Path.Combine(path, ".git")) || File.Exists(Path.Combine(path, ".git"));

    public static GitResult Run(string dir, IEnumerable<string> args, string tool = "")
    {
        try
        {
            var psi = new ProcessStartInfo(tool.Length > 0 ? tool : Git) { WorkingDirectory = dir, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.Environment["GIT_TERMINAL_PROMPT"] = "0";
            psi.Environment["GH_PROMPT_DISABLED"] = "1";
            psi.Environment["GCM_INTERACTIVE"] = "never";
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEndAsync();
            var e = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(120_000)) { try { p.Kill(true); } catch (InvalidOperationException) { } return new(-1, "", "The command took too long and was stopped."); }
            return new(p.ExitCode, o.Result, e.Result);
        }
        catch (Exception x) when (x is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return new(-1, "", (tool.Length > 0 ? tool : "git") + " could not start: " + x.Message);
        }
    }

    public static string? TopLevel(string dir)
    {
        if (!Directory.Exists(dir)) return null;
        var r = Run(dir, ["rev-parse", "--show-toplevel"]);
        return r.Ok && r.Out.Trim().Length > 0 ? Path.GetFullPath(r.Out.Trim()) : null;
    }

    public static (string Path, string Branch) PlanWorktree(string top, DateTimeOffset now)
    {
        var name = Path.GetFileName(top.TrimEnd('\\', '/'));
        var parent = Path.GetDirectoryName(top.TrimEnd('\\', '/')) ?? top;
        var stamp = now.ToLocalTime().ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        var path = Path.Combine(parent, name + "-sessions", stamp);
        var branch = "ata/" + stamp;
        for (var i = 2; Directory.Exists(path) || BranchExists(top, branch); i++)
        {
            path = Path.Combine(parent, name + "-sessions", $"{stamp}-{i}");
            branch = $"ata/{stamp}-{i}";
        }
        return (path, branch);
    }

    private static bool BranchExists(string top, string branch) => Run(top, ["show-ref", "--verify", "--quiet", "refs/heads/" + branch]).Ok;

    public static GitResult AddWorktree(string top, string path, string branch)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return Run(top, ["worktree", "add", "-b", branch, path, "HEAD"]);
    }

    public static GitResult RemoveWorktree(string top, string path) => Run(top, ["worktree", "remove", path]);

    public static GitStatus? Status(string dir)
    {
        var branch = Run(dir, ["rev-parse", "--abbrev-ref", "HEAD"]);
        if (!branch.Ok) return null;
        var files = Run(dir, ["status", "--porcelain=v1", "-uall"]).Out.Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.TrimEnd('\r')).Where(l => l.Length > 3).Select(l => l[..2].Trim() + " " + l[3..]).ToList();
        var remotes = Run(dir, ["remote"]).Out.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim()).ToList();
        var remote = remotes.Contains("origin") ? "origin" : remotes.FirstOrDefault();
        var up = Run(dir, ["rev-parse", "--abbrev-ref", "--symbolic-full-name", "@{u}"]);
        var ahead = up.Ok && int.TryParse(Run(dir, ["rev-list", "--count", "@{u}..HEAD"]).Out.Trim(), out var n) ? n : 0;
        return new(branch.Out.Trim(), files, remote, up.Ok, ahead, File.Exists(Path.Combine(dir, ".git")));
    }

    public static GitResult Commit(string dir, string message)
    {
        var add = Run(dir, ["add", "-A"]);
        if (!add.Ok) return add;
        return Run(dir, ["commit", "-m", message]);
    }

    public static GitResult Push(string dir, string remote, string branch) => Run(dir, ["push", "-u", remote, branch]);

    public static bool HasGh() => Run(Environment.CurrentDirectory, ["--version"], Gh).Ok;

    public static GitResult CreatePullRequest(string dir) => Run(dir, ["pr", "create", "--fill"], Gh);
}
