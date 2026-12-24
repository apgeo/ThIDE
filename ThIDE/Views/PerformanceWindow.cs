// Help ▸ Performance (and the status bar's "Slow" chip): what kept the interface busy over the last
// minutes — stalls with the features that ran during them, the costliest features on and off the UI
// thread, typing latency and the open project's size. Read-only and copyable for a bug report; it
// holds numbers and feature names only.

using System;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Microsoft.Extensions.DependencyInjection;
using ThIDE.Resources;
using ThIDE.Services;
using ThIDE.Services.Performance;

namespace ThIDE.Views;

public sealed class PerformanceWindow : Window
{
    private readonly TextBox _text;
    private readonly ComboBox _projectProfile = new() { MinWidth = 220 };
    private readonly ComboBox _defaultProfile = new() { MinWidth = 220 };
    private readonly CheckBox _dontSuggest = new();
    private readonly TextBlock _replacesNote = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = 0.8, MaxWidth = 480 };
    private bool _populating;
    // The project the pickers show: a choice applies to it only while it is still the open one.
    private string? _shownRoot;

    private static readonly string[] ProjectChoices = { "", PerformanceProfile.Standard, PerformanceProfile.LargeProject, PerformanceProfile.LowResources };
    private static readonly string[] DefaultChoices = { PerformanceProfile.Standard, PerformanceProfile.LargeProject, PerformanceProfile.LowResources, PerformanceProfile.Auto };

    public PerformanceWindow()
    {
        Title = Tr.Get("Perf_Title");
        Width = 760;
        Height = 560;
        CanResize = true;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        _text = new TextBox
        {
            IsReadOnly = true,
            AcceptsReturn = true,
            TextWrapping = TextWrapping.NoWrap,
            FontFamily = new FontFamily("Consolas, Menlo, DejaVu Sans Mono, monospace"),
            FontSize = 12,
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_text, ScrollBarVisibility.Auto);
        ScrollViewer.SetVerticalScrollBarVisibility(_text, ScrollBarVisibility.Auto);

        var refresh = new Button { Content = Tr.Get("Perf_Refresh"), MinWidth = 100 };
        refresh.Click += (_, _) => Populate();
        var copy = new Button { Content = Tr.Get("Common_CopyToClipboard"), MinWidth = 150 };
        copy.Click += async (_, _) => { if (Clipboard is { } cb) await cb.SetTextAsync(_text.Text ?? string.Empty); };
        var close = new Button { Content = Tr.Get("Common_Close"), IsCancel = true, MinWidth = 80 };
        close.Click += (_, _) => Close();
        AutomationProperties.SetAutomationId(this, "Performance.Window");
        AutomationProperties.SetAutomationId(_text, "Performance.Report");
        AutomationProperties.SetName(_text, Tr.Get("Perf_Title"));
        AutomationProperties.SetAutomationId(refresh, "Performance.Refresh");
        AutomationProperties.SetAutomationId(copy, "Performance.Copy");
        AutomationProperties.SetAutomationId(close, "Performance.Close");

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Spacing = 8,
            Margin = new Thickness(0, 10, 0, 0),
            Children = { refresh, copy, close },
        };
        DockPanel.SetDock(buttons, Avalonia.Controls.Dock.Bottom);

        // The profile for this project (or the default one), and the default for every other project.
        AutomationProperties.SetAutomationId(_projectProfile, "Performance.ProjectProfile");
        AutomationProperties.SetName(_projectProfile, Tr.Get("Perf_ProfileForProject"));
        AutomationProperties.SetAutomationId(_defaultProfile, "Performance.DefaultProfile");
        AutomationProperties.SetName(_defaultProfile, Tr.Get("Perf_DefaultForAll"));
        AutomationProperties.SetAutomationId(_dontSuggest, "Performance.DontSuggest");
        AutomationProperties.SetAutomationId(_replacesNote, "Performance.ReplacesOwnChanges");
        _dontSuggest.Content = Tr.Get("Perf_DontSuggest");
        _replacesNote.Text = Tr.Get("Perf_ReplacesOwnChanges");
        _projectProfile.SelectionChanged += (_, _) => OnProjectProfileChosen();
        _defaultProfile.SelectionChanged += (_, _) => OnDefaultProfileChosen();
        _dontSuggest.IsCheckedChanged += (_, _) => OnDontSuggestChanged();
        var pickers = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,Auto"),
            Margin = new Thickness(0, 0, 0, 10),
        };
        void Row(int r, string label, Control picker)
        {
            var t = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 2, 10, 2) };
            Grid.SetRow(t, r); Grid.SetRow(picker, r); Grid.SetColumn(picker, 1);
            picker.HorizontalAlignment = HorizontalAlignment.Left;
            picker.Margin = new Thickness(0, 2);
            pickers.Children.Add(t); pickers.Children.Add(picker);
        }
        Row(0, Tr.Get("Perf_ProfileForProject"), _projectProfile);
        void Under(int r, Control c)
        {
            Grid.SetRow(c, r); Grid.SetColumn(c, 1);
            c.HorizontalAlignment = HorizontalAlignment.Left;
            c.Margin = new Thickness(0, 0, 0, 4);
            pickers.Children.Add(c);
        }
        Under(1, _replacesNote);
        Under(2, _dontSuggest);
        Row(3, Tr.Get("Perf_DefaultForAll"), _defaultProfile);
        DockPanel.SetDock(pickers, Avalonia.Controls.Dock.Top);

        Content = new DockPanel { Margin = new Thickness(12), Children = { buttons, pickers, _text } };

        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        // The window stays open while the user works: it follows the open project and its profile.
        Opened += (_, _) =>
        {
            if (Settings() is { } settings) settings.Changed += OnOutsideChange;
            if (Session() is { } session) session.RootChanged += OnOutsideChange;
            Populate();
        };
        Closed += (_, _) =>
        {
            if (Settings() is { } settings) settings.Changed -= OnOutsideChange;
            if (Session() is { } session) session.RootChanged -= OnOutsideChange;
        };
    }

    private void OnOutsideChange(object? sender, EventArgs e) => Avalonia.Threading.Dispatcher.UIThread.Post(Populate);

    private static IWorkspaceSession? Session()
    {
        try { return AppServices.Provider.GetService<IWorkspaceSession>(); } catch { return null; }
    }

    private static IAppSettingsService? Settings()
    {
        try { return AppServices.Provider.GetService<IAppSettingsService>(); } catch { return null; }
    }

    private static string? Root() => Session()?.RootPath;

    private void Populate()
    {
        Therion.Semantics.WorkspaceSemanticModel? ws = null;
        try { ws = AppServices.Provider.GetService<IDocumentService>()?.Workspace; } catch { /* design-time */ }
        var settings = Settings();
        var root = Root();
        _shownRoot = root;
        _populating = true;
        try
        {
            if (settings is not null)
            {
                var user = settings.User;
                var own = ProjectRoots.ChoiceFor(user, root);
                PerformanceAdvisor? advisor = null;
                try { advisor = AppServices.Provider.GetService<PerformanceAdvisor>(); } catch { /* design-time */ }
                var resolvedDefault = PerformanceProfiles.ActiveProfile(user, null, PerformanceProfiles.IsLarge(advisor?.Size));
                _projectProfile.ItemsSource = ProjectChoices.Select(p => p.Length == 0
                    ? string.Format(Tr.Culture, Tr.Get("Perf_ProfileDefault"), PerformanceAdvice.ProfileName(resolvedDefault))
                    : PerformanceAdvice.ProfileName(p)).ToList();
                _projectProfile.SelectedIndex = Math.Max(0, Array.IndexOf(ProjectChoices, own?.Profile ?? ""));
                _projectProfile.IsEnabled = root is not null;
                // Choosing a profile for the project replaces its own changes: say so while it has some.
                _replacesNote.IsVisible = own?.Overrides.Count > 0;
                _dontSuggest.IsEnabled = root is not null;
                _dontSuggest.IsChecked = root is not null && ProjectRoots.IsMuted(user, root);
                _defaultProfile.ItemsSource = DefaultChoices.Select(PerformanceAdvice.ProfileName).ToList();
                _defaultProfile.SelectedIndex = Math.Max(0, Array.IndexOf(DefaultChoices, user.DefaultPerformanceProfile));
            }
        }
        finally { _populating = false; }

        var profile = settings is null ? string.Empty
            : PerfReport.ProfileSection(settings.ActiveProfile,
                ProjectRoots.ChoiceFor(settings.User, root)?.Overrides,
                settings.Current);
        _text.Text = profile + PerfReport.Build(PerfReport.SizeOf(ws));
    }

    private void OnProjectProfileChosen()
    {
        if (_populating || Settings() is not { } settings || _projectProfile.SelectedIndex < 0) return;
        var chosen = ProjectChoices[_projectProfile.SelectedIndex];
        // Another project opened since the window showed this one: show that one instead.
        if (_shownRoot is null || !ProjectRoots.Same(settings.ActiveProjectRoot, _shownRoot)) { Populate(); return; }
        settings.SetProjectProfile(chosen.Length == 0 ? null : chosen);
        Populate();
    }

    private void OnDontSuggestChanged()
    {
        if (_populating || Settings() is not { } settings || _shownRoot is not { } root) return;
        bool muted = _dontSuggest.IsChecked == true;
        settings.Update(s => ProjectRoots.WithMuted(s, root, muted));
    }

    private void OnDefaultProfileChosen()
    {
        if (_populating || Settings() is not { } settings || _defaultProfile.SelectedIndex < 0) return;
        var chosen = DefaultChoices[_defaultProfile.SelectedIndex];
        settings.Update(s => s with { DefaultPerformanceProfile = chosen });
        Populate();
    }
}
