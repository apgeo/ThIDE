// The editor's change markers: which lines of the text being edited were added or changed since the
// last commit, and where lines were deleted; and the edit that puts one such change back as it was in
// the last commit.

namespace Therion.Vcs;

public enum LineChangeKind { Added, Modified, Deleted }

/// <summary>
/// One change against the last commit. <see cref="Line"/> and <see cref="Count"/> are the lines of the
/// current text (0-based; a deletion has Count 0 and sits before <see cref="Line"/>);
/// <see cref="OldLine"/> and <see cref="OldCount"/> are the lines it replaced in the last commit.
/// </summary>
public sealed record LineChange(LineChangeKind Kind, int Line, int Count, int OldLine, int OldCount, IReadOnlyList<string> OldLines)
{
    /// <summary>Whether a line (0-based) of the current text carries this change's marker. A deletion
    /// is marked on the line after it (or the last line, at the end).</summary>
    public bool Covers(int line, int lineCount) => Kind == LineChangeKind.Deleted
        ? line == Math.Min(Line, Math.Max(0, lineCount - 1))
        : line >= Line && line < Line + Count;
}

/// <summary>A text edit: <see cref="Length"/> characters at <see cref="Offset"/> become <see cref="Text"/>.</summary>
public readonly record struct LineEdit(int Offset, int Length, string Text);

public static class LineChanges
{
    /// <summary>The changes of <paramref name="current"/> against <paramref name="committed"/>.</summary>
    public static IReadOnlyList<LineChange> Compute(string? committed, string? current, int costLimit = TextDiff.DefaultCostLimit)
    {
        var diff = TextDiff.Compare(committed, current, costLimit);
        var old = diff.Left.Lines;
        var list = new List<LineChange>(diff.Blocks.Count);
        foreach (var b in diff.Blocks)
        {
            var kind = b.LeftCount == 0 ? LineChangeKind.Added : b.RightCount == 0 ? LineChangeKind.Deleted : LineChangeKind.Modified;
            list.Add(new LineChange(kind, b.RightStart, b.RightCount, b.LeftStart, b.LeftCount, old.AsSpan(b.LeftStart, b.LeftCount).ToArray()));
        }
        return list;
    }

    /// <summary>The change whose marker is on <paramref name="line"/> (0-based), or null.</summary>
    public static LineChange? At(IReadOnlyList<LineChange> changes, int line, int lineCount)
    {
        foreach (var c in changes)
            if (c.Covers(line, lineCount)) return c;
        return null;
    }

    /// <summary>The line (0-based) a change's marker is on: its first line, or the line after a deletion.</summary>
    public static int MarkerLine(LineChange change, int lineCount) =>
        Math.Clamp(change.Line, 0, Math.Max(0, lineCount - 1));

    /// <summary>
    /// The next change after <paramref name="line"/> (0-based), or the previous one before it when
    /// <paramref name="forward"/> is false; past the last (first) one it starts again at the other end.
    /// A change covering <paramref name="line"/> itself is skipped. Null when there are none.
    /// </summary>
    public static LineChange? Next(IReadOnlyList<LineChange> changes, int line, int lineCount, bool forward)
    {
        if (changes.Count == 0) return null;
        var ordered = changes.OrderBy(c => MarkerLine(c, lineCount)).ThenBy(c => c.Kind == LineChangeKind.Deleted ? 0 : 1).ToList();
        var current = At(ordered, line, lineCount);
        if (forward)
        {
            foreach (var c in ordered)
                if (!ReferenceEquals(c, current) && MarkerLine(c, lineCount) > line) return c;
            return ordered[0];
        }
        for (int i = ordered.Count - 1; i >= 0; i--)
        {
            var c = ordered[i];
            if (ReferenceEquals(c, current)) continue;
            var start = MarkerLine(c, lineCount);
            if (start < line && !(current is not null && start >= MarkerLine(current, lineCount))) return c;
        }
        return ordered[^1];
    }

    /// <summary>
    /// The edit of <paramref name="current"/> that puts <paramref name="change"/> back as the last commit
    /// had it: its lines are replaced by the old ones, written with the text's own line ending. Lines
    /// around it, and their endings, are left as they are.
    /// </summary>
    public static LineEdit RevertEdit(string current, LineChange change)
    {
        current ??= "";
        var lines = LineStarts(current, out var newLine);
        int count = lines.Count;   // number of lines; the last has no line ending
        int start = Math.Clamp(change.Line, 0, count);
        int end = Math.Clamp(change.Line + change.Count, start, count);
        var old = change.OldLines;

        if (end > start)
        {
            if (end < count)
            {
                // Whole lines with their endings, followed by more lines.
                int from = lines[start].Start, to = lines[end].Start;
                return new LineEdit(from, to - from, string.Concat(old.Select(l => l + newLine)));
            }
            // Up to the end of the text (the last line has no ending).
            if (old.Count > 0)
                return new LineEdit(lines[start].Start, current.Length - lines[start].Start, string.Join(newLine, old));
            if (start > 0)
            {
                // Nothing comes back: the ending of the line before goes too.
                int from = lines[start - 1].ContentEnd;
                return new LineEdit(from, current.Length - from, "");
            }
            return new LineEdit(0, current.Length, "");
        }

        // A deletion: the old lines come back before line `start`.
        if (old.Count == 0) return new LineEdit(lines[Math.Min(start, count - 1)].Start, 0, "");
        if (start < count) return new LineEdit(lines[start].Start, 0, string.Concat(old.Select(l => l + newLine)));
        return new LineEdit(current.Length, 0, string.Concat(old.Select(l => newLine + l)));
    }

    private readonly record struct LineSpan(int Start, int ContentEnd);

    /// <summary>Where each line starts and where its content ends; the text's first line ending.</summary>
    private static List<LineSpan> LineStarts(string text, out string newLine)
    {
        var list = new List<LineSpan>();
        string? first = null;
        int start = 0;
        for (int i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (c != '\n' && c != '\r') continue;
            var len = c == '\r' && i + 1 < text.Length && text[i + 1] == '\n' ? 2 : 1;
            first ??= text.Substring(i, len);
            list.Add(new LineSpan(start, i));
            i += len - 1;
            start = i + 1;
        }
        list.Add(new LineSpan(start, text.Length));
        newLine = first ?? "\n";
        return list;
    }
}
