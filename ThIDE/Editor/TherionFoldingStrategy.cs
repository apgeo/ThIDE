// Computes foldable regions for Therion's block commands (survey…endsurvey,
// centreline…endcentreline, scrap…endscrap, map, line, area, group, and the
// .thconfig layout…endlayout block). Driven purely off the document text so it
// can run on every (debounced) change.
//
// Closing keywords are matched to the innermost matching opener: an "end*" token
// only closes a block whose keyword it names. That keeps unrelated end* tokens —
// e.g. metapost 'endcode'/'enddef;' nested inside a layout block — from
// prematurely closing the enclosing fold.

using System;
using System.Collections.Generic;
using AvaloniaEdit.Document;
using AvaloniaEdit.Folding;
using Therion.Syntax.Directives;

namespace ThIDE.Editor;

internal static class TherionFoldingStrategy
{
    private static readonly HashSet<string> BlockStarts = new(StringComparer.OrdinalIgnoreCase)
    {
        "survey", "centreline", "centerline", "scrap", "map", "line", "area", "group", "layout", "lookup",
        "surface", "scan", "comment",
    };

    public static List<NewFolding> CreateFoldings(TextDocument document) =>
        CreateFoldings(TextLines.Split(document.Text));

    /// <summary>The foldings of a text snapshot; pure, so it can run off the UI thread.</summary>
    public static List<NewFolding> CreateFoldings(TextLines lines)
    {
        var result = new List<NewFolding>();
        var open = new Stack<(int Offset, string Name, string Keyword)>();

        for (int i = 0; i < lines.Count; i++)
        {
            var text = lines[i];
            var first = FirstWord(text);
            if (first.Length == 0) continue;

            int offset = lines.Offset(i);
            if (BlockStarts.Contains(first))
            {
                open.Push((offset, Collapse(text), Normalize(first)));
            }
            else if (open.Count > 0 && IsEndKeyword(first, out var closes) &&
                     string.Equals(open.Peek().Keyword, closes, StringComparison.OrdinalIgnoreCase))
            {
                var start = open.Pop();
                int end = offset + lines.Length(i);
                if (end > start.Offset)
                    result.Add(new NewFolding(start.Offset, end) { Name = start.Name });
            }
        }

        // Application `#@region … #@endregion` blocks fold independently of Therion blocks.
        foreach (var region in DirectiveScanner.Scan(lines.Text).FoldableRegions())
        {
            if (region.EndOffset > region.StartOffset)
                result.Add(new NewFolding(region.StartOffset, region.EndOffset)
                {
                    Name = string.IsNullOrEmpty(region.Title) ? "#@region" : region.Title,
                });
        }

        // FoldingManager requires foldings ordered by start offset.
        result.Sort((a, b) => a.StartOffset.CompareTo(b.StartOffset));
        return result;
    }

    /// <summary>
    /// True when <paramref name="current"/> (the foldings shown) already matches <paramref name="next"/>
    /// in range and name, so applying <paramref name="next"/> would change nothing.
    /// </summary>
    public static bool SameFoldings(IEnumerable<(int Start, int End, string? Name)> current, IReadOnlyList<NewFolding> next)
    {
        var a = new List<(int Start, int End, string? Name)>(next.Count);
        foreach (var c in current)
        {
            if (a.Count == next.Count) return false;
            a.Add(c);
        }
        if (a.Count != next.Count) return false;
        var b = new List<(int Start, int End, string? Name)>(next.Count);
        foreach (var f in next) b.Add((f.StartOffset, f.EndOffset, f.Name));
        Comparison<(int Start, int End, string? Name)> byRange = (x, y) =>
            x.Start != y.Start ? x.Start.CompareTo(y.Start)
            : x.End != y.End ? x.End.CompareTo(y.End)
            : string.CompareOrdinal(x.Name, y.Name);
        a.Sort(byRange);
        b.Sort(byRange);
        for (int i = 0; i < a.Count; i++)
            if (a[i].Start != b[i].Start || a[i].End != b[i].End || !string.Equals(a[i].Name, b[i].Name, StringComparison.Ordinal))
                return false;
        return true;
    }

    /// <summary>True for an <c>end…</c> token; <paramref name="closes"/> is the block keyword it closes.</summary>
    private static bool IsEndKeyword(string word, out string closes)
    {
        closes = string.Empty;
        if (word.Length <= 3 || !word.StartsWith("end", StringComparison.OrdinalIgnoreCase)) return false;
        var rest = word.Substring(3);
        int n = 0;
        while (n < rest.Length && char.IsLetter(rest[n])) n++; // strip trailing punctuation (e.g. 'enddef;')
        closes = Normalize(rest.Substring(0, n));
        return closes.Length > 0;
    }

    // centerline/centreline are interchangeable; normalize so a block opened with
    // one alias can be closed by the other.
    private static string Normalize(string keyword) =>
        string.Equals(keyword, "centerline", StringComparison.OrdinalIgnoreCase)
            ? "centreline"
            : keyword.ToLowerInvariant();

    private static string FirstWord(string text)
    {
        int i = 0;
        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
        int start = i;
        while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
        return text.Substring(start, i - start);
    }

    private static string Collapse(string lineText)
    {
        var t = lineText.Trim();
        return t.Length <= 60 ? t : t[..57] + "…";
    }
}
