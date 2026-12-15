// History: the commits of the repository, or of one file (following it across renames) or folder, a
// page at a time (more load as the list is scrolled to its end or on "Load more"). A commit shows its
// full message and the files it changed; a file opens its diff for that commit. Per commit: Revert (a
// new commit that undoes it), Create tag here, New branch here and Copy hash. Plain list, newest first.
// With one commit selected, "What changed since this commit" (up to the last commit); with two (Ctrl+
// click), "What changed between these commits": the survey report.
// Reading is Therion.Vcs's GitLog; changes go through IGitSyncService.

using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Vcs;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.ViewModels;

/// <summary>One commit row.</summary>
public sealed class HistoryCommitItem
{
    public HistoryCommitItem(HistoryEntry entry) => Entry = entry;

    public HistoryEntry Entry { get; }
    public string Oid => Entry.Oid;
    public string ShortOid => Entry.ShortOid;
    public string Subject => Entry.Subject;
    public string Author => Entry.Author;
    public string WhenText => Entry.When == DateTimeOffset.MinValue ? "" : Entry.When.LocalDateTime.ToString("g", CultureInfo.CurrentCulture);
    public string Refs => Entry.Refs;
    public bool HasRefs => Entry.Refs.Length > 0;
    public bool IsMerge => Entry.IsMerge;
    /// <summary>The author, the date, and in a file's history a rename.</summary>
    public string Detail
    {
        get
        {
            var text = Author + "  ·  " + WhenText;
            if (Entry.OldPath is { } old) text += "  ·  " + string.Format(Tr.Get("Git_History_RenamedFromFmt"), old);
            return text;
        }
    }
}

/// <summary>One file a commit changed.</summary>
public sealed class HistoryFileItem
{
    public HistoryFileItem(CommitFile file)
    {
        File = file;
        var path = file.Path;
        Name = path.Contains('/') ? path[(path.LastIndexOf('/') + 1)..] : path;
        Folder = path.Contains('/') ? path[..path.LastIndexOf('/')] : "";
        if (file.OldPath is { } old) Folder = (Folder.Length == 0 ? "" : Folder + "  ") + "← " + old;
    }

    public CommitFile File { get; }
    public string Name { get; }
    public string Folder { get; }
    public string Badge => File.Status.ToString();
    public string StatusText => Tr.Get(File.Status switch
    {
        'A' => "Git_State_Added",
        'D' => "Git_State_Deleted",
        'R' => "Git_State_Renamed",
        'C' => "Git_History_Copied",
        _ => "Git_State_Modified",
    });
}

public sealed partial class HistoryViewModel : ObservableObject
{
    /// <summary>Commits read per page.</summary>
    public const int PageSize = 100;

    private readonly IGitService? _git;
    private readonly IGitSyncService? _sync;
    private readonly Action<string>? _copy;
    private HistoryScope _scope = HistoryScope.Repository;
    private string? _scopeFullPath;
    private string? _nextPath;
    private string? _loadedHead;
    private int _generation;
    private CancellationTokenSource? _detailsCts;

    public HistoryViewModel() { } // design-time

    /// <param name="copy">Puts text on the clipboard (default: the app's clipboard).</param>
    public HistoryViewModel(IGitService git, IGitSyncService? sync = null) : this(git, sync, copy: null) { }

    internal HistoryViewModel(IGitService git, IGitSyncService? sync, Action<string>? copy)
    {
        _git = git;
        _sync = sync;
        _copy = copy ?? ClipboardHelper.SetText;
        _git.Changed += (_, _) => OnUi(OnGitChanged);
        LocProxy.Instance.PropertyChanged += (_, _) => UpdateScopeText();
        UpdateScopeText();
    }

    public ObservableCollection<HistoryCommitItem> Commits { get; } = new();
    public ObservableCollection<HistoryFileItem> Files { get; } = new();

    [ObservableProperty] private HistoryCommitItem? _selectedCommit;
    [ObservableProperty] private string _scopeText = "";
    /// <summary>The list shows one file or folder (Show whole repository is offered).</summary>
    [ObservableProperty] private bool _isFiltered;
    [ObservableProperty] private bool _isLoading;
    [ObservableProperty] private bool _hasMore;
    /// <summary>Why nothing is listed (no repository, git not allowed, no commits), or a hint.</summary>
    [ObservableProperty] private string _message = "";
    [ObservableProperty] private bool _hasMessage;
    /// <summary>The selected commit's full message and identity.</summary>
    [ObservableProperty] private string _details = "";
    [ObservableProperty] private bool _hasSelection;
    [ObservableProperty] private bool _canRevert;
    [ObservableProperty] private bool _canChange;
    /// <summary>One or two commits are selected: the report can be made.</summary>
    [ObservableProperty] private bool _canShowWhatChanged;
    [ObservableProperty] private string _whatChangedLabel = "";

    private System.Collections.Generic.IReadOnlyList<HistoryCommitItem> _selectedCommits = [];

    /// <summary>The commits selected in the list (the view passes them; Ctrl+click selects a second).</summary>
    public System.Collections.Generic.IReadOnlyList<HistoryCommitItem> SelectedCommits
    {
        get => _selectedCommits;
        set
        {
            _selectedCommits = value;
            UpdateWhatChanged();
        }
    }

    private void UpdateWhatChanged()
    {
        var n = _selectedCommits.Count == 0 && SelectedCommit is not null ? 1 : _selectedCommits.Count;
        CanShowWhatChanged = _git?.Current.State == GitRepoState.Ready && n is 1 or 2;
        WhatChangedLabel = Tr.Get(n == 2 ? "Git_History_WhatChangedBetween" : "Git_History_WhatChangedSince");
    }

    /// <summary>
    /// The report: between the two selected commits (older to newer), or from the selected commit to the
    /// last commit of the branch.
    /// </summary>
    [RelayCommand]
    private void WhatChanged()
    {
        var picked = _selectedCommits.Count > 0 ? _selectedCommits : SelectedCommit is { } one ? [one] : [];
        if (picked.Count is not (1 or 2)) return;
        if (picked.Count == 2)
        {
            var ordered = picked.OrderByDescending(c => Commits.IndexOf(c)).ToList();   // the list is newest first
            WhatChangedRequested?.Invoke(this, new ChangeRange(ordered[0].Oid, ordered[1].Oid,
                string.Format(Tr.Culture, Tr.Get("Git_Report_BetweenFmt"), ordered[0].ShortOid, ordered[1].ShortOid)));
            return;
        }
        var head = _git?.Current.Status.Branch.Oid;
        if (string.IsNullOrEmpty(head)) return;
        WhatChangedRequested?.Invoke(this, new ChangeRange(picked[0].Oid, head,
            string.Format(Tr.Culture, Tr.Get("Git_Report_SinceFmt"), picked[0].ShortOid, picked[0].Subject)));
    }

    /// <summary>Raised to show the History view.</summary>
    public event EventHandler? ShowRequested;
    /// <summary>Raised when a diff is ready to show.</summary>
    public event EventHandler<CompareRequest>? CompareRequested;

    /// <summary>Raised to open a file's diff in the external compare program (Settings ▸ Git).</summary>
    public event EventHandler<CompareRequest>? ExternalCompareRequested;
    /// <summary>Raised with a message when a diff could not be made.</summary>
    public event EventHandler<string>? CompareFailed;
    /// <summary>Raised to show the "what changed" report for a range of commits.</summary>
    public event EventHandler<ChangeRange>? WhatChangedRequested;
    /// <summary>Raised after the list was (re)loaded and a commit selected; the view scrolls to it.</summary>
    public event EventHandler<HistoryCommitItem>? ScrollToRequested;

    /// <summary>Reads the repository's history as soon as a repository is ready, without being asked
    /// (the app's History view does; a view-model made for a test reads only when told).</summary>
    public bool LoadWhenReady { get; set; }

    /// <summary>The scope shown: the repository, or a file or folder by full path.</summary>
    public string? ScopeFullPath => _scopeFullPath;

    private void UpdateScopeText() => ScopeText = _scopeFullPath is { } p
        ? string.Format(Tr.Get(_scope.IsFile ? "Git_History_FileFmt" : "Git_History_FolderFmt"), Path.GetFileName(Path.TrimEndingDirectorySeparator(p)))
        : Tr.Get("Git_History_Repository");

    // ---- showing ---------------------------------------------------------------------------

    /// <summary>Shows the whole repository's history (with an optional hint line).</summary>
    public Task ShowRepositoryAsync(string? hint = null) => ShowAsync(null, null, hint);

    /// <summary>Shows the history of a file or folder (by full path).</summary>
    public Task ShowPathAsync(string fullPath) => ShowAsync(fullPath, null, null);

    /// <summary>Shows a file's history with <paramref name="oid"/> selected (from blame).</summary>
    public Task ShowCommitAsync(string? fullPath, string oid) => ShowAsync(fullPath, oid, null);

    [RelayCommand]
    private Task ShowRepository() => ShowAsync(null, null, null);

    private async Task ShowAsync(string? fullPath, string? selectOid, string? hint)
    {
        ShowRequested?.Invoke(this, EventArgs.Empty);
        var snap = _git?.Current ?? GitSnapshot.Nothing;
        _scopeFullPath = null;
        _scope = HistoryScope.Repository;
        if (fullPath is not null && snap.Index.Relative(Path.GetFullPath(fullPath)) is { Length: > 0 } rel)
        {
            var full = Path.GetFullPath(fullPath);
            _scopeFullPath = full;
            _scope = new HistoryScope(rel, IsFile: !Directory.Exists(full));
        }
        IsFiltered = _scopeFullPath is not null;
        UpdateScopeText();
        await ReloadAsync(selectOid, hint).ConfigureAwait(true);
    }

    [RelayCommand]
    private Task Refresh() => ReloadAsync(SelectedCommit?.Oid, null);

    private async Task ReloadAsync(string? selectOid, string? hint)
    {
        var generation = ++_generation;
        Commits.Clear();
        Files.Clear();
        SelectedCommit = null;
        HasMore = false;
        _nextPath = null;
        SetMessage(hint ?? "");
        var snap = _git?.Current ?? GitSnapshot.Nothing;
        if (_git is null || snap.State != GitRepoState.Ready)
        {
            SetMessage(Tr.Get(snap.State == GitRepoState.NotAllowed ? "Git_Panel_NotAllowed" : "Git_History_NotReady"));
            return;
        }
        _loadedHead = snap.Status.Branch.Oid;
        await LoadPageAsync(generation).ConfigureAwait(true);
        if (generation != _generation) return;
        if (Commits.Count == 0 && !HasMessage) SetMessage(Tr.Get("Git_History_Empty"));
        if (selectOid is null) return;
        // Look for the commit in further pages (blame may name an old one), up to a limit.
        for (int pages = 0; pages < 20; pages++)
        {
            var hit = Commits.FirstOrDefault(c => c.Oid.StartsWith(selectOid, StringComparison.OrdinalIgnoreCase));
            if (hit is not null)
            {
                SelectedCommit = hit;
                ScrollToRequested?.Invoke(this, hit);
                return;
            }
            if (!HasMore) return;
            await LoadPageAsync(generation).ConfigureAwait(true);
            if (generation != _generation) return;
        }
    }

    [RelayCommand]
    private Task LoadMore() => IsLoading || !HasMore ? Task.CompletedTask : LoadPageAsync(_generation);

    private async Task LoadPageAsync(int generation)
    {
        if (_git is null || _git.Current is not { State: GitRepoState.Ready, Repository: { } repo }) return;
        if (await _git.GetRunnerAsync().ConfigureAwait(true) is not { } runner) return;
        IsLoading = true;
        try
        {
            var page = await new GitLog(runner, repo).ReadAsync(_scope, Commits.Count, PageSize, _nextPath).ConfigureAwait(true);
            if (generation != _generation) return;
            foreach (var e in page.Entries) Commits.Add(new HistoryCommitItem(e));
            HasMore = page.HasMore;
            _nextPath = page.NextPath;
        }
        catch (Exception ex) when (ex is GitCommandException or GitNotAllowedException)
        {
            if (generation == _generation) SetMessage(string.Format(Tr.Get("Git_Panel_ErrorFmt"), ex.Message));
        }
        finally
        {
            if (generation == _generation) IsLoading = false;
        }
    }

    private void SetMessage(string text)
    {
        Message = text;
        HasMessage = text.Length > 0;
    }

    /// <summary>New commits (a commit, pull, switch): the list reloads, keeping the selection.</summary>
    private void OnGitChanged()
    {
        var snap = _git?.Current ?? GitSnapshot.Nothing;
        UpdateCommands();
        if (snap.State != GitRepoState.Ready || snap.Status.Branch.Oid == _loadedHead) return;
        // Not read yet (a repository just opened, the view restored with the layout): the whole
        // repository's history, quietly, when the app asked for that. Read before: again, keeping
        // the selection.
        if (_loadedHead is null && !LoadWhenReady) return;
        _ = ReloadAsync(SelectedCommit?.Oid, null);
    }

    // ---- the selected commit ---------------------------------------------------------------

    partial void OnSelectedCommitChanged(HistoryCommitItem? value)
    {
        HasSelection = value is not null;
        UpdateCommands();
        UpdateWhatChanged();
        _ = LoadDetailsAsync(value);
    }

    private void UpdateCommands()
    {
        var snap = _git?.Current ?? GitSnapshot.Nothing;
        var calm = _sync is not null && snap.State == GitRepoState.Ready && snap.Status.Operation == GitOperation.None
            && !snap.Status.HasConflicts && !(_sync?.IsBusy ?? false);
        CanChange = calm && SelectedCommit is not null;
        CanRevert = CanChange && SelectedCommit is { IsMerge: false };
    }

    private async Task LoadDetailsAsync(HistoryCommitItem? item)
    {
        _detailsCts?.Cancel();
        Files.Clear();
        if (item is null)
        {
            Details = "";
            return;
        }
        var e = item.Entry;
        var details = e.Message + "\n\n" + e.Oid + "\n" + e.Author + (e.AuthorEmail.Length > 0 ? " <" + e.AuthorEmail + ">" : "") + "  ·  " + item.WhenText;
        if (e.Refs.Length > 0) details += "\n" + e.Refs;
        if (e.IsMerge) details += "\n" + Tr.Get("Git_History_MergeNote");
        Details = details;
        if (_git?.Current is not { State: GitRepoState.Ready, Repository: { } repo }) return;
        if (await _git.GetRunnerAsync().ConfigureAwait(true) is not { } runner) return;
        var cts = _detailsCts = new CancellationTokenSource();
        try
        {
            var files = await new GitLog(runner, repo).FilesAsync(e, cts.Token).ConfigureAwait(true);
            if (cts.IsCancellationRequested || !ReferenceEquals(SelectedCommit, item)) return;
            // In a file's history, the file comes first.
            foreach (var f in files.OrderBy(f => f.Path == e.Path ? 0 : 1).ThenBy(f => f.Path, StringComparer.Ordinal))
                Files.Add(new HistoryFileItem(f));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is GitCommandException or GitNotAllowedException)
        {
            Details += "\n\n" + string.Format(Tr.Get("Git_Panel_ErrorFmt"), ex.Message);
        }
    }

    // ---- diffs -------------------------------------------------------------------------------

    /// <summary>A file's diff in the selected commit (against its first parent).</summary>
    [RelayCommand]
    private async Task OpenFileDiff(HistoryFileItem? file)
    {
        if (file is null || SelectedCommit is not { } commit) return;
        if (await BuildDiffAsync(commit.Entry, file.File).ConfigureAwait(true) is { } request)
            CompareRequested?.Invoke(this, request);
    }

    /// <summary>A file's diff in the selected commit, in the external compare program.</summary>
    [RelayCommand]
    private async Task OpenFileDiffExternal(HistoryFileItem? file)
    {
        if (file is null || SelectedCommit is not { } commit) return;
        if (await BuildDiffAsync(commit.Entry, file.File).ConfigureAwait(true) is { } request)
            ExternalCompareRequested?.Invoke(this, request);
    }

    /// <summary>In a file's history: that file's diff in a commit (double-click on the commit).</summary>
    [RelayCommand]
    private async Task OpenCommitDiff(HistoryCommitItem? item)
    {
        item ??= SelectedCommit;
        if (item is null) return;
        if (!_scope.IsFile || item.Entry.Path is not { } path)
        {
            SelectedCommit = item;
            return;
        }
        var status = item.Entry.Status == '\0' ? 'M' : item.Entry.Status;
        var file = new CommitFile(status, path, item.Entry.OldPath);
        if (await BuildDiffAsync(item.Entry, file).ConfigureAwait(true) is { } request)
            CompareRequested?.Invoke(this, request);
    }

    internal async Task<CompareRequest?> BuildDiffAsync(HistoryEntry commit, CommitFile file)
    {
        if (_git is null) return null;
        var name = file.Path.Contains('/') ? file.Path[(file.Path.LastIndexOf('/') + 1)..] : file.Path;
        var oldPath = file.OldPath ?? file.Path;
        string leftText = "", rightText = "";
        string? parent = commit.Parents.Count > 0 ? commit.Parents[0] : null;
        if (parent is not null && file.Status != 'A')
        {
            var left = await _git.ReadRevisionAsync(parent, oldPath, name).ConfigureAwait(true);
            if (left.Error is { } error) { CompareFailed?.Invoke(this, string.Format(Tr.Get("Git_Panel_ErrorFmt"), error)); return null; }
            leftText = left.Text;
        }
        if (file.Status != 'D')
        {
            var right = await _git.ReadRevisionAsync(commit.Oid, file.Path, name).ConfigureAwait(true);
            if (right.Error is { } error) { CompareFailed?.Invoke(this, string.Format(Tr.Get("Git_Panel_ErrorFmt"), error)); return null; }
            rightText = right.Text;
        }
        var parentShort = parent is null ? "" : parent[..Math.Min(7, parent.Length)];
        var leftLabel = parent is null || file.Status == 'A' ? Tr.Get("Git_History_NoFileBefore") : parentShort + "  " + oldPath;
        var rightLabel = file.Status == 'D' ? Tr.Get("Git_History_FileDeleted") : commit.ShortOid + "  " + file.Path;
        return new CompareRequest(string.Format(Tr.Get("Git_History_DiffTitleFmt"), name, commit.ShortOid), leftLabel, leftText, rightLabel, rightText)
        {
            External = new ExternalCompareSource(name,
                parent is not null && file.Status != 'A' ? parent : null, oldPath,
                file.Status != 'D' ? commit.Oid : null, file.Path),
        };
    }

    // ---- actions -------------------------------------------------------------------------------

    [RelayCommand]
    private Task Revert() =>
        SelectedCommit is { IsMerge: false } c && _sync is not null ? _sync.RevertCommitAsync(c.Entry.ToCommitInfo()) : Task.CompletedTask;

    [RelayCommand]
    private Task CreateTag() =>
        SelectedCommit is { } c && _sync is not null ? _sync.CreateTagAtAsync(c.Entry.ToCommitInfo()) : Task.CompletedTask;

    [RelayCommand]
    private Task CreateBranch() =>
        SelectedCommit is { } c && _sync is not null ? _sync.CreateBranchAsync(c.Entry.ToCommitInfo()) : Task.CompletedTask;

    [RelayCommand]
    private void CopyHash()
    {
        if (SelectedCommit is { } c) _copy?.Invoke(c.Oid);
    }

    private static void OnUi(Action action)
    {
        if (Avalonia.Application.Current is null || Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) action();
        else Avalonia.Threading.Dispatcher.UIThread.Post(action);
    }
}
