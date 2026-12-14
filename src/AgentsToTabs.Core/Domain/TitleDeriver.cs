using System.Text.RegularExpressions;

namespace AgentsToTabs.Core.Domain;

/// <summary>Derives a short editable mission title locally from the first submitted prompt. No model request.</summary>
public static partial class TitleDeriver
{
    public const string Neutral = "New session";
    private const int MaxLength = 48;

    [GeneratedRegex(@"```.*?(```|$)", RegexOptions.Singleline)] private static partial Regex CodeFence();
    [GeneratedRegex(@"<[^>]{1,80}>")] private static partial Regex Tags();
    [GeneratedRegex(@"(?:[A-Za-z]:\\|\\\\|/)[^\s""'<>|]+")] private static partial Regex Paths();
    [GeneratedRegex(@"https?://\S+")] private static partial Regex Urls();
    [GeneratedRegex(@"\b[\w.+-]+@[\w-]+\.[\w.]+\b")] private static partial Regex Emails();
    [GeneratedRegex(@"\b(sk-[A-Za-z0-9_-]{8,}|ghp_[A-Za-z0-9]{10,}|AKIA[0-9A-Z]{12,}|xox[bp]-[A-Za-z0-9-]{10,}|eyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]+)")] private static partial Regex Secrets();
    [GeneratedRegex(@"\b(password|passwd|secret|token|api[_ -]?key)\s*[:=]", RegexOptions.IgnoreCase)] private static partial Regex SecretAssign();
    [GeneratedRegex(@"^(please|can you|could you|would you|i want you to|i need you to|i'd like you to|hey claude|hi claude|claude,?)\s+", RegexOptions.IgnoreCase)] private static partial Regex Boilerplate();
    [GeneratedRegex(@"[#*_>`\[\]~|]")] private static partial Regex Markup();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();

    public static string Derive(string? prompt)
    {
        if (string.IsNullOrWhiteSpace(prompt)) return Neutral;
        // Private content would leak into the tab strip: fall back.
        if (Secrets().IsMatch(prompt) || SecretAssign().IsMatch(prompt)) return Neutral;
        var text = prompt.Trim();
        if (text.StartsWith('/')) return Neutral; // slash command, not a mission description
        text = CodeFence().Replace(text, " ");
        text = Tags().Replace(text, " ");
        text = Urls().Replace(text, " ");
        text = Emails().Replace(text, " ");
        text = Paths().Replace(text, m => Path.GetFileName(m.Value.TrimEnd('\\', '/')) is { Length: > 0 } f ? f : " ");
        text = Markup().Replace(text, " ");
        var firstLine = text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 2) ?? "";
        firstLine = Spaces().Replace(firstLine, " ").Trim();
        for (var i = 0; i < 3; i++) firstLine = Boilerplate().Replace(firstLine, "");
        var sentenceEnd = firstLine.IndexOfAny(['.', '?', '!', ';']);
        if (sentenceEnd > 8) firstLine = firstLine[..sentenceEnd];
        firstLine = firstLine.Trim(' ', ',', ':', '-');
        if (firstLine.Length < 3) return Neutral;
        if (firstLine.Length > MaxLength)
        {
            var cut = firstLine.LastIndexOf(' ', MaxLength);
            firstLine = (cut > 20 ? firstLine[..cut] : firstLine[..MaxLength]).TrimEnd(' ', ',') + "…";
        }
        return char.ToUpperInvariant(firstLine[0]) + firstLine[1..];
    }

    /// <summary>Keywords for local search (lowercase, deduped, no stop words).</summary>
    public static List<string> Keywords(string prompt, int max = 24)
    {
        var stop = new HashSet<string>(["the", "and", "for", "with", "that", "this", "from", "into", "please", "you", "are", "was", "will", "can", "not", "but", "all", "any", "have", "has"]);
        if (Secrets().IsMatch(prompt)) prompt = Secrets().Replace(prompt, " ");
        return WordRegex().Matches(prompt.ToLowerInvariant())
            .Select(m => m.Value).Where(w => w.Length > 2 && !stop.Contains(w)).Distinct().Take(max).ToList();
    }

    [GeneratedRegex(@"[\p{L}\p{N}_.-]{3,40}")] private static partial Regex WordRegex();
}
