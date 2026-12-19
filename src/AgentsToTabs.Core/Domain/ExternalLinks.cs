namespace AgentsToTabs.Core.Domain;

public static class ExternalLinks
{
    public static readonly string[] Domains = ["claude.com", "anthropic.com", "notepad-plus-plus.org", "nodejs.org", "microsoft.com", "openai.com", "chatgpt.com"];

    public static string? Allowed(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || !u.IsDefaultPort || u.UserInfo.Length > 0) return null;
        var host = u.IdnHost.TrimEnd('.').ToLowerInvariant();
        return Domains.Any(d => host == d || host.EndsWith("." + d, StringComparison.Ordinal)) ? u.AbsoluteUri : null;
    }
}
