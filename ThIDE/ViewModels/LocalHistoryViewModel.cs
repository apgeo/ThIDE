// The Local History window: one file's versions, newest first, compared with the file as it is now or
// with each other, and put back. And the Deleted or Renamed Files window: the project's files that have
// versions and are gone. Both read ILocalHistoryService; the windows own the dialogs.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Vcs;
using Therion.Workspace.Editing;
using Therion.Workspace.LocalHistory;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels.Docking;

namespace ThIDE.ViewModels;

/// <summary>One version of the file.</summary>
public sealed partial class LocalHistoryRow(LocalHistoryItem item) : ObservableObject
{
    public LocalHistoryItem Item { get; } = item;
    public string TimeText => Item.Entry.Time.LocalDateTime.ToString("G", Tr.Culture);
    public string CauseText => LocalHistoryViewModel.CauseText(Item.Entry);
    public string SizeText => Item.Entry.IsDeletion ? "" : MapViewerViewModel.FormatSize(Item.Entry.Size);
    /// <summary>Says when the file holds this version now.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(AccessibleName))]
    private string _stateText = "";
    public string AccessibleName => string.Join(", ", new[] { TimeText, CauseText, StateText, SizeText }.Where(t => t.Length > 0));
}

public sealed partial class LocalHistoryViewModel : ObservableObject
{
    private readonly ILocalHistoryService _history;
    private readonly IDocumentService? _documents;
    private int _refresh;

    public LocalHistoryViewModel(ILocalHistoryService history, string path, IDocumentService? documents = null)
    {
        _history = history;
        _documents = documents;
        FilePath = path;
        Header = string.Format(Tr.Get("LocalHistory_HeaderFmt"), path);
    }

    public string FilePath { get; }
    public string Header { get; }
    public string Title => string.Format(Tr.Get("LocalHistory_WindowTitleFmt"), Path.GetFileName(FilePath));
    public ObservableCollection<LocalHistoryRow> Rows { get; } = new();

    /// <summary>What happened last, or why the list is empty.</summary>
    [ObservableProperty] private string _status = "";
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CompareWithCurrentCommand), nameof(ComparePairCommand), nameof(RestoreCommand))]
    private bool _busy;

    /// <summary>No versions are being kept for this project: said, with a way to change it.</summary>
    [ObservableProperty] private bool _isOff;

    [RelayCommand]
    private void TurnOn()
    {
        _history.TurnOnForProject();
        IsOff = IsNotKept(_history);
    }

    internal static bool IsNotKept(ILocalHistoryService history) => history.ProjectRoot is { Length: > 0 } && !history.IsOn;

    private IReadOnlyList<LocalHistoryRow> _selected = [];
    /// <summary>The rows chosen in the list: one to compare with the file now or to restore, two to compare with each other.</summary>
    public IReadOnlyList<LocalHistoryRow> Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            CompareWithCurrentCommand.NotifyCanExecuteChanged();
            ComparePairCommand.NotifyCanExecuteChanged();
            RestoreCommand.NotifyCanExecuteChanged();
        }
    }

    /// <summary>A comparison to show in the diff window.</summary>
    public event EventHandler<CompareRequest>? CompareRequested;
    /// <summary>Asks before the unsaved text of the editor is replaced: message, button (set by the window; null answers no).</summary>
    public Func<string, string, Task<bool>>? Confirm { get; set; }

    internal static string CauseText(LocalHistoryEntry e) => Tr.Get((e.Before ? "LocalHistory_Before_" : "LocalHistory_Cause_") + e.Cause);

    /// <summary>Reads the versions again; the rows that stay keep their place and selection.</summary>
    public async Task RefreshAsync()
    {
        var turn = ++_refresh;
        IsOff = IsNotKept(_history);
        IReadOnlyList<LocalHistoryItem> items;
        string? now;
        try
        {
            items = await _history.HistoryOfAsync(FilePath).ConfigureAwait(true);
            now = await Task.Run(() => File.Exists(FilePath) ? SourceFileIo.Digest(File.ReadAllBytes(FilePath)) : null).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (turn == _refresh) Status = string.Format(Tr.Get("LocalHistory_ReadFailedFmt"), IoErrorText.Reason(ex));
            return;
        }
        if (turn != _refresh) return;

        var known = Rows.ToDictionary(r => Key(r.Item));
        var wanted = items.Select(i => known.GetValueOrDefault(Key(i)) ?? new LocalHistoryRow(i)).ToList();
        foreach (var gone in Rows.Except(wanted).ToList()) Rows.Remove(gone);
        for (var i = 0; i < wanted.Count; i++)
        {
            if (i < Rows.Count && Rows[i] == wanted[i]) continue;
            Rows.Remove(wanted[i]);
            Rows.Insert(i, wanted[i]);
        }
        // The newest version with the file's content only: an older equal one is another moment.
        var current = now is null ? null : Rows.FirstOrDefault(r => r.Item.Entry.Hash == now);
        foreach (var r in Rows) r.StateText = r == current ? Tr.Get("LocalHistory_IsCurrent") : "";
        if (Rows.Count == 0) Status = Tr.Get("LocalHistory_Empty");
        else if (Status == Tr.Get("LocalHistory_Empty")) Status = "";
    }

    private static (string, string) Key(LocalHistoryItem i) => (i.Store.Folder, i.Entry.Id);

    // ---- compare ---------------------------------------------------------------------------------

    private bool CanUseOne => !Busy && Selected is [{ Item.Entry.IsDeletion: false }];
    private bool CanComparePair => !Busy && Selected is [{ Item.Entry.IsDeletion: false }, { Item.Entry.IsDeletion: false }];

    [RelayCommand(CanExecute = nameof(CanUseOne))]
    private async Task CompareWithCurrent()
    {
        var row = Selected[0];
        if (await TextOfAsync(row).ConfigureAwait(true) is not { } old) return;
        // A restored tab not loaded yet has no text of its own: the file is read, and says so when it cannot be.
        var text = OpenDocument()?.TextIfLoaded;
        var exists = true;
        if (text is null)
            try
            {
                exists = File.Exists(FilePath);
                if (exists)
                {
                    var bytes = await Task.Run(() => File.ReadAllBytes(FilePath)).ConfigureAwait(true);
                    text = AsText(bytes);
                    if (text is null) return;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Status = string.Format(Tr.Get("LocalHistory_ReadFailedFmt"), IoErrorText.Reason(ex));
                return;
            }
        Show(row, old, Tr.Get(exists ? "LocalHistory_Now" : "LocalHistory_NowGone"), text ?? "", exists ? FilePath : null);
    }

    [RelayCommand(CanExecute = nameof(CanComparePair))]
    private async Task ComparePair()
    {
        // The list is newest first; the older one goes on the left.
        var pair = Selected.OrderByDescending(Rows.IndexOf).ToList();
        if (await TextOfAsync(pair[0]).ConfigureAwait(true) is not { } older) return;
        if (await TextOfAsync(pair[1]).ConfigureAwait(true) is not { } newer) return;
        Show(pair[0], older, Label(pair[1]), newer, null);
    }

    private void Show(LocalHistoryRow left, string leftText, string rightLabel, string rightText, string? workingFile)
    {
        Status = "";
        CompareRequested?.Invoke(this, new CompareRequest(Title, Label(left), leftText, rightLabel, rightText, workingFile));
    }

    private static string Label(LocalHistoryRow r) => r.TimeText + " · " + r.CauseText;

    private async Task<string?> TextOfAsync(LocalHistoryRow row)
    {
        Busy = true;
        try
        {
            if (await Task.Run(row.Item.Read).ConfigureAwait(true) is { } bytes) return AsText(bytes);
            Status = string.Format(Tr.Get("LocalHistory_UnreadableFmt"), Path.GetFileName(FilePath));
            return null;
        }
        finally { Busy = false; }
    }

    private string? AsText(byte[] bytes)
    {
        if (!ConflictResolver.LooksBinary(bytes)) return SourceFileIo.Read(FilePath, bytes).Text;
        Status = Tr.Get("LocalHistory_Binary");
        return null;
    }

    private FileDocumentViewModel? OpenDocument() => _documents?.Documents.FirstOrDefault(d =>
        !string.IsNullOrEmpty(d.FilePath) && Path.IsPathRooted(d.FilePath) && FilePaths.Same(d.FilePath, FilePath));

    // ---- restore ---------------------------------------------------------------------------------

    [RelayCommand(CanExecute = nameof(CanUseOne))]
    private async Task Restore()
    {
        var row = Selected[0];
        if (OpenDocument() is { IsDirty: true }
            && (Confirm is null || !await Confirm(string.Format(Tr.Get("LocalHistory_UnsavedMessageFmt"), Path.GetFileName(FilePath)),
                    Tr.Get("LocalHistory_Restore")).ConfigureAwait(true)))
            return;
        Busy = true;
        try
        {
            var outcome = await _history.RestoreAsync(row.Item).ConfigureAwait(true);
            await RefreshAsync().ConfigureAwait(true);
            Status = outcome.Message;
        }
        finally { Busy = false; }
    }
}

/// <summary>One file that is gone.</summary>
public sealed class MissingFileRow(MissingFile file, string projectRoot)
{
    public MissingFile File { get; } = file;
    public string PathText { get; } = Path.GetRelativePath(projectRoot, file.FullPath);
    /// <summary>When it went, its last version, and the project file with the same content when there is one (a rename or a move).</summary>
    public string DetailText { get; } = string.Join(" · ", new[]
    {
        file.GoneSince is { } gone ? string.Format(Tr.Get("LocalHistory_GoneFmt"), gone.LocalDateTime.ToString("g", Tr.Culture)) : Tr.Get("LocalHistory_GoneUnknown"),
        string.Format(Tr.Get("LocalHistory_LastFmt"), file.Last.Entry.Time.LocalDateTime.ToString("g", Tr.Culture)),
        MapViewerViewModel.FormatSize(file.Last.Entry.Size),
        file.NowAt is { } now ? string.Format(Tr.Get("LocalHistory_NowAtFmt"), Path.GetRelativePath(projectRoot, now)) : "",
    }.Where(t => t.Length > 0));
    public string AccessibleName => PathText + ", " + DetailText;
}

public sealed partial class MissingFilesViewModel(ILocalHistoryService history, IDocumentService? documents = null) : ObservableObject
{
    private int _refresh;

    public ObservableCollection<MissingFileRow> Rows { get; } = new();
    [ObservableProperty] private string _status = "";
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ShowHistoryCommand), nameof(BringBackCommand))]
    private MissingFileRow? _selected;
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(BringBackCommand))]
    private bool _busy;

    /// <summary>No versions are being kept for this project: said, with a way to change it.</summary>
    [ObservableProperty] private bool _isOff;

    [RelayCommand]
    private void TurnOn()
    {
        history.TurnOnForProject();
        IsOff = LocalHistoryViewModel.IsNotKept(history);
    }

    /// <summary>Show all versions of a file.</summary>
    public event EventHandler<string>? HistoryRequested;

    public async Task RefreshAsync()
    {
        var turn = ++_refresh;
        IsOff = LocalHistoryViewModel.IsNotKept(history);
        if (history.ProjectRoot is not { Length: > 0 } root)
        {
            Rows.Clear();
            Status = Tr.Get("LocalHistory_NoProject");
            return;
        }
        IReadOnlyList<MissingFile> files;
        try { files = await history.MissingFilesAsync().ConfigureAwait(true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (turn == _refresh) Status = string.Format(Tr.Get("LocalHistory_ReadFailedFmt"), IoErrorText.Reason(ex));
            return;
        }
        if (turn != _refresh) return;
        var chosen = Selected?.File.FullPath;
        Rows.Clear();
        foreach (var f in files) Rows.Add(new MissingFileRow(f, root));
        Selected = Rows.FirstOrDefault(r => r.File.FullPath == chosen);
        if (Rows.Count == 0 && Status.Length == 0) Status = Tr.Get("LocalHistory_NoneMissing");
        else if (Rows.Count > 0 && Status == Tr.Get("LocalHistory_NoneMissing")) Status = "";
    }

    private bool HasSelection => Selected is not null;
    private bool CanBringBack => Selected is not null && !Busy;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private void ShowHistory() => HistoryRequested?.Invoke(this, Selected!.File.FullPath);

    [RelayCommand(CanExecute = nameof(CanBringBack))]
    private async Task BringBack()
    {
        var file = Selected!.File;
        Busy = true;
        try
        {
            var outcome = await history.RestoreAsync(file.Last).ConfigureAwait(true);
            Status = outcome.Message;
            if (outcome.Status == LocalRestoreStatus.Done) await OpenAsync(file.FullPath).ConfigureAwait(true);
            await RefreshAsync().ConfigureAwait(true);
        }
        finally { Busy = false; }
    }

    private Task OpenAsync(string path) => documents?.OpenFileAsync(path) ?? Task.CompletedTask;
}
