namespace AgentsToTabs.Core.Diff;

public enum LineOp { Equal, Insert, Delete }

public sealed record DiffLine(LineOp Op, string Text, int? OldNo, int? NewNo)
{
    /// <summary>Intraline emphasis range [Start, End) for replaced lines.</summary>
    public (int Start, int End)? Emphasis { get; init; }
}

public sealed record Hunk(int OldStart, int OldCount, int NewStart, int NewCount, List<DiffLine> Lines);

public sealed record DiffResult(List<DiffLine> Lines, int Added, int Removed, bool Truncated, string? Reason)
{
    public List<Hunk> Hunks(int context = 3) => LineDiff.ToHunks(Lines, context);
}

/// <summary>Myers O(ND) line diff with a cost cap. Falls back to a whole-block replacement with a precise reason.</summary>
public static class LineDiff
{
    public const int MaxLines = 200_000;
    public const int MaxEditDistance = 4_000;

    public static string[] SplitLines(string text)
    {
        if (text.Length == 0) return [];
        var lines = text.Replace("\r\n", "\n").Split('\n');
        return text.EndsWith('\n') ? lines[..^1] : lines;
    }

    public static DiffResult Compute(string oldText, string newText) => Compute(SplitLines(oldText), SplitLines(newText));

    public static DiffResult Compute(string[] a, string[] b)
    {
        if (a.Length + b.Length > MaxLines)
            return Block(a, b, "File too large for a line diff · showing a block replacement");

        // Trim common prefix/suffix for speed.
        int pre = 0;
        while (pre < a.Length && pre < b.Length && a[pre] == b[pre]) pre++;
        int suf = 0;
        while (suf < a.Length - pre && suf < b.Length - pre && a[a.Length - 1 - suf] == b[b.Length - 1 - suf]) suf++;
        var am = a[pre..(a.Length - suf)];
        var bm = b[pre..(b.Length - suf)];

        var ops = Myers(am, bm, MaxEditDistance);
        if (ops is null) return Block(a, b, "Too many changes for a precise diff · showing a block replacement");

        var lines = new List<DiffLine>(a.Length + b.Length);
        int oi = 0, ni = 0;
        for (var i = 0; i < pre; i++) lines.Add(new(LineOp.Equal, a[i], ++oi, ++ni));
        int ai = 0, bi = 0;
        foreach (var op in ops)
        {
            switch (op)
            {
                case LineOp.Equal: lines.Add(new(LineOp.Equal, am[ai++], ++oi, ++ni)); bi++; break;
                case LineOp.Delete: lines.Add(new(LineOp.Delete, am[ai++], ++oi, null)); break;
                case LineOp.Insert: lines.Add(new(LineOp.Insert, bm[bi++], null, ++ni)); break;
            }
        }
        for (var i = a.Length - suf; i < a.Length; i++) lines.Add(new(LineOp.Equal, a[i], ++oi, ++ni));
        AddEmphasis(lines);
        return new(lines, lines.Count(l => l.Op == LineOp.Insert), lines.Count(l => l.Op == LineOp.Delete), false, null);
    }

    private static DiffResult Block(string[] a, string[] b, string reason)
    {
        var lines = new List<DiffLine>();
        for (var i = 0; i < a.Length; i++) lines.Add(new(LineOp.Delete, a[i], i + 1, null));
        for (var i = 0; i < b.Length; i++) lines.Add(new(LineOp.Insert, b[i], null, i + 1));
        return new(lines, b.Length, a.Length, true, reason);
    }

    private static List<LineOp>? Myers(string[] a, string[] b, int maxD)
    {
        int n = a.Length, m = b.Length;
        if (n == 0) return Enumerable.Repeat(LineOp.Insert, m).ToList();
        if (m == 0) return Enumerable.Repeat(LineOp.Delete, n).ToList();
        var max = Math.Min(n + m, maxD);
        var off = max + 1;
        var v = new int[2 * max + 3];
        var trace = new List<int[]>();
        for (var d = 0; d <= max; d++)
        {
            // Snapshot only diagonals [-d-1, d+1] (bounded memory: ~d² ints overall). Index = k + d + 1.
            var snap = new int[2 * d + 3];
            Array.Copy(v, off - d - 1, snap, 0, 2 * d + 3);
            trace.Add(snap);
            for (var k = -d; k <= d; k += 2)
            {
                int x;
                if (k == -d || (k != d && v[off + k - 1] < v[off + k + 1])) x = v[off + k + 1];
                else x = v[off + k - 1] + 1;
                var y = x - k;
                while (x < n && y < m && a[x] == b[y]) { x++; y++; }
                v[off + k] = x;
                if (x >= n && y >= m) return Backtrack(trace, a.Length, b.Length);
            }
        }
        return null;
    }

    private static List<LineOp> Backtrack(List<int[]> trace, int n, int m)
    {
        var ops = new List<LineOp>();
        int x = n, y = m;
        for (var d = trace.Count - 1; d >= 0; d--)
        {
            var snap = trace[d];
            int V(int k) => snap[k + d + 1];
            var k = x - y;
            int prevK;
            if (k == -d || (k != d && V(k - 1) < V(k + 1))) prevK = k + 1;
            else prevK = k - 1;
            var prevX = V(prevK);
            var prevY = prevX - prevK;
            while (x > prevX && y > prevY) { ops.Add(LineOp.Equal); x--; y--; }
            if (d > 0)
            {
                if (x == prevX) { ops.Add(LineOp.Insert); y--; }
                else { ops.Add(LineOp.Delete); x--; }
            }
        }
        while (x > 0 && y > 0) { ops.Add(LineOp.Equal); x--; y--; }
        ops.Reverse();
        return ops;
    }

    /// <summary>Pairs adjacent delete/insert runs and marks the differing middle of each pair.</summary>
    private static void AddEmphasis(List<DiffLine> lines)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            if (lines[i].Op != LineOp.Delete) continue;
            var delStart = i;
            while (i < lines.Count && lines[i].Op == LineOp.Delete) i++;
            var insStart = i;
            while (i < lines.Count && lines[i].Op == LineOp.Insert) i++;
            var pairs = Math.Min(insStart - delStart, i - insStart);
            for (var p = 0; p < pairs; p++)
            {
                var (o, n) = (lines[delStart + p], lines[insStart + p]);
                var (s, eo, en) = MiddleRange(o.Text, n.Text);
                lines[delStart + p] = o with { Emphasis = (s, eo) };
                lines[insStart + p] = n with { Emphasis = (s, en) };
            }
            i--;
        }
    }

    public static (int Start, int OldEnd, int NewEnd) MiddleRange(string a, string b)
    {
        var s = 0;
        while (s < a.Length && s < b.Length && a[s] == b[s]) s++;
        int ea = a.Length, eb = b.Length;
        while (ea > s && eb > s && a[ea - 1] == b[eb - 1]) { ea--; eb--; }
        return (s, ea, eb);
    }

    public static List<Hunk> ToHunks(List<DiffLine> lines, int context)
    {
        var hunks = new List<Hunk>();
        var i = 0;
        while (i < lines.Count)
        {
            while (i < lines.Count && lines[i].Op == LineOp.Equal) i++;
            if (i >= lines.Count) break;
            var start = Math.Max(0, i - context);
            var end = i;
            while (end < lines.Count)
            {
                if (lines[end].Op != LineOp.Equal) { end++; continue; }
                var run = end;
                while (run < lines.Count && lines[run].Op == LineOp.Equal) run++;
                if (run >= lines.Count || run - end > context * 2) { end = Math.Min(lines.Count, end + context); break; }
                end = run;
            }
            var slice = lines.GetRange(start, end - start);
            var oldStart = slice.FirstOrDefault(l => l.OldNo is not null)?.OldNo ?? 0;
            var newStart = slice.FirstOrDefault(l => l.NewNo is not null)?.NewNo ?? 0;
            hunks.Add(new(oldStart, slice.Count(l => l.Op != LineOp.Insert), newStart, slice.Count(l => l.Op != LineOp.Delete), slice));
            i = end;
        }
        return hunks;
    }
}
