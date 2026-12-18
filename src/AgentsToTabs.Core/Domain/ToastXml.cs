using System.Security;

namespace AgentsToTabs.Core.Domain;

public sealed record ToastAction(string Label, string Argument);

public static class ToastXml
{
    public const int MaxText = 200;

    private static string Clip(string? s)
    {
        var t = (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        return SecurityElement.Escape(t.Length > MaxText ? t[..(MaxText - 1)] + "…" : t)!;
    }

    public static string Build(string title, string body, string launch, IReadOnlyList<ToastAction> actions) =>
        $"<toast launch=\"{Clip(launch)}\" activationType=\"foreground\"><visual><binding template=\"ToastGeneric\"><text>{Clip(title)}</text><text>{Clip(body)}</text></binding></visual>" +
        (actions.Count == 0 ? "" : "<actions>" + string.Concat(actions.Take(5).Select(a => $"<action content=\"{Clip(a.Label)}\" arguments=\"{Clip(a.Argument)}\" activationType=\"foreground\"/>")) + "</actions>") +
        "</toast>";

    public static (string Kind, string MissionId, string? RequestId)? Parse(string? argument)
    {
        var parts = (argument ?? "").Split('|');
        return parts switch
        {
            ["open", var m] when m.Length > 0 => ("open", m, null),
            [("allow" or "deny") and var k, var m, var r] when m.Length > 0 && r.Length > 0 => (k, m, r),
            _ => null,
        };
    }
}
