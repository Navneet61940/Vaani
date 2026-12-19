// Owner 2026-12-15 (Live Preview): the diff of the LAST change of a file, line by line, for the left side of the preview window. The whole file is
// returned (unchanged lines too) so the window can show the file with the change highlighted in place. A code edit of the repo-fix loop is ONE exact
// replace, so after the common head and tail are removed the changed middle is small; that middle is aligned with a longest-common-subsequence table.
// When the middle is too large for a table (a file rewritten wholesale), it is shown as "all old lines removed, all new lines added": still a correct
// diff (applying it gives the new file), only not the shortest one, and the result says so (Exact = false).
namespace VAANI.Wiring.Preview;

public enum DiffKind { Same, Added, Removed }

/// <summary>One line of the diff. <see cref="OldNumber"/> / <see cref="NewNumber"/> are 1-based (0 = the line does not exist on that side).</summary>
public sealed record DiffLine(DiffKind Kind, string Text, int OldNumber, int NewNumber);

public sealed record LineDiffResult(IReadOnlyList<DiffLine> Lines, int Added, int Removed, bool Exact)
{
    /// <summary>Index (in <see cref="Lines"/>) of the first added / removed line, or -1 when nothing changed.</summary>
    public int FirstChange { get; init; } = -1;
}

public static class LineDiff
{
    /// <summary>Largest changed middle (old lines x new lines) aligned with the LCS table; larger middles are shown as removed + added.</summary>
    public const long TableCells = 4_000_000;

    public static IReadOnlyList<string> Split(string? text)
    {
        if (string.IsNullOrEmpty(text)) return Array.Empty<string>();
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        // a final newline does not make an extra empty line
        return lines.Length > 0 && lines[^1].Length == 0 ? lines[..^1] : lines;
    }

    public static LineDiffResult Compute(string? before, string? after) => Compute(Split(before), Split(after));

    public static LineDiffResult Compute(IReadOnlyList<string> a, IReadOnlyList<string> b)
    {
        var head = 0;
        while (head < a.Count && head < b.Count && string.Equals(a[head], b[head], StringComparison.Ordinal)) head++;
        var tail = 0;
        while (tail < a.Count - head && tail < b.Count - head && string.Equals(a[a.Count - 1 - tail], b[b.Count - 1 - tail], StringComparison.Ordinal)) tail++;
        var lines = new List<DiffLine>(Math.Max(a.Count, b.Count) + 8);
        for (var i = 0; i < head; i++) lines.Add(new DiffLine(DiffKind.Same, b[i], i + 1, i + 1));
        var n = a.Count - head - tail;
        var m = b.Count - head - tail;
        var exact = true;
        if (n > 0 || m > 0)
        {
            if (n > 0 && m > 0 && (long)n * m <= TableCells) Middle(a, b, head, n, m, lines);
            else
            {
                exact = n == 0 || m == 0;   // pure insertion / pure deletion is exact
                for (var i = 0; i < n; i++) lines.Add(new DiffLine(DiffKind.Removed, a[head + i], head + i + 1, 0));
                for (var j = 0; j < m; j++) lines.Add(new DiffLine(DiffKind.Added, b[head + j], 0, head + j + 1));
            }
        }
        for (var k = 0; k < tail; k++)
        {
            var ai = a.Count - tail + k; var bi = b.Count - tail + k;
            lines.Add(new DiffLine(DiffKind.Same, b[bi], ai + 1, bi + 1));
        }
        var first = lines.FindIndex(l => l.Kind != DiffKind.Same);
        return new LineDiffResult(lines, lines.Count(l => l.Kind == DiffKind.Added), lines.Count(l => l.Kind == DiffKind.Removed), exact) { FirstChange = first };
    }

    /// <summary>The changed middle aligned by the LCS table; removed lines come before the added lines that replace them.</summary>
    private static void Middle(IReadOnlyList<string> a, IReadOnlyList<string> b, int head, int n, int m, List<DiffLine> lines)
    {
        var t = new int[n + 1, m + 1];
        for (var i = n - 1; i >= 0; i--)
            for (var j = m - 1; j >= 0; j--)
                t[i, j] = string.Equals(a[head + i], b[head + j], StringComparison.Ordinal) ? t[i + 1, j + 1] + 1 : Math.Max(t[i + 1, j], t[i, j + 1]);
        int x = 0, y = 0;
        while (x < n || y < m)
        {
            if (x < n && y < m && string.Equals(a[head + x], b[head + y], StringComparison.Ordinal))
            {
                lines.Add(new DiffLine(DiffKind.Same, b[head + y], head + x + 1, head + y + 1)); x++; y++;
            }
            else if (x < n && (y >= m || t[x + 1, y] >= t[x, y + 1]))
            {
                lines.Add(new DiffLine(DiffKind.Removed, a[head + x], head + x + 1, 0)); x++;
            }
            else
            {
                lines.Add(new DiffLine(DiffKind.Added, b[head + y], 0, head + y + 1)); y++;
            }
        }
    }
}
