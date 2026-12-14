using System.Text.Json;
using System.Text.Json.Nodes;
using AgentsToTabs.Core.Model;

namespace AgentsToTabs.Core.Claude;

public sealed class LaunchSpec
{
    public required string Exe { get; init; }
    public required List<string> Args { get; init; }
    public required string Cwd { get; init; }
    public required Dictionary<string, string> Env { get; init; }
    public required string SettingsPath { get; init; }
    public required string Nonce { get; init; }
}

/// <summary>
/// Builds the launch of the verified, unmodified Claude Code executable: explicit working directory, argument
/// boundaries, curated environment and a session-scoped settings file (hooks + status line) kept in private app
/// storage — never in the project and never in the user's global configuration.
/// </summary>
public static class LaunchBuilder
{
    /// <summary>Inherited variables that could redirect authentication, endpoint or provider. Removed for every launch.</summary>
    public static readonly string[] SanitizedVariables =
    [
        "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL", "ANTHROPIC_MODEL", "ANTHROPIC_CUSTOM_HEADERS",
        "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX", "CLAUDE_CODE_USE_FOUNDRY", "CLAUDE_CONFIG_DIR", "CLAUDE_CODE_OAUTH_TOKEN",
        "AWS_BEARER_TOKEN_BEDROCK", "ANTHROPIC_VERTEX_PROJECT_ID", "CLAUDE_CODE_SIMPLE", "CLAUDE_CODE_SAFE_MODE",
        "AGENTSTOTABS_PIPE", "AGENTSTOTABS_RUN", "AGENTSTOTABS_NONCE", "AGENTSTOTABS_FAILCLOSED", "AGENTSTOTABS_CHAIN_STATUSLINE",
    ];

    public static LaunchSpec Build(
        string claudeExe, string hookExe, Account account, string? apiKey, Mission mission, string projectPath, bool resume,
        PermissionMode mode, IEnumerable<string> addDirs, string runId, string pipeName, string runtimeDir, string? chainStatusLine)
    {
        Directory.CreateDirectory(runtimeDir);
        var nonce = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
        var settingsPath = Path.Combine(runtimeDir, $"settings-{runId}.json");
        File.WriteAllText(settingsPath, BuildSettings(hookExe, mode).ToJsonString(new JsonSerializerOptions { WriteIndented = true }));

        var args = new List<string>();
        if (resume) { args.Add("--resume"); args.Add(mission.ConversationId); }
        else { args.Add("--session-id"); args.Add(mission.ConversationId); }
        args.Add("--settings"); args.Add(settingsPath);
        args.Add("--permission-mode"); args.Add(mode == PermissionMode.Turbo ? "bypassPermissions" : "manual");
        foreach (var d in addDirs.Where(Directory.Exists)) { args.Add("--add-dir"); args.Add(d); }

        var env = CuratedEnvironment();
        if (account.Kind != AccountKind.ExistingLogin && account.ConfigDir is not null)
        {
            Directory.CreateDirectory(account.ConfigDir);
            env["CLAUDE_CONFIG_DIR"] = account.ConfigDir;
        }
        if (account.Kind == AccountKind.ApiKey && !string.IsNullOrEmpty(apiKey)) env["ANTHROPIC_API_KEY"] = apiKey;
        env["AGENTSTOTABS_PIPE"] = pipeName;
        env["AGENTSTOTABS_RUN"] = runId;
        env["AGENTSTOTABS_NONCE"] = nonce;
        env["AGENTSTOTABS_FAILCLOSED"] = mode == PermissionMode.Turbo ? "0" : "1";
        if (!string.IsNullOrWhiteSpace(chainStatusLine)) env["AGENTSTOTABS_CHAIN_STATUSLINE"] = chainStatusLine;
        env["COLORTERM"] = "truecolor";
        env["FORCE_HYPERLINK"] = "1";

        return new LaunchSpec { Exe = claudeExe, Args = args, Cwd = projectPath, Env = env, SettingsPath = settingsPath, Nonce = nonce };
    }

    public static Dictionary<string, string> CuratedEnvironment()
    {
        var env = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (System.Collections.DictionaryEntry kv in Environment.GetEnvironmentVariables())
            env[(string)kv.Key] = (string?)kv.Value ?? "";
        foreach (var v in SanitizedVariables) env.Remove(v);
        return env;
    }

    public static readonly string[] HookEvents =
    [
        "PreToolUse", "PostToolUse", "PostToolUseFailure", "UserPromptSubmit", "SessionStart", "SessionEnd", "Stop", "StopFailure",
        "Notification", "InstructionsLoaded", "Interrupt", "CwdChanged", "ConfigChange", "PermissionDenied",
    ];

    public static JsonObject BuildSettings(string hookExe, PermissionMode mode)
    {
        var exe = hookExe.Replace('\\', '/');
        var hooks = new JsonObject();
        foreach (var ev in HookEvents)
        {
            var handler = new JsonObject
            {
                ["type"] = "command",
                ["command"] = exe,
                ["args"] = new JsonArray("hook"),
                ["timeout"] = ev == "PreToolUse" ? 60 : 15,
            };
            // Necessary gating fails closed outside Turbo: if the workspace cannot answer, the call is blocked.
            if (ev == "PreToolUse" && mode != PermissionMode.Turbo) handler["onFailure"] = "block";
            hooks[ev] = new JsonArray(new JsonObject { ["matcher"] = "*", ["hooks"] = new JsonArray(handler) });
        }
        return new JsonObject
        {
            ["hooks"] = hooks,
            ["statusLine"] = new JsonObject
            {
                ["type"] = "command",
                ["command"] = $"\"{exe}\" statusline",
                ["refreshInterval"] = 30,
            },
        };
    }

    /// <summary>Reads (never writes) an existing custom status line from the profile's user settings, to chain it.</summary>
    public static string? ExistingStatusLine(string? configDir)
    {
        var dir = configDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        var file = Path.Combine(dir, "settings.json");
        try
        {
            if (!File.Exists(file)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (doc.RootElement.TryGetProperty("statusLine", out var sl) && sl.TryGetProperty("command", out var c) && c.GetString() is { Length: > 0 } cmd)
                return cmd.Contains("agentstotabs-hook", StringComparison.OrdinalIgnoreCase) ? null : cmd;
        }
        catch { }
        return null;
    }

    /// <summary>Detects inherited customizations so conflicts can be surfaced instead of silently overridden.</summary>
    public static List<string> InheritedCustomizations(string? configDir)
    {
        var notes = new List<string>();
        var dir = configDir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude");
        try
        {
            var file = Path.Combine(dir, "settings.json");
            if (File.Exists(file))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                var r = doc.RootElement;
                if (r.TryGetProperty("hooks", out _)) notes.Add("User hooks are configured · they run alongside workspace hooks");
                if (r.TryGetProperty("statusLine", out _)) notes.Add("Custom status line · chained after workspace usage capture");
                if (r.TryGetProperty("permissions", out _)) notes.Add("User permission rules · deny and ask rules still apply");
                if (r.TryGetProperty("enabledPlugins", out _)) notes.Add("Plugins enabled · plugin tools are denied in Project Mode unless trusted");
            }
            if (Directory.Exists(Path.Combine(dir, "agents"))) notes.Add("Custom agents present");
        }
        catch (Exception e)
        {
            notes.Add("Could not read user settings: " + e.Message);
        }
        return notes;
    }
}
