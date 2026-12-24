// Everything ThIDE does to a repository: Sync and its single steps (Commit, Fetch, Pull, Push,
// Publish branch, Abort merge, Discard), Clone, Put project under git and Add remote, plus the
// fetch on open. Work carried in bundle files and raw import commits are in GitSyncService.Bundles.cs. Resolving conflicts (keep mine, take theirs, mark resolved, finish the merge) is
// in GitSyncService.Conflicts.cs. The steps themselves are Therion.Vcs's SyncEngine; this service gives it git (the
// runner of GitService, with the askpass bridge), the user (IGitDialogs) and the workspace, and acts
// on what came back:
//  - files git changed on disk: the project is reindexed, and open editors reload through the
//    usual external-change flow (the workspace watcher sees git's writes);
//  - a pull that changed the project's .thide hooks, tasks or macros: a trusted folder loses its
//    trust and the user is asked again, with the diff;
//  - a remote that could not be reached: "offline" in the status bar until a fetch or push works;
//  - a Sync or Pull that brought in teammates' commits: "See what changed" (the report);
//  - a Sync, Pull or Push that ended: the SyncFinished hooks run (how it ended, HEAD before and after).
// The survey side (the commit message from the survey content, the check before a commit, the
// coordinates guard before a push) is in GitSyncService.Survey.cs.
// One operation at a time; a network step can be cancelled.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Therion.Build.Automation;
using Therion.Vcs;
using Therion.Workspace;
using Therion.Workspace.Editing;
using ThIDE.Resources;

namespace ThIDE.Services;

public sealed record CloneRequest(string Source, string Destination);
public sealed record PutUnderGitAnswer(string GitIgnore, string GitAttributes);
public sealed record RemoteAnswer(string Name, string Url);

/// <summary>Every question and message of the git features (a fake in tests; windows in the app).</summary>
public interface IGitDialogs
{
    /// <summary>Save or Cancel for the editors with unsaved changes; true to save.</summary>
    Task<bool> ConfirmSaveAllAsync(IReadOnlyList<string> fileNames);
    Task<IdentityAnswer?> AskIdentityAsync(GitIdentity current);
    /// <summary>The commit sheet (it starts its message and check when shown); null when cancelled.</summary>
    Task<CommitAnswer?> ShowCommitSheetAsync(ViewModels.CommitSheetViewModel sheet);
    /// <summary>The remote can be read without signing in; true to push anyway.</summary>
    Task<bool> ConfirmPublicRemoteAsync(string url);
    /// <summary>A pull changed the project's automation; true to trust it again.</summary>
    Task<bool> ConfirmRetrustAsync(string root, AutomationChange change);
    /// <summary>A merge would overwrite these files: commit them first, put them aside, or stop.</summary>
    Task<OverwriteChoice> OfferCommitForOverwriteAsync(IReadOnlyList<string> files);
    /// <summary>A merge stopped with conflicts; true to abort it, false to resolve them.</summary>
    Task<bool> OfferAbortMergeAsync(IReadOnlyList<string> files, string message);
    Task<bool> ConfirmDiscardAsync(IReadOnlyList<string> fileNames);
    Task<CloneRequest?> AskCloneAsync();
    Task<PutUnderGitAnswer?> AskPutUnderGitAsync(string root, string gitIgnore, string gitAttributes);
    Task<RemoteAnswer?> AskAddRemoteAsync(IReadOnlyList<string> existingNames);
    Task<bool> ConfirmAsync(string title, string message, string confirmLabel);
    Task ShowMessageAsync(string title, string message);

    // ---- everyday git ----
    /// <summary>The message for work put aside (pre-filled with <paramref name="suggested"/>); null when cancelled.</summary>
    Task<string?> AskStashMessageAsync(string suggested);
    /// <summary>The work put aside, with Bring back, Bring back and remove, and Remove; null when closed.</summary>
    Task<StashChoice?> ChooseStashAsync(IReadOnlyList<StashEntry> entries);
    /// <summary>The tags, with Create, Push, Delete and Open read-only; null when closed.</summary>
    Task<TagChoice?> ChooseTagAsync(IReadOnlyList<TagInfo> tags);
    /// <summary>A new tag's name and message, on the commit described by <paramref name="target"/>; null when cancelled.</summary>
    Task<TagAnswer?> AskCreateTagAsync(IReadOnlyList<string> existingNames, string target);

    // ---- branches ----
    /// <summary>The branches, with Switch, New branch and Delete; null when closed.</summary>
    Task<BranchChoice?> ChooseBranchAsync(IReadOnlyList<BranchInfo> branches);
    /// <summary>A new branch's name, on the commit described by <paramref name="target"/>, and whether to
    /// switch to it now; null when cancelled.</summary>
    Task<NewBranchAnswer?> AskNewBranchAsync(IReadOnlyList<string> existingNames, string target);
    /// <summary>Switching needs a clean state: true to put the unsaved and uncommitted work aside first.</summary>
    Task<bool> OfferPutAsideBeforeSwitchAsync(string branch, IReadOnlyList<string> changedFiles, IReadOnlyList<string> unsavedFiles);

    // ---- survey ----
    /// <summary>A push to a public remote would publish where caves are: push anyway, stop, or stop and
    /// turn on the project's rule. When the rule already forbids it, only stopping is offered.</summary>
    Task<PushGuardAnswer> ConfirmPushGuardAsync(PushGuardInfo info);

    // ---- work carried in files ----
    /// <summary>What an exported file starts from; null when cancelled.</summary>
    Task<BundleExportAnswer?> AskBundleExportAsync(BundleExportQuestion question);
    /// <summary>Where to write a bundle file (suggested name given); null when cancelled.</summary>
    Task<string?> PickBundleToSaveAsync(string suggestedFileName);
    /// <summary>The bundle file to bring in; null when cancelled.</summary>
    Task<string?> PickBundleToOpenAsync();
}

/// <summary>What to do with uncommitted files a merge would overwrite.</summary>
public enum OverwriteChoice { Cancel, Commit, PutAside }

public enum StashAction { Apply, Restore, Drop }
public sealed record StashChoice(StashEntry Entry, StashAction Action);

public enum TagAction { Create, PushAll, Push, Delete, OpenReadOnly, BuildAsItWas }

public enum BranchAction { Switch, Create, Delete }
public sealed record BranchChoice(BranchAction Action, BranchInfo? Branch = null);
public sealed record NewBranchAnswer(string Name, bool SwitchNow);
public sealed record TagChoice(TagAction Action, TagInfo? Tag = null);
public sealed record TagAnswer(string Name, string Message);

public interface IGitSyncService
{
    bool IsBusy { get; }
    /// <summary>What runs now ("Fetching…"), or empty.</summary>
    string StageText { get; }
    /// <summary>Git's progress, 0–100, or null when there is none to show.</summary>
    int? ProgressPercent { get; }
    /// <summary>The remote could not be reached at the last fetch or push.</summary>
    bool IsOffline { get; }
    string OfflineMessage { get; }
    /// <summary>The fetch on open stopped where it would have asked for a sign-in.</summary>
    bool SignInNeeded { get; }
    /// <summary>A line about the last operation ("Synced.", "Sign-in cancelled.").</summary>
    string LastMessage { get; }
    /// <summary>Raised on any thread when the properties above change.</summary>
    event EventHandler? StateChanged;

    Task SyncAsync();
    Task CommitAsync();
    Task FetchAsync();
    Task PullAsync();
    Task PushAsync();
    Task PublishBranchAsync();
    Task AbortMergeAsync();
    Task DiscardAsync(IReadOnlyList<GitFileEntry> files);
    Task CloneAsync();
    Task PutUnderGitAsync();
    Task AddRemoteAsync();
    /// <summary>Stops the network step that is running (the git process is ended).</summary>
    void CancelCurrent();

    // ---- conflicts ----
    /// <summary>Keep mine or take theirs for a whole file in conflict (a side that deleted the file
    /// deletes it). Asks first when the file has unsaved edits in an editor.</summary>
    Task TakeSideAsync(GitFileEntry file, ConflictSide side);
    /// <summary>Marks a file resolved as it is on disk (an open editor is saved first). Asks when
    /// conflict markers are still in it.</summary>
    Task MarkResolvedAsync(GitFileEntry file);
    /// <summary>Combine both additions: a survey file where both sides only added input lines, shot rows
    /// or equates gets both sides' lines and is marked resolved; otherwise the user is told why not.</summary>
    Task CombineAdditionsAsync(GitFileEntry file);
    /// <summary>Commits the merge once no file is in conflict.</summary>
    Task FinishMergeAsync();
    /// <summary>The common ancestor's, my and their version of a file in conflict, decoded the way
    /// the editor decodes it; null when the file is not in conflict.</summary>
    Task<ConflictTexts?> ReadConflictVersionsAsync(string fullPath);

    // ---- everyday git ----
    /// <summary>Puts every change aside (new files too), with a message.</summary>
    Task PutWorkAsideAsync();
    /// <summary>The work put aside: bring it back, or remove it.</summary>
    Task ShowWorkAsideAsync();
    /// <summary>Undoes the last commit while no remote has it; its changes stay in the files.</summary>
    Task UndoLastCommitAsync();
    /// <summary>Changes the last commit's message and adds files to it, while no remote has it.</summary>
    Task AmendLastCommitAsync();
    /// <summary>Undoes <paramref name="commit"/> with a new commit (changed files may be put aside first).</summary>
    Task RevertCommitAsync(CommitInfo commit);
    /// <summary>The tags: create, push, delete, open the project as it was at one (read-only).</summary>
    Task ShowTagsAsync();
    Task CreateTagAsync();
    /// <summary>A new tag on <paramref name="commit"/>.</summary>
    Task CreateTagAtAsync(CommitInfo commit);

    // ---- branches ----
    /// <summary>The local and remote-tracking branches (empty when git is not ready).</summary>
    Task<IReadOnlyList<BranchInfo>> ListBranchesAsync();
    /// <summary>The branches window: switch, create, delete.</summary>
    Task ShowBranchesAsync();
    /// <summary>Switches to <paramref name="branch"/>; unsaved editors or uncommitted changes stop it
    /// unless the user puts the work aside. Afterwards the project is reloaded and reindexed.</summary>
    Task SwitchBranchAsync(BranchInfo branch);
    /// <summary>A new branch at <paramref name="start"/> (null: the last commit), switched to if the user asks.</summary>
    Task CreateBranchAsync(CommitInfo? start = null);
    /// <summary>Deletes a merged local branch, after asking.</summary>
    Task DeleteBranchAsync(BranchInfo branch);
    /// <summary>Adds a file, a folder or every file with an extension to the project's .gitignore; files
    /// git already tracks can then leave the repository (they stay on disk).</summary>
    Task AddToGitIgnoreAsync(string fullPath, IgnoreKind kind);

    // ---- survey ----
    /// <summary>What the last Sync or Pull of this session brought in; null when none merged anything.</summary>
    ChangeRange? LastIncoming { get; }
    /// <summary>Raised (on the UI thread) to show the "what changed" report for a range.</summary>
    event EventHandler<ChangeRange>? WhatChangedRequested;
    /// <summary>Raised (on the UI thread) to build the project as it was at a tag.</summary>
    event EventHandler<PastVersionChoice>? PastBuildRequested;
    /// <summary>Shows the report of what the last Sync or Pull brought in.</summary>
    void ShowLastIncoming();

    // ---- work carried in files, raw imports ----
    /// <summary>Writes the commits another laptop lacks to a bundle file (no network).</summary>
    Task ExportBundleAsync();
    /// <summary>Checks a bundle file and merges its branch like Sync's merge (no network).</summary>
    Task ImportBundleAsync();
    /// <summary>In a git project with raw import commits on: commits the received files as they arrived,
    /// alone, before an import edits the survey files. Skipped (with a notice when it matters) otherwise.</summary>
    Task CommitRawImportAsync(IReadOnlyList<string> fullPaths);
}

/// <summary>A range of commits for the "what changed" report.</summary>
/// <param name="From">The older commit (what was there before).</param>
/// <param name="To">The newer commit.</param>
/// <param name="Title">What the report is about ("Brought in by the last sync").</param>
public sealed record ChangeRange(string From, string To, string Title);

public sealed partial class GitSyncService : IGitSyncService
{
    private readonly IGitService _git;
    private readonly IGitPermission _permission;
    private readonly IWorkspaceTrustService _trust;
    private readonly IAppSettingsService _settings;
    private readonly IGitDialogs _dialogs;
    private readonly IGitRemoteMemory _remotes;
    private readonly IWorkspaceSession? _session;
    private readonly IDocumentService? _documents;
    private readonly ILogService? _log;
    private readonly INotificationService? _notifications;
    private readonly IPublicRemoteProbe _probe;
    private readonly Func<GitRunner, GitRepository, IGitOperations> _ops;
    private readonly Func<Func<Task>, Task> _onUi;
    private readonly IGitSurveyService? _survey;
    private readonly IIncomingFolderService? _incoming;
    private readonly IScriptHookService? _hooks;
    private readonly HashSet<string> _fetchedOnOpen = new(FilePaths.Comparer);
    private readonly object _gate = new();
    private CancellationTokenSource? _cts;
    private int _busy;
    private string? _lastRoot;

    public GitSyncService(IGitService git, IGitPermission permission, IWorkspaceTrustService trust, IAppSettingsService settings,
        IGitDialogs dialogs, IGitRemoteMemory remotes, IWorkspaceSession? session = null, IDocumentService? documents = null,
        ILogService? log = null, INotificationService? notifications = null, IGitSurveyService? survey = null,
        IIncomingFolderService? incoming = null, IScriptHookService? hooks = null, ILocalHistoryService? localHistory = null)
        : this(git, permission, trust, settings, dialogs, remotes, session, documents, log, probe: null, ops: null, onUi: null, notifications, survey, incoming, hooks)
    {
        LocalHistory = localHistory;
        StartPeriodicFetch();
        // Read-only copies of a project at a tag left by a run that ended without removing them.
        _ = Task.Run(() => { try { ReadOnlySnapshot.RemoveOld(TimeSpan.FromHours(12)); } catch { /* next start */ } });
    }

    /// <param name="probe">The public-remote check (tests pass a fake: no request leaves a test).</param>
    /// <param name="ops">Makes the git operations for a repository (tests may wrap them).</param>
    /// <param name="onUi">Runs work on the UI thread (tests run it directly).</param>
    internal GitSyncService(IGitService git, IGitPermission permission, IWorkspaceTrustService trust, IAppSettingsService settings,
        IGitDialogs dialogs, IGitRemoteMemory remotes, IWorkspaceSession? session, IDocumentService? documents,
        ILogService? log, IPublicRemoteProbe? probe, Func<GitRunner, GitRepository, IGitOperations>? ops, Func<Func<Task>, Task>? onUi,
        INotificationService? notifications = null, IGitSurveyService? survey = null, IIncomingFolderService? incoming = null,
        IScriptHookService? hooks = null)
    {
        _incoming = incoming;
        _hooks = hooks;
        _notifications = notifications;
        _survey = survey;
        _git = git;
        _permission = permission;
        _trust = trust;
        _settings = settings;
        _dialogs = dialogs;
        _remotes = remotes;
        _session = session;
        _documents = documents;
        _log = log;
        _probe = probe ?? new PublicRemoteProbe();
        _ops = ops ?? ((runner, repo) => new GitOperations(runner, repo));
        _onUi = onUi ?? (work => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(work));
        _git.Changed += (_, _) => OnGitChanged();
    }

    // ---- state ---------------------------------------------------------------------------

    public bool IsBusy => Volatile.Read(ref _busy) != 0;
    public string StageText { get; private set; } = "";
    public int? ProgressPercent { get; private set; }
    public bool IsOffline { get; private set; }
    public string OfflineMessage { get; private set; } = "";
    public bool SignInNeeded { get; private set; }
    public string LastMessage { get; private set; } = "";
    public event EventHandler? StateChanged;

    private void Changed() => StateChanged?.Invoke(this, EventArgs.Empty);

    private void SetStage(SyncStage? stage)
    {
        StageText = stage is { } s ? Tr.Get("Git_Stage_" + s) : "";
        ProgressPercent = null;
        Changed();
    }

    private void SetProgress(GitProgress p)
    {
        ProgressPercent = p.Percent;
        Changed();
    }

    private bool TryBegin(bool keepMessage = false)
    {
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return false;
        lock (_gate) _cts = new CancellationTokenSource();
        if (!keepMessage) LastMessage = "";
        Changed();
        return true;
    }

    private void End()
    {
        lock (_gate) { _cts?.Dispose(); _cts = null; }
        StageText = "";
        ProgressPercent = null;
        Volatile.Write(ref _busy, 0);
        Changed();
    }

    private CancellationToken Token { get { lock (_gate) return _cts?.Token ?? CancellationToken.None; } }

    public void CancelCurrent()
    {
        lock (_gate) _cts?.Cancel();
    }

    // ---- the engine's steps ------------------------------------------------------------------

    public Task SyncAsync() => RunAsync(GitOp.Sync, (e, ct) => e.SyncAsync(ct));
    public Task CommitAsync() => RunAsync(GitOp.Commit, (e, ct) => e.CommitAsync(null, ct));
    public Task FetchAsync() => RunAsync(GitOp.Fetch, (e, ct) => e.FetchAsync(true, ct));
    public Task PullAsync() => RunAsync(GitOp.Pull, (e, ct) => e.PullAsync(ct));
    public Task PushAsync() => RunAsync(GitOp.Push, (e, ct) => e.PushAsync(ct));
    public Task PublishBranchAsync() => RunAsync(GitOp.Publish, (e, ct) => e.PublishBranchAsync(null, ct));
    public Task AbortMergeAsync() =>
        RunAsync(_git.Current.Status.Operation == GitOperation.Revert ? GitOp.AbortRevert : GitOp.Abort, (e, ct) => e.AbortMergeAsync(ct));

    public async Task DiscardAsync(IReadOnlyList<GitFileEntry> files)
    {
        var discardable = files.Where(SyncEngine.CanDiscard).ToList();
        if (discardable.Count == 0) return;
        if (!await _dialogs.ConfirmDiscardAsync(discardable.Select(f => f.Path).ToList()).ConfigureAwait(true)) return;
        await RunAsync(GitOp.Discard, (e, ct) => e.DiscardAsync(discardable, ct)).ConfigureAwait(true);
    }

    private enum GitOp { Sync, Commit, Fetch, FetchOnOpen, Pull, Push, Publish, Abort, AbortRevert, Discard, ImportBundle }

    /// <summary>The Git log's name of an engine step.</summary>
    private static string OperationName(GitOp op) => op switch
    {
        GitOp.Sync => GitOperationNames.Sync,
        GitOp.Commit => GitOperationNames.Commit,
        GitOp.Fetch => GitOperationNames.Fetch,
        GitOp.FetchOnOpen => GitOperationNames.FetchOnOpen,
        GitOp.Pull => GitOperationNames.Pull,
        GitOp.Push => GitOperationNames.Push,
        GitOp.Publish => GitOperationNames.Publish,
        GitOp.Abort => GitOperationNames.Abort,
        GitOp.AbortRevert => GitOperationNames.AbortRevert,
        GitOp.Discard => GitOperationNames.Discard,
        GitOp.ImportBundle => GitOperationNames.ImportBundle,
        _ => throw new ArgumentOutOfRangeException(nameof(op)),
    };

    private Task RunAsync(GitOp op, Func<SyncEngine, CancellationToken, Task<SyncResult>> step)
    {
        var quiet = op == GitOp.FetchOnOpen;
        return RunCoreAsync(OperationName(op), quiet, async engine =>
        {
            var run = HookName(op) is not null && HooksWanted ? new HookRun(op) : null;
            var before = run is null ? null : await HeadOrNullAsync(engine).ConfigureAwait(true);
            _run = run;
            try
            {
                var result = await step(engine.Engine, Token).ConfigureAwait(true);
                await HandleAsync(op, engine, result, quiet).ConfigureAwait(true);
            }
            catch (OperationCanceledException) when (run is not null)
            {
                run.Outcome ??= SyncOutcome.Cancelled;
                throw;
            }
            catch (Exception) when (run is not null)
            {
                run.Outcome = SyncOutcome.Failed;
                throw;
            }
            finally
            {
                _run = null;
                if (run is not null) await FireSyncFinishedAsync(engine, run, before).ConfigureAwait(true);
            }
        });
    }

    // ---- the SyncFinished hooks ------------------------------------------------------------------

    /// <summary>The Sync, Pull or Push running now (one operation runs at a time): how it ended, for its hooks.</summary>
    private HookRun? _run;

    private sealed class HookRun(GitOp op)
    {
        public GitOp Op { get; } = op;
        /// <summary>The outcome of the operation's last step (a merge repeated after a commit replaces the first).</summary>
        public SyncOutcome? Outcome { get; set; }
        /// <summary>The user declined to trust the folder again after this pull changed its automation.</summary>
        public bool TrustDeclined { get; set; }
    }

    private bool HooksWanted => _hooks is not null && _settings.Current.EnableScriptHooks;

    /// <summary>The operation's name in a SyncFinished hook, or null for operations that have none.</summary>
    private static string? HookName(GitOp op) => op switch
    {
        GitOp.Sync => "sync",
        GitOp.Pull => "pull",
        GitOp.Push or GitOp.Publish => "push",
        _ => null,
    };

    /// <summary>"done", "pushRejected" …: an outcome as a hook sees it.</summary>
    internal static string HookOutcome(SyncOutcome outcome)
    {
        var name = outcome.ToString();
        return char.ToLowerInvariant(name[0]) + name[1..];
    }

    private static async Task<string?> HeadOrNullAsync(EngineContext ctx)
    {
        try { return await ctx.Ops.HeadAsync(CancellationToken.None).ConfigureAwait(true); }
        catch (Exception ex) when (ex is GitCommandException or GitNotAllowedException or InvalidOperationException) { return null; }
    }

    /// <summary>Runs the SyncFinished hooks of the folder: the user's always, the project's only in a
    /// trusted folder, and not at all when this very pull changed them and the user declined to trust them again.</summary>
    private async Task FireSyncFinishedAsync(EngineContext ctx, HookRun run, string? before)
    {
        if (_hooks is null) return;
        var after = await HeadOrNullAsync(ctx).ConfigureAwait(true);
        var outcome = run.Outcome ?? SyncOutcome.Failed;
        var sync = new GitSyncOutcome(HookName(run.Op)!, outcome == SyncOutcome.Done, HookOutcome(outcome), before, after);
        _hooks.Fire(new HookContext(HookEvent.SyncFinished, WorkspaceRoot: ctx.Root, ActiveThconfig: _session?.ActiveThconfig?.FullPath, Sync: sync),
            projectHooks: !run.TrustDeclined);
    }

    /// <summary>One operation at a time: <paramref name="body"/> runs with the repository's engine,
    /// then the status is read again. Git refusing to run here, or failing outright, is reported.
    /// Within it, a sign-in or passphrase is asked at most once (the askpass session), and every git
    /// command is recorded under <paramref name="operation"/> (one of <see cref="GitOperationNames"/>) in the Git log.</summary>
    private async Task RunCoreAsync(string operation, bool quiet, Func<EngineContext, Task> body)
    {
        if (!TryBegin(keepMessage: quiet))
        {
            if (!quiet) await _dialogs.ShowMessageAsync(Tr.Get("Git_Title"), Tr.Get("Git_Busy")).ConfigureAwait(true);
            return;
        }
        using var logged = GitCommandLog.BeginOperation(operation);
        IDisposable? signIns = null;
        EngineContext? context = null;
        try
        {
            if (await EngineAsync(quiet).ConfigureAwait(true) is not { } engine) return;
            context = engine;
            signIns = engine.Runner.Askpass?.Session?.BeginOperation();
            await using var history = (await WatchForLocalHistoryAsync(operation, engine).ConfigureAwait(true)).ConfigureAwait(true);
            using var cause = FileChanges.Because(FileChangeCause.Git);
            await body(engine).ConfigureAwait(true);
        }
        catch (GitNotAllowedException)
        {
            if (!quiet) await _dialogs.ShowMessageAsync(Tr.Get("Git_Title"), Tr.Get("Git_Panel_NotAllowed")).ConfigureAwait(true);
        }
        catch (GitCommandException ex)
        {
            _log?.Warning("git: " + ex.Message);
            if (!quiet) await _dialogs.ShowMessageAsync(Tr.Get("Git_Title"), string.Format(Tr.Get("Git_Panel_ErrorFmt"), ex.Message)).ConfigureAwait(true);
        }
        catch (OperationCanceledException) { /* the user stopped it */ }
        finally
        {
            signIns?.Dispose();
            End();
            if (context is not null) await RememberSignInsAsync(context.Runner, context.Repository).ConfigureAwait(true);
            await _git.RefreshAsync(refreshIndex: true).ConfigureAwait(true);
        }
    }

    /// <summary>
    /// The sign-ins of the operation that worked and that the user asked to keep: the credential helper
    /// they chose is set (globally or in this repository) and given the sign-in (git credential approve).
    /// ThIDE keeps nothing itself.
    /// </summary>
    internal async Task RememberSignInsAsync(GitRunner runner, GitRepository? repo)
    {
        if (runner.Askpass?.Session is not { } session) return;
        foreach (var s in session.TakeSignInsToRemember())
        {
            try
            {
                var configured = await GitCredentialHelpers.ConfigureAsync(runner, s.Remember.Global ? null : repo, s.Remember).ConfigureAwait(true);
                var approved = configured.Succeeded
                    ? await GitCredentialHelpers.ApproveAsync(runner, s.Remember.Global ? null : repo, s.Url, s.UserName, s.Password).ConfigureAwait(true)
                    : configured;
                if (approved.Succeeded)
                    SetLastMessage(string.Format(Tr.Get("Git_SignIn_RememberedFmt"), GitCredentialHelpers.NameOf(s.Remember.Helper)));
                else
                    _log?.Warning("git: the sign-in could not be handed to the credential helper: " + approved.Message);
            }
            catch (Exception ex) when (ex is GitNotAllowedException or ArgumentException or GitCommandException)
            {
                _log?.Warning("git: the sign-in could not be handed to the credential helper: " + ex.Message);
            }
        }
    }

    private sealed record EngineContext(SyncEngine Engine, string Root, GitRepository Repository, IGitOperations Ops, GitRunner Runner)
    {
        /// <summary>The conflict commands: the same operations (or the real ones, when a test's wrapper has none).</summary>
        public IGitConflictOperations Conflicts => Ops as IGitConflictOperations ?? new GitOperations(Runner, Repository);
        public SyncScope Scope => new(Repository.TopLevel, Root);
    }

    private async Task<EngineContext?> EngineAsync(bool quiet)
    {
        var snap = _git.Current;
        if (snap.State != GitRepoState.Ready || snap.Repository is not { } repo || snap.Root is not { } root)
        {
            if (!quiet) await _dialogs.ShowMessageAsync(Tr.Get("Git_Title"), Tr.Get("Git_NotReady")).ConfigureAwait(true);
            return null;
        }
        if (await _git.GetRunnerAsync().ConfigureAwait(true) is not { } runner)
        {
            if (!quiet) await _dialogs.ShowMessageAsync(Tr.Get("Git_Title"), Tr.Get("Git_Panel_Missing")).ConfigureAwait(true);
            return null;
        }
        var ops = _ops(runner, repo);
        var engine = new SyncEngine(ops, new Interaction(this, new GitSurveyContext(runner, repo, root)), _probe,
            new SyncScope(repo.TopLevel, root), Words(MessageCulture));
        return new EngineContext(engine, root, repo, ops, runner);
    }

    /// <summary>The words of the file-based commit message, in <paramref name="culture"/> (the commit-message language).</summary>
    internal static CommitMessageWords Words(System.Globalization.CultureInfo? culture = null)
    {
        string W(string key) => culture is null ? Tr.Get(key) : GitSurveyService.MessageText(key, culture) ?? Tr.Get(key);
        return new(W("Git_Msg_Add"), W("Git_Msg_Update"), W("Git_Msg_Delete"), W("Git_Msg_Rename"), W("Git_Msg_AndMoreFmt"));
    }

    /// <summary>The language suggested commit messages are written in (Preferences ▸ Git).</summary>
    private System.Globalization.CultureInfo MessageCulture => GitSurveyService.CultureFor(_settings.Current.GitMessageLanguage);

    private async Task HandleAsync(GitOp op, EngineContext ctx, SyncResult result, bool quiet, bool retried = false)
    {
        if (_run is { } run && run.Op == op) run.Outcome = result.Outcome;
        if (result.ChangedPaths.Count > 0) await ReindexAsync().ConfigureAwait(true);
        if (result.Automation is { } automation && !await RetrustAsync(ctx.Root, automation).ConfigureAwait(true) && _run is { } declined)
            declined.TrustDeclined = true;

        if (result.RemoteUnreachable) SetOffline(true, result.Message);
        else if (result.Fetched || result.Pushed) SetOffline(false, "");
        SignInNeeded = result.SignInNeeded;
        Changed();

        if (result.Merged && result.MergedFrom is { } mergedFrom)
            await OnIncomingAsync(ctx, mergedFrom, bundle: op == GitOp.ImportBundle).ConfigureAwait(true);
        if (result.AutoResolved.Count > 0) ReportCombined(result.AutoResolved, result.Outcome == SyncOutcome.Conflicts);

        var title = Tr.Get("Git_Title_" + op);
        switch (result.Outcome)
        {
            case SyncOutcome.Done:
                if (op != GitOp.FetchOnOpen) SetLastMessage(DoneText(op, result));
                break;
            case SyncOutcome.Cancelled:
                break;
            case SyncOutcome.SignInCancelled:
                SetLastMessage(Tr.Get("Git_SignInCancelled"));
                break;
            case SyncOutcome.Blocked:
                if (!quiet) await _dialogs.ShowMessageAsync(title, BlockText(result.Block)).ConfigureAwait(true);
                break;
            case SyncOutcome.Failed:
                if (quiet) break;
                await _dialogs.ShowMessageAsync(title, result.SignInNeeded ? Tr.Get("Git_SignInNeeded") : string.Format(Tr.Get("Git_FailedFmt"), result.Message.Trim()))
                    .ConfigureAwait(true);
                break;
            case SyncOutcome.PushRejected:
                await _dialogs.ShowMessageAsync(title, op == GitOp.Sync ? Tr.Get("Git_PushRejectedAgain") : Tr.Get("Git_PushRejected")).ConfigureAwait(true);
                break;
            case SyncOutcome.WouldOverwrite:
                var choice = await _dialogs.OfferCommitForOverwriteAsync(result.Files).ConfigureAwait(true);
                if (choice == OverwriteChoice.Cancel || retried) break;
                if (choice == OverwriteChoice.PutAside)
                {
                    await PutAsideAndContinueAsync(op, ctx, quiet).ConfigureAwait(true);
                    break;
                }
                var commit = await ctx.Engine.CommitAsync(new HashSet<string>(result.Files), Token).ConfigureAwait(true);
                if (commit.Outcome != SyncOutcome.Done || !commit.Committed)
                {
                    await HandleAsync(GitOp.Commit, ctx, commit, quiet, retried: true).ConfigureAwait(true);
                    break;
                }
                var again = await RepeatMergeAsync(op, ctx).ConfigureAwait(true);
                await HandleAsync(op, ctx, again, quiet, retried: true).ConfigureAwait(true);
                break;
            case SyncOutcome.Conflicts:
                if (!await _dialogs.OfferAbortMergeAsync(result.Files, result.Message).ConfigureAwait(true))
                {
                    // Resolve them: the conflicts view opens itself when the status shows the merge.
                    SetLastMessage(Tr.Get("Git_ConflictsLeft"));
                    break;
                }
                var abort = await ctx.Engine.AbortMergeAsync(Token).ConfigureAwait(true);
                await HandleAsync(GitOp.Abort, ctx, abort, quiet, retried: true).ConfigureAwait(true);
                break;
        }
    }

    /// <summary>The merge of <paramref name="op"/> once more, after the files in its way were committed or put aside.</summary>
    private Task<SyncResult> RepeatMergeAsync(GitOp op, EngineContext ctx) => op switch
    {
        GitOp.Sync => ctx.Engine.ContinueSyncAsync(Token),
        GitOp.ImportBundle when _importRevision is { } revision => ctx.Engine.MergeRevisionAsync(revision, Token),
        _ => ctx.Engine.PullAsync(Token),
    };

    private void SetLastMessage(string text)
    {
        LastMessage = text;
        Changed();
    }

    private void SetOffline(bool offline, string message)
    {
        IsOffline = offline;
        OfflineMessage = offline ? message.Trim() : "";
    }

    private static string DoneText(GitOp op, SyncResult r) => op switch
    {
        GitOp.Commit when r.NothingToCommit => Tr.Get("Git_Done_NothingToCommit"),
        GitOp.Commit => Tr.Get("Git_Done_Committed"),
        GitOp.Fetch or GitOp.FetchOnOpen => Tr.Get("Git_Done_Fetched"),
        GitOp.Pull => Tr.Get(r.Merged ? "Git_Done_Pulled" : "Git_Done_UpToDate"),
        GitOp.Push or GitOp.Publish => Tr.Get(r.Pushed ? "Git_Done_Pushed" : "Git_Done_NothingToPush"),
        GitOp.Abort => Tr.Get("Git_Done_Aborted"),
        GitOp.AbortRevert => Tr.Get("Git_Done_RevertAborted"),
        GitOp.Discard => Tr.Get("Git_Done_Discarded"),
        GitOp.ImportBundle => Tr.Get("Git_Done_BundleImported"),
        _ => Tr.Get("Git_Done_Synced"),
    };

    internal static string BlockText(SyncBlock block) => Tr.Get("Git_Block_" + block);

    // ---- after files changed on disk --------------------------------------------------------

    /// <summary>
    /// Reindexes the project. Open editors reload through the external-change flow: the workspace
    /// watcher sees git's writes like any other (clean editors reload; unsaved ones cannot exist
    /// here, as Sync saved them first).
    /// </summary>
    private Task ReindexAsync()
    {
        if (_session is not { } session) return Task.CompletedTask;
        return _onUi(async () =>
        {
            if (session.ActiveThconfig is { } active) await session.SetActiveThconfigAsync(active.FullPath).ConfigureAwait(true);
        });
    }

    /// <summary>A pull changed the project's hooks, tasks or macros: a trusted folder must be trusted again.</summary>
    /// <returns>False when the user was asked and declined (the folder is no longer trusted).</returns>
    internal async Task<bool> RetrustAsync(string root, AutomationChange change)
    {
        if (_trust.Get(root) != TrustState.Trusted) return true;   // nothing runs untrusted; it asks before anything does
        _trust.Revoke(root);
        if (!await _dialogs.ConfirmRetrustAsync(root, change).ConfigureAwait(true)) return false;
        _trust.Trust(root);
        return true;
    }

    // ---- fetch on open ---------------------------------------------------------------------

    private void OnGitChanged()
    {
        var snap = _git.Current;
        if (!FilePaths.Comparer.Equals(snap.Root ?? "", _lastRoot ?? ""))
        {
            if (_lastRoot is { } left) LeaveSnapshot(left);
            _lastRoot = snap.Root;
            // The last sync's range belongs to the project left; the new one's is read below.
            if (_lastIncoming is not null)
            {
                _lastIncoming = null;
                Changed();
            }
            lock (_gate) _lastIncomingRoot = null;
            if (IsOffline || SignInNeeded)
            {
                SetOffline(false, "");
                SignInNeeded = false;
                Changed();
            }
        }
        if (snap.State == GitRepoState.Ready) _ = LoadLastIncomingAsync();
        if (snap.State != GitRepoState.Ready || snap.Root is not { } root || snap.Status.Branch.Upstream is null) return;
        if (!_settings.Current.GitFetchOnOpen || IsBusy) return;
        lock (_gate) if (!_fetchedOnOpen.Add(root)) return;
        _ = RunAsync(GitOp.FetchOnOpen, (e, ct) => e.FetchAsync(interactive: false, ct));
    }

    // ---- clone, put under git, add remote ------------------------------------------------------

    public async Task CloneAsync()
    {
        if (await _dialogs.AskCloneAsync().ConfigureAwait(true) is not { } request) return;
        if (await _git.GetRunnerAsync().ConfigureAwait(true) is not { } runner)
        {
            await _dialogs.ShowMessageAsync(Tr.Get("Git_Title_Clone"), Tr.Get("Git_Panel_Missing")).ConfigureAwait(true);
            return;
        }
        if (!TryBegin()) return;
        GitResult result;
        using var logged = GitCommandLog.BeginOperation(GitOperationNames.Clone);
        var signIns = runner.Askpass?.Session?.BeginOperation();
        try
        {
            StageText = Tr.Get("Git_Stage_Cloning");
            Changed();
            result = await GitRepositorySetup.CloneAsync(runner, request.Source, request.Destination,
                new SyncProgressAdapter(SetProgress), Token).ConfigureAwait(true);
        }
        catch (ArgumentException)
        {
            result = new GitResult(1, [], Tr.Get("Git_Clone_BadSource"));
        }
        finally
        {
            signIns?.Dispose();
            End();
        }

        if (!result.Succeeded)
        {
            if (result.Cancelled) return;
            if (result.SignInCancelled) { SetLastMessage(Tr.Get("Git_SignInCancelled")); return; }
            if (result.CheckoutIncomplete)
            {
                const int shown = 10;
                var files = string.Join("\n", result.MissingFiles.Take(shown)) + (result.MissingFiles.Count > shown ? "\n…" : "");
                await _dialogs.ShowMessageAsync(Tr.Get("Git_Title_Clone"), string.Format(Tr.Get("Git_Clone_CheckoutIncompleteFmt"),
                    Path.GetFullPath(request.Destination), result.MissingFiles.Count, files)).ConfigureAwait(true);
                return;
            }
            await _dialogs.ShowMessageAsync(Tr.Get("Git_Title_Clone"), string.Format(Tr.Get("Git_FailedFmt"), result.Message.Trim())).ConfigureAwait(true);
            return;
        }
        // ThIDE made this repository's .git/config itself: git may run there without asking. The
        // project's .thide automation still asks for trust, as for any folder.
        var dest = Path.GetFullPath(request.Destination);
        _permission.AllowGit(dest);
        var (cloned, _) = await runner.DiscoverAsync(dest).ConfigureAwait(true);
        await RememberSignInsAsync(runner, cloned).ConfigureAwait(true);
        SetLastMessage(string.Format(Tr.Get("Git_Done_ClonedFmt"), dest));
        if (_documents is { } docs) await _onUi(() => docs.OpenFolderAsync(dest)).ConfigureAwait(true);
    }

    public async Task PutUnderGitAsync()
    {
        using var logged = GitCommandLog.BeginOperation(GitOperationNames.PutUnderGit);
        var root = _session?.RootPath ?? _git.Current.Root;
        var title = Tr.Get("Git_Title_PutUnderGit");
        if (string.IsNullOrEmpty(root))
        {
            await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Init_NoFolder")).ConfigureAwait(true);
            return;
        }
        root = Path.GetFullPath(root);
        if (GitRepository.FindMarker(root) is { } existing)
        {
            await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_Init_AlreadyFmt"), existing)).ConfigureAwait(true);
            return;
        }
        var ignorePath = Path.Combine(root, ".gitignore");
        var attributesPath = Path.Combine(root, ".gitattributes");
        var answer = await _dialogs.AskPutUnderGitAsync(root,
            ReadOr(ignorePath, () => BuildGitIgnore(root)), ReadOr(attributesPath, IgnoreTemplate.GitAttributes)).ConfigureAwait(true);
        if (answer is null) return;
        if (await _git.GetRunnerAsync().ConfigureAwait(true) is not { } runner)
        {
            await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Panel_Missing")).ConfigureAwait(true);
            return;
        }

        // ThIDE makes this repository, so its .git/config comes from ThIDE: git may run here.
        _permission.AllowGit(root);
        var init = await GitRepositorySetup.InitAsync(runner, root).ConfigureAwait(true);
        if (!init.Succeeded)
        {
            _permission.DisallowGit(root);
            await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_FailedFmt"), init.Message.Trim())).ConfigureAwait(true);
            return;
        }
        try
        {
            WriteIfAny(ignorePath, answer.GitIgnore);
            WriteIfAny(attributesPath, answer.GitAttributes);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            await _dialogs.ShowMessageAsync(title, ex.Message).ConfigureAwait(true);
        }
        await _git.RefreshAsync().ConfigureAwait(true);
        await RunAsync(GitOp.Commit, (e, ct) => e.CommitAsync(null, ct)).ConfigureAwait(true);
        if (await _dialogs.ConfirmAsync(title, Tr.Get("Git_Init_AddRemoteNow"), Tr.Get("Git_AddRemote")).ConfigureAwait(true))
            await AddRemoteAsync().ConfigureAwait(true);
    }

    private static string ReadOr(string path, Func<string> make)
    {
        try { if (File.Exists(path)) return File.ReadAllText(path); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return make();
    }

    private static void WriteIfAny(string path, string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        var normalized = text.Replace("\r\n", "\n");
        if (!normalized.EndsWith('\n')) normalized += "\n";
        using (FileChanges.Track(path)) File.WriteAllText(path, normalized);
    }

    /// <summary>The .gitignore for <paramref name="root"/> from every thconfig's export lines.</summary>
    internal string BuildGitIgnore(string root)
    {
        var outputs = new List<string>();
        var logs = new List<string>();
        var configs = _session?.Candidates.Select(c => c.FullPath).ToList() ?? [];
        foreach (var config in configs)
        {
            string text;
            try { text = SourceFileIo.Read(config).Text; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            var dir = Path.GetDirectoryName(config) ?? root;
            logs.Add(Path.Combine(dir, "therion.log"));
            foreach (var export in ThconfigExportEditor.ParseExports(text))
            {
                if (string.IsNullOrWhiteSpace(export.Output)) continue;
                var output = export.Output.Trim().Trim('"').Replace('\\', '/').Replace('/', Path.DirectorySeparatorChar);
                outputs.Add(Path.GetFullPath(Path.Combine(dir, output)));
            }
        }
        return IgnoreTemplate.GitIgnore(root, outputs, logs);
    }

    public async Task AddRemoteAsync()
    {
        using var logged = GitCommandLog.BeginOperation(GitOperationNames.AddRemote);
        var snap = _git.Current;
        var title = Tr.Get("Git_AddRemote");
        if (snap.State != GitRepoState.Ready || snap.Repository is not { } repo)
        {
            await _dialogs.ShowMessageAsync(title, Tr.Get("Git_NotReady")).ConfigureAwait(true);
            return;
        }
        if (await _git.GetRunnerAsync().ConfigureAwait(true) is not { } runner) return;
        var ops = _ops(runner, repo);
        var existing = await ops.RemotesAsync(CancellationToken.None).ConfigureAwait(true);
        if (await _dialogs.AskAddRemoteAsync(existing).ConfigureAwait(true) is not { } answer) return;
        if (!GitRepositorySetup.IsValidRemoteName(answer.Name) || GitUrl.Validate(answer.Url) is not null)
        {
            await _dialogs.ShowMessageAsync(title, Tr.Get("Git_Remote_Invalid")).ConfigureAwait(true);
            return;
        }
        var added = await ops.AddRemoteAsync(answer.Name, answer.Url.Trim(), CancellationToken.None).ConfigureAwait(true);
        await _git.RefreshAsync().ConfigureAwait(true);
        if (!added.Succeeded)
        {
            await _dialogs.ShowMessageAsync(title, string.Format(Tr.Get("Git_FailedFmt"), added.Message.Trim())).ConfigureAwait(true);
            return;
        }
        if (_git.Current.Status.Branch is { Upstream: null, Head: not null, IsInitial: false }
            && await _dialogs.ConfirmAsync(title, string.Format(Tr.Get("Git_Remote_PublishNowFmt"), answer.Name), Tr.Get("Git_PublishBranch")).ConfigureAwait(true))
            await RunAsync(GitOp.Publish, (e, ct) => e.PublishBranchAsync(answer.Name, ct)).ConfigureAwait(true);
    }

    // ---- what the engine asks of the user ----------------------------------------------------

    /// <param name="ctx">The repository the engine works on (the commit message and the push guard read it); null for the steps that need neither.</param>
    private sealed class Interaction(GitSyncService s, GitSurveyContext? ctx = null) : ISyncInteraction
    {
        public async Task<bool> SaveAllAsync(CancellationToken ct)
        {
            if (s._documents is not { } docs) return true;
            var ok = true;
            await s._onUi(async () =>
            {
                var dirty = docs.Documents.Where(d => d.IsDirty).ToList();
                if (dirty.Count == 0) return;
                if (!await s._dialogs.ConfirmSaveAllAsync(dirty.Select(d => Path.GetFileName(d.FilePath)).ToList()).ConfigureAwait(true)) { ok = false; return; }
                foreach (var doc in dirty)
                {
                    try { await docs.SaveDocumentAsync(doc, ct).ConfigureAwait(true); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { s._log?.Warning(ex.Message); }
                }
                ok = dirty.All(d => !d.IsDirty);
            }).ConfigureAwait(true);
            return ok;
        }

        public Task<IdentityAnswer?> AskIdentityAsync(GitIdentity current, CancellationToken ct) => s._dialogs.AskIdentityAsync(current);
        public Task<CommitAnswer?> ShowCommitSheetAsync(CommitSheet sheet, CancellationToken ct) =>
            s._dialogs.ShowCommitSheetAsync(new ViewModels.CommitSheetViewModel(sheet, s.CommitAssist(ctx)));
        public async Task<bool> ConfirmPublicRemoteAsync(string url, CancellationToken ct)
        {
            s._remotes.RememberPublic(url, true);
            return await s._dialogs.ConfirmPublicRemoteAsync(url).ConfigureAwait(true);
        }
        public bool CheckPublicRemotes => s._settings.Current.GitCheckPublicRemotes;
        public bool WasRemoteChecked(string url) => s._remotes.WasChecked(url);
        public void RememberRemoteChecked(string url)
        {
            // Called after a check that found the remote private, or after "push anyway" to a public one.
            if (s._remotes.IsPublic(url) is null) s._remotes.RememberPublic(url, false);
            s._remotes.RememberChecked(url);
        }
        public Task<bool> ConfirmPushAsync(PushPlan plan, CancellationToken ct) =>
            ctx is null ? Task.FromResult(true) : s.GuardPushAsync(ctx, plan, ct);
        public Task<IReadOnlyList<string>> ResolveConflictsAsync(IReadOnlyList<string> files, CancellationToken ct) =>
            ctx is null ? Task.FromResult<IReadOnlyList<string>>([]) : s.CombineAfterMergeAsync(ctx, ct);
        public void ReportStage(SyncStage stage) => s.SetStage(stage);
        public IProgress<GitProgress>? Progress => new SyncProgressAdapter(s.SetProgress);
        public long LargeFileBytes => Math.Max(1, s._settings.Current.GitLargeFileMb) * 1024L * 1024L;
    }

    private sealed class SyncProgressAdapter(Action<GitProgress> report) : IProgress<GitProgress>
    {
        public void Report(GitProgress value) => report(value);
    }
}
