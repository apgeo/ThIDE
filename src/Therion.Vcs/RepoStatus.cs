// What `git status` says about a repository: the branch, its upstream, and one entry per file that
// is not in step with the last commit. Plain data, built by GitStatusParser; no git runs here.

namespace Therion.Vcs;

/// <summary>A file's state as the Explorer shows it: one letter badge and one colour per state.</summary>
public enum GitFileState
{
    /// <summary>In step with the last commit (not listed by git status).</summary>
    Unchanged = 0,
    /// <summary>Excluded by <c>.gitignore</c>: shown dimmed, without a badge.</summary>
    Ignored,
    /// <summary>New and not yet in git.</summary>
    Untracked,
    /// <summary>New and staged.</summary>
    Added,
    /// <summary>Renamed or copied (staged).</summary>
    Renamed,
    /// <summary>Changed since the last commit (staged, unstaged or both).</summary>
    Modified,
    /// <summary>Deleted in the index or the working tree.</summary>
    Deleted,
    /// <summary>Unmerged: both sides changed it during a merge, rebase or cherry-pick.</summary>
    Conflicted,
}

/// <summary>An operation git has started and not finished in this repository.</summary>
public enum GitOperation { None, Merge, Rebase, CherryPick, Revert }

/// <summary>
/// One line of <c>git status --porcelain=v2</c>.
/// </summary>
/// <param name="Path">Repository-relative, with <c>/</c> separators. A folder (an ignored folder
/// listed as a whole) ends with <c>/</c>.</param>
/// <param name="IndexCode">The X of git's XY code: the change staged in the index (<c>.</c> for none;
/// <c>?</c> untracked, <c>!</c> ignored).</param>
/// <param name="WorktreeCode">The Y of git's XY code: the change in the working tree.</param>
/// <param name="OriginalPath">For a rename or copy, the path it came from.</param>
public sealed record GitFileEntry(string Path, GitFileState State, char IndexCode, char WorktreeCode, string? OriginalPath = null)
{
    public bool IsDirectory => Path.EndsWith('/');

    /// <summary>The badge letter the Explorer shows (empty for unchanged and ignored).</summary>
    public string Badge => BadgeFor(State);

    public static string BadgeFor(GitFileState state) => state switch
    {
        GitFileState.Modified => "M",
        GitFileState.Added => "A",
        GitFileState.Untracked => "U",
        GitFileState.Deleted => "D",
        GitFileState.Renamed => "R",
        GitFileState.Conflicted => "!",
        _ => "",
    };
}

/// <summary>The branch part of <c>git status --branch</c>.</summary>
/// <param name="Head">The branch name, or null for a detached HEAD.</param>
/// <param name="Oid">The commit HEAD points at, or null before the first commit.</param>
/// <param name="Upstream">The upstream branch (<c>origin/main</c>), or null when there is none.</param>
/// <param name="Ahead">Commits on this branch that the upstream does not have.</param>
/// <param name="Behind">Commits on the upstream that this branch does not have.</param>
/// <param name="UpstreamGone">An upstream is set but git could not compare with it (the remote
/// branch is gone, or was never fetched).</param>
public sealed record GitBranchInfo(string? Head, string? Oid, string? Upstream, int Ahead, int Behind, bool UpstreamGone = false)
{
    public static GitBranchInfo Unknown { get; } = new(null, null, null, 0, 0);
    public bool IsDetached => Head is null && Oid is not null;
    public bool IsInitial => Oid is null;
    public string? ShortOid => Oid is { Length: > 7 } o ? o[..7] : Oid;
}

/// <summary>A snapshot of one repository's status.</summary>
public sealed record RepoStatus(GitBranchInfo Branch, IReadOnlyList<GitFileEntry> Entries, GitOperation Operation = GitOperation.None)
{
    public static RepoStatus Empty { get; } = new(GitBranchInfo.Unknown, []);

    public int ConflictCount => Entries.Count(e => e.State == GitFileState.Conflicted);
    public bool HasConflicts => Entries.Any(e => e.State == GitFileState.Conflicted);

    /// <summary>Entries that are changes (everything but ignored files).</summary>
    public IEnumerable<GitFileEntry> Changes => Entries.Where(e => e.State is not (GitFileState.Ignored or GitFileState.Unchanged));
}
