// Combining both sides of a merge conflict in a Therion survey file (.th) or configuration file
// (.thconfig, or a file named thconfig) where each side only ADDED lines:
//
//   input lists      both added `input` lines     → mine, then theirs, without repeating one
//   source lists     both added `source` lines    → the same (a thconfig's survey files)
//   centreline data  both appended shot rows       → mine, then theirs, without repeating a row
//   equates          both added `equate` lines     → mine, then theirs, without repeating one
//
// The common ancestor (index stage 1), my version (stage 2) and theirs (stage 3) are compared line by
// line here (a three-way comparison on TextDiff), which finds the places both sides changed. Each
// conflict block git left in the working file must be one of those places, line for line (after the
// lines both sides added alike are set aside, as git does). Then a block is combined only when it is
// provably safe:
//   - every line of the ancestor in that place is still there on both sides, in order (nothing was
//     edited or removed: both sides only added);
//   - every added line is an `input` or `source` (with a file), an `equate`, a shot row, a blank line
//     or a comment (a bare `source` opening an inline block is not);
//   - shot rows are added inside a centreline after a `data` line that is not interleaved (one row per
//     shot), never together with commands, and both sides read them under the same centreline
//     settings (the same data, units, calibrate … lines up to that point).
// Anything else is refused and stays a normal conflict. The caller decides about the result too (the
// app checks the combined file adds no diagnostic).
//
// Pure: strings in, strings out. Bytes are read as Latin-1, which keeps every byte as it is (UTF-8,
// Windows-1250 …): the keywords and numbers that matter are ASCII. Line breaks are kept: each block's
// replacement uses the line break of its own marker line.

using System.Text;
using Therion.Core;

namespace Therion.Vcs;

/// <summary>Why both sides' additions were not combined.</summary>
public enum CombineRefusal
{
    None,
    /// <summary>The file has no conflict block.</summary>
    NoConflict,
    /// <summary>There is no common ancestor (both sides added the file): nothing proves what was added.</summary>
    NoAncestor,
    /// <summary>A conflict block is not one the three versions explain (edited by hand, or stray markers).</summary>
    BlockNotFound,
    /// <summary>A side changed or removed lines the common ancestor has.</summary>
    NotOnlyAdditions,
    /// <summary>
    /// An added line is not an <c>input</c>, an <c>equate</c>, a shot row, a blank line or a comment, or
    /// the sides added only blank lines and comments.
    /// </summary>
    UnsupportedLines,
    /// <summary>Shot rows were added together with commands.</summary>
    MixedLines,
    /// <summary>The two sides read the added rows under different centreline settings.</summary>
    DataContextDiffers,
    /// <summary>The rows belong to interleaved data (a shot over several lines): their order matters.</summary>
    InterleavedData,
    /// <summary>The combined file has diagnostics neither side had (the caller's check).</summary>
    NewDiagnostics,
}

/// <summary>The combined text, or why there is none.</summary>
/// <param name="Text">The whole file (CombineFile) or the replacement of one block (CombineBlock).</param>
/// <param name="Blocks">Conflict blocks combined.</param>
/// <param name="Line">1-based line of the block that was refused (0 when none).</param>
public sealed record CombineResult(CombineRefusal Refusal, string? Text = null, int Blocks = 0, int Line = 0)
{
    public bool Succeeded => Refusal == CombineRefusal.None && Text is not null;

    public static CombineResult Refused(CombineRefusal why, int line = 0) => new(why, null, 0, line);
}

/// <summary>A place where both sides changed the ancestor differently: lines [start, end) of each version (0-based).</summary>
public readonly record struct MergeConflictRegion(int BaseStart, int BaseEnd, int MineStart, int MineEnd, int TheirsStart, int TheirsEnd);

public static class SurveyMerge
{
    /// <summary>Survey files (<c>.th</c>).</summary>
    public static bool IsSurveyFile(string path) => path.EndsWith(".th", StringComparison.OrdinalIgnoreCase);

    /// <summary>Therion configuration files: <c>.thconfig</c>, or a file named <c>thconfig</c> (Therion's default).</summary>
    public static bool IsConfigFile(string path)
    {
        var name = path[(path.LastIndexOfAny(['/', '\\']) + 1)..];
        return name.EndsWith(".thconfig", StringComparison.OrdinalIgnoreCase) || name.Equals("thconfig", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Files Combine both additions works on: survey files and configuration files.</summary>
    public static bool CanCombine(string path) => IsSurveyFile(path) || IsConfigFile(path);

    /// <summary>As <see cref="CombineFile(string, string?, string, string, int)"/> for the bytes of the four versions.</summary>
    public static (CombineResult Result, byte[]? Bytes) CombineFile(byte[] working, byte[]? ancestor, byte[] mine, byte[] theirs,
        int markerSize = ConflictMarkerScanner.MarkerSize)
    {
        static string T(byte[] b) => Encoding.Latin1.GetString(b);
        var result = CombineFile(T(working), ancestor is null ? null : T(ancestor), T(mine), T(theirs), markerSize);
        return (result, result.Text is { } text ? Encoding.Latin1.GetBytes(text) : null);
    }

    /// <summary>
    /// The working file <paramref name="working"/> (with git's conflict blocks) with every block replaced
    /// by both sides' additions, or why not. All blocks must be combinable, or none is.
    /// </summary>
    /// <param name="markerSize">The file's conflict marker size (its <c>conflict-marker-size</c> attribute).</param>
    public static CombineResult CombineFile(string working, string? ancestor, string mine, string theirs,
        int markerSize = ConflictMarkerScanner.MarkerSize)
    {
        var scan = ConflictMarkerScanner.Scan(working, markerSize);
        if (scan.Blocks.Count == 0 && scan.Stray.Count == 0) return CombineResult.Refused(CombineRefusal.NoConflict);
        if (scan.Stray.Count > 0) return CombineResult.Refused(CombineRefusal.BlockNotFound, scan.Stray[0].Line + 1);
        if (ancestor is null) return CombineResult.Refused(CombineRefusal.NoAncestor, scan.Blocks[0].Start.Line + 1);

        var v = new Versions(ancestor, mine, theirs);
        var sb = new StringBuilder(working.Length);
        int pos = 0, next = 0;
        foreach (var block in scan.Blocks)
        {
            var r = CombineOne(working, block, v, ref next);
            if (!r.Succeeded) return r;
            sb.Append(working, pos, block.Whole.Start - pos).Append(r.Text);
            pos = block.Whole.End;
        }
        sb.Append(working, pos, working.Length - pos);
        return new CombineResult(CombineRefusal.None, sb.ToString(), scan.Blocks.Count);
    }

    /// <summary>
    /// The replacement of one conflict block of <paramref name="working"/> (its <see cref="ConflictBlock.Whole"/>
    /// range, markers included) by both sides' additions, or why not.
    /// </summary>
    public static CombineResult CombineBlock(string working, ConflictBlock block, string? ancestor, string mine, string theirs)
    {
        if (ancestor is null) return CombineResult.Refused(CombineRefusal.NoAncestor, block.Start.Line + 1);
        int next = 0;
        return CombineOne(working, block, new Versions(ancestor, mine, theirs), ref next);
    }

    private sealed class Versions(string ancestor, string mine, string theirs)
    {
        public string[] Base { get; } = TextLines.Split(ancestor).Lines;
        public string[] Mine { get; } = TextLines.Split(mine).Lines;
        public string[] Theirs { get; } = TextLines.Split(theirs).Lines;
        private IReadOnlyList<MergeConflictRegion>? _regions;
        // For git, a last line without a line break differs from the same text with one: so here too,
        // or the places found would not be git's.
        public IReadOnlyList<MergeConflictRegion> Regions => _regions ??=
            ConflictRegions(Marked(Base, ancestor), Marked(Mine, mine), Marked(Theirs, theirs));

        private static string[] Marked(string[] lines, string text)
        {
            if (lines.Length == 0 || text.Length == 0 || text[^1] is '\n' or '\r') return lines;
            var copy = (string[])lines.Clone();
            copy[^1] += "\0";
            return copy;
        }
        private HashSet<string>? _mineCommands;
        /// <summary>The <c>input</c>, <c>source</c> and <c>equate</c> lines my version has anywhere (normalized).</summary>
        public HashSet<string> MineCommands => _mineCommands ??= Mine
            .Select(l => (Kind: Classify(l, inData: false), Key: Key(l)))
            .Where(x => x.Kind is LineKind.Input or LineKind.Equate).Select(x => x.Key).ToHashSet(StringComparer.Ordinal);
    }

    private static CombineResult CombineOne(string working, ConflictBlock block, Versions v, ref int next)
    {
        int line = block.Start.Line + 1;
        var wm = BlockLines(working.Substring(block.Mine.Start, block.Mine.Length));
        var wt = BlockLines(working.Substring(block.Theirs.Start, block.Theirs.Length));
        var regions = v.Regions;
        for (int i = next; i < regions.Count; i++)
        {
            var r = regions[i];
            var m = v.Mine.AsSpan(r.MineStart, r.MineEnd - r.MineStart);
            var t = v.Theirs.AsSpan(r.TheirsStart, r.TheirsEnd - r.TheirsStart);
            // git sets aside the lines both sides start and end with alike, except in the diff3 style.
            var (prefix, suffix) = CommonEnds(m, t);
            if (!Same(m[prefix..(m.Length - suffix)], wm) || !Same(t[prefix..(t.Length - suffix)], wt))
            {
                if (!Same(m, wm) || !Same(t, wt)) continue;
                prefix = suffix = 0;
            }
            next = i + 1;

            var combined = Combine(r, v, out var refusal);
            if (combined is null) return CombineResult.Refused(refusal, line);
            // The lines both sides added alike around the block are outside it in the working file.
            if (combined.Count < prefix + suffix
                || !Same(m[..prefix], combined.GetRange(0, prefix))
                || !Same(m[(m.Length - suffix)..], combined.GetRange(combined.Count - suffix, suffix)))
                return CombineResult.Refused(CombineRefusal.BlockNotFound, line);
            var lines = combined.GetRange(prefix, combined.Count - prefix - suffix);

            var eol = working.Substring(block.Start.TextEnd, block.Start.NextLineOffset - block.Start.TextEnd);
            if (eol.Length == 0) eol = "\n";
            var sb = new StringBuilder();
            foreach (var l in lines) sb.Append(l).Append(eol);
            // The end marker was the file's last line, without a line break: so is the replacement's last line.
            if (block.End.NextLineOffset == block.End.TextEnd && sb.Length > 0) sb.Length -= eol.Length;
            return new CombineResult(CombineRefusal.None, sb.ToString(), 1);
        }
        return CombineResult.Refused(CombineRefusal.BlockNotFound, line);
    }

    /// <summary>The lines of a block's part, without the empty piece after its last line break.</summary>
    private static string[] BlockLines(string part)
    {
        if (part.Length == 0) return [];
        var lines = TextLines.Split(part).Lines;
        return lines.Length > 0 && lines[^1].Length == 0 ? lines[..^1] : lines;
    }

    private static bool Same(ReadOnlySpan<string> a, IReadOnlyList<string> b)
    {
        if (a.Length != b.Count) return false;
        for (int i = 0; i < a.Length; i++)
            if (!string.Equals(a[i], b[i], StringComparison.Ordinal)) return false;
        return true;
    }

    /// <summary>How many lines the two start with alike, then how many of the rest they end with alike.</summary>
    private static (int Prefix, int Suffix) CommonEnds(ReadOnlySpan<string> a, ReadOnlySpan<string> b)
    {
        int p = 0;
        while (p < a.Length && p < b.Length && a[p] == b[p]) p++;
        int s = 0;
        while (s < a.Length - p && s < b.Length - p && a[a.Length - 1 - s] == b[b.Length - 1 - s]) s++;
        return (p, s);
    }

    // ---- the three-way comparison -------------------------------------------------------------

    /// <summary>
    /// The places where both sides changed the ancestor, and not in the same way (git's conflicts).
    /// Changes of the two sides that overlap or touch are one place.
    /// </summary>
    public static IReadOnlyList<MergeConflictRegion> ConflictRegions(IReadOnlyList<string> ancestor, IReadOnlyList<string> mine, IReadOnlyList<string> theirs)
    {
        var hunks = new List<(int Side, DiffBlock Block)>();
        hunks.AddRange(TextDiff.Lines(ancestor, mine).Select(b => (0, b)));
        hunks.AddRange(TextDiff.Lines(ancestor, theirs).Select(b => (1, b)));
        hunks.Sort((x, y) => x.Block.LeftStart != y.Block.LeftStart ? x.Block.LeftStart.CompareTo(y.Block.LeftStart) : x.Side.CompareTo(y.Side));

        var regions = new List<MergeConflictRegion>();
        var delta = new int[2];   // per side: lines added minus removed before the current place
        int i = 0;
        while (i < hunks.Count)
        {
            int lo = hunks[i].Block.LeftStart, hi = hunks[i].Block.LeftEnd;
            int j = i + 1;
            while (j < hunks.Count && hunks[j].Block.LeftStart <= hi)
            {
                hi = Math.Max(hi, hunks[j].Block.LeftEnd);
                j++;
            }
            var group = hunks.GetRange(i, j - i);
            var ranges = new (int Start, int End)[2];
            for (int side = 0; side < 2; side++)
            {
                var own = group.Where(h => h.Side == side).Select(h => h.Block).ToList();
                if (own.Count == 0)
                {
                    ranges[side] = (lo + delta[side], hi + delta[side]);
                    continue;
                }
                ranges[side] = (own[0].RightStart - (own[0].LeftStart - lo), own[^1].RightEnd + (hi - own[^1].LeftEnd));
                delta[side] += own.Sum(b => b.RightCount - b.LeftCount);
            }
            bool both = group.Any(h => h.Side == 0) && group.Any(h => h.Side == 1);
            if (both && !SameLines(mine, ranges[0], theirs, ranges[1]))
                regions.Add(new MergeConflictRegion(lo, hi, ranges[0].Start, ranges[0].End, ranges[1].Start, ranges[1].End));
            i = j;
        }
        return regions;
    }

    private static bool SameLines(IReadOnlyList<string> a, (int Start, int End) ra, IReadOnlyList<string> b, (int Start, int End) rb)
    {
        if (ra.End - ra.Start != rb.End - rb.Start) return false;
        for (int k = 0; k < ra.End - ra.Start; k++)
            if (!string.Equals(a[ra.Start + k], b[rb.Start + k], StringComparison.Ordinal)) return false;
        return true;
    }

    // ---- combining one place --------------------------------------------------------------------

    /// <summary>Both sides' additions in one place, mine first; null with the reason when it is not provably safe.</summary>
    private static List<string>? Combine(MergeConflictRegion r, Versions v, out CombineRefusal refusal)
    {
        refusal = CombineRefusal.None;
        var b = v.Base.AsSpan(r.BaseStart, r.BaseEnd - r.BaseStart).ToArray();
        var m = v.Mine.AsSpan(r.MineStart, r.MineEnd - r.MineStart).ToArray();
        var t = v.Theirs.AsSpan(r.TheirsStart, r.TheirsEnd - r.TheirsStart).ToArray();
        var mGaps = Gaps(b, m);
        var tGaps = Gaps(b, t);
        if (mGaps is null || tGaps is null)
        {
            refusal = CombineRefusal.NotOnlyAdditions;
            return null;
        }

        // What the added lines are, read where my version has them.
        var context = DataContext.At(v.Mine, r.MineStart);
        bool rows = false, commands = false;
        foreach (var l in mGaps.SelectMany(g => g).Concat(tGaps.SelectMany(g => g)))
        {
            switch (Classify(l, context.InData))
            {
                case LineKind.Neutral: break;
                case LineKind.Input or LineKind.Equate: commands = true; break;
                case LineKind.Row: rows = true; break;
                default:
                    refusal = CombineRefusal.UnsupportedLines;
                    return null;
            }
        }
        if (!rows && !commands)
        {
            // only comments or blank lines: notes for a reader, which this cannot prove belong together
            refusal = CombineRefusal.UnsupportedLines;
            return null;
        }
        if (rows)
        {
            if (commands)
            {
                refusal = CombineRefusal.MixedLines;
                return null;
            }
            if (context.Interleaved)
            {
                refusal = CombineRefusal.InterleavedData;
                return null;
            }
            // Rows between ancestor lines that are not rows themselves would cross a command.
            if (b.Any(l => Classify(l, inData: true) is not (LineKind.Row or LineKind.Neutral)))
            {
                refusal = CombineRefusal.UnsupportedLines;
                return null;
            }
            if (!string.Equals(context.Signature, DataContext.At(v.Theirs, r.TheirsStart).Signature, StringComparison.Ordinal))
            {
                refusal = CombineRefusal.DataContextDiffers;
                return null;
            }
        }

        var result = new List<string>(m.Length + t.Length);
        // A line of theirs is left out when mine has it already: in this place, or (an input or an
        // equate) anywhere in my version. Blank lines and comments are always kept.
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var l in m.Concat(b))
            if (Classify(l, context.InData) is not LineKind.Neutral) seen.Add(Key(l));
        bool Repeated(string line)
        {
            var kind = Classify(line, context.InData);
            if (kind is LineKind.Neutral) return false;
            var key = Key(line);
            if (kind is LineKind.Input or LineKind.Equate && v.MineCommands.Contains(key)) return true;
            return !seen.Add(key);
        }
        for (int g = 0; g <= b.Length; g++)
        {
            var mg = mGaps[g];
            var tg = tGaps[g];
            var (p, s) = CommonEnds(mg, tg);
            result.AddRange(mg);
            int at = result.Count - s;   // theirs goes before the lines both added at the end
            foreach (var l in tg.AsSpan(p, tg.Length - p - s))
                if (!Repeated(l)) result.Insert(at++, l);
            if (g < b.Length) result.Add(b[g]);
        }
        return result;
    }

    /// <summary>
    /// The lines <paramref name="side"/> added before each ancestor line (and after the last), when every
    /// ancestor line is still there in order; null when one is not (an edit or a removal).
    /// </summary>
    private static string[][]? Gaps(string[] ancestor, string[] side)
    {
        var gaps = new string[ancestor.Length + 1][];
        int k = 0;
        for (int i = 0; i < ancestor.Length; i++)
        {
            int start = k;
            while (k < side.Length && !string.Equals(side[k], ancestor[i], StringComparison.Ordinal)) k++;
            if (k == side.Length) return null;
            gaps[i] = side[start..k];
            k++;
        }
        gaps[ancestor.Length] = side[k..];
        return gaps;
    }

    // ---- what a line is -------------------------------------------------------------------------

    internal enum LineKind { Neutral, Input, Equate, Row, Other }

    // Commands that can stand where a shot row could (inside a centreline, or anywhere in a survey):
    // a line starting with one of these is never a row.
    private static readonly HashSet<string> Commands = new(StringComparer.OrdinalIgnoreCase)
    {
        "data", "units", "calibrate", "flags", "shotattr", "station", "station-names", "extend", "equate", "fix", "team",
        "explo-team", "date", "explo-date", "cs", "declination", "grade", "infer", "mark", "sd", "instrument",
        "group", "endgroup", "walls", "vthreshold", "copyright", "title", "centreline", "centerline",
        "endcentreline", "endcenterline", "survey", "endsurvey", "input", "source", "encoding", "map", "endmap",
        "surface", "endsurface", "scrap", "endscrap", "area", "endarea", "line", "endline", "point", "join",
        "import", "endgrade", "layout", "endlayout", "lookup", "endlookup", "revise", "text", "setting",
        "select", "unselect", "export", "system", "maps", "author", "endpoint",
    };

    /// <summary>The line without its comment, its tokens one space apart.</summary>
    internal static string Key(string line) => string.Join(' ', Tokens(line));

    private static string[] Tokens(string line)
    {
        var text = StripComment(line);
        return text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    }

    private static string StripComment(string line)
    {
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            if (line[i] == '"') quoted = !quoted;
            else if (line[i] == '#' && !quoted) return line[..i];
        }
        return line;
    }

    internal static LineKind Classify(string line, bool inData)
    {
        var tokens = Tokens(line);
        if (tokens.Length == 0) return LineKind.Neutral;
        if (line.TrimEnd().EndsWith('\\')) return LineKind.Other;   // continued on the next line
        var first = tokens[0];
        // A thconfig's `source` names survey files as `input` does (a bare `source` opens an inline block).
        if (first.Equals("input", StringComparison.OrdinalIgnoreCase) || first.Equals("source", StringComparison.OrdinalIgnoreCase))
            return tokens.Length >= 2 ? LineKind.Input : LineKind.Other;
        if (first.Equals("equate", StringComparison.OrdinalIgnoreCase)) return tokens.Length >= 3 ? LineKind.Equate : LineKind.Other;
        if (inData && !Commands.Contains(first)) return LineKind.Row;
        return LineKind.Other;
    }

    /// <summary>Where a line stands: inside a centreline after a <c>data</c> line or not, and the settings rows are read under.</summary>
    private sealed record DataContext(bool InData, bool Interleaved, string Signature)
    {
        /// <summary>The context of a line inserted before line <paramref name="index"/> of <paramref name="lines"/>.</summary>
        public static DataContext At(IReadOnlyList<string> lines, int index)
        {
            bool inCentreline = false, interleaved = false;
            string? data = null;
            var settings = new List<string>();
            for (int i = 0; i < index && i < lines.Count; i++)
            {
                var tokens = Tokens(lines[i]);
                if (tokens.Length == 0) continue;
                var first = tokens[0].ToLowerInvariant();
                switch (first)
                {
                    case "centreline" or "centerline":
                    case "endcentreline" or "endcenterline":
                        inCentreline = first.StartsWith('c');
                        data = null;
                        interleaved = false;
                        settings.Clear();
                        continue;
                }
                if (!inCentreline || !Commands.Contains(first)) continue;
                settings.Add(string.Join(' ', tokens));
                if (first == "data")
                {
                    data = string.Join(' ', tokens);
                    interleaved = tokens.Any(t => t.Equals("newline", StringComparison.OrdinalIgnoreCase));
                }
            }
            return new DataContext(inCentreline && data is not null, interleaved, string.Join('\n', settings));
        }
    }
}
