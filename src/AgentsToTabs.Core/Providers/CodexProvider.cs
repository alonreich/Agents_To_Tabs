using System.Text.Json;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Providers.Codex;
using AgentsToTabs.Core.Terminal;

namespace AgentsToTabs.Core.Providers;

public sealed class CodexProvider : IAgentProvider
{
    private static readonly ClaudeCodeProvider Shape = new();

    public ProviderId Id => ProviderId.Codex;
    public string DisplayName => ProviderCatalog.Codex.DisplayName;
    public string AgentName => ProviderCatalog.Codex.AgentName;
    public ProviderCapabilities Capabilities => ProviderCatalog.Codex.Capabilities;
    public IReadOnlyList<string> SanitizedVariables => CodexAppServer.HiddenPrefixes;

    public LaunchSpec BuildLaunch(LaunchRequest r)
    {
        var home = r.Account.ConfigDir ?? throw new InvalidOperationException("This account has no private profile folder.");
        Directory.CreateDirectory(home);
        var key = r.Account.Kind == AccountKind.ApiKey ? r.ApiKey : null;
        var plan = new CodexSessionPlan(r.Mode, r.ProjectPath, r.Resume ? r.Mission.ConversationId : null, r.Resume ? null : r.Mission.ForkFromConversationId,
            string.IsNullOrWhiteSpace(r.Mission.Model) ? null : r.Mission.Model, key, r.Mission.TitleManual ? r.Mission.Title : null, r.AddDirs);
        return new LaunchSpec
        {
            Exe = r.Exe, Args = CodexAppServer.Arguments(key is not null), Cwd = r.ProjectPath, Env = CodexAppServer.Environment(home), SettingsPath = "",
            Nonce = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)), Codex = plan,
        };
    }

    public ITerminal Start(string runId, LaunchSpec spec) =>
        new CodexWorker(runId, CodexConnection.Start(spec.Exe, spec.Args, spec.Cwd, spec.Env, runId), spec.Codex ?? throw new InvalidOperationException("Missing Codex launch plan."));

    public IReadOnlyList<AgentEvent> Normalize(JsonElement message)
    {
        if (message.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() == "codex_rate_limits"
            && message.TryGetProperty("rate_limits", out var limits) && limits.ValueKind == JsonValueKind.Object)
            return [new UsageObserved(message, limits)];
        return Shape.Normalize(message);
    }

    public AgentEvent NormalizeRequest(string requestId, JsonElement request) => Shape.NormalizeRequest(requestId, request);
}
