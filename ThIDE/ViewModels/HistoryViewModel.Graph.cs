// The History view's list: read a page at a time from HistoryGraph (the graph's lanes and lines, and the
// commits' texts), the filters (branches, file or folder, author, message), and the labels and marks that
// change while the commits stay the same. A newer request cancels the reading of an older one.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Vcs;
using Therion.Workspace.Editing;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.ViewModels;

public sealed partial class HistoryViewModel
{
    private HistoryGraph? _graph;
    private GitRunner? _graphRunner;
    private HistoryIndex? _index;
    private GitRefSnapshot? _refs;
    private HistoryMarks? _marks;
    private Dictionary<string, IReadOnlyList<HistoryLabel>> _labels = new();
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _filterCts;
    private bool _settingFilters;
    private bool _checkingRefs;
    private bool _checkAgain;

    /// <summary>How long after the last key the filters apply.</summary>
    internal TimeSpan FilterDelay { get; set; } = TimeSpan.FromMilliseconds(350);

    /// <summary>Every branch and tag, not only the current branch. Remembered for each project.</summary>
    [ObservableProperty] private bool _allBranches;
    /// <summary>Newest first across the branches, instead of each branch's commits together.</summary>
    [ObservableProperty] private bool _byDate;
    /// <summary>The project folder whose branch choice is shown.</summary>
    private string? _choiceRoot;
    /// <summary>The row with the filter boxes is shown.</summary>
    [ObservableProperty] private bool _isFilterOpen;
    [ObservableProperty] private string _filterPath = "";
    [ObservableProperty] private string _filterAuthor = "";
    [ObservableProperty] private string _filterText = "";
    /// <summary>How many commits the filters show, of how many.</summary>
    [ObservableProperty] private string _filterStatus = "";
    [ObservableProperty] private bool _hasFilterStatus;

    /// <summary>The branch choice as a list position: 0 the current branch, 1 all branches.</summary>
    public int BranchChoice
    {
        get => AllBranches ? 1 : 0;
        set { if (value >= 0) AllBranches = value == 1; }   // -1: the box is being rebuilt
    }

    partial void OnAllBranchesChanged(bool value)
    {
        OnPropertyChanged(nameof(BranchChoice));
        if (_settingFilters) return;
        if (_git?.Current.Root is { Length: > 0 } root)
        {
            _choiceRoot = root = FilePaths.Full(root);
            _settings?.Update(s => s with
            {
                GitHistoryAllBranches = [.. s.GitHistoryAllBranches.Where(r => !FilePaths.Comparer.Equals(r, root)), .. value ? new[] { root } : []],
            });
        }
        FilterApplied = ReloadAsync(SelectedCommit?.Oid, null);
    }

    /// <summary>Another project was opened: the branches it was last shown with.</summary>
    private void RecallBranchChoice(string? root)
    {
        if (string.IsNullOrEmpty(root) || FilePaths.Comparer.Equals(root = FilePaths.Full(root), _choiceRoot)) return;
        _choiceRoot = root;
        if (_settings is null) return;
        _settingFilters = true;
        AllBranches = _settings.Current.GitHistoryAllBranches.Contains(root, FilePaths.Comparer);
        _settingFilters = false;
    }

    /// <summary>The order as a list position: 0 by branch, 1 by date.</summary>
    public int OrderChoice
    {
        get => ByDate ? 1 : 0;
        set { if (value >= 0) ByDate = value == 1; }   // -1: the box is being rebuilt
    }

    partial void OnByDateChanged(bool value)
    {
        OnPropertyChanged(nameof(OrderChoice));
        _settings?.Update(s => s with { GitHistoryByDate = value });
        FilterApplied = ReloadAsync(SelectedCommit?.Oid, null);
    }

    partial void OnFilterPathChanged(string value) => FilterSoon();
    partial void OnFilterAuthorChanged(string value) => FilterSoon();
    partial void OnFilterTextChanged(string value) => FilterSoon();

    /// <summary>Closing the filter row takes its filters off, so that no filter works unseen.</summary>
    partial void OnIsFilterOpenChanged(bool value)
    {
        if (!value && !_settingFilters && HasFilters) ClearFilters();
    }

    private bool HasFilters => _scopeFullPath is not null || FilterPath.Length + FilterAuthor.Length + FilterText.Length > 0;

    /// <summary>The filters' last reading (tests wait for it).</summary>
    internal Task FilterApplied { get; private set; } = Task.CompletedTask;

    private void FilterSoon()
    {
        if (_settingFilters) return;
        _filterCts?.Cancel();
        var cts = _filterCts = new CancellationTokenSource();
        FilterApplied = Wait();

        async Task Wait()
        {
            try { await Task.Delay(FilterDelay, cts.Token).ConfigureAwait(true); }
            catch (OperationCanceledException) { return; }
            await ApplyFilters().ConfigureAwait(true);
        }
    }

    /// <summary>Applies what the filter boxes hold now (Enter).</summary>
    [RelayCommand]
    private async Task ApplyFilters()
    {
        _filterCts?.Cancel();
        if (!SetScope(FilterPath)) return;
        await ReloadAsync(SelectedCommit?.Oid, null).ConfigureAwait(true);
    }

    /// <summary>Empties the filter boxes and shows every commit again.</summary>
    [RelayCommand]
    private void ClearFilters()
    {
        SetFilters("", "", "");
        SetScope("");
        FilterApplied = ReloadAsync(SelectedCommit?.Oid, null);
    }

    /// <summary>Fills the filter boxes without reading.</summary>
    private void SetFilters(string path, string author, string text)
    {
        _filterCts?.Cancel();
        _settingFilters = true;
        (FilterPath, FilterAuthor, FilterText) = (path, author, text);
        if (author.Length + text.Length > 0) IsFilterOpen = true;
        _settingFilters = false;
    }

    /// <summary>
    /// The file or folder typed in the filter: from the opened folder or the repository's top folder, or a
    /// full path. One that no longer exists is looked up by its name alone. False (with a message) when it
    /// is outside the repository.
    /// </summary>
    private bool SetScope(string typed)
    {
        typed = typed.Trim().Trim('"');
        if (typed.Length > 0 && typed == _scope.Path) return true;   // shown already
        var snap = _git?.Current ?? GitSnapshot.Nothing;
        if (typed.Length == 0 || snap.Repository is not { } repo)
        {
            (_scopeFullPath, _scope) = (null, HistoryScope.Repository);
        }
        else
        {
            string? full = null;
            try
            {
                full = Path.GetFullPath(Path.Combine(snap.Root ?? repo.TopLevel, typed));
                if (!Path.Exists(full)) full = Path.GetFullPath(Path.Combine(repo.TopLevel, typed));
            }
            catch (ArgumentException) { /* not a path */ }
            if (full is null || snap.Index.Relative(full) is not { } rel)
            {
                _loadCts?.Cancel();
                _generation++;
                IsLoading = false;
                ClearList();
                SetMessage(string.Format(Tr.Culture, Tr.Get("Git_History_OutsideFmt"), typed));
                return false;
            }
            // One followed across renames when it is a file; a missing one may have been either.
            (_scopeFullPath, _scope) = rel.Length == 0 ? (null, HistoryScope.Repository) : (full, new HistoryScope(rel, File.Exists(full)));
        }
        IsFiltered = _scopeFullPath is not null;
        UpdateScopeText();
        return true;
    }

    private HistoryQuery Query() => new(_scope)
    {
        AllBranches = AllBranches, Order = ByDate ? HistoryOrder.ByDate : HistoryOrder.ByBranch, Author = FilterAuthor, Text = FilterText,
    };

    // ---- reading ---------------------------------------------------------------------------

    private async Task<HistoryGraph?> GraphAsync()
    {
        if (_git?.Current is not { State: GitRepoState.Ready, Repository: { } repo }) return null;
        if (await _git.GetRunnerAsync().ConfigureAwait(true) is not { } runner) return null;
        if (_graph is null || !ReferenceEquals(_graphRunner, runner) || _graph.Repository != repo)
            (_graph, _graphRunner) = (new HistoryGraph(runner, repo), runner);
        return _graph;
    }

    private void ClearList()
    {
        Commits.Clear();
        Files.Clear();
        SelectedCommit = null;
        HasMore = false;
        (_index, _refs, _marks) = (null, null, null);
        SetFilterStatus("");
    }

    /// <summary>Reads the list anew, from the first page.</summary>
    /// <param name="selectOid">The commit to select, however far down it is.</param>
    /// <param name="keepRows">Keep showing the old rows until the new ones are there, and read as many.</param>
    private async Task ReloadAsync(string? selectOid, string? hint, bool keepRows = false)
    {
        var generation = ++_generation;
        _loadCts?.Cancel();
        var ct = (_loadCts = new CancellationTokenSource()).Token;
        var rows = keepRows ? Commits.Count : 0;
        if (keepRows) (_index, HasMore) = (null, false);
        else
        {
            ClearList();
            SetMessage(hint ?? "");
        }
        var snap = _git?.Current ?? GitSnapshot.Nothing;
        if (_git is null || snap.State != GitRepoState.Ready)
        {
            IsLoading = false;
            ClearList();
            SetMessage(Tr.Get(snap.State == GitRepoState.NotAllowed ? "Git_Panel_NotAllowed" : "Git_History_NotReady"));
            return;
        }
        RecallBranchChoice(snap.Root);
        _loadedHead = snap.Status.Branch.Oid;
        IsLoading = true;
        try
        {
            var graph = await GraphAsync().ConfigureAwait(true);
            if (generation != _generation) return;
            if (graph is null)
            {
                ClearList();
                SetMessage(Tr.Get("Git_History_NotReady"));
                return;
            }
            var refs = await graph.RefsAsync(ct).ConfigureAwait(true);
            var index = await graph.IndexAsync(Query(), refs, ct).ConfigureAwait(true);
            var at = selectOid is null ? -1 : index.IndexOf(selectOid);
            var page = await graph.PageAsync(index, 0, Math.Max(Math.Max(PageSize, rows), at + 1), ct).ConfigureAwait(true);
            if (generation != _generation) return;

            if (keepRows)
            {
                // The selection may have moved while the old rows were still there.
                if (SelectedCommit is { } now) at = index.IndexOf(now.Oid);
                var marked = _marks;
                ClearList();
                _marks = marked;   // until they are read again, below
                SetMessage(hint ?? "");
            }
            (_index, _refs, _labels) = (index, refs, HistoryCommitItem.LabelsOf(refs));
            AddRows(page);
            if (index.Query.IsFiltered && index.Total > 0)
            {
                SetFilterStatus(string.Format(Tr.Culture, Tr.Get("Git_History_FilterStatusFmt"), index.Count.ToString("N0", Tr.Culture), index.Total.ToString("N0", Tr.Culture)));
                if (index.Count == 0) SetMessage(Tr.Get("Git_History_NoMatch"));
            }
            else if (Commits.Count == 0 && !HasMessage) SetMessage(Tr.Get("Git_History_Empty"));
            if (at >= 0 && at < Commits.Count)
            {
                SelectedCommit = Commits[at];
                ScrollToRequested?.Invoke(this, Commits[at]);
            }
            IsLoading = false;

            var marks = await graph.MarksAsync(refs, index.Query.AllBranches, ct).ConfigureAwait(true);
            if (generation == _generation) Decorate(marks);
        }
        catch (OperationCanceledException) { /* a newer request took over */ }
        catch (Exception ex) when (ex is GitCommandException or GitNotAllowedException)
        {
            if (generation == _generation)
            {
                ClearList();
                SetMessage(string.Format(Tr.Get("Git_Panel_ErrorFmt"), ex.Message));
            }
        }
        finally
        {
            if (generation == _generation)
            {
                IsLoading = false;
                if (_checkAgain) RefsChecked = CheckRefsAsync();
            }
        }
    }

    [RelayCommand]
    private async Task LoadMore()
    {
        if (IsLoading || !HasMore || _index is not { } index || _graph is not { } graph || _loadCts is not { } cts) return;
        var generation = _generation;
        IsLoading = true;
        try
        {
            var page = await graph.PageAsync(index, Commits.Count, PageSize, cts.Token).ConfigureAwait(true);
            if (generation == _generation) AddRows(page);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is GitCommandException or GitNotAllowedException)
        {
            if (generation == _generation) SetMessage(string.Format(Tr.Get("Git_Panel_ErrorFmt"), ex.Message));
        }
        finally
        {
            if (generation == _generation) IsLoading = false;
        }
    }

    private void AddRows(IReadOnlyList<(HistoryEntry Entry, GraphRow Row)> page)
    {
        foreach (var (entry, row) in page)
        {
            var item = new HistoryCommitItem(entry, row);
            Decorate(item);
            Commits.Add(item);
        }
        HasMore = _index is { } index && page.Count > 0 && Commits.Count < index.Count;
    }

    private void SetFilterStatus(string text)
    {
        FilterStatus = text;
        HasFilterStatus = text.Length > 0;
    }

    // ---- labels and marks --------------------------------------------------------------------

    /// <summary>The last look at what changed in the repository (tests wait for it).</summary>
    internal Task RefsChecked { get; private set; } = Task.CompletedTask;

    private void Decorate(HistoryMarks marks)
    {
        _marks = marks;
        foreach (var item in Commits) Decorate(item);
        UpdateCommands();
    }

    private void Decorate(HistoryCommitItem item) => item.Decorate(_labels.GetValueOrDefault(item.Oid) ?? [], item.Oid == _refs?.Head,
        _marks ?? HistoryMarks.None, oid => _labels.GetValueOrDefault(oid) is [var first, ..] && first.Name.Length > 0 ? first.Name : oid[..Math.Min(7, oid.Length)]);

    /// <summary>
    /// After anything changed in the repository: new commits in what is shown reload the list, keeping the
    /// selection; a branch, tag, fetch or push that adds none only moves the labels and marks.
    /// </summary>
    private async Task CheckRefsAsync()
    {
        if (_checkingRefs || IsLoading) { _checkAgain = true; return; }
        _checkingRefs = true;
        _checkAgain = false;
        var generation = _generation;
        try
        {
            var old = _graph;
            if (await GraphAsync().ConfigureAwait(true) is not { } graph || generation != _generation) return;
            if (old is not null && old.Repository.TopLevel != graph.Repository.TopLevel)
            {
                // Another project: its history, from the top.
                SetFilters("", "", "");
                SetScope("");
                await ReloadAsync(null, null).ConfigureAwait(true);
                return;
            }
            var refs = await graph.RefsAsync().ConfigureAwait(true);
            if (generation != _generation || _index is not { } index || refs.SameAs(_refs)) return;
            var all = index.Query.AllBranches;
            HistoryMarks? marks = null;
            var reload = refs.Head != _refs?.Head;
            if (!reload && !refs.Tips(all).SequenceEqual(_refs?.Tips(all) ?? []))
            {
                // On the current branch only the remote's side moved: a push adds nothing to the list,
                // a fetch may add what waits there.
                if (!all) marks = await graph.MarksAsync(refs, all).ConfigureAwait(true);
                if (generation != _generation) return;
                reload = marks is null || _marks is null || !marks.NotPulled.SetEquals(_marks.NotPulled);
            }
            if (reload)
            {
                await ReloadAsync(SelectedCommit?.Oid, null, keepRows: true).ConfigureAwait(true);
                return;
            }
            marks ??= await graph.MarksAsync(refs, all).ConfigureAwait(true);
            if (generation != _generation) return;
            (_refs, _labels) = (refs, HistoryCommitItem.LabelsOf(refs));
            Decorate(marks);
        }
        catch (Exception ex) when (ex is GitCommandException or GitNotAllowedException or OperationCanceledException) { /* the next change asks again */ }
        finally
        {
            _checkingRefs = false;
            if (_checkAgain && !IsLoading) await CheckRefsAsync().ConfigureAwait(true);
        }
    }
}
