// Reads `git status --porcelain=v2 -z --branch` (optionally with --ignored and -uall). The format is
// git's stable, machine-readable one: every record ends with NUL, paths are never quoted, and a
// rename's original path follows as a record of its own.
//
//   # branch.oid <commit> | (initial)
//   # branch.head <branch> | (detached)
//   # branch.upstream <upstream>
//   # branch.ab +<ahead> -<behind>
//   1 <XY> <sub> <mH> <mI> <mW> <hH> <hI> <path>
//   2 <XY> <sub> <mH> <mI> <mW> <hH> <hI> <X><score> <path> NUL <origPath>
//   u <XY> <sub> <m1> <m2> <m3> <mW> <h1> <h2> <h3> <path>
//   ? <path>
//   ! <path>

using System.Globalization;
using System.Text;

namespace Therion.Vcs;

public static class GitStatusParser
{
    /// <summary>Parses status output as git wrote it (UTF-8 bytes).</summary>
    public static RepoStatus Parse(ReadOnlySpan<byte> output) => Parse(Encoding.UTF8.GetString(output));

    /// <summary>
    /// Parses status output. Records git may add in later versions, and malformed ones, are skipped
    /// rather than failing the whole status.
    /// </summary>
    public static RepoStatus Parse(string output)
    {
        string? oid = null, head = null, upstream = null;
        int ahead = 0, behind = 0;
        bool sawAheadBehind = false;
        var entries = new List<GitFileEntry>();

        var records = (output ?? "").Split('\0');
        for (int i = 0; i < records.Length; i++)
        {
            var r = records[i];
            if (r.Length < 2) continue;
            switch (r[0])
            {
                case '#':
                    ParseHeader(r, ref oid, ref head, ref upstream, ref ahead, ref behind, ref sawAheadBehind);
                    break;
                case '1':
                {
                    var f = r.Split(' ', 9);
                    if (f.Length < 9 || f[1].Length != 2) break;
                    entries.Add(new GitFileEntry(f[8], Classify(f[1][0], f[1][1]), f[1][0], f[1][1]));
                    break;
                }
                case '2':
                {
                    var f = r.Split(' ', 10);
                    // The original path is the next record, whatever happens to this one.
                    string? original = i + 1 < records.Length ? records[++i] : null;
                    if (f.Length < 10 || f[1].Length != 2) break;
                    var state = f[1][1] == 'D' ? GitFileState.Deleted : GitFileState.Renamed;
                    entries.Add(new GitFileEntry(f[9], state, f[1][0], f[1][1], string.IsNullOrEmpty(original) ? null : original));
                    break;
                }
                case 'u':
                {
                    var f = r.Split(' ', 11);
                    if (f.Length < 11 || f[1].Length != 2) break;
                    entries.Add(new GitFileEntry(f[10], GitFileState.Conflicted, f[1][0], f[1][1]));
                    break;
                }
                case '?':
                    if (r[1] == ' ' && r.Length > 2) entries.Add(new GitFileEntry(r[2..], GitFileState.Untracked, '?', '?'));
                    break;
                case '!':
                    if (r[1] == ' ' && r.Length > 2) entries.Add(new GitFileEntry(r[2..], GitFileState.Ignored, '!', '!'));
                    break;
            }
        }

        // An upstream with no ahead/behind line: git could not find it (gone, or never fetched).
        bool gone = upstream is not null && !sawAheadBehind;
        return new RepoStatus(new GitBranchInfo(head, oid, upstream, ahead, behind, gone), entries);
    }

    private static void ParseHeader(string r, ref string? oid, ref string? head, ref string? upstream,
        ref int ahead, ref int behind, ref bool sawAheadBehind)
    {
        // "# key value"
        var f = r.Split(' ', 3);
        if (f.Length < 3) return;
        var value = f[2];
        switch (f[1])
        {
            case "branch.oid":
                oid = value == "(initial)" ? null : value;
                break;
            case "branch.head":
                head = value == "(detached)" ? null : value;
                break;
            case "branch.upstream":
                upstream = value;
                break;
            case "branch.ab":
            {
                var ab = value.Split(' ');
                if (ab.Length == 2
                    && int.TryParse(ab[0].TrimStart('+'), NumberStyles.None, CultureInfo.InvariantCulture, out var a)
                    && int.TryParse(ab[1].TrimStart('-'), NumberStyles.None, CultureInfo.InvariantCulture, out var b))
                {
                    ahead = a;
                    behind = b;
                    sawAheadBehind = true;
                }
                break;
            }
        }
    }

    /// <summary>The one state a <c>1</c> record's XY code shows as. Deleted wins (the file is gone
    /// or about to be), then a staged add or rename, then any other change.</summary>
    internal static GitFileState Classify(char x, char y)
    {
        if (x == 'D' || y == 'D') return GitFileState.Deleted;
        if (x == 'A') return GitFileState.Added;
        if (x is 'R' or 'C') return GitFileState.Renamed;
        return GitFileState.Modified;
    }
}
