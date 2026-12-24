// Shared Therion block-structure analysis (survey…endsurvey, scrap…endscrap, line…endline, …).
// Pure text analysis so it runs on every debounced change. Reused by the matching-terminator
//, smart-Enter, document-outline and sticky-scroll features.

using System;
using System.Collections.Generic;
using System.Linq;
using AvaloniaEdit.Document;

namespace ThIDE.Editor;

internal static class TherionBlocks
{
    /// <summary>Canonical block keyword → the <c>end…</c> keyword it expects.</summary>
    public static readonly IReadOnlyDictionary<string, string> Closers =
        Therion.Workspace.Formatting.TherionReindenter.BlockKeywords
            .ToDictionary(k => k, k => "end" + k, StringComparer.OrdinalIgnoreCase);

    /// <summary>The canonical block type for a first word, or null when it isn't a block opener.</summary>
    public static string? OpenerType(string firstWord)
    {
        var n = Normalize(firstWord);
        return Closers.ContainsKey(n) ? n : null;
    }

    /// <summary>The block type an <c>end…</c> word closes, or null. e.g. <c>endsurvey</c> → <c>survey</c>.</summary>
    public static string? CloserType(string firstWord)
    {
        if (firstWord.Length <= 3 || !firstWord.StartsWith("end", StringComparison.OrdinalIgnoreCase)) return null;
        int n = 3;
        while (n < firstWord.Length && char.IsLetter(firstWord[n])) n++; // strip trailing punctuation
        var rest = Normalize(firstWord.Substring(3, n - 3));
        return Closers.ContainsKey(rest) ? rest : null;
    }

    /// <summary>The <c>end…</c> keyword that closes <paramref name="type"/> (canonical).</summary>
    public static string CloserFor(string type) => Closers.TryGetValue(type, out var c) ? c : "end" + type;

    // centerline/centreline (and their end forms) are interchangeable in Therion.
    public static string Normalize(string keyword) =>
        string.Equals(keyword, "centerline", StringComparison.OrdinalIgnoreCase) ? "centreline" :
        string.Equals(keyword, "endcenterline", StringComparison.OrdinalIgnoreCase) ? "endcentreline" :
        keyword.ToLowerInvariant();

    public static string FirstWord(string text)
    {
        int i = 0;
        while (i < text.Length && char.IsWhiteSpace(text[i])) i++;
        int start = i;
        while (i < text.Length && !char.IsWhiteSpace(text[i])) i++;
        return text.Substring(start, i - start);
    }

    /// <summary>Leading whitespace (spaces/tabs) of a line.</summary>
    public static string LeadingWhitespace(string text)
    {
        int i = 0;
        while (i < text.Length && (text[i] == ' ' || text[i] == '\t')) i++;
        return text.Substring(0, i);
    }

    /// <summary>
    /// True when the line opens a block. For <c>source</c> only a bare <c>source</c> line opens a
    /// block (the thconfig <c>source…endsource</c>); <c>source &lt;file&gt;</c> is a plain command.
    /// </summary>
    public static bool IsBlockOpenerLine(string lineText, out string type)
    {
        type = string.Empty;
        var fw = FirstWord(lineText);
        var t = OpenerType(fw);
        if (t is null) return false;
        if (t == "source" && lineText.Trim().Length > "source".Length) return false;
        type = t;
        return true;
    }

    /// <summary>
    /// Pairs block openers with their closers by 1-based line number (both directions),
    /// tolerant of malformed nesting (an <c>end…</c> closes the innermost block it names).
    /// </summary>
    public static Dictionary<int, int> BuildPairs(TextDocument document) =>
        BlockStructure.Build(new DocumentLineTexts(document)).Pairs;

    /// <summary>The editor breadcrumb for a caret line: <paramref name="fileLabel"/> (pointing at line 1)
    /// followed by each block opener enclosing the line, outermost first. Never empty.</summary>
    public static List<(string Label, int Line)> BreadcrumbPath(TextDocument doc, int caretLine, string fileLabel) =>
        BlockStructure.Build(new DocumentLineTexts(doc)).BreadcrumbPath(caretLine, fileLabel);

    internal static string BlockLabel(string type, string lineText)
    {
        var parts = lineText.Trim().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 && !parts[1].StartsWith('-') ? $"{type} {parts[1]}" : type;
    }

    // The lines of a live document, read one at a time (for the synchronous callers).
    private sealed class DocumentLineTexts(TextDocument doc) : IReadOnlyList<string>
    {
        public int Count => doc.LineCount;
        public string this[int index] => doc.GetText(doc.GetLineByNumber(index + 1));
        public IEnumerator<string> GetEnumerator()
        {
            for (int i = 0; i < Count; i++) yield return this[i];
        }
        System.Collections.IEnumerator System.Collections.IEnumerable.GetEnumerator() => GetEnumerator();
    }
}

/// <summary>
/// The block structure of a text snapshot, built in one pass over its lines: the opener↔closer line
/// pairs (for block matching and smart Enter) and the openers with the line range each one encloses
/// (for the breadcrumb). Immutable, so it is built off the UI thread and read on it; a breadcrumb
/// lookup is a binary search plus a walk up the enclosing blocks, not a scan from line 1.
/// </summary>
internal sealed class BlockStructure
{
    public static readonly BlockStructure Empty = new(new Dictionary<int, int>(), [], [], [], []);

    // Per opener, in line order: its line, the first line it no longer encloses (int.MaxValue when it
    // is never closed), the index of the opener enclosing it (-1 at the top) and its label.
    private readonly int[] _openLine;
    private readonly int[] _endLine;
    private readonly int[] _parent;
    private readonly string[] _label;

    private BlockStructure(Dictionary<int, int> pairs, int[] openLine, int[] endLine, int[] parent, string[] label)
    {
        Pairs = pairs;
        _openLine = openLine;
        _endLine = endLine;
        _parent = parent;
        _label = label;
    }

    /// <summary>Opener↔closer pairs by 1-based line number, both directions.</summary>
    public Dictionary<int, int> Pairs { get; }

    public static BlockStructure Build(IReadOnlyList<string> lines)
    {
        var pairs = new Dictionary<int, int>();
        // Pairing: an end… closes the innermost block of its type, dropping unclosed blocks above it
        // (and every open block when none of its type is open).
        var pairStack = new Stack<(string Type, int Line)>();
        // Breadcrumb: an end… closes the innermost block of its type and everything opened inside it;
        // an end… with no open block of its type closes nothing.
        var open = new List<int>();               // indices of the openers enclosing the current line
        var openLine = new List<int>();
        var endLine = new List<int>();
        var parent = new List<int>();
        var label = new List<string>();
        var types = new List<string>();

        for (int i = 0; i < lines.Count; i++)
        {
            int lineNo = i + 1;
            var text = lines[i];
            var fw = TherionBlocks.FirstWord(text);
            if (fw.Length == 0) continue;

            if (TherionBlocks.IsBlockOpenerLine(text, out var otype))
            {
                pairStack.Push((otype, lineNo));
                parent.Add(open.Count > 0 ? open[^1] : -1);
                open.Add(openLine.Count);
                openLine.Add(lineNo);
                endLine.Add(int.MaxValue);
                label.Add(TherionBlocks.BlockLabel(otype, text));
                types.Add(otype);
            }
            else if (TherionBlocks.CloserType(fw) is { } ctype)
            {
                while (pairStack.Count > 0 && pairStack.Peek().Type != ctype) pairStack.Pop();
                if (pairStack.Count > 0)
                {
                    var o = pairStack.Pop();
                    pairs[o.Line] = lineNo;
                    pairs[lineNo] = o.Line;
                }

                for (int k = open.Count - 1; k >= 0; k--)
                {
                    if (types[open[k]] != ctype) continue;
                    for (int j = k; j < open.Count; j++) endLine[open[j]] = lineNo;
                    open.RemoveRange(k, open.Count - k);
                    break;
                }
            }
        }
        return new BlockStructure(pairs, openLine.ToArray(), endLine.ToArray(), parent.ToArray(), label.ToArray());
    }

    /// <summary>The block openers enclosing 1-based <paramref name="caretLine"/>, outermost first. A
    /// block encloses its opener line and the lines up to (not including) the closer that ends it.</summary>
    public List<(string Label, int Line)> EnclosingBlocks(int caretLine)
    {
        // The last opener at or above the caret; the innermost block enclosing the caret is it or one
        // of the blocks it sits in (blocks nest, so the walk is at most the nesting depth).
        int lo = 0, hi = _openLine.Length - 1, idx = -1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >>> 1;
            if (_openLine[mid] <= caretLine) { idx = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        while (idx >= 0 && _endLine[idx] <= caretLine) idx = _parent[idx];

        var path = new List<(string Label, int Line)>();
        for (; idx >= 0; idx = _parent[idx]) path.Add((_label[idx], _openLine[idx]));
        path.Reverse();
        return path;
    }

    /// <summary>The editor breadcrumb for a caret line: <paramref name="fileLabel"/> (pointing at line 1)
    /// followed by each block opener enclosing the line, outermost first. Never empty.</summary>
    public List<(string Label, int Line)> BreadcrumbPath(int caretLine, string fileLabel)
    {
        var path = EnclosingBlocks(caretLine);
        path.Insert(0, (fileLabel, 1));
        return path;
    }
}
