// Sync: one button, fixed steps. Also the single steps the Source Control panel offers (Commit,
// Fetch, Pull, Push, Publish branch), which are parts of the same sequence.
//
//   0. Nothing in the way: a branch (not a detached HEAD), no merge or rebase in progress, no
//      conflicts, an upstream branch; the identity is set (asked once if not). A merge that stopped
//      on conflicts is resolved and finished (ConflictResolver) or aborted first.
//   1. Every editor with unsaved changes is saved (Save or Cancel: what is unsaved would be missing).
//   2. If anything in the opened folder changed: the commit sheet (files ticked, message suggested,
//      large files flagged), then commit. Local work is committed before git touches any file.
//   3. fetch; if behind: merge --no-edit @{upstream}. If the merge would overwrite a file that has
//      changes not committed, stop before it and name the files. A conflict stops here too, unless
//      the app resolves every file in conflict without asking (ResolveConflictsAsync: survey files
//      where both sides only added lines); then the merge is committed and Sync goes on.
//   4. push; if someone pushed meanwhile (rejected), do 3 once more and push again.
//   5. Report every file the merge changed on disk, and whether the project's .thide automation
//      (hooks, tasks, macros) changed, with the diff, so the app can reload and ask for trust again.
//      A merge also reports the commit it started from, so the app can show what came in.
//
// The same merge brings in a branch read from a bundle file (MergeRevisionAsync), with no remote.
//
// Before the first push to a remote, a best-effort check asks whether anyone can read it without
// signing in; if so, the user is warned once for that remote. Before every push the app is asked
// once more (ConfirmPushAsync) with what the remote already has, so it can look at what the push
// would publish.
//
// Everything the engine needs from git goes through IGitOperations and everything it needs from the
// user through ISyncInteraction, so each branch of this file is tested without git or a window.

namespace Therion.Vcs;

public enum SyncOutcome
{
    /// <summary>Everything asked for was done (which may be nothing).</summary>
    Done,
    /// <summary>The user said Cancel to a question.</summary>
    Cancelled,
    /// <summary>The user cancelled a sign-in question.</summary>
    SignInCancelled,
    /// <summary>Something in the repository's state stops the step (see <see cref="SyncResult.Block"/>).</summary>
    Blocked,
    /// <summary>Git failed; <see cref="SyncResult.Message"/> holds its words.</summary>
    Failed,
    /// <summary>The merge would overwrite files with changes not committed (<see cref="SyncResult.Files"/>).</summary>
    WouldOverwrite,
    /// <summary>The merge stopped with conflicts (<see cref="SyncResult.Files"/>); abort or resolve.</summary>
    Conflicts,
    /// <summary>The remote refused the push twice: others keep pushing, or the branch was rewritten.</summary>
    PushRejected,
}

public enum SyncBlock
{
    None,
    /// <summary>No branch is checked out.</summary>
    Detached,
    /// <summary>A rebase or cherry-pick started elsewhere is not finished.</summary>
    OperationInProgress,
    /// <summary>A merge is not finished: resolve its conflicts and finish it, or abort it.</summary>
    MergeInProgress,
    /// <summary>Files are in conflict.</summary>
    Conflicts,
    /// <summary>The branch has no upstream: Publish branch first.</summary>
    NoUpstream,
    /// <summary>The upstream branch is gone from the remote.</summary>
    UpstreamGone,
    /// <summary>The repository has no remote: Add remote first.</summary>
    NoRemote,
    /// <summary>There is no commit yet.</summary>
    NoCommit,
    /// <summary>A revert stopped on conflicts: resolve them and finish it, or abort it.</summary>
    RevertInProgress,
}

/// <summary>What changed in the project's .thide automation, and the diff to show.</summary>
public sealed record AutomationChange(IReadOnlyList<string> Paths, string Diff);

public sealed record SyncResult(SyncOutcome Outcome)
{
    public string Message { get; init; } = "";
    public SyncBlock Block { get; init; }
    /// <summary>Repository paths: the files a merge would overwrite, or the files in conflict.</summary>
    public IReadOnlyList<string> Files { get; init; } = [];
    /// <summary>Full paths of files git changed on disk (to reload).</summary>
    public IReadOnlyList<string> ChangedPaths { get; init; } = [];
    public AutomationChange? Automation { get; init; }
    public bool Committed { get; init; }
    public bool NothingToCommit { get; init; }
    public bool Fetched { get; init; }
    public bool Merged { get; init; }
    /// <summary>When <see cref="Merged"/>: the commit the branch was at before the first merge of this run
    /// (what came in is that commit to the new HEAD).</summary>
    public string? MergedFrom { get; init; }
    public bool Pushed { get; init; }
    /// <summary>The remote could not be reached (fetch or push failed): the status bar shows "offline".</summary>
    public bool RemoteUnreachable { get; init; }
    /// <summary>A run that was not allowed to ask stopped at a sign-in question.</summary>
    public bool SignInNeeded { get; init; }
    /// <summary>Repository paths a merge left in conflict that were resolved without asking
    /// (<see cref="ISyncInteraction.ResolveConflictsAsync"/>).</summary>
    public IReadOnlyList<string> AutoResolved { get; init; } = [];
}

/// <summary>A file offered on the commit sheet.</summary>
/// <param name="Size">Bytes on disk, or null for a deleted file.</param>
public sealed record CommitCandidate(GitFileEntry Entry, string FullPath, long? Size)
{
    /// <summary>The default size from which a file is flagged: GitHub warns at 50 MB and refuses files over 100 MB.</summary>
    public const long LargeFileBytes = 50L * 1024 * 1024;

    /// <summary>The size above which this file is flagged as large (a setting; <see cref="LargeFileBytes"/> by default).</summary>
    public long LargeAt { get; init; } = LargeFileBytes;

    public bool IsLarge => Size > LargeAt;
}

/// <param name="Preselected">Repository paths to tick; null ticks every file.</param>
public sealed record CommitSheet(IReadOnlyList<CommitCandidate> Files, string SuggestedMessage, IReadOnlySet<string>? Preselected = null)
{
    public bool IsTicked(CommitCandidate c) => Preselected is null || Preselected.Contains(c.Entry.Path);

    /// <summary>The sheet amends the last commit: the message is that commit's, and no file is needed.</summary>
    public bool IsAmend { get; init; }

    /// <summary>The repository stores some files with Git LFS (its .gitattributes names the lfs filter).</summary>
    public bool UsesLfs { get; init; }
}

public sealed record CommitAnswer(IReadOnlyList<GitFileEntry> Files, string Message);

public sealed record IdentityAnswer(GitIdentity Identity, bool OnlyThisProject);

/// <summary>A push about to start.</summary>
/// <param name="Remote">The remote's name.</param>
/// <param name="Url">The remote's address.</param>
/// <param name="Before">A revision with what the remote already has of this branch (its remote-tracking
/// branch, freshly fetched), or of the remote's default branch when the branch is new there; null when
/// nothing is known. It may name nothing (a remote that was never fetched).</param>
public sealed record PushPlan(string Remote, string? Url, string? Before);

public enum SyncStage { Saving, Committing, Fetching, Merging, CheckingRemote, Pushing, Aborting, Discarding }

/// <summary>Everything the engine asks of the user, and what it remembers between runs.</summary>
public interface ISyncInteraction
{
    /// <summary>Saves every editor with unsaved changes; false when the user chose Cancel.</summary>
    Task<bool> SaveAllAsync(CancellationToken ct);
    Task<IdentityAnswer?> AskIdentityAsync(GitIdentity current, CancellationToken ct);
    /// <summary>The commit sheet; null when cancelled.</summary>
    Task<CommitAnswer?> ShowCommitSheetAsync(CommitSheet sheet, CancellationToken ct);
    /// <summary>Warns that <paramref name="url"/> can be read without signing in; true to push anyway.</summary>
    Task<bool> ConfirmPublicRemoteAsync(string url, CancellationToken ct);
    /// <summary>The "check before the first push" setting.</summary>
    bool CheckPublicRemotes { get; }
    bool WasRemoteChecked(string url);
    void RememberRemoteChecked(string url);
    void ReportStage(SyncStage stage);
    IProgress<GitProgress>? Progress { get; }

    /// <summary>The size above which the commit sheet flags a file as large (a setting).</summary>
    long LargeFileBytes => CommitCandidate.LargeFileBytes;

    /// <summary>Last word before every push (after the public-remote check): true to push. The app
    /// looks at what the push would publish here.</summary>
    Task<bool> ConfirmPushAsync(PushPlan plan, CancellationToken ct) => Task.FromResult(true);

    /// <summary>
    /// A merge stopped on conflicts in <paramref name="files"/> (repository paths): resolve, without
    /// asking, what is provably safe, and mark those files resolved. The paths resolved. When no file is
    /// left in conflict the engine commits the merge and goes on.
    /// </summary>
    Task<IReadOnlyList<string>> ResolveConflictsAsync(IReadOnlyList<string> files, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<string>>([]);
}

/// <summary>The repository and the folder ThIDE opened in it (Sync commits only inside that folder).</summary>
public sealed record SyncScope(string TopLevel, string ProjectFolder);

public sealed class SyncEngine
{
    private readonly IGitOperations _git;
    private readonly ISyncInteraction _ui;
    private readonly IPublicRemoteProbe _probe;
    private readonly SyncScope _scope;
    private readonly Func<string, long?> _fileSize;
    private readonly CommitMessageWords _words;

    public SyncEngine(IGitOperations git, ISyncInteraction ui, IPublicRemoteProbe probe, SyncScope scope,
        CommitMessageWords? words = null, Func<string, long?>? fileSize = null)
    {
        _git = git;
        _ui = ui;
        _probe = probe;
        _scope = scope;
        _words = words ?? CommitMessageWords.English;
        _fileSize = fileSize ?? SizeOnDisk;
    }

    private static long? SizeOnDisk(string fullPath)
    {
        try { return File.Exists(fullPath) ? new FileInfo(fullPath).Length : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    // ---- the steps -------------------------------------------------------------------

    /// <summary>Save, commit, fetch, merge, push (§ the file comment).</summary>
    public async Task<SyncResult> SyncAsync(CancellationToken ct = default)
    {
        var status = await _git.StatusAsync(ct).ConfigureAwait(false);
        if (Blocked(status, needUpstream: true) is { } blocked) return blocked;
        if (await EnsureIdentityAsync(ct).ConfigureAwait(false) is { } noIdentity) return noIdentity;
        var commit = await SaveAndCommitAsync(null, ct).ConfigureAwait(false);
        if (commit.Outcome != SyncOutcome.Done) return commit;
        var rest = await FetchMergePushAsync(push: true, ct).ConfigureAwait(false);
        return rest with { Committed = commit.Committed };
    }

    /// <summary>Sync's fetch, merge and push, after a commit made on its own (the files a merge would
    /// have overwritten). Nothing is saved or committed here.</summary>
    public async Task<SyncResult> ContinueSyncAsync(CancellationToken ct = default)
    {
        var status = await _git.StatusAsync(ct).ConfigureAwait(false);
        if (Blocked(status, needUpstream: true) is { } blocked) return blocked;
        return await FetchMergePushAsync(push: true, ct).ConfigureAwait(false);
    }

    /// <summary>Save, then the commit sheet and a commit (no network).</summary>
    /// <param name="preselected">Repository paths to tick (the files a merge would have overwritten); null ticks all.</param>
    public async Task<SyncResult> CommitAsync(IReadOnlySet<string>? preselected = null, CancellationToken ct = default)
    {
        var status = await _git.StatusAsync(ct).ConfigureAwait(false);
        if (Blocked(status, needUpstream: false, allowNoCommit: true) is { } blocked) return blocked;
        if (await EnsureIdentityAsync(ct).ConfigureAwait(false) is { } noIdentity) return noIdentity;
        return await SaveAndCommitAsync(preselected, ct).ConfigureAwait(false);
    }

    public async Task<SyncResult> FetchAsync(bool interactive = true, CancellationToken ct = default)
    {
        _ui.ReportStage(SyncStage.Fetching);
        var fetch = await _git.FetchAsync(_ui.Progress, interactive, ct).ConfigureAwait(false);
        return fetch.Succeeded ? new SyncResult(SyncOutcome.Done) { Fetched = true } : FromFailure(fetch, network: true);
    }

    /// <summary>Fetch and merge, no push. Local changes are not committed first: a merge that would
    /// overwrite them stops and names them.</summary>
    public async Task<SyncResult> PullAsync(CancellationToken ct = default)
    {
        var status = await _git.StatusAsync(ct).ConfigureAwait(false);
        if (Blocked(status, needUpstream: true) is { } blocked) return blocked;
        if (await EnsureIdentityAsync(ct).ConfigureAwait(false) is { } noIdentity) return noIdentity;
        return await FetchMergePushAsync(push: false, ct).ConfigureAwait(false);
    }

    /// <summary>Push to the upstream. A rejection is reported (Pull or Sync first), not retried.</summary>
    public async Task<SyncResult> PushAsync(CancellationToken ct = default)
    {
        var status = await _git.StatusAsync(ct).ConfigureAwait(false);
        if (Blocked(status, needUpstream: true) is { } blocked) return blocked;
        if (status.Branch.Ahead == 0) return new SyncResult(SyncOutcome.Done);
        if (await _git.UpstreamAsync(ct).ConfigureAwait(false) is not { } upstream)
            return new SyncResult(SyncOutcome.Blocked) { Block = SyncBlock.NoUpstream };
        if (await CheckRemoteAsync(upstream.Url, ct).ConfigureAwait(false) is { } stop) return stop;
        if (!await _ui.ConfirmPushAsync(PlanFor(upstream), ct).ConfigureAwait(false)) return new SyncResult(SyncOutcome.Cancelled);
        _ui.ReportStage(SyncStage.Pushing);
        var push = await _git.PushAsync(upstream, _ui.Progress, ct).ConfigureAwait(false);
        return push.Kind switch
        {
            PushKind.Pushed => new SyncResult(SyncOutcome.Done) { Pushed = true },
            PushKind.Rejected => new SyncResult(SyncOutcome.PushRejected) { Message = push.Run.Message },
            _ => FromFailure(push.Run, network: true),
        };
    }

    /// <summary>Pushes the current branch to <paramref name="remote"/> (default: origin, or the only
    /// remote) under its own name and makes that the upstream.</summary>
    public async Task<SyncResult> PublishBranchAsync(string? remote = null, CancellationToken ct = default)
    {
        var status = await _git.StatusAsync(ct).ConfigureAwait(false);
        if (status.Branch.IsInitial) return new SyncResult(SyncOutcome.Blocked) { Block = SyncBlock.NoCommit };
        if (status.Branch.Head is not { } branch) return new SyncResult(SyncOutcome.Blocked) { Block = SyncBlock.Detached };
        if (status.Operation != GitOperation.None)
            return new SyncResult(SyncOutcome.Blocked) { Block = status.Operation == GitOperation.Merge ? SyncBlock.MergeInProgress : SyncBlock.OperationInProgress };
        var remotes = await _git.RemotesAsync(ct).ConfigureAwait(false);
        var name = remote ?? (remotes.Contains("origin") ? "origin" : remotes.Count == 1 ? remotes[0] : null);
        if (name is null || !remotes.Contains(name)) return new SyncResult(SyncOutcome.Blocked) { Block = SyncBlock.NoRemote };
        var url = await _git.RemoteUrlAsync(name, ct).ConfigureAwait(false);
        if (await CheckRemoteAsync(url, ct).ConfigureAwait(false) is { } stop) return stop;
        // A new branch there: what the remote already shows is its default branch.
        if (!await _ui.ConfirmPushAsync(new PushPlan(name, url, $"refs/remotes/{name}/HEAD"), ct).ConfigureAwait(false))
            return new SyncResult(SyncOutcome.Cancelled);
        _ui.ReportStage(SyncStage.Pushing);
        var push = await _git.PublishAsync(name, branch, _ui.Progress, ct).ConfigureAwait(false);
        return push.Kind switch
        {
            PushKind.Pushed => new SyncResult(SyncOutcome.Done) { Pushed = true },
            PushKind.Rejected => new SyncResult(SyncOutcome.PushRejected) { Message = push.Run.Message },
            _ => FromFailure(push.Run, network: true),
        };
    }

    /// <summary><c>merge --abort</c> (or <c>revert --abort</c> for a revert that stopped on conflicts):
    /// back to the last commit. Reports the files it put back.</summary>
    public async Task<SyncResult> AbortMergeAsync(CancellationToken ct = default)
    {
        var status = await _git.StatusAsync(ct).ConfigureAwait(false);
        if (status.Operation is not (GitOperation.Merge or GitOperation.Revert)) return new SyncResult(SyncOutcome.Done);
        var touched = await _git.ChangedPathsAsync("HEAD", null, ct).ConfigureAwait(false);
        _ui.ReportStage(SyncStage.Aborting);
        var abort = status.Operation == GitOperation.Revert
            ? await _git.AbortRevertAsync(ct).ConfigureAwait(false)
            : await _git.AbortMergeAsync(ct).ConfigureAwait(false);
        if (!abort.Succeeded) return FromFailure(abort, network: false);
        return new SyncResult(SyncOutcome.Done) { ChangedPaths = Full(touched) };
    }

    /// <summary>Puts tracked files back as they are in the last commit. Only modified or deleted files
    /// the last commit has are touched; anything else in <paramref name="files"/> is left alone.</summary>
    public async Task<SyncResult> DiscardAsync(IReadOnlyList<GitFileEntry> files, CancellationToken ct = default)
    {
        var paths = files.Where(CanDiscard).Select(f => f.Path).Distinct().ToList();
        if (paths.Count == 0) return new SyncResult(SyncOutcome.Done);
        _ui.ReportStage(SyncStage.Discarding);
        var r = await _git.DiscardAsync(paths, ct).ConfigureAwait(false);
        return r.Succeeded ? new SyncResult(SyncOutcome.Done) { ChangedPaths = Full(paths) } : FromFailure(r, network: false);
    }

    /// <summary>A file Discard may put back: tracked, in the last commit, changed or deleted, not in conflict.</summary>
    public static bool CanDiscard(GitFileEntry e) => e.State is GitFileState.Modified or GitFileState.Deleted && e.IndexCode != 'A';

    // ---- parts -------------------------------------------------------------------------

    private static SyncResult? Blocked(RepoStatus status, bool needUpstream, bool allowNoCommit = false)
    {
        var block = BlockOf(status, needUpstream, allowNoCommit);
        return block == SyncBlock.None ? null : new SyncResult(SyncOutcome.Blocked) { Block = block };
    }

    /// <summary>What stops a step in <paramref name="status"/> (<see cref="SyncBlock.None"/>: nothing).
    /// With the defaults, what stops Sync.</summary>
    public static SyncBlock BlockOf(RepoStatus status, bool needUpstream = true, bool allowNoCommit = false)
    {
        if (status.Operation == GitOperation.Merge) return SyncBlock.MergeInProgress;
        if (status.Operation == GitOperation.Revert) return SyncBlock.RevertInProgress;
        if (status.Operation != GitOperation.None) return SyncBlock.OperationInProgress;
        if (status.HasConflicts) return SyncBlock.Conflicts;
        if (status.Branch.IsDetached) return SyncBlock.Detached;
        if (status.Branch.IsInitial && !allowNoCommit) return SyncBlock.NoCommit;
        if (needUpstream && status.Branch.Upstream is null) return SyncBlock.NoUpstream;
        if (needUpstream && status.Branch.UpstreamGone) return SyncBlock.UpstreamGone;
        return SyncBlock.None;
    }

    /// <summary>
    /// The identity commits need: read, and asked once when incomplete (then written). Null when it is
    /// set; otherwise why the step stops (cancelled, or git could not write it).
    /// </summary>
    public async Task<SyncResult?> EnsureIdentityAsync(CancellationToken ct = default)
    {
        var current = await _git.ReadIdentityAsync(ct).ConfigureAwait(false);
        if (current.IsComplete) return null;
        var answer = await _ui.AskIdentityAsync(current, ct).ConfigureAwait(false);
        if (answer is null || !answer.Identity.IsComplete) return new SyncResult(SyncOutcome.Cancelled);
        var written = await _git.WriteIdentityAsync(answer.Identity, answer.OnlyThisProject, ct).ConfigureAwait(false);
        return written.Succeeded ? null : FromFailure(written, network: false);
    }

    private async Task<SyncResult> SaveAndCommitAsync(IReadOnlySet<string>? preselected, CancellationToken ct)
    {
        _ui.ReportStage(SyncStage.Saving);
        if (!await _ui.SaveAllAsync(ct).ConfigureAwait(false)) return new SyncResult(SyncOutcome.Cancelled);

        var status = await _git.StatusAsync(ct).ConfigureAwait(false);
        var changes = GitChangeGroups.Split(status, _scope.TopLevel, _scope.ProjectFolder).InProject;
        if (changes.Count == 0) return new SyncResult(SyncOutcome.Done) { NothingToCommit = true };

        var candidates = Candidates(changes);
        var sheet = new CommitSheet(candidates, CommitMessageSuggester.Suggest(changes.Select(c => c.Entry).ToList(), _words), preselected)
        {
            UsesLfs = GitLfs.UsesLfs(_scope.TopLevel),
        };
        var answer = await _ui.ShowCommitSheetAsync(sheet, ct).ConfigureAwait(false);
        if (answer is null || string.IsNullOrWhiteSpace(answer.Message)) return new SyncResult(SyncOutcome.Cancelled);
        if (answer.Files.Count == 0) return new SyncResult(SyncOutcome.Done) { NothingToCommit = true };

        _ui.ReportStage(SyncStage.Committing);
        var commit = await _git.CommitAsync(answer.Files, answer.Message.Trim(), ct).ConfigureAwait(false);
        return commit.Succeeded ? new SyncResult(SyncOutcome.Done) { Committed = true } : FromFailure(commit, network: false);
    }

    /// <summary>The commit sheet's rows for <paramref name="changes"/>: sizes from disk, the large-file setting applied.</summary>
    public IReadOnlyList<CommitCandidate> Candidates(IEnumerable<GitChange> changes) =>
        changes.Select(c => new CommitCandidate(c.Entry, c.FullPath, c.Entry.State == GitFileState.Deleted ? null : _fileSize(c.FullPath))
        {
            LargeAt = _ui.LargeFileBytes > 0 ? _ui.LargeFileBytes : CommitCandidate.LargeFileBytes,
        }).ToList();

    /// <summary>Before a push to <paramref name="url"/> that is not a Sync (tags): the same once-per-remote
    /// check for a remote anyone can read. Null to go on; otherwise why to stop.</summary>
    public Task<SyncResult?> CheckRemoteBeforePushAsync(string? url, CancellationToken ct = default) => CheckRemoteAsync(url, ct);

    private async Task<SyncResult> FetchMergePushAsync(bool push, CancellationToken ct)
    {
        var changed = new List<string>();
        var autoResolved = new List<string>();
        string? firstHead = null;
        bool merged = false, pushed = false;
        SyncResult With(SyncResult r) => r with
        {
            ChangedPaths = Full(changed), Merged = merged, MergedFrom = merged ? firstHead : null, Fetched = true, AutoResolved = autoResolved,
        };

        for (var attempt = 0; ; attempt++)
        {
            _ui.ReportStage(SyncStage.Fetching);
            var fetch = await _git.FetchAsync(_ui.Progress, interactive: true, ct).ConfigureAwait(false);
            if (!fetch.Succeeded) return FromFailure(fetch, network: true) with { ChangedPaths = Full(changed), Merged = merged };

            var status = await _git.StatusAsync(ct).ConfigureAwait(false);
            if (status.Branch.Upstream is null || status.Branch.UpstreamGone)
                return With(new SyncResult(SyncOutcome.Blocked) { Block = SyncBlock.UpstreamGone });

            if (status.Branch.Behind > 0)
            {
                var step = await MergeStepAsync(status, null, changed, ct).ConfigureAwait(false);
                autoResolved.AddRange(step.AutoResolved);
                firstHead ??= step.Before;
                if (step.Stop is { } mergeStop) return With(mergeStop);
                merged = true;
                status = await _git.StatusAsync(ct).ConfigureAwait(false);
            }

            if (!push || status.Branch.Ahead == 0) break;

            if (await _git.UpstreamAsync(ct).ConfigureAwait(false) is not { } upstream)
                return With(new SyncResult(SyncOutcome.Blocked) { Block = SyncBlock.NoUpstream });
            if (await CheckRemoteAsync(upstream.Url, ct).ConfigureAwait(false) is { } stop) return With(stop);
            if (!await _ui.ConfirmPushAsync(PlanFor(upstream), ct).ConfigureAwait(false)) return With(new SyncResult(SyncOutcome.Cancelled));
            _ui.ReportStage(SyncStage.Pushing);
            var result = await _git.PushAsync(upstream, _ui.Progress, ct).ConfigureAwait(false);
            if (result.Kind == PushKind.Rejected)
            {
                if (attempt == 0) continue;   // someone pushed meanwhile: fetch and merge once more
                return With(new SyncResult(SyncOutcome.PushRejected) { Message = result.Run.Message });
            }
            if (result.Kind == PushKind.Failed) return With(FromFailure(result.Run, network: true));
            pushed = true;
            break;
        }

        var automation = firstHead is null ? null : await AutomationChangeAsync(firstHead, changed, ct).ConfigureAwait(false);
        return With(new SyncResult(SyncOutcome.Done) { Pushed = pushed, Automation = automation });
    }

    /// <summary>
    /// Merges <paramref name="revision"/> (a branch read from a bundle file) into the current branch the
    /// way Sync merges the upstream: files with uncommitted changes the merge would overwrite stop it and
    /// are named, conflicts stop it, and what changed on disk and in the .thide automation is reported.
    /// No upstream, remote or network is needed, and nothing is pushed.
    /// </summary>
    public async Task<SyncResult> MergeRevisionAsync(string revision, CancellationToken ct = default)
    {
        var status = await _git.StatusAsync(ct).ConfigureAwait(false);
        if (Blocked(status, needUpstream: false) is { } blocked) return blocked;
        if (await EnsureIdentityAsync(ct).ConfigureAwait(false) is { } noIdentity) return noIdentity;
        var changed = new List<string>();
        var step = await MergeStepAsync(status, revision, changed, ct).ConfigureAwait(false);
        var merged = step.Stop is null;
        SyncResult With(SyncResult r) => r with { ChangedPaths = Full(changed), Merged = merged, MergedFrom = merged ? step.Before : null, AutoResolved = step.AutoResolved };
        if (step.Stop is { } stop) return With(stop);
        var automation = step.Before is null ? null : await AutomationChangeAsync(step.Before, changed, ct).ConfigureAwait(false);
        return With(new SyncResult(SyncOutcome.Done) { Automation = automation });
    }

    /// <param name="Stop">Why the merge did not happen (would overwrite, conflicts, failed); null when it did.</param>
    /// <param name="Before">The commit HEAD was at before the merge.</param>
    /// <param name="AutoResolved">Files in conflict resolved without asking.</param>
    private sealed record MergeStep(SyncResult? Stop, string? Before)
    {
        public IReadOnlyList<string> AutoResolved { get; init; } = [];
    }

    /// <summary>
    /// One merge of <paramref name="revision"/> (null: the upstream), adding the files it changed on
    /// disk to <paramref name="changed"/>.
    /// </summary>
    private async Task<MergeStep> MergeStepAsync(RepoStatus status, string? revision, List<string> changed, CancellationToken ct)
    {
        // Git refuses a merge that would overwrite uncommitted changes (and an untracked file in the
        // way). Find those files first, so they can be named.
        var incoming = revision is null
            ? await _git.UpstreamChangedPathsAsync(ct).ConfigureAwait(false)
            : await _git.IncomingChangedPathsAsync(revision, ct).ConfigureAwait(false);
        var dirty = new HashSet<string>(status.Changes.SelectMany(e => e.OriginalPath is { } o ? new[] { e.Path, o } : [e.Path]), PathComparer);
        var clash = incoming.Where(dirty.Contains).Distinct(PathComparer).OrderBy(p => p, StringComparer.Ordinal).ToList();
        if (clash.Count > 0) return new MergeStep(new SyncResult(SyncOutcome.WouldOverwrite) { Files = clash }, null);

        var before = await _git.HeadAsync(ct).ConfigureAwait(false);
        _ui.ReportStage(SyncStage.Merging);
        var merge = revision is null
            ? await _git.MergeUpstreamAsync(ct).ConfigureAwait(false)
            : await _git.MergeAsync(revision, ct).ConfigureAwait(false);
        if (!merge.Succeeded)
        {
            var after = await _git.StatusAsync(ct).ConfigureAwait(false);
            if (after.HasConflicts || after.Operation == GitOperation.Merge)
            {
                var conflicted = after.Entries.Where(e => e.State == GitFileState.Conflicted).Select(e => e.Path).ToList();
                IReadOnlyList<string> resolved = conflicted.Count == 0 ? [] : await _ui.ResolveConflictsAsync(conflicted, ct).ConfigureAwait(false);
                if (resolved.Count > 0)
                {
                    after = await _git.StatusAsync(ct).ConfigureAwait(false);
                    conflicted = after.Entries.Where(e => e.State == GitFileState.Conflicted).Select(e => e.Path).ToList();
                    if (conflicted.Count == 0 && after.Operation == GitOperation.Merge)
                    {
                        var commit = await _git.CommitMergeAsync(ct).ConfigureAwait(false);
                        if (commit.Succeeded)
                        {
                            if (before is not null) changed.AddRange(await _git.ChangedPathsAsync(before, "HEAD", ct).ConfigureAwait(false));
                            return new MergeStep(null, before) { AutoResolved = resolved };
                        }
                    }
                }
                if (before is not null) changed.AddRange(await _git.ChangedPathsAsync(before, null, ct).ConfigureAwait(false));
                return new MergeStep(new SyncResult(SyncOutcome.Conflicts) { Files = conflicted, Message = merge.Message }, before) { AutoResolved = resolved };
            }
            return new MergeStep(FromFailure(merge, network: false), before);
        }
        if (before is not null) changed.AddRange(await _git.ChangedPathsAsync(before, "HEAD", ct).ConfigureAwait(false));
        return new MergeStep(null, before);
    }

    /// <summary>A push to the upstream: the remote has what its remote-tracking branch holds.</summary>
    private static PushPlan PlanFor(GitUpstream upstream) => new(upstream.Remote, upstream.Url, "@{upstream}");

    /// <summary>Before the first push to <paramref name="url"/>: warn once if anyone can read it.</summary>
    private async Task<SyncResult?> CheckRemoteAsync(string? url, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(url) || !_ui.CheckPublicRemotes || _ui.WasRemoteChecked(url)) return null;
        _ui.ReportStage(SyncStage.CheckingRemote);
        var readable = await _probe.IsReadableAnonymouslyAsync(url, ct).ConfigureAwait(false);
        if (readable is null) return null;   // could not tell: ask again next time
        if (readable == true && !await _ui.ConfirmPublicRemoteAsync(url, ct).ConfigureAwait(false))
            return new SyncResult(SyncOutcome.Cancelled);
        _ui.RememberRemoteChecked(url);
        return null;
    }

    /// <summary>The project's automation files among <paramref name="changed"/>, with their diff.</summary>
    private async Task<AutomationChange?> AutomationChangeAsync(string from, IReadOnlyList<string> changed, CancellationToken ct)
    {
        var prefix = GitStatusIndex.RelativePath(_scope.TopLevel, _scope.ProjectFolder);
        if (prefix is null) return null;
        var paths = changed.Distinct(PathComparer).Where(p => IsAutomationFile(p, prefix)).OrderBy(p => p, StringComparer.Ordinal).ToList();
        if (paths.Count == 0) return null;
        return new AutomationChange(paths, await _git.DiffAsync(from, "HEAD", paths, ct).ConfigureAwait(false));
    }

    /// <summary>
    /// A file of the project's .thide automation (hooks.json, tasks.json, anything under macros/),
    /// as a repository path, for a project at <paramref name="projectPrefix"/> ("" at the top).
    /// </summary>
    public static bool IsAutomationFile(string repoPath, string projectPrefix)
    {
        var dir = (projectPrefix.Length == 0 ? "" : projectPrefix + "/") + ".thide/";
        if (!repoPath.StartsWith(dir, Cmp)) return false;
        var rest = repoPath[dir.Length..];
        return rest.Equals("hooks.json", Cmp) || rest.Equals("tasks.json", Cmp) || rest.StartsWith("macros/", Cmp);
    }

    private IReadOnlyList<string> Full(IEnumerable<string> repoPaths) =>
        repoPaths.Distinct(PathComparer).Select(p => GitChangeGroups.FullPath(_scope.TopLevel, p)).ToList();

    private static SyncResult FromFailure(GitOpResult r, bool network)
    {
        if (r.SignInCancelled) return new SyncResult(SyncOutcome.SignInCancelled) { Message = r.Message };
        if (r.Cancelled) return new SyncResult(SyncOutcome.Cancelled);
        if (r.SignInNeeded) return new SyncResult(SyncOutcome.Failed) { Message = r.Message, SignInNeeded = true };
        return new SyncResult(SyncOutcome.Failed) { Message = r.Message, RemoteUnreachable = network };
    }

    private static StringComparison Cmp => OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
    private static StringComparer PathComparer => OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
}
