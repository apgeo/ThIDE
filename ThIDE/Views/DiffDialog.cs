// a read-only side-by-side comparison (on-disk vs in-editor after an external change, or the last
// commit vs now) with the lines that differ highlighted on each side. Not a 3-way merge — a quick
// visual diff.

using System;
using System.Collections.Generic;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace ThIDE.Views;

public sealed class DiffDialog : Window
{
    public DiffDialog(string title, string leftLabel, string leftText, string rightLabel, string rightText)
    {
        Title = title;
        Width = 900;
        Height = 600;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*"), RowDefinitions = new RowDefinitions("Auto,*") };

        var l = Header(leftLabel); Grid.SetRow(l, 0); Grid.SetColumn(l, 0); grid.Children.Add(l);
        var r = Header(rightLabel); Grid.SetRow(r, 0); Grid.SetColumn(r, 1); grid.Children.Add(r);

        var leftLines = Therion.Vcs.LineDiff.Lines(leftText);
        var rightLines = Therion.Vcs.LineDiff.Lines(rightText);
        var (leftChanged, rightChanged) = Therion.Vcs.LineDiff.Changed(leftLines, rightLines);
        var left = Pane(leftLines, leftChanged); Grid.SetRow(left, 1); Grid.SetColumn(left, 0); grid.Children.Add(left);
        var right = Pane(rightLines, rightChanged); Grid.SetRow(right, 1); Grid.SetColumn(right, 1); grid.Children.Add(right);

        var close = new Button { Content = ThIDE.Resources.Tr.Get("Common_Close"), IsCancel = true, MinWidth = 80, HorizontalAlignment = HorizontalAlignment.Right, Margin = new(0, 8, 0, 0) };
        close.Click += (_, _) => Close();
        AutomationProperties.SetAutomationId(this, "Diff.Window");
        AutomationProperties.SetAutomationId(left, "Diff.Left");
        AutomationProperties.SetAutomationId(right, "Diff.Right");
        AutomationProperties.SetAutomationId(close, "Diff.Close");

        Content = new DockPanel { Margin = new(10), Children = { Bottom(close), grid } };
        DockPanel.SetDock(grid, Avalonia.Controls.Dock.Top);
    }

    private static Control Bottom(Control c) { DockPanel.SetDock(c, Avalonia.Controls.Dock.Bottom); return c; }

    private static TextBlock Header(string text) =>
        new() { Text = text, FontWeight = FontWeight.Bold, Margin = new(4, 0, 4, 4) };

    private static Control Pane(string[] lines, HashSet<int> changed)
    {
        var panel = new StackPanel();
        for (int i = 0; i < lines.Length; i++)
        {
            panel.Children.Add(new TextBlock
            {
                Text = lines[i].Length == 0 ? " " : lines[i],
                FontFamily = new FontFamily("Consolas,Menlo,monospace"),
                FontSize = 12,
                Background = changed.Contains(i) ? new SolidColorBrush(Color.FromArgb(0x33, 0xE6, 0x51, 0x00)) : null,
                TextWrapping = TextWrapping.NoWrap,
            });
        }
        return new ScrollViewer { Content = panel, Margin = new(2), HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto };
    }
}
