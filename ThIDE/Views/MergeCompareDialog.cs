// A read-only, three-pane view of a file in conflict: my version, the common ancestor and their
// version, side by side and scrolling together. Lines that differ from the ancestor are highlighted
// (in the ancestor, the lines either side changed). Not an editor: the conflict is resolved in the
// file itself, or with Keep mine / Take theirs.

using System.Collections.Generic;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using ThIDE.Resources;
using ThIDE.ViewModels;

namespace ThIDE.Views;

public sealed class MergeCompareDialog : Window
{
    private static readonly IBrush Mine = new ImmutableSolidColorBrush(Color.FromArgb(0x33, 0x1A, 0x7F, 0x37));
    private static readonly IBrush Theirs = new ImmutableSolidColorBrush(Color.FromArgb(0x33, 0x1F, 0x6F, 0xEB));
    private static readonly IBrush Ancestor = new ImmutableSolidColorBrush(Color.FromArgb(0x33, 0xE6, 0x51, 0x00));

    public MergeCompareDialog(MergeCompareRequest request)
    {
        Title = request.Title;
        Width = 1200;
        Height = 650;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var mine = Therion.Vcs.LineDiff.Lines(request.Mine ?? "");
        var ancestor = Therion.Vcs.LineDiff.Lines(request.Ancestor ?? "");
        var theirs = Therion.Vcs.LineDiff.Lines(request.Theirs ?? "");
        var (ancestorVsMine, mineChanged) = Therion.Vcs.LineDiff.Changed(ancestor, mine);
        var (ancestorVsTheirs, theirsChanged) = Therion.Vcs.LineDiff.Changed(ancestor, theirs);
        var ancestorChanged = new HashSet<int>(ancestorVsMine);
        ancestorChanged.UnionWith(ancestorVsTheirs);

        // Headers above one scroll for the three panes, so line N of each stays side by side.
        var headers = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
        var bodies = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
        AddColumn(headers, bodies, 0, request.MineLabel, request.Mine is null ? null : mine, mineChanged, Mine, "MergeCompare.Mine");
        AddColumn(headers, bodies, 1, request.AncestorLabel, request.Ancestor is null ? null : ancestor, ancestorChanged, Ancestor, "MergeCompare.Ancestor");
        AddColumn(headers, bodies, 2, request.TheirsLabel, request.Theirs is null ? null : theirs, theirsChanged, Theirs, "MergeCompare.Theirs");
        var scroll = new ScrollViewer { Content = bodies, HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled };

        var close = new Button { Content = Tr.Get("Common_Close"), IsCancel = true, MinWidth = 80, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 8, 0, 0) };
        close.Click += (_, _) => Close();
        AutomationProperties.SetAutomationId(this, "MergeCompare.Window");
        AutomationProperties.SetAutomationId(close, "MergeCompare.Close");

        DockPanel.SetDock(close, Avalonia.Controls.Dock.Bottom);
        DockPanel.SetDock(headers, Avalonia.Controls.Dock.Top);
        Content = new DockPanel { Margin = new(10), Children = { close, headers, scroll } };
    }

    private static void AddColumn(Grid headers, Grid bodies, int column, string label, string[]? lines, HashSet<int> changed, IBrush brush, string automationId)
    {
        var header = new TextBlock { Text = label, FontWeight = FontWeight.Bold, Margin = new(4, 0, 4, 4) };
        Grid.SetColumn(header, column);
        headers.Children.Add(header);

        var panel = new StackPanel { Margin = new(2), ClipToBounds = true };
        AutomationProperties.SetAutomationId(panel, automationId);
        if (lines is null)
        {
            panel.Children.Add(new TextBlock { Text = Tr.Get("Git_Merge_NoVersion"), FontStyle = FontStyle.Italic, Foreground = Brushes.Gray, Margin = new(4, 0) });
        }
        else
        {
            for (int i = 0; i < lines.Length; i++)
                panel.Children.Add(new TextBlock
                {
                    Text = lines[i].Length == 0 ? " " : lines[i],
                    FontFamily = new FontFamily("Consolas,Menlo,monospace"),
                    FontSize = 12,
                    Background = changed.Contains(i) ? brush : null,
                    TextWrapping = TextWrapping.NoWrap,
                });
        }
        var border = new Border { BorderBrush = Brushes.Gray, BorderThickness = new(column == 0 ? 0 : 1, 0, 0, 0), Child = panel };
        Grid.SetColumn(border, column);
        bodies.Children.Add(border);
    }
}
