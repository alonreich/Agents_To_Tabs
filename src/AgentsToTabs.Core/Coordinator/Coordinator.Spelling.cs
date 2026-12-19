using System.Text.RegularExpressions;

namespace AgentsToTabs.Core.Coordinator;

public sealed partial class Coordinator
{
    public const int MaxProjectWords = 3000, MaxProjectEntries = 6000;

    public List<string> ProjectWords(string missionId)
    {
        string root;
        List<string> known;
        HashSet<string> skip;
        lock (_gate)
        {
            if (!Missions.TryGetValue(missionId, out var m) || !Projects.TryGetValue(m.ProjectId, out var p)) return [];
            root = p.Path;
            known = m.KnownFiles.ToList();
            skip = Settings.ExcludePatterns.Where(x => !x.Contains('/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        }
        var names = new List<string>(known.SelectMany(k => k.Split('/', '\\')));
        var pending = new Queue<(string Dir, int Depth)>();
        pending.Enqueue((root, 0));
        var seen = 0;
        while (pending.Count > 0 && seen < MaxProjectEntries)
        {
            var (dir, depth) = pending.Dequeue();
            IEnumerable<FileSystemInfo> entries;
            try { entries = new DirectoryInfo(dir).EnumerateFileSystemInfos().ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { continue; }
            foreach (var e in entries)
            {
                if (++seen > MaxProjectEntries) break;
                if (e.Name.StartsWith('.') || skip.Contains(e.Name)) continue;
                names.Add(e.Name);
                if (e is DirectoryInfo d && depth < 6 && !d.Attributes.HasFlag(FileAttributes.ReparsePoint)) pending.Enqueue((d.FullName, depth + 1));
            }
        }
        return WordsFromNames(names).Take(MaxProjectWords).ToList();
    }

    private static readonly Regex NamePart = new(@"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|[a-z]+", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    internal static IEnumerable<string> WordsFromNames(IEnumerable<string> names)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in names)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var stem = Path.GetFileNameWithoutExtension(raw.Trim());
            var candidates = new List<string>();
            if (stem.Length is >= 3 and <= MaxWordChars && !stem.Any(char.IsWhiteSpace)) candidates.Add(stem);
            foreach (var piece in Regex.Split(stem, @"[\s._\-+@()\[\]{}]+"))
            {
                if (piece.Length is >= 3 and <= MaxWordChars && piece != stem) candidates.Add(piece);
                foreach (Match part in NamePart.Matches(piece))
                    if (part.Value.Length >= 3 && part.Value != piece) candidates.Add(part.Value);
            }
            foreach (var c in candidates)
                if (c.Any(char.IsLetter) && seen.Add(c)) yield return c;
        }
    }

    public static List<string> ParseWordList(string text) =>
        Regex.Split(text ?? "", @"[\s,;]+").Select(w => w.Trim()).Where(w => w.Length is > 0 and <= MaxWordChars && !w.Any(char.IsControl))
            .Distinct(StringComparer.Ordinal).ToList();

    public OpResult ImportSpellingWords(string text)
    {
        var incoming = ParseWordList(text);
        if (incoming.Count == 0) return OpResult.Fail("No words were found. Put one word on each line.");
        var added = 0;
        var full = false;
        UpdateSettings(s =>
        {
            var have = s.SpellingWords.ToHashSet(StringComparer.Ordinal);
            foreach (var w in incoming)
            {
                if (have.Contains(w)) continue;
                if (s.SpellingWords.Count >= MaxSpellingWords) { full = true; break; }
                s.SpellingWords.Add(w);
                have.Add(w);
                added++;
            }
        });
        var note = full ? $" The list is full ({MaxSpellingWords} words)." : "";
        return OpResult.Success(message: added == 0 ? "All these words are already in your dictionary." + note : $"Added {Plural(added, "word", "words")} to your dictionary.{note}");
    }

    public string ExportSpellingWords() => string.Join("\r\n", Settings.SpellingWords.OrderBy(w => w, StringComparer.OrdinalIgnoreCase)) + "\r\n";
}
