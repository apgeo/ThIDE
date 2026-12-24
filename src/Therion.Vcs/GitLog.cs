// Reading history: the commits of the repository, or of one file (following it across renames) or one
// folder, a page at a time; the files one commit changed; and a file's bytes at a commit. Read-only:
// nothing here changes the repository. Output is machine-readable only (`log -z` with field separators,
// `diff-tree -z --name-status`).

using System.Globalization;
using System.Text;

namespace Therion.Vcs;

/// <summary>One commit in a history list.</summary>
/// <param name="Refs">The branches and tags pointing at it, as git decorates them ("HEAD -> main, tag: v1").</param>
public sealed record HistoryEntry(
    string Oid,
    IReadOnlyList<string> Parents,
    string Author,
    string AuthorEmail,
    DateTimeOffset When,
    string Subject,
    string Body,
    string Refs)
{
    /// <summary>In a file's history: the file's repository path at this commit.</summary>
    public string? Path { get; init; }

    /// <summary>In a file's history: the path it had before this commit renamed it.</summary>
    public string? OldPath { get; init; }

    /// <summary>In a file's history: what this commit did to the file (A, M, D, R, C, T), or '\0'.</summary>
    public char Status { get; init; }

    public string ShortOid => Oid.Length > 7 ? Oid[..7] : Oid;
    public bool IsMerge => Parents.Count > 1;
    public bool IsRoot => Parents.Count == 0;

    /// <summary>The subject and body, as the commit message was written.</summary>
    public string Message => Body.Length == 0 ? Subject : Subject + "\n\n" + Body;

    public CommitInfo ToCommitInfo() => new(Oid, Author, When, Subject, Parents.Count);
}

/// <summary>One file a commit changed: its status letter (A, M, D, R, C, T, U), path and, for a rename
/// or copy, the path it came from.</summary>
public sealed record CommitFile(char Status, string Path, string? OldPath = null)
{
    public bool IsRename => Status is 'R' or 'C';
}

/// <summary>What a history list shows: the repository (null path), one file, or one folder.</summary>
/// <param name="Path">Repository-relative, <c>/</c>-separated; null for the whole repository.</param>
/// <param name="IsFile">The path is a file: its history follows renames.</param>
public sealed record HistoryScope(string? Path, bool IsFile)
{
    public static HistoryScope Repository { get; } = new(null, false);
}

/// <summary>A page of history and whether older commits follow.</summary>
/// <param name="NextPath">For a file: its path just before the oldest commit of this page (where the next
/// page carries on, for merge commits that name no path).</param>
public sealed record HistoryPage(IReadOnlyList<HistoryEntry> Entries, bool HasMore, string? NextPath);

public sealed class GitLog
{
    private readonly GitRunner _runner;
    private readonly GitRepository _repo;

    public GitLog(GitRunner runner, GitRepository repo)
    {
        _runner = runner;
        _repo = repo;
    }

    /// <summary>The <c>--format</c> of a history row: a record mark, then the fields, then the body last.</summary>
    internal const string Format = "--format=%x1e%H%x1f%P%x1f%an%x1f%ae%x1f%at%x1f%D%x1f%s%x1f%b";

    private Task<GitResult> Run(IReadOnlyList<string> args, CancellationToken ct) =>
        _runner.RunAsync(_repo.Folder, args, new GitRunOptions { Background = true }, ct);

    /// <summary>
    /// <paramref name="count"/> commits of <paramref name="scope"/>, newest first, after skipping the newest
    /// <paramref name="skip"/>. <paramref name="carryPath"/> is the previous page's
    /// <see cref="HistoryPage.NextPath"/>.
    /// </summary>
    public async Task<HistoryPage> ReadAsync(HistoryScope scope, int skip, int count, string? carryPath = null, CancellationToken ct = default)
    {
        if (await HeadAsync(ct).ConfigureAwait(false) is null) return new HistoryPage([], false, null);
        // With --follow, git's --skip counts every commit, also those that did not touch the file: the
        // page would start too early and repeat commits. So a file's newer commits are read and dropped.
        int drop = scope is { IsFile: true, Path: not null } ? skip : 0;
        if (drop > 0) { count += drop; skip = 0; }
        var args = new List<string> { "log", "-z", "--no-show-signature", "--no-color", "--decorate=short", Format,
            "--skip=" + skip.ToString(CultureInfo.InvariantCulture), "-n", (count + 1).ToString(CultureInfo.InvariantCulture) };
        if (scope.Path is { } path && scope.IsFile)
            args.AddRange(["--follow", "--name-status", "-M", "HEAD", "--", GitOperations.Pathspec(path)]);
        else if (scope.Path is { } folder)
            args.AddRange(["HEAD", "--", GitOperations.Pathspec(folder)]);
        else
            args.AddRange(["HEAD", "--"]);
        var r = await Run(args, ct).ConfigureAwait(false);
        if (!r.Succeeded) throw new GitCommandException(r);
        var entries = GitLogParser.Parse(r.Output).ToList();
        var more = entries.Count > count;
        if (more) entries.RemoveRange(count, entries.Count - count);
        entries.RemoveRange(0, Math.Min(drop, entries.Count));
        string? next = null;
        if (scope.IsFile && scope.Path is { } file)
            (entries, next) = GitLogParser.TrackPath(entries, carryPath ?? file);
        return new HistoryPage(entries, more, next);
    }

    /// <summary>One commit, or null when git does not know it.</summary>
    public async Task<HistoryEntry?> FindAsync(string rev, CancellationToken ct = default)
    {
        var r = await Run(["log", "-z", "-1", "--no-show-signature", "--no-color", "--decorate=short", Format, rev, "--"], ct).ConfigureAwait(false);
        return r.Succeeded ? GitLogParser.Parse(r.Output).FirstOrDefault() : null;
    }

    /// <summary>
    /// The commits <paramref name="to"/> has and <paramref name="from"/> does not (<c>from..to</c>), merges
    /// left out, oldest first: the newest <paramref name="max"/> of them, and whether there were more.
    /// </summary>
    public async Task<(IReadOnlyList<HistoryEntry> Commits, bool More)> RangeAsync(string from, string to, int max, CancellationToken ct = default)
    {
        var r = await Run(["log", "-z", "--no-show-signature", "--no-color", "--no-merges", "--decorate=short", Format,
            "-n", (max + 1).ToString(CultureInfo.InvariantCulture), from + ".." + to, "--"], ct).ConfigureAwait(false);
        if (!r.Succeeded) throw new GitCommandException(r);
        var entries = GitLogParser.Parse(r.Output).ToList();
        var more = entries.Count > max;
        if (more) entries.RemoveRange(max, entries.Count - max);
        entries.Reverse();
        return (entries, more);
    }

    /// <summary>
    /// The files <paramref name="commit"/> changed, against its first parent (a merge: what it brought
    /// into the branch; the first commit: every file it added).
    /// </summary>
    public async Task<IReadOnlyList<CommitFile>> FilesAsync(HistoryEntry commit, CancellationToken ct = default)
    {
        var args = new List<string> { "diff-tree", "-r", "-z", "--no-commit-id", "--name-status", "-M", "--no-ext-diff", "--no-textconv" };
        if (commit.IsRoot) args.AddRange(["--root", commit.Oid]);
        else args.AddRange([commit.Parents[0], commit.Oid]);
        args.Add("--");
        var r = await Run(args, ct).ConfigureAwait(false);
        if (!r.Succeeded) throw new GitCommandException(r);
        return GitLogParser.ParseNameStatus(r.Output);
    }

    /// <summary>The bytes of <paramref name="path"/> at <paramref name="rev"/>, unconverted. A
    /// <see cref="GitResult.Refused"/> result: that commit has no such file.</summary>
    public Task<GitResult> ShowAsync(string rev, string path, CancellationToken ct = default) =>
        Run(["show", "--no-textconv", rev + ":" + path], ct);

    private async Task<string?> HeadAsync(CancellationToken ct)
    {
        var r = await Run(["rev-parse", "-q", "--verify", "HEAD^{commit}"], ct).ConfigureAwait(false);
        return r.Succeeded ? r.OutputText.Trim() : null;
    }
}

/// <summary>Reads the output of <see cref="GitLog"/>'s commands.</summary>
public static class GitLogParser
{
    /// <summary>
    /// Reads <c>log -z</c> with <see cref="GitLog.Format"/>, with or without <c>--name-status</c>: each
    /// commit starts with a record mark (0x1E); the name-status tokens that follow it, NUL-separated,
    /// belong to it.
    /// </summary>
    public static IReadOnlyList<HistoryEntry> Parse(byte[] output)
    {
        var list = new List<HistoryEntry>();
        var tokens = Encoding.UTF8.GetString(output).Split('\0');
        HistoryEntry? current = null;
        var files = new List<CommitFile>();
        void Flush()
        {
            if (current is null) return;
            // In a file's history each commit names the file once (a rename: old and new path).
            if (files.Count > 0)
            {
                var f = files[0];
                current = current with { Path = f.Path, OldPath = f.IsRename ? f.OldPath : null, Status = f.Status };
            }
            list.Add(current);
            current = null;
            files.Clear();
        }
        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i].TrimStart('\n');
            if (token.Length == 0) continue;
            if (token[0] == '\x1e')
            {
                Flush();
                current = Header(token[1..]);
                continue;
            }
            if (current is null) continue;
            var status = token[0];
            if (status is 'R' or 'C')
            {
                if (i + 2 >= tokens.Length) break;
                files.Add(new CommitFile(status, tokens[i + 2], tokens[i + 1]));
                i += 2;
            }
            else
            {
                if (i + 1 >= tokens.Length) break;
                files.Add(new CommitFile(status, tokens[i + 1]));
                i += 1;
            }
        }
        Flush();
        return list;
    }

    private static HistoryEntry? Header(string text)
    {
        var f = text.Split('\x1f', 8);
        if (f.Length < 7 || f[0].Length == 0) return null;
        var when = long.TryParse(f[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var t)
            ? DateTimeOffset.FromUnixTimeSeconds(t) : DateTimeOffset.MinValue;
        var parents = f[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return new HistoryEntry(f[0], parents, f[2], f[3], when, f[6], f.Length > 7 ? f[7].Trim('\n') : "", f[5].Trim());
    }

    /// <summary>Reads <c>diff-tree -z --name-status</c>: a status (R and C carry a score) and one path, or
    /// two for a rename or copy (old, then new).</summary>
    public static IReadOnlyList<CommitFile> ParseNameStatus(byte[] output)
    {
        var tokens = Encoding.UTF8.GetString(output).Split('\0');
        var list = new List<CommitFile>();
        for (int i = 0; i < tokens.Length; i++)
        {
            var token = tokens[i].Trim('\n');
            if (token.Length == 0) continue;
            var status = token[0];
            if (status is 'R' or 'C')
            {
                if (i + 2 >= tokens.Length) break;
                list.Add(new CommitFile(status, tokens[i + 2], tokens[i + 1]));
                i += 2;
            }
            else
            {
                if (i + 1 >= tokens.Length) break;
                list.Add(new CommitFile(status, tokens[i + 1]));
                i += 1;
            }
        }
        return list;
    }

    /// <summary>
    /// Fills in the file's path for commits that name none (merges), from the newer commits: the path
    /// stays what it was until a commit renamed it. Returns the path before the oldest entry.
    /// </summary>
    public static (List<HistoryEntry> Entries, string NextPath) TrackPath(IReadOnlyList<HistoryEntry> entries, string newestPath)
    {
        var result = new List<HistoryEntry>(entries.Count);
        var path = newestPath;
        foreach (var e in entries)
        {
            var at = e.Path ?? path;
            result.Add(e.Path is null ? e with { Path = at } : e);
            path = e.OldPath ?? at;
        }
        return (result, path);
    }
}
