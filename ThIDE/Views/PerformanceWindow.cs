// Help ▸ Performance (and the status bar's "Slow" chip): what kept the interface busy over the last
// minutes — stalls with the features that ran during them, the costliest features on and off the UI
// thread, typing latency and the open project's size. Read-only and copyable for a bug report; it
// holds numbers and feature names only.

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
        Content = new DockPanel { Margin = new Thickness(12), Children = { buttons, _text } };

        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Opened += (_, _) => Populate();
    }

    private void Populate()
    {
        Therion.Semantics.WorkspaceSemanticModel? ws = null;
        try { ws = AppServices.Provider.GetService<IDocumentService>()?.Workspace; } catch { /* design-time */ }
        _text.Text = PerfReport.Build(PerfReport.SizeOf(ws));
    }
}
