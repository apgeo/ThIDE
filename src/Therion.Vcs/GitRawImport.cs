// Raw imports as their own commits: a survey file received from a phone, an instrument or a teammate
// (TopoDroid, Survex, Compass, GPX) is committed exactly as it arrived, before an import turns it into
// Therion and edits the survey files. The import's edits stay uncommitted for the user's own commit,
// and the original data stays traceable in the history.
//
// The commit holds the received files and nothing else. Anything else already staged (by a terminal,
// say) would be left out of the commit by git anyway, but the user may have staged it to commit next:
// the raw commit is skipped rather than made around it. Nothing is committed during a merge, revert or
// rebase, or for a file outside the repository or one .gitignore leaves out.

namespace Therion.Vcs;

public enum RawImportOutcome
{
    /// <summary>The received files were committed.</summary>
    Committed,
    /// <summary>The repository already has the files as they are: nothing to commit.</summary>
    Unchanged,
    /// <summary>A file is outside the repository (an import from elsewhere on the disk).</summary>
    NotInRepository,
    /// <summary>.gitignore leaves a file out (see <see cref="RawImportResult.Files"/>).</summary>
    Ignored,
    /// <summary>Other changes are staged (see <see cref="RawImportResult.Files"/>): skipped, so they are not mixed in or left behind.</summary>
    StagedChanges,
    /// <summary>A merge, revert, rebase or cherry-pick is in progress, or files are in conflict.</summary>
    Blocked,
    /// <summary>Git failed (see the message).</summary>
    Failed,
}

/// <param name="Files">Repository paths: the ignored files, or the other staged files.</param>
/// <param name="Commit">The new commit (when committed).</param>
public sealed record RawImportResult(RawImportOutcome Outcome, IReadOnlyList<string>? Files = null, string? Commit = null, string Message = "");

public sealed class GitRawImport
{
    private readonly GitRunner _runner;
    private readonly GitRepository _repo;

    public GitRawImport(GitRunner runner, GitRepository repo)
    {
        _runner = runner;
        _repo = repo;
    }

    private Task<GitResult> Run(IReadOnlyList<string> args, CancellationToken ct, GitRunOptions? options = null) =>
        _runner.RunAsync(_repo.Folder, args, options ?? GitRunOptions.Local, ct);

    /// <summary>Commits <paramref name="fullPaths"/> as they are on disk, alone, with <paramref name="message"/>.</summary>
    public async Task<RawImportResult> CommitAsync(IReadOnlyList<string> fullPaths, string message, CancellationToken ct = default)
    {
        var paths = new List<string>();
        foreach (var full in fullPaths)
        {
            if (GitStatusIndex.RelativePath(_repo.TopLevel, Path.GetFullPath(full)) is not { Length: > 0 } rel)
                return new RawImportResult(RawImportOutcome.NotInRepository);
            paths.Add(rel);
        }
        if (paths.Count == 0) return new RawImportResult(RawImportOutcome.Unchanged);

        var statusRun = await Run(GitRunner.StatusArgs(includeIgnored: false), ct).ConfigureAwait(false);
        if (!statusRun.Succeeded) return new RawImportResult(RawImportOutcome.Failed, Message: statusRun.Message);
        var status = GitStatusParser.Parse(statusRun.Output) with { Operation = _repo.DetectOperation() };
        if (status.Operation != GitOperation.None || status.HasConflicts) return new RawImportResult(RawImportOutcome.Blocked);

        var ours = new HashSet<string>(paths, StringComparer.Ordinal);
        var staged = status.Entries
            .Where(e => e.IndexCode is not ('.' or ' ' or '?' or '!') && !ours.Contains(e.Path) && (e.OriginalPath is null || !ours.Contains(e.OriginalPath)))
            .Select(e => e.Path).Distinct(StringComparer.Ordinal).OrderBy(p => p, StringComparer.Ordinal).ToList();
        if (staged.Count > 0) return new RawImportResult(RawImportOutcome.StagedChanges, staged);

        // A file .gitignore leaves out is not forced in: the project chose not to keep such files.
        var ignored = new List<string>();
        foreach (var p in paths)
        {
            // check-ignore takes path names (no "literal" magic); ":(top)" reads them from the top.
            var check = await Run(["check-ignore", "-q", "--", ":(top)" + p], ct).ConfigureAwait(false);
            if (check.ExitCode == 0 && check.StartError is null && !check.TimedOut) ignored.Add(p);
        }
        if (ignored.Count > 0) return new RawImportResult(RawImportOutcome.Ignored, ignored);

        using (var list = PathspecFile.Create(paths))
        {
            var add = await Run(["add", "-A", "--pathspec-from-file=" + list.Path, "--pathspec-file-nul"], ct).ConfigureAwait(false);
            if (!add.Succeeded) return new RawImportResult(RawImportOutcome.Failed, Message: add.Message);
        }
        var diffArgs = new List<string> { "diff", "--cached", "--quiet", "--no-ext-diff", "--no-textconv", "--" };
        diffArgs.AddRange(paths.Select(GitOperations.Pathspec));
        var diff = await Run(diffArgs, ct).ConfigureAwait(false);
        if (diff.ExitCode == 0 && diff.StartError is null && !diff.TimedOut) return new RawImportResult(RawImportOutcome.Unchanged);

        using (var list = PathspecFile.Create(paths))
        {
            var commit = await Run(["commit", "-m", message, "--pathspec-from-file=" + list.Path, "--pathspec-file-nul"], ct,
                new GitRunOptions { Timeout = GitOperations.HookTimeout }).ConfigureAwait(false);
            if (!commit.Succeeded) return new RawImportResult(RawImportOutcome.Failed, Message: commit.Message);
        }
        var head = await Run(["rev-parse", "--verify", "-q", "HEAD"], ct).ConfigureAwait(false);
        return new RawImportResult(RawImportOutcome.Committed, Commit: head.Succeeded ? head.OutputText.Trim() : null);
    }
}
