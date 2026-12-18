// Which lines of a file differ from a git revision — read from `git diff -U0`, for highlights in an
// external editor (the Mapiah link's "git" layer), each with the text it removed and added. The parsing
// is pure; GitLineChangeReader runs git.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Therion.Build.Git;

/// <summary>
/// One <c>@@ -a,b +c,d @@</c> hunk header. A missing count means 1. <see cref="OldText"/> and
/// <see cref="NewText"/> are its <c>-</c> and <c>+</c> lines without the marker, joined with <c>\n</c>
/// (no line end at the end, no <c>\r</c>); null when the hunk has no such lines.
/// </summary>
public readonly record struct GitHunk(int OldStart, int OldCount, int NewStart, int NewCount, string? OldText = null, string? NewText = null);

public enum GitLineChangeKind
{
    Added,
    Modified,
    Removed,
    /// <summary>
    /// Elements whose text is unchanged but which moved to another place in the file (the drawing order
    /// changed); only the element-aware diff of a sketch (<see cref="Th2ElementDiff"/>) gives it.
    /// </summary>
    Reordered,
}

/// <summary>
/// Lines of the working file (1-based, inclusive) that were added, modified or reordered, or — for
/// <see cref="GitLineChangeKind.Removed"/> — the line just after text that was deleted.
/// <see cref="OldText"/> and <see cref="NewText"/> are the hunk's removed and added lines (see
/// <see cref="GitHunk"/>), when the diff was read with its text.
/// </summary>
public readonly record struct GitLineChange(int FirstLine, int LastLine, GitLineChangeKind Kind, int RemovedLines = 0,
    string? OldText = null, string? NewText = null);

public static partial class GitDiffParser
{
    [GeneratedRegex(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@")]
    private static partial Regex HunkHeader();

    /// <summary>
    /// The hunks of a unified diff, in order, with their <c>-</c> and <c>+</c> lines (as many as the header
    /// counts; <c>\ No newline at end of file</c> is skipped). Everything else is ignored.
    /// </summary>
    public static IReadOnlyList<GitHunk> ParseHunks(string diff)
    {
        var hunks = new List<GitHunk>();
        if (string.IsNullOrEmpty(diff)) return hunks;
        GitHunk? open = null;
        List<string> removed = [], added = [];
        void Close()
        {
            if (open is { } h)
                hunks.Add(h with { OldText = removed.Count > 0 ? string.Join('\n', removed) : null, NewText = added.Count > 0 ? string.Join('\n', added) : null });
            open = null;
            removed = [];
            added = [];
        }
        foreach (var raw in diff.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (open is { } cur && (removed.Count < cur.OldCount || added.Count < cur.NewCount))
            {
                if (line.StartsWith('-') && removed.Count < cur.OldCount) { removed.Add(line[1..]); continue; }
                if (line.StartsWith('+') && added.Count < cur.NewCount) { added.Add(line[1..]); continue; }
                if (line.StartsWith('\\')) continue;
            }
            if (!line.StartsWith("@@ ", StringComparison.Ordinal)) continue;
            var m = HunkHeader().Match(line);
            if (!m.Success) continue;
            Close();
            open = new GitHunk(
                Int(m.Groups[1].Value), m.Groups[2].Success ? Int(m.Groups[2].Value) : 1,
                Int(m.Groups[3].Value), m.Groups[4].Success ? Int(m.Groups[4].Value) : 1);
        }
        Close();
        return hunks;
    }

    /// <summary>
    /// The changed line ranges of the new file. A hunk that only adds lines is "added", one that
    /// replaces lines is "modified", and one that only deletes lines becomes a "removed" marker on the
    /// line after the deletion (the last line when the deletion was at the end of the file, line 1
    /// when the file is now empty). <paramref name="newLineCount"/> (when known) clamps that marker.
    /// </summary>
    public static IReadOnlyList<GitLineChange> ToLineChanges(IEnumerable<GitHunk> hunks, int? newLineCount = null)
    {
        var changes = new List<GitLineChange>();
        foreach (var h in hunks)
        {
            if (h.NewCount == 0)
            {
                if (h.OldCount == 0) continue;
                // With -U0, "+c,0" means the deletion sits after line c of the new file.
                int line = h.NewStart + 1;
                if (newLineCount is { } n) line = Math.Clamp(line, 1, Math.Max(1, n));
                changes.Add(new GitLineChange(line, line, GitLineChangeKind.Removed, h.OldCount, h.OldText));
                continue;
            }
            var kind = h.OldCount == 0 ? GitLineChangeKind.Added : GitLineChangeKind.Modified;
            changes.Add(new GitLineChange(h.NewStart, h.NewStart + h.NewCount - 1, kind, 0, h.OldText, h.NewText));
        }
        return changes;
    }

    /// <summary>Every line of a file git does not track yet: one "added" range.</summary>
    public static IReadOnlyList<GitLineChange> Untracked(int lineCount) =>
        lineCount <= 0 ? [] : [new GitLineChange(1, lineCount, GitLineChangeKind.Added)];

    private static int Int(string s) => int.Parse(s, NumberStyles.None, CultureInfo.InvariantCulture);
}
