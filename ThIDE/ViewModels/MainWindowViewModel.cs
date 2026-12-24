// Main shell ViewModel. Hosts the Dock.Avalonia layout (VS-classic) and owns the
// menu/toolbar commands. Documents are multi-file (MDI) via IDocumentService;
// the document-tracking tools (Object Browser, Diagnostics) follow the active doc.

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Dock.Model.Controls;
using Dock.Model.Core;
using Microsoft.Extensions.Localization;
using Therion.Build;
using Therion.Semantics;
using Therion.Syntax;
using Therion.Workspace.Editing;
using Therion.Workspace.Import;
using ThIDE.Docking;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels.Docking;

namespace ThIDE.ViewModels;

/// <summary>
/// One clickable segment of the status-bar file-path breadcrumb (#1). Directory segments carry the
/// full directory path to reveal; the trailing file-name segment has a null <see cref="Directory"/>
/// (rendered as plain text).
/// </summary>
public sealed record PathCrumb(string Name, string? Directory, bool IsLast)
{
    public bool IsClickable => Directory is not null;
}

public partial class MainWindowViewModel : ViewModelBase
{
    private readonly IStringLocalizer<Strings> _l;
    private readonly ILanguageService _language;
    private readonly IDocumentService _documents;
    private readonly Therion.Semantics.ISemanticRuleRunner? _ruleRunner;
    // Cache the rule diagnostics per workspace snapshot so they aren't recomputed every refresh.
    private WorkspaceSemanticModel? _ruleDiagWorkspace;
    private System.Collections.Immutable.ImmutableArray<Therion.Core.Diagnostic> _ruleDiagCache;
    private readonly IModelEditService? _editService;
    private readonly ILayoutService? _layout;
    private readonly IAppSettingsService? _settings;
    private readonly ILogService? _log;   // #3 in-app activity log
    private readonly INotificationService _notifications;   // toast/bell center
    private readonly ICrashRecoveryService? _crashRecovery; // safe-mode + buffer recovery
    private readonly IScriptHookService? _hooks;            // on-build hook
    private readonly IWorkspaceSession? _session;
    private readonly IMcpHostService? _mcpHost;   // in-app MCP server (status-bar indicator + startup apply)
    private readonly IShellOpener? _shell;
    private readonly DockFactory _factory;
    private IStoragePicker? _picker;

    public ILayoutService? LayoutService => _layout;

    /// <summary>the notification hub — bound by the toolbar bell flyout and the toast layer.</summary>
    public INotificationService Notifications => _notifications;

    /// <summary>unread notification count for the toolbar bell badge.</summary>
    [ObservableProperty] private int _unreadNotifications;
    /// <summary>true when there are unread notifications (drives the badge visibility).</summary>
    [ObservableProperty] private bool _hasUnreadNotifications;
    /// <summary>true when the notification history has any entries (drives the empty-state text).</summary>
    [ObservableProperty] private bool _hasNotificationHistory;

    /// <summary>clears the notification history (bound to the bell flyout "Clear" button).</summary>
    [RelayCommand] private void ClearNotifications() => _notifications.Clear();
    /// <summary>resets the unread badge (called when the bell flyout is opened).</summary>
    public void MarkNotificationsRead() => _notifications.MarkAllRead();

    // Dock layout bound by MainWindow.axaml (swappable so "reset layout" can rebuild it, #16).
    private IRootDock _dockLayout = null!;
    public IRootDock Layout { get => _dockLayout; private set => SetProperty(ref _dockLayout, value); }
    public DockFactory Factory => _factory;

    // Tool wrappers (shown in the dock); content VMs are reached through them.
    public WelcomeToolViewModel WelcomeTool { get; }
    public WorkspaceExplorerToolViewModel WorkspaceTool { get; }
    public ObjectBrowserToolViewModel ObjectBrowserTool { get; }
    public DiagnosticsToolViewModel DiagnosticsTool { get; }
    public CompilerOutputToolViewModel CompilerOutputTool { get; }
    public GeneratedFilesToolViewModel GeneratedFilesTool { get; }
    public XviToolViewModel XviTool { get; }
    public OutlineToolViewModel OutlineTool { get; }
    public ProjectToolViewModel ProjectTool { get; }
    public LogToolViewModel LogTool { get; }           // #3 activity log
    public LivePreviewToolViewModel LivePreviewTool { get; }
    public MapViewerToolViewModel MapViewerTool { get; }
    public Model3DViewerToolViewModel Model3DViewerTool { get; }
    public StructuralGeologyToolViewModel StructuralGeologyTool { get; }
    public StructuralPlotToolViewModel StructuralPlotTool { get; }
    public StructuralStereonetToolViewModel StructuralStereonetTool { get; }
    public AssistantToolViewModel AssistantTool { get; }   // AI-07 in-app assistant
    public BlenderAnimationToolViewModel BlenderAnimationTool { get; }
    public SettingsToolViewModel SettingsTool { get; }

    /// <summary>clickable breadcrumb of the @-qualified name at the caret (status bar).</summary>
    public BreadcrumbViewModel Breadcrumb { get; }

    /// <summary>Git awareness: the status-bar widget and the Source Control panel's content.</summary>
    /// <summary>The live link with Mapiah (menu, status bar, next/previous change); null in design time and tests.</summary>
    public MapiahLinkViewModel? MapiahLink { get; }

    public SourceControlViewModel SourceControl { get; }
    public HistoryViewModel History { get; }
    public ChangeReportViewModel ChangeReport { get; }

    // Convenience accessors so menu/toolbar/keyboard bindings stay stable.
    public BuildViewModel Build => CompilerOutputTool.Build;
    public DiagnosticsViewModel Diagnostics => DiagnosticsTool.Diagnostics;
    public ObjectBrowserViewModel ObjectBrowser => ObjectBrowserTool.Browser;
    public WorkspaceExplorerViewModel WorkspaceExplorer => WorkspaceTool.Explorer;
    public XviReferencesViewModel XviReferences => XviTool.Xvi;

    [ObservableProperty] private string _title = string.Empty;
    [ObservableProperty] private string _statusText = string.Empty;

    /// <summary>True while the previous session's files are being reopened — drives the
    /// startup loading spinner overlay (#14).</summary>
    [ObservableProperty] private bool _isLoading;

    /// <summary>true while the cross-file object graph is being (re)built off-thread —
    /// drives the status-bar "Indexing…" indicator.</summary>
    [ObservableProperty] private bool _isIndexing;

    /// <summary>The interface froze (over 0.5 s) in the last two minutes: the status bar shows "Slow".</summary>
    [ObservableProperty] private bool _isUiSlow;
    private Avalonia.Threading.DispatcherTimer? _uiSlowTimer;

    private void OnUiStall(Services.Performance.UiStall stall)
    {
        if (stall.Kind == Services.Performance.StallKind.Stutter) return;
        IsUiSlow = true;
        _uiSlowTimer ??= new Avalonia.Threading.DispatcherTimer(TimeSpan.FromMinutes(2), Avalonia.Threading.DispatcherPriority.Background,
            (_, _) => { _uiSlowTimer!.Stop(); IsUiSlow = false; });
        _uiSlowTimer.Stop();
        _uiSlowTimer.Start();
    }
    /// <summary>True while the in-app MCP server is listening (drives the status-bar indicator).</summary>
    [ObservableProperty] private bool _isMcpListening;

    // ----- status bar: open-file metrics (#10) -------------------------------
    /// <summary>True when a real text file is active — shows the file-info status groups.</summary>
    [ObservableProperty] private bool _hasStatusFile;
    [ObservableProperty] private string _statusFilePath = string.Empty;

    /// <summary>Clickable directory-segment breadcrumb of the active file's full path (#1).</summary>
    private IReadOnlyList<PathCrumb> _statusPathCrumbs = Array.Empty<PathCrumb>();
    public IReadOnlyList<PathCrumb> StatusPathCrumbs
    {
        get => _statusPathCrumbs;
        private set { _statusPathCrumbs = value; OnPropertyChanged(); OnPropertyChanged(nameof(HasStatusPath)); }
    }
    public bool HasStatusPath => StatusPathCrumbs.Count > 0;

    [ObservableProperty] private int _statusLength;
    [ObservableProperty] private int _statusLines;
    [ObservableProperty] private int _statusCaretLine = 1;
    [ObservableProperty] private int _statusCaretCol = 1;
    [ObservableProperty] private int _statusCaretPos;
    [ObservableProperty] private string _statusEncoding = string.Empty;
    /// <summary>Interpreted file type + parsed/not-parsed, shown on the status bar (#5).</summary>
    [ObservableProperty] private string _statusFileType = string.Empty;

    // ----- : selection stats -------------------------------------------
    /// <summary>True when the active editor has a non-empty selection (shows the selection group).</summary>
    [ObservableProperty] private bool _hasSelection;
    [ObservableProperty] private int _selectionChars;
    [ObservableProperty] private int _selectionLines;

    /// <summary>Updates the status-bar selection counters.</summary>
    public void SetSelectionStats(int chars, int lines)
    {
        HasSelection = chars > 0;
        SelectionChars = chars;
        SelectionLines = lines;
    }

    [ObservableProperty] private bool _strictParserMode;
    partial void OnStrictParserModeChanged(bool value)
    {
        ParserOptionsHost.Current = ParserOptionsHost.Current with
        {
            Mode = value ? ParserMode.Strict : ParserMode.Lenient,
        };
        // Re-parse what is open so the diagnostics follow the toggle now, not on the next edit.
        foreach (var doc in _documents.Documents) doc.RequestReparse();
    }

    /// <summary>Editor word-wrap toggle (#7); persisted and applied live to all editors.</summary>
    [ObservableProperty] private bool _wordWrap;
    partial void OnWordWrapChanged(bool value)
    {
        if (_settings is { } s) s.Update(st => st with { EditorWordWrap = value });
    }

    /// <summary>Validate-on-type toggle: re-validate the whole project from unsaved buffers as you type
    /// (debounced), not just on save. Persisted; also editable in Preferences.</summary>
    [ObservableProperty] private bool _validateOnType;
    partial void OnValidateOnTypeChanged(bool value)
    {
        if (_settings is { } s && s.Current.ValidateOnType != value) s.Update(st => st with { ValidateOnType = value });
    }

    /// <summary>Require a double-click (not a single click) to jump to an identifier's declaration
    /// (#): a single click just places the caret. Persisted; also editable in Preferences.</summary>
    [ObservableProperty] private bool _requireDoubleClickToNavigate;
    partial void OnRequireDoubleClickToNavigateChanged(bool value)
    {
        if (_settings is { } s && s.Current.RequireDoubleClickToNavigate != value)
            s.Update(st => st with { RequireDoubleClickToNavigate = value });
    }

    // ---- : whitespace / EOL / indent-guide render toggles (View menu) ----
    /// <summary>True when is enabled (compile-time flag + runtime setting) — gates the View-menu items.</summary>
    public bool WhitespaceFeatureEnabled =>
        EditorFeatureFlags.IsEnabled(EditorFeature.WhitespaceGuides, _settings?.Current);

    [ObservableProperty] private bool _showWhitespace;
    partial void OnShowWhitespaceChanged(bool value)
    {
        if (_settings is { } s) s.Update(st => st with { EditorShowWhitespace = value });
    }

    [ObservableProperty] private bool _showEndOfLine;
    partial void OnShowEndOfLineChanged(bool value)
    {
        if (_settings is { } s) s.Update(st => st with { EditorShowEndOfLine = value });
    }

    [ObservableProperty] private bool _showIndentGuides;
    partial void OnShowIndentGuidesChanged(bool value)
    {
        if (_settings is { } s && s.Current.EditorShowIndentGuides != value) s.Update(st => st with { EditorShowIndentGuides = value });
    }

    // ---- : minimap toggle (View menu) ----
    /// <summary>gate (compile-time flag + runtime setting).</summary>
    public bool MinimapFeatureEnabled =>
        EditorFeatureFlags.IsEnabled(EditorFeature.Minimap, _settings?.Current);

    [ObservableProperty] private bool _showMinimap;
    partial void OnShowMinimapChanged(bool value)
    {
        if (_settings is { } s && s.Current.EditorShowMinimap != value) s.Update(st => st with { EditorShowMinimap = value });
    }

    // ---- : split editor (side-by-side via a float window) ----
    /// <summary>gate (compile-time flag + runtime setting).</summary>
    public bool SplitFeatureEnabled =>
        EditorFeatureFlags.IsEnabled(EditorFeature.SplitView, _settings?.Current);

    [RelayCommand]
    private void SplitEditor()
    {
        if (!SplitFeatureEnabled) return;
        if (_documents.Active is { } doc)
            try { _factory.FloatDockable(doc); } catch { /* best-effort */ }
    }

    // ---- #3: Go-to-File quick open (Ctrl+P) + #4: command palette (Ctrl+Shift+P) ----
    private readonly QuickOpenProvider? _quickOpen;

    /// <summary>The active quick-pick overlay VM (Go-to-File or Command palette), or null when hidden.</summary>
    [ObservableProperty] private QuickPick.QuickPickViewModel? _quickPick;

    /// <summary>Raised when the user picks a directory in Go-to-File; the view confirms then loads it.</summary>
    public event EventHandler<string>? ConfirmLoadFolderRequested;

    public Task OpenFolderPathAsync(string path) => _documents.OpenFolderAsync(path);

    public void ShowQuickOpen()
    {
        if (_quickOpen is null) return;
        var palette = _quickOpen.CreatePalette(path =>
        {
            ConfirmLoadFolderRequested?.Invoke(this, path);
            return Task.CompletedTask;
        });
        palette.CloseRequested += (_, _) => QuickPick = null;
        QuickPick = palette;
    }

    // View-level command-palette actions (handled by MainWindow code-behind: open windows / settings).
    public event EventHandler<string?>? ShowPreferencesRequested;
    public event EventHandler? ShowAboutRequested;
    public event EventHandler? ShowThbookRequested;
    public event EventHandler? ShowBookmarksRequested;
    public event EventHandler? ShowRelationalMapRequested;
    // Opens a code-behind-hosted tool window from the command palette. Key: "unit" / "coord" /
    // "declination" (calculators) or "debuginfo".
    public event EventHandler<string>? ShowToolWindowRequested;

    public void RaiseShowPreferences(string? section) => ShowPreferencesRequested?.Invoke(this, section);
    public void RaiseShowAbout() => ShowAboutRequested?.Invoke(this, EventArgs.Empty);
    public void RaiseShowThbook() => ShowThbookRequested?.Invoke(this, EventArgs.Empty);
    public void RaiseShowBookmarks() => ShowBookmarksRequested?.Invoke(this, EventArgs.Empty);
    public void RaiseShowRelationalMap() => ShowRelationalMapRequested?.Invoke(this, EventArgs.Empty);
    public void RaiseShowToolWindow(string key) => ShowToolWindowRequested?.Invoke(this, key);

    /// <summary>Opens the Command palette (Ctrl+Shift+P, #4).</summary>
    public void ShowCommandPalette() => OpenCommandPalette(string.Empty);

    /// <summary>Opens the palette pre-routed to symbol search: workspace (<c>#</c>) or document (<c>@</c>).</summary>
    public void ShowGoToSymbol(bool workspace) => OpenCommandPalette(workspace ? "#" : "@");

    private void OpenCommandPalette(string initialText)
    {
        var docs = ThIDE.AppServices.Provider.GetService(typeof(IThbookDocumentationService))
            as IThbookDocumentationService;
        var stationLimit = _settings?.Current.StationSearchLimit ?? 4000;
        var provider = new CommandPaletteProvider(this, docs, _documents, _session, Push, stationLimit);
        var palette = provider.CreatePalette(initialText);
        palette.CloseRequested += (_, _) => QuickPick = null;
        QuickPick = palette;

        void Push(QuickPick.QuickPickViewModel next)
        {
            next.CloseRequested += (_, _) => QuickPick = null;
            QuickPick = next;
        }
    }

    // ---- Ctrl+Tab document switcher (#2) --------------------------------

    /// <summary>Overlay state for the Ctrl+Tab document switcher (bound in MainWindow.axaml).</summary>
    public DocumentSwitcherViewModel DocumentSwitcher { get; } = new();

    private readonly List<IDockable> _mru = new();
    private int _switcherIndex;

    /// <summary>Moves a dockable (document or central tool panel) to the front of the MRU list.</summary>
    private void TouchMru(IDockable? dockable)
    {
        if (dockable is null) return;
        _mru.Remove(dockable);
        _mru.Insert(0, dockable);
    }

    /// <summary>
    /// Everything the Ctrl+Tab switcher can cycle: the open file documents plus any non-file panels
    /// docked in the central document well (Object Browser, Structural Geology, …). Side-rail tools
    /// are intentionally excluded. De-duplicated by reference (a file doc is in both sources).
    /// </summary>
    private List<IDockable> SwitchableDockables()
    {
        var result = new List<IDockable>();
        void Add(IDockable? d) { if (d is not null && !result.Contains(d)) result.Add(d); }
        if (_factory.DocumentDock?.VisibleDockables is { } central)
            foreach (var d in central) Add(d);
        foreach (var d in _documents.Documents) Add(d);
        return result;
    }

    private DocumentSwitcherItem MakeSwitcherItem(IDockable d) => d is FileDocumentViewModel doc
        ? new DocumentSwitcherItem(doc, doc.Title, FolderOf(doc.FilePath), "Icon.File")
        : new DocumentSwitcherItem(d, d.Title ?? string.Empty, string.Empty, "Icon.Layout");

    /// <summary>
    /// Opens the switcher (first Ctrl+Tab) or advances the highlighted entry (subsequent Tabs while
    /// Ctrl is held). Forward = Ctrl+Tab, backward = Ctrl+Shift+Tab. MRU-ordered like Alt+Tab.
    /// Driven from a window-level handler so it works no matter where focus is.
    /// </summary>
    public void ShowOrAdvanceDocumentSwitcher(bool forward)
    {
        var switchable = SwitchableDockables();
        if (switchable.Count < 2) return;

        if (!DocumentSwitcher.IsOpen)
        {
            // Refresh MRU: drop gone entries, append any newly-present ones.
            _mru.RemoveAll(d => !switchable.Contains(d));
            foreach (var d in switchable) if (!_mru.Contains(d)) _mru.Add(d);
            var ordered = _mru.Where(switchable.Contains).ToList();

            DocumentSwitcher.Items.Clear();
            foreach (var d in ordered)
                DocumentSwitcher.Items.Add(MakeSwitcherItem(d));

            // Index 0 is the current item; start on the previous (forward) or last (backward).
            _switcherIndex = forward ? 1 : DocumentSwitcher.Items.Count - 1;
            DocumentSwitcher.IsOpen = true;
        }
        else
        {
            int n = DocumentSwitcher.Items.Count;
            _switcherIndex = forward ? (_switcherIndex + 1) % n : (_switcherIndex - 1 + n) % n;
        }
        HighlightSwitcher();
    }

    private void HighlightSwitcher()
    {
        for (int i = 0; i < DocumentSwitcher.Items.Count; i++)
            DocumentSwitcher.Items[i].IsSelected = i == _switcherIndex;
    }

    /// <summary>Activates the highlighted document and closes the overlay (Ctrl released).</summary>
    public void CommitDocumentSwitcher()
    {
        if (!DocumentSwitcher.IsOpen) return;
        DocumentSwitcher.IsOpen = false;
        if (_switcherIndex >= 0 && _switcherIndex < DocumentSwitcher.Items.Count)
        {
            var target = DocumentSwitcher.Items[_switcherIndex].Dockable;
            OnUiThread(() =>
            {
                // Documents route through OpenDocument (handles floated/placeholder cases); central
                // tool panels are already in the dock, so just make them active.
                if (target is FileDocumentViewModel doc) _factory.OpenDocument(doc);
                else _factory.SetActiveDockable(target);
            });
        }
        DocumentSwitcher.Items.Clear();
    }

    /// <summary>Closes the overlay without switching (Escape).</summary>
    public void CancelDocumentSwitcher()
    {
        DocumentSwitcher.IsOpen = false;
        DocumentSwitcher.Items.Clear();
    }

    private static string FolderOf(string path)
    {
        try { return System.IO.Path.GetDirectoryName(path) ?? string.Empty; }
        catch { return string.Empty; }
    }

    // Localized menu labels.
    public string MenuFile           => L("Menu_File",                   "_File");
    public string MenuFileOpenFile   => L("Menu_File_OpenFile",          "Open _File…");
    public string MenuFileOpenThconfig => L("Menu_File_OpenThconfig",    "Open _thconfig…");
    public string MenuFileOpenFolder => L("Menu_File_OpenFolder",        "Open F_older…");
    public string MenuSettings       => L("Menu_Settings",               "Setti_ngs");
    public string MenuHelp           => L("Menu_Help",                   "_Help");
    public string MenuHelpThbook     => L("Menu_Help_Thbook",            "Therion _Book");
    public string MenuHelpUserGuide  => L("Menu_Help_UserGuide",         "_User Guide");
    public string MenuHelpAbout      => L("Menu_Help_About",             "_About ThIDE");
    public string MenuHelpDebugInfo  => L("Menu_Help_DebugInfo",         "Debug _Info");
    public string MenuHelpPerformance => L("Menu_Help_Performance",      "_Performance…");
    public string MenuFileExit       => L("Menu_File_Exit",              "E_xit");
    public string MenuView           => L("Menu_View",                   "_View");
    public string MenuViewWelcome    => L("Menu_View_Welcome",           "_Welcome");
    public string MenuViewLanguage   => L("Menu_View_Language",          "_Language");
    public string MenuViewLanguageEn => L("Menu_View_Language_English",  "English");
    public string MenuViewLanguageRo => L("Menu_View_Language_Romanian", "Română");
    public string MenuBuild          => L("Menu_Build",                  "_Compile");
    public string MenuBuildBuild     => L("Menu_Build_Build",            "_Compile");
    public string MenuBuildRebuild   => L("Menu_Build_Rebuild",          "_Recompile");
    public string MenuBuildCancel    => L("Menu_Build_Cancel",           "Ca_ncel");
    public string MenuFileRecent     => L("Menu_File_Recent",           "_Recent Files");
    public string MenuFileRecentDirectories => L("Menu_File_RecentDirectories", "Recent _Directories");
    // View menu
    public string MenuViewObjectBrowser => L("Menu_View_ObjectBrowser", "Object Browser");
    public string MenuViewWorkspace     => L("Menu_View_Workspace",     "Workspace");
    public string MenuViewDiagnostics   => L("Menu_View_Diagnostics",   "Diagnostics");
    public string MenuViewRelationalMap => L("Menu_View_RelationalMap", "Relational Map…");
    public string MenuViewStrictParser  => L("Menu_View_StrictParser",  "Strict parser mode");
    // Edit menu
    public string MenuEdit           => L("Menu_Edit",                  "_Edit");
    public string MenuEditCut        => L("Menu_Edit_Cut",              "Cut");
    public string MenuEditCopy       => L("Menu_Edit_Copy",             "Copy");
    public string MenuEditPaste      => L("Menu_Edit_Paste",            "Paste");
    public string MenuEditDelete     => L("Menu_Edit_Delete",           "Delete");
    public string MenuEditSelectAll  => L("Menu_Edit_SelectAll",        "Select All");
    public string MenuEditUpper      => L("Menu_Edit_Upper",            "UPPERCASE");
    public string MenuEditLower      => L("Menu_Edit_Lower",            "lowercase");
    public string MenuEditToggleComment => L("Menu_Edit_ToggleComment", "Toggle Comment");
    public string MenuEditEncloseRegion => L("Menu_Edit_EncloseRegion", "Enclose in Region");
    public string MenuEditFoldAll    => L("Menu_Edit_FoldAll",          "Fold All");
    public string MenuEditUnfoldAll  => L("Menu_Edit_UnfoldAll",        "Unfold All");
    public string MenuEditAddBookmark => L("Menu_Edit_AddBookmark",     "Add Bookmark…");
    // Search menu
    public string MenuSearch         => L("Menu_Search",                "_Search");
    public string MenuSearchFind     => L("Menu_Search_Find",           "_Find");
    public string MenuSearchReplace  => L("Menu_Search_Replace",        "_Replace");
    public string MenuSearchFindInFiles    => L("Menu_Search_FindInFiles",    "Find in Files…");
    public string MenuSearchReplaceInFiles => L("Menu_Search_ReplaceInFiles", "Replace in Files…");
    public string MenuSearchGoTo     => L("Menu_Search_GoTo",           "_Go To Line…");
    public string MenuSearchBookmarks => L("Menu_Search_Bookmarks",     "_Bookmarks…");
    // Build menu extras
    public string MenuBuildOpenLoch  => L("Menu_Build_OpenLoch",        "Open in _Loch");
    public string MenuBuildOpenAven  => L("Menu_Build_OpenAven",        "Open in _Aven");
    public string MenuBuildOpenOutputFolder => L("Menu_Build_OpenOutputFolder", "Open last _output folder");

    private static readonly string[] LocalizedMenuProps =
    {
        nameof(MenuFileRecent), nameof(MenuFileRecentDirectories),
        nameof(MenuViewObjectBrowser), nameof(MenuViewWorkspace),
        nameof(MenuViewDiagnostics), nameof(MenuViewRelationalMap), nameof(MenuViewStrictParser),
        nameof(MenuEdit), nameof(MenuEditCut), nameof(MenuEditCopy), nameof(MenuEditPaste),
        nameof(MenuEditDelete), nameof(MenuEditSelectAll), nameof(MenuEditUpper), nameof(MenuEditLower),
        nameof(MenuEditToggleComment), nameof(MenuEditEncloseRegion), nameof(MenuEditFoldAll), nameof(MenuEditUnfoldAll),
        nameof(MenuEditAddBookmark), nameof(MenuSearch), nameof(MenuSearchFind), nameof(MenuSearchReplace),
        nameof(MenuSearchFindInFiles), nameof(MenuSearchReplaceInFiles), nameof(MenuSearchGoTo),
        nameof(MenuSearchBookmarks), nameof(MenuBuildOpenLoch), nameof(MenuBuildOpenAven),
        nameof(MenuBuildOpenOutputFolder), nameof(MenuBuildBuild), nameof(MenuBuildRebuild),
        nameof(MenuBuildCancel), nameof(WorkspaceUndoHeader), nameof(WorkspaceRedoHeader),
    };

    public MainWindowViewModel(
        IStringLocalizer<Strings> localizer,
        ILanguageService language,
        IDocumentService documents,
        DockFactory factory,
        WelcomeToolViewModel welcomeTool,
        WorkspaceExplorerToolViewModel workspaceTool,
        ObjectBrowserToolViewModel objectBrowserTool,
        DiagnosticsToolViewModel diagnosticsTool,
        CompilerOutputToolViewModel compilerOutputTool,
        GeneratedFilesToolViewModel generatedFilesTool,
        XviToolViewModel xviTool,
        OutlineToolViewModel outlineTool,
        ProjectToolViewModel projectTool,
        LogToolViewModel logTool,
        LivePreviewToolViewModel livePreviewTool,
        MapViewerToolViewModel mapViewerTool,
        Model3DViewerToolViewModel model3dViewerTool,
        StructuralGeologyToolViewModel structuralGeologyTool,
        StructuralPlotToolViewModel structuralPlotTool,
        StructuralStereonetToolViewModel structuralStereonetTool,
        AssistantToolViewModel assistantTool,
        BlenderAnimationToolViewModel blenderAnimationTool,
        SettingsToolViewModel settingsTool,
        IModelEditService? editService = null,
        ILayoutService? layout = null,
        IAppSettingsService? settings = null,
        IWorkspaceSession? session = null,
        Therion.Semantics.ISemanticRuleRunner? ruleRunner = null,
        QuickOpenProvider? quickOpen = null,
        ILogService? log = null,
        INotificationService? notifications = null,
        ICrashRecoveryService? crashRecovery = null,
        IScriptHookService? hooks = null,
        IShellOpener? shell = null,
        IMcpHostService? mcpHost = null,
        ITaskRunnerService? tasks = null,
        IWorkspaceUndoService? workspaceUndo = null,
        SourceControlViewModel? sourceControl = null,
        HistoryViewModel? history = null,
        ChangeReportViewModel? changeReport = null,
        MapiahLinkViewModel? mapiahLink = null,
        PastBuildViewModel? pastBuild = null)
    {
        MapiahLink = mapiahLink;
        SourceControl = sourceControl ?? new SourceControlViewModel();
        SourceControl.ShowPanelRequested += (_, _) => ToggleSourceControl();
        // History (repository, file or folder) from Source Control, the Explorer, a tab or blame.
        History = history ?? new HistoryViewModel();
        History.ShowRequested += (_, _) => OnUiThread(() => _factory.ShowToolById("History"));
        SourceControl.HistoryRequested += (_, r) => OnUiThread(() =>
            _ = r.FullPath is null ? History.ShowRepositoryAsync(r.Hint) : History.ShowPathAsync(r.FullPath));
        ThIDE.Editor.TherionTextEditor.BlameCommitRequested += (_, b) => OnUiThread(() => _ = History.ShowCommitAsync(b.FullPath, b.Oid));
        // What changed: after a Sync ("See what changed") or from History (since a commit, or between two).
        ChangeReport = changeReport ?? new ChangeReportViewModel();
        ChangeReport.ShowRequested += (_, _) => OnUiThread(() => _factory.ShowToolById("ChangeReport"));
        History.WhatChangedRequested += (_, r) => OnUiThread(() => _ = ChangeReport.ShowAsync(r));
        PastBuild = pastBuild ?? new PastBuildViewModel();
        WirePastBuild(session);
        // A merge found in progress (a Sync that stopped on conflicts, or a project opened mid-merge):
        // the Merge Conflicts view shows itself.
        SourceControl.Conflicts.ShowRequested += (_, _) => OnUiThread(ToggleConflicts);
        _shell = shell;
        Tasks = tasks;
        _mcpHost = mcpHost;
        _log = log;
        _crashRecovery = crashRecovery;
        _hooks = hooks;
        _notifications = notifications ?? new NotificationService();
        _notifications.UnreadChanged += (_, _) => OnUiThread(() =>
        {
            UnreadNotifications = _notifications.UnreadCount;
            HasUnreadNotifications = _notifications.UnreadCount > 0;
            HasNotificationHistory = _notifications.History.Count > 0;
        });
        AttachWorkspaceUndo(workspaceUndo);
        _quickOpen = quickOpen;
        _l = localizer;
        _language = language;
        _documents = documents;
        _ruleRunner = ruleRunner;
        _editService = editService;
        _layout = layout;
        _settings = settings;
        _session = session;
        _wordWrap = settings?.Current.EditorWordWrap ?? false; // seed without persisting
        _validateOnType = settings?.Current.ValidateOnType ?? false;   // seed without persisting
        _requireDoubleClickToNavigate = settings?.Current.RequireDoubleClickToNavigate ?? false;   // (seed, no persist)
        _showWhitespace = settings?.Current.EditorShowWhitespace ?? false;   // (seed, no persist)
        _showEndOfLine = settings?.Current.EditorShowEndOfLine ?? false;
        _showIndentGuides = settings?.Current.EditorShowIndentGuides ?? false;
        _showMinimap = settings?.Current.EditorShowMinimap ?? false;          // (seed, no persist)
        _factory = factory;

        WelcomeTool = welcomeTool;
        WorkspaceTool = workspaceTool;
        ObjectBrowserTool = objectBrowserTool;
        DiagnosticsTool = diagnosticsTool;
        CompilerOutputTool = compilerOutputTool;
        GeneratedFilesTool = generatedFilesTool;
        XviTool = xviTool;
        OutlineTool = outlineTool;
        ProjectTool = projectTool;
        LogTool = logTool;
        LivePreviewTool = livePreviewTool;
        MapViewerTool = mapViewerTool;
        Model3DViewerTool = model3dViewerTool;
        StructuralGeologyTool = structuralGeologyTool;
        StructuralPlotTool = structuralPlotTool;
        StructuralStereonetTool = structuralStereonetTool;
        AssistantTool = assistantTool;
        BlenderAnimationTool = blenderAnimationTool;
        SettingsTool = settingsTool;
        Breadcrumb = new BreadcrumbViewModel(_documents);

        Layout = _factory.CreateLayout();
        _factory.InitLayout(Layout);
        SourceControl.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(SourceControlViewModel.State) or nameof(SourceControlViewModel.Root))
                OnUiThread(PlaceSourceControl);
        };

        // Bridge the document service and the dock host (kept decoupled to avoid a DI cycle).
        // OpenFileAsync resumes on a thread-pool thread (ConfigureAwait(false)), so adding
        // the document to the dock — which mutates UI-bound VisibleDockables — must be
        // marshalled to the UI thread.
        // The batch flag is read at raise time (not inside the posted lambda) so a batch-opened
        // tab is never retroactively activated once the batch has already ended.
        _documents.OpenInDockRequested += (_, doc) =>
        {
            bool activate = !_documents.IsBatchOpenActive;
            OnUiThread(() => _factory.OpenDocument(doc, activate));
        };
        Services.Performance.UiResponsivenessMonitor.StallDetected += OnUiStall;
        // Track most-recently-used documents/panels for the Ctrl+Tab switcher (#2).
        _documents.ActiveDocumentChanged += (_, _) => OnUiThread(() => TouchMru(_documents.Active));
        _factory.ActiveDockableChanged += (_, e) =>
        {
            OnUiThread(() => TouchMru(e.Dockable));   // MRU covers central tool panels too, not just files
            // during batch restore a well adopting its first tab must not trigger the
            // per-document tool fan-out; the batch scope activates once at the end.
            if (e.Dockable is FileDocumentViewModel doc && !_documents.IsBatchOpenActive) _documents.SetActive(doc);
            // when the 3D Viewer pane is shown, refresh its model list and auto-open the
            // default export-model output (even if stale).
            else if (e.Dockable is Docking.Model3DViewerToolViewModel m3d)
                OnUiThread(m3d.Viewer.OnPanelActivated);
            // refresh the discovered model artifacts each time the Blender panel is shown.
            else if (e.Dockable is Docking.BlenderAnimationToolViewModel ba)
                OnUiThread(() => ba.Blender.ReloadArtifactsCommand.Execute(null));
            // refresh the welcome page's recents + tool detection each time it's shown.
            else if (e.Dockable is Docking.WelcomeToolViewModel wel)
                OnUiThread(wel.Welcome.OnActivated);
        };
        _factory.DockableClosed += (_, e) =>
        {
            if (e.Dockable is { } closed) OnUiThread(() => _mru.Remove(closed));   // the MRU orders open dockables; it must not keep closed ones alive
            if (e.Dockable is FileDocumentViewModel doc) _documents.CloseDocument(doc);
        };
        // Documents closed through the document service (e.g. Close All) do not pass DockableClosed: drop them too.
        _documents.Documents.CollectionChanged += (_, _) => OnUiThread(() =>
            _mru.RemoveAll(d => d is FileDocumentViewModel f && !_documents.Documents.Contains(f)));
        // Prompt to save a modified document before its tab closes (Save / Don't save / Cancel).
        _factory.DocumentCloseGuard = PromptSaveBeforeCloseAsync;

        _language.LanguageChanged += (_, _) =>
        {
            Refresh();
            // Texts built in code once per document (file type, station kinds) take the new language
            // now, not at the next re-parse; the status bar shows the active one.
            foreach (var doc in _documents.Documents) doc.Relocalize();
            Build.Relocalize();   // the toolbar compile status kept the language of the last compilation
            UpdateFileStatus();
        };
        if (_settings is not null)
        {
            _settings.Changed += (_, _) => OnUiThread(() =>
            {
                RecentFilesChanged?.Invoke(this, EventArgs.Empty);
                OnPropertyChanged(nameof(LivePreviewEnabled));   // menu gates
                OnPropertyChanged(nameof(MapViewerEnabled));
                OnPropertyChanged(nameof(Model3DViewerEnabled));
                OnPropertyChanged(nameof(StructuralGeologyEnabled));   // menu gate
                OnPropertyChanged(nameof(BlenderAnimationEnabled));    // menu gate
                ValidateOnType = _settings.Current.ValidateOnType;     // keep the toolbar toggle in sync with Preferences
                RequireDoubleClickToNavigate = _settings.Current.RequireDoubleClickToNavigate;   // (Preferences ↔ toolbar)
                // A performance profile coming into force (or leaving) changes these too: the menu check
                // marks and the panel's scope show the value in force, and the next click changes it.
                ShowMinimap = _settings.Current.EditorShowMinimap;
                ShowIndentGuides = _settings.Current.EditorShowIndentGuides;
                Diagnostics.ShowProjectScope = _settings.Current.DiagnosticsWorkspaceScope;
                // A diagnostics-behaviour change (e.g. local-fix grounding) must re-run the project
                // analysis even though the workspace snapshot is unchanged — invalidate its cache.
                _projDiagWorkspace = null;
                RefreshDiagnostics();
                ConfigureAutoSave();
            });
            ConfigureAutoSave();   // (apply persisted mode at startup)
            // Apply the persisted UI language at startup (#9).
            var lang = _settings.Current.UiLanguage;
            if (!string.IsNullOrEmpty(lang)) _language.SetLanguage(lang);
        }
        if (_session is not null)
        {
            _session.Changed += (_, _) => OnUiThread(Refresh);          // active config / graph (#7)
            // ValidateOnType: a live buffer re-validation refreshes the Diagnostics panel from the new
            // graph (project scope) without the full Refresh/tree rebuild that Changed drives.
            _session.BuffersRevalidated += (_, _) => OnUiThread(RefreshDiagnostics);
            _session.CandidatesChanged += (_, _) => OnUiThread(Refresh);
            // mirror the background-indexing state for the status-bar indicator.
            _session.IndexingChanged += (_, _) => OnUiThread(() => IsIndexing = _session.IsIndexing);
        }
        if (_mcpHost is not null)
        {
            // Reflect the in-app MCP server's listening state in the status bar, and start it now if the
            // persisted setting says so (subsequent toggles are driven by the host's own settings watch).
            IsMcpListening = _mcpHost.IsListening;
            _mcpHost.StateChanged += (_, _) => OnUiThread(() => IsMcpListening = _mcpHost.IsListening);
            // Off the UI thread: the first apply, if the setting is on, builds the Kestrel host and binds
            // the socket, which must not run inline on the dispatcher and freeze startup (code review).
            _ = System.Threading.Tasks.Task.Run(() => _mcpHost.ApplySettingAsync());
        }
        _documents.DocumentChanged += (_, _) => RefreshActiveTools();
        _documents.DocumentChanged += (_, _) => OnUiThread(UpdateFileStatus);   // status bar (#10)
        _documents.CaretMoved += (_, span) => OnUiThread(() => UpdateCaretStatus(span));
        _documents.HistoryChanged += (_, _) => OnUiThread(() =>
        {
            GoBackCommand.NotifyCanExecuteChanged();
            GoForwardCommand.NotifyCanExecuteChanged();
        });
        ObjectBrowser.ShotEditRequested += async (_, e) => await ApplyShotEditAsync(e).ConfigureAwait(true);
        // Overview ▸ Quality drill-down: clicking a metric count surfaces the Object Browser and
        // restricts the matching tab to that metric's rows (a labelled, clearable subset filter).
        ProjectTool.Analytics.QualityDrilldownRequested += (_, filter) => OnUiThread(() =>
        {
            _factory.ShowTool(ObjectBrowserTool);
            ObjectBrowser.ApplyFilter(filter);
        });
        WorkspaceExplorer.OpenRequested += async (_, node) => await OpenNodeAsync(node).ConfigureAwait(true);
        WorkspaceExplorer.NavigateRequested += (_, span) => NavigateTo(span);
        // double-click a measurement / plane → jump to its source span.
        StructuralGeologyTool.Structural.NavigateRequested += (_, span) => NavigateTo(span);
        // "Pop out to panel" on the 3D Plot tab → surface its own dockable/floatable panel.
        StructuralGeologyTool.Structural.PlotPopOutRequested += (_, _) => _factory.ShowToolInDocuments(StructuralPlotTool);
        // Same for the Stereonet tab.
        StructuralGeologyTool.Structural.StereonetPopOutRequested += (_, _) => _factory.ShowToolInDocuments(StructuralStereonetTool);
        // "Show in 3D" from a station/survey context menu → reveal it in the embedded viewer.
        _documents.ShowInModel3DRequested += (_, target) => OnUiThread(() =>
        {
            if (!Model3DViewerEnabled) return;
            _factory.ShowTool(Model3DViewerTool);
            Model3DViewerTool.Viewer.OnPanelActivated();   // ensure a default model is loaded first
            Model3DViewerTool.Viewer.SelectInModel(target);
        });
        // "Show in 3D" for new passages (What changed): the viewer frames them once it is shown.
        Model3DViewerTool.Viewer.ShowRequested += (_, _) =>
        {
            if (!Model3DViewerEnabled) return;
            _factory.ShowTool(Model3DViewerTool);
            Model3DViewerTool.Viewer.OnPanelActivated();
        };

        // Compiler diagnostics stay listed (across document switches and re-validation) until the
        // next build replaces them.
        Build.CompileCompleted += (_, diags) =>
        {
            _buildDiagnostics = diags;
            RefreshDiagnostics();
        };
        // toast the build result with a one-click "Show output" action. The result flags
        // are set on BuildViewModel before CompileCompleted fires, so they are current here.
        Build.CompileCompleted += (_, _) => OnUiThread(() =>
        {
            void ShowOutput() => _factory.ShowCompilerOutput();
            if (Build.LastBuildSucceeded)
            {
                var warn = Build.LastBuildWarningCount;
                _notifications.Success(Tr.Get("Notif_BuildOkTitle"),
                    Tr.Plural("Build_ArtifactCount", Build.Artifacts.Count) + (warn > 0 ? string.Format(Tr.Get("Notif_BuildWarnings"), Tr.Plural("Count_Warnings", warn)) : "."),
                    Tr.Get("Notif_ShowOutput"), ShowOutput);
            }
            else
            {
                _notifications.Error(Tr.Get("Notif_BuildFailTitle"),
                    Tr.Get("Notif_BuildFailMsg"), Tr.Get("Notif_ShowOutput"), ShowOutput);
            }
        });
        // after a build, refresh the map viewer's compatible-output list (new files on disk, #2)
        // and auto-load the newest rendered map into the in-app viewer.
        Build.CompileCompleted += (_, _) =>
        {
            OnUiThread(() => MapViewerTool.Map.RefreshOutputs());
            if (_settings?.Current is { EnableMapAutoPreview: true, EnableInAppViewer: true })
                OnUiThread(() => MapViewerTool.Map.ShowLatest(Build.Artifacts.Select(a => a.Path)));
        };
        // after a build, auto-load the newest .lox/.3d into the embedded 3D viewer.
        Build.CompileCompleted += (_, _) =>
        {
            if (_settings?.Current is { EnableModel3DAutoPreview: true, EnableModel3DViewer: true })
                OnUiThread(() => Model3DViewerTool.Viewer.ShowLatest(Build.Artifacts));
        };
        // Generated Files → "View in internal 3D viewer".
        Build.View3DRequested += (_, path) => ShowModelIn3DViewer(path);
        // open a clicked PDF in the in-app map viewer (BuildViewModel gates this on the setting).
        Build.ViewMapRequested += (_, path) => OnUiThread(() =>
        {
            Activate(MapViewerTool);
            MapViewerTool.Map.Load(path);
        });
        // Panel window controls (#7): full-screen / float-to-other-monitor / move-to-center. Shared by
        // the reusable PanelWindowControls component across every panel that hosts it.
        foreach (var tool in new ViewModels.Docking.ToolViewModelBase[]
                 { MapViewerTool, Model3DViewerTool, LivePreviewTool, OutlineTool,
                   ProjectTool, ObjectBrowserTool, StructuralGeologyTool })
            WireWindowControls(tool);
        // Welcome start-page actions: the picker-based ones reuse the shell commands; the tools
        // shortcut opens Settings ▸ External Tools via the existing preferences-at-section event.
        WelcomeTool.Welcome.NewFileRequested += (_, _) => _ = NewFileAsync();
        WelcomeTool.Welcome.NewProjectRequested += (_, _) => NewProjectRequested?.Invoke(this, EventArgs.Empty);
        WelcomeTool.Welcome.OpenFileRequested += (_, _) => OpenFileCommand.Execute(null);
        WelcomeTool.Welcome.OpenFolderRequested += (_, _) => OpenFolderCommand.Execute(null);
        WelcomeTool.Welcome.CloneRequested += (_, _) => SourceControl.CloneCommand.Execute(null);
        WelcomeTool.Welcome.ShowExternalToolsSettingsRequested += (_, _) => ShowPreferencesRequested?.Invoke(this, "external");
        // #3: the "N artifact(s)" status link surfaces + flashes the Generated Files panel.
        Build.ShowOutputsRequested += (_, _) => OnUiThread(() =>
        {
            _factory.ShowTool(GeneratedFilesTool);
            GeneratedFilesTool.Flash();
        });
        Diagnostics.NavigateRequested += (_, row) => NavigateTo(row.Span);
        // Restore the persisted workspace-scope choice BEFORE subscribing, so applying it here doesn't
        // write settings back on every launch; thereafter each toggle refreshes and persists the choice.
        if (_settings is not null) Diagnostics.ShowProjectScope = _settings.Current.DiagnosticsWorkspaceScope;
        Diagnostics.ScopeChanged += (_, _) => { PersistDiagnosticsScope(); RefreshDiagnostics(); };
        Build.NavigateRequested += (_, span) => NavigateTo(span);
        // Surface the Compiler Output panel when a build starts (#2).
        Build.BuildStarted += (_, _) => OnUiThread(() => _factory.ShowCompilerOutput());
        Build.ExternalToolStarted += (_, _) => OnUiThread(() => _factory.ShowCompilerOutput());
        if (Tasks is not null)
        {
            // Built-in tasks build through the same pipeline as the Build command.
            Tasks.RunBuild = async (entries, batch) =>
            {
                if (batch && BatchBuildRequested is { } open) { open(this, entries); return; }
                foreach (var entry in entries ?? (Build.ResolveBuildEntry() is { } e ? [e] : []))
                    if (await Build.RunBuildAsync(entry, label: "Task") is { Succeeded: false }) break;
            };
            Tasks.PublishDiagnostics = diags => OnUiThread(() =>
            {
                _taskDiagnostics = diags;   // kept until the next task run publishes its own set
                RefreshDiagnostics();
            });
        }
        // Compile-on-save follows every save — Save, Save All and auto-save — not just the command.
        _documents.DocumentSaved += (_, _) => OnUiThread(TriggerCompileOnSave);
        // run the on-build script hook (active thconfig as {file}).
        Build.BuildStarted += (_, entry) => _hooks?.Run(ScriptHookEvent.Build, entry);
        // Hooks for every save (Save, Save All, auto-save), for build results and for an opened workspace.
        _documents.DocumentSaved += (_, path) => _hooks?.Run(ScriptHookEvent.Save, path);
        Build.BuildFinished += (_, outcome) =>
        {
            if (_hooks is not ScriptHookService hooks) return;
            hooks.Fire(hooks.Context(Therion.Build.Automation.HookEvent.BuildFinished, entry: outcome.Entry, outcome: outcome));
            if (!outcome.Succeeded && !outcome.Cancelled)
                hooks.Fire(hooks.Context(Therion.Build.Automation.HookEvent.BuildFailed, entry: outcome.Entry, outcome: outcome));
        };
        if (_session is not null)
            _session.RootChanged += (_, _) =>
            {
                if (_hooks is ScriptHookService hooks && _session.RootPath is { } root)
                    hooks.Fire(hooks.Context(Therion.Build.Automation.HookEvent.WorkspaceOpened));
            };

        Refresh();
        RestoreSession();
    }

    public MainWindowViewModel() : this(
        new NullLocalizer(),
        new LanguageService(),
        new NullDocumentService(),
        DesignFactory(),
        new WelcomeToolViewModel(new WelcomeViewModel()),
        new WorkspaceExplorerToolViewModel(new WorkspaceExplorerViewModel()),
        new ObjectBrowserToolViewModel(new ObjectBrowserViewModel()),
        new DiagnosticsToolViewModel(new DiagnosticsViewModel()),
        new CompilerOutputToolViewModel(new BuildViewModel()),
        new GeneratedFilesToolViewModel(new BuildViewModel()),
        new XviToolViewModel(new XviReferencesViewModel()),
        new OutlineToolViewModel(new OutlineViewModel()),
        new ProjectToolViewModel(new ProjectDashboardViewModel(), new SurveyTreeViewModel(), new ProjectAuditViewModel(), new DataAnalyticsViewModel(), new LeadsViewModel(), new TodoScanViewModel(), new ProjectMetadataViewModel(), new MediaManagerViewModel()),
        new LogToolViewModel(new LogViewModel()),
        new LivePreviewToolViewModel(new LivePreviewViewModel()),
        new MapViewerToolViewModel(new MapViewerViewModel()),
        new Model3DViewerToolViewModel(new Model3DViewerViewModel()),
        new StructuralGeologyToolViewModel(new StructuralGeologyViewModel()),
        new StructuralPlotToolViewModel(new StructuralGeologyViewModel()),
        new StructuralStereonetToolViewModel(new StructuralGeologyViewModel()),
        new AssistantToolViewModel(),
        new BlenderAnimationToolViewModel(new BlenderAnimationViewModel()),
        new SettingsToolViewModel(new SettingsViewModel(), new KeyboardShortcutsViewModel()))
    {
        // Designer-only.
    }

    private static DockFactory DesignFactory() => new(
        new WelcomeToolViewModel(new WelcomeViewModel()),
        new WorkspaceExplorerToolViewModel(new WorkspaceExplorerViewModel()),
        new ObjectBrowserToolViewModel(new ObjectBrowserViewModel()),
        new DiagnosticsToolViewModel(new DiagnosticsViewModel()),
        new CompilerOutputToolViewModel(new BuildViewModel()),
        new GeneratedFilesToolViewModel(new BuildViewModel()),
        new XviToolViewModel(new XviReferencesViewModel()),
        new OutlineToolViewModel(new OutlineViewModel()),
        new ProjectToolViewModel(new ProjectDashboardViewModel(), new SurveyTreeViewModel(), new ProjectAuditViewModel(), new DataAnalyticsViewModel(), new LeadsViewModel(), new TodoScanViewModel(), new ProjectMetadataViewModel(), new MediaManagerViewModel()),
        new LogToolViewModel(new LogViewModel()),
        new LivePreviewToolViewModel(new LivePreviewViewModel()),
        new MapViewerToolViewModel(new MapViewerViewModel()),
        new Model3DViewerToolViewModel(new Model3DViewerViewModel()),
        new StructuralGeologyToolViewModel(new StructuralGeologyViewModel()),
        new StructuralPlotToolViewModel(new StructuralGeologyViewModel()),
        new StructuralStereonetToolViewModel(new StructuralGeologyViewModel()),
        new AssistantToolViewModel(),
        new BlenderAnimationToolViewModel(new BlenderAnimationViewModel()),
        new SettingsToolViewModel(new SettingsViewModel(), new KeyboardShortcutsViewModel()),
        layoutPath: System.IO.Path.Combine(System.IO.Path.GetTempPath(), "ThIDE-design", "dock-layout.json"));

    /// <summary>Wires the storage picker once the View is attached to a TopLevel.</summary>
    public void AttachStoragePicker(IStoragePicker picker) => _picker = picker;

    /// <summary>Restores the workspace root + active thconfig (#9) and last session's files.</summary>
    private void RestoreSession() => _sessionRestored = RestoreSessionAsync(_settings?.Current);

    private Task? _sessionRestored;

    /// <summary>Completes when the last session's workspace and tabs are restored.</summary>
    internal Task SessionRestored => _sessionRestored ?? Task.CompletedTask;

    /// <summary>
    /// Opens the files passed on the command line (file association, "Open with"), once the
    /// previous session is restored. The first <c>.thconfig</c> among them becomes the active
    /// configuration, so Compile builds it rather than the configuration restored from last time;
    /// it only opens as a tab when it cannot be loaded. Every other file opens as a tab.
    /// </summary>
    public async Task OpenStartupFilesAsync(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0) return;
        // Restoring sets the last session's active thconfig; activating ours first would lose to it.
        try { if (_sessionRestored is { } restore) await restore.ConfigureAwait(true); }
        catch { /* a failed restore still lets the files open */ }

        bool activated = false;
        foreach (var path in paths)
        {
            try
            {
                if (!activated && IsThconfigPath(path))
                {
                    activated = await _documents.ActivateThconfigAsync(path,
                        new ThconfigActivation(OpenInEditor: true)).ConfigureAwait(true);
                    if (activated) continue;
                }
                await _documents.OpenFileAsync(path).ConfigureAwait(true);
            }
            catch (Exception ex) { _log?.Warning($"Failed to open '{path}': {ex.Message}"); }
        }
    }

    private static bool IsThconfigPath(string path)
    {
        var ext = System.IO.Path.GetExtension(path);
        return ext.Length == 0
            ? string.Equals(System.IO.Path.GetFileName(path), "thconfig", StringComparison.OrdinalIgnoreCase)
            : ext.Equals(".thconfig", StringComparison.OrdinalIgnoreCase)
              || ext.Equals(".thc", StringComparison.OrdinalIgnoreCase);
    }

    private async Task RestoreSessionAsync(AppSettings? s)
    {
        var files = s is { RestoreSessionOnStartup: true } ? s.LastSessionFiles : Array.Empty<string>();
        bool anyToLoad = (_session is not null && !string.IsNullOrEmpty(s?.LastWorkspaceRoot))
                         || files.Any(System.IO.File.Exists);

        // Keep the loading overlay/spinner on top for the WHOLE restore — including the (often
        // slow on big projects) workspace-graph build — not just the file reopen loop (#1/#14).
        if (anyToLoad) OnUiThread(() => IsLoading = true);
        try
        {
            // Re-establish the single-root workspace from last shutdown (#9).
            if (_session is not null && s is not null)
            {
                try
                {
                    if (!string.IsNullOrEmpty(s.LastWorkspaceRoot) && System.IO.Directory.Exists(s.LastWorkspaceRoot))
                        await _session.SetRootAsync(s.LastWorkspaceRoot).ConfigureAwait(true);
                    // SetRootAsync usually auto-picks this same config already; loading it again would
                    // build the whole project a second time on every start.
                    if (!string.IsNullOrEmpty(s.LastActiveThconfig) && System.IO.File.Exists(s.LastActiveThconfig)
                        && !(_session.ActiveThconfig is { } active && Therion.Workspace.Editing.FilePaths.Same(active.FullPath, s.LastActiveThconfig)))
                        await _session.SetActiveThconfigAsync(s.LastActiveThconfig).ConfigureAwait(true);
                }
                catch { /* fall through to file/sample restore */ }
            }

            // Reopen last-session files, but stop once the configured time budget is exceeded so a
            // huge project stays launchable; the remaining files can be opened manually (#1).
            // The whole loop runs as ONE batch: tabs are created without being activated, so the
            // per-document tool fan-out (live preview, outline, explorer, analytics, …) and the
            // recent-files settings write happen once at the end instead of once per file.
            // The tabs open without reading their files: only the one activated at the end loads
            // now, each other one when it is first activated or shown.
            int timeoutSec = s?.StartupLoadTimeoutSeconds ?? 20;
            var pending = files.Where(System.IO.File.Exists).ToList();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            int loaded = 0;
            using (_documents.BeginBatchOpen())
            {
                foreach (var path in pending)
                {
                    if (timeoutSec > 0 && sw.Elapsed.TotalSeconds > timeoutSec)
                    {
                        _log?.Warning(
                            $"Startup file loading exceeded {timeoutSec}s — skipped {pending.Count - loaded} remaining " +
                            $"file(s). Open them manually, or raise the limit in Settings ▸ Performance.");
                        break;
                    }
                    // Each open swaps the file into its saved tab slot (dock/float/order) when a
                    // restore placeholder is holding it; otherwise it lands in the main well.
                    try
                    {
                        await _documents.OpenFileDeferredAsync(path).ConfigureAwait(true); loaded++;
                        // restore the caret offset so the tab reopens where it was left.
                        if (s?.SessionCaretOffsets is { } carets && carets.TryGetValue(path, out var off) && off > 0 &&
                            _documents.Documents.FirstOrDefault(d => FilePaths.Comparer.Equals(d.FilePath, path)) is { } reopened)
                            reopened.SavedCaretOffset = off;
                    }
                    catch (Exception ex) { _log?.Warning($"Failed to load '{path}': {ex.Message}"); }
                }
            }
            if (loaded > 0) _log?.Info($"Restored {loaded} file(s) from the last session.");
        }
        finally { if (anyToLoad) OnUiThread(() => IsLoading = false); }

        // Drop any restore placeholders whose file wasn't reopened (deleted on disk, or
        // session-restore disabled) so no blank "ghost" tab remains. Posted at Background
        // priority so it runs AFTER the queued per-file OpenDocument swaps (which marshal
        // onto the UI thread), never before them. Startup intentionally shows no sample
        // document when nothing is restored (task 5).
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () => _factory.RemoveUnresolvedPlaceholders(),
            Avalonia.Threading.DispatcherPriority.Background);

        // re-create the floated tool/document windows from the last session. Posted at
        // Background priority AFTER the placeholder removal above (same priority = FIFO), so the
        // restored documents already exist and can be resolved by id and floated.
        // SAFE MODE — after a crash, skip the float-window restore so a bad saved layout
        // can't bring the app down on relaunch.
        if (_crashRecovery is not { PreviousRunCrashed: true })
            Avalonia.Threading.Dispatcher.UIThread.Post(
                () => _factory.RestoreFloatWindows(_layout?.Current.FloatWindows),
                Avalonia.Threading.DispatcherPriority.Background);
        else
        {
            // Nothing is restored, but autosave must now capture the live tree rather than keep
            // writing back the saved (skipped) profile.
            _factory.RestoreFloatWindows(null);
            _log?.Warning("Started in safe mode after an unclean shutdown — floated-window layout was not restored.");
        }

        // Show the Welcome start page when nothing was restored (and the option is on). Posted at
        // Background priority AFTER the placeholder/float restore above so the document count is final.
        Avalonia.Threading.Dispatcher.UIThread.Post(
            MaybeShowWelcomeOnStartup, Avalonia.Threading.DispatcherPriority.Background);

        // offer to recover unsaved buffers left by a crashed run.
        OfferCrashRecovery();
        ReportUnreadableStateFiles();
    }

    /// <summary>
    /// Says so when settings, bookmarks or shortcuts could not be read at launch: the defaults are in
    /// use, and the unreadable file was kept beside the original rather than silently replaced.
    /// </summary>
    private void ReportUnreadableStateFiles()
    {
        var kept = UnreadableStateFile.TakeKept();
        if (kept.Count == 0) return;
        _notifications.Warning(Tr.Get("Notif_StateUnreadableTitle"),
            string.Format(CultureInfo.CurrentCulture, Tr.Get("Notif_StateUnreadableMsg"), string.Join(", ", kept)));
    }

    /// <summary>Opens the Welcome start page at launch when no files/workspace were restored (#).</summary>
    private void MaybeShowWelcomeOnStartup()
    {
        if (_settings?.Current.ShowWelcomeOnStartup != true) return;
        bool nothingRestored = _documents.Documents.Count == 0 && string.IsNullOrEmpty(_session?.RootPath);
        if (nothingRestored) _factory.ShowToolInDocuments(WelcomeTool);
    }

    /// <summary>The crash-recovery offer pinned above the editor area.</summary>
    public RecoveryBannerViewModel RecoveryBanner { get; } = new();

    /// <summary>if a crashed run left unsaved buffers, offer them in the banner (the toast and bell repeat it).</summary>
    private void OfferCrashRecovery()
    {
        if (_crashRecovery is null) return;
        var recoverable = _crashRecovery.GetRecoverable();
        if (recoverable.Count == 0) return;
        // The copies stay (a clean exit keeps them) until the user restores or discards them. The toast and
        // its history entry stay clickable; they answer through the banner, so only the first answer counts.
        OnUiThread(() =>
        {
            RecoveryBanner.Offer(recoverable.Select(b => b.OriginalPath).ToList(),
                () => RecoverBuffersAsync(recoverable), () => _crashRecovery?.ClearRecovery());
            _notifications.Post(new AppNotification(
                Tr.Get("Notif_RecoveredTitle"),
                Tr.Plural("Notif_RecoveredMsg", recoverable.Count),
                NotificationKind.Warning,
                Tr.Get("Notif_Restore"), () => _ = RecoveryBanner.RestoreCommand.ExecuteAsync(null),
                Tr.Get("Notif_DiscardRecovered"), () => _ = RecoveryBanner.DiscardCommand.ExecuteAsync(null)));
        });
    }

    /// <summary>Writes the unsaved editor buffers to the crash-recovery folder now (the periodic autosave
    /// and the steps that could hang or crash, such as a layout swap).</summary>
    public void SaveRecoveryBuffers()
    {
        if (_crashRecovery is null) return;
        var dirty = new System.Collections.Generic.List<(string, string)>();
        foreach (var d in _documents.Documents)
            if (d.IsDirty && !string.IsNullOrEmpty(d.FilePath))
                dirty.Add((d.FilePath, d.DocumentText));
        _crashRecovery.SaveBuffers(dirty);
    }

    private async Task RecoverBuffersAsync(System.Collections.Generic.IReadOnlyList<RecoveredBuffer> buffers)
    {
        int recovered = 0;
        foreach (var b in buffers)
        {
            try
            {
                // The editor reopens dirty with the unsaved work, ready to save — over the file when it
                // still opens, on its own when it does not.
                await _documents.OpenRecoveredAsync(b.OriginalPath, b.Text).ConfigureAwait(true);
                recovered++;
            }
            catch (Exception ex) { _log?.Warning($"Failed to recover '{b.OriginalPath}': {ex.Message}"); }
        }
        // The reopened buffers are dirty, so the periodic recovery save writes them back. Delete the old
        // copies only when every one is open again: one that is not keeps its file in the recovery folder.
        if (recovered == buffers.Count) _crashRecovery?.ClearRecovery();
        StatusText = $"Recovered {recovered} unsaved file(s).";
    }

    /// <summary>Records the open files + workspace root/active thconfig for next launch (#9).</summary>
    public void PersistSession()
    {
        if (_settings is null) return;
        var paths = new System.Collections.Generic.List<string>();
        // also remember each tab's caret offset so it restores where the user left off.
        var carets = new System.Collections.Generic.Dictionary<string, int>(FilePaths.Comparer);
        foreach (var doc in _documents.Documents)
        {
            if (string.IsNullOrEmpty(doc.FilePath) || !System.IO.File.Exists(doc.FilePath)) continue;
            paths.Add(doc.FilePath);
            if (doc.SavedCaretOffset > 0) carets[doc.FilePath] = doc.SavedCaretOffset;
        }
        try
        {
            _settings.Update(st => st with
            {
                LastSessionFiles = paths,
                SessionCaretOffsets = carets,
                LastWorkspaceRoot = _session?.RootPath,
                LastActiveThconfig = _session?.ActiveThconfig?.FullPath,
            });
        }
        catch { /* best-effort */ }
    }

    // ---- recent files (#8) --------------------------------------------------
    /// <summary>Raised when the persisted recent-files list changes so the menu can rebuild.</summary>
    public event EventHandler? RecentFilesChanged;
    /// <summary>Recently-opened files, most-recent first (persisted across launches, #8).</summary>
    public IReadOnlyList<string> RecentFiles => _settings?.Current.RecentFiles ?? Array.Empty<string>();
    /// <summary>Pinned recent files.</summary>
    public IReadOnlyList<string> PinnedRecentFiles => _settings?.Current.PinnedRecentFiles ?? Array.Empty<string>();
    /// <summary>Recently-opened working directories, most-recent first (File ▸ Recent Directories).</summary>
    public IReadOnlyList<string> RecentDirectories => _settings?.Current.RecentDirectories ?? Array.Empty<string>();

    /// <summary>pin a recent file so it stays at the top and survives "Clear Recent".</summary>
    [RelayCommand]
    private void PinRecent(string? path)
    {
        if (_settings is null || string.IsNullOrEmpty(path)) return;
        if (_settings.Current.PinnedRecentFiles.Contains(path, FilePaths.Comparer)) return;
        _settings.Update(s => s.PinnedRecentFiles.Contains(path, FilePaths.Comparer)
            ? s
            : s with { PinnedRecentFiles = new List<string>(s.PinnedRecentFiles) { path } });
    }

    /// <summary>unpin a previously-pinned recent file.</summary>
    [RelayCommand]
    private void UnpinRecent(string? path)
    {
        if (_settings is null || string.IsNullOrEmpty(path)) return;
        if (!_settings.Current.PinnedRecentFiles.Contains(path, FilePaths.Comparer)) return;
        _settings.Update(s => s with
        {
            PinnedRecentFiles = s.PinnedRecentFiles.Where(p => !FilePaths.Comparer.Equals(p, path)).ToList(),
        });
    }

    /// <summary>clears the (unpinned) recent-files list.</summary>
    [RelayCommand]
    private void ClearRecent()
    {
        if (_settings is null) return;
        _settings.Update(st => st with { RecentFiles = Array.Empty<string>() });
    }

    /// <summary>Opens a directory from the File ▸ Recent Directories submenu as the workspace folder.</summary>
    [RelayCommand]
    private async Task OpenRecentDirectory(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        if (!System.IO.Directory.Exists(path)) { StatusText = $"Folder not found: {path}"; return; }
        try { await _documents.OpenFolderAsync(path).ConfigureAwait(true); StatusText = _documents.CurrentPath ?? path; }
        catch (Exception ex) { StatusText = ex.Message; }
    }

    /// <summary>Clears the recent-directories list.</summary>
    [RelayCommand]
    private void ClearRecentDirectories()
    {
        if (_settings is null) return;
        _settings.Update(st => st with { RecentDirectories = Array.Empty<string>() });
    }

    /// <summary>reopen the most-recently-closed tab (Ctrl+Shift+T).</summary>
    [RelayCommand]
    private async Task ReopenClosedTab()
    {
        try
        {
            if (!await _documents.ReopenLastClosedAsync().ConfigureAwait(true))
                StatusText = "No recently-closed tab to reopen.";
        }
        catch (Exception ex) { StatusText = ex.Message; }
    }

    [RelayCommand]
    private async Task OpenRecent(string? path)
    {
        if (string.IsNullOrEmpty(path)) return;
        if (!System.IO.File.Exists(path)) { StatusText = $"File not found: {path}"; return; }
        try { await _documents.OpenFileAsync(path).ConfigureAwait(true); StatusText = path; }
        catch (Exception ex) { StatusText = ex.Message; }
    }

    [RelayCommand]
    private async Task OpenFileAsync()
    {
        if (_picker is null) return;
        var path = await _picker.PickOpenFileAsync(MenuFileOpenFile).ConfigureAwait(true);
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            await _documents.OpenFileAsync(path).ConfigureAwait(true);
            StatusText = path;
        }
        catch (Exception ex) { StatusText = ex.Message; }
    }

    /// <summary>Command-palette / Welcome "New File" entry.</summary>
    [RelayCommand]
    private Task NewFile() => NewFileAsync();

    /// <summary>Welcome page "New File": pick a save location, create the empty file, open it.</summary>
    private Task NewFileAsync()
    {
        RequestNewFile(null);
        return Task.CompletedTask;
    }

    /// <summary>The project's tasks (Tools ▸ Tasks, the palette), or null without the service.</summary>
    public ITaskRunnerService? Tasks { get; }

    /// <summary>Raised to open the batch build window, optionally preselecting entries.</summary>
    public event EventHandler<IReadOnlyList<string>?>? BatchBuildRequested;

    /// <summary>Build several thconfigs (and export targets) in one go.</summary>
    [RelayCommand]
    private void BatchBuild() => BatchBuildRequested?.Invoke(this, null);

    /// <summary>Whether the project's incoming folder is watched (Tools ▸ Watch the incoming folder).</summary>
    public bool WatchIncoming => AppServices.Provider.GetService(typeof(IIncomingFolderService)) is IIncomingFolderService { IsEnabled: true };

    [RelayCommand]
    private void ToggleWatchIncoming()
    {
        if (AppServices.Provider.GetService(typeof(IIncomingFolderService)) is not IIncomingFolderService s) return;
        var before = s.Folder;
        if (s.SetEnabled(!s.IsEnabled) is { } problem) { _notifications.Warning(Tr.Get("Incoming_Title"), problem); return; }
        OnPropertyChanged(nameof(WatchIncoming));
        if ((s.Folder ?? before) is { } folder) _notifications.Info(Tr.Get("Incoming_Title"), string.Format(Tr.Get(s.IsEnabled ? "Incoming_On" : "Incoming_Off"), folder));
    }

    /// <summary>Called when the incoming service changes (project switch): the menu check follows.</summary>
    public void RefreshWatchIncoming() => OnUiThread(() => OnPropertyChanged(nameof(WatchIncoming)));

    /// <summary>Raised to open Tools ▸ Add unreferenced scraps to maps.</summary>
    public event EventHandler? SyncMapsRequested;
    [RelayCommand] private void SyncMaps() => SyncMapsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Raised to open Tools ▸ Suggest equates.</summary>
    public event EventHandler? SuggestEquatesRequested;
    [RelayCommand] private void SuggestEquates() => SuggestEquatesRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Raised to run Tools ▸ Format all files.</summary>
    public event EventHandler? FormatAllRequested;
    [RelayCommand] private void FormatAll() => FormatAllRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Raised to open Tools ▸ Normalise project.</summary>
    public event EventHandler? NormalizeProjectRequested;
    [RelayCommand] private void NormalizeProject() => NormalizeProjectRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Raised to open Tools ▸ Renumber stations.</summary>
    public event EventHandler? RenumberStationsRequested;
    [RelayCommand] private void RenumberStations() => RenumberStationsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Raised to open Tools ▸ Export as a single .th file (the view shows the options); carries a name for the file.</summary>
    public event EventHandler<string>? ExportSingleThRequested;

    /// <summary>Tools ▸ Export as a single .th file: asks the view for the options.</summary>
    [RelayCommand]
    private void ExportSingleTh()
    {
        if (_session?.ActiveThconfig?.FullPath is not { } entry)
        {
            _notifications.Info(Tr.Get("Flatten_Title"), Tr.Get("Flatten_NoProject"));
            return;
        }
        ExportSingleThRequested?.Invoke(this, SingleThName(entry));
    }

    /// <summary>A name for the merged file: the configuration's, or its folder's for a plain <c>thconfig</c>.</summary>
    private static string SingleThName(string entry)
    {
        var stem = System.IO.Path.GetFileNameWithoutExtension(entry);
        if (stem.Equals("thconfig", StringComparison.OrdinalIgnoreCase))
            stem = System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(entry)) ?? stem;
        return Therion.Workspace.Import.ScaffoldValueRules.SafeSurveyName(stem);
    }

    /// <summary>
    /// Merges the open project into one .th with <paramref name="options"/>: picks the file, merges from
    /// the editor's text where a file is open (unsaved edits included), writes and opens the result.
    /// </summary>
    public async Task ExportSingleThAsync(Therion.Workspace.Flatten.FlattenOptions options, bool writeStationNames)
    {
        if (_picker is null || _session?.ActiveThconfig?.FullPath is not { } entry) return;
        var outPath = await _picker.PickSaveFileAsync(Tr.Get("Flatten_SaveTitle"),
            (options.SurveyName ?? SingleThName(entry)) + ".th", System.IO.Path.GetDirectoryName(entry)).ConfigureAwait(true);
        if (string.IsNullOrEmpty(outPath)) return;
        try
        {
            // The editor's buffers, read here on the UI thread; the merge runs off it. A tab not
            // loaded yet is read from disk with the other files.
            var open = _documents.Documents
                .Where(d => !string.IsNullOrEmpty(d.FilePath) && d.IsLoaded)
                .GroupBy(d => System.IO.Path.GetFullPath(d.FilePath), Therion.Workspace.Editing.FilePaths.Comparer)
                .ToDictionary(g => g.Key, g => g.First().DocumentText, Therion.Workspace.Editing.FilePaths.Comparer);
            var disk = Therion.Workspace.Flatten.FlattenFileSource.Disk;
            var files = new Therion.Workspace.Flatten.FlattenFileSource(
                path => open.TryGetValue(path, out var text) ? text : disk.ReadText(path),
                path => open.ContainsKey(path) || disk.Exists(path));
            var result = await Task.Run(() => Therion.Workspace.Flatten.SurveyFlattener.Flatten(entry, options, files)).ConfigureAwait(true);

            using (FileChanges.Track(outPath, FileChangeCause.Export))
                await System.IO.File.WriteAllTextAsync(outPath, result.Text, new System.Text.UTF8Encoding(false)).ConfigureAwait(true);
            if (writeStationNames)
                await System.IO.File.WriteAllTextAsync(System.IO.Path.ChangeExtension(outPath, ".names.csv"), result.StationNamesCsv(),
                    new System.Text.UTF8Encoding(false)).ConfigureAwait(true);
            await _documents.OpenFileAsync(outPath).ConfigureAwait(true);

            var s = result.Statistics;
            var fileName = System.IO.Path.GetFileName(outPath);
            var problems = result.Diagnostics.Where(d => d.Severity >= Therion.Core.DiagnosticSeverity.Warning).ToList();
            if (problems.Count == 0)
            {
                StatusText = string.Format(System.Globalization.CultureInfo.CurrentCulture, Tr.Get("Flatten_Done"),
                    fileName, s.Shots, s.SplaysKept, s.SplaysDropped, s.Stations, s.Centrelines, s.Files);
                _notifications.Success(Tr.Get("Flatten_Title"), StatusText);
            }
            else
            {
                foreach (var d in problems) _log?.Warning($"Single .th export: {d.Message} ({d.Span})");
                StatusText = string.Format(System.Globalization.CultureInfo.CurrentCulture, Tr.Get("Flatten_DoneWithProblems"),
                    fileName, problems.Count, problems[0].Message);
                if (result.HasErrors) _notifications.Error(Tr.Get("Flatten_Title"), StatusText);
                else _notifications.Warning(Tr.Get("Flatten_Title"), StatusText);
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
        {
            StatusText = ex.Message;
            _log?.Warning($"Single .th export failed: {ex.Message}");
            _notifications.Error(Tr.Get("Flatten_Failed"), ex.Message);
        }
    }

    /// <summary>Raised to open Tools ▸ New trip… in the view.</summary>
    public event EventHandler? NewTripRequested;

    /// <summary>Start a new trip file tied into the project.</summary>
    [RelayCommand]
    private void NewTrip() => NewTripRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Raised to open File ▸ New from Template… in the view.</summary>
    public event EventHandler? NewProjectRequested;

    /// <summary>Create a new project folder from a project template.</summary>
    [RelayCommand]
    private void NewProject() => NewProjectRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Raised to open File ▸ New File… in the view; the argument is a folder to start in, or null.</summary>
    public event EventHandler<string?>? NewFileRequested;

    /// <summary>Opens the New File dialog (the Workspace Explorer passes the folder it was invoked on).</summary>
    public void RequestNewFile(string? folder) => NewFileRequested?.Invoke(this, folder);

    [RelayCommand]
    private async Task OpenThconfig()
    {
        if (_picker is null) return;
        var path = await _picker.PickOpenThconfigAsync(MenuFileOpenThconfig).ConfigureAwait(true);
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            // Open the thconfig and make it the active project configuration in one step.
            await _documents.ActivateThconfigAsync(path, new ThconfigActivation(OpenInEditor: true)).ConfigureAwait(true);
            StatusText = path;
        }
        catch (Exception ex) { StatusText = ex.Message; }
    }

    [RelayCommand]
    private async Task OpenFolderAsync()
    {
        if (_picker is null) return;
        var folder = await _picker.PickOpenFolderAsync(MenuFileOpenFolder).ConfigureAwait(true);
        if (string.IsNullOrEmpty(folder)) return;
        try
        {
            await _documents.OpenFolderAsync(folder).ConfigureAwait(true);
            StatusText = _documents.CurrentPath ?? folder;
        }
        catch (Exception ex) { StatusText = ex.Message; }
    }

    // ───────── Tools: import / GIS export / surface / scaffold ─────────

    /// <summary>import a Survex (.svx) or Compass (.dat) file → a new .th.</summary>
    [RelayCommand]
    private async Task ImportSurvey()
    {
        if (_picker is null) return;
        var src = await _picker.PickOpenFileAsync("Import Survex (.svx) or Compass (.dat)").ConfigureAwait(true);
        if (string.IsNullOrEmpty(src)) return;
        await ImportSurveyFromPathAsync(src).ConfigureAwait(true);
    }

    /// <summary>Converts a Survex/Compass file to Therion, asking where to save it; returns the new file or null.</summary>
    public async Task<string?> ImportSurveyFromPathAsync(string src)
    {
        if (_picker is null) return null;
        try
        {
            var text = Therion.Syntax.EncodingResolver.ReadAllText(src);
            // .svx and anything unrecognised → Survex, as before; .csv/.tsv are shot tables.
            if (!SurveyImport.TryResolveFormat(null, src, out var format, out _) || format == SurveyImportFormat.Gpx) format = SurveyImportFormat.Survex;
            var issues = new List<ShotIssue>();
            var th = SurveyImport.Translate(format, text, ScaffoldValueRules.SafeSurveyName(System.IO.Path.GetFileNameWithoutExtension(src)), issues: issues);
            if (string.IsNullOrWhiteSpace(th)) throw new InvalidOperationException(Tr.Get("ShotIssue_NoShots"));
            if (issues.Count > 0)
                _notifications.Warning(Tr.Get("PasteShots_Title"), string.Join("\n", issues.Take(5).Select(PasteShotsViewModel.Describe)) + (issues.Count > 5 ? "\n…" : ""));
            var suggested = System.IO.Path.GetFileNameWithoutExtension(src) + ".th";
            var outPath = await _picker.PickSaveFileAsync("Save imported Therion file", suggested).ConfigureAwait(true);
            if (string.IsNullOrEmpty(outPath)) return null;
            await CommitRawImportAsync(src).ConfigureAwait(true);
            using (FileChanges.Track(outPath, FileChangeCause.Import))
                System.IO.File.WriteAllText(outPath, th);
            await _documents.OpenFileAsync(outPath).ConfigureAwait(true);
            StatusText = $"Imported {System.IO.Path.GetFileName(src)} → {System.IO.Path.GetFileName(outPath)}";
            return outPath;
        }
        catch (Exception ex) { StatusText = ex.Message; _log?.Warning($"Import failed: {ex.Message}"); _notifications.Error(Tr.Get("Notif_ImportFailed"), ex.Message); return null; }
    }

    /// <summary>
    /// In a git project (with raw import commits on, the default): the received file is committed as it
    /// arrived before the import writes survey files. A file outside the repository is left alone.
    /// </summary>
    public Task CommitRawImportAsync(string src)
    {
        IGitSyncService? sync;
        try { sync = AppServices.Provider.GetService(typeof(IGitSyncService)) as IGitSyncService; }
        catch (InvalidOperationException) { return Task.CompletedTask; }   // no services (tests, design time)
        return sync?.CommitRawImportAsync([src]) ?? Task.CompletedTask;
    }

    /// <summary>export entrances / fixed points in the project CRS. Format via CommandParameter.</summary>
    [RelayCommand]
    private async Task ExportGis(string? format)
    {
        if (_picker is null) return;
        var model = _documents.Workspace;
        if (model is null || model.PerFile.Count == 0) { StatusText = "No project open to export."; return; }
        var fmt = (format ?? "csv").ToLowerInvariant() switch
        {
            "kml" => GisFormat.Kml,
            "gpx" => GisFormat.Gpx,
            "geojson" => GisFormat.GeoJson,
            _ => GisFormat.Csv,
        };
        try
        {
            var text = GisExport.Export(model, fmt);
            var suggested = "entrances" + GisExport.FileExtension(fmt);
            var outPath = await _picker.PickSaveFileAsync("Export entrances / fixed points", suggested).ConfigureAwait(true);
            if (string.IsNullOrEmpty(outPath)) return;
            using (FileChanges.Track(outPath, FileChangeCause.Export))
                System.IO.File.WriteAllText(outPath, text);
            StatusText = $"Exported {GisExport.CollectPoints(model).Count} point(s) → {System.IO.Path.GetFileName(outPath)}";
        }
        catch (Exception ex) { StatusText = ex.Message; _log?.Warning($"GIS export failed: {ex.Message}"); _notifications.Error(Tr.Get("Notif_GisExportFailed"), ex.Message); }
    }

    /// <summary>export the stations or shots table to CSV / Markdown / HTML / LaTeX.
    /// CommandParameter is "&lt;which&gt;|&lt;format&gt;", e.g. "shots|html".</summary>
    [RelayCommand]
    private async Task ExportTable(string? spec)
    {
        if (_picker is null) return;
        var model = _documents.Workspace;
        if (model is null || model.PerFile.Count == 0) { StatusText = "No project open to export."; return; }

        var parts = (spec ?? "shots|csv").Split('|');
        var which = parts[0].ToLowerInvariant();
        var format = (parts.Length > 1 ? parts[1] : "csv").ToLowerInvariant();

        var (headers, rows) = which == "stations"
            ? Therion.Semantics.SurveyTables.StationsTable(model)
            : Therion.Semantics.SurveyTables.ShotsTable(model);

        var (text, ext) = format switch
        {
            "markdown" => (DataExport.ToMarkdown(headers, rows), ".md"),
            "html"     => (HtmlDocument($"{which} table", DataExport.ToHtml(headers, rows)), ".html"),
            "latex"    => (DataExport.ToLatex(headers, rows), ".tex"),
            _          => (DataExport.ToCsv(headers, rows), ".csv"),
        };
        try
        {
            var outPath = await _picker.PickSaveFileAsync($"Export {which} table", which + ext).ConfigureAwait(true);
            if (string.IsNullOrEmpty(outPath)) return;
            using (FileChanges.Track(outPath, FileChangeCause.Export))
                System.IO.File.WriteAllText(outPath, text);
            StatusText = $"Exported {rows.Count} {which} row(s) → {System.IO.Path.GetFileName(outPath)}";
        }
        catch (Exception ex) { StatusText = ex.Message; _log?.Warning($"Table export failed: {ex.Message}"); _notifications.Error(Tr.Get("Notif_TableExportFailed"), ex.Message); }
    }

    /// <summary>import GPX waypoints/track points → a Therion survey of fixed stations.</summary>
    [RelayCommand]
    private async Task ImportGpx()
    {
        if (_picker is null) return;
        var src = await _picker.PickOpenFileAsync("Import GPX waypoints").ConfigureAwait(true);
        if (string.IsNullOrEmpty(src)) return;
        await ImportGpxFromPathAsync(src).ConfigureAwait(true);
    }

    /// <summary>Turns GPX waypoints into a fixed-stations Therion file, asking where to save it.</summary>
    public async Task ImportGpxFromPathAsync(string src)
    {
        if (_picker is null) return;
        try
        {
            var name = System.IO.Path.GetFileNameWithoutExtension(src);
            var th = Therion.Workspace.Import.GpxImporter.ToTherion(System.IO.File.ReadAllText(src), name);
            var outPath = await _picker.PickSaveFileAsync("Save fixed-stations Therion file", name + "_gps.th").ConfigureAwait(true);
            if (string.IsNullOrEmpty(outPath)) return;
            await CommitRawImportAsync(src).ConfigureAwait(true);
            using (FileChanges.Track(outPath, FileChangeCause.Import))
                System.IO.File.WriteAllText(outPath, th);
            await _documents.OpenFileAsync(outPath).ConfigureAwait(true);
            StatusText = $"Imported GPX → {System.IO.Path.GetFileName(outPath)}";
        }
        catch (Exception ex) { StatusText = ex.Message; _log?.Warning($"GPX import failed: {ex.Message}"); _notifications.Error(Tr.Get("Notif_GpxImportFailed"), ex.Message); }
    }

    /// <summary>generate a one-click HTML survey report and open it.</summary>
    [RelayCommand]
    private async Task GenerateReport()
    {
        if (_picker is null) return;
        var model = _documents.Workspace;
        if (model is null || model.PerFile.Count == 0) { StatusText = "No project open to report on."; return; }

        var name = _session?.ActiveThconfig is { } a
            ? System.IO.Path.GetFileNameWithoutExtension(a.FullPath)
            : "survey";
        try
        {
            var html = Therion.Semantics.SurveyReport.BuildHtml(model, name);
            var outPath = await _picker.PickSaveFileAsync("Save survey report", name + "-report.html").ConfigureAwait(true);
            if (string.IsNullOrEmpty(outPath)) return;
            using (FileChanges.Track(outPath, FileChangeCause.Export))
                System.IO.File.WriteAllText(outPath, html);
            StatusText = $"Report written → {System.IO.Path.GetFileName(outPath)}";
            try { (AppServices.Provider.GetService(typeof(Therion.Build.IShellOpener)) as Therion.Build.IShellOpener)?.Open(outPath); }
            catch { /* opening is best-effort */ }
        }
        catch (Exception ex) { StatusText = ex.Message; _log?.Warning($"Report failed: {ex.Message}"); _notifications.Error(Tr.Get("Notif_ReportFailed"), ex.Message); }
    }

    /// <summary>Wraps an HTML table fragment in a minimal standalone document.</summary>
    private static string HtmlDocument(string title, string bodyHtml) =>
        $"<!doctype html>\n<html><head><meta charset=\"utf-8\"><title>{System.Net.WebUtility.HtmlEncode(title)}</title>\n" +
        "<style>body{font-family:sans-serif}table{border-collapse:collapse}th,td{border:1px solid #ccc;padding:3px 8px;text-align:left}</style>\n" +
        $"</head><body>\n<h2>{System.Net.WebUtility.HtmlEncode(title)}</h2>\n{bodyHtml}</body></html>\n";

    /// <summary>convert an ESRI ASCII grid (.asc) into a Therion surface .th.</summary>
    [RelayCommand]
    private async Task ImportDemSurface()
    {
        if (_picker is null) return;
        var src = await _picker.PickOpenFileAsync("Import DEM (ESRI ASCII .asc) as surface").ConfigureAwait(true);
        if (string.IsNullOrEmpty(src)) return;
        try
        {
            var surface = SurfaceFromDem.FromEsriAscii(System.IO.File.ReadAllText(src));
            var th = $"survey {System.IO.Path.GetFileNameWithoutExtension(src)}_surface\n{surface}endsurvey\n";
            var suggested = System.IO.Path.GetFileNameWithoutExtension(src) + "_surface.th";
            var outPath = await _picker.PickSaveFileAsync("Save Therion surface file", suggested).ConfigureAwait(true);
            if (string.IsNullOrEmpty(outPath)) return;
            using (FileChanges.Track(outPath, FileChangeCause.Import))
                System.IO.File.WriteAllText(outPath, th);
            await _documents.OpenFileAsync(outPath).ConfigureAwait(true);
            StatusText = $"Generated surface from {System.IO.Path.GetFileName(src)}";
        }
        catch (Exception ex) { StatusText = ex.Message; _log?.Warning($"DEM import failed: {ex.Message}"); _notifications.Error(Tr.Get("Notif_DemImportFailed"), ex.Message); }
    }

    /// <summary>scaffold a new .th2 scrap stub; the scrap id is taken from the chosen filename.</summary>
    [RelayCommand]
    private async Task NewScrapScaffold()
    {
        if (_picker is null) return;
        var outPath = await _picker.PickSaveFileAsync("Create new .th2 scrap", "scrap1.th2").ConfigureAwait(true);
        if (string.IsNullOrEmpty(outPath)) return;
        try
        {
            var id = System.IO.Path.GetFileNameWithoutExtension(outPath);
            using (FileChanges.Track(outPath, FileChangeCause.Import))
                System.IO.File.WriteAllText(outPath, Th2Scaffold.NewScrap(id));
            await _documents.OpenFileAsync(outPath).ConfigureAwait(true);
            var inputLine = Th2Scaffold.InputLine(System.IO.Path.GetFileName(outPath));
            ClipboardHelper.SetText(inputLine);
            StatusText = $"Created scrap '{id}'. Copied '{inputLine}' to clipboard — paste it into your .th.";
        }
        catch (Exception ex) { StatusText = ex.Message; _log?.Warning($"Scaffold failed: {ex.Message}"); _notifications.Error(Tr.Get("Notif_ScaffoldFailed"), ex.Message); }
    }

    /// <summary>Raised to run the "scaffold project from survey" flow in the view (it owns the dialog +
    /// pickers). The argument is a mode: "active" to seed from the open editor file, else prompt for one.</summary>
    public event EventHandler<string?>? ScaffoldProjectRequested;

    /// <summary>Build a compilable Therion project (dirs + wrapper .th + thconfig) around a bare survey .th.</summary>
    [RelayCommand]
    private void ScaffoldProject(string? mode) => ScaffoldProjectRequested?.Invoke(this, mode);

    /// <summary>Opens the 3-D viewer panel and loads a .lox / .3d model into it (also from a background thread).</summary>
    public void ShowModelIn3DViewer(string path) => OnUiThread(() =>
    {
        if (!Model3DViewerEnabled)
        {
            _notifications.Info(Tr.Get("Notif_3DDisabledTitle"),
                Tr.Get("Notif_3DDisabledMsg"));
            return;
        }
        _factory.ShowTool(Model3DViewerTool);
        Model3DViewerTool.Viewer.LoadModel(path);
    });

    /// <summary>Raised to open the "Derive survey from 3-D model" dialog (the view owns the window).</summary>
    public event EventHandler? MeshSurveyRequested;

    /// <summary>Tools ▸ Derive Survey from 3-D Model…</summary>
    [RelayCommand]
    private void MeshSurvey() => MeshSurveyRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Opens a file in the editor (for the dialogs that write a file and then show it).</summary>
    public Task OpenFileInEditorAsync(string path) => _documents.OpenFileAsync(path);

    /// <summary>Raised to show the local history of a file (the view owns the window).</summary>
    public event EventHandler<string>? LocalHistoryRequested;

    /// <summary>Raised to list the project's deleted and renamed files that local history still has.</summary>
    public event EventHandler? MissingFilesRequested;

    /// <summary>Local History of a file; without one, of the file being edited.</summary>
    [RelayCommand]
    private void LocalHistory(string? path)
    {
        if ((path ?? ActiveDocumentPath) is { Length: > 0 } p) LocalHistoryRequested?.Invoke(this, p);
    }

    [RelayCommand]
    private void MissingFiles() => MissingFilesRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>Raised to run "Link survey file" in the view (it owns the dialog and the pickers).</summary>
    public event EventHandler? LinkSurveyRequested;

    /// <summary>Link a standalone survey file into the project with generated input and equate lines.</summary>
    [RelayCommand]
    private void LinkSurvey() => LinkSurveyRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>The picker the scaffold flow uses to prompt for the source survey and target folder.</summary>
    public IStoragePicker? StoragePicker => _picker;

    /// <summary>The active editor file path, or null when nothing is open.</summary>
    public string? ActiveDocumentPath => _documents.Active?.FilePath;

    /// <summary>Materialises a scaffold plan on disk (create dirs, copy the source survey, write the
    /// wrapper .th + thconfig) and opens the thconfig. Returns false and reports on failure.</summary>
    public async Task<bool> RunScaffoldAsync(
        Therion.Workspace.Import.ScaffoldOptions options, string sourcePath, string targetRoot)
    {
        try
        {
            var plan = Therion.Workspace.Import.TopodroidProjectScaffold.BuildPlan(options);

            // Scaffolding into the survey's own directory would write the wrapper .th straight over
            // the survey (same base name), destroying the shots. Refuse before touching the disk.
            var clashes = Therion.Workspace.Import.TopodroidProjectScaffold
                .ConflictsWithSource(plan, targetRoot, sourcePath);
            if (clashes.Count > 0)
            {
                var msg = string.Format(Tr.Get("Notif_ScaffoldOverwritesSource"),
                    System.IO.Path.GetFileName(sourcePath));
                StatusText = msg;
                _log?.Warning($"Scaffold refused: {msg}");
                _notifications.Error(Tr.Get("Notif_ScaffoldFailed"), msg);
                return false;
            }

            // Scaffolding into an existing project would silently replace the user's thconfig,
            // wrapper .th or copied survey. Refuse and name the files instead.
            var existing = Therion.Workspace.Import.TopodroidProjectScaffold
                .ExistingTargets(plan, targetRoot, new[] { sourcePath });
            if (existing.Count > 0)
            {
                var msg = string.Format(Tr.Get("Notif_ScaffoldTargetsExist"), string.Join(", ", existing));
                StatusText = msg;
                _log?.Warning($"Scaffold refused: {msg}");
                _notifications.Error(Tr.Get("Notif_ScaffoldFailed"), msg);
                return false;
            }

            foreach (var dir in plan.Directories)
                System.IO.Directory.CreateDirectory(System.IO.Path.Combine(targetRoot, dir));

            var sourceDest = System.IO.Path.GetFullPath(
                System.IO.Path.Combine(targetRoot, plan.SourceCopyRelativePath));
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(sourceDest)!);
            // Guard against copying a file onto itself (e.g. scaffolding around a file already in place).
            if (!FilePaths.Comparer.Equals(System.IO.Path.GetFullPath(sourcePath), sourceDest))
                using (FileChanges.Track(sourceDest, FileChangeCause.Import))
                    System.IO.File.Copy(sourcePath, sourceDest, overwrite: true);

            foreach (var f in plan.Files)
            {
                var target = System.IO.Path.Combine(targetRoot, f.RelativePath);
                using (FileChanges.Track(target, FileChangeCause.Import)) System.IO.File.WriteAllText(target, f.Content);
            }

            var thconfigPath = System.IO.Path.Combine(targetRoot, plan.ThconfigRelativePath);
            await _documents.OpenFileAsync(thconfigPath).ConfigureAwait(true);
            StatusText = $"Scaffolded project → {thconfigPath}";
            _notifications.Success(Tr.Get("Notif_ScaffoldOkTitle"), thconfigPath);
            return true;
        }
        catch (Exception ex)
        {
            StatusText = ex.Message; _log?.Warning($"Scaffold failed: {ex.Message}");
            _notifications.Error(Tr.Get("Notif_ScaffoldFailed"), ex.Message);
            return false;
        }
    }

    [RelayCommand]
    private void Exit()
    {
        if (Avalonia.Application.Current?.ApplicationLifetime is
            Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime desktop)
        {
            // Close the main window rather than Shutdown(), which closes windows without letting them
            // cancel: the window's close guard asks about unsaved documents, and closing it ends the app.
            if (desktop.MainWindow is { } main) main.Close();
            else desktop.Shutdown();
        }
    }

    [RelayCommand] private void SwitchToEnglish()  => SetLanguage("en");
    [RelayCommand] private void SwitchToRomanian() => SetLanguage("ro");

    /// <summary>Applies a UI language and persists the choice for next launch (#9).</summary>
    public void SetLanguage(string culture)
    {
        _language.SetLanguage(culture);
        if (_settings is { } s && !string.Equals(s.Current.UiLanguage, culture, StringComparison.Ordinal))
            s.Update(st => st with { UiLanguage = culture });
    }

    // ---- layout controls (#16) ----------------------------------------------
    /// <summary>Rebuilds the default dock arrangement and re-opens the current documents into it.</summary>
    [RelayCommand]
    private void ResetLayout()
    {
        SaveRecoveryBuffers();   // a swap that hangs or crashes must not cost the unsaved edits
        _factory.CloseAllFloatWindows();   // the old tree's torn-off windows must not linger
        var layout = _factory.ResetToDefault();
        _factory.InitLayout(layout);
        Layout = layout;
        // The fresh layout has an empty document well — re-open the live documents into it, without
        // bringing each to the front (that would load every restored tab not shown yet).
        ReopenDocumentsIntoLayout();
    }

    // Re-adds the open documents to a fresh layout and brings the active one to the front again. The
    // well adopts the first one re-added as its tab in front; as a batch that does not activate (and
    // so load) it on the way.
    private void ReopenDocumentsIntoLayout()
    {
        var docs = _documents.Documents.ToList();
        using (_documents.BeginBatchOpen())
            foreach (var doc in docs)
                _factory.OpenDocument(doc, activate: false);
        if (_documents.Active is { } active) _factory.OpenDocument(active);
        else if (docs.Count > 0) _documents.SetActive(docs[0]);   // what the well's adoption used to do
    }

    // ---- View ▸ Layout: save / load / presets --------------------------------
    // All of these go through the same rebuild pipeline: construct a fresh tree from a
    // declarative LayoutProfile (which renders, unlike a deserialized Dock 12 tree), swap it
    // in, re-open the live documents, then re-create the float windows with live tear-offs.

    /// <summary>Swaps in the layout described by <paramref name="profile"/>.</summary>
    private void ApplyLayoutProfile(LayoutProfile profile)
    {
        SaveRecoveryBuffers();
        _factory.CloseAllFloatWindows();
        var layout = _factory.BuildFromProfile(profile);
        _factory.InitLayout(layout);
        Layout = layout;
        ReopenDocumentsIntoLayout();
        // Tear the profile's floated tools/documents off their home docks (live operation).
        _factory.RestoreFloatWindows(profile.FloatWindows);
    }

    /// <summary>View ▸ Layout ▸ Save Layout… — snapshots the full arrangement to a *.thlayout file.</summary>
    [RelayCommand]
    private async Task SaveLayoutAsAsync()
    {
        if (_picker is null) return;
        var path = await _picker.PickSaveLayoutAsync(
            Tr.Get("Pick_SaveLayoutTitle"), "my-layout" + LayoutProfileFile.Extension);
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            LayoutProfileFile.Save(path!, _factory.CaptureProfile());
            _notifications.Success(Tr.Get("Notif_LayoutSavedTitle"), path!);
        }
        catch (Exception ex)
        {
            _notifications.Error(Tr.Get("Notif_LayoutSaveFailed"), ex.Message);
        }
    }

    /// <summary>View ▸ Layout ▸ Load Layout… — applies a previously saved *.thlayout file.</summary>
    [RelayCommand]
    private async Task LoadLayoutFromFileAsync()
    {
        if (_picker is null) return;
        var path = await _picker.PickOpenLayoutAsync(Tr.Get("Pick_LoadLayoutTitle"));
        if (string.IsNullOrEmpty(path)) return;
        if (LayoutProfileFile.TryLoad(path!) is not { } profile)
        {
            _notifications.Error(Tr.Get("Notif_LayoutLoadFailed"), path!);
            return;
        }
        try
        {
            ApplyLayoutProfile(profile);
        }
        catch (Exception ex)
        {
            _log?.Warning($"Layout file could not be applied: {ex.Message}");
            _notifications.Error(Tr.Get("Notif_LayoutLoadFailed"), path!);
            ResetLayout();
        }
    }

    /// <summary>View ▸ Layout ▸ Split Side Panels in 2/3 — more panels visible at once.</summary>
    [RelayCommand]
    private void ApplySplitLayout2() => ApplyLayoutProfile(
        LayoutPresets.SplitSideRails(_factory.AvailableToolIds(), 2));

    [RelayCommand]
    private void ApplySplitLayout3() => ApplyLayoutProfile(
        LayoutPresets.SplitSideRails(_factory.AvailableToolIds(), 3));

    /// <summary>View ▸ Layout ▸ Spread Panels Across Monitors — floats the preview panels
    /// maximized onto monitors 2 (and 3 when present); notifies when only one monitor exists.</summary>
    [RelayCommand]
    private void ApplyMultiMonitorLayout()
    {
        var profile = LayoutPresets.MultiMonitor(CurrentScreens(), _factory.AvailableToolIds());
        if (profile is null)
        {
            _notifications.Warning(
                Tr.Get("Notif_LayoutMultiMonitorTitle"), Tr.Get("Notif_LayoutNeedsTwoMonitors"));
            return;
        }
        ApplyLayoutProfile(profile);
    }

    /// <summary>Monitor working areas, primary first — position in physical pixels, size in
    /// logical units (what float windows take), remaining screens ordered left→right.</summary>
    private static IReadOnlyList<ScreenRect> CurrentScreens()
    {
        var window = (Avalonia.Application.Current?.ApplicationLifetime as
            Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime)?.MainWindow;
        if (window?.Screens is not { } screens || screens.ScreenCount == 0)
            return Array.Empty<ScreenRect>();
        var all = screens.All;
        var primary = screens.Primary ?? all[0];
        var ordered = new List<Avalonia.Platform.Screen> { primary };
        ordered.AddRange(all.Where(s => !ReferenceEquals(s, primary)).OrderBy(s => s.WorkingArea.X));
        return ordered.Select(s =>
        {
            double scale = s.Scaling > 0 ? s.Scaling : 1.0;
            return new ScreenRect(
                s.WorkingArea.X, s.WorkingArea.Y,
                s.WorkingArea.Width / scale, s.WorkingArea.Height / scale);
        }).ToList();
    }

    /// <summary>Tears the active document off into its own floating window.</summary>
    [RelayCommand]
    private void FloatActiveDocument()
    {
        if (_documents.Active is { } doc)
            try { _factory.FloatDockable(doc); } catch { /* best-effort */ }
    }

    [RelayCommand] private void ToggleWorkspaceExplorer() => Activate(WorkspaceTool);
    [RelayCommand] private void ToggleDiagnostics()       => Activate(DiagnosticsTool);
    [RelayCommand] private void ToggleObjectBrowser()     => Activate(ObjectBrowserTool);
    [RelayCommand] private void ToggleOutline()           => Activate(OutlineTool);
    [RelayCommand] private void ToggleProject()           => Activate(ProjectTool);
    [RelayCommand] private void ToggleLog()               => Activate(LogTool);      // #3
    [RelayCommand] private void ToggleAutomation()        => _factory.ShowToolById("Automation");
    [RelayCommand] private void ToggleSourceControl()
    {
        _sourceControlAutoShow.UserOpened();
        _factory.ShowToolById("SourceControl");
    }

    private readonly SourceControlAutoShow _sourceControlAutoShow = new();

    // Source Control on the left for a project in a git repository, out of the layout for others,
    // decided once per project folder (the user's own closing or opening of the panel stands).
    private void PlaceSourceControl()
    {
        if (_factory is null) return;
        switch (_sourceControlAutoShow.Next(SourceControl.Root, SourceControl.State, _factory.IsToolInLayout("SourceControl")))
        {
            case SourceControlPlacement.Place: _factory.PlaceToolById("SourceControl"); break;
            case SourceControlPlacement.Remove: _factory.RemoveToolById("SourceControl"); break;
        }
    }
    [RelayCommand] private void ToggleConflicts()         => _factory.ShowToolById("Conflicts");
    /// <summary>History of the whole repository (the view shows itself).</summary>
    [RelayCommand] private void ToggleHistory()           => _ = History.ShowRepositoryAsync();
    /// <summary>The "what changed" report (the last one shown, or how to make one).</summary>
    [RelayCommand] private void ToggleChangeReport()      => _factory.ShowToolById("ChangeReport");
    [RelayCommand] private void ToggleGitLog()            => _factory.ShowToolById("GitLog");
    /// <summary>History of the file being edited.</summary>
    [RelayCommand] private void FileHistoryActive()       { if (ActiveDocumentPath is { } p) SourceControl.FileHistoryCommand.Execute(p); }
    /// <summary>Blame on or off for the file being edited.</summary>
    [RelayCommand] private void ToggleBlameActive()       { if (ActiveDocumentPath is { } p) SourceControl.ToggleBlameCommand.Execute(p); }
    [RelayCommand] private void ToggleLivePreview()       => Activate(LivePreviewTool);
    [RelayCommand] private void ToggleMapViewer()         => Activate(MapViewerTool);
    [RelayCommand] private void ToggleAssistant()         => _factory.ShowTool(AssistantTool);   // AI-07 (absent from layouts saved before it existed → add on demand)
    [RelayCommand] private void ToggleModel3DViewer()     => _factory.ShowTool(Model3DViewerTool); // (may be off-by-default → add on demand)
    [RelayCommand] private void ToggleStructuralGeology() => _factory.ShowToolInDocuments(StructuralGeologyTool); // (big central panel, on demand)
    [RelayCommand] private void ToggleBlenderAnimation()  => _factory.ShowToolInDocuments(BlenderAnimationTool);  // (big central panel, on demand)
    [RelayCommand] private void ToggleSettings()          => Activate(SettingsTool);
    [RelayCommand] private void ShowWelcome()             => _factory.ShowToolInDocuments(WelcomeTool); // View ▸ Welcome

    // Help ▸ User Guide: open the bundled guide PDF in the in-app PDF viewer (the Map Viewer) when it
    // is enabled — mirroring how a clicked build PDF opens (Build.ViewMapRequested). Falls back to the
    // OS viewer / on-disk Markdown / online docs when no PDF is bundled or the in-app viewer is off.
    [RelayCommand]
    private void OpenUserGuide()
    {
        if (ThIDE.AppServices.Provider.GetService(typeof(IUserGuideService)) is not IUserGuideService svc) return;
        var pdf = svc.TryGetBundledPdfPath();
        if (pdf is not null && _settings?.Current.EnableInAppViewer == true)
        {
            Activate(MapViewerTool);
            MapViewerTool.Map.Load(pdf);
            return;
        }
        svc.OpenExternally();
    }

    /// <summary>gates — drive the View-menu entries (hidden when the feature is off).</summary>
    public bool LivePreviewEnabled => _settings?.Current.EnableLivePreview ?? true;
    public bool MapViewerEnabled   => _settings?.Current.EnableInAppViewer ?? true;
    public bool Model3DViewerEnabled => _settings?.Current.EnableModel3DViewer ?? true;
    public bool StructuralGeologyEnabled => _settings?.Current.EnableStructuralGeology ?? false;
    public bool BlenderAnimationEnabled => _settings?.Current.EnableBlenderAnimation ?? true;

    /// <summary>gate (compile-time flag + runtime setting) — drives the Outline menu/toolbar entry.</summary>
    public bool OutlineFeatureEnabled =>
        EditorFeatureFlags.IsEnabled(EditorFeature.Outline, _settings?.Current);

    // ---- commands wired to keyboard shortcut service (#5) -------------------
    // ShowFindInFiles / ShowReplaceInFiles / RenameSymbol are routed through the
    // shortcut system and delegated to the View via events.
    public event EventHandler? ShowFindInFilesRequested;
    public event EventHandler? ShowReplaceInFilesRequested;
    public event EventHandler? RenameSymbolRequested;

    [RelayCommand] private void ShowFindInFiles()    => ShowFindInFilesRequested?.Invoke(this, EventArgs.Empty);
    [RelayCommand] private void ShowReplaceInFiles() => ShowReplaceInFilesRequested?.Invoke(this, EventArgs.Empty);
    [RelayCommand] private void RenameSymbol()       => RenameSymbolRequested?.Invoke(this, EventArgs.Empty);

    // Command wrappers so these actions can be bound from Settings ▸ Keyboard (Decision #29).
    [RelayCommand] private void QuickOpen()       => ShowQuickOpen();
    [RelayCommand] private void CommandPalette()  => ShowCommandPalette();
    [RelayCommand] private void NextProblem()     => Diagnostics.GoToAdjacent(true);
    [RelayCommand] private void PreviousProblem() => Diagnostics.GoToAdjacent(false);
    [RelayCommand] private void ToggleWordWrap()  => WordWrap = !WordWrap;

    [RelayCommand]
    private async Task Save()
    {
        if (_documents.Active is not { } doc) return;
        try
        {
            doc.RequestSaveCleanup(); // in-place trim/final-newline (caret-preserving) before write
            await _documents.WriteCurrentTextAsync(doc.DocumentText).ConfigureAwait(true);
            if (doc.HasText) StatusText = string.Format(Tr.Get("Status_SavedFmt"), doc.FilePath);   // not a tab whose file could not be read
        }
        catch (Exception ex) { StatusText = ex.Message; }
    }

    /// <summary>File ▸ Save As… — writes the active document under a new name and continues editing that file.</summary>
    [RelayCommand]
    private async Task SaveAs()
    {
        if (_documents.Active is not { } doc || _picker is null) return;
        var path = await _picker.PickSaveFileAsync(Tr.Get("Pick_SaveAsTitle"),
            System.IO.Path.GetFileName(doc.FilePath), FolderOf(doc.FilePath)).ConfigureAwait(true);
        if (string.IsNullOrEmpty(path)) return;
        try
        {
            if (await _documents.SaveAsAsync(doc, path!).ConfigureAwait(true) is { } saved)
                StatusText = string.Format(Tr.Get("Status_SavedFmt"), saved.FilePath);
        }
        catch (Exception ex) { StatusText = ex.Message; }
    }

    /// <summary>File ▸ Save All — saves every modified document, recreating one deleted on disk as Save does.</summary>
    [RelayCommand]
    private async Task SaveAll()
    {
        int saved = 0;
        foreach (var doc in _documents.Documents.Where(d => d.IsDirty && !string.IsNullOrEmpty(d.FilePath)).ToList())
        {
            try { if (await _documents.SaveDocumentAsync(doc).ConfigureAwait(true)) saved++; }
            catch (Exception ex) { StatusText = ex.Message; return; }
        }
        StatusText = string.Format(Tr.Get("Status_SavedAllFmt"), saved);
    }

    /// <summary>File ▸ Close Tab — closes the active document through the dock, which asks about unsaved edits.</summary>
    [RelayCommand]
    private void CloseActiveTab()
    {
        if (_documents.Active is not { } doc) return;
        if (doc.Factory is not null) doc.CloseTabCommand.Execute(null);
        else _documents.CloseDocument(doc);
    }

    // Settings ▸ Preferences… / Keyboard Shortcuts… (the window opens at that section).
    [RelayCommand] private void OpenPreferences() => RaiseShowPreferences(null);
    [RelayCommand] private void OpenKeyboardShortcuts() => RaiseShowPreferences("keyboard");

    /// <summary>
    /// Close guard for a modified document (wired into the DockFactory): asks Save / Don't save /
    /// Cancel. Returns true to let the tab close (after saving when chosen), false to keep it open.
    /// </summary>
    private Task<bool> PromptSaveBeforeCloseAsync(FileDocumentViewModel doc) =>
        // A save that failed or wrote nothing leaves the document dirty → the tab stays open.
        SaveBeforeClose.ConfirmAsync(new[] { doc }, _ => Views.SaveBeforeBuildDialog.ShowOverMainAsync(
                Tr.Get("Close_SavePromptTitle"),
                string.Format(Tr.Get("Close_SavePromptMsg"), System.IO.Path.GetFileName(doc.FilePath)),
                Tr.Get("Close_Save"), Tr.Get("Close_DontSave"), Tr.Get("Common_Cancel"),
                noWindowResult: Views.SaveBeforeBuildChoice.DontSave),
            _documents, message => StatusText = message);

    /// <summary>True when an open document has unsaved changes (closing the window must ask first).</summary>
    public bool HasUnsavedDocuments => _documents.Documents.Any(d => d.IsDirty);

    /// <summary>
    /// Close guard for the main window: asks Save all / Don't save / Cancel over every modified document.
    /// Returns true to let the window (and the app) close, false to keep it open.
    /// </summary>
    public Task<bool> ConfirmCloseAsync() =>
        SaveBeforeClose.ConfirmAsync(_documents.Documents.ToList(), dirty => Views.SaveBeforeBuildDialog.ShowOverMainAsync(
                Tr.Get("Close_SavePromptTitle"),
                Tr.Plural("Exit_SavePromptMsg", dirty.Count) + Environment.NewLine + Environment.NewLine
                    + string.Join(Environment.NewLine, dirty.Select(d => "  • " + System.IO.Path.GetFileName(d.FilePath))),
                Tr.Get("Exit_SaveAll"), Tr.Get("Close_DontSave"), Tr.Get("Common_Cancel"),
                noWindowResult: Views.SaveBeforeBuildChoice.Cancel),
            _documents, message => StatusText = message);

    // ---- auto-save -------------------------------------------------
    private Avalonia.Threading.DispatcherTimer? _autoSaveTimer;

    /// <summary>Applies the current auto-save setting: starts/stops the periodic timer.</summary>
    private void ConfigureAutoSave()
    {
        var mode = _settings?.Current.AutoSave ?? AutoSaveMode.Off;
        if (mode == AutoSaveMode.AfterDelay)
        {
            int sec = Math.Max(5, _settings?.Current.AutoSaveDelaySeconds ?? 30);
            _autoSaveTimer ??= CreateAutoSaveTimer();
            _autoSaveTimer.Interval = TimeSpan.FromSeconds(sec);
            _autoSaveTimer.Start();
        }
        else _autoSaveTimer?.Stop();
    }

    private Avalonia.Threading.DispatcherTimer CreateAutoSaveTimer()
    {
        var t = new Avalonia.Threading.DispatcherTimer();
        t.Tick += async (_, _) => await SaveAllDirtyAsync().ConfigureAwait(true);
        return t;
    }

    /// <summary>persists every dirty document with a real on-disk path.</summary>
    public async Task SaveAllDirtyAsync()
    {
        foreach (var doc in _documents.Documents.ToList())
        {
            // Auto-save never recreates a file deleted on disk (a branch switch, a delete elsewhere);
            // an explicit save does.
            if (!doc.IsDirty || !System.IO.File.Exists(doc.FilePath)) continue;
            try { await _documents.SaveDocumentAsync(doc).ConfigureAwait(true); }
            catch (Exception ex) { _log?.Warning($"Auto-save failed for '{doc.FilePath}': {ex.Message}"); }
        }
    }

    /// <summary>auto-saves on focus loss when that mode is selected (called by the view).</summary>
    public void AutoSaveOnFocusLoss()
    {
        if (_settings?.Current.AutoSave == AutoSaveMode.OnFocusLoss) _ = SaveAllDirtyAsync();
    }

    private System.Threading.CancellationTokenSource? _autoBuildCts;

    /// <summary>debounced background (re)build after a save, when the setting is on.</summary>
    private async void TriggerCompileOnSave()
    {
        if (_settings?.Current.CompileOnSave != true) return;
        // Saves made by a build's own save-before-build step must not queue another build.
        if (Build.IsBuilding || Build.IsPreparing) return;
        _autoBuildCts?.Cancel();
        var cts = _autoBuildCts = new System.Threading.CancellationTokenSource();
        try { await Task.Delay(700, cts.Token).ConfigureAwait(true); }
        catch (TaskCanceledException) { return; }
        if (!Build.IsBuilding && !Build.IsPreparing && Build.BuildCommand.CanExecute(null))
        {
            _log?.Info("Compile-on-save: rebuilding the project.");
            Build.BuildCommand.Execute(null);
        }
    }

    // ---- navigation history (back/forward across files, #1) ----
    [RelayCommand(CanExecute = nameof(CanGoBack))]
    private Task GoBack() => _documents.GoBackAsync();
    private bool CanGoBack() => _documents.CanGoBack;

    [RelayCommand(CanExecute = nameof(CanGoForward))]
    private Task GoForward() => _documents.GoForwardAsync();
    private bool CanGoForward() => _documents.CanGoForward;

    private void Activate(IDockable tool)
    {
        try { _factory.SetActiveDockable(tool); } catch { /* best-effort focus */ }
    }

    private async Task OpenNodeAsync(WorkspaceTreeNode node)
    {
        if (node.FullPath is not { } path) return;
        try { await _documents.OpenFileAsync(path).ConfigureAwait(true); }
        catch (Exception ex) { StatusText = ex.Message; }
    }

    private void NavigateTo(Therion.Core.SourceSpan span)
    {
        // Open the document the span lives in (if needed), activate it, then scroll/flash.
        _ = _documents.NavigateToSpanAsync(span);
    }

    private async Task ApplyShotEditAsync(ShotEditEventArgs e)
    {
        if (_editService is null) return;
        if (e.Row.SourceRow is not { } source || e.Row.FieldDefinition is not { } fields) return;
        if (_documents.CurrentAst is not { } ast) { RevertShotRow(e.Row); return; }

        // The grid edits the foresight column, written under either of Therion's names for it.
        string[] names = e.Field.ToLowerInvariant() switch
        {
            "length" => ["length", "tape"],
            "compass" => ["compass", "bearing"],
            "clino" => ["clino", "gradient"],
            _ => [e.Field],
        };
        int idx = -1;
        foreach (var name in names)
        {
            idx = Array.FindIndex(fields.Fields.ToArray(), f => string.Equals(f, name, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) break;
        }
        if (idx < 0) { RevertShotRow(e.Row); return; }

        // The grid shows the bound value (metres, degrees, calibration applied); the file holds the
        // reading as surveyed, in the row's units and before calibration, so write that.
        double? reading = e.Value is { } v && e.Row.Source is { } shot
            ? ShotReadings.Reading(shot, fields.Fields[idx], v) ?? v
            : e.Value;
        var value = reading?.ToString("0.###", CultureInfo.InvariantCulture) ?? "-";

        // The edit is applied to the active document's AST: a row from another workspace file
        // cannot be found there.
        if (_documents.CurrentPath is not { } current || !FilePaths.Same(source.Span.FilePath, current))
        {
            StatusText = string.Format(CultureInfo.CurrentCulture, Tr.Get("ShotEdit_OtherFile"),
                System.IO.Path.GetFileName(source.Span.FilePath));
            RevertShotRow(e.Row);
            return;
        }

        // Only the edited token changes; the rest of the file (layout, comments, blocks) is kept as is.
        var result = _editService.ReplaceRowValue(ast, _documents.CurrentText, source, idx, value);
        if (!result.Success || result.UpdatedText is null)
        {
            StatusText = result.Diagnostics.Length > 0 ? DiagnosticText.Message(result.Diagnostics[0]) : Tr.Get("Status_EditFailed");
            RevertShotRow(e.Row);
            return;
        }
        try
        {
            await _documents.WriteCurrentTextAsync(result.UpdatedText).ConfigureAwait(true);
            StatusText = $"Shot {e.Row.From} → {e.Row.To} updated.";
        }
        catch (Exception ex) { StatusText = ex.Message; RevertShotRow(e.Row); }
    }

    /// <summary>
    /// Puts a rejected edit's cell back to the file's value, so the grid does not show an unsaved number.
    /// Posted, because the edit arrives from inside the cell's own value commit.
    /// </summary>
    private static void RevertShotRow(ShotRow row)
    {
        if (row.Source is { } shot)
            Avalonia.Threading.Dispatcher.UIThread.Post(() => row.SetSilently(shot.Length, shot.Compass, shot.Clino));
    }

    private static void OnUiThread(Action action)
    {
        if (Avalonia.Threading.Dispatcher.UIThread.CheckAccess()) action();
        else Avalonia.Threading.Dispatcher.UIThread.Post(action);
    }

    private void RefreshActiveTools()
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(RefreshActiveTools);
            return;
        }

        // The browser keeps only the source; its rows are built when its panel is shown.
        if (_documents.Workspace is { } workspace)
            ObjectBrowser.SetSource(workspace, null);
        else
            ObjectBrowser.SetSource(null, _documents.CurrentSemantics);

        RefreshDiagnostics();
        // XVI references and the Workspace Explorer follow DocumentChanged themselves.
    }

    /// <summary>The last build's compiler diagnostics; replaced when the next build completes.</summary>
    private System.Collections.Immutable.ImmutableArray<Therion.Core.Diagnostic> _buildDiagnostics =
        System.Collections.Immutable.ImmutableArray<Therion.Core.Diagnostic>.Empty;
    /// <summary>The last task run's problem-matcher diagnostics; replaced by the next task that publishes.</summary>
    private System.Collections.Immutable.ImmutableArray<Therion.Core.Diagnostic> _taskDiagnostics =
        System.Collections.Immutable.ImmutableArray<Therion.Core.Diagnostic>.Empty;

    /// <summary>
    /// Everything the Diagnostics panel lists: the parse/semantic/project set for the current scope
    /// plus the last build's and the last task's diagnostics, which no re-parse reproduces.
    /// </summary>
    private System.Collections.Immutable.ImmutableArray<Therion.Core.Diagnostic> DiagnosticsSource() =>
        EditorDiagnosticsSource().AddRange(_buildDiagnostics).AddRange(_taskDiagnostics);

    /// <summary>Returns the parse/semantic/project diagnostics based on the current scope toggle.</summary>
    private System.Collections.Immutable.ImmutableArray<Therion.Core.Diagnostic> EditorDiagnosticsSource()
    {
        // NOTE: do NOT gate this on `ws.Diagnostics` being non-empty. Those are only the per-file
        // parse/bind/xvi diagnostics; the project-wide analysis below (loop closure, blunders, and the
        // mainline-disconnection warning TH_SEM_015) is computed separately and is frequently the ONLY
        // thing to report on an otherwise cleanly-parsed project that has merely been split into
        // disconnected pieces. Requiring a pre-existing per-file diagnostic silently suppressed it.
        if (Diagnostics.ShowProjectScope && _documents.Workspace is { } ws)
        {
            // Merge workspace-level diagnostics with current-file parser/semantic ones
            // so the user sees both graph-level warnings and local parse errors.
            //
            // The active file is special: its saved workspace/per-file diagnostics are dropped and
            // replaced by the LIVE editor-buffer set below, so the panel tracks typing exactly like the
            // squiggles do — instantly, and regardless of the validate-on-type setting (which only
            // governs the *rest* of the project's live re-analysis).
            var activePath = _documents.CurrentPath;
            var merged = System.Collections.Immutable.ImmutableArray.CreateBuilder<Therion.Core.Diagnostic>();
            // The snapshot's list already holds every file's parse AND semantic diagnostics (the
            // workspace build adds each bound file's model.Diagnostics to it), so the per-file models
            // are not added again: that listed every other file's semantic findings twice.
            merged.AddRange(ws.Diagnostics.Where(d => !IsActiveFile(d.Span.FilePath, activePath)));
            // run the (config-driven) semantic rules over the workspace and include their
            // diagnostics. Cached per workspace snapshot so repeated refreshes don't re-run them.
            merged.AddRange(RuleDiagnostics(ws));
            // project-wide correctness analysis (loops, blunders, fore/back,
            // collisions, dangling includes). Cached per workspace snapshot like the rules.
            merged.AddRange(ProjectAnalysisDiagnostics(ws));
            // The active file's live parse/semantic/equate diagnostics (same set as its squiggles).
            merged.AddRange(_documents.CurrentDiagnostics);
            return merged.ToImmutable();
        }
        // File scope still lists the active file's broken includes: they come from the project
        // analysis (it is what probes the disk), not from the file's own parse.
        if (_documents.Workspace is { } fileWs && _documents.CurrentPath is { } current)
        {
            var includes = ProjectAnalysisDiagnostics(fileWs).Where(d => IsIncludeCode(d.Code.Value) && IsActiveFile(d.Span.FilePath, current));
            if (includes.Any()) return _documents.CurrentDiagnostics.AddRange(includes);
        }
        return _documents.CurrentDiagnostics;
    }

    private static bool IsIncludeCode(string code) =>
        code is Therion.Semantics.SemanticDiagnosticCodes.DanglingReference or Therion.Semantics.SemanticDiagnosticCodes.WindowsPathSeparator;

    /// <summary>True when <paramref name="path"/> is the active document (path-normalized).</summary>
    private static bool IsActiveFile(string? path, string? activePath)
    {
        if (string.IsNullOrEmpty(path) || string.IsNullOrEmpty(activePath)) return false;
        return FilePaths.Same(path, activePath);
    }

    private WorkspaceSemanticModel? _projDiagWorkspace;
    private System.Collections.Immutable.ImmutableArray<Therion.Core.Diagnostic> _projDiagCache;

    /// <summary>The project-wide analysis for <paramref name="ws"/>; until it is ready, the last snapshot's of the same project.</summary>
    private System.Collections.Immutable.ImmutableArray<Therion.Core.Diagnostic> ProjectAnalysisDiagnostics(
        WorkspaceSemanticModel ws)
    {
        EnsureProjectAnalysis(ws);
        return _projDiagCache.IsDefault || !AnalysisCacheFits(ws) ? System.Collections.Immutable.ImmutableArray<Therion.Core.Diagnostic>.Empty : _projDiagCache;
    }

    /// <summary>The semantic rules' findings for <paramref name="ws"/>; until they are ready, the last snapshot's of the same project.</summary>
    private System.Collections.Immutable.ImmutableArray<Therion.Core.Diagnostic> RuleDiagnostics(
        WorkspaceSemanticModel ws)
    {
        if (_ruleRunner is null) return System.Collections.Immutable.ImmutableArray<Therion.Core.Diagnostic>.Empty;
        EnsureProjectAnalysis(ws);
        return _ruleDiagCache.IsDefault || !AnalysisCacheFits(ws) ? System.Collections.Immutable.ImmutableArray<Therion.Core.Diagnostic>.Empty : _ruleDiagCache;
    }

    private WorkspaceSemanticModel? _analysisRunning;
    private bool _analysisRunningLocalFix;
    private System.Threading.CancellationTokenSource? _analysisCts;
    /// <summary>The project (active thconfig) the cached findings were computed for.</summary>
    private string? _analysisCacheProject;

    private string? AnalysisProject() => _session?.ActiveThconfig?.FullPath ?? _session?.RootPath;

    // Another snapshot's findings stand in only while the same project is open: those of the
    // project open before would list its files' problems as this one's.
    private bool AnalysisCacheFits(WorkspaceSemanticModel ws) =>
        ReferenceEquals(_projDiagWorkspace, ws) || ReferenceEquals(_ruleDiagWorkspace, ws)
        || string.Equals(_analysisCacheProject, AnalysisProject(), StringComparison.Ordinal);

    /// <summary>
    /// The project analysis (loops, blunders, disconnection, include probes on disk) and the rule runner
    /// cost 0.1–0.3 s on large projects. They run once per snapshot on a pool thread — the snapshot is
    /// immutable — and the Diagnostics list is refreshed when they finish. A newer snapshot cancels an
    /// older one's run. Meanwhile the list keeps the previous snapshot's findings instead of flickering.
    /// </summary>
    private void EnsureProjectAnalysis(WorkspaceSemanticModel ws)
    {
        bool haveProject = ReferenceEquals(_projDiagWorkspace, ws) && !_projDiagCache.IsDefault;
        bool haveRules = _ruleRunner is null || (ReferenceEquals(_ruleDiagWorkspace, ws) && !_ruleDiagCache.IsDefault);
        if (haveProject && haveRules) return;
        bool localFix = _settings?.Current?.LocalFixGroundsDisconnected ?? false;
        // A run for this snapshot with other options (changed while it ran) is replaced, not awaited.
        if (ReferenceEquals(_analysisRunning, ws) && _analysisRunningLocalFix == localFix) return;

        _analysisCts?.Cancel();
        var cts = _analysisCts = new System.Threading.CancellationTokenSource();
        var ct = cts.Token;
        _analysisRunning = ws;
        _analysisRunningLocalFix = localFix;
        var project = AnalysisProject();
        var opts = _settings?.Current is not null
            ? new Therion.Semantics.ProjectDiagnosticOptions { LocalFixGrounds = localFix }
            : null;
        var runner = _ruleRunner;
        var empty = System.Collections.Immutable.ImmutableArray<Therion.Core.Diagnostic>.Empty;

        Task.Run(() =>
        {
            ct.ThrowIfCancellationRequested();
            System.Collections.Immutable.ImmutableArray<Therion.Core.Diagnostic> project, rules;
            try { using (ThIDE.Services.Performance.PerfProbe.Measure("ProjectChecks")) project = Therion.Semantics.ProjectDiagnostics.Analyze(ws, opts, System.IO.File.Exists); }
            catch { project = empty; }
            ct.ThrowIfCancellationRequested();
            try { using (ThIDE.Services.Performance.PerfProbe.Measure("Rules")) rules = runner?.Run(ws) ?? empty; }
            catch { rules = empty; }
            return (project, rules);
        }, ct).ContinueWith(t => OnUiThread(() =>
        {
            if (ReferenceEquals(_analysisCts, cts)) _analysisRunning = null;
            if (ct.IsCancellationRequested || t.Status != TaskStatus.RanToCompletion) return;
            (_projDiagCache, _ruleDiagCache) = t.Result;
            _projDiagWorkspace = _ruleDiagWorkspace = ws;
            _analysisCacheProject = project;
            RefreshDiagnostics();
        }), TaskScheduler.Default);
    }

    /// <summary>
    /// Wires a tool's shared window-control requests (raised by the PanelWindowControls component) to
    /// the DockFactory, so full-screen / float-on-other-monitor / move-to-centre work whether the panel
    /// is docked or floating. One place handles every panel; the DockFactory acts on the tool itself.
    /// </summary>
    private void WireWindowControls(ViewModels.Docking.ToolViewModelBase tool)
    {
        tool.FullScreenRequested += (_, _) => OnUiThread(() => _factory.ToggleToolFullScreen(tool));
        tool.FloatOtherScreenRequested += (_, _) => OnUiThread(() =>
        {
            if (!_factory.FloatToolOnOtherScreen(tool))
                _notifications.Info(Tr.Get("MapV_OneScreenTitle"), Tr.Get("MapV_OneScreenMsg"));
        });
        tool.MoveToCenterRequested += (_, _) => OnUiThread(() => _factory.MoveToolToDocuments(tool));
    }

    /// <summary>Persists the Diagnostics panel's workspace-scope toggle so it's remembered next launch.</summary>
    private void PersistDiagnosticsScope()
    {
        if (_settings is null) return;
        if (_settings.Current.DiagnosticsWorkspaceScope == Diagnostics.ShowProjectScope) return;
        try { _settings.Update(st => st with { DiagnosticsWorkspaceScope = Diagnostics.ShowProjectScope }); }
        catch { /* best-effort persistence */ }
    }

    private void RefreshDiagnostics()
    {
        if (!Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(RefreshDiagnostics);
            return;
        }
        using (ThIDE.Services.Performance.PerfProbe.Measure("Diagnostics.Refresh")) Diagnostics.Load(DiagnosticsSource());
    }

    // ----- status bar (#10) --------------------------------------------------

    /// <summary>Refreshes the open-file metrics (path, length, lines, encoding) on the status bar.</summary>
    private void UpdateFileStatus()
    {
        var doc = _documents.Active;
        if (doc is null || string.IsNullOrEmpty(doc.FilePath))
        {
            HasStatusFile = false;
            StatusPathCrumbs = Array.Empty<PathCrumb>();
            return;
        }

        HasStatusFile = true;
        StatusFilePath = doc.FilePath;
        StatusPathCrumbs = BuildPathCrumbs(doc.FilePath);
        var text = doc.DocumentText;
        StatusLength = text.Length;
        StatusLines = CountLines(text);
        StatusEncoding = DetectEncoding(doc.FilePath);
        StatusFileType = string.IsNullOrEmpty(doc.InterpretedTypeText)
            ? string.Empty
            : string.Format(Tr.Get(doc.IsParsed ? "Status_FileParsed" : "Status_FileNotParsed"), doc.InterpretedTypeText);

        // Line/Col/Pos follow the active document too: after a tab switch they show that file's last
        // caret instead of the previous file's until the caret moves. A file not shown yet is at 1:1.
        var caret = doc.CurrentCaret;
        bool known = FilePaths.Comparer.Equals(caret.FilePath, doc.FilePath);
        StatusCaretLine = known ? caret.Start.Line : 1;
        StatusCaretCol = known ? caret.Start.Column : 1;
        StatusCaretPos = known ? caret.StartOffset : 0;
    }

    /// <summary>
    /// Clicking a directory segment of the status-bar path breadcrumb (#1). Inside the workspace the
    /// folder is revealed in the Workspace Explorer (surfacing the panel first); above the root — the
    /// drive and the ancestors the explorer cannot show — it opens in the OS file manager instead of
    /// silently doing nothing.
    /// </summary>
    [RelayCommand]
    private void NavigatePathSegment(PathCrumb? crumb)
    {
        if (crumb?.Directory is not { } dir) return;
        if (PathScope.IsUnder(dir, _session?.RootPath))
        {
            Activate(WorkspaceTool);            // surface/focus the Workspace Explorer panel
            WorkspaceExplorer.RevealPath(dir);  // switch to file-explorer view + select the folder node
        }
        else if (_shell?.Open(dir) is not true)
        {
            StatusText = string.Format(Tr.Get("Status_OpenFolderFailed"), dir);
        }
    }

    /// <summary>Splits a full file path into breadcrumb segments (root-first); the file name is last.</summary>
    private static IReadOnlyList<PathCrumb> BuildPathCrumbs(string fullPath)
    {
        if (string.IsNullOrEmpty(fullPath)) return Array.Empty<PathCrumb>();
        var file = System.IO.Path.GetFileName(fullPath);

        var dirs = new List<string>();
        var cur = System.IO.Path.GetDirectoryName(fullPath);
        while (!string.IsNullOrEmpty(cur))
        {
            dirs.Add(cur);
            var parent = System.IO.Path.GetDirectoryName(cur);
            if (string.IsNullOrEmpty(parent) || string.Equals(parent, cur, StringComparison.Ordinal)) break;
            cur = parent;
        }
        dirs.Reverse();   // root-first

        var list = new List<PathCrumb>(dirs.Count + 1);
        foreach (var d in dirs)
        {
            var name = System.IO.Path.GetFileName(d);
            if (string.IsNullOrEmpty(name)) // a root like "C:\" or "/" — show the trimmed root token
                name = d.TrimEnd(System.IO.Path.DirectorySeparatorChar, System.IO.Path.AltDirectorySeparatorChar);
            if (string.IsNullOrEmpty(name)) name = d;
            list.Add(new PathCrumb(name, d, IsLast: false));
        }
        if (!string.IsNullOrEmpty(file)) list.Add(new PathCrumb(file, Directory: null, IsLast: true));
        else if (list.Count > 0) list[^1] = list[^1] with { IsLast = true };
        return list;
    }

    /// <summary>
    /// Find All References with nothing worth a list — no occurrence at all, or only the declaration —
    /// is reported on the status bar instead of opening an empty list. Returns false when there are
    /// references to list.
    /// </summary>
    public bool ReportIfNoOtherReferences(string raw, IReadOnlyList<SymbolReference> references)
    {
        if (references.Any(r => !r.IsDeclaration)) return false;
        StatusText = string.Format(CultureInfo.CurrentCulture,
            Tr.Get(references.Count == 0 ? "Refs_None" : "Refs_NoOther"), raw);
        return true;
    }

    /// <summary>Updates the caret line/column/offset on the status bar (#10).</summary>
    private void UpdateCaretStatus(Therion.Core.SourceSpan span)
    {
        // Only the active document's caret drives the status bar.
        if (!FilePaths.Comparer.Equals(span.FilePath, _documents.CurrentPath)) return;
        StatusCaretLine = span.Start.Line;
        StatusCaretCol = span.Start.Column;
        StatusCaretPos = span.StartOffset;
        Breadcrumb.Update(_documents.Active?.DocumentText, span.StartOffset);
    }

    private static int CountLines(string text)
    {
        if (text.Length == 0) return 1;
        int lines = 1;
        foreach (var c in text) if (c == '\n') lines++;
        return lines;
    }

    /// <summary>BOM-based encoding label for the status bar (text / UTF-8 / Unicode / other, #10).</summary>
    private static string DetectEncoding(string path)
    {
        try
        {
            using var fs = System.IO.File.OpenRead(path);
            Span<byte> bom = stackalloc byte[4];
            int n = fs.Read(bom);
            if (n >= 3 && bom[0] == 0xEF && bom[1] == 0xBB && bom[2] == 0xBF) return "UTF-8 BOM";
            if (n >= 2 && bom[0] == 0xFF && bom[1] == 0xFE) return "Unicode (UTF-16 LE)";
            if (n >= 2 && bom[0] == 0xFE && bom[1] == 0xFF) return "Unicode (UTF-16 BE)";
            return "UTF-8"; // no BOM — Therion files are UTF-8/ASCII text
        }
        catch { return "UTF-8"; }
    }

    private void Refresh()
    {
        Title = ComposeTitle();
        OnPropertyChanged(nameof(MenuFile));
        OnPropertyChanged(nameof(MenuFileOpenFile));
        OnPropertyChanged(nameof(MenuFileOpenThconfig));
        OnPropertyChanged(nameof(MenuSettings));
        OnPropertyChanged(nameof(MenuHelp));
        OnPropertyChanged(nameof(MenuHelpThbook));
        OnPropertyChanged(nameof(MenuHelpUserGuide));
        OnPropertyChanged(nameof(MenuHelpAbout));
        OnPropertyChanged(nameof(MenuHelpDebugInfo));
        OnPropertyChanged(nameof(MenuHelpPerformance));
        OnPropertyChanged(nameof(MenuFileOpenFolder));
        OnPropertyChanged(nameof(MenuFileExit));
        OnPropertyChanged(nameof(MenuView));
        OnPropertyChanged(nameof(MenuViewWelcome));
        OnPropertyChanged(nameof(MenuViewLanguage));
        OnPropertyChanged(nameof(MenuViewLanguageEn));
        OnPropertyChanged(nameof(MenuViewLanguageRo));
        OnPropertyChanged(nameof(MenuBuild));
        foreach (var p in LocalizedMenuProps) OnPropertyChanged(p);
    }

    private string L(string key, string fallback)
    {
        var v = _l[key];
        return v.ResourceNotFound ? fallback : v.Value;
    }

    /// <summary>App title + active thconfig filename (+ main survey title when detectable, #7).</summary>
    private string ComposeTitle()
    {
        var appTitle = L("AppTitle", "ThIDE");
        if (_session?.ActiveThconfig is not { } active) return appTitle;

        var name = System.IO.Path.GetFileName(active.FullPath);
        var survey = MainSurveyLabel(_session.Model);
        return survey is null ? $"{appTitle} — {name}" : $"{appTitle} — {name} > {survey}";
    }

    /// <summary>The single root survey's title/name, or null when the graph has 0 or many roots.</summary>
    private static string? MainSurveyLabel(WorkspaceSemanticModel? model)
    {
        if (model is null) return null;
        SurveySymbol? root = null;
        foreach (var perFile in model.PerFile.Values)
        {
            foreach (var sv in perFile.Surveys.Values)
            {
                if (sv.Parent is not null) continue;
                if (root is not null) return null; // more than one root → ambiguous
                root = sv;
            }
        }
        if (root is null) return null;
        return string.IsNullOrWhiteSpace(root.Title) ? root.Name.Last : root.Title;
    }

    private sealed class NullLocalizer : IStringLocalizer<Strings>
    {
        public LocalizedString this[string name] => new(name, name, resourceNotFound: true);
        public LocalizedString this[string name, params object[] arguments] => new(name, name, resourceNotFound: true);
        public System.Collections.Generic.IEnumerable<LocalizedString> GetAllStrings(bool includeParentCultures) =>
            System.Array.Empty<LocalizedString>();
    }
}
