// Put work aside (git stash): park every change in the repository, new files included, so Sync or a
// pull can run; list what was put aside; bring it back (keeping it in the list, or removing it once
// it came back cleanly); remove it (the app asks first).
//
// An entry is named by its place in the list (stash@{n}) and by its commit. Before git is asked to
// bring back or remove stash@{n}, the commit there is checked again, so a list that changed meanwhile
// (a stash made in a terminal) never makes ThIDE act on the wrong entry.
//
// Bringing work back can conflict with what was committed since. Git then leaves the files in conflict
// (no merge in progress) and keeps the entry: the conflicts are resolved like a merge's, one file at a
// time, and there is nothing to finish afterwards.

using System.Globalization;
using System.Text;

namespace Therion.Vcs;

/// <summary>One entry of the list of work put aside.</summary>
/// <param name="Index">Its place in the list: 0 is the newest (<c>stash@{0}</c>).</param>
/// <param name="Oid">The stash commit.</param>
/// <param name="Message">Git's description: the message given, after "On &lt;branch&gt;:".</param>
public sealed record StashEntry(int Index, string Oid, DateTimeOffset When, string Message)
{
    public string Ref => "stash@{" + Index.ToString(CultureInfo.InvariantCulture) + "}";
}

public enum StashOutcome
{
    Done,
    /// <summary>Save: nothing in the repository has changed.</summary>
    NothingToSave,
    /// <summary>Save: a merge, revert or rebase is in progress, or files are in conflict.</summary>
    Blocked,
    /// <summary>The entry is no longer where it was (the list changed meanwhile).</summary>
    Gone,
    /// <summary>Bringing the work back left files in conflict (<see cref="StashResult.Files"/>); the entry is kept.</summary>
    Conflicts,
    /// <summary>Git failed; <see cref="StashResult.Message"/> holds its words.</summary>
    Failed,
}

public sealed record StashResult(StashOutcome Outcome)
{
    public string Message { get; init; } = "";
    /// <summary>Repository paths in conflict.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];
    /// <summary>Full paths of files git wrote or removed (to reload).</summary>
    public IReadOnlyList<string> ChangedPaths { get; init; } = [];
    /// <summary>The entry was removed from the list (after it came back cleanly).</summary>
    public bool Dropped { get; init; }

    public static StashResult FromFailure(GitResult r) => new(StashOutcome.Failed) { Message = r.Message };
}

public sealed class GitStash
{
    private readonly GitRunner _runner;
    private readonly GitRepository _repo;

    public GitStash(GitRunner runner, GitRepository repo)
    {
        _runner = runner;
        _repo = repo;
    }

    private Task<GitResult> Run(IReadOnlyList<string> args, CancellationToken ct, GitRunOptions? options = null) =>
        _runner.RunAsync(_repo.Folder, args, options ?? GitRunOptions.Local, ct);

    /// <summary>The work put aside, newest first.</summary>
    public async Task<IReadOnlyList<StashEntry>> ListAsync(CancellationToken ct = default)
    {
        var r = await Run(["stash", "list", "-z", "--no-show-signature", "--format=%H%x1f%ct%x1f%gs"], ct).ConfigureAwait(false);
        if (!r.Succeeded) throw new GitCommandException(r);
        return Parse(r.Output);
    }

    /// <summary>Reads <c>stash list -z --format=%H%x1f%ct%x1f%gs</c>.</summary>
    internal static IReadOnlyList<StashEntry> Parse(byte[] output)
    {
        var list = new List<StashEntry>();
        foreach (var record in Encoding.UTF8.GetString(output).Split('\0'))
        {
            var f = record.Trim('\n').Split('\x1f');
            if (f.Length < 3 || f[0].Length == 0) continue;
            var when = long.TryParse(f[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out var t)
                ? DateTimeOffset.FromUnixTimeSeconds(t) : DateTimeOffset.MinValue;
            list.Add(new StashEntry(list.Count, f[0], when, f[2]));
        }
        return list;
    }

    /// <summary>
    /// Puts every change in the repository aside (<c>stash push --include-untracked</c>): tracked
    /// changes and new files; ignored files stay. The working tree is then as the last commit has it.
    /// </summary>
    public async Task<StashResult> SaveAsync(string message, CancellationToken ct = default)
    {
        var status = await StatusAsync(ct).ConfigureAwait(false);
        if (status.Operation != GitOperation.None || status.HasConflicts) return new StashResult(StashOutcome.Blocked);
        if (status.Branch.IsInitial) return new StashResult(StashOutcome.Blocked);
        var changed = status.Changes.ToList();
        if (changed.Count == 0) return new StashResult(StashOutcome.NothingToSave);

        var before = await TopAsync(ct).ConfigureAwait(false);
        var args = new List<string> { "stash", "push", "--include-untracked" };
        if (!string.IsNullOrWhiteSpace(message)) { args.Add("-m"); args.Add(message.Trim()); }
        var r = await Run(args, ct).ConfigureAwait(false);
        if (!r.Succeeded) return StashResult.FromFailure(r);
        // Git says "No local changes to save" and succeeds when there was nothing; the list tells.
        if (await TopAsync(ct).ConfigureAwait(false) == before) return new StashResult(StashOutcome.NothingToSave);
        return new StashResult(StashOutcome.Done) { ChangedPaths = Full(changed.SelectMany(Paths)) };
    }

    /// <summary>
    /// Brings <paramref name="entry"/> back into the working tree (<c>stash apply</c>). With
    /// <paramref name="removeAfter"/>, the entry leaves the list once it came back without conflicts.
    /// </summary>
    public async Task<StashResult> ApplyAsync(StashEntry entry, bool removeAfter, CancellationToken ct = default)
    {
        if (!await StillThereAsync(entry, ct).ConfigureAwait(false)) return new StashResult(StashOutcome.Gone);
        var before = await StatusAsync(ct).ConfigureAwait(false);
        var r = await Run(["stash", "apply", "--quiet", entry.Ref], ct, new GitRunOptions { Timeout = GitOperations.HookTimeout }).ConfigureAwait(false);
        var after = await StatusAsync(ct).ConfigureAwait(false);
        var changed = Full(before.Changes.Concat(after.Changes).SelectMany(Paths));
        if (after.HasConflicts)
            return new StashResult(StashOutcome.Conflicts)
            {
                Files = after.Entries.Where(e => e.State == GitFileState.Conflicted).Select(e => e.Path).OrderBy(p => p, StringComparer.Ordinal).ToList(),
                ChangedPaths = changed,
                Message = r.Succeeded ? "" : r.Message,
            };
        if (!r.Succeeded) return StashResult.FromFailure(r) with { ChangedPaths = changed };
        if (!removeAfter) return new StashResult(StashOutcome.Done) { ChangedPaths = changed };
        var drop = await DropAsync(entry, ct).ConfigureAwait(false);
        return drop.Outcome == StashOutcome.Done
            ? new StashResult(StashOutcome.Done) { ChangedPaths = changed, Dropped = true }
            : drop with { ChangedPaths = changed };
    }

    /// <summary>Removes <paramref name="entry"/> from the list (<c>stash drop</c>); the work in it is gone.</summary>
    public async Task<StashResult> DropAsync(StashEntry entry, CancellationToken ct = default)
    {
        if (!await StillThereAsync(entry, ct).ConfigureAwait(false)) return new StashResult(StashOutcome.Gone);
        var r = await Run(["stash", "drop", "--quiet", entry.Ref], ct).ConfigureAwait(false);
        return r.Succeeded ? new StashResult(StashOutcome.Done) { Dropped = true } : StashResult.FromFailure(r);
    }

    /// <summary>Whether stash@{n} is still the commit the entry was listed with.</summary>
    private async Task<bool> StillThereAsync(StashEntry entry, CancellationToken ct)
    {
        var r = await Run(["rev-parse", "-q", "--verify", entry.Ref + "^{commit}"], ct).ConfigureAwait(false);
        return r.Succeeded && string.Equals(r.OutputText.Trim(), entry.Oid, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string?> TopAsync(CancellationToken ct)
    {
        var r = await Run(["rev-parse", "-q", "--verify", "refs/stash"], ct).ConfigureAwait(false);
        return r.Succeeded ? r.OutputText.Trim() : null;
    }

    private async Task<RepoStatus> StatusAsync(CancellationToken ct)
    {
        var r = await Run(GitRunner.StatusArgs(includeIgnored: false), ct).ConfigureAwait(false);
        if (!r.Succeeded) throw new GitCommandException(r);
        return GitStatusParser.Parse(r.Output) with { Operation = _repo.DetectOperation() };
    }

    private static IEnumerable<string> Paths(GitFileEntry e) => e.OriginalPath is { } o ? [e.Path, o] : [e.Path];

    private IReadOnlyList<string> Full(IEnumerable<string> repoPaths) =>
        repoPaths.Distinct(StringComparer.Ordinal).Select(p => GitChangeGroups.FullPath(_repo.TopLevel, p)).ToList();
}
