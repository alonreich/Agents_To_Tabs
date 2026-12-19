namespace AgentsToTabs.Core.Providers;

public sealed record ProviderInfo(ProviderId Id, string DisplayName, string AgentName, ProviderCapabilities Capabilities);

public static class ProviderCatalog
{
    public static readonly ProviderInfo ClaudeCode = new(ProviderId.ClaudeCode, "Claude Code", "Claude", new()
    {
        PromptSuggestions = true, SlashCommandsList = true, ModelList = true, SessionScopedAllow = true, AskUserQuestion = true,
        StatusLine = true, InstructionsEvidence = true, ExactFileAttribution = true, ProjectModeEnforced = true, Revise = true,
        Images = true, UsageWindows = true, Resume = true, ExternalDiscovery = true, Turbo = true,
    });

    public static readonly ProviderInfo Codex = new(ProviderId.Codex, "Codex", "Codex", new()
    {
        PromptSuggestions = false, SlashCommandsList = false, ModelList = true, SessionScopedAllow = false, AskUserQuestion = true,
        StatusLine = false, InstructionsEvidence = false, ExactFileAttribution = true, ProjectModeEnforced = false, Revise = true,
        Images = true, UsageWindows = true, Resume = true, ExternalDiscovery = true, Turbo = true,
    });

    public static ProviderInfo Info(ProviderId id) => id switch
    {
        ProviderId.Codex => Codex,
        _ => ClaudeCode,
    };
}
