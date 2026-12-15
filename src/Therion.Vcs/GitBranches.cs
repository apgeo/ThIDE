// Branches: list the local and remote-tracking ones, create one (from HEAD or a commit), switch to one
// (a remote-tracking branch gets a local branch that tracks it), and delete a local branch that is
// already merged. Never destructive: switching refuses while tracked files have changes or something
// is in progress (the caller may put the work aside first), and deleting uses `branch -d`, which git
// itself refuses for a branch whose commits are on no other branch.

using System.Globalization;
using System.Text;

namespace Therion.Vcs;

/// <summary>One branch.</summary>
/// <param name="Name">The short name: "main", or "origin/main" for a remote-tracking branch.</param>
/// <param name="Upstream">The branch it tracks ("origin/main"), or null.</param>
public sealed record BranchInfo(string Name, string RefName, string Oid, bool IsRemote, bool IsCurrent, string? Upstream,
    DateTimeOffset When, string Subject)
{
    /// <summary>Merged into the current branch (a local branch that may be deleted safely).</summary>
    public bool IsMerged { get; init; }

    /// <summary>For a remote-tracking branch: the remote ("origin").</summary>
    public string? Remote => IsRemote && Name.IndexOf('/') is > 0 and var i ? Name[..i] : null;

    /// <summary>The local name switching to it uses: the name without the remote.</summary>
    public string LocalName => IsRemote && Name.IndexOf('/') is > 0 and var i ? Name[(i + 1)..] : Name;

    public string ShortOid => Oid.Length > 7 ? Oid[..7] : Oid;
}

public enum BranchNameProblem { None, Empty, Invalid, Exists }

public enum SwitchOutcome
{
    Done,
    /// <summary>Already on that branch.</summary>
    AlreadyThere,
    /// <summary>Tracked files have changes: commit them or put them aside first.</summary>
    LocalChanges,
    /// <summary>A merge, revert, rebase or cherry-pick is in progress, or files are in conflict.</summary>
    Busy,
    /// <summary>Git refused or failed (its words in <see cref="SwitchResult.Message"/>), e.g. an untracked
    /// file would be overwritten.</summary>
    Failed,
}

public sealed record SwitchResult(SwitchOutcome Outcome)
{
    public string Message { get; init; } = "";
    /// <summary>The branch now checked out.</summary>
    public string Branch { get; init; } = "";
    /// <summary>Full paths of files that differ between the old and the new branch (to reload).</summary>
    public IReadOnlyList<string> ChangedPaths { get; init; } = [];
    /// <summary>The project's automation files (hooks, tasks, macros) differ between the two branches.</summary>
    public AutomationChange? Automation { get; init; }
}

public enum DeleteBranchOutcome { Done, Current, NotMerged, Failed }

public sealed record DeleteBranchResult(DeleteBranchOutcome Outcome, string Message = "");

public sealed class GitBranches
{
    private readonly GitRunner _runner;
    private readonly GitRepository _repo;

    public GitBranches(GitRunner runner, GitRepository repo)
    {
        _runner = runner;
        _repo = repo;
    }

    private Task<GitResult> Run(IReadOnlyList<string> args, CancellationToken ct, bool background = false) =>
        _runner.RunAsync(_repo.Folder, args, new GitRunOptions { Background = background }, ct);

    internal const string ListFormat = "--format=%(refname)%00%(objectname)%00%(upstream:short)%00%(HEAD)%00%(committerdate:unix)%00%(subject)";

    /// <summary>The local branches, then the remote-tracking ones (each by name), with which local ones are merged.</summary>
    public async Task<IReadOnlyList<BranchInfo>> ListAsync(CancellationToken ct = default)
    {
        var r = await Run(["for-each-ref", ListFormat, "refs/heads", "refs/remotes"], ct, background: true).ConfigureAwait(false);
        if (!r.Succeeded) throw new GitCommandException(r);
        var merged = new HashSet<string>(StringComparer.Ordinal);
        var m = await Run(["for-each-ref", "--merged", "HEAD", "--format=%(refname)", "refs/heads"], ct, background: true).ConfigureAwait(false);
        if (m.Succeeded)
            foreach (var line in m.OutputText.Split('\n', StringSplitOptions.RemoveEmptyEntries)) merged.Add(line.Trim());
        return GitBranchParser.Parse(r.Output, merged);
    }

    /// <summary>What is wrong with <paramref name="name"/> as a new local branch's name (<see cref="BranchNameProblem.None"/>: nothing).</summary>
    public async Task<BranchNameProblem> CheckNameAsync(string name, CancellationToken ct = default)
    {
        name = name.Trim();
        if (name.Length == 0) return BranchNameProblem.Empty;
        if (!LooksValid(name)) return BranchNameProblem.Invalid;
        var valid = await Run(["check-ref-format", "--branch", name], ct, background: true).ConfigureAwait(false);
        if (!valid.Succeeded) return BranchNameProblem.Invalid;
        var exists = await Run(["rev-parse", "-q", "--verify", "refs/heads/" + name], ct, background: true).ConfigureAwait(false);
        return exists.Succeeded ? BranchNameProblem.Exists : BranchNameProblem.None;
    }

    /// <summary>A quick check before git's own: no option-like or path-breaking names.</summary>
    public static bool LooksValid(string name) =>
        name.Length > 0 && !name.StartsWith('-') && !name.StartsWith('/') && !name.EndsWith('/') && !name.EndsWith(".lock", StringComparison.Ordinal)
        && !name.Contains("..", StringComparison.Ordinal) && !name.Contains("@{", StringComparison.Ordinal) && name != "@" && name != "HEAD"
        && !name.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '~' or '^' or ':' or '?' or '*' or '[' or '\\');

    /// <summary>Creates local branch <paramref name="name"/> at <paramref name="startPoint"/> (null: HEAD); does not switch to it.</summary>
    public async Task<GitOpResult> CreateAsync(string name, string? startPoint, CancellationToken ct = default)
    {
        name = name.Trim();
        if (!LooksValid(name)) return new GitOpResult(false, "invalid branch name");
        var r = await Run(["branch", "--no-track", name, startPoint ?? "HEAD"], ct).ConfigureAwait(false);
        return GitOpResult.From(r);
    }

    /// <summary>
    /// Switches to <paramref name="branch"/>. A remote-tracking branch is switched to through a local
    /// branch of the same name that tracks it (made when there is none). Refused while tracked files
    /// have changes or something is in progress; untracked files stay (git refuses when one would be
    /// overwritten).
    /// </summary>
    /// <param name="scope">The opened folder, to tell whether its automation files differ between the branches.</param>
    public async Task<SwitchResult> SwitchAsync(BranchInfo branch, SyncScope? scope = null, CancellationToken ct = default)
    {
        var status = await StatusAsync(ct).ConfigureAwait(false);
        if (status.Operation != GitOperation.None || status.HasConflicts) return new SwitchResult(SwitchOutcome.Busy);
        var target = branch.LocalName;
        if (!branch.IsRemote && (branch.IsCurrent || status.Branch.Head == target))
            return new SwitchResult(SwitchOutcome.AlreadyThere) { Branch = target };
        if (status.Changes.Any(e => e.State != GitFileState.Untracked)) return new SwitchResult(SwitchOutcome.LocalChanges);

        var before = await HeadAsync(ct).ConfigureAwait(false);
        GitResult r;
        if (!branch.IsRemote)
            r = await Run(["switch", "--no-guess", target], ct).ConfigureAwait(false);
        else
        {
            var local = await Run(["rev-parse", "-q", "--verify", "refs/heads/" + target], ct, background: true).ConfigureAwait(false);
            r = local.Succeeded
                ? await Run(["switch", "--no-guess", target], ct).ConfigureAwait(false)
                : await Run(["switch", "--no-guess", "-c", target, "--track", branch.Name], ct).ConfigureAwait(false);
        }
        if (!r.Succeeded) return new SwitchResult(SwitchOutcome.Failed) { Message = r.Message };

        var after = await HeadAsync(ct).ConfigureAwait(false);
        IReadOnlyList<string> changed = [];
        AutomationChange? automation = null;
        if (before is not null && after is not null && before != after)
        {
            var names = await Run(["diff", "--name-only", "-z", "--no-renames", "--no-ext-diff", "--no-textconv", before, after, "--"], ct).ConfigureAwait(false);
            var repoPaths = names.Succeeded ? GitOperations.SplitZ(names.Output) : [];
            changed = repoPaths.Select(p => GitChangeGroups.FullPath(_repo.TopLevel, p)).ToList();
            if (scope is not null && GitStatusIndex.RelativePath(scope.TopLevel, scope.ProjectFolder) is { } prefix)
            {
                var auto = repoPaths.Where(p => SyncEngine.IsAutomationFile(p, prefix)).OrderBy(p => p, StringComparer.Ordinal).ToList();
                if (auto.Count > 0)
                {
                    var diff = await new GitOperations(_runner, _repo).DiffAsync(before, after, auto, ct).ConfigureAwait(false);
                    automation = new AutomationChange(auto, diff);
                }
            }
        }
        return new SwitchResult(SwitchOutcome.Done) { Branch = target, ChangedPaths = changed, Automation = automation };
    }

    /// <summary>Deletes a local branch that is merged (<c>branch -d</c>); never the current one.</summary>
    public async Task<DeleteBranchResult> DeleteAsync(BranchInfo branch, CancellationToken ct = default)
    {
        if (branch.IsRemote) return new DeleteBranchResult(DeleteBranchOutcome.Failed, "remote-tracking branch");
        if (branch.IsCurrent) return new DeleteBranchResult(DeleteBranchOutcome.Current);
        var status = await StatusAsync(ct).ConfigureAwait(false);
        if (status.Branch.Head == branch.Name) return new DeleteBranchResult(DeleteBranchOutcome.Current);
        var r = await Run(["branch", "-d", "--", branch.Name], ct).ConfigureAwait(false);
        if (r.Succeeded)
        {
            // The refs that remember the last bundle file exchanged for this branch go with it.
            // Best effort: a missing ref is not an error and a failure here does not undo the delete.
            foreach (var bundleRef in new[] { GitBundles.SentRef(branch.Name), GitBundles.ReceivedRef(branch.Name) })
                await Run(["update-ref", "-d", bundleRef], ct, background: true).ConfigureAwait(false);
            return new DeleteBranchResult(DeleteBranchOutcome.Done);
        }
        // Still there and not merged: git refused for that reason (its words say so in the user's language).
        var merged = await Run(["for-each-ref", "--merged", "HEAD", "--format=%(refname)", "refs/heads/" + branch.Name], ct, background: true).ConfigureAwait(false);
        return merged.Succeeded && merged.OutputText.Trim().Length == 0
            ? new DeleteBranchResult(DeleteBranchOutcome.NotMerged, r.Message)
            : new DeleteBranchResult(DeleteBranchOutcome.Failed, r.Message);
    }

    private async Task<string?> HeadAsync(CancellationToken ct)
    {
        var r = await Run(["rev-parse", "-q", "--verify", "HEAD^{commit}"], ct, background: true).ConfigureAwait(false);
        return r.Succeeded ? r.OutputText.Trim() : null;
    }

    private async Task<RepoStatus> StatusAsync(CancellationToken ct)
    {
        var r = await Run(GitRunner.StatusArgs(includeIgnored: false), ct).ConfigureAwait(false);
        if (!r.Succeeded) throw new GitCommandException(r);
        return GitStatusParser.Parse(r.Output) with { Operation = _repo.DetectOperation() };
    }
}

public static class GitBranchParser
{
    /// <summary>Reads <c>for-each-ref</c> with <see cref="GitBranches.ListFormat"/>: one branch per line,
    /// fields NUL-separated. Symbolic remote HEADs (origin/HEAD) are left out.</summary>
    public static IReadOnlyList<BranchInfo> Parse(byte[] output, IReadOnlySet<string>? merged = null)
    {
        var list = new List<BranchInfo>();
        foreach (var line in Encoding.UTF8.GetString(output).Split('\n'))
        {
            var f = line.Split('\0');
            if (f.Length < 6 || f[0].Length == 0) continue;
            var refName = f[0];
            bool remote;
            string name;
            if (refName.StartsWith("refs/heads/", StringComparison.Ordinal)) { remote = false; name = refName["refs/heads/".Length..]; }
            else if (refName.StartsWith("refs/remotes/", StringComparison.Ordinal)) { remote = true; name = refName["refs/remotes/".Length..]; }
            else continue;
            if (remote && name.EndsWith("/HEAD", StringComparison.Ordinal)) continue;
            var when = long.TryParse(f[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var t)
                ? DateTimeOffset.FromUnixTimeSeconds(t) : DateTimeOffset.MinValue;
            list.Add(new BranchInfo(name, refName, f[1], remote, f[3] == "*", f[2].Length == 0 ? null : f[2], when, f[5])
            {
                IsMerged = !remote && merged?.Contains(refName) == true,
            });
        }
        return list.OrderBy(b => b.IsRemote).ThenBy(b => b.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}
