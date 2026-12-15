// Which lines differ between two versions of a text: Myers' O(ND) difference algorithm in linear
// space (the "middle snake" divide and conquer), on lines turned into numbers first so each comparison
// is one integer compare. The common head and tail are set aside before the search, and a part whose
// search runs past a cost limit is given up as one replaced block, so two unrelated large files still
// compare in bounded time.
//
// Lines are compared without their line ending: a file whose line endings alone changed (CRLF to LF)
// shows no changed line, and the result says the endings differ.

namespace Therion.Vcs;

/// <summary>
/// One place where the two sides differ: <see cref="LeftCount"/> lines from <see cref="LeftStart"/> on
/// the left became <see cref="RightCount"/> lines from <see cref="RightStart"/> on the right (0-based).
/// A count of 0 is a pure insertion or deletion, positioned before that line index.
/// </summary>
public readonly record struct DiffBlock(int LeftStart, int LeftCount, int RightStart, int RightCount)
{
    public int LeftEnd => LeftStart + LeftCount;
    public int RightEnd => RightStart + RightCount;
    public bool IsInsertion => LeftCount == 0;
    public bool IsDeletion => RightCount == 0;
}

/// <summary>The lines of a text, without their line endings, and which endings it used.</summary>
public sealed class TextLines
{
    private TextLines(string[] lines, string newLine, bool mixed)
    {
        Lines = lines;
        NewLine = newLine;
        MixedEndings = mixed;
    }

    /// <summary>The lines; text after the last line ending is a last (possibly empty) line.</summary>
    public string[] Lines { get; }

    /// <summary>The first line ending used ("\n" when there is none).</summary>
    public string NewLine { get; }

    /// <summary>More than one kind of line ending is used.</summary>
    public bool MixedEndings { get; }

    public int Count => Lines.Length;

    /// <summary>Splits on \r\n, \n or \r.</summary>
    public static TextLines Split(string? text)
    {
        text ??= "";
        var lines = new List<string>();
        string? first = null;
        var mixed = false;
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c != '\n' && c != '\r') continue;
            var eol = c == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? "\r\n" : c == '\r' ? "\r" : "\n";
            lines.Add(text.Substring(start, i - start));
            if (first is null) first = eol;
            else if (first != eol) mixed = true;
            i += eol.Length - 1;
            start = i + 1;
        }
        lines.Add(text.Substring(start));
        return new TextLines(lines.ToArray(), first ?? "\n", mixed);
    }
}

/// <summary>The differences between two texts, line by line.</summary>
public sealed class TextDiffResult
{
    public TextDiffResult(TextLines left, TextLines right, IReadOnlyList<DiffBlock> blocks, bool gaveUp)
    {
        Left = left;
        Right = right;
        Blocks = blocks;
        GaveUp = gaveUp;
    }

    public TextLines Left { get; }
    public TextLines Right { get; }

    /// <summary>The changed places, in order.</summary>
    public IReadOnlyList<DiffBlock> Blocks { get; }

    /// <summary>Some part was too costly to match line by line and is shown as one replaced block.</summary>
    public bool GaveUp { get; }

    public bool Identical => Blocks.Count == 0;

    /// <summary>The texts use different line endings (only these may differ when <see cref="Identical"/>).</summary>
    public bool LineEndingsDiffer => Left.NewLine != Right.NewLine || Left.MixedEndings != Right.MixedEndings;
}

public static class TextDiff
{
    /// <summary>
    /// The search of one part gives up past this many differences (D in Myers' terms) and reports the
    /// part as replaced. Bounds the work at about (N+M)·limit comparisons.
    /// </summary>
    public const int DefaultCostLimit = 4096;

    /// <summary>Compares two texts line by line.</summary>
    public static TextDiffResult Compare(string? left, string? right, int costLimit = DefaultCostLimit)
    {
        var l = TextLines.Split(left);
        var r = TextLines.Split(right);
        var blocks = Lines(l.Lines, r.Lines, out var gaveUp, costLimit);
        return new TextDiffResult(l, r, blocks, gaveUp);
    }

    /// <summary>The changed places between two lists of lines.</summary>
    public static IReadOnlyList<DiffBlock> Lines(IReadOnlyList<string> left, IReadOnlyList<string> right, int costLimit = DefaultCostLimit) =>
        Lines(left, right, out _, costLimit);

    /// <inheritdoc cref="Lines(IReadOnlyList{string}, IReadOnlyList{string}, int)"/>
    public static IReadOnlyList<DiffBlock> Lines(IReadOnlyList<string> left, IReadOnlyList<string> right, out bool gaveUp, int costLimit = DefaultCostLimit)
    {
        // Each distinct line gets a number; the search then compares numbers.
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        int Id(string s)
        {
            if (!ids.TryGetValue(s, out var id)) ids[s] = id = ids.Count;
            return id;
        }
        var a = new int[left.Count];
        for (int i = 0; i < a.Length; i++) a[i] = Id(left[i]);
        var b = new int[right.Count];
        for (int i = 0; i < b.Length; i++) b[i] = Id(right[i]);
        return Sequences(a, b, out gaveUp, costLimit);
    }

    /// <summary>The changed places between two sequences of numbers (lines, words).</summary>
    public static IReadOnlyList<DiffBlock> Sequences(int[] a, int[] b, out bool gaveUp, int costLimit = DefaultCostLimit)
    {
        var search = new MyersSearch(a, b, Math.Max(1, costLimit));
        search.Run();
        gaveUp = search.GaveUp;
        return search.Blocks();
    }

    /// <summary>Linear-space Myers: marks the lines only on one side, then joins them into blocks.</summary>
    private sealed class MyersSearch
    {
        private readonly int[] _a;
        private readonly int[] _b;
        private readonly bool[] _aChanged;
        private readonly bool[] _bChanged;
        private readonly int _limit;
        private bool _tooCostly;
        private int[] _forward = [];
        private int[] _backward = [];

        public MyersSearch(int[] a, int[] b, int limit)
        {
            _a = a;
            _b = b;
            _aChanged = new bool[a.Length];
            _bChanged = new bool[b.Length];
            _limit = limit;
        }

        public bool GaveUp { get; private set; }

        public void Run()
        {
            var size = _a.Length + _b.Length + 3;
            _forward = new int[2 * size + 1];
            _backward = new int[2 * size + 1];
            // Explicit stack: deep recursion on long inputs could overflow.
            var stack = new Stack<(int A0, int A1, int B0, int B1)>();
            stack.Push((0, _a.Length, 0, _b.Length));
            while (stack.Count > 0)
            {
                var (a0, a1, b0, b1) = stack.Pop();
                // Common head and tail.
                while (a0 < a1 && b0 < b1 && _a[a0] == _b[b0]) { a0++; b0++; }
                while (a0 < a1 && b0 < b1 && _a[a1 - 1] == _b[b1 - 1]) { a1--; b1--; }
                if (a0 == a1)
                {
                    for (int j = b0; j < b1; j++) _bChanged[j] = true;
                    continue;
                }
                if (b0 == b1)
                {
                    for (int i = a0; i < a1; i++) _aChanged[i] = true;
                    continue;
                }
                if (MiddleSnake(a0, a1, b0, b1) is not { } snake)
                {
                    // No line in common, or too costly: the whole part counts as replaced.
                    if (_tooCostly) GaveUp = true;
                    for (int i = a0; i < a1; i++) _aChanged[i] = true;
                    for (int j = b0; j < b1; j++) _bChanged[j] = true;
                    continue;
                }
                var (x, y) = snake;
                stack.Push((x, a1, y, b1));
                stack.Push((a0, x, b0, y));
            }
        }

        /// <summary>
        /// A point on an optimal path through the part (the end of the middle snake), splitting it in
        /// two smaller parts; null when the part needs more than the cost limit. Forward and backward
        /// searches run until they overlap; paths that leave the grid stop being extended.
        /// </summary>
        private (int X, int Y)? MiddleSnake(int a0, int a1, int b0, int b1)
        {
            _tooCostly = false;
            int n = a1 - a0, m = b1 - b0;
            int maxD = (n + m + 1) / 2;
            int vOffset = maxD;
            int vLength = 2 * maxD + 2;
            if (_forward.Length < vLength) { _forward = new int[vLength]; _backward = new int[vLength]; }
            var v1 = _forward;
            var v2 = _backward;
            Array.Fill(v1, -1, 0, vLength);
            Array.Fill(v2, -1, 0, vLength);
            v1[vOffset + 1] = 0;
            v2[vOffset + 1] = 0;
            int delta = n - m;
            bool front = (delta & 1) != 0;
            int k1start = 0, k1end = 0, k2start = 0, k2end = 0;
            for (int d = 0; d < maxD; d++)
            {
                if (d > _limit) { _tooCostly = true; return null; }
                for (int k1 = -d + k1start; k1 <= d - k1end; k1 += 2)
                {
                    int k1Offset = vOffset + k1;
                    int x1 = k1 == -d || (k1 != d && v1[k1Offset - 1] < v1[k1Offset + 1]) ? v1[k1Offset + 1] : v1[k1Offset - 1] + 1;
                    int y1 = x1 - k1;
                    while (x1 < n && y1 < m && _a[a0 + x1] == _b[b0 + y1]) { x1++; y1++; }
                    v1[k1Offset] = x1;
                    if (x1 > n) k1end += 2;          // off the right edge
                    else if (y1 > m) k1start += 2;   // off the bottom edge
                    else if (front)
                    {
                        int k2Offset = vOffset + delta - k1;
                        if (k2Offset >= 0 && k2Offset < vLength && v2[k2Offset] != -1 && x1 >= n - v2[k2Offset])
                            return Split(a0, b0, n, m, x1, y1);
                    }
                }
                for (int k2 = -d + k2start; k2 <= d - k2end; k2 += 2)
                {
                    int k2Offset = vOffset + k2;
                    int x2 = k2 == -d || (k2 != d && v2[k2Offset - 1] < v2[k2Offset + 1]) ? v2[k2Offset + 1] : v2[k2Offset - 1] + 1;
                    int y2 = x2 - k2;
                    while (x2 < n && y2 < m && _a[a1 - 1 - x2] == _b[b1 - 1 - y2]) { x2++; y2++; }
                    v2[k2Offset] = x2;
                    if (x2 > n) k2end += 2;
                    else if (y2 > m) k2start += 2;
                    else if (!front)
                    {
                        int k1Offset = vOffset + delta - k2;
                        if (k1Offset >= 0 && k1Offset < vLength && v1[k1Offset] != -1)
                        {
                            int x1 = v1[k1Offset];
                            int y1 = vOffset + x1 - k1Offset;
                            if (x1 >= n - x2) return Split(a0, b0, n, m, x1, y1);
                        }
                    }
                }
            }
            return null;   // no overlap found: treat the part as replaced
        }

        /// <summary>The split point, made safe: a corner would not make the part smaller.</summary>
        private static (int X, int Y) Split(int a0, int b0, int n, int m, int x, int y)
        {
            if ((x > 0 || y > 0) && (x < n || y < m)) return (a0 + x, b0 + y);
            // Only at a corner: any inner point still makes progress (the part has a line on each side).
            return (a0 + 1, b0);
        }

        /// <summary>Joins the marked lines into blocks.</summary>
        public IReadOnlyList<DiffBlock> Blocks()
        {
            var blocks = new List<DiffBlock>();
            int i = 0, j = 0;
            while (i < _a.Length || j < _b.Length)
            {
                if (i < _a.Length && j < _b.Length && !_aChanged[i] && !_bChanged[j]) { i++; j++; continue; }
                int si = i, sj = j;
                while (i < _a.Length && _aChanged[i]) i++;
                while (j < _b.Length && _bChanged[j]) j++;
                if (i == si && j == sj)
                {
                    // Unmarked on one side only at the end: cannot happen for a valid marking.
                    if (i < _a.Length) i++;
                    if (j < _b.Length) j++;
                    continue;
                }
                blocks.Add(new DiffBlock(si, i - si, sj, j - sj));
            }
            return blocks;
        }
    }
}
