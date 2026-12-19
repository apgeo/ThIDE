using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using ThIDE.Services;
using ThIDE.ViewModels;
using ThIDE.ViewModels.Docking;

namespace ThIDE.Views.Docking;

public partial class ProjectToolView : UserControl
{
    // The gates of the panels the user can see right now: the selected tab's, while the tool is shown.
    private readonly List<RefreshGate> _shownGates = new();
    private bool _toolShown;

    public ProjectToolView()
    {
        InitializeComponent();
        // Each tab's data rebuilds only while that tab is on screen (else when it is next selected).
        PanelShownTracker.Track(this, shown => { _toolShown = shown; UpdateShownTabs(); });
        if (this.FindControl<TabControl>("Tabs") is { } tabs)
            tabs.SelectionChanged += (_, e) => { if (ReferenceEquals(e.Source, tabs)) UpdateShownTabs(); };
        DataContextChanged += (_, _) => UpdateShownTabs();
    }

    private void UpdateShownTabs()
    {
        var wanted = new List<RefreshGate>();
        if (_toolShown && DataContext is ProjectToolViewModel vm &&
            this.FindControl<TabControl>("Tabs")?.SelectedItem is TabItem tab &&
            AutomationProperties.GetAutomationId(tab) is { } id)
        {
            RefreshGate? gate = id switch
            {
                "Project.Tab.Dashboard" => vm.Dashboard?.Gate,
                "Project.Tab.Surveys" => vm.Surveys?.Gate,
                "Project.Tab.Statistics" or "Project.Tab.Charts" or "Project.Tab.Team"
                    or "Project.Tab.Entrances" or "Project.Tab.Quality" => vm.Analytics?.Gate,
                "Project.Tab.Leads" => vm.Leads?.Gate,
                "Project.Tab.Todos" => vm.Todos?.Gate,
                "Project.Tab.Media" => vm.MediaManager?.Gate,
                _ => null,
            };
            if (gate is not null) wanted.Add(gate);
        }
        foreach (var g in _shownGates.ToArray())
            if (!wanted.Contains(g)) { _shownGates.Remove(g); g.SetShown(false); }
        foreach (var g in wanted)
            if (!_shownGates.Contains(g)) { _shownGates.Add(g); g.SetShown(true); }
    }

    // Double-click a lead row to jump to its source (replaces the old "Go to source" button).
    private void OnLeadsRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is ProjectToolViewModel vm &&
            (e.Source as Visual)?.FindAncestorOfType<DataGridRow>()?.DataContext is LeadRow row)
            vm.Leads.OpenCommand.Execute(row);
    }

    // Double-click a TODO row to jump to its source (replaces the old "Go to source" button).
    private void OnTodosRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is ProjectToolViewModel vm &&
            (e.Source as Visual)?.FindAncestorOfType<DataGridRow>()?.DataContext is TodoRow row)
            vm.Todos.OpenCommand.Execute(row);
    }

    // Double-click an entrance / fixed-point row to jump to its declaration.
    private void OnEntrancesRowDoubleTapped(object? sender, TappedEventArgs e)
    {
        if (DataContext is ProjectToolViewModel vm &&
            (e.Source as Visual)?.FindAncestorOfType<DataGridRow>()?.DataContext is FixedRow row)
            vm.Analytics.OpenFixedPointCommand.Execute(row);
    }

    // Pick a directory for the audit's orphan scan to ignore. The picker hangs off the TopLevel, so
    // it lives here rather than in the view-model.
    private async void OnAddAuditExclusion(object? sender, Avalonia.Interactivity.RoutedEventArgs e)
    {
        if (DataContext is not ProjectToolViewModel vm) return;
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = ThIDE.Resources.Tr.Get("Proj_Audit_AddExclusion"),
            AllowMultiple = false,
        });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
            vm.Audit.AddExclusion(path);
    }
}
