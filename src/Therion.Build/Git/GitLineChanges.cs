// Which lines of a file differ from a git revision — read from `git diff -U0`, for highlights in an
// external editor (the Mapiah link's "git" layer). The parsing is pure; GitLineChangeReader runs git.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;

namespace Therion.Build.Git;

/// <summary>One <c>@@ -a,b +c,d @@</c> hunk header. A missing count means 1.</summary>
public readonly record struct GitHunk(int OldStart, int OldCount, int NewStart, int NewCount);

public enum GitLineChangeKind { Added, Modified, Removed }

/// <summary>
/// Lines of the working file (1-based, inclusive) that were added or modified, or — for
/// <see cref="GitLineChangeKind.Removed"/> — the line just after text that was deleted.
/// </summary>
public readonly record struct GitLineChange(int FirstLine, int LastLine, GitLineChangeKind Kind, int RemovedLines = 0);

public static partial class GitDiffParser
{
    [GeneratedRegex(@"^@@ -(\d+)(?:,(\d+))? \+(\d+)(?:,(\d+))? @@")]
    private static partial Regex HunkHeader();

    /// <summary>The hunk headers of a unified diff, in order. Everything else is ignored.</summary>
    public static IReadOnlyList<GitHunk> ParseHunks(string diff)
    {
        var hunks = new List<GitHunk>();
        if (string.IsNullOrEmpty(diff)) return hunks;
        foreach (var raw in diff.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (!line.StartsWith("@@ ", StringComparison.Ordinal)) continue;
            var m = HunkHeader().Match(line);
            if (!m.Success) continue;
            hunks.Add(new GitHunk(
                Int(m.Groups[1].Value), m.Groups[2].Success ? Int(m.Groups[2].Value) : 1,
                Int(m.Groups[3].Value), m.Groups[4].Success ? Int(m.Groups[4].Value) : 1));
        }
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
                changes.Add(new GitLineChange(line, line, GitLineChangeKind.Removed, h.OldCount));
                continue;
            }
            var kind = h.OldCount == 0 ? GitLineChangeKind.Added : GitLineChangeKind.Modified;
            changes.Add(new GitLineChange(h.NewStart, h.NewStart + h.NewCount - 1, kind));
        }
        return changes;
    }

    /// <summary>Every line of a file git does not track yet: one "added" range.</summary>
    public static IReadOnlyList<GitLineChange> Untracked(int lineCount) =>
        lineCount <= 0 ? [] : [new GitLineChange(1, lineCount, GitLineChangeKind.Added)];

    private static int Int(string s) => int.Parse(s, NumberStyles.None, CultureInfo.InvariantCulture);
}
