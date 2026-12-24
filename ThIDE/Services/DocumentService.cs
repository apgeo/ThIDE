// Implementation Plan §6 / §7.3 — active-document host, now multi-document (MDI).
//
// Owns the set of open documents (one FileDocumentViewModel per file) and adds
// them to the central DocumentDock via DockFactory. The legacy "Current*" surface
// is preserved as a projection of the Active document so existing consumers
// (BuildViewModel, WorkspaceExplorer, XVI) keep working unchanged.

using System;
using System.Collections.Immutable;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Therion.Processing.Abstractions;
using Therion.Semantics;
using Therion.Syntax;
using Therion.Workspace;
using Therion.Workspace.Editing;
using ThIDE.ViewModels.Docking;

namespace ThIDE.Services;

/// <summary>
/// Options for <see cref="IDocumentService.ActivateThconfigAsync"/> — the single entry point that all
/// "set the current thconfig" UI paths funnel through, so their side effects stay consistent.
/// </summary>
public readonly record struct ThconfigActivation(
    bool SetWorkingDirectory = false,
    bool OpenInEditor = false,
    bool Notify = false);

/// <summary>
/// The open, dirty, in-graph editor buffers to overlay on their disk files for live analysis. A narrow
/// seam so the in-app MCP host's <c>LiveWorkspaceHost</c> (T-03.2) can read unsaved edits without taking a
/// dependency on the whole document service, and so it is trivial to fake in a test.
/// </summary>
public interface IUnsavedBufferProvider
{
    /// <summary>Path/text of every open document that is dirty and part of the active object graph, with
    /// the editor's parse of that text when the workspace can take it as is. Reads the UI-bound document
    /// list, so callers must be on the UI thread.</summary>
    System.Collections.Generic.IReadOnlyList<BufferOverlay> DirtyBuffers();
}

public interface IDocumentService
{
    // ---- Multi-document (MDI) ----
    ObservableCollection<FileDocumentViewModel> Documents { get; }
    FileDocumentViewModel? Active { get; }
    event EventHandler? ActiveDocumentChanged;
    /// <summary>Raised when a document should be shown/activated in the dock host.</summary>
    event EventHandler<FileDocumentViewModel>? OpenInDockRequested;
    /// <summary>Updates the active document (called by the dock host when the tab changes).</summary>
    void SetActive(FileDocumentViewModel? document);
    /// <summary>Opens an unsaved in-memory document (e.g. the startup sample).</summary>
    FileDocumentViewModel OpenTextDocument(string displayPath, string text);
    void CloseDocument(FileDocumentViewModel document);

    // ---- recently-closed tabs (VSCode Ctrl+Shift+T) ----
    /// <summary>True when there is at least one closed tab that can be reopened.</summary>
    bool HasRecentlyClosed { get; }
    /// <summary>Reopens the most-recently-closed file that still exists and isn't already open.
    /// Returns true if a tab was reopened.</summary>
    Task<bool> ReopenLastClosedAsync(CancellationToken ct = default);

    // ---- Legacy "current" surface (projection of Active) ----
    string? CurrentPath { get; }
    string CurrentText { get; }
    SemanticModel? CurrentSemantics { get; }
    TherionFile? CurrentAst { get; }
    WorkspaceSemanticModel? Workspace { get; }
    ImmutableArray<Therion.Core.Diagnostic> CurrentDiagnostics { get; }
    ISymbolNavigationService? CurrentNavigation { get; }
    event EventHandler? DocumentChanged;

    Task OpenFileAsync(string absolutePath, CancellationToken ct = default);
    /// <summary>
    /// Opens a tab for a file without reading or parsing it yet (session restore): the tab loads when
    /// it is first activated or shown, or reads the file from disk when something asks for its text.
    /// Otherwise it is an ordinary open — in a batch it is the one activated when the batch ends,
    /// should it be the last opened.
    /// </summary>
    Task OpenFileDeferredAsync(string absolutePath, CancellationToken ct = default) => OpenFileAsync(absolutePath, ct);
    /// <summary>opens a file bypassing the binary/huge-file guard (the "Open anyway" path).</summary>
    Task ForceOpenFileAsync(string absolutePath, CancellationToken ct = default);

    /// <summary>
    /// Enters batch-open mode (session restore): while the returned scope is alive,
    /// <see cref="OpenFileAsync"/> creates tabs but skips the per-file activation — so the
    /// <see cref="ActiveDocumentChanged"/>/<see cref="DocumentChanged"/> fan-out to every tool
    /// panel and the per-file recent-list settings write don't run N times. Disposing the scope
    /// activates the last opened document once and saves the recent list in a single write.
    /// </summary>
    IDisposable BeginBatchOpen();
    /// <summary>True while a <see cref="BeginBatchOpen"/> scope is active. The dock host uses this
    /// to add restored tabs without focusing (and thus materializing an editor for) each one in turn.</summary>
    bool IsBatchOpenActive { get; }
    Task OpenFolderAsync(string folderPath, CancellationToken ct = default);
    /// <summary>
    /// The single entry point for making a thconfig the active project configuration. Optionally sets
    /// its folder as the workspace root and/or opens it in the editor, and (when asked) shows a toast.
    /// The session's Changed event then re-targets the whole UI (dropdown, orphan banners, window
    /// title, workspace-explorer selection, build pipeline). Returns false when the file is missing or
    /// fails to load. All the scattered "set active thconfig" call sites route through this so their
    /// behaviour and UI propagation are identical (only the options differ).
    /// </summary>
    Task<bool> ActivateThconfigAsync(string thconfigPath, ThconfigActivation options = default, CancellationToken ct = default);
    /// <summary>Opens the file a span lives in (if needed) and scrolls/flashes the editor to it.</summary>
    Task NavigateToSpanAsync(Therion.Core.SourceSpan span, CancellationToken ct = default);
    /// <summary>
    /// Shows a span without taking keyboard focus (a place picked in another application): opens the
    /// file if needed, brings its tab forward and scrolls to the span — or, with
    /// <paramref name="selectLines"/>, selects its lines whole.
    /// </summary>
    Task RevealSpanAsync(Therion.Core.SourceSpan span, bool selectLines, CancellationToken ct = default) => NavigateToSpanAsync(span, ct);
    Task WriteCurrentTextAsync(string newText, CancellationToken ct = default);
    /// <summary>
    /// Persists a specific document's current text to disk (auto-save, save before build or close),
    /// recreating the file if it was deleted. Returns false when nothing could be written because the
    /// file's encoding cannot hold the text (a notification says so); a failed write throws.
    /// </summary>
    Task<bool> SaveDocumentAsync(FileDocumentViewModel document, CancellationToken ct = default);
    /// <summary>
    /// Save As: writes <paramref name="document"/>'s text to <paramref name="newPath"/> (in the encoding
    /// it was read with), opens that file in its place and closes the original without saving it, so
    /// the original file keeps what was last saved there. A tab already open on the target shows the
    /// new text. Returns the document now holding the text, or null when nothing was written.
    /// </summary>
    Task<FileDocumentViewModel?> SaveAsAsync(FileDocumentViewModel document, string newPath, CancellationToken ct = default);
    /// <summary>
    /// Reopens a buffer recovered after a crash as a dirty document holding <paramref name="text"/>:
    /// over the file when it can be opened (past the binary/huge-file guard, which the user had already
    /// overridden), otherwise on its own, so the recovered text is never dropped. When the file is already
    /// open with different unsaved edits, those are kept and the recovered text opens beside them.
    /// </summary>
    Task<FileDocumentViewModel> OpenRecoveredAsync(string path, string text, CancellationToken ct = default);
    /// <summary>Raised after a document was written to disk by Save, Save All or auto-save (the argument is its path).</summary>
    event EventHandler<string>? DocumentSaved;
    void Close();

    // ---- navigation history (back/forward across files, VSCode-style) ----
    bool CanGoBack { get; }
    bool CanGoForward { get; }
    Task GoBackAsync(CancellationToken ct = default);
    Task GoForwardAsync(CancellationToken ct = default);
    /// <summary>Raised when the back/forward availability changes.</summary>
    event EventHandler? HistoryChanged;
    /// <summary>
    /// Reports the active editor's caret so the back/forward history tracks cursor jumps
    /// like a normal editor (#1). Term-navigation moves (Ctrl+Shift+F12) pass
    /// <paramref name="isTermNavigation"/>=true and are ignored.
    /// </summary>
    void ReportCaret(Therion.Core.SourceSpan span, bool isTermNavigation, bool fromPointer = false);
    /// <summary>Raised on every caret move so the status bar can show line/col/position (#10).</summary>
    event EventHandler<Therion.Core.SourceSpan>? CaretMoved;

    // ---- workspace reveal (highlight a file/object in the Workspace tree) ----
    /// <summary>Asks the Workspace Explorer to reveal/highlight the node for a target (#8/#9).</summary>
    void RequestRevealInWorkspace(Therion.Core.SourceSpan target);
    event EventHandler<Therion.Core.SourceSpan>? RevealInWorkspaceRequested;

    /// <summary>Asks the Workspace Explorer to switch to file view and select a file (editor "reveal" button, #1).</summary>
    void RequestSelectFileInWorkspace(string filePath);
    event EventHandler<string>? SelectFileInWorkspaceRequested;

    /// <summary>Asks the shell to open Find-in-Files as a "find all references" for an identifier (#4).</summary>
    void RequestFindReferences(string term);
    event EventHandler<string>? FindReferencesRequested;

    /// <summary>Asks the shell to start a rename-symbol flow for the given raw token (#1).</summary>
    void RequestRenameSymbol(string raw, Therion.Processing.Abstractions.ReferenceKind kind);
    event EventHandler<(string Raw, Therion.Processing.Abstractions.ReferenceKind Kind)>? RenameSymbolRequested;

    /// <summary>Asks the shell to list every reference to the symbol named by the raw token (#7).</summary>
    /// <summary>Find All References for <paramref name="raw"/>, written at <paramref name="offset"/> in
    /// <paramref name="filePath"/> when known (a bare station id is then that file's survey's station).</summary>
    void RequestFindAllReferences(string raw, Therion.Processing.Abstractions.ReferenceKind kind, string? filePath = null, int offset = -1);
    event EventHandler<(string Raw, Therion.Processing.Abstractions.ReferenceKind Kind, string? FilePath, int Offset)>? FindAllReferencesRequested;

    /// <summary>Asks the shell to reveal a station/survey (by full dotted name) in the embedded 3D viewer.</summary>
    void RequestShowInModel3D(string fullName);
    /// <summary>Asks the shell to reveal a station, survey or splay in the embedded 3D viewer.</summary>
    void RequestShowInModel3D(Model3DTarget target);
    event EventHandler<Model3DTarget>? ShowInModel3DRequested;
}

/// <summary>
/// What "Show in 3D" points at: a station or survey by its full dotted name, or - with the shot's
/// measurements - a splay shot from station <see cref="Name"/>, which has no name of its own.
/// </summary>
public sealed record Model3DTarget(string Name)
{
    public double? SplayLength { get; init; }
    public double? SplayCompass { get; init; }
    public double? SplayClino { get; init; }

    public bool IsSplay => SplayCompass is not null || SplayClino is not null;

    /// <summary>The splay shot from <paramref name="from"/> with these readings.</summary>
    public static Model3DTarget Splay(string from, double? length, double? compass, double? clino) =>
        new(from) { SplayLength = length, SplayCompass = compass ?? 0, SplayClino = clino ?? 0 };

    /// <summary>
    /// The model's name for a station or survey reference as written in a source file (<c>3</c>,
    /// <c>3@sub.cave</c>): the full dotted name of the station or survey it resolves to, else the
    /// reference itself in dotted form (<c>cave.sub.3</c>), which the viewer matches against the end of
    /// its own names. The model never knows a name in Therion's <c>@</c> notation.
    /// </summary>
    public static string ModelNameFor(string raw, Therion.Processing.Abstractions.ReferenceInfo? info,
        Therion.Semantics.WorkspaceSemanticModel? workspace)
    {
        if (workspace is not null && info is { Declaration.IsEmpty: false })
        {
            var kind = info.Kind == "survey"
                ? Therion.Processing.Abstractions.ReferenceKind.Survey
                : Therion.Processing.Abstractions.ReferenceKind.Station;
            if (Therion.Semantics.SymbolReferences.ResolveDeclaration(workspace, kind, info.Declaration) is { } symbol)
                return symbol.Symbol.Name.ToString();
        }
        return Therion.Semantics.StationRef.Parse((raw ?? string.Empty).Trim()).StationQuery;
    }
}

public sealed class DocumentService : IDocumentService, IUnsavedBufferProvider, ISnippetEditor, IAsyncDisposable
{
    private readonly IProjectEntryPointResolver _resolver;
    private readonly IWorkspaceSession _session;
    private readonly IAppSettingsService? _settings;
    private readonly ICommandRegistry? _commands;
    private readonly INotificationService? _notifications;   // (file-changed-on-disk toast)
    private readonly IScriptHookService? _hooks;             // (on-open / on-save hooks)

    // stack of recently-closed file paths (most-recent last) for Ctrl+Shift+T.
    private readonly System.Collections.Generic.List<string> _recentlyClosed = new();
    private const int MaxRecentlyClosed = 25;

    public ObservableCollection<FileDocumentViewModel> Documents { get; } = new();
    public FileDocumentViewModel? Active { get; private set; }

    // The single shared object graph lives in the workspace session (re-org #1/#4).
    public WorkspaceSemanticModel? Workspace => _session.Model;

    public event EventHandler? ActiveDocumentChanged;
    public event EventHandler? DocumentChanged;
    public event EventHandler<FileDocumentViewModel>? OpenInDockRequested;
    public event EventHandler<Therion.Core.SourceSpan>? RevealInWorkspaceRequested;
    public event EventHandler<string>? FindReferencesRequested;

    public void RequestRevealInWorkspace(Therion.Core.SourceSpan target)
        => RevealInWorkspaceRequested?.Invoke(this, target);

    public event EventHandler<string>? SelectFileInWorkspaceRequested;

    public void RequestSelectFileInWorkspace(string filePath)
    {
        if (!string.IsNullOrWhiteSpace(filePath))
            SelectFileInWorkspaceRequested?.Invoke(this, filePath);
    }

    public void RequestFindReferences(string term)
    {
        if (!string.IsNullOrWhiteSpace(term)) FindReferencesRequested?.Invoke(this, term);
    }

    public event EventHandler<(string Raw, Therion.Processing.Abstractions.ReferenceKind Kind)>? RenameSymbolRequested;

    public void RequestRenameSymbol(string raw, Therion.Processing.Abstractions.ReferenceKind kind)
    {
        if (!string.IsNullOrWhiteSpace(raw))
            RenameSymbolRequested?.Invoke(this, (raw, kind));
    }

    public event EventHandler<(string Raw, Therion.Processing.Abstractions.ReferenceKind Kind, string? FilePath, int Offset)>? FindAllReferencesRequested;

    public void RequestFindAllReferences(string raw, Therion.Processing.Abstractions.ReferenceKind kind, string? filePath = null, int offset = -1)
    {
        if (!string.IsNullOrWhiteSpace(raw))
            FindAllReferencesRequested?.Invoke(this, (raw, kind, filePath, offset));
    }

    public event EventHandler<Model3DTarget>? ShowInModel3DRequested;

    public void RequestShowInModel3D(string fullName) => RequestShowInModel3D(new Model3DTarget(fullName ?? string.Empty));

    public void RequestShowInModel3D(Model3DTarget target)
    {
        if (!string.IsNullOrWhiteSpace(target?.Name))
            ShowInModel3DRequested?.Invoke(this, target);
    }

    // Projection of the active document.
    public string? CurrentPath => Active?.FilePath;
    public string CurrentText => Active?.DocumentText ?? string.Empty;
    public SemanticModel? CurrentSemantics => Active?.Semantics;
    public TherionFile? CurrentAst => Active?.Ast;
    public ImmutableArray<Therion.Core.Diagnostic> CurrentDiagnostics =>
        Active?.Diagnostics ?? ImmutableArray<Therion.Core.Diagnostic>.Empty;
    public ISymbolNavigationService? CurrentNavigation => Active?.Navigation;

    public DocumentService(IProjectEntryPointResolver resolver, IWorkspaceSession session,
        IAppSettingsService? settings = null, ICommandRegistry? commands = null,
        INotificationService? notifications = null, IScriptHookService? hooks = null)
    {
        _resolver = resolver;
        _session = session;
        _settings = settings;
        _commands = commands;
        _notifications = notifications;
        _hooks = hooks;

        // The graph changed (active config switched, or a tracked file changed on disk):
        // re-attach it to every open document and refresh orphan banners (#4).
        _session.Changed += (_, _) => { PropagateWorkspaceToDocuments(); Raise(); };
        // ValidateOnType: a live buffer re-validation updates each doc's cross-file diagnostics/navigation
        // without the heavier full refresh that Changed triggers (no workspace-tree rebuild on every keystroke).
        _session.BuffersRevalidated += (_, _) => PropagateWorkspaceToDocuments();
        // A tracked file changed on disk while open → drive the editor reload banner (#6).
        _session.ExternalFileChanged += (_, e) => OnExternalFileChanged(e);
        // Live leads re-check only while the Leads panel is shown: when it comes on screen with unsaved
        // edits not yet checked, check them now so it does not show the last save's leads.
        PanelPresence.Changed += OnPanelPresenceChanged;
    }

    private void OnPanelPresenceChanged(string key, bool shown)
    {
        if (!shown || key != PanelPresence.Leads) return;
        if (_settings?.Current is not { AutoRecalcLeads: true, ValidateOnType: false }) return;
        if (Documents.Any(d => d.IsDirty) || _session.HasOverlays) ScheduleValidateOnType();
    }

    public Task OpenFileAsync(string absolutePath, CancellationToken ct = default) => OpenFileAsync(absolutePath, force: false, ct);
    public Task ForceOpenFileAsync(string absolutePath, CancellationToken ct = default) => OpenFileAsync(absolutePath, force: true, ct);

    // ---- batch open (session restore) --------------------------------------
    // Restoring N files used to cost N activations: each one re-ran the whole
    // DocumentChanged tool fan-out (live preview, outline, explorer, analytics, …) on the UI
    // thread, and each per-file RecordRecent settings save re-parsed every already-open
    // document via IAppSettingsService.Changed — an O(N²) reopen. In batch mode the loop only
    // creates tabs; activation, the tool refresh, and the recents write happen once at the end.
    private int _batchOpenDepth;
    private FileDocumentViewModel? _batchLastOpened;
    private readonly System.Collections.Generic.List<string> _batchRecents = new();

    public bool IsBatchOpenActive => _batchOpenDepth > 0;

    public IDisposable BeginBatchOpen()
    {
        _batchOpenDepth++;
        return new BatchOpenScope(this);
    }

    private void EndBatchOpen()
    {
        if (_batchOpenDepth == 0 || --_batchOpenDepth > 0) return;

        if (_batchRecents.Count > 0)
        {
            RecordRecentMany(_batchRecents);
            _batchRecents.Clear();
        }

        var last = _batchLastOpened;
        _batchLastOpened = null;
        if (last is null) return;
        // Activate first: the dock's ActiveDockableChanged echo then finds Active already set
        // and no-ops, so the whole batch costs exactly one ActiveDocumentChanged/DocumentChanged.
        if (ReferenceEquals(Active, last)) Raise();   // SetActive would no-op; tools still need one refresh for the batch
        else SetActive(last);
        OpenInDockRequested?.Invoke(this, last);
    }

    private sealed class BatchOpenScope : IDisposable
    {
        private DocumentService? _owner;
        public BatchOpenScope(DocumentService owner) => _owner = owner;
        public void Dispose() { _owner?.EndBatchOpen(); _owner = null; }
    }

    public async Task OpenFileDeferredAsync(string absolutePath, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(absolutePath)) return;
        var full = Path.GetFullPath(absolutePath);
        // Open as usual what is not a plain restore of a file not open yet: it is open already, or the
        // binary/huge-file guard wants a say, or an open of it is under way.
        bool pending;
        lock (_loading) pending = _loading.ContainsKey(full);
        if (!File.Exists(full) || FindOpen(full) is not null || pending || FileGuard.ShouldBlockTextOpen(full) is not null)
        {
            await OpenFileAsync(full, force: false, ct).ConfigureAwait(false);
            return;
        }

        if (IsBatchOpenActive) _batchRecents.Add(full);
        else RecordRecent(full);
        var doc = Wire(FileDocumentViewModel.Deferred(full, new ViewModels.MeasurementsViewModel(), _commands, _settings, WorkspaceParseOf));
        FileDocumentViewModel? existing = null;
        OnUiSync(() => { existing = FindOpen(full); if (existing is null) Documents.Add(doc); });
        if (existing is not null) { doc.Dispose(); ShowOpened(existing); return; }
        await _session.EnsureCoversAsync(full, ct).ConfigureAwait(false);
        doc.SetWorkspace(Workspace);
        UpdateMembership(doc);
        ShowOpened(doc);
        _hooks?.Run(ScriptHookEvent.Open, full);
    }

    private async Task OpenFileAsync(string absolutePath, bool force, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(absolutePath)) return;
        var full = Path.GetFullPath(absolutePath);
        if (!File.Exists(full)) return;

        if (IsBatchOpenActive) _batchRecents.Add(full);
        else RecordRecent(full);
        if (FindOpen(full) is { } already)
        {
            if (IsBatchOpenActive) { _batchLastOpened = already; return; }
            OpenInDockRequested?.Invoke(this, already);
            SetActive(already);
            return;
        }

        // don't load a binary blob or a huge file into the text editor (it would hang /
        // show garbage). Offer "Open anyway" via a notification instead of silently doing it.
        if (!force && FileGuard.ShouldBlockTextOpen(full) is { } reason)
        {
            _notifications?.Warning(ThIDE.Resources.Tr.Get("Notif_NotTextTitle"),
                $"{Path.GetFileName(full)}: {reason}", ThIDE.Resources.Tr.Get("Notif_OpenAnyway"), () => _ = ForceOpenFileAsync(full));
            return;
        }

        // A second open of a path that is still being read waits for the first one and shows its
        // document, instead of reading the file again and adding a duplicate (double-click, MCP, startup).
        var loading = new TaskCompletionSource<FileDocumentViewModel?>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<FileDocumentViewModel?>? pending;
        lock (_loading)
        {
            if (!_loading.TryGetValue(full, out pending)) _loading[full] = loading.Task;
        }
        if (pending is not null)
        {
            if (await pending.ConfigureAwait(false) is { } loaded) ShowOpened(loaded);
            return;
        }

        FileDocumentViewModel? doc = null;
        try
        {
            // Decoded the way Therion reads it (an `encoding` line, a BOM, else UTF-8), and saved back the same way.
            var file = await Task.Run(() => SourceFileIo.Read(full), ct).ConfigureAwait(false);
            // The workspace usually parsed this very text already (session restore, a file of the
            // project): the document takes that parse rather than making its own.
            var created = CreateDocument(full, file.Text, WorkspaceParseOf(full, file.Text));
            created.Format = SourceFileIo.FormatOf(file);
            // Re-check on the UI thread: an open that began before this one registered may have added it.
            FileDocumentViewModel? existing = null;
            OnUiSync(() => { existing = FindOpen(full); if (existing is null) Documents.Add(created); });
            if (existing is not null)
            {
                created.Dispose();
                doc = existing;
                ShowOpened(existing);
                return;
            }
            doc = created;

            // Establish a workspace for a directly-opened file when none exists yet, then
            // light up cross-file navigation and the orphan banner (#1/#4).
            await _session.EnsureCoversAsync(full, ct).ConfigureAwait(false);
            doc.SetWorkspace(Workspace);
            UpdateMembership(doc);

            // Batch mode still creates the tab (the dock adds it unfocused) but defers activation —
            // and with it the per-file tool fan-out — to the end of the batch.
            ShowOpened(doc);
            _hooks?.Run(ScriptHookEvent.Open, full);
        }
        finally
        {
            lock (_loading) _loading.Remove(full);
            loading.SetResult(doc);
        }
    }

    // Paths being read by an open, so an overlapping open of the same file joins it (keyed like FindOpen).
    private readonly System.Collections.Generic.Dictionary<string, Task<FileDocumentViewModel?>> _loading =
        new(FilePaths.Comparer);

    private void ShowOpened(FileDocumentViewModel doc)
    {
        OpenInDockRequested?.Invoke(this, doc);
        if (IsBatchOpenActive) _batchLastOpened = doc;
        else SetActive(doc);
    }

    public async Task<FileDocumentViewModel> OpenRecoveredAsync(string path, string text, CancellationToken ct = default)
    {
        // Already open with unsaved edits made since the restart: those are newer, so they are kept and the
        // recovered text opens beside them as its own unsaved document, for the user to compare and merge.
        if (FindOpen(path) is { IsDirty: true } edited)
        {
            if (edited.DocumentText == text) return edited;
            var side = OpenTextDocument(RecoveredCopyPath(path), string.Empty);
            side.DocumentText = text;
            return side;
        }
        if (File.Exists(path))
        {
            // Any failure (unreadable, permissions, a parse that throws) falls through: the text must not be dropped.
            try { await ForceOpenFileAsync(path, ct).ConfigureAwait(true); }
            catch { /* kept on its own below */ }
        }
        // The file is gone or could not be read: hold the text in a document whose saved state is
        // empty, so it shows as unsaved, is kept by crash recovery and prompts before it closes.
        var doc = FindOpen(path) ?? OpenTextDocument(path, string.Empty);
        doc.DocumentText = text;
        return doc;
    }

    /// <summary>A free "&lt;name&gt;.recovered[.n]&lt;ext&gt;" next to <paramref name="path"/>: not on disk, not open.</summary>
    private string RecoveredCopyPath(string path)
    {
        var dir = Path.GetDirectoryName(path) ?? string.Empty;
        var stem = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int n = 1; ; n++)
        {
            var candidate = Path.Combine(dir, n == 1 ? $"{stem}.recovered{ext}" : $"{stem}.recovered.{n}{ext}");
            if (!File.Exists(candidate) && FindOpen(candidate) is null) return candidate;
        }
    }

    public async Task OpenFolderAsync(string folderPath, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(folderPath) || !Directory.Exists(folderPath)) return;

        // Open Folder explicitly sets the single workspace root and activates the first
        // detected thconfig (#1/#2). Open that active config so the user sees the project.
        await _session.SetRootAsync(folderPath, ct).ConfigureAwait(false);
        if (_session.ActiveThconfig is { } active && File.Exists(active.FullPath))
            await OpenFileAsync(active.FullPath, ct).ConfigureAwait(false);
    }

    public async Task<bool> ActivateThconfigAsync(string thconfigPath, ThconfigActivation options = default, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(thconfigPath)) return false;
        string full;
        try { full = Path.GetFullPath(thconfigPath); } catch { return false; }

        if (options.SetWorkingDirectory)
        {
            var dir = Path.GetDirectoryName(full);
            if (!string.IsNullOrEmpty(dir)) await _session.SetRootAsync(dir, ct).ConfigureAwait(false);
        }

        var ok = await _session.SetActiveThconfigAsync(full, ct).ConfigureAwait(false);
        if (!ok)
        {
            if (options.Notify)
                _notifications?.Warning(ThIDE.Resources.Tr.Get("Notif_ActivateFailTitle"),
                    string.Format(ThIDE.Resources.Tr.Get("Notif_ActivateFailMsg"), Path.GetFileName(full)));
            return false;
        }

        if (options.OpenInEditor) await OpenFileAsync(full, ct).ConfigureAwait(false);

        if (options.Notify)
            _notifications?.Info(
                options.SetWorkingDirectory ? "Working directory set" : "Active thconfig set",
                options.SetWorkingDirectory
                    ? $"Working directory is now {Path.GetDirectoryName(full)}, with {Path.GetFileName(full)} as the active thconfig."
                    : $"{Path.GetFileName(full)} is now the active thconfig.");
        return true;
    }

    private void PropagateWorkspaceToDocuments()
    {
        // Snapshot: this can run off a session-changed callback while documents open/close. Headless,
        // those run inline on pool threads, serialized by HeadlessUiGate, so the snapshot takes it too.
        List<FileDocumentViewModel> docs;
        if (NoUiLoop) lock (HeadlessUiGate) docs = Documents.ToList();
        else docs = Documents.ToList();
        foreach (var d in docs) { d.SetWorkspace(Workspace); UpdateMembership(d); }
    }

    // ---- ValidateOnType: live whole-project re-validation from unsaved buffers -------------------

    private CancellationTokenSource? _validateOnTypeCts;

    /// <summary>Debounced trigger: re-validate the graph against the current unsaved buffers.
    /// Runs when either "validate on type" or "auto-recalc leads" is on — both need the graph rebuilt
    /// from the live buffers; the resulting <c>BuffersRevalidated</c> refreshes diagnostics and leads.</summary>
    private void ScheduleValidateOnType()
    {
        var s = _settings?.Current;
        if (s is null) return;
        // Live leads alone justify a re-check only while the Leads panel is on screen; otherwise the
        // leads catch up on save, or when the panel is next shown (see OnPanelPresenceChanged).
        bool live = s.ValidateOnType || (s.AutoRecalcLeads && PanelPresence.IsShown(PanelPresence.Leads));
        // Off, no buffer is overlaid any more, but one left from when it was on is still dropped: the
        // graph goes back to the files on disk instead of keeping a buffer that was closed, reverted or
        // has been typed on since.
        if (!live && !_session.HasOverlays) return;
        _validateOnTypeCts?.Cancel();
        var cts = _validateOnTypeCts = new CancellationTokenSource();
        _ = RunValidateOnTypeAsync(live, cts.Token);
    }

    private async Task RunValidateOnTypeAsync(bool overlay, CancellationToken ct)
    {
        try { await Task.Delay(600, ct).ConfigureAwait(false); } catch { return; }
        if (ct.IsCancellationRequested) return;

        // Overlay every open, dirty, in-graph document; the session restores the rest from disk. The
        // delay resumed on a pool thread, and the document list is read on the UI thread only.
        System.Collections.Generic.IReadOnlyList<BufferOverlay> buffers = [];
        if (overlay)
        {
            try { OnUiSync(() => buffers = DirtyBuffers()); }
            catch { return; }
        }
        if (ct.IsCancellationRequested) return;
        try { await _session.RevalidateBuffersAsync(buffers, ct).ConfigureAwait(false); }
        catch { /* best-effort live validation */ }
    }

    // ---- ISnippetEditor (assistant code-block actions, CAP-03) --------------
    // The active document raises an event its editor view handles, so the insert/replace runs through
    // the normal document pipeline: native undo, dirty tracking, and the existing re-parse/re-lint.

    public SnippetOutcome InsertAtActiveCaret(string text)
    {
        if (Active is not { } doc) return SnippetOutcome.NoEditor;
        doc.RequestInsertAtCaret(text);
        return SnippetOutcome.Applied;
    }

    public SnippetOutcome ReplaceActiveSelection(string text)
    {
        if (Active is not { } doc) return SnippetOutcome.NoEditor;
        if (!doc.HasSelection) return SnippetOutcome.NoSelection;
        doc.RequestReplaceSelection(text);
        return SnippetOutcome.Applied;
    }

    /// <summary>
    /// The open, dirty, in-graph buffers to overlay — the same set live validation uses. Also read by the
    /// in-app MCP host so an agent sees the editor's unsaved state, not the last save. Enumerates
    /// the UI-bound document list, so it must be called on the UI thread. A buffer carries the editor's own
    /// parse while that parse is of its current text, so the workspace does not parse it a second time.
    /// </summary>
    public System.Collections.Generic.IReadOnlyList<BufferOverlay> DirtyBuffers()
    {
        bool shareParses = DocumentParser.ParsesLikeWorkspace(_commands);
        var buffers = new System.Collections.Generic.List<BufferOverlay>();
        foreach (var d in Documents)
        {
            if (!d.IsDirty || string.IsNullOrEmpty(d.FilePath) || !_session.Covers(d.FilePath)) continue;
            var text = d.DocumentText;
            buffers.Add(shareParses && d.LastParse is { } last && last.Parsed.Parse is { } parse
                        && string.Equals(last.Text, text, StringComparison.Ordinal)
                ? new BufferOverlay(d.FilePath, text, parse, last.Parsed.Options)
                : new BufferOverlay(d.FilePath, text));
        }
        return buffers;
    }

    // The workspace's parse of `path` when it was made from exactly `text`, with the options and
    // commands this document would parse it with; else null (the document parses it itself).
    private (ParseResult<TherionFile>, ParserOptions)? WorkspaceParseOf(string path, string text)
    {
        if (!DocumentParser.ParsesLikeWorkspace(_commands)) return null;
        var (type, parseable) = DocumentParser.Classify(path, text);
        if (!parseable || type == SourceFileType.PlainText) return null;
        var options = ParserOptionsHost.Current;
        return _session.TryGetParse(path, text, options) is { } parse ? (parse, options) : null;
    }

    /// <summary>Flags a document's orphan banner: true when it isn't in the active graph (#4).</summary>
    private void UpdateMembership(FileDocumentViewModel doc)
    {
        bool member = _session.Covers(doc.FilePath);
        var activeName = _session.ActiveThconfig is { } a ? Path.GetFileName(a.FullPath) : null;
        doc.SetWorkspaceMembership(member, activeName);
    }

    /// <summary>A tracked file changed on disk → ask the matching open document to react (#6).</summary>
    private void OnExternalFileChanged(ExternalFileChange change)
    {
        if (FindOpen(change.Path) is not { } doc) return;
        // A restored tab not loaded yet only forgets what it read: no banner, no toast.
        if (!doc.IsLoaded) { doc.NotifyExternalChange(change.TimeUtc.ToLocalTime(), change.Deleted, autoReload: true); return; }
        bool autoReload = _settings?.Current.AutoReloadExternalChanges ?? true;
        doc.NotifyExternalChange(change.TimeUtc.ToLocalTime(), change.Deleted, autoReload);

        // surface the on-disk change as a toast/bell entry. A clean file that is being
        // silently auto-reloaded raises no toast (the editor already flashes its info banner);
        // only conflicts (unsaved edits) and deletions are worth a notification.
        var name = Path.GetFileName(change.Path);
        if (change.Deleted)
            _notifications?.Warning(ThIDE.Resources.Tr.Get("Notif_FileDeletedTitle"), string.Format(ThIDE.Resources.Tr.Get("Notif_FileDeletedMsg"), name));
        else if (doc.IsDirty || !autoReload)
            _notifications?.Info(ThIDE.Resources.Tr.Get("Notif_FileChangedTitle"), string.Format(ThIDE.Resources.Tr.Get("Notif_FileChangedMsg"), name));
    }

    // ---- navigation history -------------------------------------------------
    // Back/forward walk the caret's actual trail, like a normal text editor (#6): every line
    // the cursor comes to rest on — by clicking, arrowing, paging, go-to-definition, or
    // switching files — is a stop. It is NOT limited to highlighted-term/reference jumps.
    // Column-only moves (typing along a line) coalesce, and only programmatic back/forward
    // and Ctrl+Shift+F12 occurrence cycling are kept out of the trail.

    private readonly System.Collections.Generic.List<Therion.Core.SourceSpan> _history = new();
    private int _historyIndex = -1;
    private bool _suppressHistory;
    private Therion.Core.SourceSpan _lastCaret;
    private bool _hasLastCaret;
    private const int MaxHistory = 200;

    public event EventHandler? HistoryChanged;
    public bool CanGoBack => _historyIndex > 0;
    public bool CanGoForward => _historyIndex >= 0 && _historyIndex < _history.Count - 1;

    public Task GoBackAsync(CancellationToken ct = default) =>
        CanGoBack ? NavigateHistoryAsync(_historyIndex - 1, ct) : Task.CompletedTask;

    public Task GoForwardAsync(CancellationToken ct = default) =>
        CanGoForward ? NavigateHistoryAsync(_historyIndex + 1, ct) : Task.CompletedTask;

    private async Task NavigateHistoryAsync(int index, CancellationToken ct)
    {
        _historyIndex = index;
        _suppressHistory = true; // the resulting caret move must not re-enter the trail
        // History stores zero-length caret positions; the navigation/scroll path treats a
        // zero-length span as "no location", so give the target a minimal extent to move to.
        var target = _history[index];
        if (target.IsEmpty) target = target with { Length = 1 };
        try { await NavigateToSpanAsync(target, ct).ConfigureAwait(true); }
        finally { _suppressHistory = false; HistoryChanged?.Invoke(this, EventArgs.Empty); }
    }

    public event EventHandler<Therion.Core.SourceSpan>? CaretMoved;

    public void ReportCaret(Therion.Core.SourceSpan span, bool isTermNavigation, bool fromPointer = false)
    {
        // A caret is a zero-length position, so DO NOT reject on span.IsEmpty (Length == 0) —
        // that guard previously discarded every caret report, leaving the trail permanently
        // empty (the back/forward buttons never lit up). Only a missing file is unusable (#6).
        if (string.IsNullOrEmpty(span.FilePath)) return;

        // The status bar follows every caret move (#7), independent of the history filtering.
        CaretMoved?.Invoke(this, span);

        // Programmatic back/forward navigation and highlighted-term cycling (Ctrl+Shift+F12) keep the
        // reference point current but never add to the trail (#6).
        if (isTermNavigation || _suppressHistory) { _lastCaret = span; _hasLastCaret = true; return; }

        // Record a stop whenever the caret settles on a new line (or another file). The
        // fromPointer flag is retained for the interface but no longer gates recording — the
        // trail captures keyboard navigation too, not just clicks.
        _ = fromPointer;
        if (!_hasLastCaret || !SameLine(_lastCaret, span))
            RecordHistory(span);
        _lastCaret = span;
        _hasLastCaret = true;
    }

    private void RecordHistory(Therion.Core.SourceSpan loc)
    {
        if (string.IsNullOrEmpty(loc.FilePath)) return; // zero-length caret position is fine

        // Moving after going back drops the forward branch (standard editor behaviour).
        if (_historyIndex < _history.Count - 1)
            _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);

        // Coalesce: staying on the line we're already parked at just updates that stop's column.
        if (_historyIndex >= 0 && SameLine(_history[_historyIndex], loc))
        {
            _history[_historyIndex] = loc;
            return;
        }

        _history.Add(loc);
        if (_history.Count > MaxHistory) _history.RemoveAt(0); // cap the trail; oldest stop falls off
        _historyIndex = _history.Count - 1;
        HistoryChanged?.Invoke(this, EventArgs.Empty);
    }

    private static bool SameLine(Therion.Core.SourceSpan a, Therion.Core.SourceSpan b) =>
        FilePaths.Comparer.Equals(a.FilePath, b.FilePath) &&
        a.Start.Line == b.Start.Line;

    public async Task NavigateToSpanAsync(Therion.Core.SourceSpan span, CancellationToken ct = default)
    {
        if (span.IsEmpty || string.IsNullOrEmpty(span.FilePath)) return;

        // History is no longer recorded here — the resulting caret move is captured by
        // ReportCaret, so navigation (go-to-definition, diagnostics, tree) lands in the
        // history as an ordinary cursor jump (#1).
        var target = FindOpen(span.FilePath);
        if (target is null)
        {
            await OpenFileAsync(span.FilePath, ct).ConfigureAwait(true);
            target = FindOpen(span.FilePath);
        }
        else
        {
            OpenInDockRequested?.Invoke(this, target);
            SetActive(target);
        }
        target?.RequestScrollTo(span);
    }

    public async Task RevealSpanAsync(Therion.Core.SourceSpan span, bool selectLines, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(span.FilePath)) return;
        var target = FindOpen(span.FilePath);
        if (target is null)
        {
            await OpenFileAsync(span.FilePath, ct).ConfigureAwait(true);
            target = FindOpen(span.FilePath);
        }
        else
        {
            OpenInDockRequested?.Invoke(this, target);
            SetActive(target);
        }
        target?.RequestScrollTo(span, focus: false, selectLines);
    }

    public FileDocumentViewModel OpenTextDocument(string displayPath, string text)
    {
        if (FindOpen(displayPath) is { } already)
        {
            OpenInDockRequested?.Invoke(this, already);
            SetActive(already);
            return already;
        }
        var doc = CreateDocument(displayPath, text);
        OnUiSync(() => Documents.Add(doc));
        OpenInDockRequested?.Invoke(this, doc);
        SetActive(doc);
        return doc;
    }

    public void CloseDocument(FileDocumentViewModel document)
    {
        OnClosed(document);
        ScheduleValidateOnType();   // drop any buffer overlay for the closed doc (restore it from disk)
    }

    public void Close()
    {
        foreach (var d in Documents.ToList()) OnClosed(d);
        Raise();
    }

    public async Task WriteCurrentTextAsync(string newText, CancellationToken ct = default)
    {
        if (Active is not { } doc) return;
        // trim trailing whitespace + ensure a final newline on save. Idempotent, so a
        // loaded editor that already cleaned itself in place (caret-preserving) makes this a no-op.
        newText = EditorTextCleanup.ApplyOnSave(newText, _settings?.Current);
        if (string.IsNullOrEmpty(doc.FilePath)) { doc.SetText(newText, reparse: true); return; }
        // A file deleted on disk is written again: marking the buffer clean without writing it would
        // let the tab close without a prompt and lose the text.
        await SaveTextAsync(doc, newText, ct).ConfigureAwait(true);
    }

    public event EventHandler<string>? DocumentSaved;

    public async Task<bool> SaveDocumentAsync(FileDocumentViewModel document, CancellationToken ct = default)
    {
        if (document is null || string.IsNullOrEmpty(document.FilePath)) return false;
        // Let a loaded editor clean itself in place first, as Ctrl+S does, so the caret and the undo
        // history survive; the text-level cleanup below is then a no-op.
        document.RequestSaveCleanup();
        var newText = EditorTextCleanup.ApplyOnSave(document.DocumentText, _settings?.Current);
        return await SaveTextAsync(document, newText, ct).ConfigureAwait(true);
    }

    public async Task<FileDocumentViewModel?> SaveAsAsync(FileDocumentViewModel document, string newPath, CancellationToken ct = default)
    {
        if (document is null || string.IsNullOrEmpty(newPath)) return null;
        var full = Path.GetFullPath(newPath);
        if (FilePaths.Comparer.Equals(full, TryFull(document.FilePath)))
            return await SaveDocumentAsync(document, ct).ConfigureAwait(true) ? document : null;

        if (!HasTextToWrite(document)) return null;
        document.RequestSaveCleanup();
        var text = EditorTextCleanup.ApplyOnSave(document.DocumentText, _settings?.Current);
        byte[] bytes;
        TextFileFormat format;
        try { (bytes, format) = SourceFileIo.EncodeForSave(full, text, document.Format); }
        catch (UnrepresentableCharacterException ex)
        {
            _notifications?.Error(ThIDE.Resources.Tr.Get("Notif_SaveEncodingTitle"),
                string.Format(ThIDE.Resources.Tr.Get(ex is UndecodableBytesException ? "Notif_SaveUndecodable" : "Notif_SaveEncoding"),
                    Path.GetFileName(full), ex.Character, ex.EncodingName));
            return null;
        }
        if (!await _session.ConfirmSelfWriteAsync([full]).ConfigureAwait(true)) return null;
        using var cause = FileChanges.Because(FileChangeCause.Save);
        try { await Task.Run(() => _session.WriteOwn(full, () => SourceFileIo.WriteOver(full, bytes)), ct).ConfigureAwait(true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _notifications?.Error(ThIDE.Resources.Tr.Get("Notif_SaveFailedTitle"),
                string.Format(ThIDE.Resources.Tr.Get("Notif_SaveFailedMsg"), Path.GetFileName(full), ex.Message));
            throw;
        }

        // The target's tab (if any) now shows what was written; otherwise the new file opens.
        var target = FindOpen(full);
        if (target is not null)
        {
            target.Format = format;
            target.SetText(text, reparse: true);
            OpenInDockRequested?.Invoke(this, target);
            SetActive(target);
        }
        else
        {
            await ForceOpenFileAsync(full, ct).ConfigureAwait(true);
            target = FindOpen(full);
        }
        DocumentSaved?.Invoke(this, full);

        // The original goes back to its saved state so closing it neither asks nor writes.
        document.RevertToSaved();
        if (document.Factory is not null) document.CloseTabCommand.Execute(null);
        else CloseDocument(document);
        return target;
    }

    /// <summary>
    /// Writes <paramref name="text"/> and makes it the document's saved state. Text typed while the
    /// write was in flight stays in the buffer, which then stays dirty: the write holds only the snapshot.
    /// </summary>
    private async Task<bool> SaveTextAsync(FileDocumentViewModel doc, string text, CancellationToken ct)
    {
        if (!HasTextToWrite(doc)) return false;
        var before = doc.DocumentText;
        if (!await WriteAsync(doc, text, ct).ConfigureAwait(true)) return false;
        if (string.Equals(doc.DocumentText, before, StringComparison.Ordinal)) doc.SetText(text, reparse: true);
        else doc.MarkSaved(text);
        DocumentSaved?.Invoke(this, doc.FilePath);
        return true;
    }

    /// <summary>
    /// False, after telling the user, for a restored tab that holds no text of its file (it could not be
    /// read): its empty buffer must never be written over the file.
    /// </summary>
    private bool HasTextToWrite(FileDocumentViewModel doc)
    {
        if (doc.HasText) return true;
        _notifications?.Error(ThIDE.Resources.Tr.Get("Notif_SaveFailedTitle"),
            string.Format(ThIDE.Resources.Tr.Get("Notif_SaveUnreadable"), Path.GetFileName(doc.FilePath)));
        return false;
    }

    /// <summary>
    /// Writes a document in the encoding it was read with — or the one its `encoding` line now declares
    /// — keeping its byte-order mark. A character that encoding cannot hold stops the save (the document
    /// stays unsaved) instead of being written as '?'. A failed write is reported and rethrown.
    /// </summary>
    private async Task<bool> WriteAsync(FileDocumentViewModel doc, string text, CancellationToken ct)
    {
        // A sketch with unsaved edits in Mapiah is only overwritten when the user agrees.
        if (!await _session.ConfirmSelfWriteAsync([doc.FilePath]).ConfigureAwait(true)) return false;
        byte[] bytes;
        TextFileFormat format;
        try { (bytes, format) = SourceFileIo.EncodeForSave(doc.FilePath, text, doc.Format); }
        catch (UnrepresentableCharacterException ex)
        {
            _notifications?.Error(ThIDE.Resources.Tr.Get("Notif_SaveEncodingTitle"),
                string.Format(ThIDE.Resources.Tr.Get(ex is UndecodableBytesException ? "Notif_SaveUndecodable" : "Notif_SaveEncoding"),
                    Path.GetFileName(doc.FilePath), ex.Character, ex.EncodingName));
            return false;
        }
        // Mark the path so the watcher doesn't treat our own save as an external edit (#6).
        // A symlinked source is saved into the file it points to, so that is the path the watcher sees change.
        var target = SourceFileIo.LinkTargetOf(doc.FilePath);
        using var cause = FileChanges.Because(FileChangeCause.Save);
        void WriteTarget() => _session.WriteOwn(target, () => SourceFileIo.WriteOver(target, bytes));
        Action write = string.Equals(target, doc.FilePath, StringComparison.Ordinal) ? WriteTarget : () => _session.WriteOwn(doc.FilePath, WriteTarget);
        try { await Task.Run(write, ct).ConfigureAwait(true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _notifications?.Error(ThIDE.Resources.Tr.Get("Notif_SaveFailedTitle"),
                string.Format(ThIDE.Resources.Tr.Get("Notif_SaveFailedMsg"), Path.GetFileName(doc.FilePath), ex.Message));
            throw;
        }
        doc.Format = format;
        return true;
    }

    private FileDocumentViewModel CreateDocument(string path, string text,
        (ParseResult<TherionFile> Parse, ParserOptions Options)? initialParse = null)
        => Wire(new FileDocumentViewModel(path, text, new ViewModels.MeasurementsViewModel(), _commands, _settings, initialParse));

    private FileDocumentViewModel Wire(FileDocumentViewModel doc)
    {
        doc.Reparsed += (_, _) => { if (ReferenceEquals(doc, Active)) Raise(); };
        // ValidateOnType: after a per-file re-parse, (debounced) re-validate the whole object graph
        // against every unsaved buffer, so cross-file/project diagnostics track typing, not just saves.
        doc.Reparsed += (_, _) => ScheduleValidateOnType();
        // "Keep mine (save to disk)" — write the editor text to disk (overwrite the
        // external change or recreate a deleted file), suppressing the self-write watcher echo.
        doc.SaveToDiskRequested += async (_, _) => await OverwriteToDiskAsync(doc).ConfigureAwait(true);
        return doc;
    }

    private async Task OverwriteToDiskAsync(FileDocumentViewModel doc)
    {
        try
        {
            var text = EditorTextCleanup.ApplyOnSave(doc.DocumentText, _settings?.Current);
            await SaveTextAsync(doc, text, CancellationToken.None).ConfigureAwait(true);
        }
        catch { /* the failure is already notified; the document stays dirty */ }
    }

    private const int MaxRecentFiles = 64;

    /// <summary>Promotes a just-opened file to the front of the persisted recent list (#8).</summary>
    private void RecordRecent(string fullPath)
    {
        if (_settings is null) return;
        try
        {
            _settings.Update(current =>
            {
                var list = new System.Collections.Generic.List<string>(current.RecentFiles.Count + 1) { fullPath };
                foreach (var p in current.RecentFiles)
                    if (!FilePaths.Comparer.Equals(p, fullPath)) list.Add(p);
                if (list.Count > MaxRecentFiles) list.RemoveRange(MaxRecentFiles, list.Count - MaxRecentFiles);
                return current with { RecentFiles = list };
            });
        }
        catch { /* best-effort */ }
    }

    /// <summary>Promotes a batch of just-opened files with a single settings save (same result as
    /// sequential <see cref="RecordRecent"/> calls: the last-opened file ends up first).</summary>
    private void RecordRecentMany(System.Collections.Generic.IReadOnlyList<string> fullPaths)
    {
        if (_settings is null || fullPaths.Count == 0) return;
        try
        {
            _settings.Update(current =>
            {
                var list = new System.Collections.Generic.List<string>(current.RecentFiles.Count + fullPaths.Count);
                for (int i = fullPaths.Count - 1; i >= 0; i--)
                    if (!list.Contains(fullPaths[i], FilePaths.Comparer)) list.Add(fullPaths[i]);
                foreach (var p in current.RecentFiles)
                    if (!list.Contains(p, FilePaths.Comparer)) list.Add(p);
                if (list.Count > MaxRecentFiles) list.RemoveRange(MaxRecentFiles, list.Count - MaxRecentFiles);
                return current with { RecentFiles = list };
            });
        }
        catch { /* best-effort */ }
    }

    private FileDocumentViewModel? FindOpen(string path) =>
        Documents.FirstOrDefault(d =>
            FilePaths.Comparer.Equals(d.FilePath, path) ||
            FilePaths.Comparer.Equals(Path.GetFullPath(d.FilePath), TryFull(path)));

    private static string TryFull(string p) { try { return Path.GetFullPath(p); } catch { return p; } }

    public void SetActive(FileDocumentViewModel? doc)
    {
        if (ReferenceEquals(Active, doc)) return;
        // A restored tab loads the first time it comes to the front — while tabs are being closed, only
        // the one still in front once they are (see _closingTabs).
        if (!_closingTabs) doc?.EnsureLoaded();
        Active = doc;
        OnUi(() => ActiveDocumentChanged?.Invoke(this, EventArgs.Empty));
        Raise();
        // Single shared workspace (#1): switching tabs no longer changes the active project.
    }

    // OpenFileAsync resumes on a thread-pool thread (ConfigureAwait(false)), so DocumentChanged
    // can fire off the UI thread. Several subscribers mutate UI-bound state directly, which
    // raised "the calling thread cannot access this object". Marshal the notifications onto the
    // UI thread at the source so every subscriber is safe (#6).
    // In the app these marshal to the UI thread. In a headless unit-test process no dispatcher
    // loop is running (Application.Current is null — the app sets it before DI spins up), so
    // Invoke would deadlock the test and Post would silently drop the callback; run inline there.
    private static bool NoUiLoop => Avalonia.Application.Current is null;

    private static void OnUi(Action action)
    {
        if (NoUiLoop || Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) action();
        else Avalonia.Threading.Dispatcher.UIThread.Post(action);
    }

    // The UI-bound Documents collection is an ObservableCollection and must only be MUTATED on the
    // UI thread (OpenFileAsync's continuation can run on a thread-pool thread). Marshal synchronously
    // (Invoke, not Post) so the open/close flow stays correctly ordered. This stops "Collection was
    // modified" enumeration crashes in any consumer iterating Documents (e.g. TodoScanViewModel).
    // Headless there is no UI thread to serialize on, and two opens at once would mutate the collection
    // from two pool threads together (a torn List, a null slot in a later snapshot); this gate stands in.
    private static readonly object HeadlessUiGate = new();

    private static void OnUiSync(Action action)
    {
        if (NoUiLoop) { lock (HeadlessUiGate) action(); }
        else if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) action();
        else Avalonia.Threading.Dispatcher.UIThread.Invoke(action);
    }

    // Closing tabs brings others to the front: the service picks the last tab, the dock the next one —
    // which a Close All or Close Others closes next. Until the UI thread has drained, an activation
    // therefore does not load its tab; the one in front afterwards loads then.
    private bool _closingTabs;

    /// <summary>Whether closing tabs holds back loading the tabs brought to the front meanwhile (the
    /// app does; a test without a UI loop sets it where it drains the dispatcher itself).</summary>
    internal bool HoldLoadsWhileClosing { get; set; } = !NoUiLoop;

    private void HoldLoadsUntilIdle()
    {
        if (_closingTabs || !HoldLoadsWhileClosing || !Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) return;
        _closingTabs = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            _closingTabs = false;
            Active?.EnsureLoaded();   // its parse then refreshes the tools (Reparsed)
        }, Avalonia.Threading.DispatcherPriority.Background);
    }

    private void OnClosed(FileDocumentViewModel doc)
    {
        bool removed = false;
        OnUiSync(() => removed = Documents.Remove(doc));
        if (removed)
        {
            HoldLoadsUntilIdle();
            RecordRecentlyClosed(doc.FilePath);   // enable Ctrl+Shift+T reopen
            doc.Dispose(); // stop its debounced re-parse timer
            if (ReferenceEquals(Active, doc))
                SetActive(Documents.LastOrDefault());
        }
    }

    // ---- recently-closed tabs ---------------------------------------

    /// <summary>Pushes a just-closed file onto the reopen stack (de-duplicated, capped).</summary>
    private void RecordRecentlyClosed(string path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path)) return; // unsaved/in-memory → nothing to reopen
        _recentlyClosed.RemoveAll(p => FilePaths.Comparer.Equals(p, path));
        _recentlyClosed.Add(path);
        if (_recentlyClosed.Count > MaxRecentlyClosed) _recentlyClosed.RemoveAt(0);
    }

    public bool HasRecentlyClosed
    {
        get
        {
            for (int i = _recentlyClosed.Count - 1; i >= 0; i--)
                if (File.Exists(_recentlyClosed[i]) && FindOpen(_recentlyClosed[i]) is null) return true;
            return false;
        }
    }

    public async Task<bool> ReopenLastClosedAsync(CancellationToken ct = default)
    {
        // Pop until we find a file that still exists and isn't already open again.
        while (_recentlyClosed.Count > 0)
        {
            var path = _recentlyClosed[^1];
            _recentlyClosed.RemoveAt(_recentlyClosed.Count - 1);
            if (!File.Exists(path) || FindOpen(path) is not null) continue;
            await OpenFileAsync(path, ct).ConfigureAwait(false);
            return true;
        }
        return false;
    }

    private void Raise() => OnUi(() => DocumentChanged?.Invoke(this, EventArgs.Empty));

    // The workspace session is a DI singleton and disposes itself; nothing to do here.
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
