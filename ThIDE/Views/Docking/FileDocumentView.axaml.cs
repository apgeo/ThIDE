using Therion.Workspace.Editing;
using System;
using System.ComponentModel;
using System.IO;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Therion.Build;
using Therion.Core;
using Therion.Processing.Abstractions;
using ThIDE.Editor;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.ViewModels;
using ThIDE.ViewModels.Docking;

namespace ThIDE.Views.Docking;

public partial class FileDocumentView : UserControl
{
    private FileDocumentViewModel? _vm;
    private FileSystemWatcher? _mapiahWatcher;
    private DateTime _lastMapiahReload = DateTime.MinValue;

    public FileDocumentView()
    {
        InitializeComponent();
        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += (_, _) =>
        {
            RestoreViewState();
            ApplyColumnVisibility();
            SubscribeThconfigSession();      // #3: keep the "set active thconfig" button state current
            UpdateThconfigButtonState();
            UpdateFoldToggleIcon();          // #2: initial fold-toggle icon
        };
        DetachedFromVisualTree += (_, _) => { DisposeMapiahWatcher(); UnsubscribeThconfigSession(); };
        if (this.FindControl<TherionTextEditor>("Editor") is { } editor)
        {
            editor.OpenFileRequested += OnOpenFileRequested;
            editor.OpenExternalRequested += OnOpenExternalRequested;
            editor.NavigateToSpanRequested += OnNavigateToSpanRequested;
            editor.CaretMoved += OnCaretMoved;
            editor.HoverTargetChanged += OnHoverTargetChanged;
            editor.RenameSymbolRequested += OnRenameSymbolRequested;
            editor.FindAllReferencesRequested += OnFindAllReferencesRequested;
            editor.StepOutRequested += OnStepOutRequested;
            editor.FoldStateChanged += OnFoldStateChanged;   // #2
            editor.SelectionChanged += OnEditorSelectionChanged;   // CAP-03: track selection for snippet Replace
            editor.ConflictCompareRequested += OnConflictCompareRequested;
            editor.ConflictCombineRequested += OnConflictCombineRequested;
            editor.ShowInMapiahRequested += OnShowInMapiahRequested;
            editor.CanShowInMapiah = CanShowInMapiah;
        }
    }

    // Keep the VM's HasSelection current so the assistant's Replace-selection snippet action knows
    // whether there is anything to replace (CAP-03).
    private void OnEditorSelectionChanged(object? sender, EventArgs e)
    {
        if (_vm is not null && sender is TherionTextEditor ed) _vm.SetHasSelection(ed.HasSelection);
    }

    // The assistant asked to drop a code snippet into this document (CAP-03). Route through the editor
    // so the edit goes onto the native undo stack and triggers the normal dirty/re-parse pipeline.
    private void OnInsertAtCaretRequested(object? sender, string text) =>
        this.FindControl<TherionTextEditor>("Editor")?.InsertSnippetAtCaret(text);

    private void OnReplaceSelectionRequested(object? sender, string text) =>
        this.FindControl<TherionTextEditor>("Editor")?.ReplaceSelectionWithSnippet(text);

    private void OnApplyEditsRequested(object? sender, TextEditsRequest request)
    {
        if (request.Handled) return; // another view of the same document already applied them
        if (this.FindControl<TherionTextEditor>("Editor") is not { } editor || !editor.HasDocument) return;
        request.Handled = true;
        request.Applied = editor.ApplyTextEdits(request.Edits);
    }

    // ---- #2: fold / unfold all toggle button ----------------------------------

    private void OnToggleFoldAll(object? sender, RoutedEventArgs e)
        => this.FindControl<TherionTextEditor>("Editor")?.ToggleFoldAll();

    private void OnFoldStateChanged(object? sender, EventArgs e)
        => Avalonia.Threading.Dispatcher.UIThread.Post(UpdateFoldToggleIcon);

    // Swaps the button's icon + tooltip to reflect whether everything is folded (offer "unfold")
    // or not (offer "fold"); disabled when the document has no foldable regions.
    private void UpdateFoldToggleIcon()
    {
        var editor = this.FindControl<TherionTextEditor>("Editor");
        var btn = this.FindControl<Button>("FoldToggleButton");
        var icon = this.FindControl<PathIcon>("FoldToggleIcon");
        if (editor is null || btn is null || icon is null) return;

        btn.IsEnabled = editor.HasFoldings;
        bool allFolded = editor.AllFolded;
        var key = allFolded ? "Icon.UnfoldMore" : "Icon.UnfoldLess";
        if (this.TryFindResource(key, out var res) && res is Avalonia.Media.Geometry g) icon.Data = g;
        var tip = ThIDE.Resources.Tr.Get(allFolded ? "Menu_Edit_UnfoldAll" : "Menu_Edit_FoldAll");
        ToolTip.SetTip(btn, tip);
        Avalonia.Automation.AutomationProperties.SetName(btn, tip);
    }

    // ---- #3: enable "set active thconfig" only when it isn't already active ----

    private IWorkspaceSession? _thconfigSession;

    private void SubscribeThconfigSession()
    {
        if (_thconfigSession is not null) return;
        _thconfigSession = TrySession();
        if (_thconfigSession is not null) _thconfigSession.Changed += OnThconfigSessionChanged;
    }

    private void UnsubscribeThconfigSession()
    {
        if (_thconfigSession is null) return;
        _thconfigSession.Changed -= OnThconfigSessionChanged;
        _thconfigSession = null;
    }

    private void OnThconfigSessionChanged(object? sender, EventArgs e)
        => Avalonia.Threading.Dispatcher.UIThread.Post(UpdateThconfigButtonState);

    private void UpdateThconfigButtonState()
    {
        if (this.FindControl<Button>("SetActiveThconfigButton") is not { } btn) return;
        btn.IsEnabled = _vm is { IsThconfigFile: true } vm && !IsActiveThconfig(vm.FilePath);
    }

    private static bool IsActiveThconfig(string filePath)
    {
        var active = TrySession()?.ActiveThconfig?.FullPath;
        if (string.IsNullOrEmpty(active) || string.IsNullOrEmpty(filePath)) return false;
        try
        {
            return string.Equals(System.IO.Path.GetFullPath(active), System.IO.Path.GetFullPath(filePath),
                StringComparison.OrdinalIgnoreCase);
        }
        catch { return string.Equals(active, filePath, StringComparison.OrdinalIgnoreCase); }
    }

    // step back out of an included file to whoever opened it (reuses the nav history).
    private void OnStepOutRequested(object? sender, EventArgs e)
        => _ = TryDocuments()?.GoBackAsync();

    // Reveal-in-workspace button (#1): ask the Workspace Explorer to switch to file view
    // and select/expand to this document's file (only if it lives under the workspace root).
    private void OnSelectInWorkspace(object? sender, RoutedEventArgs e)
    {
        if (_vm?.FilePath is { } path && !string.IsNullOrEmpty(path))
            TryDocuments()?.RequestSelectFileInWorkspace(path);
    }

    // Go to the parent / including file. Opens it (if not already open) and switches to it. When
    // several files include this one, a flyout lets the user pick which parent to open.
    private void OnGoToParentFile(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || TryDocuments() is not { } docs) return;
        var parents = _vm.ParentFiles;
        if (parents.Count == 0) return;
        if (parents.Count == 1 || sender is not Button button)
        {
            _ = docs.OpenFileAsync(parents[0]);
            return;
        }

        var flyout = new MenuFlyout();
        var items = new System.Collections.Generic.List<Control>();
        foreach (var parent in parents)
        {
            var path = parent;
            var item = new MenuItem
            {
                Header = System.IO.Path.GetFileName(path),
                [ToolTip.TipProperty] = path,
            };
            item.Click += (_, _) => _ = docs.OpenFileAsync(path);
            items.Add(item);
        }
        flyout.ItemsSource = items;
        flyout.ShowAt(button);
    }

    // thconfig actions (#1): make this thconfig the active project configuration.
    private void OnSetActiveThconfig(object? sender, RoutedEventArgs e)
    {
        if (_vm is { IsThconfigFile: true } vm) _ = ActivateThconfigAsync(vm.FilePath, setWorkingDir: false);
    }

    // thconfig actions (#1): set this file's folder as the working directory, then activate it.
    private void OnSetWorkingDirectory(object? sender, RoutedEventArgs e)
    {
        if (_vm is { IsThconfigFile: true } vm) _ = ActivateThconfigAsync(vm.FilePath, setWorkingDir: true);
    }

    // Switches the workspace's active thconfig (and optionally its working-directory root) to this
    // file, through the single IDocumentService entry point. The session raises Changed, so the build
    // pipeline, object graph, orphan banners, window title and workspace-explorer selection all
    // re-target without any extra wiring here.
    private static async System.Threading.Tasks.Task ActivateThconfigAsync(string path, bool setWorkingDir)
    {
        if (TryDocuments() is not { } documents) return;
        try
        {
            await documents.ActivateThconfigAsync(path,
                new ThconfigActivation(SetWorkingDirectory: setWorkingDir, Notify: true)).ConfigureAwait(true);
        }
        catch { /* best-effort — design-time / no container / load failure */ }
    }

    private void OnRenameSymbolRequested(object? sender, (string Raw, Therion.Processing.Abstractions.ReferenceKind Kind) args)
        => TryDocuments()?.RequestRenameSymbol(args.Raw, args.Kind);

    private void OnFindAllReferencesRequested(object? sender, (string Raw, Therion.Processing.Abstractions.ReferenceKind Kind, int Offset) args)
        => TryDocuments()?.RequestFindAllReferences(args.Raw, args.Kind, _vm?.FilePath, args.Offset);

    // Ask the Workspace Explorer to reveal the hovered link's target (gated by its toggle, #8).
    private void OnHoverTargetChanged(object? sender, SourceSpan? target)
    {
        if (target is { } span) TryDocuments()?.RequestRevealInWorkspace(span);
    }

    // An export/output link (.lox/.pdf/.3d/...) — open in the OS default viewer (#15)
    // through the cross-platform IShellOpener (Windows ShellExecute / macOS `open` /
    // Linux `xdg-open`), rather than a raw Process.Start whose UseShellExecute=true only
    // resolves a default handler reliably on Windows.
    private void OnOpenExternalRequested(object? sender, string path)
        => TryShellOpener()?.Open(path);

    private void OnCaretMoved(object? sender, SourceSpan span)
    {
        if (_vm is null) return;
        _vm.SetCaret(span);
        _vm.SavedCaretOffset = span.StartOffset; // remember position for tab switches (#11)

        // Feed the caret into the back/forward history, but skip moves driven by
        // highlighted-term navigation (next-occurrence cycling, Ctrl+Shift+F12), per #1. Pointer clicks are
        // recorded even for short moves so back/forward tracks all visited points (#8).
        var ed = sender as TherionTextEditor;
        // find-next moves from the search panel are excluded from the trail too.
        bool termNav = (ed?.IsTermNavigating ?? false) || (ed?.LastCaretMoveFromSearch ?? false);
        bool fromPointer = ed?.LastCaretMoveFromPointer ?? false;
        TryDocuments()?.ReportCaret(span, termNav, fromPointer);
    }

    // Restore the caret when this tab is shown again — unless a navigation scroll is pending.
    private void RestoreViewState()
    {
        if (_vm is null || _vm.PendingScroll is not null || _vm.SavedCaretOffset <= 0) return;
        var offset = _vm.SavedCaretOffset;
        Dispatcher.UIThread.Post(
            () => this.FindControl<TherionTextEditor>("Editor")?.RestoreCaret(offset),
            DispatcherPriority.Loaded);
    }

    // Compare above a merge conflict block: mine, the common ancestor and theirs of this file.
    private void OnConflictCompareRequested(object? sender, string path)
    {
        try { AppServices.Provider.GetService<ConflictsViewModel>()?.CompareFileCommand.Execute(path); }
        catch { /* design-time / no container */ }
    }

    // Combine Additions above a merge conflict block: both sides' lines, when both only added some.
    private async void OnConflictCombineRequested(object? sender, ConflictCombineRequest request)
    {
        ConflictsViewModel? conflicts;
        try { conflicts = AppServices.Provider.GetService<ConflictsViewModel>(); }
        catch { return; /* design-time / no container */ }
        if (conflicts is null || sender is not TherionTextEditor editor) return;
        if (await conflicts.CombineBlockAsync(request.FilePath, request.Text, request.Block) is { } text)
            editor.ReplaceConflictBlock(request.Block, text);
    }

    private void OnOpenFileRequested(object? sender, string path)
    {
        // The editor resolved an input/load target; open it as a document.
        _ = TryDocuments()?.OpenFileAsync(path);
    }

    private void OnNavigateToSpanRequested(object? sender, SourceSpan span)
    {
        // A cross-file reference resolved into another file — open it and scroll/flash.
        _ = TryDocuments()?.NavigateToSpanAsync(span);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_vm?.Measurements is { } oldMvm)
            oldMvm.PropertyChanged -= OnMeasurementsPropertyChanged;

        if (_vm is not null)
        {
            _vm.ScrollToSpanRequested -= OnScrollRequested;
            _vm.OpenLimitSettingsRequested -= OnOpenLimitSettings;
            _vm.SaveCleanupRequested -= OnSaveCleanupRequested;
            _vm.CompareExternalRequested -= OnCompareExternalRequested;
            _vm.InsertAtCaretRequested -= OnInsertAtCaretRequested;
            _vm.ReplaceSelectionRequested -= OnReplaceSelectionRequested;
            _vm.ApplyEditsRequested -= OnApplyEditsRequested;
        }
        DisposeMapiahWatcher(); // the watcher is tied to the previous document's file
        _vm = DataContext as FileDocumentViewModel;
        if (_vm is not null)
        {
            // A restored tab shown here (a float window, a split well) loads even when it is not the active
            // one — once the UI thread is idle and only if it is still shown here: closing many tabs shows
            // each next one for a moment only.
            var shown = _vm;
            _vm.LoadWhenIdle(() => ReferenceEquals(_vm, shown));
            _vm.ScrollToSpanRequested += OnScrollRequested;
            _vm.OpenLimitSettingsRequested += OnOpenLimitSettings;
            _vm.SaveCleanupRequested += OnSaveCleanupRequested;
            _vm.CompareExternalRequested += OnCompareExternalRequested;
            _vm.InsertAtCaretRequested += OnInsertAtCaretRequested;
            _vm.ReplaceSelectionRequested += OnReplaceSelectionRequested;
            _vm.ApplyEditsRequested += OnApplyEditsRequested;
            // Seed the VM's selection state for the new document (the editor may already have one).
            if (this.FindControl<TherionTextEditor>("Editor") is { } ed) _vm.SetHasSelection(ed.HasSelection);
            ApplyPendingScrollDeferred();
            if (_vm.Measurements is { } mvm)
                mvm.PropertyChanged += OnMeasurementsPropertyChanged;
        }
        UpdateThconfigButtonState();   // #3: reflect whether the new document is the active thconfig
        UpdateFoldToggleIcon();        // #2: reset the fold-toggle icon for the new document
    }

    // "Compare" on the external-change banner → read-only disk-vs-editor diff.
    private void OnCompareExternalRequested(object? sender, string diskText)
    {
        if (_vm is null || TopLevel.GetTopLevel(this) is not Window owner) return;
        var name = System.IO.Path.GetFileName(_vm.FilePath ?? "");
        var request = new CompareRequest(string.Format(Tr.Get("Diff_ExternalTitleFmt"), name),
            Tr.Get("Diff_OnDisk"), diskText, Tr.Get("Diff_InEditor"), _vm.DocumentText);
        new DiffEditorWindow(new DiffEditorViewModel(request)).Show(owner);
    }

    // Large-file banner "Settings…" button (#10): open Preferences at the Performance section.
    private async void OnOpenLimitSettings(object? sender, EventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner) return;
        IAppSettingsService? settings = null;
        ViewModels.KeyboardShortcutsViewModel? keyboard = null;
        IServiceProvider? sp = null;
        try { sp = AppServices.Provider; } catch { return; }
        settings = sp.GetService<IAppSettingsService>();
        keyboard = sp.GetService<ViewModels.KeyboardShortcutsViewModel>();
        var language = sp.GetService<ILanguageService>();
        var externalTools = sp.GetService<ViewModels.SettingsViewModel>();
        if (settings is null) return;

        var vm = new ViewModels.PreferencesViewModel(settings, keyboard, language, externalTools);
        vm.SelectSectionById("performance");
        await new PreferencesWindow { DataContext = vm }.ShowDialog(owner);
    }

    private void OnScrollRequested(object? sender, SourceSpan span)
    {
        this.FindControl<TherionTextEditor>("Editor")?.ScrollTo(span, _vm?.PendingScrollFocus ?? true, _vm?.PendingScrollSelectLines ?? false);
        _vm?.ClearPendingScroll();
    }

    // clean the document in place before the shell writes it, so the caret is preserved.
    private void OnSaveCleanupRequested(object? sender, EventArgs e)
        => this.FindControl<TherionTextEditor>("Editor")?.ApplySaveCleanup();

    // A document opened via navigation may bind its view after the scroll was requested;
    // replay the pending target once the editor is laid out.
    private void ApplyPendingScrollDeferred()
    {
        if (_vm?.PendingScroll is not { } span) return;
        Dispatcher.UIThread.Post(() =>
        {
            this.FindControl<TherionTextEditor>("Editor")?.ScrollTo(span, _vm?.PendingScrollFocus ?? true, _vm?.PendingScrollSelectLines ?? false);
            _vm?.ClearPendingScroll();
        }, DispatcherPriority.Loaded);
    }

    // ---- Column visibility ----

    private void OnMeasurementsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm?.Measurements is not { } mvm) return;
        var g = this.FindControl<DataGrid>("ShotsGrid");
        if (g is not null && g.Columns.Count == 12)
        {
            switch (e.PropertyName)
            {
                case nameof(MeasurementsViewModel.ShotsColSurvey):     g.Columns[0].IsVisible  = mvm.ShotsColSurvey;     break;
                case nameof(MeasurementsViewModel.ShotsColFrom):        g.Columns[1].IsVisible  = mvm.ShotsColFrom;        break;
                case nameof(MeasurementsViewModel.ShotsColTo):          g.Columns[2].IsVisible  = mvm.ShotsColTo;          break;
                case nameof(MeasurementsViewModel.ShotsColLength):      g.Columns[3].IsVisible  = mvm.ShotsColLength;      break;
                case nameof(MeasurementsViewModel.ShotsColCompass):     g.Columns[4].IsVisible  = mvm.ShotsColCompass;     break;
                case nameof(MeasurementsViewModel.ShotsColClino):       g.Columns[5].IsVisible  = mvm.ShotsColClino;       break;
                case nameof(MeasurementsViewModel.ShotsColSurface):     g.Columns[6].IsVisible  = mvm.ShotsColSurface;     break;
                case nameof(MeasurementsViewModel.ShotsColDuplicate):   g.Columns[7].IsVisible  = mvm.ShotsColDuplicate;   break;
                case nameof(MeasurementsViewModel.ShotsColSplay):       g.Columns[8].IsVisible  = mvm.ShotsColSplay;       break;
                case nameof(MeasurementsViewModel.ShotsColApproximate): g.Columns[9].IsVisible  = mvm.ShotsColApproximate; break;
                case nameof(MeasurementsViewModel.ShotsColComment):     g.Columns[10].IsVisible = mvm.ShotsColComment;     break;
                case nameof(MeasurementsViewModel.ShotsColLine):        g.Columns[11].IsVisible = mvm.ShotsColLine;        break;
            }
        }
        var sg = this.FindControl<DataGrid>("StationsGrid");
        if (sg is not null && sg.Columns.Count == 4)
        {
            switch (e.PropertyName)
            {
                case nameof(MeasurementsViewModel.StationsColSurvey): sg.Columns[1].IsVisible = mvm.StationsColSurvey; break;
                case nameof(MeasurementsViewModel.StationsColKind):   sg.Columns[2].IsVisible = mvm.StationsColKind;   break;
                case nameof(MeasurementsViewModel.StationsColLine):   sg.Columns[3].IsVisible = mvm.StationsColLine;   break;
            }
        }
    }

    private void ApplyColumnVisibility()
    {
        if (_vm?.Measurements is not { } mvm) return;
        var g = this.FindControl<DataGrid>("ShotsGrid");
        if (g is not null && g.Columns.Count == 12)
        {
            g.Columns[0].IsVisible  = mvm.ShotsColSurvey;
            g.Columns[1].IsVisible  = mvm.ShotsColFrom;
            g.Columns[2].IsVisible  = mvm.ShotsColTo;
            g.Columns[3].IsVisible  = mvm.ShotsColLength;
            g.Columns[4].IsVisible  = mvm.ShotsColCompass;
            g.Columns[5].IsVisible  = mvm.ShotsColClino;
            g.Columns[6].IsVisible  = mvm.ShotsColSurface;
            g.Columns[7].IsVisible  = mvm.ShotsColDuplicate;
            g.Columns[8].IsVisible  = mvm.ShotsColSplay;
            g.Columns[9].IsVisible  = mvm.ShotsColApproximate;
            g.Columns[10].IsVisible = mvm.ShotsColComment;
            g.Columns[11].IsVisible = mvm.ShotsColLine;
        }
        var sg = this.FindControl<DataGrid>("StationsGrid");
        if (sg is not null && sg.Columns.Count == 4)
        {
            sg.Columns[1].IsVisible = mvm.StationsColSurvey;
            sg.Columns[2].IsVisible = mvm.StationsColKind;
            sg.Columns[3].IsVisible = mvm.StationsColLine;
        }
    }

    // ---- Auto-fit handlers ----

    private void OnFitShotsColumns(object? sender, RoutedEventArgs e)
    {
        var g = this.FindControl<DataGrid>("ShotsGrid");
        if (g is null) return;
        foreach (var col in g.Columns)
            col.Width = DataGridLength.Auto;
    }

    private void OnFitStationsColumns(object? sender, RoutedEventArgs e)
    {
        var g = this.FindControl<DataGrid>("StationsGrid");
        if (g is null) return;
        foreach (var col in g.Columns)
            col.Width = DataGridLength.Auto;
    }

    // ---- Shots context menu ----

    private MeasurementRow? ShotGridSelectedRow()
        => this.FindControl<DataGrid>("ShotsGrid")?.SelectedItem as MeasurementRow;

    private DataGridColumn? ShotGridCurrentColumn()
        => this.FindControl<DataGrid>("ShotsGrid")?.CurrentColumn;

    private void OnCopyShotRow(object? sender, RoutedEventArgs e)
    {
        if (ShotGridSelectedRow() is not { } row) return;
        var text = string.Join("\t",
            row.Survey, row.From, row.To,
            row.Length?.ToString() ?? "", row.Compass?.ToString() ?? "", row.Clino?.ToString() ?? "",
            row.Surface ? "1" : "0", row.Duplicate ? "1" : "0",
            row.Splay ? "1" : "0", row.Approximate ? "1" : "0",
            row.Comment ?? "", row.Line.ToString());
        CopyToClipboard(text);
    }

    private void OnCopyShotCell(object? sender, RoutedEventArgs e)
    {
        if (ShotGridSelectedRow() is not { } row) return;
        var text = GetShotCellValue(row, this.FindControl<DataGrid>("ShotsGrid"));
        if (text is null) return;
        CopyToClipboard(text);
    }

    private void OnGoToShotSource(object? sender, RoutedEventArgs e)
    {
        if (ShotGridSelectedRow() is not { } row) return;
        GoToLine(row.Line);
    }

    private void OnGoToShotDefFrom(object? sender, RoutedEventArgs e)
    {
        if (ShotGridSelectedRow() is not { } row) return;
        GoToDefinition(row.FromFull);
    }

    private void OnGoToShotDefTo(object? sender, RoutedEventArgs e)
    {
        if (ShotGridSelectedRow() is not { } row) return;
        GoToDefinition(row.ToFull);
    }

    private void OnRenameFromStation(object? sender, RoutedEventArgs e)
    {
        if (ShotGridSelectedRow() is not { } row) return;
        TryDocuments()?.RequestRenameSymbol(row.FromShort, ReferenceKind.Station);
    }

    private void OnRenameToStation(object? sender, RoutedEventArgs e)
    {
        if (ShotGridSelectedRow() is not { } row) return;
        TryDocuments()?.RequestRenameSymbol(row.ToShort, ReferenceKind.Station);
    }

    // Headers are localized via {l:Loc}, so map the current cell by its (stable) column index
    // instead of the translated header text. Order MUST match the ShotsGrid columns in XAML.
    private static string? GetShotCellValue(MeasurementRow row, DataGrid? grid)
    {
        if (grid?.CurrentColumn is not { } col) return null;
        return grid.Columns.IndexOf(col) switch
        {
            0  => row.Survey,
            1  => row.From,
            2  => row.To,
            3  => row.Length?.ToString(),
            4  => row.Compass?.ToString(),
            5  => row.Clino?.ToString(),
            6  => row.Surface     ? "1" : "0",
            7  => row.Duplicate   ? "1" : "0",
            8  => row.Splay       ? "1" : "0",
            9  => row.Approximate ? "1" : "0",
            10 => row.Comment,
            11 => row.Line.ToString(),
            _  => null,
        };
    }

    // ---- Stations context menu ----

    private StationMeasurementRow? StationGridSelectedRow()
        => this.FindControl<DataGrid>("StationsGrid")?.SelectedItem as StationMeasurementRow;

    private DataGridColumn? StationGridCurrentColumn()
        => this.FindControl<DataGrid>("StationsGrid")?.CurrentColumn;

    private void OnCopyStationRow(object? sender, RoutedEventArgs e)
    {
        if (StationGridSelectedRow() is not { } row) return;
        var text = string.Join("\t", row.Name, row.Survey, row.Kind, row.Line.ToString());
        CopyToClipboard(text);
    }

    private void OnCopyStationCell(object? sender, RoutedEventArgs e)
    {
        if (StationGridSelectedRow() is not { } row) return;
        var text = GetStationCellValue(row, this.FindControl<DataGrid>("StationsGrid"));
        if (text is null) return;
        CopyToClipboard(text);
    }

    private void OnGoToStationSource(object? sender, RoutedEventArgs e)
    {
        if (StationGridSelectedRow() is not { } row) return;
        GoToLine(row.Line);
    }

    private void OnGoToStationDeclaration(object? sender, RoutedEventArgs e)
    {
        if (StationGridSelectedRow() is not { } row) return;
        GoToDefinition(row.FullName);
    }

    private void OnRenameStation(object? sender, RoutedEventArgs e)
    {
        if (StationGridSelectedRow() is not { } row) return;
        TryDocuments()?.RequestRenameSymbol(row.ShortName, ReferenceKind.Station);
    }

    // reveal the selected station/shot endpoint in the embedded 3D viewer.
    private void OnShowStationIn3D(object? sender, RoutedEventArgs e)
    {
        if (StationGridSelectedRow() is { } row) TryDocuments()?.RequestShowInModel3D(row.FullName);
    }

    // A splay's anonymous end has no name in the model, so its end is shown as the splay of the
    // named station that matches the shot's readings; the named end is shown as a station.
    private void OnShowShotFromIn3D(object? sender, RoutedEventArgs e)
    {
        if (ShotGridSelectedRow() is { } row) TryDocuments()?.RequestShowInModel3D(MeasurementsViewModel.Model3DTargetFor(row, toEnd: false));
    }

    private void OnShowShotToIn3D(object? sender, RoutedEventArgs e)
    {
        if (ShotGridSelectedRow() is { } row) TryDocuments()?.RequestShowInModel3D(MeasurementsViewModel.Model3DTargetFor(row, toEnd: true));
    }

    // Column index instead of translated header text. Order MUST match the StationsGrid columns.
    private static string? GetStationCellValue(StationMeasurementRow row, DataGrid? grid)
    {
        if (grid?.CurrentColumn is not { } col) return null;
        return grid.Columns.IndexOf(col) switch
        {
            0 => row.Name,
            1 => row.Survey,
            2 => row.Kind,
            3 => row.Line.ToString(),
            _ => null,
        };
    }

    // ---- Navigation helpers ----

    private void GoToLine(int line)
    {
        // Switch to Source tab and scroll to the line.
        if (this.FindControl<TabControl>("DocumentTabControl") is { } tc)
            tc.SelectedIndex = 0;
        Dispatcher.UIThread.Post(
            () => this.FindControl<TherionTextEditor>("Editor")?.ScrollTo(line, 1),
            DispatcherPriority.Loaded);
    }

    private void GoToDefinition(string qualifiedName)
    {
        try
        {
            var nav = AppServices.Provider.GetService<ISymbolNavigationService>();
            var span = nav?.GoToDefinition(qualifiedName, ReferenceKind.Station);
            if (span is not { } s || s.IsEmpty) return;

            // Same file → switch to Source tab and scroll.
            if (FilePaths.Comparer.Equals(s.FilePath, _vm?.FilePath))
                GoToLine(s.Start.Line);
            else
                _ = TryDocuments()?.NavigateToSpanAsync(s);
        }
        catch { }
    }

    private void CopyToClipboard(string text)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.Clipboard is { } clipboard)
            _ = clipboard.SetTextAsync(text);
    }

    // ---- Edit with Mapiah (external .th2 sketch editor) ------------------

    private async void OnEditWithMapiah(object? sender, RoutedEventArgs e)
    {
        if (_vm is null || !_vm.IsTh2File) return;

        var owner = TopLevel.GetTopLevel(this) as Window;

        // Persist any pending edits so Mapiah opens the latest text — an ordinary save, so the file
        // keeps its encoding and our own write doesn't raise the "changed on disk" banner.
        if (_vm.IsDirty)
        {
            try
            {
                if (AppServices.Provider.GetService<IDocumentService>() is { } documents)
                    await documents.SaveDocumentAsync(_vm).ConfigureAwait(true);
            }
            catch { /* fall through — let Mapiah open whatever is on disk */ }
        }

        if (TryMapiahLink() is { } link)
        {
            var linked = await link.EditAsync(_vm.FilePath).ConfigureAwait(true);
            switch (linked.Outcome)
            {
                case MapiahEditOutcome.OpenedInLinkedMapiah:
                    _vm.InfoBanner = ThIDE.Resources.Tr.Get("MapiahLink_OpenedInLinked");
                    break;
                case MapiahEditOutcome.Launched:
                    StartMapiahWatch(_vm.FilePath);
                    _vm.InfoBanner = ThIDE.Resources.Tr.Get("File_MapiahOpened");
                    break;
                case MapiahEditOutcome.NotInstalled:
                    if (owner is not null) await HandleMapiahNotFoundAsync(owner);
                    break;
                case MapiahEditOutcome.LaunchFailed:
                    _vm.InfoBanner = string.Format(ThIDE.Resources.Tr.Get("File_MapiahLaunchFailed"), linked.Error ?? "?");
                    break;
            }
            return;
        }

        var mapiah = TryMapiah();
        if (mapiah is null) return;

        var result = await mapiah.EditAsync(_vm.FilePath).ConfigureAwait(true);
        switch (result.Status)
        {
            case MapiahLaunchStatus.Launched:
                StartMapiahWatch(_vm.FilePath);
                _vm.InfoBanner = ThIDE.Resources.Tr.Get("File_MapiahOpened");
                break;
            case MapiahLaunchStatus.NotInstalled:
                if (owner is not null) await HandleMapiahNotFoundAsync(owner);
                break;
            case MapiahLaunchStatus.LaunchFailed:
                _vm.InfoBanner = string.Format(ThIDE.Resources.Tr.Get("File_MapiahLaunchFailed"), result.Error ?? "?");
                break;
        }
    }

    // "Show in Mapiah" (editor context menu): what the caret is on, in the linked Mapiah.
    private void OnShowInMapiahRequested(object? sender, (int Offset, int Line) at)
    {
        if (_vm is null || string.IsNullOrEmpty(_vm.FilePath) || TryMapiahLink() is not { } link) return;
        _ = link.ShowInMapiahAsync(_vm.FilePath, at.Offset, at.Line);
    }

    private bool CanShowInMapiah() =>
        _vm is not null && !string.IsNullOrEmpty(_vm.FilePath) && TryMapiahLink()?.CanShowInMapiah(_vm.FilePath) == true;

    private async System.Threading.Tasks.Task HandleMapiahNotFoundAsync(Window owner)
    {
        IMapiahUpdateService? updates = null;
        try { updates = AppServices.Provider.GetService<IMapiahUpdateService>(); } catch { /* no container (tests) */ }
        bool canInstall = updates is not null && Therion.Build.Mapiah.MapiahReleaseFeed.CurrentAssetKind() is not null;
        var choice = await new MapiahNotFoundDialog(canInstall).ShowAsync(owner);
        switch (choice)
        {
            case MapiahNotFoundChoice.InstallForMe when updates is not null:
                if (_vm is not null) _vm.InfoBanner = ThIDE.Resources.Tr.Get("MapiahUpd_Installing");
                var result = await updates.InstallIfMissingAsync().ConfigureAwait(true);
                if (_vm is not null) _vm.InfoBanner = result.Success ? ThIDE.Resources.Tr.Get("MapiahUpd_InstalledTryAgain") : result.Message;
                break;
            case MapiahNotFoundChoice.Download:
                TryShellOpener()?.Open(MapiahLinks.Releases);
                break;
            case MapiahNotFoundChoice.OpenSettings:
                (owner.DataContext as MainWindowViewModel)?.ToggleSettingsCommand.Execute(null);
                break;
        }
    }

    // Watch the .th2 on disk while it's open in Mapiah: when Mapiah saves, reload it into this
    // tab (silently when clean, via the standard external-change banner when we have edits).
    private void StartMapiahWatch(string path)
    {
        if (_mapiahWatcher is not null) return;
        var dir = Path.GetDirectoryName(path);
        var file = Path.GetFileName(path);
        if (string.IsNullOrEmpty(dir) || string.IsNullOrEmpty(file) || !Directory.Exists(dir)) return;

        try
        {
            var w = new FileSystemWatcher(dir, file)
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.Size,
                EnableRaisingEvents = true,
            };
            w.Changed += OnMapiahFileChanged;
            w.Created += OnMapiahFileChanged;
            _mapiahWatcher = w;
        }
        catch { /* best-effort */ }
    }

    private void OnMapiahFileChanged(object? sender, FileSystemEventArgs e)
    {
        // FileSystemWatcher fires multiple times per save — debounce to one reload per burst.
        var now = DateTime.UtcNow;
        if (now - _lastMapiahReload < TimeSpan.FromMilliseconds(400)) return;
        _lastMapiahReload = now;
        Dispatcher.UIThread.Post(() =>
            _vm?.NotifyExternalChange(DateTime.Now, deleted: false, autoReload: true));
    }

    private void DisposeMapiahWatcher()
    {
        if (_mapiahWatcher is null) return;
        try
        {
            _mapiahWatcher.Changed -= OnMapiahFileChanged;
            _mapiahWatcher.Created -= OnMapiahFileChanged;
            _mapiahWatcher.Dispose();
        }
        catch { }
        _mapiahWatcher = null;
    }

    private static IMapiahLinkService? TryMapiahLink()
    {
        try { return AppServices.Provider.GetService<IMapiahLinkService>(); }
        catch { return null; }
    }

    private static IMapiahService? TryMapiah()
    {
        try { return AppServices.Provider.GetService<IMapiahService>(); }
        catch { return null; }
    }

    private static IWorkspaceSession? TrySession()
    {
        try { return AppServices.Provider.GetService<IWorkspaceSession>(); }
        catch { return null; }
    }

    private static INotificationService? TryNotifications()
    {
        try { return AppServices.Provider.GetService<INotificationService>(); }
        catch { return null; }
    }

    // ---- Service helpers ----

    private static IDocumentService? TryDocuments()
    {
        try { return AppServices.Provider.GetService<IDocumentService>(); }
        catch { return null; } // design-time / no container
    }

    private static IShellOpener? TryShellOpener()
    {
        try { return AppServices.Provider.GetService<IShellOpener>(); }
        catch { return null; } // design-time / no container
    }
}
