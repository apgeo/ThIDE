// Moving between the changes of a file: which one comes next (or before) a line, wrapping around at
// either end. Pure arithmetic over the changes' line spans; the Mapiah link feeds it the spans of the
// git layer it last sent and shows the result.

namespace Therion.Build.Git;

/// <summary>The lines one change covers (1-based, inclusive).</summary>
public readonly record struct ChangeSpan(int First, int Last);

/// <summary>The change a step lands on: its place in the list (0-based) and how many there are.</summary>
public readonly record struct ChangeStep(int Index, int Count, ChangeSpan Span)
{
    /// <summary>"3 / 11": the 1-based place and the total.</summary>
    public string Position => $"{Index + 1} / {Count}";
}

public static class GitChangeNavigator
{
    /// <summary>
    /// The next (<paramref name="forward"/>) or previous change from <paramref name="line"/>: the first change
    /// starting after it, or the last starting before it, wrapping around. Without a position (null) the
    /// first or last change. Null when there are no changes. The spans may come in any order.
    /// </summary>
    public static ChangeStep? Step(IEnumerable<ChangeSpan> changes, int? line, bool forward)
    {
        var sorted = changes.OrderBy(c => c.First).ThenBy(c => c.Last).ToList();
        if (sorted.Count == 0) return null;
        int index;
        if (line is not { } at) index = forward ? 0 : sorted.Count - 1;
        else if (forward)
        {
            index = sorted.FindIndex(c => c.First > at);
            if (index < 0) index = 0;
        }
        else
        {
            index = sorted.FindLastIndex(c => c.First < at);
            if (index < 0) index = sorted.Count - 1;
        }
        return new ChangeStep(index, sorted.Count, sorted[index]);
    }
}
