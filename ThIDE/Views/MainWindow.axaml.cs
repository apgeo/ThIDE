using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using Microsoft.Extensions.DependencyInjection;
using Therion.Processing.Abstractions;
using ThIDE.Services;
using ThIDE.ViewModels;

namespace ThIDE.Views;

public partial class MainWindow : Window
{
    private static readonly HashSet<string> OpenableExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".th", ".th2", ".thconfig", ".thc", "" };

    private IKeyboardShortcutService? _shortcuts;
    // Full screen is a view-only concern (WindowState), so it has no ViewModel command to bind.
    private ICommand? _toggleFullScreenCommand;
    private ILayoutService? _layout;
    private IGlobalHotkeyService? _globalHotkey;
    private ICrashRecoveryService? _crashRecovery;
    // Main-window close sequence: the unsaved-changes prompt (answered, or showing) and the OS shutdown.
    private readonly ExitFlow _exit;
    private IMcpHostService? _mcpHost;

    // System-wide build hotkey (Ctrl+Alt+B): triggers a compile even when the app isn't
    // focused, marshalled onto the UI thread (#3). No-op on platforms without support.
    // Opt-in (EnableGlobalBuildHotkey): on Windows it also captures AltGr+B, a character key on
    // several layouts, so it is registered only while the setting is on and follows its changes.
    private void AttachGlobalHotkey(MainWindowViewModel vm)
    {
        var settings = AppServices.Provider.GetService<IAppSettingsService>();
        if (settings is null) return;
        void Sync()
        {
            var wanted = settings.Current.EnableGlobalBuildHotkey;
            if (wanted == (_globalHotkey is not null)) return;
            if (!wanted)
            {
                _globalHotkey!.Dispose();
                _globalHotkey = null;
                return;
            }
            // A fresh instance each time: a disposed hotkey service cannot be started again.
            var hotkey = GlobalHotkeyServiceFactory.Create();
            hotkey.BuildHotkeyPressed += (_, _) =>
                Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                {
                    if (vm.Build.BuildCommand.CanExecute(null)) vm.Build.BuildCommand.Execute(null);
                });
            hotkey.Start();
            _globalHotkey = hotkey;
        }
        Sync();
        settings.Changed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Sync);
    }

    public MainWindow()
    {
        InitializeComponent();
        _exit = new ExitFlow(
            () => DataContext is MainWindowViewModel { HasUnsavedDocuments: true },
            () => DataContext is MainWindowViewModel vm ? vm.ConfirmCloseAsync() : System.Threading.Tasks.Task.FromResult(true),
            Close,
            // Every render in the queue counts, whoever started it (the panel, an agent, a restart).
            jobRunning: () => AppServices.Provider.GetService<BlenderAnimationViewModel>() is { IsJobRunning: true }
                              || AppServices.Provider.GetService<Therion.Blender.Execution.RenderQueue>()?.Jobs.Any(j => !j.IsFinished) == true,
            confirmStopJobAsync: () => new ConfirmDialog(ThIDE.Resources.Tr.Get("Exit_RenderRunningTitle"),
                ThIDE.Resources.Tr.Get("Exit_RenderRunningMsg"), ThIDE.Resources.Tr.Get("Exit_StopRenderAndClose")).ShowAsync(this),
            // The queue first: it stops Blender and keeps its renders for the next start to go on with.
            stopJob: () =>
            {
                AppServices.Provider.GetService<Therion.Blender.Execution.RenderQueue>()?.Shutdown(System.TimeSpan.FromSeconds(5));
                AppServices.Provider.GetService<BlenderAnimationViewModel>()?.StopJob();
            });
        // Ctrl+Tab document switching is registered in the tunnel phase so it fires before any
        // focused child (the dock tab-strip, toolbar, menu, editor) can swallow it — otherwise it
        // only works while the editor is focused and dies once focus lands on the toolbar (#4).
        AddHandler(KeyDownEvent, OnTunnelKeyDown, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // Ctrl release commits the switcher selection (Alt+Tab style); also tunnelled.
        AddHandler(KeyUpEvent, OnTunnelKeyUp, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        // Back in the window: someone may have used git in a terminal meanwhile. This refresh may
        // write back git's index, which keeps later background status runs fast.
        Activated += (_, _) => AppServices.Provider.GetService<IGitService>()?.RequestRefresh(refreshIndex: true);
        Opened += (_, _) =>
        {
            if (DataContext is MainWindowViewModel vm)
            {
                vm.AttachStoragePicker(new AvaloniaStoragePicker(this));
                AttachLayout(vm);
                AttachKeyboardShortcuts(vm);
                vm.RecentFilesChanged += (_, _) => { BuildRecentMenu(vm); BuildRecentDirectoriesMenu(vm); };
                vm.ConfirmLoadFolderRequested += (_, path) => _ = ConfirmLoadFolderAsync(vm, path);
                // Command-palette (#4) view actions: open windows / settings.
                vm.ShowPreferencesRequested += (_, section) => _ = OpenPreferences(section);
                // The Assistant's "No model answers at …" note opens Settings at the page that holds the endpoint.
                if (vm.AssistantTool?.Assistant is { } assistant)
                    assistant.OpenSettingsRequested += (_, section) => _ = OpenPreferences(section);
                vm.ShowAboutRequested       += (_, _) => OnAboutClick(this, new Avalonia.Interactivity.RoutedEventArgs());
                vm.ShowThbookRequested      += (_, _) => OnOpenThbook(this, new Avalonia.Interactivity.RoutedEventArgs());
                vm.ShowBookmarksRequested   += (_, _) => OnBookmarksClick(this, new Avalonia.Interactivity.RoutedEventArgs());
                vm.ShowRelationalMapRequested += (_, _) => OnRelationalMapClick(this, new Avalonia.Interactivity.RoutedEventArgs());
                // Command-palette entries for the Tools calculators + Help ▸ Debug Info (window-hosted).
                vm.ShowToolWindowRequested += (_, key) =>
                {
                    var args = new Avalonia.Interactivity.RoutedEventArgs();
                    switch (key)
                    {
                        case "unit": OnUnitConverter(this, args); break;
                        case "coord": OnCoordinateConverter(this, args); break;
                        case "declination": OnDeclinationCalculator(this, args); break;
                        case "debuginfo": OnDebugInfoClick(this, args); break;
                    }
                };
                vm.Build.QuickExportRequested += (_, _) => _ = ShowQuickExportAsync(vm);
                if (AppServices.Provider.GetService<Services.Performance.PerformanceAdvisor>() is { } advisor)
                    advisor.ShowDetailsRequested += (_, _) => ShowPerformanceWindow();
                vm.ScaffoldProjectRequested += (_, mode) => _ = ShowScaffoldProjectAsync(vm, mode);
                vm.LinkSurveyRequested += (_, _) => _ = ShowLinkSurveyAsync(null, 0);
                vm.MeshSurveyRequested += (_, _) => ShowMeshSurvey(vm);
                vm.NewFileRequested += (_, folder) => _ = ShowNewFileAsync(folder);
                vm.NewProjectRequested += (_, _) => _ = ShowNewProjectAsync();
                vm.NewTripRequested += (_, _) => _ = ShowNewTripAsync();
                vm.BatchBuildRequested += (_, entries) => _ = ShowBatchBuildAsync(vm, entries);
                vm.Diagnostics.FixRequested += (_, d) => _ = FixOneAsync(d);
                vm.SyncMapsRequested += (_, _) => _ = SyncMapsAsync();
                vm.SuggestEquatesRequested += (_, _) => _ = SuggestEquatesAsync();
                vm.FormatAllRequested += (_, _) => _ = FormatAllAsync();
                vm.NormalizeProjectRequested += (_, _) => _ = NormalizeProjectAsync();
                vm.RenumberStationsRequested += (_, _) => _ = RenumberStationsAsync();
                vm.ExportSingleThRequested += (_, _) => _ = ExportSingleThAsync(vm);
                // Compare with last commit (from the Explorer, the Source Control panel or a tab).
                vm.SourceControl.CompareRequested += (_, c) => ShowDiff(c);
                vm.SourceControl.BranchMenuRequested += (_, _) => _ = ShowBranchMenuAsync(vm.SourceControl);
                vm.History.CompareRequested += (_, c) => ShowDiff(c);
                // The same comparisons in the compare program chosen in Settings ▸ Git.
                vm.SourceControl.ExternalCompareRequested += (_, c) => _ = OpenExternalCompareAsync(this, c);
                vm.History.ExternalCompareRequested += (_, c) => _ = OpenExternalCompareAsync(this, c);
                vm.History.CompareFailed += (_, message) =>
                    _ = new MessageDialog(ThIDE.Resources.Tr.Get("Tool_History"), message).ShowAsync(this);
                if (AppServices.Provider.GetService<IGitLineService>() is { } gitLines)
                    gitLines.BlameFailed += (_, message) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                        _ = new MessageDialog(ThIDE.Resources.Tr.Get("Git_Blame_Menu"), message).ShowAsync(this));
                vm.SourceControl.ShowInMapiahFailed += (_, message) =>
                    _ = new MessageDialog(ThIDE.Resources.Tr.Get("Git_ShowChangesInMapiah"), message).ShowAsync(this);
                vm.SourceControl.CompareFailed += (_, message) =>
                    _ = new MessageDialog(ThIDE.Resources.Tr.Get("Git_CompareWithLastCommit"), message).ShowAsync(this);
                // Mine, the common ancestor and theirs of a file in conflict (Merge Conflicts, or an editor's conflict block).
                vm.SourceControl.Conflicts.CompareRequested += (_, c) => new MergeCompareDialog(c).Show(this);
                vm.SourceControl.Conflicts.CompareFailed += (_, message) =>
                    _ = new MessageDialog(ThIDE.Resources.Tr.Get("Git_Conflict_Compare"), message).ShowAsync(this);
                vm.SourceControl.Conflicts.CombineFailed += (_, message) =>
                    _ = new MessageDialog(ThIDE.Resources.Tr.Get("Git_Conflict_Combine"), message).ShowAsync(this);
                if (AppServices.Provider.GetService<IMacroService>() is MacroService macroService)
                {
                    macroService.AskVariables = m => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => AskMacroVariablesAsync(m));
                    macroService.ConfirmApply = (m, p) => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(() => ConfirmMacroAsync(m, p));
                }
                if (AppServices.Provider.GetService<IIncomingFolderService>() is { } incoming)
                {
                    incoming.ImportRequested += (_, path) => Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = ImportArrivedAsync(vm, path));
                    incoming.Changed += (_, _) => vm.RefreshWatchIncoming();
                }
                vm.LocalHistoryRequested += (_, path) => ShowLocalHistory(path);
                vm.MissingFilesRequested += (_, _) => ShowMissingFiles();
                ThIDE.Editor.TherionTextEditor.LocalHistoryRequested += (_, path) =>
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => ShowLocalHistory(path));
                vm.Diagnostics.FixAllRequested += (_, code) => _ = FixAllAsync(vm, code);
                vm.RecoveryBanner.Confirm = question => new ConfirmDialog(ThIDE.Resources.Tr.Get("Notif_RecoveredTitle"), question,
                    ThIDE.Resources.Tr.Get("Notif_DiscardRecovered")).ShowAsync(this);
                ThIDE.ViewModels.Docking.FileDocumentViewModel.FixPathSeparatorsInWorkspaceRequested += (_, doc) =>
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = FixPathSeparatorsInWorkspaceAsync(doc.FilePath));
                ThIDE.Editor.TherionTextEditor.LinkSurveyRequested += (_, req) =>
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => _ = ShowLinkSurveyAsync(req.FilePath, req.Caret));
                BuildRecentMenu(vm);
                BuildRecentDirectoriesMenu(vm);
                // The layout rendered without crashing — clear the crash sentinel so the next
                // launch trusts it (deferred so the dock has finished materializing).
                Avalonia.Threading.Dispatcher.UIThread.Post(
                    () => vm.Factory.ConfirmLayoutLoaded(),
                    Avalonia.Threading.DispatcherPriority.Background);
                StartAutosave();
                AttachGlobalHotkey(vm);
                AttachNotifications(vm);                 // toast layer
                StartModalDesyncWatchdog();              // un-freeze a window left disabled by a modal
                OpenStartupFileArgs(vm);                 // "open with" / file association
                // Therion and Mapiah updates: each asks once, then checks daily. Not in a session driven by UI automation
                // (UI tests), where a question popping up after 20 s would land under a test's clicks.
                if (Environment.GetEnvironmentVariable(ThIDE.Services.UiAutomation.UiAutomationHost.EnableVariable) != "1")
                {
                    AppServices.Provider.GetService<ITherionUpdateService>()?.Start();
                    AppServices.Provider.GetService<IMapiahUpdateService>()?.Start();
                }
                AttachTherionUpdates(vm);
                AttachMapiahUpdateIndicator();
                AttachMapiahLink();
                // mirror the active editor's selection stats into the status bar.
                ThIDE.Editor.TherionTextEditor.SelectionStatsChanged += (_, s) =>
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => vm.SetSelectionStats(s.Chars, s.Lines));
            }
            try
            {
                if (AppServices.Provider.GetService<IDocumentService>() is { } docs)
                {
                    docs.FindReferencesRequested += (_, term) => ShowFindReferences(term);
                    docs.RenameSymbolRequested += (_, args) => _ = HandleRenameSymbolAsync(args.Raw, args.Kind);
                    docs.FindAllReferencesRequested += (_, args) => HandleFindAllReferences(args.Raw, args.Kind, args.FilePath, args.Offset);
                }
                AttachSnippetCatalog();
                AttachAutomationPanel();
                _crashRecovery = AppServices.Provider.GetService<ICrashRecoveryService>();
                _mcpHost = AppServices.Provider.GetService<IMcpHostService>();
            }
            catch { /* design-time / no container */ }
        };

        // Persist when focus leaves the app — covers a debugger stop that never fires Closing.
        Deactivated += (_, _) =>
        {
            (DataContext as MainWindowViewModel)?.AutoSaveOnFocusLoss();
            PersistAll();
            PersistRecoveryBuffers();
        };
        // A clean close clears the crash sentinel + recovery buffers so the next launch
        // doesn't enter safe mode or offer stale recovery.
        Closing += async (_, e) =>
        {
            // Unsaved documents: hold the close, ask Save all / Don't save / Cancel, then close again.
            // An OS shutdown cannot wait for the answer, so it keeps the recovery buffers instead.
            var step = _exit.OnClosing(e.CloseReason == WindowCloseReason.OSShutdown);
            if (step is ExitStep.Ask or ExitStep.Wait)
            {
                e.Cancel = true;
                if (step == ExitStep.Ask) await _exit.AskAsync();
                return;
            }
            bool keepRecovery = step == ExitStep.ExitKeepingRecovery;
            if (keepRecovery) PersistRecoveryBuffers();

            _autosaveTimer?.Stop();
            PersistAll();
            _crashRecovery?.MarkCleanShutdown(keepRecovery);
            // The versions of a Save all just before closing are still being written.
            try { AppServices.Provider.GetService<ILocalHistoryService>()?.Flush(TimeSpan.FromSeconds(5)); } catch (InvalidOperationException) { /* no container */ }
            _globalHotkey?.Dispose();
            _modalWatchdog?.Dispose();
            // Remove the discovery file at once (no host should reconnect to a dying port) and stop the
            // listener without blocking the UI thread — a blocking wait can deadlock Kestrel's drain
            // against an in-flight request that is itself marshalling to this thread (code review).
            try { _mcpHost?.RequestShutdown(); } catch { /* exiting */ }
        };

        // Drag-and-drop file open (#17).
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    // ----- recent files menu (#8) ----------------------------------------
    // Recent files are grouped per type (thconfig / th / th2 / other), capped at 8 per
    // group, with a separator between groups. Rebuilt whenever the persisted list changes.

    private static readonly (string Label, string[] Exts)[] RecentGroups =
    {
        ("Configurations", new[] { ".thconfig", ".thc" }),
        ("Surveys",        new[] { ".th" }),
        ("Sketches",       new[] { ".th2" }),
        ("Other",          Array.Empty<string>()),
    };

    private void BuildRecentMenu(MainWindowViewModel vm)
    {
        if (this.FindControl<MenuItem>("RecentMenu") is not { } menu) return;
        var items = new List<Control>();

        // pinned files first, in their own group; each can be unpinned.
        var pinned = vm.PinnedRecentFiles;
        if (pinned.Count > 0)
        {
            foreach (var path in pinned) items.Add(RecentItem(vm, path, isPinned: true));
            items.Add(new Separator());
        }

        var recent = vm.RecentFiles;
        for (int g = 0; g < RecentGroups.Length; g++)
        {
            var (_, exts) = RecentGroups[g];
            var groupFiles = new List<string>();
            foreach (var path in recent)
            {
                if (pinned.Contains(path, Therion.Workspace.Editing.FilePaths.Comparer)) continue;   // shown in pinned group
                var ext = Path.GetExtension(path);
                bool inGroup = exts.Length == 0
                    ? !RecentGroupedExts.Contains(ext)         // "Other": anything not in a named group
                    : Array.Exists(exts, x => string.Equals(x, ext, StringComparison.OrdinalIgnoreCase));
                if (inGroup) groupFiles.Add(path);
                if (groupFiles.Count == 8) break;              // cap per type (#8)
            }
            if (groupFiles.Count == 0) continue;

            if (items.Count > 0 && items[^1] is not Separator) items.Add(new Separator());
            foreach (var path in groupFiles) items.Add(RecentItem(vm, path, isPinned: false));
        }

        if (items.Count == 0)
            items.Add(new MenuItem { Header = ThIDE.Resources.Tr.Get("Recent_NoFiles"), IsEnabled = false });
        else
        {
            items.Add(new Separator());
            items.Add(new MenuItem { Header = ThIDE.Resources.Tr.Get("Recent_ClearFiles"), Command = vm.ClearRecentCommand });
        }
        menu.ItemsSource = items;
    }

    // Closes the top menu after a recent-file/directory item is chosen. The open commands run
    // asynchronously, which suppresses the menu's normal click-to-close, leaving it open as though
    // the click did nothing.
    private void CloseMainMenu(object? sender, RoutedEventArgs e) =>
        this.FindControl<Menu>("MainMenu")?.Close();

    // a recent/pinned file entry — opens on click; right-click pins or unpins it.
    private MenuItem RecentItem(MainWindowViewModel vm, string path, bool isPinned)
    {
        var item = new MenuItem
        {
            Command = vm.OpenRecentCommand,
            CommandParameter = path,
            [ToolTip.TipProperty] = path,
        };
        item.Header = DataLabel.For(item, (isPinned ? "📌 " : string.Empty) + Path.GetFileName(path));
        // The open command runs async, so the menu doesn't auto-close on click and lingers open as
        // if nothing happened; close it explicitly once the item is invoked.
        item.Click += CloseMainMenu;
        var toggle = new MenuItem
        {
            Header = ThIDE.Resources.Tr.Get(isPinned ? "Recent_Unpin" : "Recent_Pin"),
            Command = isPinned ? vm.UnpinRecentCommand : vm.PinRecentCommand,
            CommandParameter = path,
        };
        item.ContextMenu = new ContextMenu { ItemsSource = new[] { toggle } };
        return item;
    }

    private static readonly HashSet<string> RecentGroupedExts =
        new(StringComparer.OrdinalIgnoreCase) { ".thconfig", ".thc", ".th", ".th2" };

    // ----- recent directories menu --------------------------------------------
    // Working directories (workspace roots) the user has opened, most-recent first. Each entry
    // re-opens that folder as the workspace; the full path is shown on hover.

    private void BuildRecentDirectoriesMenu(MainWindowViewModel vm)
    {
        if (this.FindControl<MenuItem>("RecentDirectoriesMenu") is not { } menu) return;
        var items = new List<Control>();

        foreach (var dir in vm.RecentDirectories)
        {
            var item = new MenuItem
            {
                Command = vm.OpenRecentDirectoryCommand,
                CommandParameter = dir,
                [ToolTip.TipProperty] = dir,
            };
            item.Header = DataLabel.For(item, RecentDirectoryLabel(dir));
            item.Click += CloseMainMenu;   // async open → close the lingering menu explicitly
            items.Add(item);
        }

        if (items.Count == 0)
            items.Add(new MenuItem { Header = ThIDE.Resources.Tr.Get("Recent_NoDirectories"), IsEnabled = false });
        else
        {
            items.Add(new Separator());
            items.Add(new MenuItem { Header = ThIDE.Resources.Tr.Get("Recent_ClearDirectories"), Command = vm.ClearRecentDirectoriesCommand });
        }
        menu.ItemsSource = items;
    }

    // A directory's display label: the leaf folder name, plus its parent for context (e.g.
    // "caves › vladusca"). Falls back to the raw path for drive roots.
    private static string RecentDirectoryLabel(string dir)
    {
        try
        {
            var trimmed = Path.TrimEndingDirectorySeparator(dir);
            var leaf = Path.GetFileName(trimmed);
            if (string.IsNullOrEmpty(leaf)) return dir;   // a drive root such as "C:\"
            var parent = Path.GetFileName(Path.GetDirectoryName(trimmed) ?? string.Empty);
            return string.IsNullOrEmpty(parent) ? leaf : $"{parent} › {leaf}";
        }
        catch { return dir; }
    }

    // ----- bookmarks window (B3) -----------------------------------------

    private BookmarksWindow? _bookmarksWindow;

    private void OnBookmarksClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_bookmarksWindow is null || !_bookmarksWindow.IsVisible)
        {
            _bookmarksWindow = new BookmarksWindow { ShowInTaskbar = false };
            _bookmarksWindow.Show(this);
        }
        else
        {
            _bookmarksWindow.Activate();
        }
    }

    // ----- relational map window (object-relational tree diagram) ---------

    private RelationalMapWindow? _relationalMapWindow;

    // Help ▸ About (#1).
    private async void OnAboutClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        IThbookDocumentationService? thbook = null;
        try { thbook = AppServices.Provider.GetService<IThbookDocumentationService>(); } catch { }
        await new AboutWindow(thbook).ShowDialog(this);
    }

    // Help ▸ Debug Info (#2): a copyable diagnostic report for issue reports.
    private async void OnDebugInfoClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => await new DebugInfoWindow().ShowDialog(this);

    // Help ▸ Performance, and the status bar's "Slow" chip.
    private void OnPerformanceClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => ShowPerformanceWindow();

    // One Performance window: asking again brings the open one forward (it follows the open project).
    private PerformanceWindow? _performanceWindow;

    private void ShowPerformanceWindow()
    {
        if (_performanceWindow is { } open) { open.Activate(); return; }
        var w = new PerformanceWindow();
        w.Closed += (_, _) => { if (ReferenceEquals(_performanceWindow, w)) _performanceWindow = null; };
        _performanceWindow = w;
        w.Show(this);
    }

    // Help ▸ Therion Book: open the bundled thbook PDF at page 1 (#1).
    private void OnOpenThbook(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        try { AppServices.Provider.GetService<IThbookDocumentationService>()?.OpenAtPage(1); } catch { }
    }

    private void OnRelationalMapClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (_relationalMapWindow is { } w && w.IsVisible) { w.Activate(); return; }

        IDocumentService? docs = null;
        IWorkspaceSession? session = null;
        try
        {
            docs = AppServices.Provider.GetService<IDocumentService>();
            session = AppServices.Provider.GetService<IWorkspaceSession>();
        }
        catch { /* design-time / no container */ }
        if (docs is null) return;

        var vm = new RelationalMapViewModel(docs, session);
        _relationalMapWindow = new RelationalMapWindow { DataContext = vm };
        _relationalMapWindow.Closed += (_, _) => { _relationalMapWindow = null; vm.Dispose(); };
        _relationalMapWindow.Show(this);
    }

    // ----- Edit menu → active editor (#11) --------------------------------
    // The shell Edit/Search menus act on the most-recently focused editor.

    // Targets the ACTIVE document's editor first (so Find/Edit work right after a file is
    // opened via navigation, before it's been clicked into), falling back to the last focused
    // editor for design-time / no-active-document cases (#9).
    private static ThIDE.Editor.TherionTextEditor? ActiveEditor
    {
        get
        {
            try
            {
                var path = AppServices.Provider.GetService<IDocumentService>()?.Active?.FilePath;
                if (ThIDE.Editor.TherionTextEditor.ForPath(path) is { } ed) return ed;
            }
            catch { /* design-time / no container */ }
            return ThIDE.Editor.TherionTextEditor.LastFocused;
        }
    }

    private void OnEditUndo(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.MenuUndo();
    private void OnEditRedo(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.MenuRedo();
    private void OnEditGoToDefinition(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.GoToDefinitionAtCaret();
    private void OnEditPeekDefinition(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.PeekDefinition();
    private void OnEditFindReferences(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.StartFindAllReferences();
    private void OnEditRenameSymbol(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.StartRename();
    private void OnEditCut(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.MenuCut();
    private void OnEditCopy(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.MenuCopy();
    private void OnEditPaste(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.MenuPaste();
    private void OnEditPasteShots(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.MenuPasteShots();
    private void OnEditDelete(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.MenuDelete();
    private void OnEditSelectAll(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.MenuSelectAll();
    private void OnEditUpper(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.MenuUpperCase();
    private void OnEditLower(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.MenuLowerCase();
    private void OnEditToggleComment(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.MenuToggleComment();
    private void OnEditEncloseRegion(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.MenuEncloseInRegion();
    private void OnEditFoldAll(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.MenuFoldAll();
    private void OnEditUnfoldAll(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.MenuUnfoldAll();
    private void OnEditAddBookmark(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.MenuAddBookmark();

    // ----- Search menu (#12) ----------------------------------------------

    private void OnSearchFind(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.MenuFind();
    private void OnSearchReplace(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ActiveEditor?.MenuReplace();
    private void OnSearchFindInFiles(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ShowSearch();
    private void OnSearchReplaceInFiles(object? s, Avalonia.Interactivity.RoutedEventArgs e) => ShowReplace();

    private async void OnSearchGoTo(object? s, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (ActiveEditor is not { } ed) return;
        var input = await new InputDialog(ThIDE.Resources.Tr.Get("Ed_GoToLineTitle"),
            string.Format(ThIDE.Resources.Tr.Get("GoTo_LinePrompt"), ed.LineCount), ed.CurrentLine.ToString()).ShowAsync(this);
        if (GoToLineInput.TryResolve(input, ed.LineCount, out var line, out var problem)) ed.GoToLine(line);
        else if (problem is not null)
            AppServices.Provider.GetService<INotificationService>()?.Warning(ThIDE.Resources.Tr.Get("Ed_GoToLineTitle"), problem);
    }

    // ----- full screen (#8) ----------------------------------------------

    private void OnToggleFullScreen(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => ToggleFullScreen();

    private void ToggleFullScreen() =>
        WindowState = WindowState == WindowState.FullScreen ? WindowState.Normal : WindowState.FullScreen;

    // Go-to-File typed a directory path: confirm, then load it as the active workspace (#3).
    private async System.Threading.Tasks.Task ConfirmLoadFolderAsync(MainWindowViewModel vm, string path)
    {
        var ok = new Button { Content = ThIDE.Resources.Tr.Get("Ctx_Open"), IsDefault = true, MinWidth = 80 };
        var cancel = new Button { Content = ThIDE.Resources.Tr.Get("Common_Cancel"), IsCancel = true, MinWidth = 80 };
        var dialog = new Window
        {
            Title = ThIDE.Resources.Tr.Get("Dlg_LoadFolderTitle"),
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 12,
                Children =
                {
                    new TextBlock { Text = ThIDE.Resources.Tr.Get("Dlg_LoadFolderMsg") + "\n\n" + path, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                    new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8,
                        HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right, Children = { cancel, ok } },
                },
            },
        };
        Avalonia.Automation.AutomationProperties.SetAutomationId(dialog, "LoadFolder.Window");
        Avalonia.Automation.AutomationProperties.SetAutomationId(ok, "LoadFolder.Open");
        Avalonia.Automation.AutomationProperties.SetAutomationId(cancel, "LoadFolder.Cancel");
        bool confirmed = false;
        ok.Click += (_, _) => { confirmed = true; dialog.Close(); };
        cancel.Click += (_, _) => dialog.Close();
        await dialog.ShowDialog(this);
        if (confirmed) await vm.OpenFolderPathAsync(path);
    }

    // Global Ctrl+Tab / Ctrl+Shift+Tab editor-document switcher overlay (#2/#4). Tunnel phase =
    // focus-agnostic, so it works whether the editor, toolbar, menu or a panel has focus.
    private void OnTunnelKeyDown(object? sender, KeyEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm) return;

        // Escape dismisses the switcher without changing the active document.
        if (e.Key == Key.Escape && vm.DocumentSwitcher.IsOpen)
        {
            vm.CancelDocumentSwitcher();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Tab && (e.KeyModifiers & KeyModifiers.Control) != 0)
        {
            bool forward = (e.KeyModifiers & KeyModifiers.Shift) == 0;
            vm.ShowOrAdvanceDocumentSwitcher(forward);
            e.Handled = true;
        }
    }

    // Releasing Ctrl commits the switcher's highlighted document (Alt+Tab style).
    private void OnTunnelKeyUp(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftCtrl or Key.RightCtrl)
            (DataContext as MainWindowViewModel)?.CommitDocumentSwitcher();
    }

    // No hardcoded shell gestures: every one of them is a Window.KeyBinding rebuilt from
    // IKeyboardShortcutService (see RebuildKeyBindings), so all are rebindable in
    // Settings ▸ Keyboard. base.OnKeyDown evaluates those bindings.

    // ----- diff editor ----------------------------------------
    // A comparison opens in its own window, beside the main one (not modal: several can be open).
    /// <summary>Opens <paramref name="request"/> in the external compare program; says why when it cannot.</summary>
    internal static async System.Threading.Tasks.Task OpenExternalCompareAsync(Window owner, ThIDE.ViewModels.CompareRequest request)
    {
        if (AppServices.Provider.GetService<IExternalCompareService>() is not { } compare) return;
        var problem = await compare.OpenAsync(request.Title, request.LeftLabel, request.LeftText, request.RightLabel, request.RightText, request.External);
        if (problem is not null)
            await new MessageDialog(ThIDE.Resources.Tr.Get("Git_Compare_External"), problem).ShowAsync(owner);
    }

    private void ShowDiff(ThIDE.ViewModels.CompareRequest request)
    {
        var documents = AppServices.Provider.GetService<IDocumentService>();
        new DiffEditorWindow(new DiffEditorViewModel(request, documents)).Show(this);
    }

    // ----- local history ---------------------------------------
    // Beside the main window, like the diff editor: a file's versions, or the files that are gone.
    private void ShowLocalHistory(string path)
    {
        if (AppServices.Provider.GetService<ILocalHistoryService>() is not { } history) return;
        var vm = new LocalHistoryViewModel(history, path, AppServices.Provider.GetService<IDocumentService>());
        vm.CompareRequested += (_, request) => ShowDiff(request);
        new LocalHistoryWindow(vm).Show(this);
    }

    private void ShowMissingFiles()
    {
        if (AppServices.Provider.GetService<ILocalHistoryService>() is not { } history) return;
        var vm = new MissingFilesViewModel(history, AppServices.Provider.GetService<IDocumentService>());
        vm.HistoryRequested += (_, path) => ShowLocalHistory(path);
        new MissingFilesWindow(vm).Show(this);
    }

    // The status bar's branch menu: switch to a branch, a new branch, all branches, Source Control.
    private async System.Threading.Tasks.Task ShowBranchMenuAsync(SourceControlViewModel sc)
    {
        var branches = await sc.BranchMenuAsync();
        var target = this.FindControl<Button>("StatusBarGit");
        if (target is null) return;
        var menu = new MenuFlyout { Placement = PlacementMode.TopEdgeAlignedLeft };
        var items = new List<object>();
        foreach (var b in branches.Take(30))
        {
            var item = new MenuItem
            {
                Header = (b.IsCurrent ? "✓ " : "    ") + b.Name,
                IsEnabled = !b.IsCurrent,
                Command = sc.SwitchBranchCommand,
                CommandParameter = b,
            };
            ToolTip.SetTip(item, b.ShortOid + "  " + b.Subject);
            Avalonia.Automation.AutomationProperties.SetAutomationId(item, "StatusBar.Branch.Item");
            items.Add(item);
        }
        if (items.Count > 0) items.Add(new Separator());
        items.Add(MenuEntry("Git_Branch_NewMenu", "StatusBar.Branch.New", sc.CreateBranchCommand));
        items.Add(MenuEntry("Git_Branch_ShowMenu", "StatusBar.Branch.All", sc.ShowBranchesCommand));
        items.Add(MenuEntry("Menu_View_SourceControl", "StatusBar.Branch.SourceControl", sc.OpenPanelCommand));
        menu.ItemsSource = items;
        menu.ShowAt(target);

        static MenuItem MenuEntry(string key, string id, ICommand command)
        {
            var m = new MenuItem { Header = ThIDE.Resources.Tr.Get(key), Command = command };
            Avalonia.Automation.AutomationProperties.SetAutomationId(m, id);
            return m;
        }
    }

    // ----- quick export dialog --------------------------------
    private async System.Threading.Tasks.Task ShowQuickExportAsync(MainWindowViewModel vm)
    {
        var dialog = new QuickExportWindow();
        await dialog.ShowDialog(this);
        if (!dialog.Confirmed) return;
        var m = dialog.Model;
        await vm.Build.RunQuickExportAsync(m.ComposeBlock(), m.OutputFileName);
    }

    // ----- scaffold Therion project from a bare TopoDroid survey .th ------
    private async System.Threading.Tasks.Task ShowScaffoldProjectAsync(MainWindowViewModel vm, string? mode)
    {
        if (vm.StoragePicker is not { } picker) return;

        // Seed from the active editor when asked and it's a .th; otherwise prompt for a survey file.
        string? source = null;
        if (string.Equals(mode, "active", StringComparison.OrdinalIgnoreCase)
            && vm.ActiveDocumentPath is { } active
            && active.EndsWith(".th", StringComparison.OrdinalIgnoreCase))
            source = active;
        source ??= await picker.PickOpenFileAsync(ThIDE.Resources.Tr.Get("Scaffold_PickSource"));
        if (string.IsNullOrEmpty(source)) return;

        string text;
        try { text = File.ReadAllText(source); }
        catch (Exception ex) { vm.StatusText = ex.Message; return; }

        var model = ScaffoldProjectViewModel.FromSource(source, text);
        var dialog = new ScaffoldProjectWindow(model);
        await dialog.ShowDialog(this);
        if (!dialog.Confirmed) return;

        var root = await picker.PickOpenFolderAsync(ThIDE.Resources.Tr.Get("Scaffold_PickTarget"));
        if (string.IsNullOrEmpty(root)) return;

        await vm.RunScaffoldAsync(model.BuildOptions(), source, root);
    }

    // ----- derive a survey from a 3-D model ---------------------------------

    private MeshSurveyWindow? _meshSurveyWindow;

    /// <summary>Tools ▸ Derive Survey from 3-D Model…: one non-modal window, so the preview can be looked at while it is open.</summary>
    private void ShowMeshSurvey(MainWindowViewModel vm)
    {
        if (_meshSurveyWindow is { } open) { open.Activate(); return; }
        var viewer = new Model3DViewerLink(vm.Model3DViewerTool.Viewer, vm.ShowModelIn3DViewer);
        var model = new MeshSurveyViewModel(vm.StoragePicker, vm.Notifications, vm.OpenFileInEditorAsync, vm.ShowModelIn3DViewer,
            viewer: viewer);
        var window = new MeshSurveyWindow(model);
        window.Closed += (_, _) => { _meshSurveyWindow = null; viewer.Dispose(); };
        _meshSurveyWindow = window;
        window.Show(this);
    }

    // ----- new file -------------------------------------------------------

    /// <summary>File ▸ New File…: templates, name, folder and an optional input line into a survey file.</summary>
    private async System.Threading.Tasks.Task ShowNewFileAsync(string? folder)
    {
        var docs = AppServices.Provider.GetService<IDocumentService>();
        var session = AppServices.Provider.GetService<IWorkspaceSession>();
        var settings = AppServices.Provider.GetService<IAppSettingsService>();
        if (docs is null) return;
        var root = session?.RootPath;
        var location = settings?.Current.ProjectConfigLocation ?? Therion.Workspace.ProjectConfigLocation.ProjectFolder;

        // Template files: the user's (app data), then the project's (its config folder).
        var layers = new List<Therion.Workspace.Templates.SnippetLayer>();
        void AddDir(string? dir)
        {
            if (dir is null || !Directory.Exists(dir)) return;
            foreach (var file in Directory.EnumerateFiles(dir, "*.json").Order(StringComparer.Ordinal))
            {
                try { layers.Add(new(Path.GetFileName(file), File.ReadAllText(file))); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
        }
        AddDir(Path.Combine(Therion.Workspace.ProjectSidecar.DirectoryFor("templates"), "files"));
        AddDir(Therion.Workspace.ProjectLocalConfig.PathFor(root, location, Path.Combine("templates", "files")));
        var (templates, errors) = Therion.Workspace.Templates.FileTemplateCatalog.Load(Therion.Workspace.Templates.FileTemplateCatalog.BuiltIns, layers);
        if (errors.Count > 0)
            AppServices.Provider.GetService<INotificationService>()?.Warning(ThIDE.Resources.Tr.Get("Notif_TemplatesInvalid"),
                string.Join("\n", errors.Take(3).Select(e => e.ToString())));

        var active = docs.Active;
        var start = folder
            ?? (active is { FilePath: { } ap } && Path.IsPathRooted(ap) ? Path.GetDirectoryName(ap) : null)
            ?? root
            ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        var ws = docs.Workspace;
        var surveyFiles = ws?.PerFile.Keys.Where(k => k.EndsWith(".th", StringComparison.OrdinalIgnoreCase))
            .Order(StringComparer.OrdinalIgnoreCase).ToList() ?? [];
        var parents = new HashSet<string>(ws?.FileGraphEdges.Select(e => Path.GetFullPath(e.From)) ?? [], Therion.Workspace.Editing.FilePaths.Comparer);
        var buffers = docs.Documents.Where(d => Path.IsPathRooted(d.FilePath) && d.IsLoaded)   // a tab not loaded yet is read from disk
            .GroupBy(d => Path.GetFullPath(d.FilePath), Therion.Workspace.Editing.FilePaths.Comparer)
            .ToDictionary(g => g.Key, g => g.First().DocumentText, Therion.Workspace.Editing.FilePaths.Comparer);

        var context = active is null
            ? new Therion.Workspace.Templates.SnippetContext(null, "", 0, DateTime.Now)
            : new Therion.Workspace.Templates.SnippetContext(active.FilePath, active.DocumentText, active.CurrentCaret.StartOffset, DateTime.Now);
        var activeVars = Therion.Workspace.Templates.SnippetVariables.Standard(context);
        string? Vars(string name) => name.StartsWith("FILE_", StringComparison.Ordinal) ? null : activeVars(name);

        var env = new NewFileEnvironment(
            templates, start, root, surveyFiles, parents,
            p => buffers.TryGetValue(Path.GetFullPath(p), out var t) ? t : File.Exists(p) ? Therion.Syntax.EncodingResolver.ReadAllText(p) : null,
            p => File.Exists(p) || Directory.Exists(p),
            Vars,
            AppServices.Provider.GetService<IWorkspaceEditService>(),
            (path, caret) => OpenAtAsync(docs, path, caret),
            path => docs.ActivateThconfigAsync(path));
        await new NewFileWindow(new NewFileViewModel(env)).ShowDialog(this);
    }

    // ----- new trip -------------------------------------------------------

    /// <summary>Tools ▸ New trip…: a trip file prefilled from the latest trip and tied into the project.</summary>
    private async System.Threading.Tasks.Task ShowNewTripAsync()
    {
        var docs = AppServices.Provider.GetService<IDocumentService>();
        var notifications = AppServices.Provider.GetService<INotificationService>();
        if (docs?.Workspace is not { PerFile.Count: > 0 } ws)
        {
            notifications?.Warning(ThIDE.Resources.Tr.Get("NewTrip_Title"), ThIDE.Resources.Tr.Get("LinkSurvey_NoWorkspace"));
            return;
        }
        var buffers = docs.Documents.Where(d => Path.IsPathRooted(d.FilePath) && d.IsLoaded)   // a tab not loaded yet is read from disk
            .GroupBy(d => Path.GetFullPath(d.FilePath), Therion.Workspace.Editing.FilePaths.Comparer)
            .ToDictionary(g => g.Key, g => g.First().DocumentText, Therion.Workspace.Editing.FilePaths.Comparer);
        var env = new NewTripEnvironment(
            ws,
            AppServices.Provider.GetService<IWorkspaceSession>()?.RootPath,
            p => buffers.TryGetValue(Path.GetFullPath(p), out var t) ? t : File.Exists(p) ? Therion.Syntax.EncodingResolver.ReadAllText(p) : null,
            p => File.Exists(p) || Directory.Exists(p),
            AppServices.Provider.GetService<IWorkspaceEditService>(),
            (path, caret) => OpenAtAsync(docs, path, caret),
            DateTime.Now,
            AppServices.Provider.GetService<IWorkspaceUndoService>());
        var model = new NewTripViewModel(env);
        var load = model.LoadAsync();
        await new NewTripWindow(model).ShowDialog(this);
        await load;
    }

    /// <summary>Opens a file and puts the caret at an offset.</summary>
    private static async System.Threading.Tasks.Task OpenAtAsync(IDocumentService docs, string path, int caret)
    {
        await docs.OpenFileAsync(path);
        var doc = docs.Documents.FirstOrDefault(d => Therion.Workspace.Editing.FilePaths.Same(d.FilePath, path));
        if (doc is null) return;
        var text = doc.DocumentText;
        caret = Math.Clamp(caret, 0, text.Length);
        int line = 1, col = 1;
        for (int i = 0; i < caret; i++) { if (text[i] == '\n') { line++; col = 1; } else col++; }
        var at = new Therion.Core.SourceLocation(line, col);
        doc.RequestScrollTo(new Therion.Core.SourceSpan(path, at, at, caret, 0));
    }

    // ----- new project ----------------------------------------------------

    /// <summary>File ▸ New from Template…: writes a project from a template, then makes its thconfig active.</summary>
    private async System.Threading.Tasks.Task ShowNewProjectAsync()
    {
        var library = Path.Combine(Therion.Workspace.ProjectSidecar.DirectoryFor("templates"), "projects");
        var start = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var model = new NewProjectViewModel(library, Path.Combine(start, "cave"));
        var dialog = new NewProjectWindow(model);
        await dialog.ShowDialog(this);
        if (!dialog.Confirmed || model.CreatedThconfig is not { } thconfig) return;
        var docs = AppServices.Provider.GetService<IDocumentService>();
        if (docs is not null)
            await docs.ActivateThconfigAsync(thconfig, new ThconfigActivation(SetWorkingDirectory: true, OpenInEditor: true, Notify: true));
    }

    // ----- batch build ------------------------------------------------------

    /// <summary>Build ▸ Build multiple…: the workspace's thconfigs and their exports, built in order.</summary>
    private async System.Threading.Tasks.Task ShowBatchBuildAsync(MainWindowViewModel vm, IReadOnlyList<string>? preselect)
    {
        var session = AppServices.Provider.GetService<IWorkspaceSession>();
        var configs = session?.Candidates.Select(c => c.FullPath).ToList() ?? [];
        foreach (var p in preselect ?? []) if (!configs.Contains(p)) configs.Add(p);
        if (configs.Count == 0)
        {
            AppServices.Provider.GetService<INotificationService>()?.Info(ThIDE.Resources.Tr.Get("Batch_Title"), ThIDE.Resources.Tr.Get("Batch_NoThconfigs"));
            return;
        }
        var root = session?.RootPath;
        var key = Therion.Workspace.ProjectSidecar.KeyFor(root);
        var env = new BatchBuildEnvironment(
            configs, root,
            (entry, temp, label) => vm.Build.RunBuildAsync(entry, temp, label),
            () => vm.Build.CancelCommand.Execute(null),
            AppServices.Provider.GetService<IAutomationOutput>(),
            key is null ? null : Path.Combine(Therion.Workspace.ProjectSidecar.DirectoryFor("batch"), key + ".json"),
            path => vm.Build.EnsureInvolvedFilesSavedAsync(path));
        var model = new BatchBuildViewModel(env, preselect);
        model.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BatchBuildViewModel.IsRunning) && !model.IsRunning && model.Outcomes.Count > 0)
            {
                var ok = model.Outcomes.Count(o => o.Succeeded);
                var n = AppServices.Provider.GetService<INotificationService>();
                if (ok == model.Outcomes.Count) n?.Success(ThIDE.Resources.Tr.Get("Batch_Title"), model.Status);
                else n?.Warning(ThIDE.Resources.Tr.Get("Batch_Title"), model.Status);
            }
        };
        await new BatchBuildWindow(model).ShowDialog(this);
    }

    // ----- tasks --------------------------------------------------------------

    /// <summary>Fills Tools ▸ Tasks with the project's tasks each time it opens.</summary>
    /// <summary>The status-bar "updating Mapiah" indicator follows the Settings panel's view model.</summary>
    private void AttachMapiahUpdateIndicator()
    {
        if (this.FindControl<StackPanel>("MapiahUpdateIndicator") is not { } panel) return;
        if (AppServices.Provider.GetService<MapiahUpdatesViewModel>() is not { } updates) return;
        panel.DataContext = updates;
        panel.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(MapiahUpdatesViewModel.IsInstalling)));
        // "Install anyway" from a notification warns first, over this window (the click may come from a
        // background task, so the dialog is opened on the UI thread).
        if (AppServices.Provider.GetService<IMapiahUpdateService>() is { } service)
            service.Confirm = (title, message, ok) => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(
                () => new ConfirmDialog(title, message, ok).ShowAsync(this));
    }

    /// <summary>The status-bar "updating Therion" indicator, the warning before an untested version, and the
    /// offer to install Therion when a build did not find it.</summary>
    private void AttachTherionUpdates(MainWindowViewModel vm)
    {
        if (AppServices.Provider.GetService<ITherionUpdateService>() is not { } service) return;
        service.Confirm = (title, message, ok) => Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(
            () => new ConfirmDialog(title, message, ok).ShowAsync(this));
        vm.Build.CompileCompleted += (_, diagnostics) =>
        {
            if (diagnostics.Any(d => d.Code == "TH_BUILD_001")) _ = service.OfferMissingAsync();
        };
        if (this.FindControl<StackPanel>("TherionUpdateIndicator") is not { } panel) return;
        if (AppServices.Provider.GetService<TherionUpdatesViewModel>() is not { } updates) return;
        panel.DataContext = updates;
        panel.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(TherionUpdatesViewModel.IsInstalling)));
    }

    /// <summary>
    /// The live link with Mapiah: the status-bar item and Tools ▸ Mapiah follow its view model, and the
    /// link asks here before ThIDE overwrites a sketch that has unsaved edits in Mapiah.
    /// </summary>
    private void AttachMapiahLink()
    {
        if (AppServices.Provider.GetService<IMapiahLinkService>() is not { } link) return;
        link.AskOverwrite = AskOverwriteMapiahEditsAsync;
        if (AppServices.Provider.GetService<MapiahLinkViewModel>() is not { } model) return;
        model.PickGitRef = start => PickMapiahGitBaseAsync(link, start);
        if (this.FindControl<MenuItem>("MapiahLinkMenu") is { } menu) menu.DataContext = model;
        if (this.FindControl<Button>("MapiahLinkStatus") is { } status)
        {
            status.DataContext = model;
            status.Bind(IsVisibleProperty, new Avalonia.Data.Binding(nameof(MapiahLinkViewModel.IsStatusVisible)));
        }
    }

    private async System.Threading.Tasks.Task<string?> PickMapiahGitBaseAsync(IMapiahLinkService link, string start)
    {
        var branches = AppServices.Provider.GetService<IGitSyncService>() is { } sync
            ? await sync.ListBranchesAsync() : System.Array.Empty<Therion.Vcs.BranchInfo>();
        return await new MapiahGitBaseDialog(branches, start, async r => await link.ResolveGitRefAsync(r) is not null).ShowAsync(this);
    }

    private async System.Threading.Tasks.Task<bool> AskOverwriteMapiahEditsAsync(System.Collections.Generic.IReadOnlyList<string> paths)
    {
        var names = string.Join(", ", paths.Select(System.IO.Path.GetFileName));
        return await new ConfirmDialog(ThIDE.Resources.Tr.Get("MapiahLink_OverwriteTitle"),
            string.Format(ThIDE.Resources.Tr.Get("MapiahLink_OverwriteMessage"), names),
            ThIDE.Resources.Tr.Get("MapiahLink_OverwriteConfirm")).ShowAsync(this);
    }

    private void OnTasksSubmenuOpened(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not MenuItem menu || DataContext is not MainWindowViewModel { Tasks: { } runner }) return;
        menu.Items.Clear();
        var tasks = runner.Tasks();
        foreach (var task in tasks)
        {
            var id = task.Id;
            var item = new MenuItem();
            item.Header = DataLabel.For(item, task.Title);
            Avalonia.Automation.AutomationProperties.SetAutomationId(item, "Menu.Tools.Tasks." + id);
            item.Click += (_, _) => _ = runner.RunAsync(id);
            menu.Items.Add(item);
        }
        if (tasks.Count == 0) menu.Items.Add(new MenuItem { Header = ThIDE.Resources.Tr.Get("Task_None"), IsEnabled = false });
    }

    // ----- fixes ----------------------------------------------------------------
    // Planned, previewed and applied by ProjectFixesService; the window shows the dialogs.

    private ProjectFixesService? _fixes;

    private ProjectFixesService Fixes => _fixes ??= new ProjectFixesService(
        AppServices.Provider.GetService<IDocumentService>(),
        AppServices.Provider.GetService<IWorkspaceSession>(),
        AppServices.Provider.GetService<IWorkspaceEditService>(),
        AppServices.Provider.GetService<INotificationService>(),
        AppServices.Provider.GetService<IWorkspaceUndoService>(),
        AppServices.Provider.GetService<IAppSettingsService>(),
        ShowEditPreviewAsync);

    /// <summary>Shows a batch's preview; true when the user chose to apply the ticked edits.</summary>
    private async System.Threading.Tasks.Task<bool> ShowEditPreviewAsync(EditPreviewViewModel preview)
    {
        var window = new EditPreviewWindow(preview);
        await window.ShowDialog(this);
        return window.Confirmed;
    }

    /// <summary>Applies the first fix for one diagnostic (Diagnostics panel ▸ Fix).</summary>
    private System.Threading.Tasks.Task FixOneAsync(Therion.Core.Diagnostic d) => Fixes.FixOneAsync(d);

    /// <summary>Diagnostics panel ▸ Fix all '<code>': every safe fix for that code, previewed, then applied.</summary>
    private System.Threading.Tasks.Task FixAllAsync(MainWindowViewModel vm, string code) => Fixes.FixAllAsync(code, vm.Diagnostics.All);

    /// <summary>Tools ▸ Suggest equates: pick a close pair and open Link survey file on it.</summary>
    private async System.Threading.Tasks.Task SuggestEquatesAsync()
    {
        var docs = AppServices.Provider.GetService<IDocumentService>();
        if (docs?.Workspace is not { PerFile.Count: > 0 } ws) return;
        var window = new SuggestEquatesWindow(new SuggestEquatesViewModel(ws, AppServices.Provider.GetService<IWorkspaceSession>()?.RootPath));
        await window.ShowDialog(this);
        if (window.Chosen is not { } pair || pair.Candidate.A.DeclarationSpan.FilePath is not { } fa || pair.Candidate.B.DeclarationSpan.FilePath is not { } fb) return;
        await ShowLinkSurveyAsync(null, 0, m => m.PresetStationsAsync(fa, pair.Candidate.A.Name, fb, pair.Candidate.B.Name));
    }

    /// <summary>Tools ▸ Format all files: every project file through the formatter, previewed first.</summary>
    private System.Threading.Tasks.Task FormatAllAsync() => Fixes.FormatAllAsync();

    /// <summary>The path-separator banner's workspace button (see <see cref="ProjectFixesService.FixPathSeparatorsAsync"/>).</summary>
    private System.Threading.Tasks.Task FixPathSeparatorsInWorkspaceAsync(string requestingFile) => Fixes.FixPathSeparatorsAsync(requestingFile);

    /// <summary>Tools ▸ Normalise project: Format all plus line endings, UTF-8 and sorted inputs, previewed first.</summary>
    private async System.Threading.Tasks.Task NormalizeProjectAsync()
    {
        if (Fixes.Workspace is not { } ws) return;
        var model = new NormalizeProjectViewModel();
        var window = new NormalizeProjectWindow(model);
        await window.ShowDialog(this);
        if (!window.Confirmed) return;
        await Fixes.NormalizeAsync(ws, model.Options(Fixes.IndentUnit()));
    }

    /// <summary>Tools ▸ Renumber stations: a new prefix or a number shift for a survey's stations, previewed, all or nothing.</summary>
    private async System.Threading.Tasks.Task RenumberStationsAsync()
    {
        if (Fixes.PrepareRenumber() is not { } model) return;
        var window = new RenumberStationsWindow(model);
        await window.ShowDialog(this);
        if (!window.Confirmed || model.Plan is not { Ok: true } plan) return;
        await Fixes.RenumberAsync(plan, model.Summary);
    }

    /// <summary>Tools ▸ Export as a single .th file: the options first, then the view model merges and writes.</summary>
    private async System.Threading.Tasks.Task ExportSingleThAsync(MainWindowViewModel vm)
    {
        var choices = await new ExportSingleThDialog().ShowAsync(this);
        if (choices is null) return;
        await vm.ExportSingleThAsync(choices.Options, choices.WriteStationNames);
    }

    /// <summary>Tools ▸ Add unreferenced scraps to maps.</summary>
    private async System.Threading.Tasks.Task SyncMapsAsync()
    {
        if (Fixes.Workspace is not { } ws || Fixes.PrepareSyncMaps(ws) is not { } model) return;
        var window = new SyncMapsWindow(model);
        await window.ShowDialog(this);
        if (!window.Confirmed) return;
        await Fixes.SyncMapsAsync(ws, model);
    }

    /// <summary>An arrived (or dropped) file: link a survey, or import Survex/Compass/GPX first.</summary>
    private readonly System.Threading.SemaphoreSlim _importOneAtATime = new(1, 1);

    private async System.Threading.Tasks.Task ImportArrivedAsync(MainWindowViewModel vm, string path)
    {
        // Several dropped files: one dialog after another, not all at once.
        await _importOneAtATime.WaitAsync();
        try { await ImportOneAsync(vm, path); }
        catch (Exception ex) { AppServices.Provider.GetService<INotificationService>()?.Error(ThIDE.Resources.Tr.Get("Notif_ImportFailed"), ex.Message); }
        finally { _importOneAtATime.Release(); }
    }

    private async System.Threading.Tasks.Task ImportOneAsync(MainWindowViewModel vm, string path)
    {
        switch (Therion.Workspace.Incoming.IncomingFiles.Route(path))
        {
            case Therion.Workspace.Incoming.IncomingRoute.LinkSurvey:
                // The survey file as it arrived first; linking it then edits the project's files.
                await vm.CommitRawImportAsync(path);
                await ShowLinkSurveyAsync(null, 0, m => m.LoadAsync(path));
                break;
            case Therion.Workspace.Incoming.IncomingRoute.ImportSurvey:
                if (await vm.ImportSurveyFromPathAsync(path) is { } th)
                    await ShowLinkSurveyAsync(null, 0, m => m.LoadAsync(th));
                break;
            case Therion.Workspace.Incoming.IncomingRoute.ImportGpx:
                await vm.ImportGpxFromPathAsync(path);
                break;
        }
    }

    // ----- macros -----------------------------------------------------------

    /// <summary>Fills Tools ▸ Macros each time it opens.</summary>
    private void OnMacrosSubmenuOpened(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (sender is not MenuItem menu || AppServices.Provider.GetService<IMacroService>() is not { } macros) return;
        menu.Items.Clear();
        foreach (var (macro, fromProject) in macros.Macros())
        {
            var name = macro.Name;
            var item = new MenuItem { Header = fromProject ? $"{macro.Title} ({ThIDE.Resources.Tr.Get("Macro_Project")})" : macro.Title };
            ToolTip.SetTip(item, macro.Description);
            Avalonia.Automation.AutomationProperties.SetAutomationId(item, "Menu.Tools.Macros." + name);
            item.Click += (_, _) => _ = macros.RunAsync(name);
            menu.Items.Add(item);
        }
    }

    /// <summary>Asks for each macro variable in turn (null when cancelled).</summary>
    private async System.Threading.Tasks.Task<Dictionary<string, string>?> AskMacroVariablesAsync(Therion.Mcp.Dispatch.MacroDefinition macro)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var v in macro.Vars)
        {
            string? value;
            if (v.Type is "file" or "folder")
            {
                var picker = (DataContext as MainWindowViewModel)?.StoragePicker;
                value = picker is null ? null : v.Type == "file" ? await picker.PickOpenFileAsync(v.Prompt ?? v.Id) : await picker.PickOpenFolderAsync(v.Prompt ?? v.Id);
                // The tools take paths inside the project: pass them relative to it.
                if (value is not null && AppServices.Provider.GetService<IWorkspaceSession>()?.RootPath is { } root)
                {
                    var rel = Path.GetRelativePath(root, value).Replace('\\', '/');
                    if (rel == ".." || rel.StartsWith("../", StringComparison.Ordinal) || Path.IsPathRooted(rel))
                    {
                        // The tools would refuse it: say why and stop here rather than run a failing preview.
                        AppServices.Provider.GetService<INotificationService>()?.Warning(macro.Title, ThIDE.Resources.Tr.Get("Macro_OutsideProject"));
                        return null;
                    }
                    value = rel;
                }
            }
            else
            {
                var prompt = v.Choices is { Count: > 0 } c ? $"{v.Prompt ?? v.Id} ({string.Join(", ", c)})" : v.Prompt ?? v.Id;
                value = await new InputDialog(macro.Title, prompt, v.Default ?? "").ShowAsync(this);
            }
            if (value is null) return null;
            values[v.Id] = value;
        }
        return values;
    }

    /// <summary>Shows a macro's preview summary and asks whether to apply it.</summary>
    private async System.Threading.Tasks.Task<bool> ConfirmMacroAsync(Therion.Mcp.Dispatch.MacroDefinition macro, Therion.Mcp.Dispatch.MacroRun preview)
    {
        var lines = preview.Steps.Select(s => $"• {s.StepId} ({s.Tool}): {s.Status} — {s.Summary}");
        var message = string.Format(ThIDE.Resources.Tr.Get("Macro_ApplyQuestion"), string.Join("\n", lines));
        return await new ConfirmDialog(macro.Title, message, ThIDE.Resources.Tr.Get("Macro_Apply")).ShowAsync(this);
    }

    // ----- automation panel -----------------------------------------------

    /// <summary>Shows the Automation panel when a run starts, and opens the file:line a row names.</summary>
    private void AttachAutomationPanel()
    {
        if (AppServices.Provider.GetService<AutomationOutputViewModel>() is not { } automation) return;
        automation.SessionStarted += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            (DataContext as MainWindowViewModel)?.Factory.ShowToolById("Automation"));
        automation.NavigateRequested += (_, row) =>
        {
            if (AppServices.Provider.GetService<IDocumentService>() is not { } docs || row.File is null) return;
            var root = AppServices.Provider.GetService<IWorkspaceSession>()?.RootPath;
            var path = Path.IsPathRooted(row.File) ? row.File : Path.Combine(root ?? "", row.File);
            if (!File.Exists(path)) return;
            var at = new Therion.Core.SourceLocation(row.Line, 1);
            _ = docs.NavigateToSpanAsync(new Therion.Core.SourceSpan(path, at, at, 0, 0));
        };
    }

    // ----- snippets -------------------------------------------------------

    /// <summary>
    /// Keeps the editor's snippet catalog on the current project (its config folder holds a
    /// snippets.json of its own) and reports a broken snippet file once, with the details in the log.
    /// </summary>
    private void AttachSnippetCatalog()
    {
        var session = AppServices.Provider.GetService<IWorkspaceSession>();
        var settings = AppServices.Provider.GetService<IAppSettingsService>();
        var notifications = AppServices.Provider.GetService<INotificationService>();
        var log = AppServices.Provider.GetService<ILogService>();
        void Sync() => ThIDE.Editor.TherionSnippets.SetProject(session?.RootPath,
            settings?.Current.ProjectConfigLocation ?? Therion.Workspace.ProjectConfigLocation.ProjectFolder);
        Sync();
        if (session is not null) session.RootChanged += (_, _) => Sync();
        if (settings is not null) settings.Changed += (_, _) => Sync();
        ThIDE.Editor.TherionSnippets.LoadErrors += (_, errors) =>
        {
            foreach (var e in errors) log?.Warning($"Snippets: {e}");
            notifications?.Warning(ThIDE.Resources.Tr.Get("Notif_SnippetsInvalid"),
                string.Join("\n", errors.Take(3).Select(e => e.ToString())));
        };
    }

    // ----- link survey file -----------------------------------------------

    /// <summary>
    /// Opens "Link survey file". With <paramref name="destinationFile"/> (the editor's Generate code
    /// entry) the lines go into that file, in the survey around <paramref name="caret"/>.
    /// </summary>
    private async System.Threading.Tasks.Task ShowLinkSurveyAsync(string? destinationFile, int caret,
        Func<LinkSurveyViewModel, System.Threading.Tasks.Task>? preset = null)
    {
        var docs = AppServices.Provider.GetService<IDocumentService>();
        var notifications = AppServices.Provider.GetService<INotificationService>();
        if (docs?.Workspace is not { PerFile.Count: > 0 } ws)
        {
            notifications?.Warning(ThIDE.Resources.Tr.Get("LinkSurvey_Title"), ThIDE.Resources.Tr.Get("LinkSurvey_NoWorkspace"));
            return;
        }

        // Snapshot the open buffers now (UI thread); the dialog reads files off it.
        var buffers = new Dictionary<string, string>(OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        foreach (var d in docs.Documents)
            if (!string.IsNullOrEmpty(d.FilePath) && Path.IsPathRooted(d.FilePath) && d.TextIfLoaded is { } text)
                buffers.TryAdd(Path.GetFullPath(d.FilePath), text);   // a tab not loaded yet is read from disk

        if (destinationFile is not null && !destinationFile.EndsWith(".th", StringComparison.OrdinalIgnoreCase)) destinationFile = null;
        string? current = destinationFile;
        int currentCaret = caret;
        if (current is null && docs.Active is { } active && active.FilePath.EndsWith(".th", StringComparison.OrdinalIgnoreCase))
        {
            current = active.FilePath;
            currentCaret = active.CurrentCaret.StartOffset;
        }

        var env = new LinkSurveyEnvironment(
            ws,
            AppServices.Provider.GetService<IWorkspaceSession>()?.RootPath,
            path =>
            {
                var full = Path.GetFullPath(path);
                if (buffers.TryGetValue(full, out var text)) return text;
                return File.Exists(full) ? Therion.Syntax.EncodingResolver.ReadAllText(full) : null;
            },
            dir => Directory.Exists(dir)
                ? Directory.EnumerateFiles(dir, "*.th2", SearchOption.AllDirectories).Take(500).ToList()
                : [],
            (a, b) => File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b)),
            AppServices.Provider.GetService<IWorkspaceEditService>(),
            current,
            currentCaret,
            DateOnly.FromDateTime(DateTime.Now),
            AppServices.Provider.GetService<IWorkspaceUndoService>());

        // The insert records itself in the workspace undo history, whose notification reports it.
        var model = new LinkSurveyViewModel(env);
        var dialog = new LinkSurveyWindow(model);
        // The dialog opens straight away; the survey file is chosen in it (Browse, or typed + Enter).
        var load = preset is not null ? preset(model) : model.LoadAsync(null, destinationFile);
        await dialog.ShowDialog(this);
        await load;
    }

    // ----- global search window (#3) -------------------------------------

    private SearchWindow? _searchWindow;

    private void OnSearchClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => ShowSearch();

    // #4: quick-open / command-palette / symbol-search toolbar buttons.
    private void OnGoToFile(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        (DataContext as MainWindowViewModel)?.ShowQuickOpen();
    private void OnGoToAction(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        (DataContext as MainWindowViewModel)?.ShowCommandPalette();
    private void OnGoToSymbolWorkspace(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        (DataContext as MainWindowViewModel)?.ShowGoToSymbol(workspace: true);
    private void OnGoToSymbolDocument(object? sender, Avalonia.Interactivity.RoutedEventArgs e) =>
        (DataContext as MainWindowViewModel)?.ShowGoToSymbol(workspace: false);

    /// <param name="seedFromSelection">False when the caller has set the query itself (Find all
    /// references): the editor selection must not overwrite it.</param>
    private void ShowSearch(bool seedFromSelection = true)
    {
        if (_searchWindow is { } w && w.IsVisible) { w.Activate(); return; }

        ViewModels.SearchViewModel? vm = null;
        try { vm = AppServices.Provider.GetService<ViewModels.SearchViewModel>(); }
        catch { /* design-time / no container */ }
        if (vm is null) return;

        _searchWindow = new SearchWindow { DataContext = vm };
        _searchWindow.Closed += (_, _) => _searchWindow = null;
        _searchWindow.Show(this);

        // Prefill from the editor selection and auto-search (#10).
        vm.SeedAndSearch(seedFromSelection ? ActiveEditor?.EditorSelectedText : null);
    }

    // ----- replace in files window (#9) ----------------------------------

    private ReplaceWindow? _replaceWindow;

    private void ShowReplace()
    {
        ViewModels.ReplaceInFilesViewModel? vm = null;
        try { vm = AppServices.Provider.GetService<ViewModels.ReplaceInFilesViewModel>(); }
        catch { /* design-time / no container */ }
        if (vm is null) return;

        // Seed from the editor selection (auto Find All), else keep the previous query; clears old status.
        var selection = ActiveEditor?.SelectedText;

        if (_replaceWindow is { } w && w.IsVisible)
        {
            w.Activate();
            _ = vm.PrepareForOpenAsync(selection);
            return;
        }

        _replaceWindow = new ReplaceWindow { DataContext = vm };
        _replaceWindow.Closed += (_, _) => _replaceWindow = null;
        _ = vm.PrepareForOpenAsync(selection);
        _replaceWindow.Show(this);
    }

    // ----- symbol rename (#1) --------------------------------------------

    private void TriggerRenameSymbol() => ActiveEditor?.StartRename();

    private RenamePreviewWindow? _renamePreviewWindow;

    private ModalDesyncWatchdog? _modalWatchdog;

    // Watches for the window being left disabled by a modal that has already gone (see the watchdog's
    // remarks): the app repaints but ignores every click, which reads as a permanent freeze.
    private void StartModalDesyncWatchdog()
    {
        try
        {
            _modalWatchdog = new ModalDesyncWatchdog(this,
                AppServices.Provider.GetService<ILogService>(),
                AppServices.Provider.GetService<INotificationService>());
            _modalWatchdog.Start();
        }
        catch { /* design-time / no container */ }
    }

    /// <summary>
    /// Find All References (#7): resolves the token to a symbol and lists every occurrence the index
    /// attributes to it (scope-correct, @-aware, cross-file) — the read-only half of true rename.
    /// </summary>
    private void HandleFindAllReferences(
        string raw, Therion.Processing.Abstractions.ReferenceKind kind, string? filePath, int offset)
    {
        IDocumentService? docs;
        try { docs = AppServices.Provider.GetService<IDocumentService>(); }
        catch { return; }
        if (docs?.Workspace is not { } workspace) return;

        // Resolved where the token is written: a bare station id is that file's survey's station.
        var references = Therion.Semantics.SymbolReferences.FindAll(workspace, raw, kind, filePath, offset);
        // Nothing else refers to it: a status-bar line, not a dialog or an empty list.
        if (DataContext is MainWindowViewModel vm && vm.ReportIfNoOtherReferences(raw, references)) return;

        // Non-modal, and only one at a time: a second search replaces the list rather than stacking windows.
        _referencesWindow?.Close();
        var win = new ReferencesWindow(raw, references, docs);
        _referencesWindow = win;
        win.Closed += (_, _) => _referencesWindow = null;
        win.Show(this);
    }

    private ReferencesWindow? _referencesWindow;

    private async System.Threading.Tasks.Task HandleRenameSymbolAsync(
        string raw, Therion.Processing.Abstractions.ReferenceKind kind)
    {
        IDocumentService? docs = null;
        IAppSettingsService? settings = null;
        try
        {
            docs = AppServices.Provider.GetService<IDocumentService>();
            settings = AppServices.Provider.GetService<IAppSettingsService>();
        }
        catch { return; }

        var nav = docs?.CurrentNavigation;
        var workspace = docs?.Workspace;
        if (nav is null || workspace is null) return;

        var targetSpan = nav.GoToDefinition(raw, kind);
        if (targetSpan is null || targetSpan.Value.IsEmpty) return;

        var oldName = RenamePlanner.OldName(raw, kind);
        if (string.IsNullOrEmpty(oldName)) return;

        try
        {
            var plan = RenamePlanner.Plan(workspace, docs!.Active, nav, raw, kind, oldName, targetSpan.Value);
            var changes = plan.Changes;
            if (changes.Count == 0)
            {
                await new MessageDialog(ThIDE.Resources.Tr.Get("Rename_Title"),
                    string.Format(ThIDE.Resources.Tr.Get("Rename_NoOccurrences"), oldName)).ShowAsync(this);
                return;
            }

            // A simple, single-file rename is applied straight from the input dialog, which still offers a
            // "See occurrences" button to open the preview on demand.
            bool complex = plan.NeedsPreview(settings?.Current.ShowRenamePreviewBeforeApply == true);

            string newName;
            List<RenameFileChanges> optional;

            if (!complex)
            {
                var dlg = new InputDialog(ThIDE.Resources.Tr.Get("Rename_Title"),
                    string.Format(ThIDE.Resources.Tr.Get("Rename_NewNameFor"), oldName), oldName,
                    seeOccurrencesText: ThIDE.Resources.Tr.Get("Rename_SeeOccurrences"));
                var entered = await dlg.ShowAsync(this);
                if (string.IsNullOrWhiteSpace(entered)) return;
                newName = entered.Trim();
                if (newName == oldName) return;
                if (RenamePlanner.InvalidName(newName) is { } bad1) { await ShowInvalidNameAsync(newName, bad1); return; }

                if (!dlg.SeeOccurrencesRequested)
                {
                    await ApplyRenameChangesAsync(changes, oldName, newName, docs!);   // simple path: apply directly
                    return;
                }
                // "See occurrences" → open the preview with the entered name pre-filled.
                var res = await ShowRenamePreviewAsync(docs!, changes, plan.EquateLinkedChanges, plan.SameNameChanges,
                    plan.CommentChanges, oldName, newName, focusName: false);
                if (!res.Apply) return;
                newName = res.NewName; optional = res.Optional;
            }
            else
            {
                // No separate input dialog — the preview carries the (focused) name field itself.
                var res = await ShowRenamePreviewAsync(docs!, changes, plan.EquateLinkedChanges, plan.SameNameChanges,
                    plan.CommentChanges, oldName, oldName, focusName: true);
                if (!res.Apply) return;
                newName = res.NewName; optional = res.Optional;
            }

            if (string.IsNullOrWhiteSpace(newName) || newName == oldName) return;
            if (RenamePlanner.InvalidName(newName) is { } bad2) { await ShowInvalidNameAsync(newName, bad2); return; }

            await ApplyRenameChangesAsync(RenamePlanner.MergeRenameChanges(changes, optional), oldName, newName, docs!);
        }
        catch (Services.RenameWriteException ex)
        {
            // A file could not be written: the message already says which and why, in the UI language.
            await new MessageDialog(ThIDE.Resources.Tr.Get("Rename_FailedTitle"), ex.Message, ex.ToString()).ShowAsync(this);
        }
        catch (System.Exception ex)
        {
            // Never let the rename fail silently (it runs fire-and-forget from the editor event).
            await new MessageDialog(ThIDE.Resources.Tr.Get("Rename_FailedTitle"),
                string.Format(ThIDE.Resources.Tr.Get("Rename_Failed"), ex.Message), ex.ToString()).ShowAsync(this);
        }
    }

    private System.Threading.Tasks.Task ShowInvalidNameAsync(string name, string bad) =>
        new MessageDialog(ThIDE.Resources.Tr.Get("Rename_Title"),
            string.Format(ThIDE.Resources.Tr.Get("Rename_InvalidName"), name, bad)).ShowAsync(this);

    /// <summary>
    /// Opens the occurrences preview (draining pending input first so the modal hand-off is reliable) and
    /// returns the user's decision, the name they settled on, and the optional occurrences they selected.
    /// </summary>
    private async System.Threading.Tasks.Task<(bool Apply, string NewName, List<RenameFileChanges> Optional)>
        ShowRenamePreviewAsync(
            IDocumentService docs,
            List<RenameFileChanges> changes,
            List<RenameFileChanges> equateLinkedChanges,
            List<RenameFileChanges> sameNameChanges,
            List<RenameFileChanges> commentChanges,
            string oldName, string initialName, bool focusName)
    {
        // Let any pending input (e.g. the input dialog's closing click) drain before opening this modal,
        // otherwise Avalonia routes it to the torn-down dialog ("PlatformImpl is null") and it never shows.
        await Avalonia.Threading.Dispatcher.UIThread.InvokeAsync(
            static () => { }, Avalonia.Threading.DispatcherPriority.Background);

        _renamePreviewWindow?.Close();
        var win = new RenamePreviewWindow(changes, equateLinkedChanges, sameNameChanges, commentChanges,
            oldName, initialName, focusName, span => docs.NavigateToSpanAsync(span));
        _renamePreviewWindow = win;
        win.Closed += (_, _) => _renamePreviewWindow = null;
        // Ensure the preview comes up focused/activated (the just-closed input dialog can otherwise leave
        // activation on the main window, which reads as "nothing happened").
        win.Opened += (_, _) => { win.Activate(); win.Focus(); };

        var apply = await win.ShowDialog<bool>(this);
        return (apply, win.ResultNewName, win.AppliedOptionalChanges());
    }

    private static System.Threading.Tasks.Task ApplyRenameChangesAsync(
        List<RenameFileChanges> changes,
        string oldName,
        string newName,
        IDocumentService docs)
    {
        Services.IWorkspaceSession? session = null;
        try { session = AppServices.Provider.GetService<Services.IWorkspaceSession>(); } catch { /* design-time */ }
        return RenameApplier.ApplyAsync(changes, oldName, newName, docs, session,
            AppServices.Provider.GetService<INotificationService>(), AppServices.Provider.GetService<IWorkspaceUndoService>());
    }

    // Find all references (#4): configure Find-in-Files as a whole-word, project-scoped
    // search for the identifier and run it.
    private void ShowFindReferences(string term)
    {
        if (string.IsNullOrWhiteSpace(term)) return;
        ViewModels.SearchViewModel? vm = null;
        try { vm = AppServices.Provider.GetService<ViewModels.SearchViewModel>(); }
        catch { return; }
        if (vm is null) return;

        vm.Query = term;
        vm.WholeWord = true;
        vm.MatchCase = true;
        vm.UseRegex = false;
        vm.Scope = ViewModels.SearchViewModel.ScopeProject;
        ShowSearch(seedFromSelection: false);
        vm.SearchCommand.Execute(null);
    }

    // ----- notifications / toast center --------------------------

    private Avalonia.Controls.Notifications.WindowNotificationManager? _notificationManager;

    private void AttachNotifications(MainWindowViewModel vm)
    {
        _notificationManager = new Avalonia.Controls.Notifications.WindowNotificationManager(this)
        {
            Position = Avalonia.Controls.Notifications.NotificationPosition.BottomRight,
            MaxItems = 4,
        };
        vm.Notifications.Posted += (_, n) =>
            Avalonia.Threading.Dispatcher.UIThread.Post(() => ShowToast(n));
    }

    // Opening the bell flyout clears the unread badge (the flyout opens from the same click).
    private void OnNotificationsClick(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => (DataContext as MainWindowViewModel)?.MarkNotificationsRead();

    private void ShowToast(Services.AppNotification n)
    {
        if (_notificationManager is null) return;
        var type = n.Kind switch
        {
            Services.NotificationKind.Success => Avalonia.Controls.Notifications.NotificationType.Success,
            Services.NotificationKind.Warning => Avalonia.Controls.Notifications.NotificationType.Warning,
            Services.NotificationKind.Error   => Avalonia.Controls.Notifications.NotificationType.Error,
            _                                 => Avalonia.Controls.Notifications.NotificationType.Information,
        };
        // Errors linger; everything else auto-expires. A notification that carries an action (e.g.
        // "Show output", "Undo") shows it as a button, and stays a little longer to give time to reach it.
        var expiration = n.Kind == Services.NotificationKind.Error ? TimeSpan.FromSeconds(12) : TimeSpan.FromSeconds(6);
        // Clear of the native web views too (a docked 3D viewer), which are drawn over every toast.
        var (right, bottom) = WindowFit.ToastClearOfNativeViews(Bounds.Size, ToastColumnWidth, ToastBand,
            8, ToastBottomMargin(), NativeViewBounds());
        _notificationManager.Margin = new Thickness(0, 0, right, bottom);
        if (!n.HasAction)
        {
            _notificationManager.Show(new Avalonia.Controls.Notifications.Notification(n.Title, n.Message, type, n.ToastDuration ?? expiration));
            return;
        }
        var action = new Button { Content = n.ActionLabel };
        Avalonia.Automation.AutomationProperties.SetAutomationId(action, "Toast.Action");
        var buttons = new WrapPanel
        {
            Orientation = Avalonia.Layout.Orientation.Horizontal,
            ItemSpacing = 6,
            LineSpacing = 4,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right,
            Children = { action },
        };
        Button? secondary = null;
        if (n.HasSecondaryAction && n.SecondaryOnToast)
        {
            secondary = new Button { Content = n.SecondaryActionLabel };
            Avalonia.Automation.AutomationProperties.SetAutomationId(secondary, "Toast.SecondaryAction");
            buttons.Children.Add(secondary);
        }
        var content = new StackPanel
        {
            Spacing = 4,
            MaxWidth = 360,
            Children =
            {
                new TextBlock { Text = n.Title, FontWeight = Avalonia.Media.FontWeight.SemiBold, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                new TextBlock { Text = n.Message, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
                buttons,
            },
        };
        action.Click += (_, _) =>
        {
            _notificationManager.Close(content);
            n.Action!();
        };
        if (secondary is not null)
            secondary.Click += (_, _) =>
            {
                _notificationManager.Close(content);
                n.SecondaryAction!();
            };
        int more = 0;
        foreach (var (label, act) in n.MoreToastActions)
        {
            var b = new Button { Content = label };
            Avalonia.Automation.AutomationProperties.SetAutomationId(b, "Toast.MoreAction." + more++);
            b.Click += (_, _) => { _notificationManager.Close(content); act(); };
            buttons.Children.Add(b);
        }
        _notificationManager.Show(content, type, n.ToastDuration ?? expiration + TimeSpan.FromSeconds(4));
    }

    // Toasts stack up from the bottom of the window: keep them clear of the status bar and, when the
    // window runs past the bottom of the work area, inside what is actually visible.
    private double ToastBottomMargin()
    {
        double statusHeight = this.FindControl<Border>("StatusBarPanel")?.Bounds.Height ?? 0;
        double tabStrips = ToolTabStripClearance();
        var screen = Screens?.ScreenFromWindow(this) ?? Screens?.Primary;
        if (screen is null) return WindowFit.ToastBottomMargin(0, 0, statusHeight, tabStrips);
        double scale = screen.Scaling <= 0 ? 1 : screen.Scaling;
        double windowBottom = Position.Y / scale + Bounds.Height;
        double workBottom = (screen.WorkingArea.Y + screen.WorkingArea.Height) / scale;
        return WindowFit.ToastBottomMargin(windowBottom, workBottom, statusHeight, tabStrips);
    }

    /// <summary>Room the bottom-right toasts take: a toast's width with its margin, and two toasts' height.</summary>
    private const double ToastColumnWidth = 400, ToastBand = 200;

    // Where the visible native web views of this window are, in window coordinates.
    private List<Rect> NativeViewBounds()
    {
        var views = new List<Rect>();
        foreach (var web in this.GetVisualDescendants().OfType<NativeWebView>())
        {
            if (!web.IsEffectivelyVisible || web.TranslatePoint(default, this) is not { } origin) continue;
            views.Add(new Rect(origin, web.Bounds.Size));
        }
        return views;
    }

    // The tool docks put their tab strips along the bottom edge of the dock area, right where the
    // bottom-right toasts stack up: measure them so the toasts start above, not on top of, the tabs.
    private double ToolTabStripClearance()
    {
        var strips = new List<Rect>();
        foreach (var strip in this.GetVisualDescendants().OfType<Dock.Avalonia.Controls.ToolTabStrip>())
        {
            if (!strip.IsVisible || strip.TranslatePoint(default, this) is not { } origin) continue;
            strips.Add(new Rect(origin, strip.Bounds.Size));
        }
        return WindowFit.TabStripClearance(Bounds.Height, Bounds.Width - ToastColumnWidth, strips);
    }

    // ----- "open with" / file association ------------------------

    private void OpenStartupFileArgs(MainWindowViewModel vm)
    {
        var args = App.StartupFileArgs;
        if (args.Count == 0) return;
        // A .thconfig among them becomes the active configuration (after the session restore).
        _ = vm.OpenStartupFilesAsync(args.Where(p => OpenableExtensions.Contains(Path.GetExtension(p))).ToList());
    }

    // ----- drag-and-drop open (#17) --------------------------------------

    private static void OnDragOver(object? sender, DragEventArgs e) =>
        e.DragEffects = e.DataTransfer?.TryGetFiles() is { Length: > 0 }
            ? DragDropEffects.Copy : DragDropEffects.None;

    private void OnDrop(object? sender, DragEventArgs e)
    {
        if (e.DataTransfer?.TryGetFiles() is not { } files) return;

        IDocumentService? docs = null;
        try { docs = AppServices.Provider.GetService<IDocumentService>(); }
        catch { /* design-time / no container */ }
        if (docs is null) return;

        foreach (var item in files)
        {
            if (item is not IStorageFile file) continue;
            var path = file.TryGetLocalPath();
            if (string.IsNullOrEmpty(path)) continue;
            var ext = Path.GetExtension(path);
            if (OpenableExtensions.Contains(ext)) _ = docs.OpenFileAsync(path);
            else if (ImageExtensions.Contains(ext)) ScaffoldScrapForImage(path, docs);
            // Survex/Compass/GPX: the importers, as from the incoming folder.
            else if (DataContext is MainWindowViewModel vm
                     && Therion.Workspace.Incoming.IncomingFiles.Route(path) is Therion.Workspace.Incoming.IncomingRoute.ImportSurvey or Therion.Workspace.Incoming.IncomingRoute.ImportGpx)
                _ = ImportArrivedAsync(vm, path);
        }
    }

    // dropping a scan image scaffolds a .th2 scrap wired to it (Therion's scrap
    // `-sketch <image>`), opens it, and copies the `input` line for the survey's .th.
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".tif", ".tiff", ".xvi" };

    private void ScaffoldScrapForImage(string imagePath, IDocumentService docs)
    {
        try
        {
            var dir = Path.GetDirectoryName(imagePath);
            if (string.IsNullOrEmpty(dir)) return;
            var id = Path.GetFileNameWithoutExtension(imagePath);
            var th2Path = Path.Combine(dir, id + ".th2");
            if (!File.Exists(th2Path))
                using (Therion.Workspace.Editing.FileChanges.Track(th2Path, Therion.Workspace.Editing.FileChangeCause.Import))
                    File.WriteAllText(th2Path,
                    Therion.Workspace.Import.Th2Scaffold.NewScrap(id, "plan", Path.GetFileName(imagePath)));
            _ = docs.OpenFileAsync(th2Path);

            var inputLine = Therion.Workspace.Import.Th2Scaffold.InputLine(Path.GetFileName(th2Path));
            Services.ClipboardHelper.SetText(inputLine);
            (DataContext as MainWindowViewModel)?.Notifications.Success(
                "Scrap created", $"Wired '{Path.GetFileName(imagePath)}' to {id}.th2 — '{inputLine}' copied to clipboard.");
        }
        catch { /* best-effort drop */ }
    }

    // ----- UTIL calculators (Tools ▸ Calculators) --------------------------

    private void OnUnitConverter(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => new UnitConverterWindow().Show(this);

    private void OnCoordinateConverter(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => new CoordinateConverterWindow().Show(this);

    private void OnDeclinationCalculator(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
        => new DeclinationWindow().Show(this);

    private System.Threading.Tasks.Task OpenPreferences(string? section) => OpenPreferencesAsync(this, section);

    /// <summary>Opens Preferences over <paramref name="owner"/>, at <paramref name="section"/> ("git", or
    /// "git#Some.Control" for one setting) when given.</summary>
    internal static async System.Threading.Tasks.Task OpenPreferencesAsync(Window owner, string? section)
    {
        IAppSettingsService? settings = null;
        KeyboardShortcutsViewModel? keyboard = null;
        ILanguageService? language = null;
        SettingsViewModel? externalTools = null;
        FileAssociationsViewModel? associations = null;
        try
        {
            settings = AppServices.Provider.GetService<IAppSettingsService>();
            keyboard = AppServices.Provider.GetService<KeyboardShortcutsViewModel>();
            language = AppServices.Provider.GetService<ILanguageService>();
            externalTools = AppServices.Provider.GetService<SettingsViewModel>();
            associations = AppServices.Provider.GetService<FileAssociationsViewModel>();
        }
        catch { /* design-time / no container */ }
        if (settings is null) return;

        var vm = new PreferencesViewModel(settings, keyboard, language, externalTools, associations);
        if (AppServices.Provider.GetService<IWorkspaceTrustService>() is { } trustStore) vm.AttachTrust(trustStore);
        var gitPrefs = new GitPreferencesViewModel(settings, AppServices.Provider.GetService<IGitPermission>(),
            AppServices.Provider.GetService<Therion.Processing.Abstractions.IExternalToolPathOverrides>(),
            AppServices.Provider.GetService<IGitService>(), AppServices.Provider.GetService<IGitRemoteMemory>(),
            AppServices.Provider.GetService<IAskpassBridge>(), AppServices.Provider.GetService<IWorkspaceSession>()?.RootPath)
        {
            CompareService = AppServices.Provider.GetService<IExternalCompareService>(),
        };
        if (AppServices.Provider.GetService<IGitService>()?.Current is { State: GitRepoState.Ready, Repository: { } repository })
            gitPrefs.AttachRepository(repository.TopLevel,
                AppServices.Provider.GetService<IWorkspaceSession>()?.Candidates.Select(c => c.FullPath).ToList() ?? []);
        vm.AttachGit(gitPrefs);
        if (AppServices.Provider.GetService<ILocalHistoryService>() is { } localHistory)
            vm.AttachLocalHistory(new LocalHistoryPreferencesViewModel(settings, localHistory));
        if (!string.IsNullOrEmpty(section)) vm.SelectSectionById(section!);
        await new PreferencesWindow { DataContext = vm }.ShowDialog(owner);
    }

    private void AttachLayout(MainWindowViewModel vm)
    {
        _layout = vm.LayoutService;
        if (_layout is null) return;
        var s = _layout.Current;

        // Restore the normal window bounds first, then re-apply a maximized state on top so
        // un-maximizing returns to the saved size. The dock arrangement itself is restored
        // separately by the DockFactory.
        // No saved bounds (first start), or a saved size under the window minimum (325x50 was
        // written after repeated full-screen toggles): treat it as a first start.
        if (s.WindowLeft is not null && WindowFit.IsUsableSize(s.WindowWidth, s.WindowHeight, MinWidth, MinHeight))
        {
            Width = s.WindowWidth;
            Height = s.WindowHeight;
            if (s.WindowLeft is double l && s.WindowTop is double t)
            {
                try { Position = new PixelPoint((int)l, (int)t); } catch { }
            }
            this.ClampToWorkArea();   // saved on a bigger monitor, or a taller work area than now
        }
        else
            SizeForFirstRun();
        if ((WindowState)s.WindowState == WindowState.Maximized)
            WindowState = WindowState.Maximized;
    }

    // First start: most of the work area, centred, instead of a fixed 1300x800 that runs off a
    // 1366x768 screen (status bar and bottom tab strips out of reach).
    private void SizeForFirstRun()
    {
        var screen = Screens?.ScreenFromWindow(this) ?? Screens?.Primary;
        if (screen is null) return;
        double scale = screen.Scaling <= 0 ? 1 : screen.Scaling;
        var area = screen.WorkingArea;
        double chrome = WindowFitting.ChromeHeight(this);
        var (w, h) = WindowFit.FirstRunSize(MinWidth, MinHeight, area.Width / scale, area.Height / scale, chrome);
        Width = w;
        Height = h;
        // Centre the whole frame (title bar included); Position is the client area's corner.
        var (x, y) = WindowFit.Nudge(
            area.X / scale + (area.Width / scale - w) / 2, area.Y / scale + (area.Height / scale - h - chrome) / 2, w, h + chrome,
            area.X / scale, area.Y / scale, area.Width / scale, area.Height / scale);
        Position = new PixelPoint((int)(x * scale), (int)((y + chrome) * scale));
    }

    private void SaveLayout()
    {
        if (_layout is null) return;
        try
        {
            // Fold in the live dock pane sizes + active tabs before saving (#17).
            var persisted = _layout.Current;
            var current = persisted;
            if ((DataContext as MainWindowViewModel)?.Factory is { } factory)
                current = factory.CaptureLayoutState(current);
            // Only capture bounds while in the Normal state — when maximized/fullscreen the
            // reported size is the screen frame, so keeping the last Normal bounds lets a later
            // un-maximize restore the user's chosen size. The state itself is always recorded.
            // A transient degenerate size (mid full-screen toggle) is not a bound worth keeping.
            var next = WindowState == WindowState.Normal && WindowFit.IsUsableSize(Width, Height, MinWidth, MinHeight)
                ? current with
                {
                    WindowWidth = Width,
                    WindowHeight = Height,
                    WindowLeft = Position.X,
                    WindowTop = Position.Y,
                    WindowState = (int)WindowState.Normal,
                }
                : current with { WindowState = (int)WindowState };
            // Dedup against the PERSISTED state, not the freshly-captured one — comparing to
            // `current` swallowed every dock-only change (pane sizes, floats, profile): with an
            // unmoved/maximized window `next` always equaled it, so nothing was ever written.
            // The capture caches (floats/profile return the same instance when unchanged) keep
            // this value comparison cheap and stable across ticks.
            if (next == persisted) return; // value-equal record — nothing to write
            _layout.Save(next);
        }
        catch { /* best-effort */ }
    }

    // ----- continuous persistence (task 2) -------------------------------
    // Save the dock arrangement + window bounds on a timer (and on focus loss / close) so
    // the layout survives even a hard process stop from the debugger.
    private Avalonia.Threading.DispatcherTimer? _autosaveTimer;

    private void StartAutosave()
    {
        if (_autosaveTimer is not null) return;
        _autosaveTimer = new Avalonia.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(5),
        };
        _autosaveTimer.Tick += (_, _) => { PersistLayout(); PersistRecoveryBuffers(); };
        _autosaveTimer.Start();
    }

    /// <summary>writes the currently-dirty editor buffers to the crash-recovery folder.</summary>
    private void PersistRecoveryBuffers()
    {
        try { (DataContext as MainWindowViewModel)?.SaveRecoveryBuffers(); }
        catch { /* best-effort */ }
    }

    /// <summary>Persists the dock arrangement + window bounds (both deduplicated).</summary>
    private void PersistLayout()
    {
        (DataContext as MainWindowViewModel)?.Factory.SaveLayout();
        SaveLayout();
    }

    /// <summary>Persists layout + the open-document session.</summary>
    private void PersistAll()
    {
        (DataContext as MainWindowViewModel)?.PersistSession();
        PersistLayout();
    }

    private void AttachKeyboardShortcuts(MainWindowViewModel vm)
    {
        // Independent of the keyboard service — connect the MCP bridge first, so the R3 command tools
        // still work if the shortcut service is unavailable and we return early below.
        ConnectMcpBridge(vm);

        try { _shortcuts = AppServices.Provider.GetService<IKeyboardShortcutService>(); }
        catch { _shortcuts = null; }
        if (_shortcuts is null) return;

        // Feed the reactive tooltip source so {l:Tip} toolbar tooltips show — and live-update —
        // the current gesture for each action, and the same for {l:Gesture} menu InputGestures.
        ThIDE.Resources.TipProxy.Instance.Attach(_shortcuts);
        ThIDE.Resources.GestureProxy.Instance.Attach(_shortcuts);

        void Rebuild() => RebuildKeyBindings(vm, _shortcuts);
        _shortcuts.GesturesChanged += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Rebuild);
        Rebuild();

        vm.ShowFindInFilesRequested   += (_, _) => ShowSearch();
        vm.ShowReplaceInFilesRequested += (_, _) => ShowReplace();
        vm.RenameSymbolRequested       += (_, _) => TriggerRenameSymbol();
    }

    /// <summary>
    /// The shell-scoped id→command map. Built once (the command instances are stable) and shared by the
    /// keyboard bindings and the MCP ring-R3 <c>run_command</c> tool (T-03.5), so both reach commands by
    /// the same ids. Caret-scoped editor actions are matched by the focused editor, not listed here;
    /// RenameSymbol appears in both — the editor wins when focused, this covers a focused tool panel.
    /// </summary>
    private Dictionary<string, ICommand?> BuildShellCommandMap(MainWindowViewModel vm)
    {
        _toggleFullScreenCommand ??= new CommunityToolkit.Mvvm.Input.RelayCommand(ToggleFullScreen);
        return new Dictionary<string, ICommand?>(StringComparer.Ordinal)
        {
            [ShellCommandIds.Build]                    = vm.Build.BuildCommand,
            [ShellCommandIds.Rebuild]                  = vm.Build.RebuildCommand,
            [ShellCommandIds.CancelBuild]              = vm.Build.CancelCommand,
            [ShellCommandIds.OpenInLoch]               = vm.Build.OpenInLochCommand,
            [ShellCommandIds.OpenInAven]               = vm.Build.OpenInAvenCommand,
            [ShellCommandIds.ToggleWorkspaceExplorer]  = vm.ToggleWorkspaceExplorerCommand,
            [ShellCommandIds.ToggleDiagnostics]        = vm.ToggleDiagnosticsCommand,
            [ShellCommandIds.Save]                     = vm.SaveCommand,
            [ShellCommandIds.GoBack]                   = vm.GoBackCommand,
            [ShellCommandIds.GoForward]                = vm.GoForwardCommand,
            [ShellCommandIds.FindInFiles]              = vm.ShowFindInFilesCommand,
            [ShellCommandIds.ReplaceInFiles]           = vm.ShowReplaceInFilesCommand,
            [ShellCommandIds.RenameSymbol]             = vm.RenameSymbolCommand,
            [ShellCommandIds.QuickOpen]                = vm.QuickOpenCommand,
            [ShellCommandIds.CommandPalette]           = vm.CommandPaletteCommand,
            [ShellCommandIds.ReopenClosedTab]          = vm.ReopenClosedTabCommand,
            [ShellCommandIds.ToggleFullScreen]         = _toggleFullScreenCommand,
            [ShellCommandIds.NextProblem]              = vm.NextProblemCommand,
            [ShellCommandIds.PreviousProblem]          = vm.PreviousProblemCommand,
            [ShellCommandIds.NewFile]                  = vm.NewFileCommand,
            [ShellCommandIds.OpenFile]                 = vm.OpenFileCommand,
            [ShellCommandIds.OpenFolder]               = vm.OpenFolderCommand,
            [ShellCommandIds.OpenThconfig]             = vm.OpenThconfigCommand,
            [ShellCommandIds.ToggleObjectBrowser]      = vm.ToggleObjectBrowserCommand,
            [ShellCommandIds.ToggleOutline]            = vm.ToggleOutlineCommand,
            [ShellCommandIds.ToggleProject]            = vm.ToggleProjectCommand,
            [ShellCommandIds.ToggleLog]                = vm.ToggleLogCommand,
            [ShellCommandIds.ToggleLivePreview]        = vm.ToggleLivePreviewCommand,
            [ShellCommandIds.ToggleMapViewer]          = vm.ToggleMapViewerCommand,
            [ShellCommandIds.ToggleModel3DViewer]      = vm.ToggleModel3DViewerCommand,
            [ShellCommandIds.ToggleStructuralGeology]  = vm.ToggleStructuralGeologyCommand,
            [ShellCommandIds.ToggleBlenderAnimation]   = vm.ToggleBlenderAnimationCommand,
            [ShellCommandIds.SplitEditor]              = vm.SplitEditorCommand,
            [ShellCommandIds.ResetLayout]              = vm.ResetLayoutCommand,
            [ShellCommandIds.FloatActiveDocument]      = vm.FloatActiveDocumentCommand,
            [ShellCommandIds.QuickExport]              = vm.Build.ShowQuickExportCommand,
            [ShellCommandIds.OpenOutputFolder]         = vm.Build.OpenLastOutputFolderCommand,
            [ShellCommandIds.ToggleWordWrap]           = vm.ToggleWordWrapCommand,
            [ShellCommandIds.NewScrapScaffold]         = vm.NewScrapScaffoldCommand,
            [ShellCommandIds.GenerateReport]           = vm.GenerateReportCommand,
            [ShellCommandIds.SaveAs]                   = vm.SaveAsCommand,
            [ShellCommandIds.SaveAll]                  = vm.SaveAllCommand,
            [ShellCommandIds.CloseTab]                 = vm.CloseActiveTabCommand,
            [ShellCommandIds.OpenPreferences]          = vm.OpenPreferencesCommand,
            [ShellCommandIds.OpenKeyboardShortcuts]    = vm.OpenKeyboardShortcutsCommand,
            [ShellCommandIds.NextMapiahChange]         = vm.MapiahLink?.NextChangeCommand,
            [ShellCommandIds.PreviousMapiahChange]     = vm.MapiahLink?.PreviousChangeCommand,
        };
    }

    /// <summary>Connects the in-app MCP bridge to this shell so the guarded R3 tools drive real commands (T-03.5).</summary>
    private void ConnectMcpBridge(MainWindowViewModel vm)
    {
        UiBridge? bridge;
        try { bridge = AppServices.Provider.GetService<Therion.Mcp.IUiBridge>() as UiBridge; }
        catch { bridge = null; }
        if (bridge is null) return;

        var layoutPresets = new Dictionary<string, ICommand?>(StringComparer.OrdinalIgnoreCase)
        {
            ["default"]       = vm.ResetLayoutCommand,
            ["split2"]        = vm.ApplySplitLayout2Command,
            ["split3"]        = vm.ApplySplitLayout3Command,
            ["multi-monitor"] = vm.ApplyMultiMonitorLayoutCommand,
        };
        bridge.ConnectShell(BuildShellCommandMap(vm), vm.SaveAllDirtyAsync, layoutPresets, vm.Build.ResolveBuildEntry);
    }

    private void RebuildKeyBindings(MainWindowViewModel vm, IKeyboardShortcutService shortcuts)
    {
        var commandMap = BuildShellCommandMap(vm);

        KeyBindings.Clear();
        foreach (var (id, cmd) in commandMap)
        {
            if (cmd is null) continue;
            if (!shortcuts.Gestures.TryGetValue(id, out var gestureText) || string.IsNullOrWhiteSpace(gestureText))
                continue;
            KeyGesture? gesture;
            try { gesture = KeyGesture.Parse(gestureText); }
            catch { continue; }
            if (gesture is null) continue;
            KeyBindings.Add(new KeyBinding { Gesture = gesture, Command = cmd });
        }
    }
}
