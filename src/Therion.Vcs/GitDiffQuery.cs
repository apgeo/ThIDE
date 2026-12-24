// Read-only questions about changes, for callers that must never change the repository (the
// assistant's tools): a revision checked to be a commit, the files that differ (name and status) and
// the unified diff, between a commit and the working tree or two commits. Every run is a background
// run, external diff and text conversion programs are switched off, and the paths come back relative to
// the folder git runs in (--relative), so a project inside a larger repository sees only its own files.
// One thing git diff may still write, also without optional locks: the index's record of file times, when
// a tracked file was touched but not changed. What is staged and the history stay as they are.

using System.Text;

namespace Therion.Vcs;

/// <summary>A file that differs between two versions, as <c>diff --name-status</c> lists it.</summary>
/// <param name="Status">A for added, M modified, D deleted, R renamed, C copied, T type changed (git's letter).</param>
/// <param name="Path">The path now, relative to the folder git ran in, <c>/</c>-separated.</param>
/// <param name="OldPath">The path before, for a rename or copy.</param>
public sealed record GitNameStatus(char Status, string Path, string? OldPath = null);

public sealed class GitDiffQuery(GitRunner runner, GitRepository repo)
{
    private static readonly string[] Plain = ["--no-ext-diff", "--no-textconv", "--no-color", "-M", "--relative"];

    private Task<GitResult> Run(IReadOnlyList<string> args, CancellationToken ct) =>
        runner.RunAsync(repo.Folder, args, new GitRunOptions { Background = true }, ct);

    /// <summary>
    /// True for a revision name that can only be read as one: not empty, no option (a leading <c>-</c>),
    /// no blanks or control characters, no <c>rev:path</c> and no range.
    /// </summary>
    public static bool IsPlainRevision(string? revision) =>
        !string.IsNullOrEmpty(revision) && revision.Length <= 256 && revision[0] != '-'
        && !revision.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c == ':')
        && !revision.Contains("..", StringComparison.Ordinal);

    /// <summary>The commit <paramref name="revision"/> names (full id), or null when it names none.</summary>
    /// <exception cref="GitCommandException">Git could not answer: that says nothing about the revision.</exception>
    public async Task<string?> ResolveCommitAsync(string revision, CancellationToken ct = default)
    {
        if (!IsPlainRevision(revision)) return null;
        var r = await Run(["rev-parse", "--verify", "--quiet", "--end-of-options", revision + "^{commit}"], ct).ConfigureAwait(false);
        // "No such commit" is exit code 1, or 128 without a word (an entry the reflog does not have). Any
        // other end is git's own trouble: a repository it will not read, a crash.
        if (r.Refused && (r.ExitCode == 1 || (r.ExitCode == 128 && r.Error.Trim().Length == 0))) return null;
        var oid = r.OutputText.Trim();
        if (r.Succeeded && oid.Length > 0) return oid;
        throw new GitCommandException(r.Message.Length > 0 ? r
            : r with { Error = r.Succeeded ? "git rev-parse gave no commit id." : $"git rev-parse ended with exit code {r.ExitCode}." });
    }

    /// <summary>The files that differ from commit <paramref name="from"/> in <paramref name="to"/> (null: the
    /// working tree, tracked files only), limited to <paramref name="pathspecs"/> when any are given.</summary>
    public async Task<IReadOnlyList<GitNameStatus>> NameStatusAsync(string from, string? to, IReadOnlyList<string> pathspecs, CancellationToken ct = default)
    {
        var r = await Run(Args(["diff", "--name-status", "-z"], from, to, pathspecs), ct).ConfigureAwait(false);
        if (!r.Succeeded) throw new GitCommandException(r);
        return ParseNameStatus(r.Output);
    }

    /// <summary>The unified diff text (UTF-8 as git wrote it) between the same versions as <see cref="NameStatusAsync"/>.</summary>
    public async Task<string> TextAsync(string from, string? to, IReadOnlyList<string> pathspecs, CancellationToken ct = default)
    {
        var r = await Run(Args(["diff"], from, to, pathspecs), ct).ConfigureAwait(false);
        if (!r.Succeeded) throw new GitCommandException(r);
        return r.OutputText;
    }

    private static List<string> Args(IReadOnlyList<string> head, string from, string? to, IReadOnlyList<string> pathspecs)
    {
        var args = new List<string>(head);
        args.AddRange(Plain);
        args.Add("--end-of-options");
        args.Add(from);
        if (to is not null) args.Add(to);
        args.Add("--");
        args.AddRange(pathspecs);
        return args;
    }

    /// <summary>A pathspec for <paramref name="relativePath"/> (relative to the folder git runs in), taken as written.</summary>
    public static string Literal(string relativePath) => ":(literal)" + relativePath.TrimEnd('/');

    /// <summary>Reads <c>diff --name-status -z</c>: a status, then one path (two for a rename or copy).</summary>
    public static IReadOnlyList<GitNameStatus> ParseNameStatus(byte[] output)
    {
        var list = new List<GitNameStatus>();
        var fields = Encoding.UTF8.GetString(output).Split('\0');
        for (int i = 0; i < fields.Length; i++)
        {
            var status = fields[i];
            if (status.Length == 0) continue;
            if (status[0] is 'R' or 'C')
            {
                if (i + 2 >= fields.Length) break;
                list.Add(new GitNameStatus(status[0], fields[i + 2], fields[i + 1]));
                i += 2;
            }
            else
            {
                if (i + 1 >= fields.Length) break;
                list.Add(new GitNameStatus(status[0], fields[i + 1]));
                i += 1;
            }
        }
        return list;
    }
}
