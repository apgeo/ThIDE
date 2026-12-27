// Application preferences + session state, persisted as JSON under
// %AppData%/ThIDE/settings.json (XDG fallback on POSIX). Mirrors the
// JsonLayoutService pattern. Holds both user-editable preferences (shown in the
// Preferences window) and auto-managed session state (the files that were open
// at last shutdown, restored on next launch when enabled).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Therion.Workspace.Editing;

namespace ThIDE.Services;

/// <summary>Workspace-panel presentation: relational object graph vs. plain file explorer.</summary>
public enum WorkspaceViewMode
{
    Relational = 0,
    FileExplorer = 1,
}

/// <summary>
/// Which file categories the Go-to-File palette (Ctrl+P) searches. A [Flags] enum so categories
/// can be independently enabled/disabled and new sources added later without breaking callers.
/// </summary>
[Flags]
public enum QuickOpenSources
{
    None = 0,
    History = 1,              // recently-opened + currently-open files (always useful)
    Directory = 2,            // every Therion file under the active workspace root
    ThconfigConnected = 4,    // only files that participate in the active thconfig's object graph
}

/// <summary>when the editor auto-saves dirty files.</summary>
public enum AutoSaveMode
{
    Off = 0,
    AfterDelay = 1,    // periodically while a file stays dirty
    OnFocusLoss = 2,   // when the app window loses focus
}

/// <summary>File-explorer sort key (Windows-Explorer-style), applied within each folder (#15).</summary>
public enum WorkspaceSortMode
{
    Name = 0,
    Modified = 1,
    Size = 2,
    Type = 3,
    Created = 4,
}

/// <summary>
/// How much workspace context the Assistant pane volunteers to the model at conversation start,
/// as a second system message. A research trade-off shipped as a bounded setting so the modes can
/// be compared empirically; the whole semantic model is never sent (retrieval-by-tool wins).
/// </summary>
public enum AssistantContextMode
{
    /// <summary>Pull-based: system prompt + tools only. The default.</summary>
    None = 0,
    /// <summary>A compact orienting card (~300–600 tokens): totals, top survey levels, diagnostics counts.</summary>
    Card = 1,
    /// <summary>A richer digest (~2–6 KB): the card plus the full survey tree, file list, top diagnostics, inventory.</summary>
    Pack = 2,
}

public sealed record AppSettings
{
    // ---- session ----
    /// <summary>Reopen the files that were open when the app last closed.</summary>
    public bool RestoreSessionOnStartup { get; init; } = true;
    /// <summary>Show the Welcome start page at launch when no files/workspace are restored. On by default.</summary>
    public bool ShowWelcomeOnStartup { get; init; } = true;
    /// <summary>Absolute paths of files open at last shutdown (most-recent active last).</summary>
    public IReadOnlyList<string> LastSessionFiles { get; init; } = Array.Empty<string>();
    /// <summary>last caret offset per open file, restored when the tab reopens.</summary>
    public IReadOnlyDictionary<string, int> SessionCaretOffsets { get; init; } = new Dictionary<string, int>();
    /// <summary>Recently-opened files, most-recent first; grouped per type in the menu (#8).</summary>
    public IReadOnlyList<string> RecentFiles { get; init; } = Array.Empty<string>();
    /// <summary>Pinned recent files: shown in their own group and never cleared by "Clear Recent".</summary>
    public IReadOnlyList<string> PinnedRecentFiles { get; init; } = Array.Empty<string>();
    /// <summary>Recently-opened working directories (workspace roots), most-recent first; listed in
    /// the File ▸ Recent Directories submenu.</summary>
    public IReadOnlyList<string> RecentDirectories { get; init; } = Array.Empty<string>();

    // ---- workspace session (single root + single active thconfig) ----
    /// <summary>Root directory of the workspace at last shutdown (restored on launch, #9).</summary>
    public string? LastWorkspaceRoot { get; init; }
    /// <summary>Active thconfig path at last shutdown (restored on launch, #9).</summary>
    public string? LastActiveThconfig { get; init; }
    /// <summary>
    /// Last active thconfig chosen per workspace-root directory (full root path → full
    /// thconfig path). When a root is reopened, its remembered thconfig is reactivated
    /// instead of auto-picking one (task 1).
    /// </summary>
    public IReadOnlyDictionary<string, string> LastThconfigByRoot { get; init; } =
        new Dictionary<string, string>();
    /// <summary>
    /// Directories the Overview ▸ Audit orphan scan ignores (full paths). Entries for other projects
    /// simply never match the current root, so one flat list serves every workspace.
    /// </summary>
    public IReadOnlyList<string> AuditExcludedDirectories { get; init; } = Array.Empty<string>();
    /// <summary>Reload an open editor when its file changes on disk (clean files only; #6).</summary>
    public bool AutoReloadExternalChanges { get; init; } = true;
    /// <summary>Rebuild the object graph when a tracked file changes on disk (#5b).</summary>
    public bool AutoReloadGraphOnExternalChange { get; init; } = true;

    /// <summary>Where a project's snippets, templates, hooks, tasks and macros are kept: the project's
    /// <c>.thide/</c> folder (shared with the cave) or app data (private to this computer).</summary>
    public Therion.Workspace.ProjectConfigLocation ProjectConfigLocation { get; init; } = Therion.Workspace.ProjectConfigLocation.ProjectFolder;

    // ---- scripting / macro hooks ----
    /// <summary>Run the configured hook commands on open/save/build. Adds processing time, so it
    /// can be turned off for big projects (default on, but hooks only fire when commands are set).</summary>
    public bool EnableScriptHooks { get; init; } = true;
    /// <summary>Shell command run when a file is opened (<c>{file}</c> is substituted), or null.</summary>
    public string? HookOnOpen { get; init; }
    /// <summary>Shell command run when a file is saved (<c>{file}</c> is substituted), or null.</summary>
    public string? HookOnSave { get; init; }
    /// <summary>Shell command run when a build starts (<c>{file}</c> = active thconfig), or null.</summary>
    public string? HookOnBuild { get; init; }
    /// <summary>The user's own hooks (beyond the three single commands above), in run order.</summary>
    public IReadOnlyList<Therion.Build.Automation.HookDefinition> Hooks { get; init; } = Array.Empty<Therion.Build.Automation.HookDefinition>();
    /// <summary>Read hooks, tasks and macros from a project's config folder (they still need the folder to be trusted to run).</summary>
    public bool EnableProjectAutomation { get; init; } = true;

    // ---- git (Preferences ▸ Git) ----
    /// <summary>Fetch from the remote when a project in git is opened, so "behind" shows before editing starts.</summary>
    public bool GitFetchOnOpen { get; init; } = true;
    /// <summary>Before the first push to a remote, check whether anyone can read it without signing in.</summary>
    public bool GitCheckPublicRemotes { get; init; } = true;
    /// <summary>Fetch in the background every <see cref="GitPeriodicFetchMinutes"/> minutes and say when
    /// teammates' commits came in (off by default; never asks for a sign-in).</summary>
    public bool GitPeriodicFetch { get; init; }
    public int GitPeriodicFetchMinutes { get; init; } = 10;
    /// <summary>The commit sheet flags files larger than this many megabytes.</summary>
    public int GitLargeFileMb { get; init; } = 50;
    /// <summary>The "what changed" report shows a station as moved when its computed position changed by more than this (metres).</summary>
    public double GitMovedStationTolerance { get; init; } = 0.05;
    /// <summary>The check before a commit also runs a Therion compile of the project (off by default: it takes time).</summary>
    public bool GitCompileBeforeCommit { get; init; }
    /// <summary>When a merge stops on conflicts, combine survey files where both sides only added input
    /// lines, shot rows or equates, and say which (on by default; the rest stays for the user).</summary>
    public bool GitCombineAdditions { get; init; } = true;
    /// <summary>The 3D viewer and the plan preview draw the legs removed by the highlighted range, dashed.</summary>
    public bool HighlightRemovedLegs { get; init; } = true;
    /// <summary>The language of suggested commit messages: "ui" (default: the app's language), "en" or "ro".</summary>
    public string GitMessageLanguage { get; init; } = "ui";
    /// <summary>The earlier form of <see cref="GitMessageLanguage"/>, whose default was English: read once
    /// from an older settings file (see <see cref="AppSettingsService"/>), never written.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? GitCommitMessageLanguage { get; init; }
    /// <summary>The program "Open in external compare" uses: a known tool's id ("meld", "winmerge"…),
    /// "git-difftool" for git's configured diff tool, "custom" for <see cref="GitCompareCommand"/>, or ""
    /// for the first known tool found on this computer.</summary>
    public string GitCompareTool { get; init; } = "";
    /// <summary>A command line with {left}, {right} (and optionally {leftTitle}, {rightTitle}) for "custom".</summary>
    public string GitCompareCommand { get; init; } = "";
    /// <summary>Shown once: the built-in compare named the other compare programs this computer has.</summary>
    public bool GitCompareHintShown { get; init; }
    /// <summary>Append every git command ThIDE runs to <see cref="GitLogFilePath"/> (off by default; never trimmed).</summary>
    public bool GitLogFileEnabled { get; init; }
    /// <summary>The Git log file; empty for logs/git.log in the user data folder.</summary>
    public string GitLogFilePath { get; init; } = "";

    /// <summary>The project folders whose History shows all branches (full paths).</summary>
    public IReadOnlyList<string> GitHistoryAllBranches { get; init; } = Array.Empty<string>();
    /// <summary>History lists newest first across the branches; off: each branch's commits together.</summary>
    public bool GitHistoryByDate { get; init; }

    // ---- local history (Preferences ▸ Local History) ----
    /// <summary>Keep a copy of the project's files at every save, in ThIDE's own data folder (off by default).
    /// A project in <see cref="LocalHistoryByProject"/> has its own answer.</summary>
    public bool LocalHistoryEnabled { get; init; }
    /// <summary>Local history on or off for single projects (full folder path), whatever <see cref="LocalHistoryEnabled"/> says.</summary>
    public IReadOnlyDictionary<string, bool> LocalHistoryByProject { get; init; } = new Dictionary<string, bool>();
    /// <summary>Versions older than this many days are removed.</summary>
    public int LocalHistoryDays { get; init; } = 30;
    /// <summary>All local histories together may take this many megabytes.</summary>
    public int LocalHistoryMaxMb { get; init; } = 500;
    /// <summary>Files larger than this many megabytes are not kept.</summary>
    public int LocalHistoryMaxFileMb { get; init; } = 10;

    // ---- opening projects ----
    /// <summary>Keep parsed project files in the user's cache folder, so that a project opens faster the
    /// next time. Turning it off deletes them.</summary>
    public bool KeepParsedFiles { get; init; } = true;

    // ---- plugins ----
    /// <summary>Load external plugin assemblies (custom semantic rules) from the plugins folder.
    /// Plugin rules run during analysis, so this can be disabled for performance (default on).</summary>
    public bool EnablePlugins { get; init; } = true;

    // ---- MCP in-app server ----
    /// <summary>
    /// Run the in-app Model Context Protocol server: a loopback HTTP endpoint (127.0.0.1, random port,
    /// bearer token) that lets a local LLM host reach the running IDE's project tools. Off by default —
    /// it starts a Kestrel listener, so it stays a deliberate opt-in for both security and startup cost
    /// (same perf-conscious precedent as <see cref="EnableScriptHooks"/>/<see cref="EnablePlugins"/>).
    /// </summary>
    public bool EnableMcpServer { get; init; }

    /// <summary>
    /// "Follow the agent": whether the in-app MCP server's ring-R3 <em>action</em> tools (open a file,
    /// focus a pane, run a command…) may drive the UI. On by default. Read-only tools (get_ui_state,
    /// get_diagnostics…) ignore it. The Preferences toggle and the cross-R3 enforcement land in T-03.5;
    /// this field exists now so get_ui_state can report the state (T-03.3).
    /// </summary>
    public bool McpFollowAgent { get; init; } = true;

    // ---- in-app assistant panel (AI-07, D-043) ----
    /// <summary>OpenAI-compatible base URL of the local inference runtime (LM Studio's default).</summary>
    public string AssistantEndpoint { get; init; } = "http://127.0.0.1:1234/v1";
    /// <summary>Model id the endpoint expects. Default is the R-001 eval winner.</summary>
    public string AssistantModel { get; init; } = "qwen3-coder-30b-a3b-instruct";
    /// <summary>Model↔tool round-trips per user turn before the assistant gives up.</summary>
    public int AssistantMaxTurns { get; init; } = 10;
    /// <summary>
    /// Ask the model, in the system prompt, to answer in natural language after using tools and to
    /// not paste the raw JSON (the lists are already shown in the panel). On by default (AI-08.1).
    /// </summary>
    public bool AssistantRequireProseSummary { get; init; } = true;
    /// <summary>
    /// When the model finishes with no prose (empty content) or exhausts its turn budget, do one more
    /// tool-free completion so the user still gets a written answer instead of a blank/"gave up" line.
    /// On by default (AI-08.1).
    /// </summary>
    public bool AssistantSynthesizeFinalAnswer { get; init; } = true;
    /// <summary>Stream the answer token-by-token with a live progress indicator. On by default (AI-08.2).</summary>
    public bool AssistantStreaming { get; init; } = true;
    /// <summary>
    /// How much workspace context the pane injects as a second system message at conversation start
    /// (None / Card / Pack). Default None — fully pull-based, today's behaviour. Card/Pack read the
    /// matching <c>therion://context/*</c> resource from the in-app server so the pane and external
    /// hosts get identical context from one generator.
    /// </summary>
    public AssistantContextMode AssistantContextMode { get; init; } = AssistantContextMode.None;
    /// <summary>
    /// Nudge the model, in the system prompt, to put any Therion source it proposes in a fenced code
    /// block — so the pane can render it as a code card with Copy / Insert / Replace (CAP-03). On by
    /// default; gated like the prose-summary clause.
    /// </summary>
    public bool AssistantSuggestCodeBlocks { get; init; } = true;
    /// <summary>
    /// Add the skill pack (what to know about Therion and ThIDE, plus the user's and the project's
    /// notes) to the system prompt. On by default.
    /// </summary>
    public bool AssistantSkillPack { get; init; } = true;
    /// <summary>What the assistant may send to the model; the pane asks once (see <see cref="AssistantDataPolicyChosen"/>).</summary>
    public Therion.Assistant.AssistantDataPolicy AssistantDataPolicy { get; init; } = Therion.Assistant.AssistantDataPolicy.SendAll;
    /// <summary>False until the user has picked a data policy in the pane or in Preferences.</summary>
    public bool AssistantDataPolicyChosen { get; init; }

    // ---- managed Mapiah updates ----
    /// <summary>What ThIDE does when Mapiah publishes a new release: nothing, notify, or offer to install
    /// (the default). No request leaves the computer until <see cref="MapiahUpdateCheckAllowed"/> is true.</summary>
    public Therion.Build.Mapiah.MapiahUpdateMode MapiahUpdateMode { get; init; } = Therion.Build.Mapiah.MapiahUpdateMode.AskToInstall;
    /// <summary>Offer only Mapiah versions that ThIDE's compatibility list marks tested. On by default.</summary>
    public bool MapiahUpdatesTestedOnly { get; init; } = true;
    /// <summary>The user's answer to "may ThIDE check GitHub once a day for Mapiah updates?" — null until asked.</summary>
    public bool? MapiahUpdateCheckAllowed { get; init; }

    // ---- Therion updates ----
    /// <summary>What ThIDE does when Therion publishes a new release: nothing, notify, or offer to install
    /// it (the default; ThIDE installs Therion on Windows only). No request leaves the computer until
    /// <see cref="TherionUpdateCheckAllowed"/> is true.</summary>
    public Therion.Build.TherionUpdates.TherionUpdateMode TherionUpdateMode { get; init; } = Therion.Build.TherionUpdates.TherionUpdateMode.AskToInstall;
    /// <summary>Offer only Therion versions that ThIDE's compatibility list marks tested. On by default.</summary>
    public bool TherionUpdatesTestedOnly { get; init; } = true;
    /// <summary>The user's answer to "may ThIDE check GitHub once a day for Therion updates?" — null until asked.</summary>
    public bool? TherionUpdateCheckAllowed { get; init; }

    // ---- live link with Mapiah ----
    /// <summary>Start Mapiah linked to ThIDE (selection follows both ways, highlights in Mapiah). On by default.</summary>
    public bool MapiahLinkEnabled { get; init; } = true;
    /// <summary>Selecting in one application shows the same place in the other.</summary>
    public bool MapiahFollowSelection { get; init; } = true;
    /// <summary>Highlight the lines that differ from the git base in Mapiah.</summary>
    public bool MapiahShowGitChanges { get; init; } = true;
    /// <summary>Highlight unresolved, equated and fixed station points in Mapiah.</summary>
    public bool MapiahShowStationChecks { get; init; } = true;
    /// <summary>Highlight the elements ThIDE reports problems on in Mapiah.</summary>
    public bool MapiahShowDiagnostics { get; init; } = true;
    /// <summary>What the git highlights compare with.</summary>
    public Therion.Build.Git.GitDiffBase MapiahGitBase { get; init; } = Therion.Build.Git.GitDiffBase.Head;
    /// <summary>With <see cref="MapiahGitBase"/> = Ref: the branch, tag or commit the git highlights compare with.</summary>
    public string MapiahGitBaseRef { get; init; } = "";
    /// <summary>A station point picked in Mapiah shows the station's definition in the .th file (true) or its .th2 line.</summary>
    public bool MapiahStationShowsDefinition { get; init; } = true;

    // ---- telemetry ----
    /// <summary>Opt-in: record anonymous usage events + crash reports to LOCAL files only. Off by default.</summary>
    public bool TelemetryEnabled { get; init; }

    // ---- rename symbol ----
    /// <summary>Show a preview window before applying a symbol rename (#1).</summary>
    public bool ShowRenamePreviewBeforeApply { get; init; } = true;

    // ---- measurements column visibility ----
    public bool MColShotsSurvey { get; init; } = true;
    public bool MColShotsFrom { get; init; } = true;
    public bool MColShotsTo { get; init; } = true;
    public bool MColShotsLength { get; init; } = true;
    public bool MColShotsCompass { get; init; } = true;
    public bool MColShotsClino { get; init; } = true;
    public bool MColShotsSurface { get; init; } = true;
    public bool MColShotsDuplicate { get; init; } = true;
    public bool MColShotsSplay { get; init; } = true;
    public bool MColShotsApproximate { get; init; } = true;
    public bool MColShotsComment { get; init; } = true;
    public bool MColShotsLine { get; init; } = true;
    public bool MColStationsSurvey { get; init; } = true;
    public bool MColStationsKind { get; init; } = true;
    public bool MColStationsLine { get; init; } = true;

    // ---- build outputs (auto-open after a successful build) ----
    /// <summary>Open generated .lox files after a successful build.</summary>
    public bool OpenLoxAfterBuild { get; init; }
    /// <summary>Open generated Survex .3d files after a successful build.</summary>
    public bool Open3dAfterBuild { get; init; }
    /// <summary>Open generated .pdf files after a successful build.</summary>
    public bool OpenPdfAfterBuild { get; init; }
    /// <summary>Open every matching output (true) instead of just the first one (false).</summary>
    public bool OpenAllOutputsAfterBuild { get; init; }
    /// <summary>
    /// Per-output auto-open overrides (#7): full output path → true (always open) / false (never).
    /// Absent ⇒ use the general per-type setting above. Persisted across builds/sessions.
    /// </summary>
    public IReadOnlyDictionary<string, bool> AutoOpenOverrides { get; init; } =
        new Dictionary<string, bool>();
    /// <summary>automatically (re)build the active project a short moment after each save. Off by default.</summary>
    public bool CompileOnSave { get; init; }
    /// <summary>System-wide Ctrl+Alt+B build hotkey (Windows only). Off by default: Windows reports
    /// AltGr as Ctrl+Alt, so the hotkey would swallow AltGr+B, which types a character ('{' and
    /// others) on several keyboard layouts.</summary>
    public bool EnableGlobalBuildHotkey { get; init; }
    /// <summary>Before compiling, ensure each export's output directory exists, creating it
    /// recursively when missing (Therion otherwise fails on a non-existent output folder). On by default.</summary>
    public bool EnsureOutputDirectories { get; init; } = true;
    /// <summary>Before compiling, save any unsaved project files automatically instead of prompting.
    /// Off by default — when off, the build prompts to save the involved unsaved files first.</summary>
    public bool AutoSaveBeforeCompile { get; init; }

    // ---- auto-save ----
    /// <summary>When the editor auto-saves dirty files (off / after a delay / on focus loss).</summary>
    public AutoSaveMode AutoSave { get; init; } = AutoSaveMode.Off;
    /// <summary>Interval (seconds) for the AfterDelay auto-save mode.</summary>
    public int AutoSaveDelaySeconds { get; init; } = 30;

    // ---- visualization features ----
    /// <summary>the live centreline preview (plan/elevation sketch from our model).</summary>
    public bool EnableLivePreview { get; init; } = true;
    /// <summary>auto-load the latest rendered map output into the viewer after a build.</summary>
    public bool EnableMapAutoPreview { get; init; } = true;
    /// <summary>
    /// On workspace/thconfig load (including app start), auto-show the first compatible map output
    /// (from the active thconfig's <c>export map</c> commands) in the in-app viewer: first PDF, else
    /// the first other viewable file; a per-file "auto-open" override in Generated Files wins. Only
    /// takes effect when the in-app viewer is enabled — it never opens the external app on load. Off
    /// by default.
    /// </summary>
    public bool AutoShowFirstMapOnLoad { get; init; }
    /// <summary>the in-app PNG/SVG/PDF map viewer.</summary>
    public bool EnableInAppViewer { get; init; } = true;
    /// <summary>Open a clicked PDF output in the in-app map viewer instead of the external app. On by default.</summary>
    public bool OpenPdfInInternalViewer { get; init; } = true;
    /// <summary>Open a clicked .lox/.3d output in the embedded 3D viewer instead of the external tool. On by default.</summary>
    public bool Open3dInInternalViewer { get; init; } = true;
    /// <summary>the embedded 3D model viewer (CaveView.js in a NativeWebView). On by default.</summary>
    public bool EnableModel3DViewer { get; init; } = true;
    /// <summary>auto-load the newest .lox/.3d into the 3D viewer after a build.</summary>
    public bool EnableModel3DAutoPreview { get; init; } = true;
    /// <summary>last-used 3D color-by shading mode (height / survey / length / inclination / single).</summary>
    public string Model3DShadingMode { get; init; } = "height";
    /// <summary>"Show in 3D" zooms in on the station (else it only centres it at the current zoom).</summary>
    public bool Model3DZoomOnShow { get; init; } = true;
    /// <summary>Which viewer the 3D panel shows a model with: <c>caveview</c> (CaveView.js, the default) or
    /// <c>lochviewer</c> (LochViewer, the vendored dankez-caveview library). See <see cref="Model3DEngines"/>.</summary>
    public string Model3DViewerEngine { get; init; } = Model3DEngines.CaveView;
    /// <summary>the structural-geology module (plane strike/dip calculator). On by default.</summary>
    public bool EnableStructuralGeology { get; init; } = true;
    /// <summary>the Blender Animation module (render presentations of the 3D model). On by default.</summary>
    public bool EnableBlenderAnimation { get; init; } = true;
    /// <summary>persisted panel state (detection/declination options, columns, plot prefs) as JSON.</summary>
    public string StructuralGeologySettings { get; init; } = "";

    // ---- web view debug switches (Preferences ▸ Debug; applied at startup, restart to change) ----
    /// <summary>Linux: set WEBKIT_DISABLE_DMABUF_RENDERER=1 so WebKitGTK doesn't render the
    /// embedded web views blank (NVIDIA / Wayland). On by default; an externally-set value of the
    /// environment variable always wins.</summary>
    public bool WebViewDisableDmabufRenderer { get; init; } = true;
    /// <summary>Linux, last resort: set WEBKIT_DISABLE_COMPOSITING_MODE=1 (software rendering).
    /// Disables WebGL, so the 3D viewer cannot render — for the 2D plots only. Off by default.</summary>
    public bool WebViewDisableCompositing { get; init; }
    /// <summary>Linux: use the control's experimental offscreen mode (renders through the app
    /// compositor instead of embedding a native X11 window). Off by default.</summary>
    public bool WebViewExperimentalOffscreen { get; init; }
    /// <summary>Developer tools for the embedded web views: the 3D viewer's DevTools and "open a web
    /// address" toolbar buttons, and the engine's inspector (right-click ▸ Inspect, F12). Off by
    /// default. It replaced <c>WebViewEnableDevTools</c> (on by default), whose saved value is
    /// deliberately not carried over, so existing profiles get the new default too.</summary>
    public bool EnableWebDeveloperTools { get; init; }

    // ---- survey-domain analytics — disable on huge projects for performance ----
    /// <summary>compute the project statistics / charts / team / entrances /
    /// data-quality analytics. Adds processing time on every graph rebuild.</summary>
    public bool EnableProjectAnalytics { get; init; } = true;
    /// <summary>populate the extra Object Browser entity tabs (surveys, fixes, equates,
    /// scraps, maps, points, lines, areas). Walks the whole model on each load.</summary>
    public bool EnableObjectBrowserEntities { get; init; } = true;
    /// <summary>scan every project file's comments for TODO/FIXME/QM tags. Reads all files
    /// on each graph rebuild, so it can be disabled for big projects (default on).</summary>
    public bool EnableTodoScan { get; init; } = true;
    /// <summary>populate the Media manager (referenced .xvi scans + an on-disk orphan
    /// scan). Walks the project folder, so it can be disabled for big projects (default on).</summary>
    public bool EnableMediaScan { get; init; } = true;
    /// <summary>Recompute the exploration-leads register live from the unsaved editor buffers as you
    /// type (debounced), not only on save. On by default; turn off on very large projects — it
    /// re-analyses the project on each typing pause. The Leads panel's Rescan button always works.</summary>
    public bool AutoRecalcLeads { get; init; } = true;

    // ---- diagnostics behaviour ----
    /// <summary>
    /// When true, a bare <c>fix</c> (no <c>cs</c>) counts as grounding a disconnected survey piece,
    /// suppressing its "disconnected survey" warning (TH_SEM_015). Off by default: by default only a
    /// georeferenced fix exempts a piece, so a piece anchored solely by a local <c>fix 0 0 0</c> is
    /// still flagged as floating.
    /// </summary>
    public bool LocalFixGroundsDisconnected { get; init; }

    /// <summary>
    /// Whether the Diagnostics panel shows project/workspace-wide diagnostics (all thconfig files +
    /// the cross-file analysis such as loop closure and the disconnected-survey warning) rather than
    /// only the active file's. On by default, and the panel's toggle persists here across sessions.
    /// </summary>
    public bool DiagnosticsWorkspaceScope { get; init; } = true;

    // ---- large-file guards (#10) ----
    /// <summary>Skip syntax highlighting + hover features above this line count.</summary>
    public int MaxHighlightLines { get; init; } = 25000;
    /// <summary>Skip syntax highlighting + hover features above this size in KB.</summary>
    public int MaxHighlightKB { get; init; } = 1024;
    /// <summary>Skip parsing/object-graph above this line count.</summary>
    public int MaxParseLines { get; init; } = 20000;
    /// <summary>Skip parsing/object-graph above this size in KB.</summary>
    public int MaxParseKB { get; init; } = 512;
    /// <summary>
    /// Maximum number of stations listed by the "Go to Symbol" / station search (Ctrl+Shift+P).
    /// Caps the symbol list so huge caves stay responsive while the fuzzy matcher narrows it.
    /// </summary>
    public int StationSearchLimit { get; init; } = 4000;

    /// <summary>
    /// Time budget (seconds) for reopening last-session files at startup. Once exceeded, the
    /// remaining files are skipped (a warning is logged) so a big project stays launchable. 0 = no
    /// limit. A future background-load mode will supersede this stop-gap.
    /// </summary>
    public int StartupLoadTimeoutSeconds { get; init; } = 20;

    // ---- theme (#2) ----
    /// <summary>App theme mode: "System", "Light", or "Dark".</summary>
    public string ThemeMode { get; init; } = "System";
    /// <summary>When true, the editor uses the custom syntax colors below instead of theme defaults.</summary>
    public bool UseCustomSyntaxColors { get; init; }
    // Custom syntax token colors as #RRGGBB hex (null ⇒ use the theme default for that token).
    public string? SyntaxKeywordColor { get; init; }
    public string? SyntaxIdentifierColor { get; init; }
    public string? SyntaxNumberColor { get; init; }
    public string? SyntaxStringColor { get; init; }
    public string? SyntaxCommentColor { get; init; }
    public string? SyntaxOptionColor { get; init; }
    public string? SyntaxPunctuationColor { get; init; }

    // ---- search history (#10) ----
    /// <summary>Recent Find-in-Files queries (most-recent first), capped at 50.</summary>
    public IReadOnlyList<string> RecentSearches { get; init; } = new List<string>();

    // ---- language ----
    /// <summary>UI language culture name (e.g. "en", "ro"); applied at startup (#9).</summary>
    public string UiLanguage { get; init; } = "en";

    // ---- editor preferences ----
    public double EditorFontSize { get; init; } = 13;
    public bool ShowLineNumbers { get; init; } = true;
    public bool HighlightCurrentLine { get; init; } = true;
    public bool ConvertTabsToSpaces { get; init; } = true;
    public int IndentationSize { get; init; } = 2;
    public bool EditorWordWrap { get; init; }
    /// <summary>
    /// When true (default), navigating to an identifier's declaration requires a double-click; a
    /// single click just places the caret (normal text-editing). When false, a single click on a
    /// navigable token jumps to its declaration like a hyperlink. Ctrl+click always navigates, and
    /// navigable identifiers are underlined on hover in either mode.
    /// </summary>
    public bool RequireDoubleClickToNavigate { get; init; } = true;

    // ---- editor features ----
    /// <summary>Per-feature runtime toggles for the editor features (default: all on).</summary>
    public EditorFeatureSettings EditorFeatures { get; init; } = new();

    // ---- whitespace rendering (View-menu toggles, gated by the feature) ----
    /// <summary>Render spaces (·) and tabs (→) in the editor.</summary>
    public bool EditorShowWhitespace { get; init; }
    /// <summary>Render an end-of-line marker (¶) at each line break.</summary>
    public bool EditorShowEndOfLine { get; init; }
    /// <summary>Draw vertical indentation guide lines.</summary>
    public bool EditorShowIndentGuides { get; init; }

    /// <summary>Run "Format Document" automatically on save.</summary>
    public bool EditorFormatOnSave { get; init; }

    /// <summary>
    /// Re-validate the whole project object graph from the unsaved editor buffers as you type
    /// (debounced), instead of only on save. Off by default — it re-analyses the project on every
    /// typing pause, which can be heavy on large projects.
    /// </summary>
    public bool ValidateOnType { get; init; }

    /// <summary>Show the code minimap (View-menu toggle, gated by the feature).</summary>
    public bool EditorShowMinimap { get; init; }

    // ---- quick open (Ctrl+P go-to-file) ----
    /// <summary>Which categories the Go-to-File palette searches (besides history). Default: history + directory.</summary>
    public QuickOpenSources QuickOpenSources { get; init; } = QuickOpenSources.History | QuickOpenSources.Directory;

    // ---- workspace panel ----
    public bool WorkspaceShowObjectModel { get; init; } = true;
    public bool WorkspaceRevealOnHover { get; init; }
    public bool WorkspaceRevealOnTabSwitch { get; init; }
    /// <summary>Relational (object graph) vs. file-explorer view (#5).</summary>
    public WorkspaceViewMode WorkspaceViewMode { get; init; } = WorkspaceViewMode.Relational;
    /// <summary>Show file nodes in the relational view; when off, only logical objects (#5a).</summary>
    public bool WorkspaceShowFilesInModel { get; init; } = true;
    /// <summary>File-explorer sort key (#15).</summary>
    public WorkspaceSortMode WorkspaceSortMode { get; init; } = WorkspaceSortMode.Name;
    /// <summary>File-explorer sort direction; true = ascending (#15).</summary>
    public bool WorkspaceSortAscending { get; init; } = true;

    /// <summary>
    /// The performance profile a project uses when it has not chosen its own: Standard, LargeProject,
    /// LowResources, or Auto (Large project for a large project, else Standard).
    /// </summary>
    public string DefaultPerformanceProfile { get; init; } = Performance.PerformanceProfile.Standard;

    /// <summary>Each project's own performance profile and changes, by workspace root (kept on this computer).</summary>
    public IReadOnlyDictionary<string, Performance.ProjectPerformanceChoice> ProjectPerformance { get; init; } =
        new Dictionary<string, Performance.ProjectPerformanceChoice>();

    /// <summary>Projects (workspace roots) whose user chose "Don't suggest for this project".</summary>
    public IReadOnlyList<string> PerformanceSuggestionsMuted { get; init; } = Array.Empty<string>();

    /// <summary>Projects (workspace roots) that were large when last opened: Auto uses the Large project
    /// profile for them from the start of the next open, before their size is known again.</summary>
    public IReadOnlyList<string> LargeProjects { get; init; } = Array.Empty<string>();

    public static AppSettings Default { get; } = new();
}

public interface IAppSettingsService
{
    AppSettings Current { get; }
    void Save(AppSettings settings);

    /// <summary>
    /// Applies <paramref name="change"/> to the settings as they are at the moment of writing and saves
    /// the result. Prefer it to <c>Save(Current with { … })</c>: read-then-save from two threads drops one
    /// of the two changes, this does not.
    /// </summary>
    void Update(Func<AppSettings, AppSettings> change) => Save(change(Current));

    event EventHandler? Changed;

    /// <summary>The user's own settings, without the active project's performance profile.</summary>
    AppSettings User => Current;

    /// <summary>The performance profile in force for the open project.</summary>
    string ActiveProfile => Performance.PerformanceProfile.Standard;

    /// <summary>The open project's root, whose performance profile is in force (null: none, no profile).</summary>
    string? ActiveProjectRoot => null;

    /// <summary>The open project (null: none) and whether it is large; the profile follows it.</summary>
    void SetActiveProject(string? root, bool isLarge) { }

    /// <summary>Chooses the open project's profile (null: the default profile) and drops its own changes.</summary>
    void SetProjectProfile(string? profile) { }
}

public sealed class AppSettingsService : IAppSettingsService
{
    private readonly string _path;
    private readonly ILogger? _logger;
    // Writers (the UI thread on window deactivation, background session work) take turns here; readers
    // never wait for them, nor for the file write.
    private readonly object _writeGate = new();

    // The user's own settings (what settings.json holds), the effective settings (the open project's
    // performance profile and its own changes on top, what everything reads) and the project they are
    // for, published together: a reader sees one consistent set without taking the writers' lock.
    private sealed record Layers(AppSettings User, AppSettings Effective, string Profile, string? Root, bool Large);
    private volatile Layers _layers;

    public AppSettingsService(ILogger<AppSettingsService>? logger = null) : this(DefaultPath(), logger) { }

    public AppSettingsService(string path, ILogger<AppSettingsService>? logger = null)
    {
        _path = path;
        _logger = logger;
        _layers = Compute(TryLoad() ?? AppSettings.Default, null, false);
    }

    public AppSettings Current => _layers.Effective;

    public AppSettings User => _layers.User;

    public string ActiveProfile => _layers.Profile;

    public string? ActiveProjectRoot => _layers.Root;

    public event EventHandler? Changed;

    // Profiles are per project: with none open the user's own settings are in force, so what
    // Preferences shows is always what it changes.
    private static Layers Compute(AppSettings user, string? root, bool large)
    {
        if (root is null) return new Layers(user, user, Performance.PerformanceProfile.Standard, null, false);
        var choice = Performance.ProjectRoots.ChoiceFor(user, root);
        var profile = Performance.PerformanceProfiles.ActiveProfile(user, choice, large);
        return new Layers(user, Performance.PerformanceProfiles.Apply(user, profile, choice?.Overrides), profile, root, large);
    }

    public void SetActiveProject(string? root, bool isLarge)
    {
        if (root is not null) root = Performance.ProjectRoots.Normalize(root);
        bool changed;
        lock (_writeGate)
        {
            var before = _layers;
            if (Performance.ProjectRoots.Same(root, before.Root) && (root is null || isLarge == before.Large)) return;
            var after = Compute(before.User, root, root is not null && isLarge);
            _layers = after;
            changed = !Equals(before.Effective, after.Effective) || before.Profile != after.Profile;
        }
        if (changed) Changed?.Invoke(this, EventArgs.Empty);
    }

    public void SetProjectProfile(string? profile)
    {
        lock (_writeGate)
        {
            var l = _layers;
            if (l.Root is not { } root) return;
            var choice = profile is null ? null : new Performance.ProjectPerformanceChoice { Profile = profile };
            var user = l.User with { ProjectPerformance = Performance.ProjectRoots.WithChoice(l.User.ProjectPerformance, root, choice) };
            _layers = Compute(user, root, l.Large);
            TryWrite();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Save(AppSettings settings)
    {
        lock (_writeGate)
        {
            Store(settings);
            TryWrite();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Update(Func<AppSettings, AppSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        lock (_writeGate)
        {
            Store(change(_layers.Effective));
            TryWrite();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // Callers save what they read (the effective settings) with their change: a setting the profile or
    // the project controls goes back to the project's own changes, the rest to the user's settings.
    private void Store(AppSettings saved)
    {
        var l = _layers;
        var choice = Performance.ProjectRoots.ChoiceFor(l.User, l.Root);
        var (user, overrides) = Performance.PerformanceProfiles.Split(saved, l.Effective, l.User, l.Profile, choice?.Overrides);
        if (overrides is not null && l.Root is { } root)
        {
            // The project keeps its profile choice: one on the default profile stays on it (Auto keeps
            // following the project's size), and its own changes apply on top of whichever is in force.
            var own = choice?.Profile;
            var kept = own is null && overrides.Count == 0 ? null
                : new Performance.ProjectPerformanceChoice { Profile = own, Overrides = overrides };
            user = user with { ProjectPerformance = Performance.ProjectRoots.WithChoice(user.ProjectPerformance, root, kept) };
        }
        _layers = Compute(user, l.Root, l.Large);
    }

    private AppSettings? TryLoad()
    {
        try
        {
            if (!File.Exists(_path)) return null;
            return Migrate(JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_path)));
        }
        catch (Exception ex)
        {
            // The next save writes defaults over this file, so keep its bytes first: it holds the
            // recent/pinned files, hooks and MCP configuration the user may want to recover.
            var kept = UnreadableStateFile.KeepAside(_path);
            _logger?.LogWarning(ex, "Failed to load settings from {Path}; using defaults. Original kept as {Copy}.",
                _path, kept ?? "(copy failed)");
            return null;
        }
    }

    /// <summary>
    /// Settings written by an earlier version, brought up to date. The commit-message language used to
    /// default to English and was always written, so a stored "en" cannot be told from the old default:
    /// it now follows the app's language like a new install; "ro" and "ui" are kept.
    /// </summary>
    internal static AppSettings? Migrate(AppSettings? s)
    {
        if (s?.GitCommitMessageLanguage is not { } old) return s;
        return s with { GitMessageLanguage = old is "ro" or "ui" ? old : "ui", GitCommitMessageLanguage = null };
    }

    private void TryWrite()
    {
        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            // Temp file + rename: a failed write (disk full, crash) leaves the previous file intact.
            SourceFileIo.WriteOver(_path, Encoding.UTF8.GetBytes(
                JsonSerializer.Serialize(_layers.User, new JsonSerializerOptions { WriteIndented = true })));
        }
        catch (Exception ex)
        {
            _logger?.LogWarning(ex, "Failed to persist settings to {Path}; changes may be lost.", _path);
        }
    }

    private static string DefaultPath()
    {
        var appData = Therion.Core.UserFolders.Roaming;
        if (string.IsNullOrEmpty(appData))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            appData = Path.Combine(home, ".config");
        }
        return Path.Combine(appData, "ThIDE", "settings.json");
    }
}
