// Blame: which commit last changed each line of a file (`git blame --porcelain`), as it is saved on
// disk. Lines changed on disk but not committed come back from git under the all-zero commit. Lines
// the user changed in the editor but did not save are matched afterwards (BlameMap): unchanged lines
// keep their commit, the rest are marked as unsaved edits.

using System.Globalization;
using System.Text;

namespace Therion.Vcs;

/// <summary>A commit as blame names it.</summary>
public sealed record BlameCommit(string Oid, string Author, string AuthorEmail, DateTimeOffset When, string Summary, string? Filename)
{
    /// <summary>The all-zero commit: lines changed on disk that no commit has yet.</summary>
    public bool IsUncommitted => Oid.All(c => c == '0');
    public string ShortOid => Oid.Length > 7 ? Oid[..7] : Oid;
}

/// <summary>The commit of one line (0-based line of the blamed text), and the line's number in that commit.</summary>
public readonly record struct BlameLine(int Line, BlameCommit Commit, int OriginalLine);

/// <summary>Consecutive lines last changed by the same commit (0-based lines of the shown text).</summary>
/// <param name="Commit">Null: the lines have unsaved edits.</param>
public sealed record BlameGroup(int Start, int Count, BlameCommit? Commit);

public sealed class GitBlame
{
    private readonly GitRunner _runner;
    private readonly GitRepository _repo;

    public GitBlame(GitRunner runner, GitRepository repo)
    {
        _runner = runner;
        _repo = repo;
    }

    /// <summary>The commit of every line of <paramref name="repoPath"/> as saved on disk.</summary>
    public async Task<IReadOnlyList<BlameLine>> BlameAsync(string repoPath, CancellationToken ct = default)
    {
        var r = await _runner.RunAsync(_repo.Folder, ["blame", "--porcelain", "--no-progress", "--", TopRelative(repoPath)],
            new GitRunOptions { Background = true }, ct).ConfigureAwait(false);
        if (!r.Succeeded) throw new GitCommandException(r);
        return GitBlameParser.Parse(r.Output);
    }

    /// <summary>blame takes a plain path (no pathspec magic), relative to the folder git runs in.</summary>
    private string TopRelative(string repoPath)
    {
        var full = GitChangeGroups.FullPath(_repo.TopLevel, repoPath);
        return Path.GetRelativePath(_repo.Folder, full).Replace(Path.DirectorySeparatorChar, '/');
    }
}

public static class GitBlameParser
{
    /// <summary>
    /// Reads <c>blame --porcelain</c>: for each line a header "&lt;oid&gt; &lt;orig&gt; &lt;final&gt; [&lt;count&gt;]",
    /// the commit's fields the first time it appears, then the line's text after a tab (skipped: it may
    /// be in any encoding).
    /// </summary>
    public static IReadOnlyList<BlameLine> Parse(byte[] output)
    {
        var commits = new Dictionary<string, Fields>(StringComparer.Ordinal);
        var lines = new List<(string Oid, int Orig, int Final)>();
        Fields? current = null;
        int pos = 0;
        while (pos < output.Length)
        {
            int end = Array.IndexOf(output, (byte)'\n', pos);
            if (end < 0) end = output.Length;
            int len = end - pos;
            if (len > 0 && output[pos] == (byte)'\t')
            {
                pos = end + 1;   // the line's text
                continue;
            }
            var line = Encoding.UTF8.GetString(output, pos, len);
            pos = end + 1;
            if (line.Length == 0) continue;

            var space = line.IndexOf(' ');
            var key = space < 0 ? line : line[..space];
            var value = space < 0 ? "" : line[(space + 1)..];
            if (IsOid(key))
            {
                var parts = value.Split(' ');
                if (parts.Length < 2
                    || !int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out var orig)
                    || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var final))
                    continue;
                if (!commits.TryGetValue(key, out current)) commits[key] = current = new Fields { Oid = key };
                lines.Add((key, orig, final));
                continue;
            }
            if (current is null) continue;
            switch (key)
            {
                case "author": current.Author = value; break;
                case "author-mail": current.Mail = value.Trim('<', '>'); break;
                case "author-time":
                    if (long.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var t)) current.Time = t;
                    break;
                case "author-tz": current.Zone = value; break;
                case "summary": current.Summary = value; break;
                case "filename": current.Filename = value; break;
            }
        }

        var made = new Dictionary<string, BlameCommit>(StringComparer.Ordinal);
        var result = new List<BlameLine>(lines.Count);
        foreach (var (oid, orig, final) in lines)
        {
            if (!made.TryGetValue(oid, out var commit)) made[oid] = commit = commits[oid].ToCommit();
            result.Add(new BlameLine(final - 1, commit, orig - 1));
        }
        result.Sort((a, b) => a.Line.CompareTo(b.Line));
        return result;
    }

    private static bool IsOid(string s) => s.Length is 40 or 64 && s.All(Uri.IsHexDigit);

    private sealed class Fields
    {
        public string Oid = "";
        public string Author = "";
        public string Mail = "";
        public long Time;
        public string Zone = "+0000";
        public string Summary = "";
        public string? Filename;

        public BlameCommit ToCommit()
        {
            var offset = TimeSpan.Zero;
            if (Zone.Length == 5 && int.TryParse(Zone.AsSpan(1, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var h)
                && int.TryParse(Zone.AsSpan(3, 2), NumberStyles.Integer, CultureInfo.InvariantCulture, out var m))
                offset = new TimeSpan(h, m, 0) * (Zone[0] == '-' ? -1 : 1);
            var when = DateTimeOffset.FromUnixTimeSeconds(Time).ToOffset(offset);
            return new BlameCommit(Oid, Author, Mail, when, Summary, Filename);
        }
    }
}

/// <summary>Blame for the text in the editor, which may hold unsaved edits.</summary>
public static class BlameMap
{
    /// <summary>
    /// The commit of each line of <paramref name="shown"/>: a line that is unchanged from
    /// <paramref name="saved"/> (the text blame read) keeps its commit; an edited or new line has none.
    /// </summary>
    public static BlameCommit?[] ToShown(IReadOnlyList<BlameLine> blame, string? saved, string? shown)
    {
        var savedLines = TextLines.Split(saved).Lines;
        var shownLines = TextLines.Split(shown).Lines;
        var bySaved = new BlameCommit?[savedLines.Length];
        foreach (var b in blame)
            if (b.Line >= 0 && b.Line < bySaved.Length) bySaved[b.Line] = b.Commit;
        var result = new BlameCommit?[shownLines.Length];
        var blocks = TextDiff.Lines(savedLines, shownLines);
        int i = 0, j = 0;
        foreach (var block in blocks)
        {
            while (i < block.LeftStart && j < result.Length) result[j++] = bySaved[i++];
            i = block.LeftEnd;
            j = block.RightEnd;   // edited lines stay null
        }
        while (i < bySaved.Length && j < result.Length) result[j++] = bySaved[i++];
        return result;
    }

    /// <summary>Consecutive lines with the same commit (or the same "unsaved"), for drawing.</summary>
    public static IReadOnlyList<BlameGroup> Groups(IReadOnlyList<BlameCommit?> lines)
    {
        var groups = new List<BlameGroup>();
        int start = 0;
        for (int i = 1; i <= lines.Count; i++)
        {
            if (i < lines.Count && SameCommit(lines[i], lines[start])) continue;
            if (lines.Count > 0) groups.Add(new BlameGroup(start, i - start, lines[start]));
            start = i;
        }
        return groups;
    }

    private static bool SameCommit(BlameCommit? a, BlameCommit? b) =>
        a is null ? b is null : b is not null && a.Oid == b.Oid;
}
