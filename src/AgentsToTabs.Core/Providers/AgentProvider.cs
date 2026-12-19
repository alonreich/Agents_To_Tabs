using System.Text.Json;
using AgentsToTabs.Core.Claude;
using AgentsToTabs.Core.Model;
using AgentsToTabs.Core.Terminal;

namespace AgentsToTabs.Core.Providers;

public enum ProviderId { ClaudeCode, Codex }

public sealed record ProviderCapabilities
{
    public bool PromptSuggestions { get; init; }
    public bool SlashCommandsList { get; init; }
    public bool ModelList { get; init; }
    public bool SessionScopedAllow { get; init; }
    public bool AskUserQuestion { get; init; }
    public bool StatusLine { get; init; }
    public bool InstructionsEvidence { get; init; }
    public bool ExactFileAttribution { get; init; }
    public bool ProjectModeEnforced { get; init; }
    public bool Revise { get; init; }
    public bool Images { get; init; }
    public bool UsageWindows { get; init; }
    public bool Resume { get; init; }
    public bool ExternalDiscovery { get; init; }
    public bool Turbo { get; init; }
}

public sealed record LaunchRequest(
    string Exe, string HookExe, Account Account, string? ApiKey, Mission Mission, string ProjectPath, bool Resume, PermissionMode Mode,
    IReadOnlyList<string> AddDirs, string RunId, string PipeName, string RuntimeDir, string? ChainStatusLine);

public interface IAgentProvider
{
    ProviderId Id { get; }
    string DisplayName { get; }
    string AgentName { get; }
    ProviderCapabilities Capabilities { get; }
    IReadOnlyList<string> SanitizedVariables { get; }
    LaunchSpec BuildLaunch(LaunchRequest request);
    ITerminal Start(string runId, LaunchSpec spec);
    IReadOnlyList<AgentEvent> Normalize(JsonElement message);
    AgentEvent NormalizeRequest(string requestId, JsonElement request);
}

public static class AgentProviders
{
    public static readonly IAgentProvider ClaudeCode = new ClaudeCodeProvider();

    public static readonly IAgentProvider Codex = new CodexProvider();

    public static IReadOnlyList<IAgentProvider> All { get; } = [ClaudeCode, Codex];

    public static IAgentProvider? TryFor(ProviderId id) => All.FirstOrDefault(p => p.Id == id);

    public static IAgentProvider For(ProviderId id) =>
        TryFor(id) ?? throw new NotSupportedException($"{ProviderCatalog.Info(id).DisplayName} sessions cannot run in this version yet.");
}
