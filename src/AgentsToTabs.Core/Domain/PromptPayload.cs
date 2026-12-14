namespace AgentsToTabs.Core.Domain;

public static class PromptPayload
{
    public static string Canonical(string text)
    {
        var s = text.Replace("\r\n", "\n").Replace('\r', '\n').TrimEnd('\n');
        return new string(s.Where(c => c == '\n' || c == '\t' || !char.IsControl(c)).ToArray());
    }

    public static bool SameAsReceived(string sent, string received) =>
        string.Equals(Canonical(sent).TrimEnd(), Canonical(received).TrimEnd(), StringComparison.Ordinal);
}
