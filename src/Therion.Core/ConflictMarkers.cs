// The conflict markers git writes into a file when a merge cannot combine two versions of the same
// lines, found and resolved as plain text:
//
//   <<<<<<< HEAD               the start; after it, my version of the lines
//   ||||||| merged common ancestors   (only with merge.conflictStyle=diff3 or zdiff3) the common ancestor
//   =======                    the separator; after it, their version
//   >>>>>>> origin/main        the end
//
// A marker is a line that starts at column 0 with exactly seven marker characters, followed by the
// end of the line or (for all but =======) a space and a label. So a marker indented, written after
// a comment sign or inside a quoted string is not one. Line breaks may be \n, \r\n or \r.
// Seven is git's default: a repository can set another size per path with the conflict-marker-size
// attribute (in .gitattributes), and every scan takes the size to look for.
//
// Pure: no file access. A caller with bytes rather than text (a file of unknown encoding) uses
// Scan(bytes): the markers are ASCII, which every encoding a Therion file uses writes the same way.

using System.Collections.Immutable;
using System.Text;

namespace Therion.Core;

public enum ConflictMarkerKind
{
    /// <summary><c>&lt;&lt;&lt;&lt;&lt;&lt;&lt;</c>: my version follows.</summary>
    Start,
    /// <summary><c>|||||||</c>: the common ancestor follows (diff3 style).</summary>
    Base,
    /// <summary><c>=======</c>: their version follows.</summary>
    Separator,
    /// <summary><c>&gt;&gt;&gt;&gt;&gt;&gt;&gt;</c>: the end of the block.</summary>
    End,
}

/// <summary>One marker line.</summary>
/// <param name="Line">0-based line number.</param>
/// <param name="Offset">Where the line starts (a character offset, or a byte offset for a byte scan).</param>
/// <param name="TextEnd">Where the line's text ends (before its line break).</param>
/// <param name="NextLineOffset">Where the next line starts (after the line break; the end of the
/// text for the last line).</param>
/// <param name="Label">What git wrote after the marker ("HEAD", "origin/main"), or empty.</param>
public readonly record struct ConflictMarkerLine(ConflictMarkerKind Kind, int Line, int Offset, int TextEnd, int NextLineOffset, string Label)
{
    public int TextLength => TextEnd - Offset;
}

/// <summary>A range of the text: [Start, End).</summary>
public readonly record struct TextRange(int Start, int End)
{
    public int Length => End - Start;
}

/// <summary>One complete conflict: start, (common ancestor,) separator and end markers, in that order.</summary>
public sealed record ConflictBlock(ConflictMarkerLine Start, ConflictMarkerLine? Base, ConflictMarkerLine Separator, ConflictMarkerLine End)
{
    /// <summary>From the start of the <c>&lt;&lt;&lt;&lt;&lt;&lt;&lt;</c> line to after the <c>&gt;&gt;&gt;&gt;&gt;&gt;&gt;</c> line's break.</summary>
    public TextRange Whole => new(Start.Offset, End.NextLineOffset);
    /// <summary>My lines (with their line breaks).</summary>
    public TextRange Mine => new(Start.NextLineOffset, (Base ?? Separator).Offset);
    /// <summary>The common ancestor's lines, in a diff3-style block; null otherwise.</summary>
    public TextRange? Ancestor => Base is { } b ? new TextRange(b.NextLineOffset, Separator.Offset) : null;
    /// <summary>Their lines (with their line breaks).</summary>
    public TextRange Theirs => new(Separator.NextLineOffset, End.Offset);
    public bool HasAncestor => Base is not null;
    public string MineLabel => Start.Label;
    public string TheirsLabel => End.Label;
}

/// <summary>What a scan found: complete blocks, and marker lines that belong to none.</summary>
public sealed record ConflictScan(IReadOnlyList<ConflictBlock> Blocks, IReadOnlyList<ConflictMarkerLine> Stray)
{
    public static ConflictScan None { get; } = new([], []);

    public bool HasMarkers => Blocks.Count > 0 || Stray.Count > 0;

    /// <summary>The 0-based numbers of every marker line, in blocks or stray.</summary>
    public IEnumerable<int> MarkerLines =>
        Blocks.SelectMany(b => b.Base is { } m ? new[] { b.Start.Line, m.Line, b.Separator.Line, b.End.Line } : [b.Start.Line, b.Separator.Line, b.End.Line])
              .Concat(Stray.Select(s => s.Line));
}

/// <summary>Which version of a block to keep.</summary>
public enum ConflictChoice { Mine, Theirs, Both }

/// <summary>Replace <see cref="Length"/> characters at <see cref="Offset"/> with <see cref="Text"/>.</summary>
public readonly record struct ConflictEdit(int Offset, int Length, string Text);

public static class ConflictMarkerScanner
{
    /// <summary>Git's default marker size, used where a path's <c>conflict-marker-size</c> attribute is not known.</summary>
    public const int MarkerSize = 7;

    /// <summary>
    /// The marker size a <c>conflict-marker-size</c> attribute value stands for, as git reads it: a
    /// positive whole number; anything else (unspecified, unset, set without a value, not a number,
    /// zero or less) means the default, <see cref="MarkerSize"/>.
    /// </summary>
    public static int ParseMarkerSize(string? attributeValue)
    {
        if (string.IsNullOrWhiteSpace(attributeValue)) return MarkerSize;
        // git uses atoi(): leading digits count, the rest is ignored.
        var s = attributeValue.Trim();
        int i = 0;
        while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
        return i > 0 && i <= 9 && int.TryParse(s.AsSpan(0, i), System.Globalization.NumberStyles.None,
            System.Globalization.CultureInfo.InvariantCulture, out var n) && n > 0 ? n : MarkerSize;
    }

    /// <summary><paramref name="markerSize"/>, or the default when it is not a usable size.</summary>
    private static int Size(int markerSize) => markerSize > 0 ? markerSize : MarkerSize;

    /// <summary>The code of the "unresolved merge conflict" diagnostic.</summary>
    public const string DiagnosticCode = "TH_VCS_001";

    /// <summary>The kind of marker <paramref name="line"/> (without its line break) is, or null.</summary>
    /// <param name="markerSize">How many marker characters a marker has (the path's <c>conflict-marker-size</c>).</param>
    public static ConflictMarkerKind? Classify(ReadOnlySpan<char> line, int markerSize = MarkerSize)
    {
        markerSize = Size(markerSize);
        if (line.Length < markerSize) return null;
        var c = line[0];
        ConflictMarkerKind kind;
        switch (c)
        {
            case '<': kind = ConflictMarkerKind.Start; break;
            case '|': kind = ConflictMarkerKind.Base; break;
            case '=': kind = ConflictMarkerKind.Separator; break;
            case '>': kind = ConflictMarkerKind.End; break;
            default: return null;
        }
        for (int i = 1; i < markerSize; i++)
            if (line[i] != c) return null;
        var rest = line[markerSize..];
        if (rest.IsEmpty) return kind;
        // ======= stands alone (trailing blanks allowed); the others take a space and a label.
        if (kind == ConflictMarkerKind.Separator) return rest.IsWhiteSpace() ? kind : null;
        return rest[0] is ' ' or '\t' ? kind : null;
    }

    /// <summary>Finds the conflict blocks and stray markers in <paramref name="text"/>.</summary>
    /// <param name="markerSize">How many marker characters a marker has (the path's <c>conflict-marker-size</c>).</param>
    public static ConflictScan Scan(string? text, int markerSize = MarkerSize)
    {
        if (string.IsNullOrEmpty(text) || !MayHaveMarkers(text, markerSize)) return ConflictScan.None;
        return Pair(MarkerLines(text, markerSize));
    }

    /// <summary>
    /// As <see cref="Scan(string)"/> for a file's bytes in any ASCII-compatible encoding (UTF-8,
    /// Latin-1, Windows-1250 …). Offsets are byte offsets.
    /// </summary>
    public static ConflictScan Scan(ReadOnlySpan<byte> bytes, int markerSize = MarkerSize) =>
        bytes.IsEmpty ? ConflictScan.None : Scan(Encoding.Latin1.GetString(bytes), markerSize);

    /// <summary>A quick check: false means <paramref name="text"/> certainly has no marker line.</summary>
    public static bool MayHaveMarkers(string text, int markerSize = MarkerSize)
    {
        markerSize = Size(markerSize);
        return text.Contains(new string('<', markerSize), StringComparison.Ordinal)
            || text.Contains(new string('=', markerSize), StringComparison.Ordinal)
            || text.Contains(new string('>', markerSize), StringComparison.Ordinal)
            || text.Contains(new string('|', markerSize), StringComparison.Ordinal);
    }

    /// <summary>Every marker line of <paramref name="text"/>, in order.</summary>
    public static IEnumerable<ConflictMarkerLine> MarkerLines(string text, int markerSize = MarkerSize)
    {
        markerSize = Size(markerSize);
        int line = 0, start = 0;
        while (start <= text.Length)
        {
            int end = start;
            while (end < text.Length && text[end] != '\n' && text[end] != '\r') end++;
            int next = end;
            if (next < text.Length) next += text[next] == '\r' && next + 1 < text.Length && text[next + 1] == '\n' ? 2 : 1;
            var span = text.AsSpan(start, end - start);
            if (Classify(span, markerSize) is { } kind)
                yield return new ConflictMarkerLine(kind, line, start, end, next, span[markerSize..].Trim().ToString());
            if (next >= text.Length) break;
            start = next;
            line++;
        }
    }

    /// <summary>
    /// Groups marker lines into blocks: start, an optional common-ancestor marker, separator, end.
    /// A marker out of that order (a start inside an open block, an end before the separator, a
    /// second separator) is stray, and so is whatever the block had opened.
    /// </summary>
    public static ConflictScan Pair(IEnumerable<ConflictMarkerLine> markers)
    {
        var blocks = new List<ConflictBlock>();
        var stray = new List<ConflictMarkerLine>();
        ConflictMarkerLine? start = null, @base = null, separator = null;

        void Abandon()
        {
            if (start is { } s) stray.Add(s);
            if (@base is { } b) stray.Add(b);
            if (separator is { } p) stray.Add(p);
            start = @base = separator = null;
        }

        foreach (var m in markers)
        {
            switch (m.Kind)
            {
                case ConflictMarkerKind.Start:
                    Abandon();
                    start = m;
                    break;
                case ConflictMarkerKind.Base:
                    if (start is null || @base is not null || separator is not null) stray.Add(m);
                    else @base = m;
                    break;
                case ConflictMarkerKind.Separator:
                    if (start is null || separator is not null) stray.Add(m);
                    else separator = m;
                    break;
                case ConflictMarkerKind.End:
                    if (start is { } s && separator is { } sep)
                    {
                        blocks.Add(new ConflictBlock(s, @base, sep, m));
                        start = @base = separator = null;
                    }
                    else
                    {
                        Abandon();
                        stray.Add(m);
                    }
                    break;
            }
        }
        Abandon();
        stray.Sort((a, b) => a.Line.CompareTo(b.Line));
        return blocks.Count == 0 && stray.Count == 0 ? ConflictScan.None : new ConflictScan(blocks, stray);
    }

    /// <summary>
    /// The edit that resolves <paramref name="block"/> of <paramref name="text"/>: the block, markers
    /// included, replaced by my lines, their lines, or mine followed by theirs.
    /// </summary>
    public static ConflictEdit Resolve(string text, ConflictBlock block, ConflictChoice choice)
    {
        string Part(TextRange r) => text.Substring(r.Start, r.Length);
        var replacement = choice switch
        {
            ConflictChoice.Mine => Part(block.Mine),
            ConflictChoice.Theirs => Part(block.Theirs),
            _ => JoinBoth(Part(block.Mine), Part(block.Theirs)),
        };
        return new ConflictEdit(block.Whole.Start, block.Whole.Length, replacement);
    }

    private static string JoinBoth(string mine, string theirs)
    {
        // Each part normally ends with a line break; one that does not (an empty part does not count)
        // gets one, so the two sides stay on separate lines.
        if (mine.Length == 0 || theirs.Length == 0 || mine.EndsWith('\n') || mine.EndsWith('\r')) return mine + theirs;
        return mine + (theirs.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n") + theirs;
    }

    /// <summary>Applies <see cref="Resolve"/> to <paramref name="text"/>.</summary>
    public static string Apply(string text, ConflictEdit edit) =>
        string.Concat(text.AsSpan(0, edit.Offset), edit.Text, text.AsSpan(edit.Offset + edit.Length));

    // ---- diagnostics ------------------------------------------------------------------------

    /// <summary>"Unresolved merge conflict" errors: one per block (on its first marker line), one per stray marker.</summary>
    public static ImmutableArray<Diagnostic> Diagnostics(string? text, string filePath, int markerSize = MarkerSize) =>
        Diagnostics(Scan(text, markerSize), filePath, markerSize);

    public static ImmutableArray<Diagnostic> Diagnostics(ConflictScan scan, string filePath, int markerSize = MarkerSize)
    {
        if (!scan.HasMarkers) return ImmutableArray<Diagnostic>.Empty;
        var list = ImmutableArray.CreateBuilder<Diagnostic>();
        foreach (var b in scan.Blocks)
            list.Add(Diagnostic.Create(DiagnosticCode, DiagnosticSeverity.Error,
                $"Unresolved merge conflict (lines {b.Start.Line + 1}-{b.End.Line + 1}): keep one version, or both, and delete the conflict markers.",
                SpanOf(b.Start, filePath)));
        foreach (var m in scan.Stray)
            list.Add(Diagnostic.Create(DiagnosticCode, DiagnosticSeverity.Error,
                $"Leftover merge conflict marker '{MarkerText(m.Kind, Size(markerSize))}'.", SpanOf(m, filePath)));
        return list.ToImmutable();
    }

    /// <summary>
    /// A parser's diagnostics with the conflict diagnostics of <paramref name="text"/> added, and the
    /// parser's own complaints about the marker lines themselves ("unknown command &lt;&lt;&lt;&lt;&lt;&lt;&lt;")
    /// left out: they say the same thing less clearly.
    /// </summary>
    public static ImmutableArray<Diagnostic> WithConflictDiagnostics(ImmutableArray<Diagnostic> parsed, string? text, string filePath,
        int markerSize = MarkerSize)
    {
        var scan = Scan(text, markerSize);
        if (!scan.HasMarkers) return parsed;
        var markerLines = new HashSet<int>(scan.MarkerLines.Select(l => l + 1));
        var list = ImmutableArray.CreateBuilder<Diagnostic>(parsed.Length + scan.Blocks.Count + scan.Stray.Count);
        list.AddRange(Diagnostics(scan, filePath, markerSize));
        foreach (var d in parsed)
            if (d.Span.IsEmpty || !markerLines.Contains(d.Span.Start.Line)) list.Add(d);
        return list.ToImmutable();
    }

    private static string MarkerText(ConflictMarkerKind kind, int markerSize) => new(kind switch
    {
        ConflictMarkerKind.Start => '<',
        ConflictMarkerKind.Base => '|',
        ConflictMarkerKind.Separator => '=',
        _ => '>',
    }, markerSize);

    private static SourceSpan SpanOf(ConflictMarkerLine m, string filePath) =>
        new(filePath, new SourceLocation(m.Line + 1, 1), new SourceLocation(m.Line + 1, m.TextLength + 1), m.Offset, m.TextLength);
}
