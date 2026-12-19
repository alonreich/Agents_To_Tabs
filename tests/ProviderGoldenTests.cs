using System.Text.Json;
using System.Text.Json.Nodes;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Terminal;
using Xunit;

namespace AgentsToTabs.Tests;

public class ProviderGoldenTests : IDisposable
{
    private const string Hook = @"C:\tools\agentstotabs-hook.exe";
    private const string HookFwd = "C:/tools/agentstotabs-hook.exe";
    private const string Cid = "11111111-2222-3333-4444-555555555555";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "att-golden-" + Guid.NewGuid().ToString("N"));

    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }

    private Account Acc(AccountKind kind) => new()
    {
        Id = "acc_g", Kind = kind, ConfigDir = kind == AccountKind.ExistingLogin ? null : Path.Combine(_root, "profile"),
    };

    private static Mission Msn(string? fork = null, string? title = null, string? model = null) => new()
    {
        Id = "msn_g", ConversationId = Cid, ForkFromConversationId = fork, Title = title ?? "New session", TitleManual = title is not null, Model = model,
    };

    private (LaunchSpec Spec, List<string> Args) Build(AccountKind kind, PermissionMode mode, bool resume = false, Mission? m = null,
        IEnumerable<string>? dirs = null, string? chain = null)
    {
        var rt = Path.Combine(_root, "rt");
        var spec = LaunchBuilder.Build(@"C:\bin\claude.exe", Hook, Acc(kind), kind == AccountKind.ApiKey ? "sk-ant-test-key-000000000000000000" : null,
            m ?? Msn(), @"C:\proj", resume, mode, dirs ?? [], "run_g", "pipe_g", rt, chain);
        return (spec, spec.Args.Select(a => a.Replace(rt, "<rt>")).ToList());
    }

    public static IEnumerable<object[]> Modes() =>
        from k in Enum.GetValues<AccountKind>() from p in Enum.GetValues<PermissionMode>() select new object[] { k, p };

    [Theory]
    [MemberData(nameof(Modes))]
    public void NewSessionArgumentsAreUnchanged(AccountKind kind, PermissionMode mode)
    {
        var (_, args) = Build(kind, mode);
        Assert.Equal(["--session-id", Cid, "--settings", @"<rt>\settings-run_g.json", "--permission-mode", mode == PermissionMode.Turbo ? "bypassPermissions" : "manual"], args);
    }

    [Fact]
    public void ResumeForkTitleModelAndFoldersKeepTheirOrder()
    {
        Assert.Equal(["--resume", Cid, "--settings", @"<rt>\settings-run_g.json", "--permission-mode", "manual"],
            Build(AccountKind.Subscription, PermissionMode.Project, resume: true).Args);
        var extra = Directory.CreateDirectory(Path.Combine(_root, "extra")).FullName;
        var (_, args) = Build(AccountKind.Subscription, PermissionMode.Restricted, m: Msn(fork: "src-id", title: "My title", model: "some-model"),
            dirs: [extra, Path.Combine(_root, "missing")]);
        Assert.Equal(["--resume", "src-id", "--fork-session", "--session-id", Cid, "--settings", @"<rt>\settings-run_g.json", "--permission-mode", "manual",
            "--name", "My title", "--model", "some-model", "--add-dir", extra], args);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void EnvironmentKeysAndValuesAreUnchanged(AccountKind kind, PermissionMode mode)
    {
        var (spec, _) = Build(kind, mode, chain: "my-status");
        var baseline = LaunchBuilder.CuratedEnvironment();
        var added = spec.Env.Keys.Where(k => !baseline.ContainsKey(k)).Order(StringComparer.Ordinal).ToList();
        var expected = new List<string> { "AGENTSTOTABS_CHAIN_STATUSLINE", "AGENTSTOTABS_FAILCLOSED", "AGENTSTOTABS_NONCE", "AGENTSTOTABS_PIPE", "AGENTSTOTABS_RUN" };
        if (kind != AccountKind.ExistingLogin) expected.Add("CLAUDE_CONFIG_DIR");
        if (kind == AccountKind.ApiKey) expected.Add("ANTHROPIC_API_KEY");
        foreach (var k in new[] { "COLORTERM", "FORCE_HYPERLINK" }) if (!baseline.ContainsKey(k)) expected.Add(k);
        Assert.Equal(expected.Order(StringComparer.Ordinal), added);
        Assert.Equal(mode == PermissionMode.Turbo ? "0" : "1", spec.Env["AGENTSTOTABS_FAILCLOSED"]);
        Assert.Equal("pipe_g", spec.Env["AGENTSTOTABS_PIPE"]);
        Assert.Equal("run_g", spec.Env["AGENTSTOTABS_RUN"]);
        Assert.Equal(spec.Nonce, spec.Env["AGENTSTOTABS_NONCE"]);
        Assert.Matches("^[0-9a-f]{32}$", spec.Nonce);
        Assert.Equal("truecolor", spec.Env["COLORTERM"]);
        Assert.Equal("1", spec.Env["FORCE_HYPERLINK"]);
        Assert.Equal(@"C:\bin\claude.exe", spec.Exe);
        Assert.Equal(@"C:\proj", spec.Cwd);
    }

    [Fact]
    public void SanitizedVariablesAreUnchanged()
    {
        Assert.Equal(
        [
            "ANTHROPIC_API_KEY", "ANTHROPIC_AUTH_TOKEN", "ANTHROPIC_BASE_URL", "ANTHROPIC_MODEL", "ANTHROPIC_CUSTOM_HEADERS",
            "CLAUDE_CODE_USE_BEDROCK", "CLAUDE_CODE_USE_VERTEX", "CLAUDE_CODE_USE_FOUNDRY", "CLAUDE_CONFIG_DIR", "CLAUDE_CODE_OAUTH_TOKEN",
            "AWS_BEARER_TOKEN_BEDROCK", "ANTHROPIC_VERTEX_PROJECT_ID", "CLAUDE_CODE_SIMPLE", "CLAUDE_CODE_SAFE_MODE",
            "AGENTSTOTABS_PIPE", "AGENTSTOTABS_RUN", "AGENTSTOTABS_NONCE", "AGENTSTOTABS_FAILCLOSED", "AGENTSTOTABS_CHAIN_STATUSLINE",
        ], LaunchBuilder.SanitizedVariables);
    }

    private static string Handler(string ev, bool block) =>
        $$"""{"matcher":"*","hooks":[{"type":"command","command":"{{HookFwd}}","args":["hook"],"timeout":{{(ev == "PreToolUse" ? 60 : 15)}}{{(block && ev == "PreToolUse" ? ",\"onFailure\":\"block\"" : "")}}}]}""";

    private static readonly string[] Events =
    [
        "PreToolUse", "PostToolUse", "PostToolUseFailure", "UserPromptSubmit", "SessionStart", "SessionEnd", "Stop", "StopFailure",
        "Notification", "InstructionsLoaded", "Interrupt", "CwdChanged", "ConfigChange", "PermissionDenied",
    ];

    [Theory]
    [InlineData(PermissionMode.Restricted)]
    [InlineData(PermissionMode.Project)]
    [InlineData(PermissionMode.Turbo)]
    public void SettingsFileIsUnchanged(PermissionMode mode)
    {
        var (spec, _) = Build(AccountKind.Subscription, mode);
        var block = mode != PermissionMode.Turbo;
        var expected = JsonNode.Parse("{\"hooks\":{" + string.Join(",", Events.Select(e => $"\"{e}\":[{Handler(e, block)}]")) + "}," +
            "\"statusLine\":{\"type\":\"command\",\"command\":" + JsonSerializer.Serialize($"\"{HookFwd}\" statusline") + ",\"refreshInterval\":30}}");
        var actual = JsonNode.Parse(File.ReadAllText(spec.SettingsPath));
        Assert.True(JsonNode.DeepEquals(expected, actual), actual!.ToJsonString());
        Assert.Equal(Events, ((JsonObject)actual!["hooks"]!).Select(kv => kv.Key));
        Assert.Equal(Events, LaunchBuilder.HookEvents);
        Assert.Contains("\n  \"hooks\": {", File.ReadAllText(spec.SettingsPath).Replace("\r\n", "\n"));
    }

    [Fact]
    public void StreamProtocolArgumentsAreUnchanged()
    {
        Assert.Equal(["--print", "--input-format", "stream-json", "--output-format", "stream-json", "--verbose",
            "--include-partial-messages", "--replay-user-messages", "--permission-prompt-tool", "stdio"], StreamWorker.StreamArgs);
        Assert.Equal("{\"promptSuggestions\":true}", StreamWorker.InitializeFields().ToJsonString());
    }

    [Fact]
    public void ProcessCommandLineAndEnvironmentAreUnchanged()
    {
        var (spec, args) = Build(AccountKind.Subscription, PermissionMode.Project);
        Assert.Equal([.. StreamWorker.StreamArgs, .. spec.Args], StreamWorker.ProcessArguments(spec.Args));
        var env = new Dictionary<string, string>(spec.Env) { ["NODE_OPTIONS"] = "--inspect", ["CLAUDE_CODE_ENTRYPOINT"] = "cli" };
        var final = StreamWorker.ProcessEnvironment(env);
        Assert.False(final.ContainsKey("NODE_OPTIONS"));
        Assert.Equal("sdk-ts", final["CLAUDE_CODE_ENTRYPOINT"]);
        Assert.Equal(env.Keys.Where(k => k != "NODE_OPTIONS").Order(StringComparer.OrdinalIgnoreCase), final.Keys.Order(StringComparer.OrdinalIgnoreCase));
        Assert.Equal(6, args.Count);
    }

    [Theory]
    [MemberData(nameof(Modes))]
    public void ClaudeProviderBuildsTheSameLaunchAsLaunchBuilder(AccountKind kind, PermissionMode mode)
    {
        var rt = Path.Combine(_root, "rt2");
        var req = new AgentsToTabs.Core.Providers.LaunchRequest(@"C:\bin\claude.exe", Hook, Acc(kind), kind == AccountKind.ApiKey ? "sk-ant-test-key-000000000000000000" : null,
            Msn(model: "m1"), @"C:\proj", false, mode, [], "run_p", "pipe_p", rt, "chain");
        var viaProvider = AgentsToTabs.Core.Providers.AgentProviders.ClaudeCode.BuildLaunch(req);
        var direct = LaunchBuilder.Build(req.Exe, req.HookExe, req.Account, req.ApiKey, req.Mission, req.ProjectPath, req.Resume, req.Mode, req.AddDirs,
            req.RunId, req.PipeName, req.RuntimeDir, req.ChainStatusLine);
        Assert.Equal(direct.Args, viaProvider.Args);
        Assert.Equal(direct.Exe, viaProvider.Exe);
        Assert.Equal(direct.Cwd, viaProvider.Cwd);
        Assert.Equal(direct.SettingsPath, viaProvider.SettingsPath);
        Assert.Equal(direct.Env.Keys.Order(), viaProvider.Env.Keys.Order());
        foreach (var k in direct.Env.Keys.Where(k => k != "AGENTSTOTABS_NONCE")) Assert.Equal(direct.Env[k], viaProvider.Env[k]);
    }
}
