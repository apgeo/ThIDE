// Source Control: the repository the workspace belongs to, its branch and how it stands against the
// upstream, the files in conflict during a merge (ConflictsViewModel: keep mine, take theirs, edit,
// mark resolved, finish or abort), and the changed files in two groups (changes in the opened folder,
// other changes in the repository), each with Open, Compare with last commit and Discard. Sync and the
// single steps (Commit, Fetch, Pull, Push, Publish branch, Abort merge), Clone, Put project under
// git and Add remote go through IGitSyncService. Also drives the status-bar widget (with
// "offline") and the git colour of open editor tabs.

using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Vcs;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels.Docking;

namespace ThIDE.ViewModels;

/// <summary>One changed file in the panel.</summary>
public sealed class SourceControlItem
{
    public SourceControlItem(GitChange change, string? projectRoot)
    {
        Entry = change.Entry;
        FullPath = change.FullPath;
        Name = Path.GetFileName(FullPath);
        var dir = Path.GetDirectoryName(change.Entry.Path.TrimEnd('/').Replace('/', Path.DirectorySeparatorChar)) ?? "";
        Folder = dir;
        if (Entry.OriginalPath is { } old) Folder = string.IsNullOrEmpty(dir) ? "← " + old : dir + "  ← " + old;
        ProjectRoot = projectRoot;
    }

    public GitFileEntry Entry { get; }
    public GitFileState State => Entry.State;
    public string FullPath { get; }
    public string Name { get; }
    /// <summary>The repository-relative folder (and the old path of a rename), shown dimmed.</summary>
    public string Folder { get; }
    public string Badge => Entry.Badge;
    public string StateText => SourceControlViewModel.StateName(State);
    public string? ProjectRoot { get; }
    /// <summary>The last commit has a version to compare with.</summary>
    public bool CanCompare => SourceControlViewModel.HasHeadVersion(State);
    /// <summary>"Show Changes in Mapiah" is offered: a sketch (.th2) that is on disk.</summary>
    public bool CanShowInMapiah => IsFile && CanOpen && FullPath.EndsWith(".th2", StringComparison.OrdinalIgnoreCase);
    /// <summary>The file is on disk to open.</summary>
    public bool CanOpen => State != GitFileState.Deleted;
    /// <summary>Discard changes is offered: a tracked file the last commit has, changed or deleted.</summary>
    public bool CanDiscard => SyncEngine.CanDiscard(Entry);
    /// <summary>The row is a whole new folder (git lists an untracked folder once, with a trailing /).</summary>
    public bool IsFolder => Entry.Path.EndsWith('/');
    public bool IsFile => !IsFolder;
    /// <summary>The folder the file is in, for "Add to .gitignore ▸ this folder" (null at the top).</summary>
    public string? ContainingFolder => Entry.Path.TrimEnd('/').Contains('/')
        ? Path.GetDirectoryName(FullPath.TrimEnd('/', Path.DirectorySeparatorChar)) : null;
    public bool HasContainingFolder => ContainingFolder is not null;
    public string ContainingFolderLabel => ContainingFolder is { } f ? string.Format(Tr.Get("Git_Ignore_FolderFmt"), Path.GetFileName(f)) : "";
    /// <summary>"All *.ext files", or null when the file has no extension.</summary>
    public string? ExtensionLabel => IsFolder ? null : SourceControlViewModel.ExtensionLabel(FullPath);
    public bool HasExtension => ExtensionLabel is not null;
}

/// <summary>Show History for the repository (<see cref="FullPath"/> null) or a file or folder, with an optional hint.</summary>
public sealed record HistoryRequest(string? FullPath, string? Hint = null);

/// <summary>A titled group of changed files.</summary>
public sealed class SourceControlGroup
{
    public SourceControlGroup(string id, string title, System.Collections.Generic.IEnumerable<SourceControlItem> items)
    {
        Id = id;
        Title = title;
        Items = new ObservableCollection<SourceControlItem>(items);
    }

    /// <summary>Stable id ("conflicts", "project", "other") for automation and tests.</summary>
    public string Id { get; }
    public string Title { get; }
    public ObservableCollection<SourceControlItem> Items { get; }
    public string Header => $"{Title} ({Items.Count})";
}

/// <summary>A comparison ready to show: an older text on the left, a newer one on the right.</summary>
/// <param name="WorkingFile">The right side is this file as the user works on it (full path): the diff
/// editor lets the user edit it there, through the file's own editor document. Null: both read-only.</param>
public sealed record CompareRequest(string Title, string LeftLabel, string LeftText, string RightLabel, string RightText, string? WorkingFile = null)
{
    /// <summary>Where the two sides come from in git, so "Open in external compare" hands the program the
    /// real bytes (null: the texts above are all there is).</summary>
    public ExternalCompareSource? External { get; init; }
}

public sealed partial class SourceControlViewModel : ObservableObject
{
    private readonly IGitService? _git;
    private readonly IDocumentService? _documents;
    private readonly IGitSyncService? _sync;
    private readonly IGitLineService? _lines;
    private readonly IMapiahLinkService? _mapiah;
    private readonly Func<string, Task<bool>> _confirmAllow;

    public SourceControlViewModel() { } // design-time

    /// <param name="confirmAllow">Asks the user whether to allow git in a folder (default: the dialog).</param>
    public SourceControlViewModel(IGitService git, IDocumentService? documents = null, IGitSyncService? sync = null, IGitLineService? lines = null,
        IMapiahLinkService? mapiah = null)
        : this(git, documents, confirmAllow: null, sync, lines, mapiah) { }

    internal SourceControlViewModel(IGitService git, IDocumentService? documents, Func<string, Task<bool>>? confirmAllow, IGitSyncService? sync = null,
        IGitLineService? lines = null, IMapiahLinkService? mapiah = null)
    {
        _git = git;
        _mapiah = mapiah;
        _documents = documents;
        _sync = sync;
        _lines = lines;
        _confirmAllow = confirmAllow ?? GitAllowPrompt.AskAsync;
        Conflicts = new ConflictsViewModel(git, sync, documents);
        _git.Changed += (_, _) => OnUi(Apply);
        if (_sync is not null) _sync.StateChanged += (_, _) => OnUi(Apply);
        LocProxy.Instance.PropertyChanged += (_, _) => Apply();   // language switch: rebuild the texts
        if (_documents is not null)
            _documents.Documents.CollectionChanged += OnDocumentsChanged;
        Apply();
    }

    // ---- state shown ---------------------------------------------------------------

    [ObservableProperty] private GitRepoState _state;
    /// <summary>Anything git-related to show in the status bar.</summary>
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private bool _isReady;
    /// <summary>"Allow git here" is offered (a repository, git not allowed yet).</summary>
    [ObservableProperty] private bool _canAllowGit;
    [ObservableProperty] private string _statusBarText = "";
    [ObservableProperty] private string _statusBarTooltip = "";
    [ObservableProperty] private bool _hasConflicts;
    [ObservableProperty] private string _conflictText = "";
    /// <summary>Panel message when there is no status to list (no repository, not allowed, git missing, error).</summary>
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _hasMessage;
    [ObservableProperty] private string _repositoryText = "";
    [ObservableProperty] private string _branchText = "";
    [ObservableProperty] private string _aheadBehindText = "";
    /// <summary>A merge, rebase or cherry-pick in progress, with what to do about it.</summary>
    [ObservableProperty] private string _operationText = "";
    [ObservableProperty] private bool _hasOperation;
    [ObservableProperty] private bool _hasNoChanges;

    // ---- sync state ----
    /// <summary>A git operation is running (its stage shows, with Cancel).</summary>
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private string _stageText = "";
    [ObservableProperty] private double _progressValue;
    [ObservableProperty] private bool _hasProgress;
    [ObservableProperty] private bool _isOffline;
    [ObservableProperty] private string _offlineText = "";
    /// <summary>A line about the last operation ("Synced.", "Sign-in cancelled.").</summary>
    [ObservableProperty] private string _syncMessage = "";
    [ObservableProperty] private bool _hasSyncMessage;
    /// <summary>Sync can run: a branch with an upstream, nothing in progress, nothing running.</summary>
    [ObservableProperty] private bool _canSync;
    /// <summary>Why Sync cannot run (its tooltip), or what it does.</summary>
    [ObservableProperty] private string _syncTooltip = "";
    /// <summary>The branch has no upstream yet: Publish branch is offered.</summary>
    [ObservableProperty] private bool _canPublish;
    [ObservableProperty] private bool _canCommit;
    /// <summary>A merge is in progress: Abort merge is offered.</summary>
    [ObservableProperty] private bool _isMerging;
    /// <summary>The opened folder is in no repository: Put project under git is offered.</summary>
    [ObservableProperty] private bool _canPutUnderGit;
    /// <summary>The conflicts group shows: a merge or revert in progress, or files in conflict.</summary>
    [ObservableProperty] private bool _showConflicts;
    [ObservableProperty] private bool _canStash;
    /// <summary>Undo and Amend last commit are offered (refused when chosen if a remote has the commit).</summary>
    [ObservableProperty] private bool _canEditLastCommit;
    [ObservableProperty] private bool _canRevert;
    [ObservableProperty] private bool _canTag;
    /// <summary>The workspace root the state belongs to (null without one).</summary>
    [ObservableProperty] private string? _root;

    public ObservableCollection<SourceControlGroup> Groups { get; } = new();

    /// <summary>The files in conflict and the merge's Finish and Abort (also the Merge Conflicts view's content).</summary>
    public ConflictsViewModel Conflicts { get; } = new();

    /// <summary>Raised when a comparison is ready to show (the shell opens the diff window).</summary>
    public event EventHandler<CompareRequest>? CompareRequested;

    /// <summary>Raised to open a comparison in the external compare program (Settings ▸ Git).</summary>
    public event EventHandler<CompareRequest>? ExternalCompareRequested;
    /// <summary>Raised with a message when a comparison could not be made.</summary>
    public event EventHandler<string>? CompareFailed;
    /// <summary>"Show Changes in Mapiah" could not show the sketch (Mapiah missing or did not open it); the argument is the message.</summary>
    public event EventHandler<string>? ShowInMapiahFailed;
    /// <summary>Raised to show the Source Control panel (from the status bar).</summary>
    public event EventHandler? ShowPanelRequested;
    /// <summary>Raised to show History: the repository's (null), or a file's or folder's (full path).</summary>
    public event EventHandler<HistoryRequest>? HistoryRequested;

    /// <summary>Shows the Merge Conflicts view (the same request a merge found in progress makes).</summary>
    [RelayCommand]
    private void OpenConflictsView() => Conflicts.RequestShow();

    private void Apply()
    {
        var snap = _git?.Current ?? GitSnapshot.Nothing;
        State = snap.State;
        Root = snap.Root;
        IsActive = snap.State != GitRepoState.None;
        IsReady = snap.State == GitRepoState.Ready;
        CanAllowGit = snap.State == GitRepoState.NotAllowed;
        var status = snap.Status;
        var branch = status.Branch;

        RepositoryText = snap.Repository?.TopLevel ?? "";
        BranchText = !IsReady ? ""
            : branch.Head ?? string.Format(Tr.Get("Git_DetachedFmt"), branch.ShortOid ?? "?");
        AheadBehindText = IsReady ? AheadBehind(branch) : "";
        HasConflicts = IsReady && status.HasConflicts;
        ConflictText = HasConflicts ? string.Format(Tr.Get("Git_ConflictsFmt"), status.ConflictCount) : "";
        // A merge is ThIDE's to resolve, finish or abort; anything else started elsewhere is only named.
        HasOperation = IsReady && status.Operation is not (GitOperation.None or GitOperation.Merge or GitOperation.Revert);
        OperationText = HasOperation ? string.Format(Tr.Get("Git_Op_InProgressFmt"), OperationName(status.Operation)) : "";

        (StatusBarText, StatusBarTooltip, Message) = snap.State switch
        {
            GitRepoState.NotAllowed => (Tr.Get("Git_Status_AllowHere"), Tr.Get("Git_Status_AllowHereTip"), Tr.Get("Git_Panel_NotAllowed")),
            GitRepoState.GitMissing => (Tr.Get("Git_Status_Missing"), Tr.Get("Git_Panel_Missing"), Tr.Get("Git_Panel_Missing")),
            GitRepoState.GitTooOld => (Tr.Get("Git_Status_TooOld"),
                string.Format(Tr.Get("Git_Panel_TooOldFmt"), snap.GitVersionText, GitVersion.Minimum),
                string.Format(Tr.Get("Git_Panel_TooOldFmt"), snap.GitVersionText, GitVersion.Minimum)),
            GitRepoState.Error => (Tr.Get("Git_Status_Error"),
                string.Format(Tr.Get("Git_Panel_ErrorFmt"), snap.Message),
                string.Format(Tr.Get("Git_Panel_ErrorFmt"), snap.Message)),
            GitRepoState.Ready => (StatusText(branch, status), StatusTooltip(branch, status), ""),
            _ => ("", "", Tr.Get("Git_Panel_None")),
        };
        HasMessage = !IsReady;
        ApplySync(snap);
        if (IsOffline && IsReady)
        {
            StatusBarText += " · " + Tr.Get("Git_Offline");
            StatusBarTooltip = OfflineText + "\n" + StatusBarTooltip;
        }

        RebuildGroups(snap);
        ApplyToDocuments(snap);
    }

    private void ApplySync(GitSnapshot snap)
    {
        var branch = snap.Status.Branch;
        var op = snap.Status.Operation;
        IsBusy = _sync?.IsBusy ?? false;
        StageText = _sync?.StageText ?? "";
        HasProgress = IsBusy && _sync?.ProgressPercent is not null;
        ProgressValue = _sync?.ProgressPercent ?? 0;
        IsOffline = _sync?.IsOffline ?? false;
        OfflineText = !IsOffline ? ""
            : string.IsNullOrWhiteSpace(_sync!.OfflineMessage) ? Tr.Get("Git_OfflineTip")
            : Tr.Get("Git_OfflineTip") + "\n" + _sync.OfflineMessage;
        SyncMessage = _sync?.SignInNeeded == true ? Tr.Get("Git_SignInNeededShort") : _sync?.LastMessage ?? "";
        HasSyncMessage = SyncMessage.Length > 0;
        IsMerging = IsReady && ConflictResolver.CanFinish(op);
        ShowConflicts = IsMerging || (IsReady && snap.Status.HasConflicts);
        CanPutUnderGit = _sync is not null && snap.State == GitRepoState.None && snap.Root is not null && !IsBusy;
        var hasSync = _sync is not null && IsReady && !IsBusy;
        CanCommit = hasSync && op == GitOperation.None && !snap.Status.HasConflicts && !branch.IsDetached;
        CanPublish = hasSync && op == GitOperation.None && branch.Head is not null && !branch.IsInitial && branch.Upstream is null;
        // Everyday commands: nothing in progress, a commit to work from (undo and amend also check, when
        // chosen, that no remote has the last commit).
        var calm = hasSync && op == GitOperation.None && !snap.Status.HasConflicts && !branch.IsInitial;
        CanStash = calm;
        CanEditLastCommit = calm && !branch.IsDetached;
        CanRevert = calm;
        CanTag = hasSync && !branch.IsInitial;

        var block = SyncEngine.BlockOf(snap.Status);
        CanSync = hasSync && block == SyncBlock.None;
        SyncTooltip = !IsReady ? "" : block == SyncBlock.None ? Tr.Get("Git_Sync_Tip") : GitSyncService.BlockText(block);
    }

    private string StatusText(GitBranchInfo branch, RepoStatus status)
    {
        var text = BranchText;
        if (status.Operation != GitOperation.None) text += " · " + OperationName(status.Operation);
        var ab = AheadBehindText;
        return ab.Length > 0 ? text + " " + ab : text;
    }

    private string StatusTooltip(GitBranchInfo branch, RepoStatus status)
    {
        var lines = new System.Collections.Generic.List<string>
        {
            branch.Head is { } h ? string.Format(Tr.Get("Git_Tip_BranchFmt"), h) : string.Format(Tr.Get("Git_DetachedFmt"), branch.ShortOid ?? "?"),
        };
        if (branch.Upstream is null) lines.Add(Tr.Get("Git_Tip_NoUpstream"));
        else if (branch.UpstreamGone) lines.Add(string.Format(Tr.Get("Git_Tip_UpstreamGoneFmt"), branch.Upstream));
        else lines.Add(string.Format(Tr.Get("Git_Tip_UpstreamFmt"), branch.Upstream, branch.Ahead, branch.Behind));
        if (HasOperation) lines.Add(OperationText);
        else if (status.Operation == GitOperation.Merge) lines.Add(Tr.Get("Git_Block_MergeInProgress"));
        lines.Add(Tr.Get("Git_Tip_OpenPanel"));
        return string.Join("\n", lines);
    }

    private static string AheadBehind(GitBranchInfo b)
    {
        if (b.Upstream is null || b.UpstreamGone) return "";
        return $"↑{b.Ahead} ↓{b.Behind}";
    }

    private void RebuildGroups(GitSnapshot snap)
    {
        Groups.Clear();
        if (snap.State != GitRepoState.Ready || snap.Repository is not { } repo || snap.Root is not { } root)
        {
            HasNoChanges = false;
            return;
        }
        var g = GitChangeGroups.Split(snap.Status, repo.TopLevel, root);
        void Add(string id, string key, System.Collections.Generic.IReadOnlyList<GitChange> list)
        {
            if (list.Count > 0) Groups.Add(new SourceControlGroup(id, Tr.Get(key), list.Select(c => new SourceControlItem(c, root))));
        }
        // Conflicts are listed by Conflicts, with their own actions.
        Add("project", "Git_Group_InProject", g.InProject);
        Add("other", "Git_Group_Other", g.Other);
        HasNoChanges = Groups.Count == 0 && g.Conflicts.Count == 0;
    }

    // ---- editor tabs -----------------------------------------------------------------

    private void OnDocumentsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        ApplyToDocuments(_git?.Current ?? GitSnapshot.Nothing);

    private void ApplyToDocuments(GitSnapshot snap)
    {
        if (_documents is null) return;
        foreach (var doc in _documents.Documents.ToList())
            doc.GitState = snap.State == GitRepoState.Ready && !string.IsNullOrEmpty(doc.FilePath)
                ? snap.Index.StateOf(doc.FilePath)
                : GitFileState.Unchanged;
    }

    // ---- commands --------------------------------------------------------------------

    [RelayCommand]
    private async Task AllowGit()
    {
        if (_git is null || _git.Current is not { State: GitRepoState.NotAllowed, Root: { } root }) return;
        if (!await _confirmAllow(root).ConfigureAwait(true)) return;
        await _git.AllowGitHereAsync().ConfigureAwait(true);
    }

    [RelayCommand]
    private Task Refresh() => _git?.RefreshAsync(refreshIndex: true) ?? Task.CompletedTask;

    [RelayCommand] private Task Sync() => _sync?.SyncAsync() ?? Task.CompletedTask;
    [RelayCommand] private Task Commit() => _sync?.CommitAsync() ?? Task.CompletedTask;
    [RelayCommand] private Task Fetch() => _sync?.FetchAsync() ?? Task.CompletedTask;
    [RelayCommand] private Task Pull() => _sync?.PullAsync() ?? Task.CompletedTask;
    [RelayCommand] private Task Push() => _sync?.PushAsync() ?? Task.CompletedTask;
    [RelayCommand] private Task PublishBranch() => _sync?.PublishBranchAsync() ?? Task.CompletedTask;
    [RelayCommand] private Task AbortMerge() => _sync?.AbortMergeAsync() ?? Task.CompletedTask;
    [RelayCommand] private Task AddRemote() => _sync?.AddRemoteAsync() ?? Task.CompletedTask;
    [RelayCommand] private Task Clone() => _sync?.CloneAsync() ?? Task.CompletedTask;
    [RelayCommand] private Task PutUnderGit() => _sync?.PutUnderGitAsync() ?? Task.CompletedTask;
    [RelayCommand] private void CancelOperation() => _sync?.CancelCurrent();
    [RelayCommand] private Task PutWorkAside() => _sync?.PutWorkAsideAsync() ?? Task.CompletedTask;
    [RelayCommand] private Task ShowWorkAside() => _sync?.ShowWorkAsideAsync() ?? Task.CompletedTask;
    [RelayCommand] private Task UndoLastCommit() => _sync?.UndoLastCommitAsync() ?? Task.CompletedTask;
    [RelayCommand] private Task AmendLastCommit() => _sync?.AmendLastCommitAsync() ?? Task.CompletedTask;
    /// <summary>Revert a commit: History opens, where the commit is chosen.</summary>
    [RelayCommand] private void RevertCommit() => HistoryRequested?.Invoke(this, new HistoryRequest(null, Tr.Get("Git_History_RevertHint")));
    /// <summary>The repository's history.</summary>
    [RelayCommand] private void ShowHistory() => HistoryRequested?.Invoke(this, new HistoryRequest(null));
    /// <summary>A file's or folder's history (by full path).</summary>
    [RelayCommand]
    private void FileHistory(string? fullPath)
    {
        if (!string.IsNullOrEmpty(fullPath)) HistoryRequested?.Invoke(this, new HistoryRequest(fullPath));
    }

    // ---- branches ----
    [RelayCommand] private Task ShowBranches() => _sync?.ShowBranchesAsync() ?? Task.CompletedTask;
    [RelayCommand] private Task CreateBranch() => _sync?.CreateBranchAsync() ?? Task.CompletedTask;
    [RelayCommand] private Task SwitchBranch(BranchInfo? branch) => branch is null || _sync is null ? Task.CompletedTask : _sync.SwitchBranchAsync(branch);

    /// <summary>The branches for the status bar's switch menu: local ones first, then remote ones not
    /// already followed by a local branch.</summary>
    public async Task<System.Collections.Generic.IReadOnlyList<BranchInfo>> BranchMenuAsync()
    {
        if (_sync is null || !IsReady) return [];
        var all = await _sync.ListBranchesAsync().ConfigureAwait(true);
        var tracked = all.Where(b => !b.IsRemote && b.Upstream is not null).Select(b => b.Upstream!).ToHashSet(StringComparer.Ordinal);
        var locals = all.Where(b => !b.IsRemote).Select(b => b.Name).ToHashSet(StringComparer.Ordinal);
        return all.Where(b => !b.IsRemote || (!tracked.Contains(b.Name) && !locals.Contains(b.LocalName))).ToList();
    }

    // ---- blame ----
    /// <summary>Shows or hides blame for a file (by full path); the file opens first when it is not open.</summary>
    [RelayCommand]
    private async Task ToggleBlame(string? fullPath)
    {
        if (string.IsNullOrEmpty(fullPath) || _documents is null || _lines is null || !IsReady) return;
        var doc = FindDocument(fullPath);
        if (doc is null)
        {
            await _documents.OpenFileAsync(fullPath).ConfigureAwait(true);
            doc = FindDocument(fullPath);
        }
        if (doc is not null) await _lines.ToggleBlameAsync(doc).ConfigureAwait(true);
    }

    private FileDocumentViewModel? FindDocument(string fullPath) =>
        _documents?.Documents.FirstOrDefault(d => Therion.Workspace.Editing.FilePaths.Comparer.Equals(d.FilePath ?? "", fullPath));
    [RelayCommand] private Task ShowTags() => _sync?.ShowTagsAsync() ?? Task.CompletedTask;
    [RelayCommand] private Task CreateTag() => _sync?.CreateTagAsync() ?? Task.CompletedTask;

    /// <summary>Export new work to a file (a bundle to carry to a laptop with no network).</summary>
    [RelayCommand] private Task ExportBundle() => _sync?.ExportBundleAsync() ?? Task.CompletedTask;
    /// <summary>Import work from a file (a bundle from another laptop).</summary>
    [RelayCommand] private Task ImportBundle() => _sync?.ImportBundleAsync() ?? Task.CompletedTask;

    /// <summary>Add to .gitignore: this file (by full path).</summary>
    [RelayCommand] private Task IgnoreFile(string? fullPath) => Ignore(fullPath, IgnoreKind.File);
    /// <summary>Add to .gitignore: this folder (by full path).</summary>
    [RelayCommand] private Task IgnoreFolder(string? fullPath) => Ignore(fullPath, IgnoreKind.Folder);
    /// <summary>Add to .gitignore: every file with this file's extension.</summary>
    [RelayCommand] private Task IgnoreExtension(string? fullPath) => Ignore(fullPath, IgnoreKind.Extension);

    private Task Ignore(string? fullPath, IgnoreKind kind) =>
        string.IsNullOrEmpty(fullPath) || _sync is null || !IsReady ? Task.CompletedTask : _sync.AddToGitIgnoreAsync(fullPath, kind);

    /// <summary>The "All *.ext files" label for a file, or null when it has no extension.</summary>
    public static string? ExtensionLabel(string? fullPath)
    {
        var name = Path.GetFileName(fullPath ?? "");
        var dot = name.LastIndexOf('.');
        return dot <= 0 || dot == name.Length - 1 ? null : string.Format(Tr.Get("Git_Ignore_ExtensionFmt"), name[dot..]);
    }

    /// <summary>Discard changes of one file (tracked files only; asks first).</summary>
    [RelayCommand]
    private Task Discard(SourceControlItem? item) =>
        item is null || !item.CanDiscard || _sync is null ? Task.CompletedTask : _sync.DiscardAsync([item.Entry]);

    /// <summary>Opens the repository's top folder in the system file manager.</summary>
    [RelayCommand]
    private void OpenRepositoryFolder()
    {
        if (_git?.Current.Repository is not { } repo) return;
        try { (ThIDE.AppServices.Provider.GetService(typeof(Therion.Build.IShellOpener)) as Therion.Build.IShellOpener)?.Open(repo.TopLevel); }
        catch { /* no file manager */ }
    }

    /// <summary>The status-bar widget: "Allow git here" asks; anything else opens the panel. (When git is
    /// ready the view shows the branch menu instead, which also offers the panel.)</summary>
    [RelayCommand]
    private async Task StatusBarClick()
    {
        if (CanAllowGit) await AllowGit().ConfigureAwait(true);
        // In a repository: the branch menu (switch, new branch, all branches, Source Control).
        if (IsReady && _sync is not null && BranchMenuRequested is not null)
        {
            BranchMenuRequested.Invoke(this, EventArgs.Empty);
            return;
        }
        ShowPanelRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Raised by a click on the status bar's branch in a repository: the view shows the branch menu.</summary>
    public event EventHandler? BranchMenuRequested;

    [RelayCommand]
    private void OpenPanel() => ShowPanelRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private async Task Open(SourceControlItem? item)
    {
        if (item is null || !item.CanOpen || _documents is null) return;
        await _documents.OpenFileAsync(item.FullPath).ConfigureAwait(true);
    }

    /// <summary>"Show Changes in Mapiah": the sketch in the linked Mapiah with its git changes on, at the first one.</summary>
    [RelayCommand]
    private async Task ShowChangesInMapiah(SourceControlItem? item)
    {
        if (item is not { CanShowInMapiah: true } || _mapiah is null) return;
        if (!await _mapiah.ShowGitChangesAsync(item.FullPath).ConfigureAwait(true))
            ShowInMapiahFailed?.Invoke(this, Tr.Get("MapiahLink_ShowChangesFailed"));
    }

    [RelayCommand]
    private Task Compare(SourceControlItem? item) => item is null ? Task.CompletedTask : CompareFile(item.FullPath);

    /// <summary>A file and its last-commit version in the external compare program.</summary>
    [RelayCommand]
    private async Task CompareExternal(SourceControlItem? item)
    {
        if (item is null || _git is null) return;
        if (await BuildCompareAsync(item.FullPath).ConfigureAwait(true) is { } request)
            ExternalCompareRequested?.Invoke(this, request);
    }

    /// <summary>Compares a file (by full path) with its last-commit version: from the panel, the
    /// Explorer and the editor tab.</summary>
    [RelayCommand]
    private async Task CompareFile(string? fullPath)
    {
        if (_git is null || string.IsNullOrEmpty(fullPath)) return;
        if (await BuildCompareAsync(fullPath).ConfigureAwait(true) is { } request)
            CompareRequested?.Invoke(this, request);
    }

    /// <summary>The comparison for <paramref name="fullPath"/>, or null (after <see cref="CompareFailed"/>).</summary>
    internal async Task<CompareRequest?> BuildCompareAsync(string fullPath)
    {
        if (_git is null) return null;
        if (_git.Current.State != GitRepoState.Ready)
        {
            CompareFailed?.Invoke(this, Message);
            return null;
        }
        var head = await _git.ReadHeadVersionAsync(fullPath).ConfigureAwait(true);
        if (head.Error is { } error)
        {
            CompareFailed?.Invoke(this, string.Format(Tr.Get("Git_Panel_ErrorFmt"), error));
            return null;
        }

        // The editor's text when the file is open (unsaved edits included), else what is on disk.
        string rightLabel, rightText;
        var open = _documents?.Documents.FirstOrDefault(d => Therion.Workspace.Editing.FilePaths.Comparer.Equals(d.FilePath ?? "", fullPath));
        if (open is not null)
        {
            rightLabel = Tr.Get(open.IsDirty ? "Git_Diff_EditorUnsaved" : "Git_Diff_Editor");
            rightText = open.DocumentText;
        }
        else if (File.Exists(fullPath))
        {
            rightLabel = Tr.Get("Git_Diff_Disk");
            try { rightText = Therion.Workspace.Editing.SourceFileIo.Read(fullPath).Text; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { CompareFailed?.Invoke(this, ex.Message); return null; }
        }
        else
        {
            rightLabel = Tr.Get("Git_Diff_Deleted");
            rightText = "";
        }

        var working = open is not null || File.Exists(fullPath) ? fullPath : null;
        return new CompareRequest(
            string.Format(Tr.Get("Git_Diff_TitleFmt"), Path.GetFileName(fullPath)),
            Tr.Get(head.Found ? "Git_Diff_Head" : "Git_Diff_HeadMissing"), head.Text,
            rightLabel, rightText, working)
        {
            External = new ExternalCompareSource(Path.GetFileName(fullPath), head.Found ? "HEAD" : null, null, null, null,
                File.Exists(fullPath) ? fullPath : null),
        };
    }

    // ---- helpers ---------------------------------------------------------------------

    /// <summary>The last commit holds a version of a file in this state.</summary>
    public static bool HasHeadVersion(GitFileState s) =>
        s is GitFileState.Modified or GitFileState.Deleted or GitFileState.Renamed or GitFileState.Conflicted;

    public static string StateName(GitFileState s) => Tr.Get(s switch
    {
        GitFileState.Modified => "Git_State_Modified",
        GitFileState.Added => "Git_State_Added",
        GitFileState.Untracked => "Git_State_Untracked",
        GitFileState.Deleted => "Git_State_Deleted",
        GitFileState.Renamed => "Git_State_Renamed",
        GitFileState.Conflicted => "Git_State_Conflicted",
        GitFileState.Ignored => "Git_State_Ignored",
        _ => "Git_State_Unchanged",
    });

    public static string OperationName(GitOperation op) => Tr.Get(op switch
    {
        GitOperation.Merge => "Git_Op_Merge",
        GitOperation.Rebase => "Git_Op_Rebase",
        GitOperation.CherryPick => "Git_Op_CherryPick",
        GitOperation.Revert => "Git_Op_Revert",
        _ => "Git_Op_Merge",
    });

    private static void OnUi(Action action)
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) action();
        else Avalonia.Threading.Dispatcher.UIThread.Post(action);
    }
}
