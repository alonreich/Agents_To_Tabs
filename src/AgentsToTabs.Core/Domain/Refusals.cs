using System.Text.RegularExpressions;

namespace AgentsToTabs.Core.Domain;

public enum RefusalKind { None, SubscriptionLimit, ApiSpendCap, Throttle, Authentication, Billing, Connectivity }

public sealed class ProviderBlock
{
    public string AccountId { get; set; } = "";
    public RefusalKind Kind { get; set; }
    public DateTimeOffset Since { get; set; }
    public DateTimeOffset? RetryAt { get; set; }
    public int Attempts { get; set; }

    public bool ClearsByTime => Kind is RefusalKind.Throttle or RefusalKind.Connectivity;
}

public static partial class Refusals
{
    public static (RefusalKind Kind, TimeSpan? RetryAfter) Classify(string error, bool apiAccount)
    {
        var e = error.ToLowerInvariant();
        bool Has(params string[] xs) => xs.Any(e.Contains);
        if (Has("invalid api key", "invalid x-api-key", "authentication_error", "authentication failed", "401", "please run /login", "not logged in", "oauth token has expired", "token expired"))
            return (RefusalKind.Authentication, null);
        if (Has("credit balance", "billing", "payment", "insufficient funds", "card was declined"))
            return (RefusalKind.Billing, null);
        if (Has("usage limit", "spend limit", "spending limit", "limit reached", "quota", "5-hour limit", "weekly limit", "monthly limit"))
            return (apiAccount ? RefusalKind.ApiSpendCap : RefusalKind.SubscriptionLimit, null);
        if (Has("rate limit", "rate_limit", "429", "too many requests", "overloaded", "529"))
            return (RefusalKind.Throttle, RetryAfter(e) ?? TimeSpan.FromSeconds(60));
        if (Has("econnreset", "enotfound", "etimedout", "econnrefused", "fetch failed", "network error", "connection error", "socket hang up", "getaddrinfo"))
            return (RefusalKind.Connectivity, TimeSpan.FromSeconds(30));
        return (RefusalKind.None, null);
    }

    private static TimeSpan? RetryAfter(string e)
    {
        var m = RetryRegex().Match(e);
        if (!m.Success) return null;
        var n = double.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        var unit = m.Groups[2].Value;
        var span = unit.StartsWith('m') ? TimeSpan.FromMinutes(n) : unit.StartsWith('h') ? TimeSpan.FromHours(n) : TimeSpan.FromSeconds(n);
        return span > TimeSpan.FromHours(6) ? TimeSpan.FromHours(6) : span;
    }

    public static TimeSpan Backoff(TimeSpan first, int attempts) =>
        TimeSpan.FromSeconds(Math.Min(first.TotalSeconds * Math.Pow(2, Math.Max(0, attempts - 1)), 3600));

    public static string Explain(RefusalKind k) => k switch
    {
        RefusalKind.ApiSpendCap => "The API key reached its spend limit. Raise the limit in the Anthropic Console, then choose Recheck.",
        RefusalKind.Billing => "The provider refused the payment. Resolve billing for this account, then choose Recheck.",
        RefusalKind.Authentication => "The sign-in or API key is no longer accepted. Reconnect the account, then choose Recheck.",
        RefusalKind.Throttle => "The provider asked to slow down. Waiting work retries by itself after the pause.",
        RefusalKind.Connectivity => "The connection to the provider failed. Waiting work retries by itself after a short pause.",
        RefusalKind.SubscriptionLimit => "The subscription limit was reached. Work waits for the reset.",
        _ => "",
    };

    [GeneratedRegex(@"(?:retry|try again)[^0-9]{0,20}(\d+(?:\.\d+)?)\s*(seconds?|secs?|s\b|minutes?|mins?|m\b|hours?|h\b)")]
    private static partial Regex RetryRegex();
}
