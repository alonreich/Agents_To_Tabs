namespace AgentsToTabs.Core.Domain;

/// <summary>
/// Folder suffix labels truncated from the left: keep the last folder component plus enough parents
/// to disambiguate among the open tabs; keep drive labels when drives differ.
/// </summary>
public static class TabLabels
{
    public static Dictionary<string, string> Compute(IReadOnlyCollection<string> paths)
    {
        var parts = paths.Distinct(StringComparer.OrdinalIgnoreCase).ToDictionary(
            p => p,
            p => p.TrimEnd('\\', '/').Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries),
            StringComparer.OrdinalIgnoreCase);
        var depth = parts.Keys.ToDictionary(p => p, _ => 1, StringComparer.OrdinalIgnoreCase);

        string Label(string p)
        {
            var segs = parts[p];
            var n = Math.Min(depth[p], segs.Length);
            var tail = string.Join('\\', segs[^n..]);
            return n < segs.Length ? "…\\" + tail : tail;
        }

        for (var round = 0; round < 64; round++)
        {
            var groups = parts.Keys.GroupBy(Label, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList();
            if (groups.Count == 0) break;
            var progressed = false;
            foreach (var g in groups)
                foreach (var p in g)
                    if (depth[p] < parts[p].Length) { depth[p]++; progressed = true; }
            if (!progressed) break;
        }

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var drives = parts.Values.Select(s => s.Length > 0 ? s[0] : "").Distinct(StringComparer.OrdinalIgnoreCase).Count();
        foreach (var p in parts.Keys)
        {
            var label = Label(p);
            var segs = parts[p];
            // Different drives: prefix the drive label unless the label already starts with it.
            if (drives > 1 && segs.Length > 0 && segs[0].EndsWith(':') && !label.StartsWith(segs[0], StringComparison.OrdinalIgnoreCase))
                label = segs[0] + label;
            result[p] = label;
        }
        return result;
    }
}
