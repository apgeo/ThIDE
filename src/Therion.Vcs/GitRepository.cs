// Where a repository's parts are, as `git rev-parse` reports them, and the file checks that tell an
// operation in progress (a merge, rebase or cherry-pick) without running git again.

using System.Text;

namespace Therion.Vcs;

/// <param name="Folder">The folder git is run in (<c>git -C</c>): the folder ThIDE opened.</param>
/// <param name="TopLevel">The repository's working-tree root. It may be above <paramref name="Folder"/>.</param>
/// <param name="GitDir">This working tree's git folder (<c>.git</c>, or a worktree's own folder).</param>
/// <param name="CommonDir">The folder that holds refs and objects (the same as <paramref name="GitDir"/>
/// except in a linked worktree).</param>
public sealed record GitRepository(
    string Folder,
    string TopLevel,
    string GitDir,
    string CommonDir,
    string MergeHead,
    string RebaseMerge,
    string RebaseApply,
    string CherryPickHead,
    string RevertHead)
{
    /// <summary>The <c>rev-parse</c> arguments whose output <see cref="Parse"/> reads, in order.</summary>
    /// <remarks>
    /// Every path is asked for relative to the folder git runs in (<c>--show-cdup</c> rather than
    /// <c>--show-toplevel</c>, <c>--git-dir</c> rather than <c>--absolute-git-dir</c>), so it comes back
    /// spelt the way ThIDE spelt the folder. The absolute forms resolve symbolic links (macOS's /var is
    /// /private/var) and come back spelt differently from the paths ThIDE compares them with.
    /// </remarks>
    internal static readonly string[] RevParseArgs =
    [
        "rev-parse", "--show-cdup", "--git-dir", "--git-common-dir",
        "--git-path", "MERGE_HEAD",
        "--git-path", "rebase-merge",
        "--git-path", "rebase-apply",
        "--git-path", "CHERRY_PICK_HEAD",
        "--git-path", "REVERT_HEAD",
    ];

    /// <summary>
    /// Reads the output of <see cref="RevParseArgs"/> run in <paramref name="folder"/>: one path per
    /// line, relative ones taken from <paramref name="folder"/>. The first line is empty when the
    /// folder is the top level. Null when lines are missing.
    /// </summary>
    public static GitRepository? Parse(string output, string folder)
    {
        var lines = (output ?? "").Replace("\r\n", "\n").Split('\n');
        if (lines.Length < 8 || lines.Skip(1).Take(7).Any(string.IsNullOrWhiteSpace)) return null;
        string P(int i) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(Path.Combine(folder, lines[i].Trim())));
        return new GitRepository(Path.GetFullPath(folder), P(0), P(1), P(2), P(3), P(4), P(5), P(6), P(7));
    }

    public static GitRepository? Parse(byte[] output, string folder) => Parse(Encoding.UTF8.GetString(output), folder);

    /// <summary>The operation in progress, from the marker files git leaves while one runs.</summary>
    public GitOperation DetectOperation() => DetectOperation(File.Exists, Directory.Exists);

    internal GitOperation DetectOperation(Func<string, bool> fileExists, Func<string, bool> dirExists)
    {
        if (dirExists(RebaseMerge) || dirExists(RebaseApply)) return GitOperation.Rebase;
        if (fileExists(MergeHead)) return GitOperation.Merge;
        if (fileExists(CherryPickHead)) return GitOperation.CherryPick;
        if (fileExists(RevertHead)) return GitOperation.Revert;
        return GitOperation.None;
    }

    /// <summary>
    /// The folder at or above <paramref name="folder"/> that holds a <c>.git</c> folder or file, or null.
    /// A file check only, so it is safe before git is allowed to run here: it tells whether there is
    /// anything to offer git for.
    /// </summary>
    public static string? FindMarker(string folder)
    {
        if (string.IsNullOrEmpty(folder)) return null;
        string? at;
        try { at = Path.GetFullPath(folder); }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException) { return null; }
        for (; at is not null; at = Path.GetDirectoryName(at))
        {
            var marker = Path.Combine(at, ".git");
            try
            {
                if (Directory.Exists(marker) || File.Exists(marker)) return at;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }
        return null;
    }
}
