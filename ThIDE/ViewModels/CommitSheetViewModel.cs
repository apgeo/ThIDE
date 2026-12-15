// The commit sheet: the changed files (ticked), the message and the check before the commit. The
// message is suggested from the survey content when the ticked files change survey data ("Add survey
// Lower passage (2 shots, 9.4 m), team …"), from the file names otherwise; it follows the ticks until
// the user types in it, and then stays theirs. The check (ThIDE's diagnostics, and a Therion compile
// when the setting asks for one) runs once when the sheet opens; its findings are shown for the
// ticked files, and with errors the Commit button reads "Commit anyway". "Go to" on a finding closes
// the sheet (it is modal, so the file could not be edited behind it) and opens the file at that line;
// a message the user wrote is kept and comes back in the next commit sheet.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using Therion.Core;
using Therion.Vcs;
using Therion.Workspace.Editing;
using ThIDE.Resources;
using ThIDE.Services;

namespace ThIDE.ViewModels;

/// <summary>What the sheet asks of the app: the messages and the check (each optional).</summary>
/// <param name="SurveyMessage">The message from the survey content for the ticked files; null when their survey data does not change.</param>
/// <param name="FileMessage">The message from the ticked files' names.</param>
/// <param name="Check">The check before committing the given files (full paths).</param>
/// <param name="GoTo">Shows a file (full path) at a line (1-based; 0: no line) in the editor.</param>
/// <param name="Draft">The message the user wrote before going to a finding last time, to start with; null when none.</param>
/// <param name="KeepDraft">Keeps the user's message for the next commit sheet (Go to closes this one).</param>
public sealed record CommitSheetAssist(
    Func<IReadOnlyList<CommitCandidate>, CancellationToken, Task<string?>>? SurveyMessage = null,
    Func<IReadOnlyList<CommitCandidate>, string>? FileMessage = null,
    Func<IReadOnlyList<string>, CancellationToken, Task<CommitCheck>>? Check = null,
    Func<string, int, Task>? GoTo = null,
    string? Draft = null,
    Action<string>? KeepDraft = null);

/// <summary>A file on the sheet.</summary>
public sealed partial class CommitSheetFile : ObservableObject
{
    public CommitSheetFile(CommitCandidate file, bool ticked)
    {
        File = file;
        _isTicked = ticked;
    }

    public CommitCandidate File { get; }
    public string Path => File.Entry.Path;
    public string Badge => File.Entry.Badge;
    public bool IsLarge => File.IsLarge;
    public string LargeText => File.IsLarge
        ? string.Format(Tr.Culture, Tr.Get("Git_Commit_LargeFmt"), File.Size!.Value / (1024.0 * 1024.0), CommitSheetViewModel.Megabytes(File.LargeAt))
        : "";

    [ObservableProperty] private bool _isTicked;
}

/// <summary>A finding of the check: where and what.</summary>
public sealed record CommitCheckItem(bool IsError, string Location, string Message, string FullPath, int Line)
{
    public string SeverityText => Tr.Get(IsError ? "Git_Check_Error" : "Git_Check_Warning");

    /// <summary>The finding is in a file (it can be shown there).</summary>
    public bool HasPlace => FullPath.Length > 0;

    /// <summary>What "Go to" says to a screen reader: "Go to north.th:12".</summary>
    public string GoToName => string.Format(Tr.Culture, Tr.Get("Git_Check_GoToFmt"), Location.Length > 0 ? Location : System.IO.Path.GetFileName(FullPath));

    /// <summary>The whole finding as one line (shown, and read by a screen reader).</summary>
    public string Text => $"{SeverityText}  {Location}  {Message}";
}

public sealed partial class CommitSheetViewModel : ObservableObject
{
    /// <summary>Wait after a tick changes before the message is worked out again (several ticks at once: one run).</summary>
    internal static TimeSpan TickDelay { get; set; } = TimeSpan.FromMilliseconds(250);

    private readonly CommitSheet _sheet;
    private readonly CommitSheetAssist _assist;
    private CommitCheck? _check;
    private CancellationTokenSource? _messageCts;
    private Task _messageTask = Task.CompletedTask;
    private Task _checkTask = Task.CompletedTask;
    private bool _settingMessage;
    private bool _started;

    public CommitSheetViewModel(CommitSheet sheet, CommitSheetAssist? assist = null)
    {
        _sheet = sheet;
        _assist = assist ?? new CommitSheetAssist();
        foreach (var f in sheet.Files)
        {
            var row = new CommitSheetFile(f, sheet.IsTicked(f));
            row.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(CommitSheetFile.IsTicked)) OnTicksChanged(); };
            Files.Add(row);
        }
        _message = sheet.SuggestedMessage;
        _messageSource = sheet.IsAmend ? "" : Tr.Get("Git_Commit_FromFiles");
        if (!sheet.IsAmend && !string.IsNullOrWhiteSpace(_assist.Draft))
        {
            // the user's own words from before Go to: they stay, suggestions do not replace them
            _message = _assist.Draft!;
            _messageEdited = true;
            _messageSource = Tr.Get("Git_Commit_FromDraft");
        }
        _hasCheck = _assist.Check is not null && !sheet.IsAmend;
        UpdateCommitLabel();
    }

    public CommitSheet Sheet => _sheet;
    public bool IsAmend => _sheet.IsAmend;
    public string Title => Tr.Get(IsAmend ? "Git_Amend_Title" : "Git_Commit_Title");
    public string Intro => Tr.Get(IsAmend ? "Git_Amend_Intro" : "Git_Commit_Intro");
    public ObservableCollection<CommitSheetFile> Files { get; } = new();

    /// <summary>The findings of the check in the ticked files, errors first.</summary>
    public ObservableCollection<CommitCheckItem> CheckItems { get; } = new();

    [ObservableProperty] private string _message;
    /// <summary>Where the message came from ("Suggested from the survey data"), or empty once the user wrote it.</summary>
    [ObservableProperty] private string _messageSource;
    /// <summary>The user typed in the message: suggestions no longer replace it.</summary>
    [ObservableProperty] private bool _messageEdited;
    [ObservableProperty] private bool _isSuggesting;

    /// <summary>The sheet has a check before the commit (not for an amend).</summary>
    [ObservableProperty] private bool _hasCheck;
    [ObservableProperty] private bool _isChecking;
    [ObservableProperty] private string _checkSummary = "";
    [ObservableProperty] private bool _hasCheckErrors;
    [ObservableProperty] private string _commitLabel = "";

    public bool CanCommit => !string.IsNullOrWhiteSpace(Message);

    /// <summary>A finding can be shown in the editor (its file and line).</summary>
    public bool CanGoTo => _assist.GoTo is not null;

    /// <summary>Raised when the sheet should close without committing (Go to).</summary>
    public event EventHandler? CloseRequested;

    /// <summary>
    /// Closes the sheet without committing, keeps a message the user wrote for the next commit, and
    /// opens the finding's file at its line in the editor.
    /// </summary>
    public Task GoToAsync(CommitCheckItem? item)
    {
        if (item is not { HasPlace: true } || _assist.GoTo is not { } goTo) return Task.CompletedTask;
        if (MessageEdited && !string.IsNullOrWhiteSpace(Message)) _assist.KeepDraft?.Invoke(Message);
        CloseRequested?.Invoke(this, EventArgs.Empty);
        return goTo(item.FullPath, Math.Max(0, item.Line));
    }

    public string LargeWarning
    {
        get
        {
            var large = _sheet.Files.Where(f => f.IsLarge).ToList();
            if (large.Count == 0) return "";
            return string.Format(Tr.Culture, Tr.Get("Git_Commit_LargeWarningFmt"), large.Count, Megabytes(large[0].LargeAt))
                + (_sheet.UsesLfs ? "\n" + Tr.Get("Git_Commit_LargeLfs") : "");
        }
    }

    public bool AllTicked
    {
        get => Files.All(f => f.IsTicked);
        set { foreach (var f in Files) f.IsTicked = value; }
    }

    internal static string Megabytes(long bytes) => (bytes / (1024.0 * 1024.0)).ToString("0.#", Tr.Culture);

    public IReadOnlyList<CommitCandidate> Ticked => Files.Where(f => f.IsTicked).Select(f => f.File).ToList();

    partial void OnMessageChanged(string value)
    {
        OnPropertyChanged(nameof(CanCommit));
        if (_settingMessage) return;
        MessageEdited = true;
        MessageSource = "";
    }

    /// <summary>Starts the message from the survey content and the check (when the sheet opens).</summary>
    public Task StartAsync()
    {
        if (_started) return WhenIdleAsync();
        _started = true;
        if (IsAmend) return Task.CompletedTask;
        _messageTask = SuggestAsync(delay: false);
        _checkTask = CheckAsync();
        return WhenIdleAsync();
    }

    /// <summary>Done when the message and the check that are running have finished.</summary>
    public Task WhenIdleAsync() => Task.WhenAll(_messageTask, _checkTask);

    private void OnTicksChanged()
    {
        OnPropertyChanged(nameof(AllTicked));
        ShowCheck();
        if (_started && !IsAmend) _messageTask = SuggestAsync(delay: true);
    }

    private async Task SuggestAsync(bool delay)
    {
        _messageCts?.Cancel();
        var cts = _messageCts = new CancellationTokenSource();
        var ticked = Ticked;
        try
        {
            if (delay && TickDelay > TimeSpan.Zero) await Task.Delay(TickDelay, cts.Token).ConfigureAwait(true);
            IsSuggesting = true;
            string? survey = null;
            if (_assist.SurveyMessage is { } fromSurvey && ticked.Count > 0)
            {
                try { survey = await fromSurvey(ticked, cts.Token).ConfigureAwait(true); }
                catch (Exception ex) when (ex is not OperationCanceledException) { survey = null; }   // the file names still do
            }
            if (cts.IsCancellationRequested || MessageEdited) return;
            if (survey is not null) SetSuggestion(survey, "Git_Commit_FromSurvey");
            else if (_assist.FileMessage is { } fromFiles && ticked.Count > 0) SetSuggestion(fromFiles(ticked), "Git_Commit_FromFiles");
        }
        catch (OperationCanceledException) { }
        finally
        {
            if (ReferenceEquals(_messageCts, cts)) IsSuggesting = false;
        }
    }

    private void SetSuggestion(string text, string sourceKey)
    {
        _settingMessage = true;
        try { Message = text; }
        finally { _settingMessage = false; }
        MessageSource = Tr.Get(sourceKey);
    }

    private async Task CheckAsync()
    {
        if (_assist.Check is not { } check) return;
        IsChecking = true;
        CheckSummary = Tr.Get("Git_Check_Running");
        try
        {
            var paths = _sheet.Files.Where(f => f.Entry.State != GitFileState.Deleted).Select(f => f.FullPath).ToList();
            _check = await check(paths, CancellationToken.None).ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            _check = new CommitCheck(null, false, [], ex.Message);
        }
        finally
        {
            IsChecking = false;
        }
        ShowCheck();
    }

    /// <summary>The check's findings for the files ticked now.</summary>
    private void ShowCheck()
    {
        if (_check is not { } check) return;
        var ticked = new HashSet<string>(Files.Where(f => f.IsTicked).Select(f => Path.GetFullPath(f.File.FullPath)), FilePaths.Comparer);
        var byPath = Files.ToDictionary(f => Path.GetFullPath(f.File.FullPath), f => f.Path, FilePaths.Comparer);
        CheckItems.Clear();
        int errors = 0, warnings = 0;
        void Add(Diagnostic d, string? prefix = null)
        {
            var full = string.IsNullOrEmpty(d.Span.FilePath) ? "" : Path.GetFullPath(d.Span.FilePath);
            var name = full.Length == 0 ? "" : byPath.GetValueOrDefault(full) ?? Path.GetFileName(full);
            var line = d.Span.Start.Line;
            var location = name.Length == 0 ? "" : line > 0 ? name + ":" + line.ToString(CultureInfo.InvariantCulture) : name;
            bool isError = d.Severity == DiagnosticSeverity.Error;
            if (isError) errors++; else warnings++;
            CheckItems.Add(new CommitCheckItem(isError, location, (prefix ?? "") + d.Message, full, line));
        }
        if (check.Diagnostics is { } diag)
        {
            foreach (var d in diag.Errors.Where(d => ticked.Contains(Path.GetFullPath(d.Span.FilePath)))) Add(d);
            foreach (var d in diag.Warnings.Where(d => ticked.Contains(Path.GetFullPath(d.Span.FilePath)))) Add(d);
        }
        foreach (var d in check.CompileErrors) Add(d, "Therion: ");
        // Files the project uses that this commit would leave out of git: teammates would not get them.
        foreach (var u in check.Uncommitted.Where(u => !ticked.Contains(Path.GetFullPath(u.FullPath))))
        {
            var from = byPath.GetValueOrDefault(Path.GetFullPath(u.From)) ?? Path.GetFileName(u.From);
            warnings++;
            CheckItems.Add(new CommitCheckItem(false, from + ":" + u.Line.ToString(CultureInfo.InvariantCulture),
                string.Format(Tr.Culture, Tr.Get(u.Ignored ? "Git_Check_IgnoredFileFmt" : "Git_Check_NewFileFmt"), u.RepoPath),
                u.From, u.Line));
        }

        var parts = new List<string>();
        if (errors == 0 && warnings == 0) parts.Add(Tr.Get(check.Diagnostics is null && !check.CompileRan ? "Git_Check_NoProject" : "Git_Check_Clean"));
        else parts.Add(string.Format(Tr.Culture, Tr.Get("Git_Check_FoundFmt"), errors, warnings));
        if (check.CompileRan && check.CompileErrors.IsEmpty) parts.Add(Tr.Get("Git_Check_CompileOk"));
        if (check.CompileFailure is { } why) parts.Add(string.Format(Tr.Culture, Tr.Get("Git_Check_CompileFailedFmt"), why));
        if (check.Diagnostics is { ErrorsElsewhere: > 0 } elsewhere)
            parts.Add(string.Format(Tr.Culture, Tr.Get("Git_Check_ElsewhereFmt"), elsewhere.ErrorsElsewhere));
        CheckSummary = string.Join("  ", parts);
        HasCheckErrors = errors > 0;
        UpdateCommitLabel();
    }

    private void UpdateCommitLabel() =>
        CommitLabel = Tr.Get(IsAmend ? "Git_Amend" : HasCheckErrors ? "Git_Check_CommitAnyway" : "Git_Commit_Confirm");

    /// <summary>The answer for Commit (or Commit anyway): the ticked files and the message.</summary>
    public CommitAnswer Answer() => new(Files.Where(f => f.IsTicked).Select(f => f.File.Entry).ToList(), Message ?? "");

    /// <summary>Stops the message being worked out (the sheet closed).</summary>
    public void Close() => _messageCts?.Cancel();
}
