// Runs the git command line to find which lines of a file changed since a base revision. Quiet by
// design: no git on PATH, a file outside any repository, an unborn branch or a git error all give
// "no information" (null), never an exception or a dialog.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Therion.Build.Automation;

namespace Therion.Build.Git;

/// <summary>What the changes are measured against.</summary>
public enum GitDiffBase
{
    /// <summary>The last commit (<c>HEAD</c>): what is not committed yet.</summary>
    Head = 0,
    /// <summary>Where the current branch left the default branch: everything this branch changes.</summary>
    MergeBase = 1,
    /// <summary>Any branch, tag or commit the user named (the ref passed alongside).</summary>
    Ref = 2,
}

/// <summary>Runs one git command; returns its exit code and standard output, or null when git could not run.</summary>
public delegate Task<(int ExitCode, string Output)?> GitCommandRunner(string workingDirectory, IReadOnlyList<string> args, CancellationToken ct);

public sealed class GitLineChangeReader
{
    private readonly GitCommandRunner _git;

    public GitLineChangeReader(GitCommandRunner? git = null) => _git = git ?? RunGitAsync;

    /// <summary>
    /// The changed lines of <paramref name="filePath"/> against <paramref name="diffBase"/>, or null when
    /// git cannot say (not installed, not in a repository, no commit yet, the base cannot be found).
    /// A file git does not track counts as entirely added.
    /// </summary>
    public async Task<IReadOnlyList<GitLineChange>?> ReadAsync(string filePath, GitDiffBase diffBase, string? baseRef = null, CancellationToken ct = default) =>
        (await ReadAsync(filePath, diffBase, baseRef, elements: false, ct).ConfigureAwait(false))?.Changes;

    /// <summary>
    /// Like <see cref="ReadAsync(string, GitDiffBase, string?, CancellationToken)"/>, for a .th2 sketch:
    /// element by element (<see cref="Th2ElementDiff"/>), so an element that only moved within the file is
    /// <see cref="GitLineChangeKind.Reordered"/> instead of removed and added. Falls back to the line diff
    /// when the base version cannot be read or either version does not parse.
    /// </summary>
    public async Task<IReadOnlyList<GitLineChange>?> ReadSketchAsync(string filePath, GitDiffBase diffBase, string? baseRef = null, CancellationToken ct = default) =>
        (await ReadAsync(filePath, diffBase, baseRef, elements: true, ct).ConfigureAwait(false))?.Changes;

    /// <summary>
    /// Like <see cref="ReadSketchAsync"/>, with the outlines of the removed elements
    /// (<see cref="Th2ElementDiff.ComputeWithGhosts"/>); the line diff it falls back to has none.
    /// </summary>
    public Task<Th2SketchChanges?> ReadSketchChangesAsync(string filePath, GitDiffBase diffBase, string? baseRef = null, CancellationToken ct = default) =>
        ReadAsync(filePath, diffBase, baseRef, elements: true, ct);

    private async Task<Th2SketchChanges?> ReadAsync(string filePath, GitDiffBase diffBase, string? baseRef, bool elements, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return null;
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        if (string.IsNullOrEmpty(dir)) return null;

        var inside = await _git(dir, ["rev-parse", "--is-inside-work-tree"], ct).ConfigureAwait(false);
        if (inside is not { ExitCode: 0 } || !inside.Value.Output.Trim().Equals("true", StringComparison.Ordinal)) return null;

        // -z --full-name: the path from the repository's top, unquoted, for `git show <rev>:<path>`.
        var tracked = await _git(dir, ["ls-files", "-z", "--full-name", "--error-unmatch", "--", filePath], ct).ConfigureAwait(false);
        if (tracked is null) return null;
        if (tracked.Value.ExitCode != 0) return Th2SketchChanges.Lines(GitDiffParser.Untracked(await CountLinesAsync(filePath, ct).ConfigureAwait(false)));

        string? revision = diffBase switch
        {
            GitDiffBase.MergeBase => await MergeBaseAsync(dir, ct).ConfigureAwait(false),
            GitDiffBase.Ref => await ResolveCommitAsync(dir, baseRef, ct).ConfigureAwait(false),
            _ => "HEAD",
        };
        if (revision is null) return null;

        if (elements && tracked.Value.Output.Split('\0')[0].Trim('\r', '\n') is { Length: > 0 } gitPath)
        {
            var shown = await _git(dir, ["show", "--no-textconv", revision + ":" + gitPath], ct).ConfigureAwait(false);
            if (shown is { ExitCode: 0 } && await ReadTextAsync(filePath, ct).ConfigureAwait(false) is { } current
                && Th2ElementDiff.ComputeWithGhosts(shown.Value.Output, current) is { } byElement)
                return byElement;
        }

        var diff = await _git(dir,
            ["-c", "core.quotepath=off", "diff", "--no-color", "--no-ext-diff", "--no-renames", "-U0", revision, "--", filePath],
            ct).ConfigureAwait(false);
        if (diff is not { ExitCode: 0 }) return null;
        var hunks = GitDiffParser.ParseHunks(diff.Value.Output);
        return Th2SketchChanges.Lines(GitDiffParser.ToLineChanges(hunks, await CountLinesAsync(filePath, ct).ConfigureAwait(false)));
    }

    /// <summary>
    /// The commit the changes are measured against, as a full object id: HEAD's, the merge base's or the
    /// named ref's; null when there is none (no commit yet, no default branch, a ref that is gone) or git
    /// cannot say.
    /// </summary>
    public async Task<string?> ResolveBaseAsync(string workingDirectory, GitDiffBase diffBase, string? baseRef = null, CancellationToken ct = default) =>
        diffBase switch
        {
            GitDiffBase.MergeBase => await MergeBaseAsync(workingDirectory, ct).ConfigureAwait(false),
            GitDiffBase.Ref => await ResolveCommitAsync(workingDirectory, baseRef, ct).ConfigureAwait(false),
            _ => await ResolveCommitAsync(workingDirectory, "HEAD", ct).ConfigureAwait(false),
        };

    /// <summary>A ref that cannot be taken for a command-line option or carries whitespace or control characters.</summary>
    public static bool IsPlausibleRef(string? gitRef) =>
        !string.IsNullOrWhiteSpace(gitRef) && gitRef[0] != '-' && !gitRef.Any(c => char.IsWhiteSpace(c) || char.IsControl(c));

    /// <summary>
    /// The full object id of the commit <paramref name="gitRef"/> (branch, tag, commit id, any revision
    /// expression) names — <c>git rev-parse --verify ref^{commit}</c> — or null when it names no commit
    /// or git cannot say.
    /// </summary>
    public async Task<string?> ResolveCommitAsync(string workingDirectory, string? gitRef, CancellationToken ct = default)
    {
        if (!IsPlausibleRef(gitRef)) return null;
        var r = await _git(workingDirectory, ["rev-parse", "--verify", "--quiet", gitRef + "^{commit}"], ct).ConfigureAwait(false);
        return r is { ExitCode: 0 } && r.Value.Output.Trim() is { Length: > 0 } oid ? oid : null;
    }

    /// <summary>The merge base of HEAD and the repository's default branch, or null.</summary>
    private async Task<string?> MergeBaseAsync(string dir, CancellationToken ct)
    {
        foreach (var branch in await DefaultBranchCandidatesAsync(dir, ct).ConfigureAwait(false))
        {
            var mb = await _git(dir, ["merge-base", "HEAD", branch], ct).ConfigureAwait(false);
            if (mb is { ExitCode: 0 } && mb.Value.Output.Trim() is { Length: > 0 } sha) return sha;
        }
        return null;
    }

    /// <summary>origin's HEAD when known, then the usual names, remote before local.</summary>
    private async Task<IReadOnlyList<string>> DefaultBranchCandidatesAsync(string dir, CancellationToken ct)
    {
        var list = new List<string>();
        var originHead = await _git(dir, ["symbolic-ref", "--quiet", "refs/remotes/origin/HEAD"], ct).ConfigureAwait(false);
        if (originHead is { ExitCode: 0 } && originHead.Value.Output.Trim() is { Length: > 0 } r) list.Add(r);
        foreach (var name in new[] { "refs/remotes/origin/main", "refs/remotes/origin/master", "refs/heads/main", "refs/heads/master" })
            if (!list.Contains(name)) list.Add(name);
        return list;
    }

    private static async Task<string?> ReadTextAsync(string path, CancellationToken ct)
    {
        try { return await File.ReadAllTextAsync(path, ct).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    private static async Task<int> CountLinesAsync(string path, CancellationToken ct)
    {
        try
        {
            var text = await File.ReadAllTextAsync(path, ct).ConfigureAwait(false);
            if (text.Length == 0) return 0;
            int n = 1;
            foreach (var c in text) if (c == '\n') n++;
            return text.EndsWith('\n') ? n - 1 : n;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>The default runner: git from PATH, stdout captured, 20 s at most.</summary>
    public static async Task<(int ExitCode, string Output)?> RunGitAsync(string workingDirectory, IReadOnlyList<string> args, CancellationToken ct)
    {
        var output = new StringBuilder();
        ProcessOutcome outcome;
        try
        {
            outcome = await ProcessRunner.RunAsync(
                new ProcessSpec("git", args, workingDirectory,
                    // No prompts, no pager, no locale-dependent messages.
                    new Dictionary<string, string> { ["GIT_TERMINAL_PROMPT"] = "0", ["GIT_PAGER"] = "cat", ["LC_ALL"] = "C" },
                    TimeSpan.FromSeconds(20)),
                new SyncProgress<ProcessLine>(l => { if (!l.IsError) output.Append(l.Text).Append('\n'); }),
                ct).ConfigureAwait(false);
        }
        catch (FileNotFoundException) { return null; }
        if (outcome.StartError is not null || outcome.TimedOut || outcome.Cancelled) return null;
        return (outcome.ExitCode, output.ToString());
    }
}
