// The everyday history commands: the recent commits (for a picker), undo or amend the last commit
// while it is only local, revert a commit with a new one, and a quiet fetch that counts the commits
// that came in.
//
// Never anything that rewrites what others may have: undo and amend refuse once the last commit is on
// any remote-tracking branch (or on the upstream), and refuse a merge commit or the first commit.
// Undo moves the branch back one commit and keeps the changes in the files (like `reset --soft`),
// done with `update-ref <old>` so it only happens if the branch is still where it was checked.
// Revert makes a new commit that undoes an old one; it is safe whether or not that one was pushed. A
// revert that conflicts leaves REVERT_HEAD: its files are resolved like a merge's, then finished
// (`commit --no-edit`) or aborted (`revert --abort`).

using System.Globalization;
using System.Text;

namespace Therion.Vcs;

/// <summary>One commit, as a picker lists it.</summary>
public sealed record CommitInfo(string Oid, string Author, DateTimeOffset When, string Subject, int ParentCount)
{
    public string ShortOid => Oid.Length > 7 ? Oid[..7] : Oid;
    public bool IsMerge => ParentCount > 1;
}

/// <summary>Why the last commit may not be undone or amended.</summary>
public enum LastCommitBlock
{
    None,
    /// <summary>There is no commit yet.</summary>
    NoCommit,
    /// <summary>It is the first commit: there is nothing before it to go back to.</summary>
    FirstCommit,
    /// <summary>It is on a remote already: changing it would rewrite what others have.</summary>
    Pushed,
    /// <summary>It is a merge commit.</summary>
    Merge,
    /// <summary>No branch is checked out.</summary>
    Detached,
    /// <summary>A merge, revert, rebase or cherry-pick is in progress, or files are in conflict.</summary>
    Busy,
    /// <summary>The last commit is no longer the one the user chose (a commit was made meanwhile).</summary>
    Moved,
}

public sealed record LastCommitResult(LastCommitBlock Block, GitOpResult Run)
{
    public bool Succeeded => Block == LastCommitBlock.None && Run.Succeeded;
    public static LastCommitResult Blocked(LastCommitBlock block) => new(block, GitOpResult.Ok);
}

public enum RevertOutcome
{
    Done,
    /// <summary>Tracked files have changes: commit them or put them aside first.</summary>
    LocalChanges,
    /// <summary>A merge, revert, rebase or cherry-pick is in progress, or files are in conflict.</summary>
    Busy,
    /// <summary>The commit is a merge (reverting one needs a choice of side; not offered).</summary>
    Merge,
    /// <summary>The revert stopped with conflicts (<see cref="RevertResult.Files"/>): resolve, then finish or abort.</summary>
    Conflicts,
    /// <summary>Git failed; <see cref="RevertResult.Message"/> holds its words.</summary>
    Failed,
}

public sealed record RevertResult(RevertOutcome Outcome)
{
    public string Message { get; init; } = "";
    public IReadOnlyList<string> Files { get; init; } = [];
    /// <summary>Full paths of files git changed (to reload).</summary>
    public IReadOnlyList<string> ChangedPaths { get; init; } = [];
}

/// <summary>A quiet fetch and what it brought.</summary>
/// <param name="NewCommits">Commits on the upstream branch that were not there before the fetch.</param>
/// <param name="UpstreamOid">Where the upstream branch is after the fetch (null: no upstream).</param>
public sealed record FetchNews(GitOpResult Run, int NewCommits, string? UpstreamOid);

public sealed class GitHistory
{
    private readonly GitRunner _runner;
    private readonly GitRepository _repo;

    public GitHistory(GitRunner runner, GitRepository repo)
    {
        _runner = runner;
        _repo = repo;
    }

    private Task<GitResult> Run(IReadOnlyList<string> args, CancellationToken ct, GitRunOptions? options = null) =>
        _runner.RunAsync(_repo.Folder, args, options ?? GitRunOptions.Local, ct);

    // ---- reading ------------------------------------------------------------------------------

    /// <summary>The newest <paramref name="count"/> commits of the current branch (HEAD), newest first.</summary>
    public async Task<IReadOnlyList<CommitInfo>> RecentAsync(int count = 50, CancellationToken ct = default)
    {
        if (await HeadAsync(ct).ConfigureAwait(false) is null) return [];
        var r = await Run(["log", "-z", "--no-show-signature", "--no-color", "-n", count.ToString(CultureInfo.InvariantCulture),
            "--format=%H%x1f%an%x1f%ct%x1f%P%x1f%s", "HEAD", "--"], ct).ConfigureAwait(false);
        if (!r.Succeeded) throw new GitCommandException(r);
        return ParseLog(r.Output);
    }

    /// <summary>Reads <c>log -z --format=%H%x1f%an%x1f%ct%x1f%P%x1f%s</c>.</summary>
    internal static IReadOnlyList<CommitInfo> ParseLog(byte[] output)
    {
        var list = new List<CommitInfo>();
        foreach (var record in Encoding.UTF8.GetString(output).Split('\0'))
        {
            var f = record.Trim('\n').Split('\x1f');
            if (f.Length < 5 || f[0].Length == 0) continue;
            var when = long.TryParse(f[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var t)
                ? DateTimeOffset.FromUnixTimeSeconds(t) : DateTimeOffset.MinValue;
            var parents = f[3].Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
            list.Add(new CommitInfo(f[0], f[1], when, f[4], parents));
        }
        return list;
    }

    /// <summary>The last commit, or null before the first one.</summary>
    public async Task<CommitInfo?> LastCommitAsync(CancellationToken ct = default) =>
        (await RecentAsync(1, ct).ConfigureAwait(false)).FirstOrDefault();

    /// <summary>The full message of <paramref name="oid"/> (subject and body).</summary>
    public async Task<string> MessageAsync(string oid, CancellationToken ct = default)
    {
        var r = await Run(["log", "-1", "--no-show-signature", "--format=%B", oid, "--"], ct).ConfigureAwait(false);
        return r.Succeeded ? r.OutputText.TrimEnd() : "";
    }

    private async Task<string?> HeadAsync(CancellationToken ct)
    {
        var r = await Run(["rev-parse", "-q", "--verify", "HEAD^{commit}"], ct).ConfigureAwait(false);
        return r.Succeeded ? r.OutputText.Trim() : null;
    }

    /// <summary>
    /// Whether <paramref name="oid"/> is on a remote: contained in any remote-tracking branch, or in
    /// the current branch's upstream (which may be a local branch).
    /// </summary>
    public async Task<bool> IsPushedAsync(string oid, CancellationToken ct = default)
    {
        var refs = await Run(["for-each-ref", "--count=1", "--format=%(refname)", "--contains", oid, "refs/remotes/"], ct).ConfigureAwait(false);
        if (!refs.Succeeded) throw new GitCommandException(refs);
        if (refs.OutputText.Trim().Length > 0) return true;
        var upstream = await Run(["rev-parse", "-q", "--verify", "@{upstream}^{commit}"], ct).ConfigureAwait(false);
        if (!upstream.Succeeded) return false;
        // Exit 0: an ancestor (pushed); 1: not; anything else is an error.
        var ancestor = await Run(["merge-base", "--is-ancestor", oid, upstream.OutputText.Trim()], ct).ConfigureAwait(false);
        if (ancestor.ExitCode is 0 or 1 && !ancestor.TimedOut && !ancestor.Cancelled && ancestor.StartError is null) return ancestor.ExitCode == 0;
        throw new GitCommandException(ancestor);
    }

    // ---- undo and amend the last commit -----------------------------------------------------------

    /// <summary>What stops undo or amend of the last commit (<see cref="LastCommitBlock.None"/>: nothing), and the commit.</summary>
    public async Task<(LastCommitBlock Block, CommitInfo? Commit)> CheckLastCommitAsync(CancellationToken ct = default)
    {
        var status = await StatusAsync(ct).ConfigureAwait(false);
        if (status.Operation != GitOperation.None || status.HasConflicts) return (LastCommitBlock.Busy, null);
        if (status.Branch.IsInitial) return (LastCommitBlock.NoCommit, null);
        if (status.Branch.IsDetached) return (LastCommitBlock.Detached, null);
        var last = await LastCommitAsync(ct).ConfigureAwait(false);
        if (last is null) return (LastCommitBlock.NoCommit, null);
        if (last.IsMerge) return (LastCommitBlock.Merge, last);
        if (last.ParentCount == 0) return (LastCommitBlock.FirstCommit, last);
        if (await IsPushedAsync(last.Oid, ct).ConfigureAwait(false)) return (LastCommitBlock.Pushed, last);
        return (LastCommitBlock.None, last);
    }

    /// <summary>
    /// Undoes the last commit when it is only local: the branch goes back one commit and its changes
    /// stay in the files, staged. <paramref name="expected"/> is the commit the user saw: if the branch
    /// moved since, nothing happens.
    /// </summary>
    public async Task<LastCommitResult> UndoLastCommitAsync(string expected, CancellationToken ct = default)
    {
        var (block, last) = await CheckLastCommitAsync(ct).ConfigureAwait(false);
        if (block != LastCommitBlock.None) return LastCommitResult.Blocked(block);
        if (!string.Equals(last!.Oid, expected, StringComparison.OrdinalIgnoreCase)) return LastCommitResult.Blocked(LastCommitBlock.Moved);
        var parent = await Run(["rev-parse", "-q", "--verify", last.Oid + "^1"], ct).ConfigureAwait(false);
        if (!parent.Succeeded) return LastCommitResult.Blocked(LastCommitBlock.FirstCommit);
        // update-ref with the old value: only if the branch is still at that commit. The index (the
        // committed changes, staged) and the files are left as they are.
        var r = await Run(["update-ref", "-m", "undo last commit", "HEAD", parent.OutputText.Trim(), last.Oid], ct).ConfigureAwait(false);
        return new LastCommitResult(LastCommitBlock.None, GitOpResult.From(r));
    }

    /// <summary>
    /// Amends the last commit when it is only local: a new message, and the current state of
    /// <paramref name="files"/> added to it (none: the message only). Other staged changes stay out.
    /// </summary>
    /// <param name="expected">The commit the user saw (null: whatever is last).</param>
    public async Task<LastCommitResult> AmendAsync(IReadOnlyList<GitFileEntry> files, string message, string? expected = null, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(message)) throw new ArgumentException("A commit message is needed.", nameof(message));
        var (block, last) = await CheckLastCommitAsync(ct).ConfigureAwait(false);
        if (block != LastCommitBlock.None) return LastCommitResult.Blocked(block);
        if (expected is not null && !string.Equals(last!.Oid, expected, StringComparison.OrdinalIgnoreCase)) return LastCommitResult.Blocked(LastCommitBlock.Moved);
        var hooks = new GitRunOptions { Timeout = GitOperations.HookTimeout };
        if (files.Count == 0)
        {
            var only = await Run(["commit", "--amend", "--only", "--allow-empty", "-m", message.Trim()], ct, hooks).ConfigureAwait(false);
            return new LastCommitResult(LastCommitBlock.None, GitOpResult.From(only));
        }
        var toAdd = files.Select(f => f.Path).ToList();
        var toCommit = files.SelectMany(f => f.OriginalPath is { } old ? new[] { f.Path, old } : [f.Path]).Distinct().ToList();
        using (var addList = PathspecFile.Create(toAdd))
        {
            var add = await Run(["add", "-A", "--pathspec-from-file=" + addList.Path, "--pathspec-file-nul"], ct).ConfigureAwait(false);
            if (!add.Succeeded) return new LastCommitResult(LastCommitBlock.None, GitOpResult.From(add));
        }
        using var commitList = PathspecFile.Create(toCommit);
        var commit = await Run(["commit", "--amend", "-m", message.Trim(), "--pathspec-from-file=" + commitList.Path, "--pathspec-file-nul"], ct, hooks)
            .ConfigureAwait(false);
        return new LastCommitResult(LastCommitBlock.None, GitOpResult.From(commit));
    }

    // ---- revert -------------------------------------------------------------------------------

    /// <summary>
    /// A new commit that undoes <paramref name="oid"/> (<c>revert --no-edit</c>). Refused while tracked
    /// files have changes (they could be mixed into the revert) or something is in progress.
    /// </summary>
    public async Task<RevertResult> RevertAsync(string oid, CancellationToken ct = default)
    {
        var status = await StatusAsync(ct).ConfigureAwait(false);
        if (status.Operation != GitOperation.None || status.HasConflicts) return new RevertResult(RevertOutcome.Busy);
        if (status.Changes.Any(e => e.State != GitFileState.Untracked)) return new RevertResult(RevertOutcome.LocalChanges);
        var commit = (await Run(["log", "-1", "-z", "--no-show-signature", "--format=%H%x1f%an%x1f%ct%x1f%P%x1f%s", oid, "--"], ct).ConfigureAwait(false));
        if (!commit.Succeeded) return new RevertResult(RevertOutcome.Failed) { Message = commit.Message };
        var info = ParseLog(commit.Output).FirstOrDefault();
        if (info is null) return new RevertResult(RevertOutcome.Failed);
        if (info.IsMerge) return new RevertResult(RevertOutcome.Merge);

        var before = await HeadAsync(ct).ConfigureAwait(false);
        var r = await Run(["revert", "--no-edit", info.Oid], ct, new GitRunOptions { Timeout = GitOperations.HookTimeout }).ConfigureAwait(false);
        if (r.Succeeded)
            return new RevertResult(RevertOutcome.Done) { ChangedPaths = before is null ? [] : await ChangedAsync(before, "HEAD", ct).ConfigureAwait(false) };
        var after = await StatusAsync(ct).ConfigureAwait(false);
        if (after.HasConflicts || after.Operation == GitOperation.Revert)
            return new RevertResult(RevertOutcome.Conflicts)
            {
                Files = after.Entries.Where(e => e.State == GitFileState.Conflicted).Select(e => e.Path).OrderBy(p => p, StringComparer.Ordinal).ToList(),
                ChangedPaths = before is null ? [] : await ChangedAsync(before, null, ct).ConfigureAwait(false),
                Message = r.Message,
            };
        return new RevertResult(RevertOutcome.Failed) { Message = r.Message };
    }

    // ---- fetch and count -----------------------------------------------------------------------

    /// <summary>
    /// Fetches without asking anything (no sign-in question is shown) and counts the commits that
    /// arrived on the upstream branch.
    /// </summary>
    public async Task<FetchNews> FetchAndCountAsync(IGitOperations ops, CancellationToken ct = default)
    {
        var before = await UpstreamOidAsync(ct).ConfigureAwait(false);
        var fetch = await ops.FetchAsync(null, interactive: false, ct).ConfigureAwait(false);
        var after = await UpstreamOidAsync(ct).ConfigureAwait(false);
        if (!fetch.Succeeded || after is null || after == before) return new FetchNews(fetch, 0, after);
        // Before the first fetch with an upstream, count what HEAD does not have.
        var range = (before ?? "HEAD") + ".." + after;
        var count = await Run(["rev-list", "--count", range, "--"], ct).ConfigureAwait(false);
        var n = count.Succeeded && int.TryParse(count.OutputText.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var c) ? c : 0;
        return new FetchNews(fetch, n, after);
    }

    /// <summary>The commit the upstream branch is at, or null without one.</summary>
    public async Task<string?> UpstreamOidAsync(CancellationToken ct = default)
    {
        var r = await Run(["rev-parse", "-q", "--verify", "@{upstream}^{commit}"], ct).ConfigureAwait(false);
        return r.Succeeded ? r.OutputText.Trim() : null;
    }

    // ---- helpers -------------------------------------------------------------------------------

    private async Task<IReadOnlyList<string>> ChangedAsync(string from, string? to, CancellationToken ct)
    {
        var args = new List<string> { "diff", "--name-only", "-z", "--no-renames", "--no-ext-diff", "--no-textconv", from };
        if (to is not null) args.Add(to);
        var r = await Run(args, ct).ConfigureAwait(false);
        return r.Succeeded
            ? GitOperations.SplitZ(r.Output).Select(p => GitChangeGroups.FullPath(_repo.TopLevel, p)).ToList()
            : [];
    }

    private async Task<RepoStatus> StatusAsync(CancellationToken ct)
    {
        var r = await Run(GitRunner.StatusArgs(includeIgnored: false), ct).ConfigureAwait(false);
        if (!r.Succeeded) throw new GitCommandException(r);
        return GitStatusParser.Parse(r.Output) with { Operation = _repo.DetectOperation() };
    }
}
