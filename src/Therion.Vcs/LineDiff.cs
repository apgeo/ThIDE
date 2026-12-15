// Which lines differ between two versions of a text, for a view that highlights them (the three-pane
// merge comparison). The matching is TextDiff's, so a line inserted near the top marks that one line
// rather than everything below it.

namespace Therion.Vcs;

public static class LineDiff
{
    /// <summary>Splits on \n, \r\n or \r.</summary>
    public static string[] Lines(string text) => TextLines.Split(text).Lines;

    /// <summary>The indices of the lines only in <paramref name="left"/>, and those only in <paramref name="right"/>.</summary>
    public static (HashSet<int> Left, HashSet<int> Right) Changed(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        var l = new HashSet<int>();
        var r = new HashSet<int>();
        foreach (var b in TextDiff.Lines(left, right))
        {
            for (int i = 0; i < b.LeftCount; i++) l.Add(b.LeftStart + i);
            for (int j = 0; j < b.RightCount; j++) r.Add(b.RightStart + j);
        }
        return (l, r);
    }
}
