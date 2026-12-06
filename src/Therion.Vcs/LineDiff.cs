// Which lines differ between two versions of a text, for a side-by-side view that highlights them.
// A longest-common-subsequence match, so a line inserted near the top marks that one line rather than
// everything below it.

namespace Therion.Vcs;

public static class LineDiff
{
    /// <summary>Above this many cells (left lines × right lines, after the common head and tail are
    /// set aside) the middle is compared line by line instead, to bound time and memory.</summary>
    public const long MaxCells = 4_000_000;

    /// <summary>Splits on \n, \r\n or \r.</summary>
    public static string[] Lines(string text) =>
        (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

    /// <summary>The indices of the lines only in <paramref name="left"/>, and those only in <paramref name="right"/>.</summary>
    public static (HashSet<int> Left, HashSet<int> Right) Changed(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        var l = new HashSet<int>();
        var r = new HashSet<int>();
        int head = 0;
        while (head < left.Count && head < right.Count && left[head] == right[head]) head++;
        int tail = 0;
        while (tail < left.Count - head && tail < right.Count - head
               && left[left.Count - 1 - tail] == right[right.Count - 1 - tail]) tail++;

        int n = left.Count - head - tail, m = right.Count - head - tail;
        if (n == 0 || m == 0 || (long)n * m > MaxCells)
        {
            // Nothing to match against, or too big to match: compare position by position.
            for (int i = 0; i < Math.Max(n, m); i++)
            {
                bool same = i < n && i < m && left[head + i] == right[head + i];
                if (same) continue;
                if (i < n) l.Add(head + i);
                if (i < m) r.Add(head + i);
            }
            return (l, r);
        }

        // lcs[i, j]: the longest common subsequence of left[head+i..] and right[head+j..].
        var lcs = new int[n + 1, m + 1];
        for (int i = n - 1; i >= 0; i--)
            for (int j = m - 1; j >= 0; j--)
                lcs[i, j] = left[head + i] == right[head + j] ? lcs[i + 1, j + 1] + 1 : Math.Max(lcs[i + 1, j], lcs[i, j + 1]);

        int a = 0, b = 0;
        while (a < n && b < m)
        {
            if (left[head + a] == right[head + b]) { a++; b++; }
            else if (lcs[a + 1, b] >= lcs[a, b + 1]) l.Add(head + a++);
            else r.Add(head + b++);
        }
        for (; a < n; a++) l.Add(head + a);
        for (; b < m; b++) r.Add(head + b);
        return (l, r);
    }
}
