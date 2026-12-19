// One open .th/.th2/.thconfig file as a Dock document (multi-file MDI).
// Carries its own parsed model + Measurements grid, so each document tab is a
// fully independent view of its file and can be floated/docked on its own.

using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Controls;
using Dock.Model.Core;
using Dock.Model.Mvvm.Controls;
using Therion.Core;
using Therion.Processing.Abstractions;
using Therion.Semantics;
using Therion.Syntax;
using Therion.Workspace.Editing;
using ThIDE.Services;

namespace ThIDE.ViewModels.Docking;

public sealed partial class FileDocumentViewModel : Document, IDockContent, IDisposable
{
    private readonly ICommandRegistry? _commands;
    private readonly IAppSettingsService? _settings;
    private bool _disposed;

    /// <summary>Cancels the previous in-flight background parse when a newer reparse starts.</summary>
    private CancellationTokenSource? _parseCts;

    private string _documentText = string.Empty;
    private TherionFile? _ast;
    private SemanticModel? _semantics;
    private ISymbolNavigationService? _navigation;
    private WorkspaceSemanticModel? _workspace;
    private ImmutableArray<Diagnostic> _diagnostics = ImmutableArray<Diagnostic>.Empty;
    // Parse + per-file semantic diagnostics, before the workspace equate reconciliation is layered on.
    private ImmutableArray<Diagnostic> _baseDiagnostics = ImmutableArray<Diagnostic>.Empty;

    /// <summary>Raised when something wants the editor to scroll to a span (e.g. diagnostics).</summary>
    public event EventHandler<SourceSpan>? ScrollToSpanRequested;

    /// <summary>Raised when the assistant asks to insert a snippet at the caret (CAP-03); the editor
    /// view applies it through the normal document pipeline (native undo, dirty tracking, re-lint).</summary>
    public event EventHandler<string>? InsertAtCaretRequested;

    /// <summary>Raised when the assistant asks to replace the current selection with a snippet (CAP-03).</summary>
    public event EventHandler<string>? ReplaceSelectionRequested;

    /// <summary>Raised to apply planned edits through the editor, so they land as one undo step. The
    /// view sets <see cref="TextEditsRequest.Handled"/>; with no view attached the text is replaced.</summary>
    public event EventHandler<TextEditsRequest>? ApplyEditsRequested;

    /// <summary>
    /// Applies edits planned against this document's current text. Returns false, changing nothing,
    /// when any edit no longer slices to its expected text.
    /// </summary>
    public bool ApplyEdits(IReadOnlyList<TextEdit> edits)
    {
        EnsureLoaded();
        if (_deferred) return false;   // its file could not be read: there is no text to edit
        var request = new TextEditsRequest(edits);
        ApplyEditsRequested?.Invoke(this, request);
        if (request.Handled) return request.Applied;

        if (TextSplicer.Splice(_documentText, edits) is not { } text) return false;
        DocumentText = text;
        return true;
    }

    public void RequestInsertAtCaret(string text) => InsertAtCaretRequested?.Invoke(this, text);
    public void RequestReplaceSelection(string text) => ReplaceSelectionRequested?.Invoke(this, text);

    /// <summary>Whether the editor currently has a non-empty selection (the view keeps this current
    /// from the editor's SelectionChanged). Read by the pane to decide the Replace outcome.</summary>
    public bool HasSelection { get; private set; }
    public void SetHasSelection(bool value) => HasSelection = value;

    /// <summary>Raised after a re-parse so document-tracking tools can refresh.</summary>
    public event EventHandler? Reparsed;

    /// <summary>
    /// Raised just before a save so the editor view can clean the document in place
    /// (: trim trailing whitespace + final newline) while preserving the caret.
    /// </summary>
    public event EventHandler? SaveCleanupRequested;

    /// <summary>Asks the bound editor view to apply the on-save cleanup (caret-preserving).</summary>
    public void RequestSaveCleanup() => SaveCleanupRequested?.Invoke(this, EventArgs.Empty);

    public string FilePath { get; }

    /// <summary>The encoding and byte-order mark the file was read with, kept for the save. Null for a
    /// document that did not come from a file (saved as UTF-8 unless its text declares otherwise).</summary>
    // The layout serializer must not see it: an Encoding cannot be written as JSON.
    [System.Text.Json.Serialization.JsonIgnore]
    public TextFileFormat? Format { get; set; }

    public MeasurementsViewModel Measurements { get; }

    /// <summary>True only for .th files — the Measurements tab is hidden for any other type (#4).</summary>
    public bool IsThFile =>
        string.Equals(System.IO.Path.GetExtension(FilePath), ".th", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when this file's content is Therion compiler output — gates the "Log" tab. Content-
    /// sniffed rather than extension-keyed, so an unrelated .log gets no tab and a therion.log
    /// saved under another name still gets one.
    /// </summary>
    [ObservableProperty] private bool _isLogFile;

    /// <summary>The parsed therion.log, or null when this isn't one. Rebuilt on every reparse.</summary>
    [ObservableProperty] private LogSummaryViewModel? _logSummary;

    /// <summary>True for .th2 sketch files — gates the "Edit with Mapiah" button.</summary>
    public bool IsTh2File =>
        string.Equals(System.IO.Path.GetExtension(FilePath), ".th2", StringComparison.OrdinalIgnoreCase);

    /// <summary>True for thconfig project files (.thconfig/.thc or a bare "thconfig") — gates the
    /// "set as active thconfig" / "set working directory" tab buttons (task 1).</summary>
    public bool IsThconfigFile
    {
        get
        {
            var ext = System.IO.Path.GetExtension(FilePath);
            return ext.Length == 0
                ? string.Equals(System.IO.Path.GetFileName(FilePath), "thconfig", StringComparison.OrdinalIgnoreCase)
                : ext.Equals(".thconfig", StringComparison.OrdinalIgnoreCase)
                  || ext.Equals(".thc", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <param name="initialParse">A parse of <paramref name="text"/> the workspace already made, with the
    /// options it was made with: the first parse takes it instead of parsing the text again.</param>
    public FileDocumentViewModel(string filePath, string text, MeasurementsViewModel measurements,
        ICommandRegistry? commands = null, IAppSettingsService? settings = null,
        (ParseResult<TherionFile> Parse, ParserOptions Options)? initialParse = null)
        : this(filePath, measurements, commands, settings)
    {
        if (initialParse is { } given) _initialParse = (text, given.Parse, given.Options);
        SetText(text, reparse: true);
    }

    /// <summary>
    /// A tab for <paramref name="filePath"/> that does not read the file yet (a tab restored from the
    /// last session). It counts as open, not modified, with the file on disk as its text: reading
    /// <see cref="DocumentText"/> reads the file, and <see cref="EnsureLoaded"/> — when the tab is
    /// activated or shown — reads and parses it like a normal open.
    /// </summary>
    /// <param name="parseOf">The workspace's parse of a file's text, when it has one of exactly that
    /// text to share; asked when the tab loads.</param>
    public static FileDocumentViewModel Deferred(string filePath, MeasurementsViewModel measurements,
        ICommandRegistry? commands = null, IAppSettingsService? settings = null,
        Func<string, string, (ParseResult<TherionFile> Parse, ParserOptions Options)?>? parseOf = null)
        => new(filePath, measurements, commands, settings) { _deferred = true, _deferredParseOf = parseOf };

    private FileDocumentViewModel(string filePath, MeasurementsViewModel measurements,
        ICommandRegistry? commands, IAppSettingsService? settings)
    {
        FilePath = filePath;
        _commands = commands;
        _settings = settings;
        Measurements = measurements;

        Id = filePath;
        Title = System.IO.Path.GetFileName(filePath);
        CanFloat = true;
        CanClose = true;
        CanPin = true;
        TabBrush = TabBrushForExtension(System.IO.Path.GetExtension(filePath));

        // Re-evaluate the large-file guards when their thresholds change in Preferences (#10).
        if (_settings is not null) { _guardLimits = GuardLimits(); _settings.Changed += OnSettingsChanged; }
    }

    // ----- deferred loading (restored tabs) ------------------------------------
    // A restored tab that was never shown holds no text and no parse. Its text is read from disk the
    // first time something asks for it (search, a save, a compare); the parse waits for EnsureLoaded.

    private volatile bool _deferred;
    private volatile bool _textRead;
    // Why the file of a restored tab could not be read although it is there (held by another program,
    // no permission, its share away); null after a read that worked or found the file gone.
    private volatile string? _readError;
    // The file's length and write time when its text was taken in, to tell at load whether it changed since.
    private (long Length, DateTime WriteUtc)? _textStamp;
    private readonly object _loadGate = new();
    private Func<string, string, (ParseResult<TherionFile> Parse, ParserOptions Options)?>? _deferredParseOf;

    /// <summary>False for a restored tab that has not been activated or shown yet: it has no parse,
    /// and its text is its file on disk.</summary>
    public bool IsLoaded => !_deferred;

    /// <summary>The editor's text, or null while the tab is not loaded — the text is then the file on
    /// disk, for a caller that reads files anyway to read there instead of through this tab.</summary>
    public string? TextIfLoaded => _deferred ? null : _documentText;

    /// <summary>
    /// False while the tab holds no text of its file: a restored tab whose file could not be read (or
    /// is gone). Its <see cref="DocumentText"/> is then empty — not the file's text — and must never be
    /// written over the file. A loaded tab always has its text.
    /// </summary>
    public bool HasText
    {
        get { EnsureText(); return !_deferred || _textRead; }
    }

    /// <summary>Set while a restored tab's file is there but could not be read: the tab stays unloaded,
    /// empty and closed to edits, and reads the file again when it is next shown or on Try again.</summary>
    [ObservableProperty] private string? _readErrorText;

    /// <summary>Reads the file into a deferred tab (text only); a failed read leaves it unread.</summary>
    private void EnsureText()
    {
        if (!_deferred || _textRead) return;
        lock (_loadGate)
        {
            if (!_deferred || _textRead) return;
            var stamp = StampOf(FilePath);   // before the read: a change during it only causes a second read
            try
            {
                var file = SourceFileIo.Read(FilePath);
                Format = SourceFileIo.FormatOf(file);
                _documentText = _savedText = file.Text;
                _textStamp = stamp;
                _textRead = true;
                _readError = null;
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                // Read again next time. A file that is really gone is told apart from one that is there
                // but cannot be read now: only the first may load as an empty tab.
                _readError = IsGone(FilePath) ? null : ex.Message;
            }
        }
    }

    // Gone: the folder is there and the file is not in it. A folder that cannot be seen (a share away)
    // says nothing about the file, so that counts as unreadable.
    private static bool IsGone(string path)
    {
        try
        {
            return !System.IO.File.Exists(path)
                && System.IO.Path.GetDirectoryName(path) is { Length: > 0 } dir && System.IO.Directory.Exists(dir);
        }
        catch (Exception) { return false; }
    }

    private static (long Length, DateTime WriteUtc)? StampOf(string path)
    {
        try
        {
            var info = new System.IO.FileInfo(SourceFileIo.LinkTargetOf(path));
            return info.Exists ? (info.Length, info.LastWriteTimeUtc) : null;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// Loads a restored tab: reads its file and parses it as a normal open does (taking the
    /// workspace's parse when it has the same text). A file gone from disk loads empty, with the
    /// "deleted on disk" banner. A file that is there but cannot be read leaves the tab unloaded, with
    /// a "could not be read" banner, and is read again on the next call. Does nothing once loaded.
    /// </summary>
    public void EnsureLoaded()
    {
        if (!_deferred || _disposed) return;
        bool missing;
        string? readError = null;
        Func<string, string, (ParseResult<TherionFile> Parse, ParserOptions Options)?>? parseOf = null;
        lock (_loadGate)
        {
            if (!_deferred) return;
            // Text taken in while the tab was not shown is kept only while the file is still as it was
            // then: a change no watcher reported (a file outside the project) is read afresh.
            if (_textRead && !Equals(StampOf(FilePath), _textStamp)) _textRead = false;
            EnsureText();
            missing = !_textRead;
            if (missing && _readError is { } error) readError = error;
            else
            {
                if (missing) _documentText = _savedText = string.Empty;
                parseOf = _deferredParseOf;
                _deferredParseOf = null;
                _textRead = true;
                _deferred = false;
            }
        }
        if (readError is not null)
        {
            var banner = string.Format(ThIDE.Resources.Tr.Get("File_ReadFailed"), System.IO.Path.GetFileName(FilePath), readError);
            OnUiThread(() => ReadErrorText = banner);
            return;
        }
        OnUiThread(() => ReadErrorText = null);
        if (!missing && parseOf?.Invoke(FilePath, _documentText) is { } given)
            _initialParse = (_documentText, given.Parse, given.Options);
        OnPropertyChanged(nameof(DocumentText));
        OnPropertyChanged(nameof(IsLoaded));
        Reparse();
        SetWorkspace(_workspace);   // navigation, parent files and cross-file diagnostics were left for now
        if (missing) NotifyExternalChange(DateTime.Now, deleted: true, autoReload: false);
    }

    /// <summary>"Try again" on the could-not-be-read banner.</summary>
    [RelayCommand]
    private void RetryRead() => EnsureLoaded();

    /// <summary>
    /// Loads a restored tab once the UI thread is idle, if <paramref name="stillShown"/> then says it is
    /// still shown: a tab shown only for a moment (the next one of many being closed) is not read and
    /// parsed for nothing. Off the UI thread it loads at once.
    /// </summary>
    internal void LoadWhenIdle(Func<bool> stillShown)
    {
        if (!_deferred) return;
        if (!Dispatcher.UIThread.CheckAccess()) { EnsureLoaded(); return; }
        Dispatcher.UIThread.Post(() => { if (stillShown()) EnsureLoaded(); }, DispatcherPriority.Background);
    }

    private static void OnUiThread(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess()) action();
        else Dispatcher.UIThread.Post(action);
    }

    // Settings are saved for many unrelated reasons (recent files, layout, MRU…); only the
    // large-file limits affect this document's parse, so gate the reparse on those — otherwise
    // every settings save re-parses every open document (quadratic during session restore).
    private (int, int, int, int) _guardLimits;

    private (int, int, int, int) GuardLimits()
    {
        var s = _settings?.Current;
        return s is null ? default : (s.MaxHighlightLines, s.MaxHighlightKB, s.MaxParseLines, s.MaxParseKB);
    }

    private void OnSettingsChanged(object? sender, EventArgs e)
    {
        var limits = GuardLimits();
        if (limits == _guardLimits) return;
        _guardLimits = limits;
        if (Dispatcher.UIThread.CheckAccess()) Reparse();
        else Dispatcher.UIThread.Post(Reparse);
    }

    // ----- large-file guards (#10) -------------------------------------------
    /// <summary>True when syntax highlighting + hover features are suppressed for size.</summary>
    [ObservableProperty] private bool _highlightingSuppressed;
    /// <summary>True when parsing/object-graph is suppressed for size.</summary>
    [ObservableProperty] private bool _parsingSuppressed;
    /// <summary>Banner text describing which highlight limit was exceeded.</summary>
    [ObservableProperty] private string _highlightBannerText = string.Empty;
    /// <summary>Banner text describing which parse limit was exceeded.</summary>
    [ObservableProperty] private string _parseBannerText = string.Empty;

    // Per-session overrides set by the banner's "enable anyway" buttons.
    private bool _forceHighlightThisSession;
    private bool _forceParseThisSession;

    /// <summary>Raised when the user asks to open Preferences at the large-file limits (#10).</summary>
    public event EventHandler? OpenLimitSettingsRequested;

    [RelayCommand] private void ForceHighlight() { _forceHighlightThisSession = true; Reparse(); }
    [RelayCommand] private void ForceParse() { _forceParseThisSession = true; Reparse(); }
    [RelayCommand] private void OpenLimitSettings() => OpenLimitSettingsRequested?.Invoke(this, EventArgs.Empty);

    private int LineCount(string text)
    {
        int n = 1;
        foreach (var c in text) if (c == '\n') n++;
        return n;
    }

    /// <summary>
    /// A soft vertical "fade" tint for this document's tab header, keyed on file type so
    /// .th / .th2 / .thconfig tabs are visually distinguishable (task 2). Null for others.
    /// </summary>
    public IBrush? TabBrush { get; }

    /// <summary>
    /// The file's git state (Unchanged outside a repository). The tab title takes the same colour as
    /// the file's name in the Explorer, and the tab menu offers Compare with last commit.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Therion.Vcs.GitFileState GitState
    {
        get => _gitState;
        set
        {
            if (_gitState == value) return;
            _gitState = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(CanCompareWithLastCommit));
        }
    }
    private Therion.Vcs.GitFileState _gitState;

    /// <summary>The lines added, changed or deleted since the last commit (the editor's change
    /// markers); null outside a repository or for a file the last commit does not have.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public System.Collections.Generic.IReadOnlyList<Therion.Vcs.LineChange>? GitLineChanges
    {
        get => _gitLineChanges;
        set => SetProperty(ref _gitLineChanges, value);
    }
    private System.Collections.Generic.IReadOnlyList<Therion.Vcs.LineChange>? _gitLineChanges;

    /// <summary>Blame is shown beside the text.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsBlameShown
    {
        get => _isBlameShown;
        set => SetProperty(ref _isBlameShown, value);
    }
    private bool _isBlameShown;

    /// <summary>The commit of each line of the text (null: an unsaved edit); null while blame is off
    /// or not read yet.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public System.Collections.Generic.IReadOnlyList<Therion.Vcs.BlameCommit?>? BlameLines
    {
        get => _blameLines;
        set => SetProperty(ref _blameLines, value);
    }
    private System.Collections.Generic.IReadOnlyList<Therion.Vcs.BlameCommit?>? _blameLines;

    /// <summary>How many characters git's conflict markers have in this file (its
    /// <c>conflict-marker-size</c> attribute while it is in conflict; git's default otherwise).</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public int ConflictMarkerSize
    {
        get => _conflictMarkerSize;
        set => SetProperty(ref _conflictMarkerSize, value);
    }
    private int _conflictMarkerSize = Therion.Core.ConflictMarkerScanner.MarkerSize;

    /// <summary>The last commit has a version of this file to compare with.</summary>
    public bool CanCompareWithLastCommit => ThIDE.ViewModels.SourceControlViewModel.HasHeadVersion(_gitState);

    private static IBrush? TabBrushForExtension(string ext) => ext.ToLowerInvariant() switch
    {
        ".thconfig" or ".thc" => FadeBrush(Color.FromRgb(0x2E, 0x7D, 0x32)), // green
        ".th2"                => FadeBrush(Color.FromRgb(0x6A, 0x1B, 0x9A)), // purple
        ".th"                 => FadeBrush(Color.FromRgb(0xE6, 0x51, 0x00)), // orange
        _                     => null,
    };

    // Built as an IMMUTABLE brush: a FileDocumentViewModel is constructed on a thread-pool
    // thread (OpenFileAsync continues off the UI thread), and a mutable AvaloniaObject brush
    // created there crashes the compositor with a cross-thread access when it is later rendered
    // as the tab background. Immutable brushes have no thread affinity, so they are safe.
    private static IBrush FadeBrush(Color c) => new ImmutableLinearGradientBrush(
        new[]
        {
            new ImmutableGradientStop(0, Color.FromArgb(0x70, c.R, c.G, c.B)),
            new ImmutableGradientStop(1, Color.FromArgb(0x10, c.R, c.G, c.B)),
        },
        startPoint: new RelativePoint(0, 0, RelativeUnit.Relative),
        endPoint: new RelativePoint(0, 1, RelativeUnit.Relative));

    private string _savedText = string.Empty;
    private bool _isDirty;

    /// <summary>True when the in-editor text differs from what's persisted on disk (#3).</summary>
    public bool IsDirty
    {
        get => _isDirty;
        private set { if (SetProperty(ref _isDirty, value)) UpdateTitle(); }
    }

    public string DocumentText
    {
        get { EnsureText(); return _documentText; }
        set
        {
            EnsureLoaded();   // an edit to a restored tab makes it a normal, loaded document
            // A tab whose file could not be read takes no edits: its empty buffer is not the file's
            // text, and saving it would replace the file. The editor is given its text back.
            if (_deferred) { OnPropertyChanged(nameof(DocumentText)); return; }
            if (SetProperty(ref _documentText, value))
            {
                IsDirty = !string.Equals(_documentText, _savedText, StringComparison.Ordinal);
                ScheduleReparse();
            }
        }
    }

    private void UpdateTitle()
    {
        // Prefix the dirty marker so it can't be clipped when the tab text hits the
        // header's right edge (#12); the leading dot is always visible. A pinned tab
        // gets a leading pin glyph so it reads as "kept open".
        var name = System.IO.Path.GetFileName(FilePath);
        var prefix = IsPinned ? "📌 " : string.Empty;
        Title = prefix + (_isDirty ? "● " + name : name);
    }

    // ----- tab pinning ----------------------------------------------
    // A pinned document is excluded from the bulk "close others / right / all" actions and is
    // marked with a pin glyph. It can still be closed individually (and unpinned). Pure model
    // state — no Dock auto-hide rail involved (that is Dock's own "pin", which we don't use here).
    [ObservableProperty] private bool _isPinned;
    partial void OnIsPinnedChanged(bool value) => UpdateTitle();

    [RelayCommand] private void TogglePin() => IsPinned = !IsPinned;

    private DispatcherTimer? _reparseTimer;

    /// <summary>Debounced re-parse so each keystroke doesn't re-run the whole pipeline.</summary>
    private void ScheduleReparse()
    {
        if (_reparseTimer is null)
        {
            _reparseTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _reparseTimer.Tick += (_, _) => { _reparseTimer!.Stop(); Reparse(); };
        }
        _reparseTimer.Stop();
        _reparseTimer.Start();
    }

    public TherionFile? Ast { get => _ast; private set => SetProperty(ref _ast, value); }

    public SemanticModel? Semantics { get => _semantics; private set => SetProperty(ref _semantics, value); }
    public ISymbolNavigationService? Navigation { get => _navigation; private set => SetProperty(ref _navigation, value); }

    public ImmutableArray<Diagnostic> Diagnostics
    {
        get => _diagnostics;
        private set => SetProperty(ref _diagnostics, value);
    }

    /// <summary>The text of the last applied parse, and that parse: the workspace re-check takes it for
    /// this buffer while the text is still the same, instead of parsing it again.</summary>
    public (string Text, ParsedDocument Parsed)? LastParse { get; private set; }

    // A parse handed in at construction, taken by the first Reparse when its text is still the buffer's.
    private (string Text, ParseResult<TherionFile> Parse, ParserOptions Options)? _initialParse;

    private IReadOnlyList<string> _completionTerms = Array.Empty<string>();
    /// <summary>Editor autocomplete vocabulary: Therion keywords + this file's station/survey names.</summary>
    public IReadOnlyList<string> CompletionTerms
    {
        get => _completionTerms;
        private set => SetProperty(ref _completionTerms, value);
    }

    /// <summary>Replaces text without triggering a binding loop on the editor, then re-parses.</summary>
    public void SetText(string text, bool reparse)
    {
        lock (_loadGate)
        {
            _documentText = text;
            _savedText = text;          // SetText reflects the persisted (loaded/saved) content.
            if (_deferred)
            {
                // A restored tab keeps it, still unparsed, until it loads — while the file stays as it
                // is now (the text is what was just written to it).
                _textRead = true;
                _textStamp = StampOf(FilePath);
                _readError = null;
            }
        }
        IsDirty = false;
        OnPropertyChanged(nameof(DocumentText));
        if (reparse) Reparse();
    }

    /// <summary>Drops the unsaved edits: the buffer goes back to the last saved text (Save As leaves the original so).</summary>
    public void RevertToSaved()
    {
        // A restored tab not loaded has no edits to drop; and one whose file could not be read must not
        // take its empty buffer as the file's text.
        if (_deferred) return;
        SetText(_savedText, reparse: false);
    }

    /// <summary>
    /// Records <paramref name="savedText"/> as what is now on disk without touching the buffer — for a
    /// save whose text was edited again while it was being written. The document stays dirty if the
    /// buffer differs.
    /// </summary>
    public void MarkSaved(string savedText)
    {
        _savedText = savedText;
        IsDirty = !string.Equals(_documentText, _savedText, StringComparison.Ordinal);
    }

    /// <summary>
    /// The most recent scroll target that hasn't been consumed by the view yet. Lets a
    /// freshly-opened document (whose editor view isn't attached at request time) replay
    /// the scroll once its view binds.
    /// </summary>
    public SourceSpan? PendingScroll { get; private set; }

    /// <summary>Whether applying <see cref="PendingScroll"/> also focuses the editor (false: reveal only).</summary>
    public bool PendingScrollFocus { get; private set; } = true;

    /// <summary>
    /// The document's shown view (the tab index of Source, Log or Measurements). Kept on the document,
    /// not in the view: the dock re-creates or reuses the view (another document's tab, a language
    /// switch), and a view-local selection returned the document to Source.
    /// </summary>
    [ObservableProperty] private int _viewTabIndex;

    /// <summary>Whether applying <see cref="PendingScroll"/> selects the whole lines it covers instead of
    /// flashing its first line (a place picked in Mapiah).</summary>
    public bool PendingScrollSelectLines { get; private set; }

    public void RequestScrollTo(SourceSpan span, bool focus = true) => RequestScrollTo(span, focus, selectLines: false);

    /// <summary>As <see cref="RequestScrollTo(SourceSpan, bool)"/>; <paramref name="selectLines"/> selects
    /// lines <c>Start.Line</c> to <c>End.Line</c> whole.</summary>
    public void RequestScrollTo(SourceSpan span, bool focus, bool selectLines)
    {
        ViewTabIndex = 0;   // a scroll target is in the source text
        PendingScroll = span;
        PendingScrollFocus = focus;
        PendingScrollSelectLines = selectLines;
        ScrollToSpanRequested?.Invoke(this, span);
    }

    /// <summary>Called by the view once it has applied <see cref="PendingScroll"/>.</summary>
    public void ClearPendingScroll() => PendingScroll = null;

    /// <summary>Latest caret location reported by the editor (drives navigation history).</summary>
    public SourceSpan CurrentCaret { get; private set; }
    public void SetCaret(SourceSpan span) => CurrentCaret = span;

    /// <summary>Saved caret offset, so the view position survives tab switches (#11).</summary>
    public int SavedCaretOffset { get; set; }

    /// <summary>
    /// Attaches (or clears) the cross-file workspace snapshot. When set, navigation
    /// becomes workspace-aware (resolves Therion's <c>@</c> notation across files);
    /// when null it falls back to this file's own symbol model.
    /// </summary>
    public void SetWorkspace(WorkspaceSemanticModel? workspace)
    {
        _workspace = workspace;
        if (_deferred) return;   // applied when the tab loads
        // Navigation and the equate-reference diagnostics both depend on the workspace; refresh both
        // on the UI thread (mutating them raises PropertyChanged the editor binds to).
        if (Dispatcher.UIThread.CheckAccess()) ApplyWorkspace();
        else Dispatcher.UIThread.Post(ApplyWorkspace);
    }

    private void ApplyWorkspace()
    {
        UpdateNavigation();
        UpdateParentFiles();
        Diagnostics = CombineDiagnostics();
    }

    // ----- parent-file navigation (the files that include/reference this one) -----

    /// <summary>
    /// Full paths of the files that pull this one into the active project's object graph via
    /// <c>input</c> / <c>load</c> / <c>source</c>. Usually one — the enclosing <c>.th</c> or the
    /// project's <c>.thconfig</c> — but a file can be included from several places. Empty for a
    /// root file (e.g. the top-level thconfig), which gates the "go to parent" editor button.
    /// </summary>
    public IReadOnlyList<string> ParentFiles { get; private set; } = Array.Empty<string>();

    /// <summary>True when <see cref="ParentFiles"/> has at least one entry (drives the button's visibility).</summary>
    [ObservableProperty] private bool _hasParentFile;

    private void UpdateParentFiles()
    {
        var parents = ComputeParentFiles(_workspace, FilePath);
        ParentFiles = parents;
        HasParentFile = parents.Count > 0;
    }

    /// <summary>
    /// The distinct files whose object-graph edge points at <paramref name="filePath"/> (i.e. that
    /// include it), in a stable order. A self-loop is ignored. Pure, so it is unit-testable.
    /// </summary>
    internal static IReadOnlyList<string> ComputeParentFiles(WorkspaceSemanticModel? workspace, string filePath)
    {
        if (workspace is null || string.IsNullOrEmpty(filePath)) return Array.Empty<string>();
        string self;
        try { self = System.IO.Path.GetFullPath(filePath); } catch { self = filePath; }

        var result = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (from, to, _) in workspace.FileGraphEdges)
        {
            if (!string.Equals(to, self, StringComparison.OrdinalIgnoreCase)) continue;
            if (string.Equals(from, self, StringComparison.OrdinalIgnoreCase)) continue; // ignore self-loop
            if (seen.Add(from)) result.Add(from);
        }
        result.Sort(StringComparer.OrdinalIgnoreCase);
        return result;
    }

    private void UpdateNavigation()
    {
        Navigation = _workspace is { } ws
            ? new WorkspaceSymbolNavigationService(ws, _semantics, FilePath)
            : (_semantics is null ? null : new SymbolNavigationService(_semantics));
    }

    /// <summary>
    /// Base (parse + per-file) diagnostics plus equate-reference validation: cross-file via the
    /// workspace when attached, else the per-file fallback that flags every unresolved reference.
    /// </summary>
    private ImmutableArray<Diagnostic> CombineDiagnostics()
    {
        if (_semantics is not { } model) return _baseDiagnostics;
        var equate = _workspace is { } ws
            ? ws.ValidateEquateReferences(model)
            : model.UnresolvedEquateDiagnostics();
        return equate.IsDefaultOrEmpty ? _baseDiagnostics : _baseDiagnostics.AddRange(equate);
    }

    /// <summary>Interpreted file type for the status bar, e.g. "Therion survey (.th)" (#5).</summary>
    [ObservableProperty] private string _interpretedTypeText = string.Empty;
    /// <summary>True when this file is a Therion source type that gets parsed/syntax-checked (#5).</summary>
    [ObservableProperty] private bool _isParsed;

    // The type InterpretedTypeText describes, so a language switch can describe it again.
    private SourceFileType _fileType;

    /// <summary>
    /// After a UI language switch: the file-type text and the Measurements cells built in code take
    /// the new language without a re-parse.
    /// </summary>
    public void Relocalize()
    {
        if (_disposed) return;
        if (InterpretedTypeText.Length > 0) InterpretedTypeText = DocumentParser.DescribeType(FilePath, _fileType);
        Measurements.Relocalize();
    }

    /// <summary>Re-parses the buffer as it stands, e.g. after the parser options changed.</summary>
    public void RequestReparse()
    {
        if (Dispatcher.UIThread.CheckAccess()) Reparse();
        else Dispatcher.UIThread.Post(Reparse);
    }

    private void Reparse()
    {
        if (_disposed || _deferred) return;   // a restored tab parses when it loads
        // Whichever way this text is handled (parsed, plain text, too big to parse), a parse of an
        // older text still running must not land afterwards.
        _parseCts?.Cancel();
        _parseCts = null;
        var initial = _initialParse;
        _initialParse = null;

        // Only Therion source files are parsed/syntax-checked; .log/.txt/etc. are plain text
        // and must not produce spurious diagnostics (#5).
        var (type, parseable) = DocumentParser.Classify(FilePath, _documentText);
        var typeText = DocumentParser.DescribeType(FilePath, type);
        _fileType = type;

        if (!parseable)
        {
            // Therion compiler output gets its own structured summary tab (the head-scan is cheap;
            // the full parse runs off the UI thread because a log can be very long).
            bool isLog = Therion.Build.TherionLogParser.LooksLikeTherionLog(FilePath, _documentText);

            void ApplyText()
            {
                if (_disposed) return;
                Ast = null;
                Semantics = null;
                UpdateNavigation();
                _baseDiagnostics = ImmutableArray<Diagnostic>.Empty;
                Diagnostics = CombineDiagnostics();
                CompletionTerms = BuildCompletionTerms(null);
                InterpretedTypeText = typeText;
                IsParsed = false;
                HighlightingSuppressed = false;
                ParsingSuppressed = false;
                IsLogFile = isLog;
                if (!isLog) LogSummary = null;
                Reparsed?.Invoke(this, EventArgs.Empty);
            }
            if (Dispatcher.UIThread.CheckAccess()) ApplyText();
            else Dispatcher.UIThread.Post(ApplyText);

            if (isLog) RebuildLogSummary(_documentText);
            return;
        }

        // Large-file guards (#10): evaluate size against the configured limits. The constraint
        // lives here (the editor), never inside the parsing engine, so external callers of the
        // parser are unaffected.
        var s = _settings?.Current;
        int lines = LineCount(_documentText);
        int kb = _documentText.Length / 1024;
        bool overHighlight = s is not null && (lines > s.MaxHighlightLines || kb > s.MaxHighlightKB);
        bool overParse = s is not null && (lines > s.MaxParseLines || kb > s.MaxParseKB);
        bool suppressHighlight = overHighlight && !_forceHighlightThisSession;
        bool suppressParse = overParse && !_forceParseThisSession;

        if (suppressParse)
        {
            var reason = lines > (s?.MaxParseLines ?? int.MaxValue)
                ? $"{lines:N0} lines exceeds the {s!.MaxParseLines:N0}-line parse limit"
                : $"{kb:N0} KB exceeds the {s!.MaxParseKB:N0} KB parse limit";
            var warn = Diagnostic.Create("THP-LARGE-FILE", DiagnosticSeverity.Warning,
                $"'{System.IO.Path.GetFileName(FilePath)}' was not parsed: {reason}. Its identifiers are not in the object graph.",
                new SourceSpan(FilePath, new SourceLocation(1, 1), new SourceLocation(1, 1), 0, 0));
            void ApplyBig()
            {
                if (_disposed) return;
                Ast = null;
                Semantics = null;
                UpdateNavigation();
                _baseDiagnostics = ImmutableArray.Create(warn);
                Diagnostics = CombineDiagnostics();
                CompletionTerms = BuildCompletionTerms(null);
                InterpretedTypeText = typeText;
                IsParsed = false;
                IsLogFile = false;
                LogSummary = null;
                ParsingSuppressed = true;
                ParseBannerText = $"Parsing is disabled — {reason}.";
                HighlightingSuppressed = suppressHighlight;
                HighlightBannerText = suppressHighlight ? HighlightReason(s, lines, kb) : string.Empty;
                Reparsed?.Invoke(this, EventArgs.Empty);
            }
            if (Dispatcher.UIThread.CheckAccess()) ApplyBig();
            else Dispatcher.UIThread.Post(ApplyBig);
            return;
        }

        // run the (potentially expensive) parse + semantic bind on a background thread so
        // typing never blocks the UI. A snapshot of the text is captured; a fresh cancellation
        // token supersedes any in-flight parse so only the latest result is applied.
        var snapshot = _documentText;
        var cts = new CancellationTokenSource();
        _parseCts = cts;
        var token = cts.Token;

        void Apply(ParsedDocument parsed, IReadOnlyList<TextEdit> separatorFixes, IReadOnlyList<string> completionTerms)
        {
            if (_disposed || token.IsCancellationRequested) return;
            LastParse = (snapshot, parsed);
            SetPathSeparatorFixes(separatorFixes);
            Ast = parsed.Ast;
            Semantics = parsed.Semantics;
            UpdateNavigation();
            _baseDiagnostics = parsed.Diagnostics;
            Diagnostics = CombineDiagnostics();
            CompletionTerms = completionTerms;
            if (parsed.Semantics is { } model) SetMeasurementsSource(model);
            InterpretedTypeText = typeText;
            IsParsed = true;
            IsLogFile = false;
            LogSummary = null;
            ParsingSuppressed = false;
            ParseBannerText = string.Empty;
            HighlightingSuppressed = suppressHighlight;
            HighlightBannerText = suppressHighlight ? HighlightReason(s, lines, kb) : string.Empty;
            Reparsed?.Invoke(this, EventArgs.Empty);
        }

        Task.Run(() =>
        {
            using var probe = ThIDE.Services.Performance.PerfProbe.Measure("Editor.Parse");
            var parsed = initial is { } given && ReferenceEquals(given.Text, snapshot)
                ? DocumentParser.FromParse(FilePath, snapshot, given.Parse, given.Options, token)
                : DocumentParser.Parse(FilePath, snapshot, _commands, cancel: token);
            if (token.IsCancellationRequested) return;
            var separatorFixes = FindPathSeparatorFixes(snapshot);
            // A pure function of the model: built here so the UI thread only assigns it.
            var completionTerms = BuildCompletionTerms(parsed.Semantics);
            if (token.IsCancellationRequested) return;
            Dispatcher.UIThread.Post(() => { using (ThIDE.Services.Performance.PerfProbe.Measure("Editor.Apply")) Apply(parsed, separatorFixes, completionTerms); });
        }, token);
    }

    // ----- Measurements grid: built only while its tab is shown --------------

    // The index of the Measurements tab in the document's view (Source, Log, Measurements).
    private const int MeasurementsTabIndex = 2;

    // The latest model the grid should show, and whether the grid still shows an older one.
    private SemanticModel? _measurementsSource;
    private bool _measurementsStale;
    private int _measurementsVersion;

    private void SetMeasurementsSource(SemanticModel model)
    {
        _measurementsSource = model;
        _measurementsStale = true;
        RefreshMeasurementsIfShown();
    }

    partial void OnViewTabIndexChanged(int value) => RefreshMeasurementsIfShown();

    // Rebuilds the grid rows on a pool thread when the tab is shown and its rows are out of date; a
    // hidden tab only stays marked stale until it is shown.
    private void RefreshMeasurementsIfShown()
    {
        if (_disposed || !_measurementsStale || ViewTabIndex != MeasurementsTabIndex) return;
        if (_measurementsSource is not { } model) return;
        _measurementsStale = false;
        int version = ++_measurementsVersion;
        bool fullNames = Measurements.ShowFullStationName;
        Task.Run(() =>
        {
            var rows = MeasurementsViewModel.ComputeRows(model, fullNames);
            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || version != _measurementsVersion) return;
                Measurements.Apply(rows);
            });
        });
    }

    /// <summary>Monotonic guard so a slow log parse can't overwrite a newer one's result.</summary>
    private int _logSummaryVersion;

    /// <summary>Re-parses the therion.log off the UI thread and swaps in the fresh summary.</summary>
    private void RebuildLogSummary(string snapshot)
    {
        int version = ++_logSummaryVersion;
        Task.Run(() =>
        {
            var summary = LogSummaryViewModel.Build(Therion.Build.TherionLogParser.Parse(snapshot));
            Dispatcher.UIThread.Post(() =>
            {
                if (_disposed || version != _logSummaryVersion) return;
                LogSummary = summary;
            });
        });
    }

    private static string HighlightReason(AppSettings? s, int lines, int kb)
    {
        if (s is null) return string.Empty;
        // Large-file mode: the editor drops colours and everything else that walks the whole document.
        return lines > s.MaxHighlightLines
            ? string.Format(ThIDE.Resources.Tr.Culture, ThIDE.Resources.Tr.Get("File_LargeFileModeLines"), lines, s.MaxHighlightLines)
            : string.Format(ThIDE.Resources.Tr.Culture, ThIDE.Resources.Tr.Get("File_LargeFileModeKB"), kb, s.MaxHighlightKB);
    }

    private static IReadOnlyList<string> BuildCompletionTerms(SemanticModel? model)
    {
        var set = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in TokenClassifier.Keywords) set.Add(k);
        if (model is not null)
        {
            // station/survey names (and their shared leaf segments) repeat heavily across
            // every open document — intern them so the per-document completion lists share instances.
            var interner = Therion.Core.StringInterner.Shared;
            foreach (var s in model.Stations.Values)
            {
                var qn = interner.Intern(s.Name.ToString());
                set.Add(qn);
                int dot = qn.LastIndexOf('.');
                if (dot >= 0 && dot + 1 < qn.Length) set.Add(interner.Intern(qn[(dot + 1)..]));
            }
            foreach (var sv in model.Surveys.Values) set.Add(interner.Intern(sv.Name.ToString()));
        }
        return set.ToList();
    }

    // ----- tab context-menu commands (#7) --------------------------------

    [RelayCommand] private void CopyFileName() => SetClipboard(System.IO.Path.GetFileName(FilePath));
    [RelayCommand] private void CopyFullPath() => SetClipboard(FilePath);
    [RelayCommand] private void CopyRelativePath() => SetClipboard(RelativePathToProjectRoot());

    /// <summary>reveal this document's file in the OS file manager.</summary>
    [RelayCommand]
    private void RevealInFileManager()
    {
        try { (ThIDE.AppServices.Provider.GetService(typeof(Therion.Build.IShellOpener)) as Therion.Build.IShellOpener)?.RevealInFileManager(FilePath); }
        catch { /* design-time / no container */ }
    }
    [RelayCommand] private void FloatTab() => Factory?.FloatDockable(this);
    [RelayCommand] private void CloseTab() => Factory?.CloseDockable(this);

    // ----- bulk tab close -------------------------------------------
    // Operate on this tab's sibling documents within the same dock (the central well or a float
    // window), honouring the pin flag. Driven from the document tab context menu.

    /// <summary>Closes every other document in this tab's dock, keeping pinned tabs.</summary>
    [RelayCommand]
    private void CloseOtherTabs()
    {
        foreach (var sibling in SiblingDocuments())
            if (!ReferenceEquals(sibling, this) && !sibling.IsPinned)
                Factory?.CloseDockable(sibling);
    }

    /// <summary>Closes the documents to the right of this tab in its dock, keeping pinned tabs.</summary>
    [RelayCommand]
    private void CloseTabsToRight()
    {
        var siblings = SiblingDocuments();
        int self = siblings.IndexOf(this);
        if (self < 0) return;
        for (int i = self + 1; i < siblings.Count; i++)
            if (!siblings[i].IsPinned) Factory?.CloseDockable(siblings[i]);
    }

    /// <summary>Closes every document in this tab's dock, keeping pinned tabs.</summary>
    [RelayCommand]
    private void CloseAllTabs()
    {
        foreach (var sibling in SiblingDocuments())
            if (!sibling.IsPinned) Factory?.CloseDockable(sibling);
    }

    /// <summary>Snapshot of the document tabs that share this tab's dock (stable for iteration).</summary>
    private System.Collections.Generic.List<FileDocumentViewModel> SiblingDocuments()
    {
        var result = new System.Collections.Generic.List<FileDocumentViewModel>();
        if (Owner is IDock dock && dock.VisibleDockables is { } list)
            foreach (var d in list)
                if (d is FileDocumentViewModel f) result.Add(f);
        return result;
    }

    /// <summary>Path relative to the project's highest parent (the entry .thconfig's folder).</summary>
    private string RelativePathToProjectRoot()
    {
        try
        {
            var entry = ProjectEntryDiscovery.FindEntryPoint(FilePath);
            var root = System.IO.Path.GetDirectoryName(entry);
            return string.IsNullOrEmpty(root)
                ? System.IO.Path.GetFileName(FilePath)
                : System.IO.Path.GetRelativePath(root, FilePath);
        }
        catch { return System.IO.Path.GetFileName(FilePath); }
    }

    private static void SetClipboard(string text) => ClipboardHelper.SetText(text);

    // ----- banners: orphan (#4) + external-change reload (#6) ----------------

    /// <summary>True when this file isn't part of the active project's object graph (#4).</summary>
    [ObservableProperty] private bool _isOrphan;
    /// <summary>Light-blue orphan banner text (names the active thconfig).</summary>
    [ObservableProperty] private string _orphanBannerText = string.Empty;

    /// <summary>Transient light-blue info banner (e.g. "Reloaded from disk (12:04)").</summary>
    [ObservableProperty] private string? _infoBanner;

    /// <summary>Red banner shown when the on-disk file changed while we have unsaved edits (#6).</summary>
    [ObservableProperty] private bool _externalChangePending;
    [ObservableProperty] private string _externalChangeText = string.Empty;
    /// <summary>Second stage of the red banner: confirm discarding unsaved edits.</summary>
    [ObservableProperty] private bool _confirmDiscardPending;
    /// <summary>True when the on-disk file was deleted (reload is not offered).</summary>
    [ObservableProperty] private bool _externalDeleted;

    private DispatcherTimer? _infoBannerTimer;

    // The active thconfig the orphan banner was dismissed for; it shows again once another one is active.
    private string? _orphanDismissedFor;
    private string? _orphanActiveName;

    /// <summary>
    /// Sets the orphan banner from the active workspace membership (#4): "Not part of the active
    /// thconfig (x)", or for a thconfig file "Not the active thconfig (x is)", which the banner's
    /// "Make this the active thconfig" button resolves.
    /// </summary>
    public void SetWorkspaceMembership(bool isMember, string? activeThconfigName)
    {
        void Apply()
        {
            _orphanActiveName = activeThconfigName;
            if (isMember) _orphanDismissedFor = null;
            IsOrphan = !isMember && !string.Equals(_orphanDismissedFor, activeThconfigName ?? string.Empty, StringComparison.Ordinal);
            OrphanBannerText = isMember ? string.Empty
                : activeThconfigName is not { Length: > 0 } name ? ThIDE.Resources.Tr.Get("File_NotInActiveThconfigNoName")
                : string.Format(ThIDE.Resources.Tr.Get(IsThconfigFile ? "File_NotTheActiveThconfig" : "File_NotInActiveThconfig"), name);
        }
        if (Dispatcher.UIThread.CheckAccess()) Apply(); else Dispatcher.UIThread.Post(Apply);
    }

    /// <summary>Hides the orphan banner until a different thconfig becomes active.</summary>
    [RelayCommand]
    private void DismissOrphanBanner()
    {
        _orphanDismissedFor = _orphanActiveName ?? string.Empty;
        IsOrphan = false;
    }

    /// <summary>
    /// Reacts to an on-disk change of this open file (#6): silently reloads a clean file
    /// (when auto-reload is on), otherwise raises the red "changed on disk" banner.
    /// </summary>
    public void NotifyExternalChange(DateTime localTime, bool deleted, bool autoReload)
    {
        // A restored tab not loaded yet has nothing to reload or keep: it reads the file afresh when
        // it loads (or loads empty, with the deleted banner, if the file is gone by then).
        if (_deferred) { ForgetDeferredText(); return; }
        void Apply()
        {
            if (deleted)
            {
                ExternalDeleted = true;
                ExternalChangeText = $"{System.IO.Path.GetFileName(FilePath)} was deleted on disk.";
                ExternalChangePending = true;
                ConfirmDiscardPending = false;
                return;
            }

            if (!IsDirty && autoReload)
            {
                ReloadFromDisk();
                FlashInfo($"Reloaded from disk ({localTime:HH:mm}).");
                return;
            }

            ExternalDeleted = false;
            ExternalChangeText =
                $"{System.IO.Path.GetFileName(FilePath)} was changed on disk ({localTime:HH:mm}).";
            ExternalChangePending = true;
            ConfirmDiscardPending = false;
        }
        if (Dispatcher.UIThread.CheckAccess()) Apply(); else Dispatcher.UIThread.Post(Apply);
    }

    [RelayCommand]
    private void ReloadExternal()
    {
        // Reloading would lose unsaved edits → ask first.
        if (IsDirty) { ConfirmDiscardPending = true; return; }
        ReloadFromDisk();
        ClearExternalBanner();
    }

    [RelayCommand]
    private void ConfirmDiscardReload()
    {
        ReloadFromDisk();
        ClearExternalBanner();
    }

    [RelayCommand]
    private void DismissExternal() => ClearExternalBanner();

    /// <summary>keep the editor's version by writing it to disk (overwrites the external
    /// change, or recreates a deleted file). The document service performs the actual save.</summary>
    [RelayCommand]
    private void OverwriteExternal()
    {
        SaveToDiskRequested?.Invoke(this, EventArgs.Empty);
        ClearExternalBanner();
    }

    /// <summary>Raised when the user chooses "Keep mine (save to disk)" on the external-change banner.</summary>
    public event EventHandler? SaveToDiskRequested;

    /// <summary>show a read-only side-by-side comparison of the on-disk vs editor text.</summary>
    [RelayCommand]
    private void CompareExternal()
    {
        string disk = string.Empty;
        try { if (System.IO.File.Exists(FilePath)) disk = Therion.Syntax.EncodingResolver.ReadAllText(FilePath); } catch { }
        CompareExternalRequested?.Invoke(this, disk);
    }

    /// <summary>Raised with the on-disk text when the user clicks "Compare" (the view opens a diff).</summary>
    public event EventHandler<string>? CompareExternalRequested;

    [RelayCommand]
    private void DismissInfo() => InfoBanner = null;

    private void ClearExternalBanner()
    {
        ExternalChangePending = false;
        ConfirmDiscardPending = false;
        ExternalDeleted = false;
    }

    private void ReloadFromDisk()
    {
        if (_deferred) { ForgetDeferredText(); return; }
        try
        {
            if (!System.IO.File.Exists(FilePath)) return;
            var file = SourceFileIo.Read(FilePath);
            Format = SourceFileIo.FormatOf(file);
            SetText(file.Text, reparse: true);
        }
        catch { /* leave editor content as-is on read failure */ }
    }

    // Drops a deferred tab's copy of its file, so the next read takes the file as it is now.
    private void ForgetDeferredText()
    {
        lock (_loadGate)
        {
            if (!_deferred) return;
            _textRead = false;
            _documentText = _savedText = string.Empty;
            Format = null;
        }
        // The watcher reports from its own thread; the compare window and the editor listen on the UI thread.
        OnUiThread(() => OnPropertyChanged(nameof(DocumentText)));
    }

    private void FlashInfo(string message)
    {
        InfoBanner = message;
        _infoBannerTimer ??= CreateInfoTimer();
        _infoBannerTimer.Stop();
        _infoBannerTimer.Start();
    }

    private DispatcherTimer CreateInfoTimer()
    {
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        t.Tick += (_, _) => { t.Stop(); InfoBanner = null; };
        return t;
    }

    // ----- banner: Windows path separators on a host that doesn't read them -------

    private bool _pathSeparatorBannerDismissed;

    /// <summary>
    /// Shown when include paths written with Windows <c>\</c> separators would name existing files
    /// with <c>/</c> (Therion off Windows cannot open them as written).
    /// </summary>
    [ObservableProperty] private bool _showPathSeparatorBanner;
    [ObservableProperty] private string _pathSeparatorBannerText = string.Empty;

    /// <summary>Raised by the banner's workspace button; the shell plans, previews and applies the fix.</summary>
    public static event EventHandler<FileDocumentViewModel>? FixPathSeparatorsInWorkspaceRequested;

    private IReadOnlyList<TextEdit> FindPathSeparatorFixes(string text)
    {
        try { return Therion.Workspace.Fixes.PathSeparatorFixes.Find(text, FilePath, System.IO.File.Exists); }
        catch { return Array.Empty<TextEdit>(); }
    }

    private void SetPathSeparatorFixes(IReadOnlyList<TextEdit> fixes)
    {
        // A dismissal lasts until the file has nothing left to fix, so new paths typed later show it again.
        if (fixes.Count == 0) _pathSeparatorBannerDismissed = false;
        PathSeparatorBannerText = fixes.Count == 0 ? string.Empty
            : ThIDE.Resources.Tr.Plural("File_PathSeparatorBanner", fixes.Count);
        ShowPathSeparatorBanner = fixes.Count > 0 && !_pathSeparatorBannerDismissed;
    }

    [RelayCommand]
    private void FixPathSeparators()
    {
        // Re-planned against the text as it is now: the banner's list may predate the last keystroke.
        var fixes = FindPathSeparatorFixes(_documentText);
        if (fixes.Count == 0 || !ApplyEdits(fixes)) { SetPathSeparatorFixes(fixes); return; }
        // The edit re-parses the file, which recounts what is left.
        ShowPathSeparatorBanner = false;
        FlashInfo(ThIDE.Resources.Tr.Plural("File_PathSeparatorFixed", fixes.Count));
    }

    [RelayCommand]
    private void FixPathSeparatorsInWorkspace() => FixPathSeparatorsInWorkspaceRequested?.Invoke(this, this);

    [RelayCommand]
    private void DismissPathSeparators()
    {
        _pathSeparatorBannerDismissed = true;
        ShowPathSeparatorBanner = false;
    }

    // ----- tab tooltip: full path + cached last-write-time (B1) ----------------

    private string? _cachedLastWrite;

    /// <summary>Tooltip shown on the tab header: full path + cached last-modified time.</summary>
    public string TabTooltip
    {
        get
        {
            _cachedLastWrite ??= LoadLastWriteDisplay();
            return string.IsNullOrEmpty(_cachedLastWrite)
                ? FilePath
                : FilePath + "\n" + _cachedLastWrite;
        }
    }

    private string LoadLastWriteDisplay()
    {
        try
        {
            if (!System.IO.File.Exists(FilePath)) return string.Empty;
            var t = System.IO.File.GetLastWriteTime(FilePath);
            return "Last modified: " + t.ToString("yyyy-MM-dd HH:mm");
        }
        catch { return string.Empty; }
    }

    /// <summary>Invalidates the cached last-write time (call after external-change events).</summary>
    public void InvalidateTabTooltip()
    {
        _cachedLastWrite = null;
        OnPropertyChanged(nameof(TabTooltip));
    }

    /// <summary>Stops the debounced re-parse timer so a closed document doesn't keep firing.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_settings is not null) _settings.Changed -= OnSettingsChanged;
        _reparseTimer?.Stop();
        _reparseTimer = null;
        _infoBannerTimer?.Stop();
        _infoBannerTimer = null;
        _parseCts?.Cancel();
        _parseCts?.Dispose();
        _parseCts = null;
    }
}

/// <summary>Edits for the editor view to apply (see <see cref="FileDocumentViewModel.ApplyEdits"/>).</summary>
public sealed class TextEditsRequest(IReadOnlyList<TextEdit> edits)
{
    public IReadOnlyList<TextEdit> Edits { get; } = edits;
    /// <summary>A view took the request; <see cref="Applied"/> says how it went.</summary>
    public bool Handled { get; set; }
    public bool Applied { get; set; }
}
