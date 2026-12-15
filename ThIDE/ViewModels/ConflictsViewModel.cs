// Merge conflicts: the files a merge left in conflict, each with Keep mine, Take theirs, Open and
// edit, Mark resolved and Compare (mine, common ancestor, theirs), then Finish merge or Abort merge.
// A survey file also has Combine both additions (both sides only added input lines, shot rows or
// equates), for the whole file here and for one block from the editor.
// A revert that stopped on conflicts is handled the same way (Finish revert, Abort revert); files left
// in conflict by bringing back work put aside are resolved here too, with nothing to finish.
// Shown as a group at the top of Source Control and in its own view, which opens by itself when a
// merge is found in progress (a Sync that stopped on conflicts, or a project opened mid-merge).
// The work is IGitSyncService's; what each file is (deleted on one side, binary, markers left) is
// Therion.Vcs's ConflictResolver.Describe.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Vcs;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.ViewModels;

/// <summary>One file in conflict.</summary>
public sealed class ConflictItem
{
    public ConflictItem(ConflictFile file)
    {
        File = file;
        Name = Path.GetFileName(file.FullPath);
        Folder = Path.GetDirectoryName(file.Path.Replace('/', Path.DirectorySeparatorChar)) ?? "";
    }

    public ConflictFile File { get; }
    public GitFileEntry Entry => File.Entry;
    public string FullPath => File.FullPath;
    public string Name { get; }
    /// <summary>The repository-relative folder, shown dimmed.</summary>
    public string Folder { get; }
    public GitFileState State => GitFileState.Conflicted;

    /// <summary>What each side did ("Both changed", "Deleted by them").</summary>
    public string KindText => Tr.Get("Git_ConflictKind_" + File.Kind);

    /// <summary>A second line: binary, or how many conflict blocks are left in the file.</summary>
    public string DetailText =>
        File.IsBinary ? Tr.Get("Git_Conflict_Binary")
        : File.HasMarkers ? Tr.Plural("Git_Conflict_BlocksLeft", Math.Max(1, File.MarkerBlocks))
        : File.IsDeletion ? ""
        : Tr.Get("Git_Conflict_NoMarkersLeft");

    /// <summary>The Take theirs button: hidden when both sides deleted the file (Keep mine, which then
    /// reads "Accept deletion", says it all).</summary>
    public bool CanTakeTheirs => File.MineExists || File.TheirsExists;

    public string KeepMineLabel => Tr.Get(!File.MineExists ? "Git_Conflict_AcceptDeletion"
        : !File.TheirsExists ? "Git_Conflict_KeepFile" : "Git_Conflict_KeepMine");
    public string KeepMineTip => Tr.Get(!File.MineExists ? "Git_Conflict_KeepDeletedTip"
        : !File.TheirsExists ? "Git_Conflict_KeepFileTip" : "Git_Conflict_KeepMineTip");
    public string TakeTheirsLabel => Tr.Get(!File.TheirsExists ? "Git_Conflict_AcceptDeletion"
        : !File.MineExists ? "Git_Conflict_RestoreFile" : "Git_Conflict_TakeTheirs");
    public string TakeTheirsTip => Tr.Get(!File.TheirsExists ? "Git_Conflict_AcceptTheirDeletionTip"
        : !File.MineExists ? "Git_Conflict_RestoreFileTip" : "Git_Conflict_TakeTheirsTip");

    /// <summary>Open and edit, and Mark resolved: a text file on disk (a binary file is mine or theirs only).</summary>
    public bool CanEdit => File.CanEdit;
    /// <summary>Mark resolved: a text file, or a deletion conflict settled by hand (file deleted or kept).</summary>
    public bool CanMarkResolved => !File.IsBinary;
    /// <summary>Compare the three versions: a text file.</summary>
    public bool CanCompare => !File.IsBinary;
    /// <summary>Combine both additions: a survey file both sides changed, with conflict blocks left.</summary>
    public bool CanCombine => ConflictResolver.CanCombine(File);
}

/// <summary>Mine, the common ancestor and theirs of one file, ready to show side by side.</summary>
public sealed record MergeCompareRequest(string Title, string MineLabel, string? Mine, string AncestorLabel, string? Ancestor,
    string TheirsLabel, string? Theirs);

public sealed partial class ConflictsViewModel : ObservableObject
{
    private readonly IGitService? _git;
    private readonly IGitSyncService? _sync;
    private readonly IDocumentService? _documents;
    private readonly Func<string, byte[]?> _readFile = ReadOrNull;
    private string? _lastRoot;
    private bool _wasMerging;
    // Off during construction: nobody listens yet, and the first status after it must still count.
    private bool _watching;

    public ConflictsViewModel() { } // design-time

    /// <param name="readFile">Reads a file by full path (tests pass a fake; default: from disk).</param>
    public ConflictsViewModel(IGitService git, IGitSyncService? sync, IDocumentService? documents, Func<string, byte[]?>? readFile = null)
    {
        _git = git;
        _sync = sync;
        _documents = documents;
        _readFile = readFile ?? ReadOrNull;
        _git.Changed += (_, _) => OnUi(Apply);
        if (_sync is not null) _sync.StateChanged += (_, _) => OnUi(ApplyBusy);
        LocProxy.Instance.PropertyChanged += (_, _) => Apply();
        Apply();
        _watching = true;
    }

    private static byte[]? ReadOrNull(string path)
    {
        try { return System.IO.File.Exists(path) ? System.IO.File.ReadAllBytes(path) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    public ObservableCollection<ConflictItem> Items { get; } = new();

    /// <summary>A merge or a revert is in progress (git's MERGE_HEAD or REVERT_HEAD is there): it is
    /// finished or aborted here.</summary>
    [ObservableProperty] private bool _isMerging;
    /// <summary>The operation in progress is a revert (the buttons read Finish Revert, Abort Revert).</summary>
    [ObservableProperty] private bool _isReverting;
    [ObservableProperty] private string _finishLabel = "";
    [ObservableProperty] private string _finishTip = "";
    [ObservableProperty] private string _abortLabel = "";
    [ObservableProperty] private string _abortTip = "";
    [ObservableProperty] private bool _hasConflicts;
    /// <summary>A merge is in progress and nothing is left in conflict: Finish is the next step.</summary>
    [ObservableProperty] private bool _allResolved;
    [ObservableProperty] private bool _canFinish;
    [ObservableProperty] private bool _canAbort;
    [ObservableProperty] private bool _isBusy;
    /// <summary>"3 in conflict", or empty.</summary>
    [ObservableProperty] private string _countText = "";
    /// <summary>What to do now: the introduction, "all resolved, finish", or "no merge in progress".</summary>
    [ObservableProperty] private string _guidanceText = "";

    /// <summary>Raised when the conflicts view should show itself: a merge was found in progress
    /// (when the project opened, or when a Sync stopped on conflicts).</summary>
    public event EventHandler? ShowRequested;
    /// <summary>Asks for the view to be shown (the panel's "open in its own view" button).</summary>
    public void RequestShow() => ShowRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Raised with the three versions of a file to show side by side.</summary>
    public event EventHandler<MergeCompareRequest>? CompareRequested;
    /// <summary>Raised with a message when the versions could not be read.</summary>
    public event EventHandler<string>? CompareFailed;

    private void Apply()
    {
        var snap = _git?.Current ?? GitSnapshot.Nothing;
        var ready = snap.State == GitRepoState.Ready && snap.Repository is not null && snap.Root is not null;
        var op = ready ? snap.Status.Operation : GitOperation.None;
        var merging = ConflictResolver.CanFinish(op);
        var reverting = op == GitOperation.Revert;

        Items.Clear();
        if (ready)
            foreach (var change in GitChangeGroups.Split(snap.Status, snap.Repository!.TopLevel, snap.Root!).Conflicts)
                Items.Add(new ConflictItem(ConflictResolver.Describe(change, _readFile,
                    snap.MarkerSizes.TryGetValue(change.Entry.Path, out var size) ? size : Therion.Core.ConflictMarkerScanner.MarkerSize)));

        IsMerging = merging;
        IsReverting = reverting;
        HasConflicts = Items.Count > 0;
        AllResolved = merging && Items.Count == 0;
        CountText = HasConflicts ? string.Format(Tr.Get("Git_ConflictsFmt"), Items.Count) : "";
        // Conflicts with no merge or revert in progress come from bringing back work put aside.
        GuidanceText = HasConflicts ? Tr.Get(reverting ? "Git_Conflicts_IntroRevert" : merging ? "Git_Conflicts_Intro" : "Git_Conflicts_IntroStash")
            : AllResolved ? Tr.Get(reverting ? "Git_Conflicts_AllResolvedRevert" : "Git_Conflicts_AllResolved")
            : Tr.Get("Git_Conflicts_None");
        FinishLabel = Tr.Get(reverting ? "Git_FinishRevert" : "Git_FinishMerge");
        FinishTip = Tr.Get(reverting ? "Git_FinishRevertTip" : "Git_FinishMergeTip");
        AbortLabel = Tr.Get(reverting ? "Git_AbortRevert" : "Git_AbortMerge");
        AbortTip = Tr.Get(reverting ? "Git_AbortRevertTip" : "Git_AbortMergeTip");
        ApplyBusy();

        // Show the view when a merge is first seen for this project: at start-up recovery (the first
        // status of a project opened mid-merge) and when a merge stops on conflicts later.
        if (!_watching) return;
        if (!FilePathsEqual(snap.Root, _lastRoot))
        {
            _lastRoot = snap.Root;
            _wasMerging = false;
        }
        if (snap.State != GitRepoState.Ready) return;
        // Also when files fall into conflict with nothing in progress (work put aside coming back).
        var active = merging || HasConflicts;
        var show = active && !_wasMerging;
        _wasMerging = active;
        if (show) ShowRequested?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyBusy()
    {
        IsBusy = _sync?.IsBusy ?? false;
        CanFinish = _sync is not null && AllResolved && !IsBusy;
        CanAbort = _sync is not null && IsMerging && !IsBusy;
    }

    private static bool FilePathsEqual(string? a, string? b) =>
        Therion.Workspace.Editing.FilePaths.Comparer.Equals(a ?? "", b ?? "");

    // ---- commands --------------------------------------------------------------------

    [RelayCommand]
    private Task KeepMine(ConflictItem? item) =>
        item is null || _sync is null ? Task.CompletedTask : _sync.TakeSideAsync(item.Entry, ConflictSide.Mine);

    [RelayCommand]
    private Task TakeTheirs(ConflictItem? item) =>
        item is null || !item.CanTakeTheirs || _sync is null ? Task.CompletedTask : _sync.TakeSideAsync(item.Entry, ConflictSide.Theirs);

    [RelayCommand]
    private Task MarkResolved(ConflictItem? item) =>
        item is null || !item.CanMarkResolved || _sync is null ? Task.CompletedTask : _sync.MarkResolvedAsync(item.Entry);

    [RelayCommand]
    private Task CombineAdditions(ConflictItem? item) =>
        item is null || !item.CanCombine || _sync is null ? Task.CompletedTask : _sync.CombineAdditionsAsync(item.Entry);

    /// <summary>Raised with a message when one block could not be combined (editor action).</summary>
    public event EventHandler<string>? CombineFailed;

    /// <summary>
    /// Combine both additions for one conflict block of an editor's text: the text that replaces the
    /// block (its markers included), or null after telling the user why not. The three versions are
    /// read from git and decoded as the editor decodes the file.
    /// </summary>
    public async Task<string?> CombineBlockAsync(string fullPath, string text, Therion.Core.ConflictBlock block)
    {
        if (_sync is null) return null;
        var texts = await _sync.ReadConflictVersionsAsync(fullPath).ConfigureAwait(true);
        string? why = texts is null ? Tr.Get("Git_Merge_NotInConflict")
            : texts.Error is { } error ? string.Format(Tr.Get("Git_Panel_ErrorFmt"), error)
            : null;
        if (why is null)
        {
            var r = texts!.Mine is null || texts.Theirs is null
                ? CombineResult.Refused(CombineRefusal.NoAncestor, block.Start.Line + 1)
                : SurveyMerge.CombineBlock(text, block, texts.Ancestor, texts.Mine, texts.Theirs);
            if (r.Succeeded) return r.Text;
            why = GitSyncService.RefusalText(r.Refusal, r.Line);
        }
        CombineFailed?.Invoke(this, why);
        return null;
    }

    [RelayCommand]
    private async Task Open(ConflictItem? item)
    {
        if (item is null || !item.CanEdit || _documents is null) return;
        await _documents.OpenFileAsync(item.FullPath).ConfigureAwait(true);
    }

    [RelayCommand]
    private Task Compare(ConflictItem? item) => item is null || !item.CanCompare ? Task.CompletedTask : CompareFile(item.FullPath);

    /// <summary>Mine, the common ancestor and theirs of a file in conflict (by full path): from a row
    /// or from the Compare action above a conflict block in the editor.</summary>
    [RelayCommand]
    private async Task CompareFile(string? fullPath)
    {
        if (_sync is null || string.IsNullOrEmpty(fullPath)) return;
        var texts = await _sync.ReadConflictVersionsAsync(fullPath).ConfigureAwait(true);
        if (texts is null)
        {
            CompareFailed?.Invoke(this, Tr.Get("Git_Merge_NotInConflict"));
            return;
        }
        if (texts.Error is { } error)
        {
            CompareFailed?.Invoke(this, string.Format(Tr.Get("Git_Panel_ErrorFmt"), error));
            return;
        }
        CompareRequested?.Invoke(this, new MergeCompareRequest(
            string.Format(Tr.Get("Git_Merge_TitleFmt"), Path.GetFileName(fullPath)),
            Tr.Get("Git_Merge_Mine"), texts.Mine,
            Tr.Get("Git_Merge_Ancestor"), texts.Ancestor,
            Tr.Get("Git_Merge_Theirs"), texts.Theirs));
    }

    [RelayCommand]
    private Task Finish() => _sync?.FinishMergeAsync() ?? Task.CompletedTask;

    [RelayCommand]
    private Task Abort() => _sync?.AbortMergeAsync() ?? Task.CompletedTask;

    /// <summary>Whether <paramref name="fullPath"/> is a file in conflict now (the editor offers Compare for it).</summary>
    public bool IsInConflict(string? fullPath) =>
        !string.IsNullOrEmpty(fullPath) && Items.Any(i => Therion.Workspace.Editing.FilePaths.Comparer.Equals(i.FullPath, fullPath));

    private static void OnUi(Action action)
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) action();
        else Avalonia.Threading.Dispatcher.UIThread.Post(action);
    }
}
