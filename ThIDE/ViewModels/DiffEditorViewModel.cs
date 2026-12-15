// The diff editor: an older text on the left and a newer one on the right, side by side and level with
// each other (or inline), with the changed words marked inside changed lines and next / previous
// change. When the right side is a working file it can be edited there: the edits go into that file's
// own editor document (opened in the background when it is not open), so they are saved, undone and
// marked unsaved the normal way; edits made in the file's editor show here too. The comparison runs
// off the UI thread, a moment after typing stops.

using System;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Therion.Vcs;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels.Docking;

namespace ThIDE.ViewModels;

public sealed partial class DiffEditorViewModel : ObservableObject, IDisposable
{
    private readonly IDocumentService? _documents;
    private readonly TimeSpan _debounce;
    private FileDocumentViewModel? _document;
    private CancellationTokenSource? _pending;
    private int _version;
    private bool _pushing;

    public DiffEditorViewModel(CompareRequest request, IDocumentService? documents = null)
        : this(request, documents, TimeSpan.FromMilliseconds(250)) { }

    internal DiffEditorViewModel(CompareRequest request, IDocumentService? documents, TimeSpan debounce)
    {
        Request = request;
        _documents = documents;
        _debounce = debounce;
        LeftText = request.LeftText ?? "";
        _rightText = request.RightText ?? "";
        IsRightEditable = request.WorkingFile is not null && documents is not null;
        if (IsRightEditable && FindDocument() is { } doc) Bind(doc);
        _model = DiffModel.Build(LeftText, _rightText);
        UpdateSummary();
    }

    public CompareRequest Request { get; }
    public string Title => Request.Title;
    public string LeftLabel => Request.LeftLabel;
    public string RightLabel => Request.RightLabel;
    public string LeftText { get; }

    /// <summary>The right side can be edited (it is the working file).</summary>
    public bool IsRightEditable { get; }

    private string _rightText;
    /// <summary>The right side's text as it is now.</summary>
    public string RightText => _rightText;

    [ObservableProperty] private DiffModel _model;
    /// <summary>One column, removed lines above added ones, instead of two sides.</summary>
    [ObservableProperty] private bool _isInline;
    /// <summary>The change last moved to (−1: none).</summary>
    [ObservableProperty] private int _currentChange = -1;
    /// <summary>"Change 2 of 5", "No differences", "Only the line endings differ".</summary>
    [ObservableProperty] private string _summary = "";
    /// <summary>The working file has unsaved edits.</summary>
    [ObservableProperty] private bool _isDirty;
    [ObservableProperty] private bool _hasChanges;

    /// <summary>Raised when the right text changed outside this view (in the file's editor, or reloaded);
    /// the view puts it into its right editor.</summary>
    public event EventHandler? RightTextReplaced;

    /// <summary>Raised to move both sides to a change (its index in <see cref="DiffModel.Blocks"/>).</summary>
    public event EventHandler<int>? GoToChangeRequested;

    partial void OnModelChanged(DiffModel value) => UpdateSummary();
    partial void OnCurrentChangeChanged(int value) => UpdateSummary();

    private void UpdateSummary()
    {
        var count = Model.Blocks.Count;
        HasChanges = count > 0;
        Summary = count == 0
            ? Tr.Get(Model.Diff.LineEndingsDiffer ? "Diff_OnlyLineEndings" : "Diff_NoChanges")
            : CurrentChange >= 0 && CurrentChange < count
                ? string.Format(Tr.Get("Diff_ChangeOfFmt"), CurrentChange + 1, count)
                : Tr.Plural("Diff_Changes", count);
        if (count > 0 && Model.Diff.LineEndingsDiffer) Summary += "  ·  " + Tr.Get("Diff_LineEndingsDiffer");
    }

    // ---- the right side ----------------------------------------------------------------------

    /// <summary>The user edited the right side: the text goes to the file's document, and the comparison
    /// runs again shortly.</summary>
    public async Task SetRightTextFromEditorAsync(string text)
    {
        if (!IsRightEditable || text == _rightText) return;
        _rightText = text;
        ScheduleRecompute();
        var doc = _document ?? await EnsureDocumentAsync().ConfigureAwait(true);
        if (doc is null || doc.DocumentText == text) return;
        _pushing = true;
        try { doc.DocumentText = text; }
        finally { _pushing = false; }
    }

    /// <summary>The working file's editor document, opened in the background if needed.</summary>
    private async Task<FileDocumentViewModel?> EnsureDocumentAsync()
    {
        if (_document is not null || _documents is null || Request.WorkingFile is not { } path) return _document;
        if (FindDocument() is not { } doc)
        {
            using (_documents.BeginBatchOpen())   // opened without taking the focus from here
                await _documents.OpenFileAsync(path).ConfigureAwait(true);
            doc = FindDocument();
        }
        if (doc is not null && _document is null) Bind(doc, adoptText: false);
        return _document;
    }

    private FileDocumentViewModel? FindDocument() =>
        Request.WorkingFile is { } path
            ? _documents?.Documents.FirstOrDefault(d => Therion.Workspace.Editing.FilePaths.Comparer.Equals(d.FilePath ?? "", path))
            : null;

    private void Bind(FileDocumentViewModel doc, bool adoptText = true)
    {
        _document = doc;
        doc.PropertyChanged += OnDocumentPropertyChanged;
        IsDirty = doc.IsDirty;
        if (adoptText && doc.DocumentText != _rightText)
        {
            _rightText = doc.DocumentText;
            RightTextReplaced?.Invoke(this, EventArgs.Empty);
        }
    }

    private void OnDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not FileDocumentViewModel doc) return;
        if (e.PropertyName == nameof(FileDocumentViewModel.IsDirty)) IsDirty = doc.IsDirty;
        if (e.PropertyName != nameof(FileDocumentViewModel.DocumentText) || _pushing || doc.DocumentText == _rightText) return;
        _rightText = doc.DocumentText;
        RightTextReplaced?.Invoke(this, EventArgs.Empty);
        ScheduleRecompute();
    }

    /// <summary>Saves the working file through its document (as Save in its editor does).</summary>
    [RelayCommand]
    private async Task Save()
    {
        if (!IsRightEditable || _documents is null) return;
        var doc = _document ?? await EnsureDocumentAsync().ConfigureAwait(true);
        if (doc is not null) await _documents.SaveDocumentAsync(doc).ConfigureAwait(true);
    }

    // ---- comparing -------------------------------------------------------------------------------

    private void ScheduleRecompute()
    {
        _pending?.Cancel();
        var cts = _pending = new CancellationTokenSource();
        _ = RecomputeAfterDelayAsync(cts.Token);
    }

    private async Task RecomputeAfterDelayAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(_debounce, ct).ConfigureAwait(true);
            await RecomputeAsync(ct).ConfigureAwait(true);
        }
        catch (OperationCanceledException) { }
    }

    /// <summary>Compares the two sides again now (off the UI thread).</summary>
    public async Task RecomputeAsync(CancellationToken ct = default)
    {
        var version = ++_version;
        var left = LeftText;
        var right = _rightText;
        var model = await Task.Run(() => DiffModel.Build(left, right), ct).ConfigureAwait(true);
        if (version != _version) return;
        if (CurrentChange >= model.Blocks.Count) CurrentChange = model.Blocks.Count - 1;
        Model = model;
    }

    [RelayCommand]
    private void ToggleInline() => IsInline = !IsInline;

    /// <summary>The next change after <paramref name="line"/> (0-based, on the right side; the left in an
    /// inline view's terms is not needed: blocks carry both), wrapping to the first.</summary>
    public int NextChange(int line)
    {
        if (Model.Blocks.Count == 0) return -1;
        var k = Model.NextBlock(line);
        if (k < 0) k = 0;
        CurrentChange = k;
        GoToChangeRequested?.Invoke(this, k);
        return k;
    }

    /// <summary>The previous change before <paramref name="line"/>, wrapping to the last.</summary>
    public int PreviousChange(int line)
    {
        if (Model.Blocks.Count == 0) return -1;
        var k = Model.PreviousBlock(line);
        if (k < 0) k = Model.Blocks.Count - 1;
        CurrentChange = k;
        GoToChangeRequested?.Invoke(this, k);
        return k;
    }

    /// <summary>The line (0-based, right side) the current change starts at, or the caret line.</summary>
    public int CurrentLine { get; set; }

    [RelayCommand] private void Next() => NextChange(CurrentChange >= 0 && CurrentChange < Model.Blocks.Count ? Model.Blocks[CurrentChange].RightStart : CurrentLine - 1);
    [RelayCommand] private void Previous() => PreviousChange(CurrentChange >= 0 && CurrentChange < Model.Blocks.Count ? Model.Blocks[CurrentChange].RightStart : CurrentLine + 1);

    public void Dispose()
    {
        _pending?.Cancel();
        if (_document is not null) _document.PropertyChanged -= OnDocumentPropertyChanged;
        _document = null;
    }
}
