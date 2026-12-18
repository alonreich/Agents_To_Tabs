using System.Text.RegularExpressions;

namespace AgentsToTabs.Core.Domain;

public sealed class PhraseEntry
{
    public string Text { get; set; } = "";
    public int Count { get; set; }
    public long Last { get; set; }
}

public sealed partial class PhraseBook
{
    public const int MaxEntries = 400, MinWords = 3, MaxChars = 240, RepeatAt = 2;
    public List<PhraseEntry> Entries { get; set; } = [];

    [GeneratedRegex(@"(?<=[.!?])\s+|\r?\n+")]
    private static partial Regex Splitter();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
    [GeneratedRegex(@"[A-Za-z0-9_\-+/=]{32,}")]
    private static partial Regex SecretLike();

    public static List<string> Sentences(string text) =>
        [.. Splitter().Split(text ?? "").Select(s => Spaces().Replace(s.Trim(), " "))
            .Where(s => s.Length is > 0 and <= MaxChars && s.Split(' ').Length >= MinWords && !s.StartsWith('/') && !s.StartsWith("```", StringComparison.Ordinal) && !SecretLike().IsMatch(s))];

    public void Learn(string text, long now)
    {
        if (string.IsNullOrWhiteSpace(text) || text.TrimStart().StartsWith('/')) return;
        var s = Sentences(text);
        var items = s.Concat(s.Zip(s.Skip(1), (a, b) => a + " " + b)).Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var item in items)
        {
            var e = Entries.FirstOrDefault(x => string.Equals(x.Text, item, StringComparison.OrdinalIgnoreCase));
            if (e is null) Entries.Add(new PhraseEntry { Text = item, Count = 1, Last = now });
            else { e.Count++; e.Last = now; e.Text = item; }
        }
        if (Entries.Count > MaxEntries)
            Entries = [.. Entries.OrderByDescending(x => x.Last).ThenByDescending(x => x.Count).Take(MaxEntries)];
    }

    public IEnumerable<PhraseEntry> Repeated => Entries.Where(e => e.Count >= RepeatAt).OrderByDescending(e => e.Count).ThenByDescending(e => e.Last);
}
