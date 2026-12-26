// Backs the Preferences window (#11). A Visual-Studio-2026-style options dialog: a
// searchable list of sections on the left, the selected section's settings on the
// right. Holds editable copies of the application settings; Apply() writes them back
// through IAppSettingsService (preserving the auto-managed session file list). The
// keyboard-shortcut editor (moved out of the Settings panel) lives in its own section.

using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using ThIDE.Services;
using ThIDE.Services.Performance;

namespace ThIDE.ViewModels;

/// <summary>One left-hand entry in the Preferences window; Keywords feed the search filter.</summary>
public sealed record PreferenceSection(string Id, string Title, string Keywords);

/// <summary>
/// One row in the "Editor Features" Preferences section — a per-feature runtime toggle.
/// A feature compiled out via <see cref="EditorFeatureFlags"/> shows disabled and forced off.
/// </summary>
public sealed partial class EditorFeatureToggle : ObservableObject
{
    public EditorFeature Feature { get; }
    public string Title { get; }
    public string Description { get; }
    /// <summary>False when the compile-time master constant removed this feature (row is disabled).</summary>
    public bool IsCompiledIn { get; }

    [ObservableProperty] private bool _isEnabled;

    public EditorFeatureToggle(EditorFeatureInfo info, bool enabled)
    {
        Feature = info.Feature;
        // The catalog's English, in the UI language when the resx has the feature (Feat_<feature>_Title/_Desc).
        Title = Resources.Tr.Find($"Feat_{info.Feature}_Title") ?? info.Title;
        Description = Resources.Tr.Find($"Feat_{info.Feature}_Desc") ?? info.Description;
        IsCompiledIn = EditorFeatureFlags.Compiled(info.Feature);
        _isEnabled = enabled && IsCompiledIn;
    }
}

public partial class PreferencesViewModel : ObservableObject
{
    private readonly IAppSettingsService _settings;
    private readonly ILanguageService? _language;

    // ---- general ----
    [ObservableProperty] private bool _restoreSessionOnStartup;
    [ObservableProperty] private bool _showWelcomeOnStartup;
    /// <summary>opt-in local-only telemetry / crash reports.</summary>
    [ObservableProperty] private bool _telemetryEnabled;

    // Help text that names a folder shows this platform's own path, not Windows' %AppData%.
    public string TelemetryHelp => string.Format(Resources.Tr.Get("Pref_TelemetryHelp"), Path.Combine(UserDataFolder.FullPath, "telemetry"));
    public string LoadPluginsHelp => string.Format(Resources.Tr.Get("Pref_LoadPluginsHelp"), Path.Combine(UserDataFolder.FullPath, "plugins"));
    public string McpServerHelp => string.Format(Resources.Tr.Get("Pref_McpServerHelp"), Path.Combine(UserDataFolder.FullPath, "mcp-endpoint.json"));

    // ---- extensions (hooks, plugins) ----
    [ObservableProperty] private bool _enableScriptHooks;
    /// <summary>Project config (snippets, templates, hooks, tasks, macros) in the project's .thide/ folder (shared) or in app data (private).</summary>
    [ObservableProperty] private bool _projectConfigInAppData;
    [ObservableProperty] private bool _enableProjectAutomation;

    /// <summary>The user's hook list (Preferences ▸ Extensions), edited in place and saved by Apply.</summary>
    public System.Collections.ObjectModel.ObservableCollection<HookRow> HookRows { get; } = new();
    public IReadOnlyList<Therion.Build.Automation.HookEvent> HookEvents { get; } = Enum.GetValues<Therion.Build.Automation.HookEvent>();

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void AddHook() => HookRows.Add(new HookRow(new Therion.Build.Automation.HookDefinition(Therion.Build.Automation.HookEvent.FileSaved, "")));

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void RemoveHook(HookRow? row) { if (row is not null) HookRows.Remove(row); }

    /// <summary>Folders whose project-defined commands may run.</summary>
    public System.Collections.ObjectModel.ObservableCollection<string> TrustedFolders { get; } = new();
    private IWorkspaceTrustService? _trust;

    /// <summary>Hands the trust store to the dialog (it lists and forgets trusted folders).</summary>
    /// <summary>Preferences ▸ Git (null when the window was opened without the git services).</summary>
    [ObservableProperty] private GitPreferencesViewModel? _git;

    public void AttachGit(GitPreferencesViewModel git)
    {
        Git = git;
        git.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GitPreferencesViewModel.FetchOnOpen)) RefreshSource(nameof(AppSettings.GitFetchOnOpen));
        };
        RefreshSource(nameof(AppSettings.GitFetchOnOpen));
        _ = git.LoadIdentityAsync();
    }

    /// <summary>Preferences ▸ Local History (null when the window was opened without its service).</summary>
    [ObservableProperty] private LocalHistoryPreferencesViewModel? _localHistory;

    public void AttachLocalHistory(LocalHistoryPreferencesViewModel localHistory)
    {
        LocalHistory = localHistory;
        _ = localHistory.RefreshAsync();
    }

    public void AttachTrust(IWorkspaceTrustService trust)
    {
        _trust = trust;
        TrustedFolders.Clear();
        foreach (var f in trust.TrustedFolders) TrustedFolders.Add(f);
    }

    [CommunityToolkit.Mvvm.Input.RelayCommand]
    private void RevokeTrust(string? folder)
    {
        if (folder is null || _trust is null) return;
        _trust.Revoke(folder);
        TrustedFolders.Remove(folder);
    }
    [ObservableProperty] private string _hookOnOpen = string.Empty;
    [ObservableProperty] private string _hookOnSave = string.Empty;
    [ObservableProperty] private string _hookOnBuild = string.Empty;
    [ObservableProperty] private bool _keepParsedFiles;
    [ObservableProperty] private bool _enablePlugins;
    /// <summary>Run the in-app MCP server (loopback HTTP + token) so a local LLM host can reach the IDE.</summary>
    [ObservableProperty] private bool _enableMcpServer;
    /// <summary>"Follow the agent": let the MCP server's action tools drive the UI (open files, run commands…).</summary>
    [ObservableProperty] private bool _mcpFollowAgent;
    // ---- Assistant pane (AI-07): the local model the chat panel talks to ----
    [ObservableProperty] private string _assistantEndpoint = string.Empty;
    [ObservableProperty] private string _assistantModel = string.Empty;
    [ObservableProperty] private int _assistantMaxTurns;
    /// <summary>Ask the model to answer in prose after tool use (AI-08.1).</summary>
    [ObservableProperty] private bool _assistantRequireProseSummary;
    /// <summary>Force a written answer when the model returns none / runs out of turns (AI-08.1).</summary>
    [ObservableProperty] private bool _assistantSynthesizeFinalAnswer;
    /// <summary>Stream the answer with a live progress indicator (AI-08.2).</summary>
    [ObservableProperty] private bool _assistantStreaming;
    /// <summary>Workspace context volunteered to the model: 0 = None, 1 = Card, 2 = Pack (CD-02).</summary>
    [ObservableProperty] private int _assistantContextModeIndex;
    /// <summary>Ask the model to put proposed Therion source in fenced code blocks (CAP-03).</summary>
    [ObservableProperty] private bool _assistantSuggestCodeBlocks;
    [ObservableProperty] private bool _assistantSkillPack;
    /// <summary>The data policy, as three radio buttons.</summary>
    [ObservableProperty] private bool _assistantDataPolicySendAll;
    [ObservableProperty] private bool _assistantDataPolicyHideContent;
    [ObservableProperty] private bool _assistantDataPolicyRedact;

    private Therion.Assistant.AssistantDataPolicy SelectedDataPolicy() =>
        AssistantDataPolicyHideContent ? Therion.Assistant.AssistantDataPolicy.HideContent
        : AssistantDataPolicyRedact ? Therion.Assistant.AssistantDataPolicy.Redact
        : Therion.Assistant.AssistantDataPolicy.SendAll;
    /// <summary>0 = English, 1 = Romanian (#9 selector lives in Preferences, #11).</summary>
    [ObservableProperty] private int _languageIndex;

    // ---- editor ----
    [ObservableProperty] private double _editorFontSize;
    [ObservableProperty] private int _indentationSize;
    [ObservableProperty] private bool _showLineNumbers;
    [ObservableProperty] private bool _highlightCurrentLine;
    [ObservableProperty] private bool _convertTabsToSpaces;
    [ObservableProperty] private bool _formatOnSave;
    [ObservableProperty] private bool _validateOnType; // live whole-project validation while typing
    [ObservableProperty] private bool _requireDoubleClickToNavigate; // single click just places the caret

    // ---- workspace ----
    [ObservableProperty] private bool _autoReloadExternalChanges;
    [ObservableProperty] private bool _autoReloadGraphOnExternalChange;
    /// <summary>#3: limit Ctrl+P to thconfig-connected files instead of every file in the folder.</summary>
    [ObservableProperty] private bool _quickOpenThconfigScope;

    // ---- build outputs ----
    [ObservableProperty] private bool _openLoxAfterBuild;
    [ObservableProperty] private bool _open3dAfterBuild;
    [ObservableProperty] private bool _openPdfAfterBuild;
    /// <summary>True = open every matching output; false = open just the first.</summary>
    [ObservableProperty] private bool _openAllOutputsAfterBuild;
    [ObservableProperty] private bool _compileOnSave;
    [ObservableProperty] private bool _enableGlobalBuildHotkey;
    /// <summary>Ensure (and recursively create) each export's output directory before compiling.</summary>
    [ObservableProperty] private bool _ensureOutputDirectories;
    /// <summary>Save modified files automatically before compiling (otherwise prompt).</summary>
    [ObservableProperty] private bool _autoSaveBeforeCompile;

    // ---- auto-save ----
    /// <summary>Auto-save mode index: 0 = Off, 1 = After delay, 2 = On focus loss.</summary>
    [ObservableProperty] private int _autoSaveModeIndex;
    [ObservableProperty] private int _autoSaveDelaySeconds;

    // ---- visualization ----
    [ObservableProperty] private bool _enableLivePreview;
    [ObservableProperty] private bool _enableMapAutoPreview;
    [ObservableProperty] private bool _autoShowFirstMapOnLoad;
    [ObservableProperty] private bool _enableInAppViewer;
    [ObservableProperty] private bool _openPdfInternal;         // open clicked PDFs in the in-app viewer
    [ObservableProperty] private bool _open3dInternal;          // open clicked .lox/.3d in the embedded 3D viewer
    [ObservableProperty] private bool _enableModel3DViewer;     // (off by default)
    [ObservableProperty] private bool _enableModel3DAutoPreview;
    /// <summary>The 3D panel's viewer: 0 = CaveView, 1 = LochViewer (<see cref="Model3DEngines"/>).</summary>
    [ObservableProperty] private int _model3DEngineIndex;
    [ObservableProperty] private bool _enableStructuralGeology;  // (off by default)
    [ObservableProperty] private bool _enableProjectAnalytics;
    [ObservableProperty] private bool _enableObjectBrowserEntities;
    [ObservableProperty] private bool _enableTodoScan;
    [ObservableProperty] private bool _enableMediaScan;
    /// <summary>Recompute the Leads register live from the unsaved buffers as you type.</summary>
    [ObservableProperty] private bool _autoRecalcLeads;
    [ObservableProperty] private bool _localFixGroundsDisconnected;  // bare fix (no cs) suppresses TH_SEM_015

    // ---- debug: embedded web view workarounds (restart to apply) ----
    [ObservableProperty] private bool _webViewDisableDmabufRenderer;
    [ObservableProperty] private bool _webViewDisableCompositing;
    [ObservableProperty] private bool _webViewExperimentalOffscreen;
    [ObservableProperty] private bool _enableWebDeveloperTools;

    // ---- editor behaviour ----
    [ObservableProperty] private bool _showRenamePreviewBeforeApply;

    // ---- theme (#2) ----
    /// <summary>0 = System, 1 = Light, 2 = Dark.</summary>
    [ObservableProperty] private int _themeModeIndex;
    [ObservableProperty] private bool _useCustomSyntaxColors;
    [ObservableProperty] private string _syntaxKeywordColor = "";
    [ObservableProperty] private string _syntaxIdentifierColor = "";
    [ObservableProperty] private string _syntaxNumberColor = "";
    [ObservableProperty] private string _syntaxStringColor = "";
    [ObservableProperty] private string _syntaxCommentColor = "";
    [ObservableProperty] private string _syntaxOptionColor = "";
    [ObservableProperty] private string _syntaxPunctuationColor = "";

    // ---- performance / large-file guards (#10) ----
    [ObservableProperty] private int _maxHighlightLines;
    [ObservableProperty] private int _maxHighlightKB;
    [ObservableProperty] private int _maxParseLines;
    [ObservableProperty] private int _maxParseKB;
    [ObservableProperty] private int _stationSearchLimit;
    [ObservableProperty] private int _startupLoadTimeoutSeconds;

    // ---- editor features ----
    /// <summary>Per-feature runtime toggles shown in the "Editor Features" section.</summary>
    public ObservableCollection<EditorFeatureToggle> EditorFeatureRows { get; } = new();

    // ---- keyboard shortcuts (moved here from the Settings panel, #11) ----
    public KeyboardShortcutsViewModel? Keyboard { get; }

    // ---- external tools (moved here from the dockable Settings panel, #13) ----
    public SettingsViewModel? ExternalTools { get; }

    // ---- file associations (Task 5) ----
    public FileAssociationsViewModel? Associations { get; }

    // ---- sections + search ----------------------------------------------
    private readonly List<PreferenceSection> _allSections;
    [ObservableProperty] private ObservableCollection<PreferenceSection> _sections;
    [ObservableProperty] private PreferenceSection? _selectedSection;
    [ObservableProperty] private string _searchQuery = string.Empty;

    public PreferencesViewModel(IAppSettingsService settings,
        KeyboardShortcutsViewModel? keyboard = null, ILanguageService? language = null,
        SettingsViewModel? externalTools = null, FileAssociationsViewModel? associations = null)
    {
        _settings = settings;
        _language = language;
        Keyboard = keyboard;
        // The shortcut rows are shared between openings: start from the saved gestures, not from
        // edits a cancelled Settings window left staged.
        Keyboard?.Discard();
        ExternalTools = externalTools;
        Associations = associations;

        var s = settings.Current;
        _restoreSessionOnStartup = s.RestoreSessionOnStartup;
        _showWelcomeOnStartup = s.ShowWelcomeOnStartup;
        _telemetryEnabled = s.TelemetryEnabled;
        _enableScriptHooks = s.EnableScriptHooks;
        _projectConfigInAppData = s.ProjectConfigLocation == Therion.Workspace.ProjectConfigLocation.AppData;
        _enableProjectAutomation = s.EnableProjectAutomation;
        foreach (var h in s.Hooks) HookRows.Add(new HookRow(h));
        _hookOnOpen = s.HookOnOpen ?? string.Empty;
        _hookOnSave = s.HookOnSave ?? string.Empty;
        _hookOnBuild = s.HookOnBuild ?? string.Empty;
        _keepParsedFiles = s.KeepParsedFiles;
        _enablePlugins = s.EnablePlugins;
        _enableMcpServer = s.EnableMcpServer;
        _mcpFollowAgent = s.McpFollowAgent;
        _assistantEndpoint = s.AssistantEndpoint;
        _assistantModel = s.AssistantModel;
        _assistantMaxTurns = s.AssistantMaxTurns;
        _assistantRequireProseSummary = s.AssistantRequireProseSummary;
        _assistantSynthesizeFinalAnswer = s.AssistantSynthesizeFinalAnswer;
        _assistantStreaming = s.AssistantStreaming;
        _assistantContextModeIndex = (int)s.AssistantContextMode;
        _assistantSuggestCodeBlocks = s.AssistantSuggestCodeBlocks;
        _assistantSkillPack = s.AssistantSkillPack;
        _assistantDataPolicySendAll = s.AssistantDataPolicy == Therion.Assistant.AssistantDataPolicy.SendAll;
        _assistantDataPolicyHideContent = s.AssistantDataPolicy == Therion.Assistant.AssistantDataPolicy.HideContent;
        _assistantDataPolicyRedact = s.AssistantDataPolicy == Therion.Assistant.AssistantDataPolicy.Redact;
        _languageIndex = string.Equals(s.UiLanguage, "ro", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
        _editorFontSize = s.EditorFontSize;
        _indentationSize = s.IndentationSize;
        _showLineNumbers = s.ShowLineNumbers;
        _highlightCurrentLine = s.HighlightCurrentLine;
        _convertTabsToSpaces = s.ConvertTabsToSpaces;
        _formatOnSave = s.EditorFormatOnSave;
        _validateOnType = s.ValidateOnType;
        _requireDoubleClickToNavigate = s.RequireDoubleClickToNavigate;
        _autoReloadExternalChanges = s.AutoReloadExternalChanges;
        _autoReloadGraphOnExternalChange = s.AutoReloadGraphOnExternalChange;
        _quickOpenThconfigScope = s.QuickOpenSources.HasFlag(QuickOpenSources.ThconfigConnected)
                                  && !s.QuickOpenSources.HasFlag(QuickOpenSources.Directory);
        _openLoxAfterBuild = s.OpenLoxAfterBuild;
        _open3dAfterBuild = s.Open3dAfterBuild;
        _openPdfAfterBuild = s.OpenPdfAfterBuild;
        _openAllOutputsAfterBuild = s.OpenAllOutputsAfterBuild;
        _compileOnSave = s.CompileOnSave;
        _enableGlobalBuildHotkey = s.EnableGlobalBuildHotkey;
        _ensureOutputDirectories = s.EnsureOutputDirectories;
        _autoSaveBeforeCompile = s.AutoSaveBeforeCompile;
        _autoSaveModeIndex = (int)s.AutoSave;
        _autoSaveDelaySeconds = s.AutoSaveDelaySeconds;
        _enableLivePreview = s.EnableLivePreview;
        _enableMapAutoPreview = s.EnableMapAutoPreview;
        _autoShowFirstMapOnLoad = s.AutoShowFirstMapOnLoad;
        _enableInAppViewer = s.EnableInAppViewer;
        _openPdfInternal = s.OpenPdfInInternalViewer;
        _open3dInternal = s.Open3dInInternalViewer;
        _enableModel3DViewer = s.EnableModel3DViewer;
        _enableStructuralGeology = s.EnableStructuralGeology;
        _enableModel3DAutoPreview = s.EnableModel3DAutoPreview;
        _model3DEngineIndex = Model3DEngines.Normalize(s.Model3DViewerEngine) == Model3DEngines.LochViewer ? 1 : 0;
        _enableProjectAnalytics = s.EnableProjectAnalytics;
        _enableObjectBrowserEntities = s.EnableObjectBrowserEntities;
        _enableTodoScan = s.EnableTodoScan;
        _enableMediaScan = s.EnableMediaScan;
        _autoRecalcLeads = s.AutoRecalcLeads;
        _localFixGroundsDisconnected = s.LocalFixGroundsDisconnected;
        _webViewDisableDmabufRenderer = s.WebViewDisableDmabufRenderer;
        _webViewDisableCompositing = s.WebViewDisableCompositing;
        _webViewExperimentalOffscreen = s.WebViewExperimentalOffscreen;
        _enableWebDeveloperTools = s.EnableWebDeveloperTools;
        _showRenamePreviewBeforeApply = s.ShowRenamePreviewBeforeApply;
        _maxHighlightLines = s.MaxHighlightLines;
        _maxHighlightKB = s.MaxHighlightKB;
        _maxParseLines = s.MaxParseLines;
        _maxParseKB = s.MaxParseKB;
        _stationSearchLimit = s.StationSearchLimit;
        _startupLoadTimeoutSeconds = s.StartupLoadTimeoutSeconds;
        foreach (var info in EditorFeatureCatalog.All)
            EditorFeatureRows.Add(new EditorFeatureToggle(info, s.EditorFeatures.IsEnabled(info.Feature)));
        _themeModeIndex = s.ThemeMode switch { "Light" => 1, "Dark" => 2, _ => 0 };
        _useCustomSyntaxColors = s.UseCustomSyntaxColors;
        _syntaxKeywordColor = s.SyntaxKeywordColor ?? "#0000C8";
        _syntaxIdentifierColor = s.SyntaxIdentifierColor ?? "#2472C8";
        _syntaxNumberColor = s.SyntaxNumberColor ?? "#00808C";
        _syntaxStringColor = s.SyntaxStringColor ?? "#A31515";
        _syntaxCommentColor = s.SyntaxCommentColor ?? "#008000";
        _syntaxOptionColor = s.SyntaxOptionColor ?? "#966E00";
        _syntaxPunctuationColor = s.SyntaxPunctuationColor ?? "#5A5A5A";

        // Section titles are localized (#2); the keyword lists stay English so search keeps
        // matching the same terms regardless of UI language.
        _allSections = new List<PreferenceSection>
        {
            new("general",  Resources.Tr.Get("Pref_General"),     "startup session reopen language english romanian locale"),
            new("theme",    Resources.Tr.Get("Pref_Theme"),       "theme dark light color syntax keyword identifier custom appearance"),
            new("editor",   Resources.Tr.Get("Pref_Editor"),      "font size indent line numbers highlight tabs spaces rename preview"),
            new("editorfeatures", Resources.Tr.Get("Pref_EditorFeatures"), "edit feature snippet completion signature outline minimap sticky breadcrumb peek split diff color whitespace format smart enter toggle enable disable"),
            new("performance",Resources.Tr.Get("Pref_Performance"),"large file limit highlight parse lines size kb threshold station search symbol cap startup load timeout session reopen keep parsed files cache disk open faster"),
            new("workspace",Resources.Tr.Get("Pref_Workspace"),   "reload external graph disk watch"),
            new("build",    Resources.Tr.Get("Pref_Build"),       "build output open lox 3d pdf survex aven loch compile on save"),
            new("visualization", Resources.Tr.Get("Pref_Visualization"), "preview map viewer pdf svg png live centreline plan elevation render"),
            new("external", Resources.Tr.Get("Pref_External"),    "therion loch aven survex mapiah blender path detect tool executable update link selection git"),
            new("git",      Resources.Tr.Get("Pref_Git"),         "git sync commit push pull fetch remote clone identity name email repository allowed folder public offline"),
            new("localhistory", Resources.Tr.Get("Pref_LocalHistory"), "local history version snapshot backup restore undo deleted renamed file days size space privacy coordinates delete"),
            new("associations", Resources.Tr.Get("Pref_Associations"), "file association open with default extension .th .th2 thconfig register associate double click"),
            new("extensions", Resources.Tr.Get("Pref_Extensions"), "extension plugin hook script macro on save build open command run lsp cli enable disable performance mcp model context protocol server llm ai agent local token loopback"),
            new("debug",    Resources.Tr.Get("Pref_Debug"),       "debug webview webkit linux dmabuf compositing renderer blank white black box 3d viewer devtools inspector offscreen wayland nvidia"),
            new("keyboard", Resources.Tr.Get("Pref_Keyboard"),    "key binding gesture shortcut hotkey command"),
        };
        _sections = new ObservableCollection<PreferenceSection>(_allSections);
        _selectedSection = _sections.FirstOrDefault();

        // Where the performance settings come from: what the rows show is what is in force.
        _user = settings.User;
        _shownAtOpen = s;
        _profile = settings.ActiveProfile;
        _hasProject = settings.ActiveProjectRoot is not null;
        _choice = ProjectRoots.ChoiceFor(_user, settings.ActiveProjectRoot);
        _sourceRows = new Dictionary<string, (Func<object?> Get, Action<object> Set)>(StringComparer.Ordinal)
        {
            [nameof(AppSettings.ValidateOnType)] = (() => ValidateOnType, v => ValidateOnType = (bool)v),
            [nameof(AppSettings.MaxHighlightLines)] = (() => MaxHighlightLines, v => MaxHighlightLines = (int)v),
            [nameof(AppSettings.MaxHighlightKB)] = (() => MaxHighlightKB, v => MaxHighlightKB = (int)v),
            [nameof(AppSettings.MaxParseLines)] = (() => MaxParseLines, v => MaxParseLines = (int)v),
            [nameof(AppSettings.MaxParseKB)] = (() => MaxParseKB, v => MaxParseKB = (int)v),
            [nameof(AppSettings.EnableLivePreview)] = (() => EnableLivePreview, v => EnableLivePreview = (bool)v),
            [nameof(AppSettings.EnableMapAutoPreview)] = (() => EnableMapAutoPreview, v => EnableMapAutoPreview = (bool)v),
            [nameof(AppSettings.EnableModel3DAutoPreview)] = (() => EnableModel3DAutoPreview, v => EnableModel3DAutoPreview = (bool)v),
            [nameof(AppSettings.EnableProjectAnalytics)] = (() => EnableProjectAnalytics, v => EnableProjectAnalytics = (bool)v),
            [nameof(AppSettings.EnableObjectBrowserEntities)] = (() => EnableObjectBrowserEntities, v => EnableObjectBrowserEntities = (bool)v),
            [nameof(AppSettings.EnableTodoScan)] = (() => EnableTodoScan, v => EnableTodoScan = (bool)v),
            [nameof(AppSettings.EnableMediaScan)] = (() => EnableMediaScan, v => EnableMediaScan = (bool)v),
            [nameof(AppSettings.AutoRecalcLeads)] = (() => AutoRecalcLeads, v => AutoRecalcLeads = (bool)v),
            [nameof(AppSettings.GitFetchOnOpen)] = (() => Git?.FetchOnOpen, v => { if (Git is { } g) g.FetchOnOpen = (bool)v; }),
        };
        var badges = new Dictionary<string, SettingSourceBadge>(StringComparer.Ordinal);
        foreach (var key in _sourceRows.Keys) badges[key] = new SettingSourceBadge(key, () => UseMySetting(key));
        Sources = badges;
        RefreshSources();
        if (_language is not null) _language.LanguageChanged += OnLanguageChanged;
    }

    public PreferencesViewModel() : this(new AppSettingsService()) { } // design-time

    // ---- where the performance settings come from --------------------------------------------
    // A row a performance profile or the project's own change controls carries a badge. Editing it
    // here changes the project's own value (AppSettingsService.Store splits the save that way), so
    // the row keeps showing what is in force; the user's own setting stays underneath.
    private readonly AppSettings _user;
    private readonly AppSettings _shownAtOpen;
    private readonly string _profile;
    private readonly bool _hasProject;
    private readonly ProjectPerformanceChoice? _choice;
    private readonly Dictionary<string, (Func<object?> Get, Action<object> Set)> _sourceRows;

    /// <summary>The badge of each row a performance profile can override, by AppSettings property name.</summary>
    public IReadOnlyDictionary<string, SettingSourceBadge> Sources { get; }

    private static readonly string[] EditorSourceKeys = { nameof(AppSettings.ValidateOnType) };
    private static readonly string[] PerformanceSourceKeys =
        { nameof(AppSettings.MaxHighlightLines), nameof(AppSettings.MaxHighlightKB), nameof(AppSettings.MaxParseLines), nameof(AppSettings.MaxParseKB) };
    private static readonly string[] VisualizationSourceKeys =
    {
        nameof(AppSettings.EnableLivePreview), nameof(AppSettings.EnableMapAutoPreview), nameof(AppSettings.EnableModel3DAutoPreview),
        nameof(AppSettings.EnableProjectAnalytics), nameof(AppSettings.EnableObjectBrowserEntities), nameof(AppSettings.EnableTodoScan),
        nameof(AppSettings.EnableMediaScan), nameof(AppSettings.AutoRecalcLeads),
    };
    private static readonly string[] GitSourceKeys = { nameof(AppSettings.GitFetchOnOpen) };

    /// <summary>The line at the top of a page with marked rows: which profile is in force and where to change it.</summary>
    public string SourceNote => _profile == PerformanceProfile.Standard
        ? Resources.Tr.Get("Pref_SourceNote_Project")
        : string.Format(Resources.Tr.Culture, Resources.Tr.Get("Pref_SourceNote_Profile"), PerformanceAdvice.ProfileName(_profile));

    public bool ShowSourceNoteEditor => AnyMarked(EditorSourceKeys);
    public bool ShowSourceNotePerformance => AnyMarked(PerformanceSourceKeys);
    public bool ShowSourceNoteVisualization => AnyMarked(VisualizationSourceKeys);
    public bool ShowSourceNoteGit => AnyMarked(GitSourceKeys);

    private bool AnyMarked(string[] keys) => keys.Any(k => Sources.TryGetValue(k, out var b) && b.IsVisible);

    /// <summary>Puts the user's own setting back in a marked row (saved with the rest on OK).</summary>
    public void UseMySetting(string key)
    {
        if (_sourceRows.TryGetValue(key, out var row) && Knob(key) is { } knob) row.Set(knob.Get(_user));
    }

    private static PerformanceKnob? Knob(string key) => PerformanceProfiles.Knobs.FirstOrDefault(k => k.Key == key);

    private void RefreshSources()
    {
        foreach (var key in _sourceRows.Keys) RefreshSource(key, notes: false);
        RaiseSourceNotes();
    }

    // Where the row's value will come from once saved, as AppSettingsService.Store will split it: a
    // row left as it was keeps its source; a changed controlled row becomes the project's own
    // change, unless the profile or the user's own setting gives that value anyway.
    private void RefreshSource(string key, bool notes = true)
    {
        if (Sources is null || !Sources.TryGetValue(key, out var badge) || Knob(key) is not { } knob) return;
        var shown = _sourceRows[key].Get();
        var mine = knob.Get(_user);
        PerformanceProfiles.ValuesOf(_profile).TryGetValue(key, out var profileValue);
        var atOpen = _hasProject ? PerformanceProfiles.SourceOf(key, _profile, _choice) : SettingSource.User;
        SettingSource source;
        if (shown is null || atOpen == SettingSource.User) source = SettingSource.User;
        else if (Equals(shown, knob.Get(_shownAtOpen))) source = atOpen;
        else if (!Equals(shown, PerformanceProfiles.Underneath(key, _profile, _user))) source = SettingSource.Project;
        else if (profileValue is null) source = SettingSource.User;
        else source = PerformanceProfile.IsKnown(_choice?.Profile) ? SettingSource.ProjectProfile : SettingSource.DefaultProfile;
        badge.Update(source, _profile, shown ?? mine, mine, profileValue);
        if (notes) RaiseSourceNotes();
    }

    private void RaiseSourceNotes()
    {
        OnPropertyChanged(nameof(SourceNote));
        OnPropertyChanged(nameof(ShowSourceNoteEditor));
        OnPropertyChanged(nameof(ShowSourceNotePerformance));
        OnPropertyChanged(nameof(ShowSourceNoteVisualization));
        OnPropertyChanged(nameof(ShowSourceNoteGit));
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is { } name && _sourceRows?.ContainsKey(name) == true) RefreshSource(name);
    }

    private void OnLanguageChanged(object? sender, EventArgs e) => RefreshSources();

    /// <summary>Stops following the UI language (the window closed).</summary>
    public void Detach()
    {
        if (_language is not null) _language.LanguageChanged -= OnLanguageChanged;
    }

    // ---- which section is shown (drives content IsVisible) --------------
    public bool IsGeneral     => SelectedSection?.Id == "general";
    public bool IsTheme       => SelectedSection?.Id == "theme";
    public bool IsEditor      => SelectedSection?.Id == "editor";
    public bool IsEditorFeatures => SelectedSection?.Id == "editorfeatures";
    public bool IsPerformance => SelectedSection?.Id == "performance";
    public bool IsWorkspace   => SelectedSection?.Id == "workspace";
    public bool IsBuild       => SelectedSection?.Id == "build";
    public bool IsVisualization => SelectedSection?.Id == "visualization";
    public bool IsExternal    => SelectedSection?.Id == "external";
    public bool IsGit         => SelectedSection?.Id == "git";
    public bool IsLocalHistory => SelectedSection?.Id == "localhistory";
    public bool IsAssociations => SelectedSection?.Id == "associations";
    public bool IsExtensions  => SelectedSection?.Id == "extensions";
    public bool IsDebug       => SelectedSection?.Id == "debug";
    public bool IsKeyboard    => SelectedSection?.Id == "keyboard";

    partial void OnSelectedSectionChanged(PreferenceSection? value)
    {
        // Re-read the live association status each time the tab is shown (it can change externally).
        if (value?.Id == "associations") Associations?.RefreshCommand.Execute(null);
        OnPropertyChanged(nameof(IsGeneral));
        OnPropertyChanged(nameof(IsTheme));
        OnPropertyChanged(nameof(IsEditor));
        OnPropertyChanged(nameof(IsEditorFeatures));
        OnPropertyChanged(nameof(IsPerformance));
        OnPropertyChanged(nameof(IsWorkspace));
        OnPropertyChanged(nameof(IsBuild));
        OnPropertyChanged(nameof(IsVisualization));
        OnPropertyChanged(nameof(IsExternal));
        OnPropertyChanged(nameof(IsGit));
        OnPropertyChanged(nameof(IsLocalHistory));
        OnPropertyChanged(nameof(IsAssociations));
        OnPropertyChanged(nameof(IsExtensions));
        OnPropertyChanged(nameof(IsDebug));
        OnPropertyChanged(nameof(IsKeyboard));
    }

    /// <summary>The control to bring into view once the window shows (its automation id), from
    /// <see cref="SelectSectionById"/>'s "section#control" form.</summary>
    public string? FocusTarget { get; private set; }

    /// <summary>Selects a section by id (e.g. to deep-link from a large-file banner, #10); "git#Some.Control"
    /// also brings that control into view.</summary>
    public void SelectSectionById(string id)
    {
        var hash = id.IndexOf('#');
        FocusTarget = hash < 0 ? null : id[(hash + 1)..];
        if (hash >= 0) id = id[..hash];
        var sec = _allSections.FirstOrDefault(s => s.Id == id);
        if (sec is not null) { SearchQuery = string.Empty; SelectedSection = sec; }
    }

    partial void OnSearchQueryChanged(string value) => ApplyFilter();

    /// <summary>Filters the left section list by the search box (title + keywords, #11).</summary>
    private void ApplyFilter()
    {
        var q = SearchQuery?.Trim() ?? string.Empty;
        var matches = string.IsNullOrEmpty(q)
            ? _allSections
            : _allSections.Where(sec =>
                sec.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                sec.Keywords.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        Sections = new ObservableCollection<PreferenceSection>(matches);
        if (SelectedSection is null || !Sections.Contains(SelectedSection))
            SelectedSection = Sections.FirstOrDefault();

        // When the keyboard section is shown, narrow its rows by the same query too.
        Keyboard?.SetFilter(q);
    }

    private string LanguageCode => LanguageIndex == 1 ? "ro" : "en";

    /// <summary>Persists the edited values (keeps the existing session file list) and applies language live.</summary>
    public void Apply()
    {
        Git?.Apply();
        LocalHistory?.Apply();
        var code = LanguageCode;
        var editorFeatures = _settings.Current.EditorFeatures;
        foreach (var row in EditorFeatureRows)
            editorFeatures = editorFeatures.With(row.Feature, row.IsEnabled);
        _settings.Update(st => KeepRowsNotEdited(st with
        {
            EditorFeatures = editorFeatures,
            RestoreSessionOnStartup = RestoreSessionOnStartup,
            ShowWelcomeOnStartup = ShowWelcomeOnStartup,
            TelemetryEnabled = TelemetryEnabled,
            EnableScriptHooks = EnableScriptHooks,
            ProjectConfigLocation = ProjectConfigInAppData ? Therion.Workspace.ProjectConfigLocation.AppData : Therion.Workspace.ProjectConfigLocation.ProjectFolder,
            EnableProjectAutomation = EnableProjectAutomation,
            Hooks = HookRows.Where(r => !string.IsNullOrWhiteSpace(r.Command) || !string.IsNullOrWhiteSpace(r.Task)).Select(r => r.ToDefinition()).ToList(),
            HookOnOpen = NullIfBlank(HookOnOpen),
            HookOnSave = NullIfBlank(HookOnSave),
            HookOnBuild = NullIfBlank(HookOnBuild),
            KeepParsedFiles = KeepParsedFiles,
            EnablePlugins = EnablePlugins,
            EnableMcpServer = EnableMcpServer,
            McpFollowAgent = McpFollowAgent,
            // Assistant pane: blank fields fall back to the defaults rather than persisting "".
            AssistantEndpoint = string.IsNullOrWhiteSpace(AssistantEndpoint)
                ? AppSettings.Default.AssistantEndpoint : AssistantEndpoint.Trim(),
            AssistantModel = string.IsNullOrWhiteSpace(AssistantModel)
                ? AppSettings.Default.AssistantModel : AssistantModel.Trim(),
            AssistantMaxTurns = Math.Clamp(AssistantMaxTurns, 1, 50),
            AssistantRequireProseSummary = AssistantRequireProseSummary,
            AssistantSynthesizeFinalAnswer = AssistantSynthesizeFinalAnswer,
            AssistantStreaming = AssistantStreaming,
            AssistantContextMode = (AssistantContextMode)Math.Clamp(AssistantContextModeIndex, 0, 2),
            AssistantSuggestCodeBlocks = AssistantSuggestCodeBlocks,
            AssistantSkillPack = AssistantSkillPack,
            AssistantDataPolicy = SelectedDataPolicy(),
            // Picking a different policy here is the choice the pane would otherwise ask for.
            AssistantDataPolicyChosen = _settings.Current.AssistantDataPolicyChosen
                || SelectedDataPolicy() != _settings.Current.AssistantDataPolicy,
            UiLanguage = code,
            EditorFontSize = EditorFontSize,
            IndentationSize = IndentationSize,
            ShowLineNumbers = ShowLineNumbers,
            HighlightCurrentLine = HighlightCurrentLine,
            ConvertTabsToSpaces = ConvertTabsToSpaces,
            EditorFormatOnSave = FormatOnSave,
            ValidateOnType = ValidateOnType,
            RequireDoubleClickToNavigate = RequireDoubleClickToNavigate,
            AutoReloadExternalChanges = AutoReloadExternalChanges,
            AutoReloadGraphOnExternalChange = AutoReloadGraphOnExternalChange,
            QuickOpenSources = QuickOpenThconfigScope
                ? QuickOpenSources.History | QuickOpenSources.ThconfigConnected
                : QuickOpenSources.History | QuickOpenSources.Directory,
            OpenLoxAfterBuild = OpenLoxAfterBuild,
            Open3dAfterBuild = Open3dAfterBuild,
            OpenPdfAfterBuild = OpenPdfAfterBuild,
            OpenAllOutputsAfterBuild = OpenAllOutputsAfterBuild,
            CompileOnSave = CompileOnSave,
            EnableGlobalBuildHotkey = EnableGlobalBuildHotkey,
            EnsureOutputDirectories = EnsureOutputDirectories,
            AutoSaveBeforeCompile = AutoSaveBeforeCompile,
            AutoSave = (AutoSaveMode)Math.Clamp(AutoSaveModeIndex, 0, 2),
            AutoSaveDelaySeconds = Math.Max(5, AutoSaveDelaySeconds),
            EnableLivePreview = EnableLivePreview,
            EnableMapAutoPreview = EnableMapAutoPreview,
            AutoShowFirstMapOnLoad = AutoShowFirstMapOnLoad,
            EnableInAppViewer = EnableInAppViewer,
            OpenPdfInInternalViewer = OpenPdfInternal,
            Open3dInInternalViewer = Open3dInternal,
            EnableModel3DViewer = EnableModel3DViewer,
            EnableStructuralGeology = EnableStructuralGeology,
            EnableModel3DAutoPreview = EnableModel3DAutoPreview,
            Model3DViewerEngine = Model3DEngineIndex == 1 ? Model3DEngines.LochViewer : Model3DEngines.CaveView,
            EnableProjectAnalytics = EnableProjectAnalytics,
            EnableObjectBrowserEntities = EnableObjectBrowserEntities,
            EnableTodoScan = EnableTodoScan,
            EnableMediaScan = EnableMediaScan,
            AutoRecalcLeads = AutoRecalcLeads,
            LocalFixGroundsDisconnected = LocalFixGroundsDisconnected,
            WebViewDisableDmabufRenderer = WebViewDisableDmabufRenderer,
            WebViewDisableCompositing = WebViewDisableCompositing,
            WebViewExperimentalOffscreen = WebViewExperimentalOffscreen,
            EnableWebDeveloperTools = EnableWebDeveloperTools,
            ShowRenamePreviewBeforeApply = ShowRenamePreviewBeforeApply,
            MaxHighlightLines = MaxHighlightLines,
            MaxHighlightKB = MaxHighlightKB,
            MaxParseLines = MaxParseLines,
            MaxParseKB = MaxParseKB,
            StationSearchLimit = StationSearchLimit,
            StartupLoadTimeoutSeconds = StartupLoadTimeoutSeconds,
            ThemeMode = ThemeModeIndex switch { 1 => "Light", 2 => "Dark", _ => "System" },
            UseCustomSyntaxColors = UseCustomSyntaxColors,
            SyntaxKeywordColor = NullIfBlank(SyntaxKeywordColor),
            SyntaxIdentifierColor = NullIfBlank(SyntaxIdentifierColor),
            SyntaxNumberColor = NullIfBlank(SyntaxNumberColor),
            SyntaxStringColor = NullIfBlank(SyntaxStringColor),
            SyntaxCommentColor = NullIfBlank(SyntaxCommentColor),
            SyntaxOptionColor = NullIfBlank(SyntaxOptionColor),
            SyntaxPunctuationColor = NullIfBlank(SyntaxPunctuationColor),
        }, st));
        Keyboard?.Commit();     // shortcut edits are staged until OK, like every other setting here
        _language?.SetLanguage(code); // reflect the new language immediately
    }

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // A setting a performance profile can override is saved only when it was edited here. The profile
    // in force can change while the dialog is open (a project finishes loading, or another one opens):
    // saving such a row as it was shown would write the old profile's value into the user's own
    // settings, or turn the user's value into a change of the project. A row left alone keeps what is
    // in force now; an edited one is saved over it, so what the row showed on OK is what is in force.
    private AppSettings KeepRowsNotEdited(AppSettings saved, AppSettings now)
    {
        foreach (var knob in PerformanceProfiles.Knobs)
            if (Equals(knob.Get(saved), knob.Get(_shownAtOpen))) saved = knob.Set(saved, knob.Get(now));
        return saved;
    }
}

/// <summary>One editable row of the user's hook list.</summary>
public sealed partial class HookRow : ObservableObject
{
    private readonly Therion.Build.Automation.HookDefinition _original;

    public HookRow(Therion.Build.Automation.HookDefinition hook)
    {
        _original = hook;
        _event = hook.Event;
        _command = hook.Command ?? "";
        _timeoutSeconds = hook.TimeoutSeconds;
        _detached = hook.Detached;
        _enabled = hook.Enabled;
    }

    [ObservableProperty] private Therion.Build.Automation.HookEvent _event;
    [ObservableProperty] private string _command;
    [ObservableProperty] private decimal _timeoutSeconds;
    [ObservableProperty] private bool _detached;
    [ObservableProperty] private bool _enabled;

    /// <summary>A hook that runs a task (set in the settings file; the grid edits commands).</summary>
    public string? Task => _original.Task;

    public Therion.Build.Automation.HookDefinition ToDefinition() => _original with
    {
        Event = Event,
        Command = string.IsNullOrWhiteSpace(Command) ? null : Command.Trim(),
        Task = string.IsNullOrWhiteSpace(Command) ? _original.Task : null,
        TimeoutSeconds = (int)Math.Max(1, TimeoutSeconds),
        Detached = Detached, Enabled = Enabled,
    };
}

