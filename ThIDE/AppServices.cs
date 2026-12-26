// Implementation Plan �7.1 � DI composition root.
// Wires Microsoft.Extensions.* and Therion.* concrete implementations.

using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Localization;
using Microsoft.Extensions.Logging;
using Therion.Build;
using Therion.Processing.Abstractions;
using Therion.Semantics;
using Therion.Semantics.UserRules;
using Therion.Syntax;
using Therion.Workspace;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE;

internal static class AppServices
{
    private static IServiceProvider? _provider;

    /// <summary>One HttpClient for the Mapiah update checks and downloads (redirects followed: GitHub
    /// release files are served from another host).</summary>
    private static readonly Lazy<System.Net.Http.HttpClient> MapiahHttp = new(() =>
        new System.Net.Http.HttpClient(new System.Net.Http.SocketsHttpHandler
        {
            AllowAutoRedirect = true,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10),
        }) { Timeout = System.Threading.Timeout.InfiniteTimeSpan });

    public static IServiceProvider Provider =>
        _provider ?? throw new InvalidOperationException("AppServices not initialized.");

    /// <summary>
    /// Loads the optional user semantic-rule config from <c>%AppData%/ThIDE/rules.json</c>
    /// (XDG fallback on POSIX). Returns an empty config when the file is absent or invalid.
    /// </summary>
    private static SemanticRuleConfig LoadRuleConfig()
    {
        try
        {
            var appData = Therion.Core.UserFolders.Roaming;
            if (string.IsNullOrEmpty(appData))
                appData = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
            var path = Path.Combine(appData, "ThIDE", "rules.json");
            return File.Exists(path) ? SemanticRuleConfig.Load(File.ReadAllText(path)) : SemanticRuleConfig.Empty;
        }
        catch
        {
            return SemanticRuleConfig.Empty;
        }
    }

    /// <summary>User Blender-render presets directory (%AppData%/ThIDE/blender-presets).</summary>
    private static string BlenderPresetsDirectory()
    {
        var appData = Therion.Core.UserFolders.Roaming;
        if (string.IsNullOrEmpty(appData))
            appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".config");
        return Path.Combine(appData, "ThIDE", "blender-presets");
    }

    /// <summary>Root under which per-render job folders are created, with the render queue's
    /// file: a folder of the user's alone (~/.cache/ThIDE/blender-jobs, %LOCALAPPDATA%\ThIDE\...),
    /// never a fixed name in the temp folder every user of the machine shares, where another user
    /// could change what Blender runs.</summary>
    private static string BlenderJobRoot() => JobRoot.Value;

    private const string RenderQueueFileName = "render-queue.json";

    private static readonly Lazy<string> JobRoot = new(() =>
    {
        try
        {
            string root = Therion.Blender.Execution.PrivateFolders.Ensure(Therion.Blender.Execution.PrivateFolders.Of("blender-jobs"), tighten: true);
            // The queue of a ThIDE that kept it in the temp folder, once, so that its renders go on.
            try { Therion.Blender.Execution.PrivateFolders.MoveQueueFile(Path.Combine(Path.GetTempPath(), "ThIDE", "blender-jobs"), root, RenderQueueFileName); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            return root;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The user's folder cannot be made private: a folder of this session alone (made for
            // the user only), whose renders cannot go on after a restart.
            return Directory.CreateTempSubdirectory("thide-blender-jobs-").FullName;
        }
    });

    /// <summary>The user's Blender path override from Preferences ▸ External tools (the same
    /// IExternalToolPathOverrides store used for Therion/Mapiah), or null to auto-detect.</summary>
    private static string? BlenderOverridePath(IServiceProvider sp)
    {
        var overrides = sp.GetRequiredService<IExternalToolPathOverrides>();
        return overrides.Overrides.TryGetValue(Therion.Build.ExternalToolLocator.Blender, out var path)
               && !string.IsNullOrWhiteSpace(path)
            ? path : null;
    }

    /// <summary>Reads persisted settings before the container is built (plugin gate).</summary>
    private static AppSettings LoadInitialSettings()
    {
        try { return new AppSettingsService().Current; }
        catch { return AppSettings.Default; }
    }

    public static IServiceProvider Build()
    {
        var services = new ServiceCollection();

        // Logging (�13 M1 � Console + Debug providers; rolling file provider added in M5b).
        services.AddLogging(b =>
        {
            b.SetMinimumLevel(LogLevel.Information);
            b.AddSimpleConsole(o => o.SingleLine = true);
            b.AddDebug();
        });

        // Localization (§7.6). The Strings marker type lives in the ThIDE.Resources
        // namespace and the .resx files sit in Resources/, so their manifest base name is
        // already "ThIDE.Resources.Strings". Setting ResourcesPath="Resources" made the
        // localizer look for "ThIDE.ResourcesResources.Strings" (doubled segment), so it
        // never found any resource and every label fell back to its English literal — which is
        // why switching to Romanian did nothing (#9). Leaving ResourcesPath empty resolves the
        // base name to the type's full name, matching the embedded resources.
        services.AddLocalization();
        // Injected localizers read Tr's UI language, not the ambient (ExecutionContext-flowing) culture.
        services.AddSingleton<IStringLocalizer<ThIDE.Resources.Strings>, ThIDE.Resources.TrLocalizer>();
        services.AddSingleton<ILanguageService, LanguageService>();
        services.AddSingleton<IThemeService, ThemeService>();

        // Workspace primitives (�6).
        services.AddSingleton(WorkspaceOptions.FromEnvironment());
        services.AddSingleton<IThconfigSniffer, ThconfigSniffer>();
        services.AddSingleton<IProjectEntryPointResolver, ProjectEntryPointResolver>();

        // Parse caches (�4.5 / �M5 / Post-M6 D � disk cache is opt-in and format-selectable).
        services.AddSingleton<IDiskParseCache>(sp =>
        {
            var opts = sp.GetRequiredService<WorkspaceOptions>();
            if (opts.DisableDiskCache) return NullDiskParseCache.Instance;
            return opts.DiskCacheFormat == DiskCacheFormat.MessagePack
                ? new MessagePackDiskParseCache()
                : new JsonDiskParseCache();
        });
        services.AddSingleton<IParseCache>(sp =>
        {
            var opts = sp.GetRequiredService<WorkspaceOptions>();
            var l1 = new InMemoryParseCache();
            if (opts.DisableDiskCache) return l1;
            return new TieredParseCache(l1, sp.GetRequiredService<IDiskParseCache>());
        });

        // Semantics (�5 / �M6) � uses AddTherionSemantics() so rule plugins flow in via ISemanticRule.
        // a user rules.json (next to settings.json) can disable built-in rules and add
        // naming-convention lints. Missing/invalid config falls back to the default (all rules on).
        var ruleConfig = LoadRuleConfig();
        services.AddTherionSemantics(ruleConfig);
        services.AddTherionBuiltinSemanticRules();

        // load external plugin semantic rules from the plugins folder (gated by the
        // EnablePlugins setting, default on; disable for big projects). Registered as ISemanticRule
        // singletons so the rule runner resolves them alongside the built-ins.
        if (LoadInitialSettings().EnablePlugins)
            foreach (var rule in PluginLoader.LoadSemanticRules(PluginLoader.DefaultPluginDirectory()))
                services.AddSingleton<ISemanticRule>(rule);

        // Syntax extensibility (�4.4) � command handlers register via ICommandHandler.
        services.AddTherionCommands();

        // Build / external tools (�9bis).
        services.AddSingleton<IExternalToolPathOverrides, JsonExternalToolPathOverrides>();
        // Managed Mapiah updates: ThIDE's own per-user Mapiah copies rank after the user's override.
        services.AddSingleton<Therion.Build.Mapiah.MapiahManagedStore>();
        services.AddSingleton<IExternalToolLocator>(sp =>
        {
            var store = sp.GetRequiredService<Therion.Build.Mapiah.MapiahManagedStore>();
            return new ExternalToolLocator(sp.GetRequiredService<IExternalToolPathOverrides>(),
                id => id == ExternalToolLocator.Mapiah ? store.CurrentExecutable() : null);
        });
        services.AddSingleton<ITherionOutputParser, HeuristicTherionOutputParser>();
        services.AddSingleton<IOutputArtifactCollector, OutputArtifactCollector>();
        services.AddSingleton<IOutputArtifactCache, JsonOutputArtifactCache>();
        services.AddSingleton<ICompileGate, CompileGate>();
        services.AddSingleton<IShellOpener, ShellOpener>();
        services.AddSingleton<ITherionCompiler, TherionCompiler>();

        // "Edit with Mapiah" — detect + launch the external .th2 sketch editor.
        services.AddSingleton<IMapiahService, MapiahService>();
        // Live link with Mapiah: selection both ways, highlight layers, reloads (loopback, token handshake).
        services.AddSingleton<IMapiahLinkService>(sp => new MapiahLinkService(
            sp.GetRequiredService<IAppSettingsService>(), sp.GetRequiredService<IMapiahService>(),
            sp.GetRequiredService<IDocumentService>(), sp.GetRequiredService<IWorkspaceSession>(),
            sp.GetService<ILogService>(), git: sp.GetService<IGitService>(), survey: sp.GetService<IGitSurveyService>())
        {
            BeforeEdit = file => sp.GetRequiredService<ILocalHistoryService>().KeepBeforeOutsideEditAsync(file),
        });
        services.AddSingleton(sp => new Therion.Build.Mapiah.MapiahUpdater(
            MapiahHttp.Value, sp.GetRequiredService<IExternalToolLocator>(),
            sp.GetRequiredService<Therion.Build.Mapiah.MapiahManagedStore>(), new Therion.Build.Mapiah.ProcessMapiahCommandRunner())
        {
            UserAgent = "ThIDE-" + AppEnvironmentInfo.AppVersion().Split(' ')[0].Replace('+', '-'),
            // For trying a compatibility list before it is merged (e.g. the raw URL of a branch).
            CompatUrl = Environment.GetEnvironmentVariable("THIDE_MAPIAH_COMPAT_URL") is { Length: > 0 } compatUrl
                && compatUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? compatUrl : Therion.Build.Mapiah.MapiahCompatManifest.DefaultUrl,
        });
        services.AddSingleton(sp => new Therion.Build.TherionUpdates.TherionUpdater(
            MapiahHttp.Value, sp.GetRequiredService<IExternalToolLocator>(),
            new Therion.Build.Mapiah.MapiahManagedStore(Therion.Build.Mapiah.MapiahManagedStore.DefaultRoot("therion")),
            new Therion.Build.Mapiah.ProcessMapiahCommandRunner(), sp.GetRequiredService<ICompileGate>())
        {
            UserAgent = "ThIDE-" + AppEnvironmentInfo.AppVersion().Split(' ')[0].Replace('+', '-'),
            CompatUrl = Environment.GetEnvironmentVariable("THIDE_THERION_COMPAT_URL") is { Length: > 0 } therionCompatUrl
                && therionCompatUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                ? therionCompatUrl : Therion.Build.TherionUpdates.TherionUpdatePlanner.CompatUrl,
        });
        services.AddSingleton<ITherionUpdateService>(sp => new TherionUpdateService(
            sp.GetRequiredService<Therion.Build.TherionUpdates.TherionUpdater>(), sp.GetRequiredService<IAppSettingsService>(),
            sp.GetService<INotificationService>(), sp.GetService<IShellOpener>(),
            terminal: new Therion.Build.TherionUpdates.TerminalRunner(
                Therion.Build.Mapiah.MapiahManagedStore.DefaultRoot("therion"))));
        services.AddSingleton<IMapiahUpdateService>(sp => new MapiahUpdateService(
            sp.GetRequiredService<Therion.Build.Mapiah.MapiahUpdater>(), sp.GetRequiredService<IAppSettingsService>(),
            sp.GetService<INotificationService>(), sp.GetService<IShellOpener>()));

        // Single-root workspace session (re-org #1�#9) � owns root, active thconfig,
        // the shared object graph and the recursive filesystem watcher.
        services.AddSingleton<IWorkspaceSession, WorkspaceSessionService>();

        // Native OS shell icons for the file-explorer view.
        services.AddSingleton<IFileIconProvider, FileIconProvider>();

        // Destructive filesystem ops (delete → recycle bin / trash). The factory picks
        // the Windows or Unix implementation, isolating per-OS code from the views.
        services.AddSingleton<IFileOperations>(_ => FileOperationsFactory.Create());

        // Native OS shell context menu (Windows only today; no-op elsewhere) — keeps the
        // shell32 interop out of the views and lets the UI hide the entry where unsupported.
        services.AddSingleton<INativeContextMenuService>(_ => NativeContextMenuServiceFactory.Create());

        // Local history: a copy of the project's files at every save, independent of git.
        services.AddSingleton<ILocalHistoryService, LocalHistoryService>();

        // Active-document host (�7.3).
        services.AddSingleton<IDocumentService, DocumentService>();
        services.AddSingleton<IWorkspaceEditService, WorkspaceEditService>();
        // Workspace-level undo of multi-file writes (Edit ▸ Undo <operation>).
        services.AddSingleton<IWorkspaceUndoService, WorkspaceUndoService>();
        services.AddSingleton<IWorkspaceTrustService>(_ => new WorkspaceTrustService(ask: TrustPrompt.AskAsync));
        // Same store, separate answer: the folders where git may run.
        services.AddSingleton<IGitPermission>(sp => (IGitPermission)sp.GetRequiredService<IWorkspaceTrustService>());
        // Where git's and ssh's questions (sign-in, passphrase, host key) are shown: the askpass bridge.
        services.AddSingleton<IAskpassBridge, AskpassBridge>();
        // Every git command ThIDE runs, for the Git log panel (memory only, a fixed-size ring).
        services.AddSingleton(_ => new Therion.Vcs.GitCommandLog());
        services.AddSingleton<GitLogFileWriter>(sp => new GitLogFileWriter(sp.GetRequiredService<Therion.Vcs.GitCommandLog>(),
            sp.GetRequiredService<IAppSettingsService>(), sp.GetService<INotificationService>(), sp.GetService<ILogService>()));
        services.AddSingleton<IExternalCompareService>(sp => new ExternalCompareService(
            sp.GetRequiredService<IAppSettingsService>(), sp.GetRequiredService<IGitService>(), sp.GetService<ILogService>()));
        // Git awareness of the workspace's repository (status, last-commit versions).
        services.AddSingleton<IGitService, GitService>();
        // Sync, commit, fetch, pull, push, clone, put under git; its questions are windows.
        services.AddSingleton<IGitDialogs, Views.GitDialogs>();
        services.AddSingleton<IGitRemoteMemory, GitRemoteMemory>();
        services.AddSingleton<IGitSurveyService>(sp => new GitSurveyService(sp.GetRequiredService<IGitService>(),
            sp.GetRequiredService<IAppSettingsService>(), sp.GetRequiredService<IWorkspaceSession>(), sp.GetService<ITherionCompiler>()));
        services.AddSingleton<IGitSyncService, GitSyncService>();
        // New passages highlighted in the 3D viewer and the Mainline Preview (one switch for both).
        services.AddSingleton<IPassageHighlightService>(sp => new PassageHighlightService(sp.GetService<IGitSurveyService>(),
            sp.GetService<IGitSyncService>(), sp.GetService<IAppSettingsService>()));
        // Same instance, narrow view: the in-app MCP host reads unsaved buffers through this (T-03.2).
        services.AddSingleton<IUnsavedBufferProvider>(sp => (IUnsavedBufferProvider)sp.GetRequiredService<IDocumentService>());
        // Same instance, narrow view: the assistant pane drops code snippets into the active editor (CAP-03).
        services.AddSingleton<ISnippetEditor>(sp => (ISnippetEditor)sp.GetRequiredService<IDocumentService>());

        // Quick-open (Ctrl+P go-to-file) data source (#3).
        services.AddSingleton<QuickOpenProvider>();

        // Bookmarks (B3).
        services.AddSingleton<IBookmarksService, BookmarksService>();

        // thbook documentation lookup (#6) — term→page map + open-at-page in default viewer.
        // PdfPageOpener detects the default PDF app and adapts the page syntax (#2).
        services.AddSingleton<IPdfPageOpener, PdfPageOpener>();
        services.AddSingleton<IThbookDocumentationService, ThbookDocumentationService>();

        // ThIDE User Guide (Help ▸ User Guide) — opens the bundled PDF (built by
        // build/build-user-guide.ps1), falling back to the on-disk Markdown or the online docs.
        services.AddSingleton<IUserGuideService, UserGuideService>();

        // Keyboard shortcuts (�9bis.5a / Decision #29).
        services.AddSingleton<IKeyboardShortcutService, JsonKeyboardShortcutService>();

        // Window-bounds persistence (dock layout is rebuilt fresh each launch).
        services.AddSingleton<ILayoutService, JsonLayoutService>();

        // Application preferences + session restore.
        services.AddSingleton<IAppSettingsService, AppSettingsService>();
        services.AddSingleton<ILogService, LogService>();   // #3 in-app activity log
        services.AddSingleton<INotificationService, NotificationService>();   // toast/bell center
        services.AddSingleton<ICrashRecoveryService, CrashRecoveryService>(); // safe-mode + buffer recovery
        services.AddSingleton<IWorkspaceSymbolIndexStore, WorkspaceSymbolIndexStore>(); // persistent symbol index
        services.AddSingleton<ITelemetryService, LocalTelemetryService>();    // opt-in local telemetry/crash reports
        services.AddSingleton<IScriptHookService, ScriptHookService>();       // scripting/macro hooks
        services.AddSingleton<ITaskRunnerService, TaskRunnerService>();
        services.AddSingleton<IIncomingFolderService, IncomingFolderService>();
        services.AddSingleton<IMacroService>(sp => new MacroService(sp, sp.GetRequiredService<IWorkspaceSession>(), sp.GetRequiredService<IAppSettingsService>(),
            sp.GetRequiredService<IWorkspaceTrustService>(), sp.GetRequiredService<ViewModels.IAutomationOutput>(), sp.GetService<ITaskRunnerService>(), sp.GetService<INotificationService>()));
        // MCP in-app host (T-03.1): the ring-R3 UI seam + the loopback server. Both are cheap to
        // construct; the Kestrel listener only spins up when EnableMcpServer is on (ApplySettingAsync).
        services.AddSingleton<Therion.Mcp.IUiBridge, UiBridge>();
        services.AddSingleton<IMcpHostService, McpHostService>();
        // Assistant pane (AI-07, D-043): the chat loop self-connects to the host above; both stay
        // idle (no HTTP, no model) until the user actually sends a message.
        services.AddSingleton<IAssistantService, AssistantService>();
        services.AddSingleton<IMapRenderService, MapRenderService>();   // in-app rendering
        services.AddSingleton<ICaveview3DAssetHost, Caveview3DAssetHost>(); // loopback asset server
        services.AddSingleton<IStructuralPlotAssetHost, StructuralPlotAssetHost>(); // plot loopback server
        services.AddSingleton<IStationSourceResolver, StationSourceResolver>(); // label → .th span
        services.AddSingleton<IFileAssociationService>(_ => FileAssociationServiceFactory.Create()); // Task 5: OS file associations

        // Shared content ViewModels — singletons so the same instance flows to both
        // the dockable tool wrapper (shown in the UI) and the shell (event wiring).
        services.AddSingleton<ObjectBrowserViewModel>();
        services.AddSingleton<DiagnosticsViewModel>();
        services.AddSingleton<BuildViewModel>();
        services.AddSingleton<WorkspaceExplorerViewModel>();
        services.AddSingleton<XviReferencesViewModel>();
        services.AddSingleton<OutlineViewModel>();   // document outline content VM
        services.AddSingleton<SurveyTreeViewModel>();         // logical survey tree
        services.AddSingleton<ProjectDashboardViewModel>();   // project dashboard
        services.AddSingleton<ProjectAuditViewModel>();       // orphan/dead-file audit
        services.AddSingleton<DataAnalyticsViewModel>();      // analytics
        services.AddSingleton<ILeadStatusStore, LeadStatusStore>();   // lifecycle status
        services.AddSingleton<LeadsViewModel>();              // leads register
        services.AddSingleton<TodoScanViewModel>();           // TODO/FIXME/QM aggregator
        services.AddSingleton<IProjectMetadataStore, ProjectMetadataStore>(); // metadata sidecar
        services.AddSingleton<ProjectMetadataViewModel>();    // project metadata editor
        services.AddSingleton<MediaManagerViewModel>();       // media manager
        services.AddSingleton<LogViewModel>();                // #3 activity log content VM
        services.AddSingleton<LivePreviewViewModel>();        // live centreline preview
        services.AddSingleton<Services.Performance.PerformanceAdvisor>();   // performance profiles follow the open project
        services.AddSingleton<MapViewerViewModel>();          // in-app map viewer
        services.AddSingleton<Model3DViewerViewModel>();      // embedded 3D model viewer
        services.AddSingleton<StructuralGeologyViewModel>();  // plane strike/dip calculator
        services.AddSingleton<AssistantViewModel>();          // AI assistant chat content VM
        services.AddSingleton<MapiahUpdatesViewModel>(sp => new MapiahUpdatesViewModel(
            sp.GetRequiredService<IMapiahUpdateService>(), sp.GetRequiredService<IAppSettingsService>()));
        services.AddSingleton<TherionUpdatesViewModel>(sp => new TherionUpdatesViewModel(
            sp.GetRequiredService<ITherionUpdateService>(), sp.GetRequiredService<IAppSettingsService>(),
            sp.GetRequiredService<Therion.Build.TherionUpdates.TherionUpdater>().CanInstall));
        services.AddSingleton<MapiahLinkViewModel>(sp => new MapiahLinkViewModel(
            sp.GetRequiredService<IMapiahLinkService>(), sp.GetRequiredService<IAppSettingsService>()));
        services.AddSingleton<SettingsViewModel>(sp => new SettingsViewModel(sp.GetRequiredService<IExternalToolLocator>(),
            sp.GetRequiredService<IExternalToolPathOverrides>(), sp.GetRequiredService<MapiahUpdatesViewModel>(),
            sp.GetRequiredService<MapiahLinkViewModel>(), sp.GetRequiredService<TherionUpdatesViewModel>()));
        services.AddSingleton<FileAssociationsViewModel>();   // Task 5: Preferences ▸ File Associations tab
        services.AddSingleton<KeyboardShortcutsViewModel>();
        services.AddSingleton<SearchViewModel>();
        services.AddSingleton<ReplaceInFilesViewModel>();

        // Dock tool wrappers + the VS-classic layout factory.
        services.AddSingleton<WelcomeViewModel>();
        services.AddSingleton<ViewModels.Docking.WelcomeToolViewModel>();
        services.AddSingleton<ViewModels.Docking.WorkspaceExplorerToolViewModel>();
        services.AddSingleton<ViewModels.Docking.ObjectBrowserToolViewModel>();
        services.AddSingleton<ViewModels.Docking.DiagnosticsToolViewModel>();
        services.AddSingleton<ViewModels.Docking.CompilerOutputToolViewModel>();
        services.AddSingleton<ViewModels.Docking.GeneratedFilesToolViewModel>();
        services.AddSingleton<ViewModels.Docking.XviToolViewModel>();
        services.AddSingleton<ViewModels.Docking.OutlineToolViewModel>();
        services.AddSingleton<ViewModels.Docking.ProjectToolViewModel>();
        services.AddSingleton<ViewModels.Docking.LogToolViewModel>();       // #3
        services.AddSingleton<ViewModels.AutomationOutputViewModel>();
        services.AddSingleton<ViewModels.IAutomationOutput>(sp => sp.GetRequiredService<ViewModels.AutomationOutputViewModel>());
        services.AddSingleton<ViewModels.Docking.AutomationToolViewModel>();
        services.AddSingleton<SourceControlViewModel>();
        // One per app, owned by Source Control: its conflicts section and the Merge Conflicts view show it.
        services.AddSingleton<ConflictsViewModel>(sp => sp.GetRequiredService<SourceControlViewModel>().Conflicts);
        services.AddSingleton<ViewModels.Docking.SourceControlToolViewModel>();
        services.AddSingleton<ViewModels.Docking.ConflictsToolViewModel>();
        services.AddSingleton<HistoryViewModel>(sp => new HistoryViewModel(sp.GetRequiredService<IGitService>(), sp.GetService<IGitSyncService>(),
            sp.GetRequiredService<IAppSettingsService>()));
        services.AddSingleton<ViewModels.Docking.HistoryToolViewModel>();
        services.AddSingleton<ChangeReportViewModel>(sp => new ChangeReportViewModel(sp.GetRequiredService<IGitSurveyService>(), sp.GetService<IGitSyncService>(),
            sp.GetService<IPassageHighlightService>()));
        services.AddSingleton<ViewModels.Docking.ChangeReportToolViewModel>();
        services.AddSingleton<IPastBuildDialogs, Views.PastBuildDialogs>();
        services.AddSingleton<IPastBuildService>(sp => new PastBuildService(sp.GetRequiredService<IGitSurveyService>(),
            sp.GetRequiredService<IAppSettingsService>(), sp.GetRequiredService<IWorkspaceSession>(), sp.GetRequiredService<ITherionCompiler>()));
        services.AddSingleton<PastBuildViewModel>(sp => new PastBuildViewModel(sp.GetRequiredService<IPastBuildService>(),
            sp.GetRequiredService<IPastBuildDialogs>(), sp.GetRequiredService<IWorkspaceTrustService>().EnsureTrustedAsync, sp.GetService<IGitSyncService>(),
            folder => sp.GetRequiredService<IWorkspaceTrustService>().Get(folder) == TrustState.Trusted));
        services.AddSingleton<ViewModels.Docking.PastBuildToolViewModel>();
        services.AddSingleton<GitLogViewModel>(sp => new GitLogViewModel(sp.GetRequiredService<Therion.Vcs.GitCommandLog>()));
        services.AddSingleton<ViewModels.Docking.GitLogToolViewModel>();
        services.AddSingleton<IGitLineService>(sp => new GitLineService(sp.GetRequiredService<IGitService>(), sp.GetRequiredService<IDocumentService>()));
        services.AddSingleton<ViewModels.Docking.LivePreviewToolViewModel>();
        services.AddSingleton<ViewModels.Docking.MapViewerToolViewModel>();
        services.AddSingleton<ViewModels.Docking.Model3DViewerToolViewModel>();
        services.AddSingleton<ViewModels.Docking.StructuralGeologyToolViewModel>();
        services.AddSingleton<ViewModels.Docking.StructuralPlotToolViewModel>();
        services.AddSingleton<ViewModels.Docking.StructuralStereonetToolViewModel>();
        services.AddSingleton<ViewModels.Docking.AssistantToolViewModel>();
        services.AddSingleton<ViewModels.Docking.SettingsToolViewModel>();

        // Blender Animation module (BLEND) — locator + headless runner + render service (convert →
        // generate → render), user preset store, and the workspace source provider. The dock tool
        // wrapper + Tools-menu entry are added with the view.
        services.AddSingleton(_ => new Therion.Blender.Execution.BlenderLocator(new Therion.Blender.Execution.ProcessBlenderProbe()));
        services.AddSingleton(_ => new Therion.Blender.Execution.BlenderRunner(new Therion.Blender.Execution.RealBlenderProcessLauncher()));
        services.AddSingleton(_ => new Therion.Blender.Presets.PresetStore(BlenderPresetsDirectory()));
        services.AddSingleton<IBlenderSourceProvider>(sp =>
            new BlenderSourceProvider(
                () => sp.GetRequiredService<IWorkspaceSession>().RootPath,
                sp.GetRequiredService<IOutputArtifactCollector>(),
                () => BlenderSourceProvider.OpenLeads(
                    sp.GetRequiredService<IDocumentService>().Workspace,
                    sp.GetRequiredService<ILeadStatusStore>(),
                    sp.GetRequiredService<IWorkspaceSession>().RootPath),
                new BlenderModelReExporter(
                    () => sp.GetRequiredService<IWorkspaceSession>().ActiveThconfig?.FullPath,
                    sp.GetRequiredService<ITherionCompiler>(),
                    BlenderModelReExporter.DefaultRoot()),
                () => BlenderSourceProvider.NewestSource(
                    sp.GetRequiredService<IDocumentService>().Workspace,
                    sp.GetRequiredService<IWorkspaceSession>().ActiveThconfig?.FullPath)));
        // Renders run one at a time, whoever starts them (the panel, agents through the in-app MCP
        // server): a second one waits in the queue. The queue keeps its jobs in a small file, so a
        // render that ThIDE was closed in the middle of (not cancelled) goes on at the next start.
        services.AddSingleton(_ => new Therion.Blender.Execution.RenderQueue(Path.Combine(BlenderJobRoot(), RenderQueueFileName)));
        services.AddSingleton<Therion.Blender.IBlenderRenderService>(sp =>
        {
            var service = new Therion.Blender.Execution.BlenderRenderService(
                sp.GetRequiredService<Therion.Blender.Execution.BlenderLocator>(),
                sp.GetRequiredService<Therion.Blender.Execution.BlenderRunner>(),
                BlenderJobRoot(),
                blenderOverride: () => BlenderOverridePath(sp));
            // Job folders left by failed or cancelled renders hold only scratch and a log; a week is
            // long enough to read the log.
            _ = System.Threading.Tasks.Task.Run(() => service.PruneJobFolders(TimeSpan.FromDays(7)));
            var queued = new Therion.Blender.Execution.QueuedRenderService(
                service, sp.GetRequiredService<Therion.Blender.Execution.RenderQueue>(), Path.Combine(BlenderJobRoot(), "queue"));
            if (queued.Queue.Interrupted.Count > 0) _ = System.Threading.Tasks.Task.Run(queued.ResumeInterrupted);
            return queued;
        });
        services.AddSingleton<IBlenderGuiLauncher>(sp =>
            new BlenderGuiLauncher(sp.GetRequiredService<Therion.Blender.Execution.BlenderLocator>(), () => BlenderOverridePath(sp)));
        // The same renderer, sources and presets, lent to the in-app MCP server's render tools.
        services.AddSingleton<Therion.Mcp.IBlenderRenderHost>(sp => new McpBlenderRenderHost(
            sp.GetRequiredService<Therion.Blender.IBlenderRenderService>(),
            sp.GetRequiredService<IBlenderSourceProvider>(),
            sp.GetRequiredService<Therion.Blender.Presets.PresetStore>()));
        services.AddSingleton<BlenderAnimationViewModel>();
        services.AddSingleton<ViewModels.Docking.BlenderAnimationToolViewModel>();

        services.AddSingleton<Docking.DockFactory>();

        services.AddTransient<MainWindowViewModel>();

        // fail-fast DI validation. ValidateScopes catches captive/scoped-from-root misuse;
        // we then eagerly resolve the critical singletons so a missing/broken registration throws
        // at startup with a clear stack rather than NRE-ing deep in the UI later. (We deliberately
        // don't use ValidateOnBuild — it would also construct the transient MainWindowViewModel,
        // whose ctor has start-up side effects, an extra throwaway time.)
        _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        ValidateCriticalServices(_provider);
        return _provider;
    }

    /// <summary>
    /// eagerly resolves the services/tool view-models the shell can't run without, so a
    /// composition error surfaces immediately at startup. The DockFactory pulls in every dockable
    /// tool VM, and the document/workspace/build services cover the rest of the graph.
    /// </summary>
    private static void ValidateCriticalServices(IServiceProvider provider)
    {
        provider.GetRequiredService<ILogService>();
        provider.GetRequiredService<INotificationService>();
        provider.GetRequiredService<ICrashRecoveryService>();
        provider.GetRequiredService<IWorkspaceSymbolIndexStore>();
        provider.GetRequiredService<ITelemetryService>();
        provider.GetRequiredService<IWorkspaceSession>();
        provider.GetRequiredService<IDocumentService>();
        provider.GetRequiredService<ILocalHistoryService>();  // records from the first save on
        provider.GetRequiredService<ILayoutService>();
        provider.GetRequiredService<IAppSettingsService>();
        provider.GetRequiredService<IKeyboardShortcutService>();
        provider.GetRequiredService<ViewModels.BuildViewModel>();
        provider.GetRequiredService<Docking.DockFactory>();   // resolves all tool view-models
    }
}
