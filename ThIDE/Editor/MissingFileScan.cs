// Finds the input/load/source lines of a text snapshot whose referenced file does not exist, as
// editor warnings. Pure apart from the existence probe the caller passes in (a FileExistsCache in
// the editor), so it runs off the UI thread and is tested without a disk.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Therion.Core;
using Therion.Syntax;

namespace ThIDE.Editor;

internal static class MissingFileScan
{
    // Commands where a referenced file is expected to exist (so a missing target is
    // a warning). Export/system outputs may not be generated yet, so they're excluded.
    public static readonly HashSet<string> ExpectedFileCommands = new(StringComparer.OrdinalIgnoreCase)
        { "input", "load", "source" };

    /// <summary>
    /// The missing-file warnings of <paramref name="lines"/>, a snapshot of the file at
    /// <paramref name="currentFilePath"/>: one per input/load/source line whose path argument names no
    /// existing file (Therion's implicit extensions tried, as the include graph does).
    /// </summary>
    public static List<Diagnostic> Scan(TextLines lines, string currentFilePath, Func<string, bool> exists)
    {
        var warnings = new List<Diagnostic>();
        if (string.IsNullOrEmpty(currentFilePath)) return warnings;
        var text = lines.Text;
        for (int i = 0; i < lines.Count; i++)
        {
            var lineText = lines[i];
            var keyword = TherionBlocks.FirstWord(lineText);
            if (!ExpectedFileCommands.Contains(keyword)) continue;

            // Position of the first argument: leading whitespace + keyword, then
            // skip the whitespace separating the keyword from its path argument.
            int lead = 0;
            while (lead < lineText.Length && char.IsWhiteSpace(lineText[lead])) lead++;
            int argCol = lead + keyword.Length;
            while (argCol < lineText.Length && char.IsWhiteSpace(lineText[argCol])) argCol++;
            if (argCol >= lineText.Length) continue;

            if (ExtractPathToken(text, lines.Offset(i) + argCol) is not { } tok) continue;
            var full = FullPath(currentFilePath, tok.Raw.Trim());
            if (full is null || FindExisting(full, exists) is not null) continue;

            warnings.Add(MissingFileWarning(lines, currentFilePath, tok, keyword, exists));
        }
        return warnings;
    }

    /// <summary>True when two warning lists flag the same places with the same messages.</summary>
    public static bool SameWarnings(IReadOnlyList<Diagnostic> a, IReadOnlyList<Diagnostic> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++)
            if (a[i].Span != b[i].Span || a[i].Message != b[i].Message || a[i].Hint != b[i].Hint) return false;
        return true;
    }

    /// <summary>
    /// Returns the existing file for an absolute path, trying Therion's implicit extensions in
    /// <see cref="SourceGraph.IncludeCandidates"/> order — the same list the workspace include
    /// graph resolves with, so ctrl-click and the project's file-not-found checks always agree.
    /// </summary>
    public static string? FindExisting(string full, Func<string, bool> exists)
        => SourceGraph.IncludeCandidates(full).FirstOrDefault(exists);

    /// <summary>Resolves a raw path to an absolute path (relative to <paramref name="currentFilePath"/>)
    /// without checking existence.</summary>
    public static string? FullPath(string? currentFilePath, string raw)
    {
        if (string.IsNullOrWhiteSpace(currentFilePath)) return null;
        var baseDir = Path.GetDirectoryName(currentFilePath);
        if (string.IsNullOrEmpty(baseDir)) return null;

        var rel = raw.Replace('/', Path.DirectorySeparatorChar);
        try { return Path.IsPathRooted(rel) ? Path.GetFullPath(rel) : Path.GetFullPath(Path.Combine(baseDir, rel)); }
        catch { return null; }
    }

    /// <summary>Extracts the (possibly quoted) path-like token surrounding <paramref name="offset"/>.</summary>
    public static (int Start, int Length, string Raw)? ExtractPathToken(string text, int offset)
    {
        if (string.IsNullOrEmpty(text) || offset < 0 || offset > text.Length) return null;

        int lineStart = offset;
        while (lineStart > 0 && text[lineStart - 1] != '\n') lineStart--;
        int lineEnd = offset;
        while (lineEnd < text.Length && text[lineEnd] != '\n') lineEnd++;

        // Quoted path: "…"
        for (int p = lineStart; p < lineEnd; p++)
        {
            if (text[p] != '"') continue;
            int q = text.IndexOf('"', p + 1);
            if (q < 0 || q > lineEnd) break;
            if (offset >= p && offset <= q)
                return (p + 1, q - (p + 1), text.Substring(p + 1, q - (p + 1)));
            p = q;
        }

        // Unquoted: expand over path characters around the offset.
        bool here = offset < lineEnd && IsPathChar(text[offset]);
        bool before = offset > lineStart && IsPathChar(text[offset - 1]);
        if (!here && !before) return null;

        int s = offset;
        while (s > lineStart && IsPathChar(text[s - 1])) s--;
        int e = offset;
        while (e < lineEnd && IsPathChar(text[e])) e++;
        return e > s ? (s, e - s, text.Substring(s, e - s)) : null;
    }

    private static bool IsPathChar(char c) =>
        char.IsLetterOrDigit(c) || c is '.' or '_' or '-' or '/' or '\\' or ':' or '~';

    private static Diagnostic MissingFileWarning(TextLines lines, string currentFilePath,
        (int Start, int Length, string Raw) tok, string keyword, Func<string, bool> exists)
    {
        var startLoc = lines.Location(tok.Start);
        var endLoc = lines.Location(Math.Min(tok.Start + tok.Length, lines.Text.Length));
        var span = new SourceSpan(
            currentFilePath,
            new SourceLocation(startLoc.Line, startLoc.Column),
            new SourceLocation(endLoc.Line, endLoc.Column),
            tok.Start, tok.Length);
        var raw = tok.Raw.Trim();
        var baseDir = Path.GetDirectoryName(currentFilePath) ?? string.Empty;
        var hint = SourceGraph.WindowsSeparatorTarget(raw, baseDir, exists) is not null
            ? $"'{keyword}' expects an existing file. '\\' is not a path separator on this system; '{SourceGraph.PortableSeparators(raw)}' exists."
            : $"'{keyword}' expects an existing file.";
        return Diagnostic.Create(
            "TH_LINK_404",
            DiagnosticSeverity.Warning,
            $"Referenced file not found: '{raw}'.",
            span,
            hint: hint);
    }
}
