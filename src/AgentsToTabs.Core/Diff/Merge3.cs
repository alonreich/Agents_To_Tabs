namespace AgentsToTabs.Core.Diff;

public sealed record MergeConflict(int BaseStart, string[] Base, string[] Ours, string[] Theirs);

public sealed record MergeResult(string Text, List<MergeConflict> Conflicts)
{
    public bool Clean => Conflicts.Count == 0;
}

/// <summary>
/// Line-based three-way merge (diff3). Independent edits merge; overlapping edits become explicit conflicts.
/// Used for draft/Notepad++ reconciliation and for inverse-patch restoration against a newer file.
/// </summary>
public static class Merge3
{
    public static MergeResult Merge(string baseText, string ours, string theirs, string conflictLabelOurs = "workspace", string conflictLabelTheirs = "external")
    {
        var nl = ours.Contains("\r\n") || baseText.Contains("\r\n") ? "\r\n" : "\n";
        var trailing = ours.EndsWith('\n') || (ours.Length == 0 && theirs.EndsWith('\n'));
        var b = LineDiff.SplitLines(baseText);
        var o = LineDiff.SplitLines(ours);
        var t = LineDiff.SplitLines(theirs);
        var mo = Matches(b, o);
        var mt = Matches(b, t);

        var output = new List<string>();
        var conflicts = new List<MergeConflict>();
        int bi = 0, oi = 0, ti = 0;
        while (true)
        {
            // Find next base line that is stable (matched in both) at current positions.
            var i = 0;
            while (bi + i < b.Length && mo[bi + i] == oi + i && mt[bi + i] == ti + i) i++;
            for (var k = 0; k < i; k++) output.Add(b[bi + k]);
            bi += i; oi += i; ti += i;
            if (bi >= b.Length && oi >= o.Length && ti >= t.Length) break;

            // Find the end of the unstable region: next base line matched in both sides beyond current positions.
            var nb = bi;
            while (nb < b.Length && !(mo[nb] >= oi && mt[nb] >= ti)) nb++;
            int no, nt;
            if (nb < b.Length) { no = mo[nb]; nt = mt[nb]; }
            else { no = o.Length; nt = t.Length; }

            var bChunk = b[bi..nb];
            var oChunk = o[oi..no];
            var tChunk = t[ti..nt];
            var oChanged = !oChunk.SequenceEqual(bChunk);
            var tChanged = !tChunk.SequenceEqual(bChunk);
            if (oChanged && tChanged && !oChunk.SequenceEqual(tChunk))
            {
                conflicts.Add(new(bi, bChunk, oChunk, tChunk));
                output.Add($"<<<<<<< {conflictLabelOurs}");
                output.AddRange(oChunk);
                output.Add("=======");
                output.AddRange(tChunk);
                output.Add($">>>>>>> {conflictLabelTheirs}");
            }
            else
            {
                output.AddRange(oChanged ? oChunk : tChunk);
            }
            bi = nb; oi = no; ti = nt;
        }
        var text = string.Join(nl, output);
        if (trailing && output.Count > 0) text += nl;
        return new(text, conflicts);
    }

    /// <summary>For each base line, the index of the matching line in the other text, or -1.</summary>
    private static int[] Matches(string[] a, string[] b)
    {
        var map = Enumerable.Repeat(-1, a.Length).ToArray();
        var diff = LineDiff.Compute(a, b);
        foreach (var l in diff.Lines)
            if (l.Op == LineOp.Equal && l.OldNo is { } on && l.NewNo is { } nn)
                map[on - 1] = nn - 1;
        return map;
    }

    /// <summary>
    /// Inverse patch for restoring a historical change: base = version after the change, ours = current file,
    /// theirs = version before the change. Later independent edits are preserved.
    /// </summary>
    public static MergeResult Revert(string before, string after, string current) =>
        Merge(after, current, before, "current", "restored");
}
