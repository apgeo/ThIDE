// What a diff view shows: the changed blocks of two texts, the changed words inside a changed line,
// where each side needs blank space so the two sides stay level (side by side), and the rows of the
// inline (unified) view. The view only draws this.

namespace Therion.Vcs;

/// <summary>A run of characters in one line: <see cref="Start"/> and <see cref="Length"/> in UTF-16 units.</summary>
public readonly record struct CharRange(int Start, int Length)
{
    public int End => Start + Length;
}

/// <summary>Blank space a side shows so the two sides stay level: <see cref="Lines"/> line heights
/// below line <see cref="Line"/> (0-based), or above it when <see cref="Above"/> (only for line 0).</summary>
public readonly record struct DiffSpacer(int Line, int Lines, bool Above);

/// <summary>
/// How a line takes part in a change. <see cref="Changed"/>: the line has a counterpart on the other side
/// that it was edited into (the changed words are marked inside both); <see cref="Removed"/> and
/// <see cref="Added"/>: lines only one side has. Each kind has its own colour and its own gutter sign
/// (<see cref="DiffMarks.Glyph"/>), so the kinds can be told apart without colour too.
/// </summary>
public enum DiffLineKind { Same, Changed, Removed, Added }

/// <summary>How one changed line differs: the words that changed in it (empty: the whole line).
/// On the left side the words are removed text; on the right side, added text.</summary>
public sealed record DiffLineDetail(int Line, DiffLineKind Kind, IReadOnlyList<CharRange> Words)
{
    /// <summary>A changed line whose changed words are only spaces and tabs.</summary>
    public bool WhitespaceOnly { get; init; }
}

/// <summary>One row of the inline view: a line of either side, with its line number on each side
/// (−1 where the line is not on that side).</summary>
public sealed record UnifiedRow(DiffLineKind Kind, int LeftLine, int RightLine, string Text, IReadOnlyList<CharRange> Words)
{
    /// <summary>The row is one half of an edited line (its old or its new text), not a line only one side has.</summary>
    public bool Edited { get; init; }
}

/// <summary>The non-colour signs of a diff: what the gutter shows for each kind of line.</summary>
public static class DiffMarks
{
    /// <summary>"+" added, "−" removed, "~" edited (the other side has its old or new text), "" unchanged.</summary>
    public static string Glyph(DiffLineKind kind) => kind switch
    {
        DiffLineKind.Added => "+",
        DiffLineKind.Removed => "−",
        DiffLineKind.Changed => "~",
        _ => "",
    };

    /// <summary>The colour role of a line: the kind, and for an edited line which side it is on.</summary>
    public static DiffRole LineRole(DiffLineKind kind) => kind switch
    {
        DiffLineKind.Added => DiffRole.Added,
        DiffLineKind.Removed => DiffRole.Removed,
        DiffLineKind.Changed => DiffRole.Changed,
        _ => DiffRole.None,
    };

    /// <summary>The colour role of the changed words of a line on the left (removed text) or right side (added text).</summary>
    public static DiffRole WordRole(bool leftSide) => leftSide ? DiffRole.Removed : DiffRole.Added;
}

/// <summary>The colours a diff uses: one per kind of line; changed words take the colour of what
/// happened to them (removed on the left, added on the right).</summary>
public enum DiffRole { None, Added, Removed, Changed }

/// <summary>Everything a side-by-side or inline diff view draws.</summary>
public sealed class DiffModel
{
    private DiffModel(TextDiffResult diff, Dictionary<int, DiffLineDetail> left, Dictionary<int, DiffLineDetail> right,
        IReadOnlyList<DiffSpacer> leftSpacers, IReadOnlyList<DiffSpacer> rightSpacers)
    {
        Diff = diff;
        LeftLines = left;
        RightLines = right;
        LeftSpacers = leftSpacers;
        RightSpacers = rightSpacers;
    }

    public TextDiffResult Diff { get; }
    public IReadOnlyList<DiffBlock> Blocks => Diff.Blocks;

    /// <summary>The changed lines of the left side, by line index.</summary>
    public IReadOnlyDictionary<int, DiffLineDetail> LeftLines { get; }
    /// <summary>The changed lines of the right side, by line index.</summary>
    public IReadOnlyDictionary<int, DiffLineDetail> RightLines { get; }

    public IReadOnlyList<DiffSpacer> LeftSpacers { get; }
    public IReadOnlyList<DiffSpacer> RightSpacers { get; }

    /// <summary>Lines longer than this are marked whole rather than word by word.</summary>
    public const int MaxWordDiffLineLength = 4000;

    /// <summary>Compares two texts for a diff view.</summary>
    public static DiffModel Build(string? left, string? right, int costLimit = TextDiff.DefaultCostLimit)
    {
        var diff = TextDiff.Compare(left, right, costLimit);
        var l = new Dictionary<int, DiffLineDetail>();
        var r = new Dictionary<int, DiffLineDetail>();
        var ls = new List<DiffSpacer>();
        var rs = new List<DiffSpacer>();
        foreach (var block in diff.Blocks)
        {
            var paired = Math.Min(block.LeftCount, block.RightCount);
            for (int i = 0; i < paired; i++)
            {
                var a = diff.Left.Lines[block.LeftStart + i];
                var b = diff.Right.Lines[block.RightStart + i];
                var (wa, wb) = a.Length > MaxWordDiffLineLength || b.Length > MaxWordDiffLineLength
                    ? ([], [])
                    : WordDiff.Compare(a, b);
                var blank = OnlySpaces(a, wa) && OnlySpaces(b, wb);
                l[block.LeftStart + i] = new DiffLineDetail(block.LeftStart + i, DiffLineKind.Changed, wa) { WhitespaceOnly = blank };
                r[block.RightStart + i] = new DiffLineDetail(block.RightStart + i, DiffLineKind.Changed, wb) { WhitespaceOnly = blank };
            }
            for (int i = paired; i < block.LeftCount; i++)
                l[block.LeftStart + i] = new DiffLineDetail(block.LeftStart + i, DiffLineKind.Removed, []);
            for (int i = paired; i < block.RightCount; i++)
                r[block.RightStart + i] = new DiffLineDetail(block.RightStart + i, DiffLineKind.Added, []);

            var gap = block.RightCount - block.LeftCount;
            if (gap > 0) ls.Add(Spacer(block.LeftStart, block.LeftCount, gap));
            else if (gap < 0) rs.Add(Spacer(block.RightStart, block.RightCount, -gap));
        }
        return new DiffModel(diff, l, r, ls, rs);
    }

    /// <summary>Every changed run of <paramref name="line"/> is spaces or tabs (and there is at least one).</summary>
    private static bool OnlySpaces(string line, IReadOnlyList<CharRange> words)
    {
        if (words.Count == 0) return false;
        foreach (var w in words)
            if (line.AsSpan(w.Start, Math.Min(w.Length, line.Length - w.Start)).Trim(" \t").Length > 0) return false;
        return true;
    }

    /// <summary>Space after a block that is <paramref name="count"/> lines long at <paramref name="start"/> on this side.</summary>
    private static DiffSpacer Spacer(int start, int count, int lines)
    {
        var last = start + count - 1;
        return last >= 0 ? new DiffSpacer(last, lines, Above: false) : new DiffSpacer(0, lines, Above: true);
    }

    /// <summary>The rows of the inline view: unchanged lines once, then each block's removed lines
    /// followed by its added ones.</summary>
    public IReadOnlyList<UnifiedRow> Unified()
    {
        var rows = new List<UnifiedRow>();
        var left = Diff.Left.Lines;
        var right = Diff.Right.Lines;
        int i = 0, j = 0;
        void Same(int upToLeft)
        {
            while (i < upToLeft) { rows.Add(new UnifiedRow(DiffLineKind.Same, i, j, right[j], [])); i++; j++; }
        }
        foreach (var block in Blocks)
        {
            Same(block.LeftStart);
            for (int k = 0; k < block.LeftCount; k++, i++)
            {
                var d = LeftLines.GetValueOrDefault(i);
                rows.Add(new UnifiedRow(DiffLineKind.Removed, i, -1, left[i], d?.Words ?? []) { Edited = d?.Kind == DiffLineKind.Changed });
            }
            for (int k = 0; k < block.RightCount; k++, j++)
            {
                var d = RightLines.GetValueOrDefault(j);
                rows.Add(new UnifiedRow(DiffLineKind.Added, -1, j, right[j], d?.Words ?? []) { Edited = d?.Kind == DiffLineKind.Changed });
            }
        }
        Same(left.Length);
        return rows;
    }

    /// <summary>
    /// Where each line of one side starts, counted in rows of the level view: a line takes one row plus
    /// the rows of blank space shown with it. The last entry is the side's total row count. Both sides
    /// have the same total, so a row on one side is the same height on the other.
    /// </summary>
    public int[] RowStarts(bool left)
    {
        var lines = (left ? Diff.Left : Diff.Right).Count;
        var extra = new int[lines];
        foreach (var s in left ? LeftSpacers : RightSpacers)
            if (s.Line >= 0 && s.Line < lines) extra[s.Line] += s.Lines;
        var starts = new int[lines + 1];
        for (int i = 0; i < lines; i++) starts[i + 1] = starts[i] + 1 + extra[i];
        return starts;
    }

    /// <summary>The line (0-based) whose rows hold <paramref name="row"/>, in <paramref name="rowStarts"/>.</summary>
    public static int LineAtRow(int[] rowStarts, double row)
    {
        int lo = 0, hi = rowStarts.Length - 2;
        if (hi < 0) return 0;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) / 2;
            if (rowStarts[mid] <= row) lo = mid; else hi = mid - 1;
        }
        return lo;
    }

    /// <summary>The block index whose lines on the right side are at or after <paramref name="rightLine"/>
    /// (−1: none), for "next change".</summary>
    public int NextBlock(int rightLine, bool onLeft = false)
    {
        for (int k = 0; k < Blocks.Count; k++)
        {
            var start = onLeft ? Blocks[k].LeftStart : Blocks[k].RightStart;
            if (start > rightLine) return k;
        }
        return -1;
    }

    /// <summary>The last block that starts before <paramref name="rightLine"/> (−1: none), for "previous change".</summary>
    public int PreviousBlock(int rightLine, bool onLeft = false)
    {
        for (int k = Blocks.Count - 1; k >= 0; k--)
        {
            var start = onLeft ? Blocks[k].LeftStart : Blocks[k].RightStart;
            if (start < rightLine) return k;
        }
        return -1;
    }
}

/// <summary>The words that differ between two versions of one line.</summary>
public static class WordDiff
{
    /// <summary>
    /// The changed runs of <paramref name="left"/> and of <paramref name="right"/>. Words are runs of
    /// letters and digits (and _ . - inside numbers and names such as 1.25 or st-3), runs of spaces,
    /// and single other characters. Changed runs with only spaces between them are joined.
    /// </summary>
    public static (IReadOnlyList<CharRange> Left, IReadOnlyList<CharRange> Right) Compare(string left, string right)
    {
        if (left == right) return ([], []);
        var lt = Tokens(left);
        var rt = Tokens(right);
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        int[] Ids(string text, List<CharRange> tokens)
        {
            var result = new int[tokens.Count];
            for (int i = 0; i < tokens.Count; i++)
            {
                var s = text.Substring(tokens[i].Start, tokens[i].Length);
                if (!ids.TryGetValue(s, out var id)) ids[s] = id = ids.Count;
                result[i] = id;
            }
            return result;
        }
        var blocks = TextDiff.Sequences(Ids(left, lt), Ids(right, rt), out _, 512);
        var l = new List<CharRange>();
        var r = new List<CharRange>();
        foreach (var b in blocks)
        {
            if (b.LeftCount > 0) Add(l, new CharRange(lt[b.LeftStart].Start, lt[b.LeftEnd - 1].End - lt[b.LeftStart].Start));
            if (b.RightCount > 0) Add(r, new CharRange(rt[b.RightStart].Start, rt[b.RightEnd - 1].End - rt[b.RightStart].Start));
        }
        return (JoinAcrossSpaces(left, l), JoinAcrossSpaces(right, r));
    }

    /// <summary>Changed runs with only spaces between them read as one change.</summary>
    private static IReadOnlyList<CharRange> JoinAcrossSpaces(string text, List<CharRange> ranges)
    {
        for (int i = ranges.Count - 1; i > 0; i--)
        {
            var gapStart = ranges[i - 1].End;
            var gap = text.AsSpan(gapStart, ranges[i].Start - gapStart);
            if (gap.Length > 0 && gap.Trim(" \t").Length > 0) continue;
            ranges[i - 1] = new CharRange(ranges[i - 1].Start, ranges[i].End - ranges[i - 1].Start);
            ranges.RemoveAt(i);
        }
        return ranges;
    }

    private static void Add(List<CharRange> list, CharRange range)
    {
        if (list.Count > 0 && list[^1].End == range.Start) list[^1] = new CharRange(list[^1].Start, list[^1].Length + range.Length);
        else list.Add(range);
    }

    /// <summary>Splits a line into words, space runs and single other characters.</summary>
    public static List<CharRange> Tokens(string text)
    {
        var tokens = new List<CharRange>();
        int i = 0;
        while (i < text.Length)
        {
            int start = i;
            var c = text[i];
            if (char.IsLetterOrDigit(c) || c == '_')
            {
                i++;
                while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_'
                       || ((text[i] == '.' || text[i] == '-') && i + 1 < text.Length && char.IsLetterOrDigit(text[i + 1]))))
                    i++;
            }
            else if (c == ' ' || c == '\t')
            {
                while (i < text.Length && (text[i] == ' ' || text[i] == '\t')) i++;
            }
            else if (char.IsHighSurrogate(c) && i + 1 < text.Length && char.IsLowSurrogate(text[i + 1])) i += 2;
            else i++;
            tokens.Add(new CharRange(start, i - start));
        }
        return tokens;
    }
}
