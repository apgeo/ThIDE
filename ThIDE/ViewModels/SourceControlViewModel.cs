// Source Control (read-only): the repository the workspace belongs to, its branch and how it stands
// against the upstream, and the changed files in three groups (conflicts, changes in the opened
// folder, other changes in the repository), each with Open and Compare with last commit. Also drives
// the status-bar widget and the git colour of open editor tabs. Nothing here writes to the
// repository; committing and syncing come later.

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
    /// <summary>The file is on disk to open.</summary>
    public bool CanOpen => State != GitFileState.Deleted;
}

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

/// <summary>A comparison ready to show: the last commit's text against the current one.</summary>
public sealed record CompareRequest(string Title, string LeftLabel, string LeftText, string RightLabel, string RightText);

public sealed partial class SourceControlViewModel : ObservableObject
{
    private readonly IGitService? _git;
    private readonly IDocumentService? _documents;
    private readonly Func<string, Task<bool>> _confirmAllow;

    public SourceControlViewModel() { } // design-time

    /// <param name="confirmAllow">Asks the user whether to allow git in a folder (default: the dialog).</param>
    public SourceControlViewModel(IGitService git, IDocumentService? documents = null)
        : this(git, documents, confirmAllow: null) { }

    internal SourceControlViewModel(IGitService git, IDocumentService? documents, Func<string, Task<bool>>? confirmAllow)
    {
        _git = git;
        _documents = documents;
        _confirmAllow = confirmAllow ?? GitAllowPrompt.AskAsync;
        _git.Changed += (_, _) => OnUi(Apply);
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

    public ObservableCollection<SourceControlGroup> Groups { get; } = new();

    /// <summary>Raised when a comparison is ready to show (the shell opens the diff window).</summary>
    public event EventHandler<CompareRequest>? CompareRequested;
    /// <summary>Raised with a message when a comparison could not be made.</summary>
    public event EventHandler<string>? CompareFailed;
    /// <summary>Raised to show the Source Control panel (from the status bar).</summary>
    public event EventHandler? ShowPanelRequested;

    private void Apply()
    {
        var snap = _git?.Current ?? GitSnapshot.Nothing;
        State = snap.State;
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
        HasOperation = IsReady && status.Operation != GitOperation.None;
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

        RebuildGroups(snap);
        ApplyToDocuments(snap);
    }

    private string StatusText(GitBranchInfo branch, RepoStatus status)
    {
        var text = BranchText;
        if (HasOperation) text += " · " + OperationName(status.Operation);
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
        Add("conflicts", "Git_Group_Conflicts", g.Conflicts);
        Add("project", "Git_Group_InProject", g.InProject);
        Add("other", "Git_Group_Other", g.Other);
        HasNoChanges = Groups.Count == 0;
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

    /// <summary>The status-bar widget: "Allow git here" asks; anything else opens the panel.</summary>
    [RelayCommand]
    private async Task StatusBarClick()
    {
        if (CanAllowGit) await AllowGit().ConfigureAwait(true);
        ShowPanelRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private async Task Open(SourceControlItem? item)
    {
        if (item is null || !item.CanOpen || _documents is null) return;
        await _documents.OpenFileAsync(item.FullPath).ConfigureAwait(true);
    }

    [RelayCommand]
    private Task Compare(SourceControlItem? item) => item is null ? Task.CompletedTask : CompareFile(item.FullPath);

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

        return new CompareRequest(
            string.Format(Tr.Get("Git_Diff_TitleFmt"), Path.GetFileName(fullPath)),
            Tr.Get(head.Found ? "Git_Diff_Head" : "Git_Diff_HeadMissing"), head.Text,
            rightLabel, rightText);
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
