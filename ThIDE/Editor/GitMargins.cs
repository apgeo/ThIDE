// The editor's git gutter: a coloured bar beside each line added or changed since the last commit and
// a mark where lines were deleted (click one to see the old text and put it back), and blame (who
// last changed each group of lines, in which commit and when; click to see that commit in History).
// The changes and the blame are computed by GitLineService; these margins only draw them. From the
// keyboard the same is reached through the editor (F7 / Shift+F7 go to the next or previous change and
// show it with Revert this change focused; the context menu has Show change, Revert this change and
// Show commit of this line for the caret line).

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Therion.Vcs;
using ThIDE.Resources;

namespace ThIDE.Editor;

/// <summary>Bars for added and changed lines and a mark for deleted ones, against the last commit.</summary>
internal sealed class GitChangeMargin : AbstractMargin
{
    private const double MarginWidth = 6;
    internal static readonly IBrush AddedBrush = new ImmutableSolidColorBrush(Color.FromRgb(0x2E, 0xA0, 0x43));
    internal static readonly IBrush ModifiedBrush = new ImmutableSolidColorBrush(Color.FromRgb(0x1F, 0x6F, 0xEB));
    internal static readonly IBrush DeletedBrush = new ImmutableSolidColorBrush(Color.FromRgb(0xE5, 0x39, 0x35));

    private readonly Func<string> _text;
    private readonly Action<LineEdit> _apply;
    private IReadOnlyList<LineChange> _changes = [];

    /// <param name="text">The editor's current text.</param>
    /// <param name="apply">Applies an edit to the editor's document as one undo step.</param>
    public GitChangeMargin(Func<string> text, Action<LineEdit> apply)
    {
        _text = text;
        _apply = apply;
        Cursor = new Cursor(StandardCursorType.Hand);
        AutomationProperties.SetAutomationId(this, "Editor.GitChanges");
        AutomationProperties.SetName(this, Tr.Get("Git_Gutter_Name"));
    }

    public IReadOnlyList<LineChange> Changes
    {
        get => _changes;
        set
        {
            _changes = value ?? [];
            InvalidateVisual();
        }
    }

    protected override Size MeasureOverride(Size availableSize) => new(MarginWidth, 0);

    protected override void OnTextViewChanged(TextView? oldTextView, TextView? newTextView)
    {
        if (oldTextView is not null) oldTextView.VisualLinesChanged -= OnVisualLinesChanged;
        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView is not null) newTextView.VisualLinesChanged += OnVisualLinesChanged;
        InvalidateVisual();
    }

    private void OnVisualLinesChanged(object? sender, EventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        var tv = TextView;
        if (tv is null || !tv.VisualLinesValid || _changes.Count == 0 || tv.Document is null) return;
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));   // the whole strip takes clicks
        var lineCount = tv.Document.LineCount;
        foreach (var vl in tv.VisualLines)
        {
            var line = vl.FirstDocumentLine.LineNumber - 1;
            var top = vl.VisualTop - tv.VerticalOffset;
            foreach (var c in _changes)
            {
                if (!c.Covers(line, lineCount)) continue;
                if (c.Kind == LineChangeKind.Deleted)
                {
                    // A small wedge on the boundary where the lines were (below the last line at the end).
                    var y = c.Line >= lineCount ? top + vl.Height : top;
                    var wedge = new StreamGeometry();
                    using (var g = wedge.Open())
                    {
                        g.BeginFigure(new Point(0, y - 4), true);
                        g.LineTo(new Point(MarginWidth, y));
                        g.LineTo(new Point(0, y + 4));
                        g.EndFigure(true);
                    }
                    context.DrawGeometry(DeletedBrush, null, wedge);
                }
                else
                {
                    context.FillRectangle(c.Kind == LineChangeKind.Added ? AddedBrush : ModifiedBrush,
                        new Rect(1, top, MarginWidth - 2, vl.Height));
                }
            }
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || TextView is not { VisualLinesValid: true, Document: { } doc } tv) return;
        var y = e.GetPosition(this).Y + tv.VerticalOffset;
        var vl = tv.GetVisualLineFromVisualTop(y);
        if (vl is null) return;
        var line = vl.FirstDocumentLine.LineNumber - 1;
        var change = _changes.FirstOrDefault(c => c.Covers(line, doc.LineCount));
        if (change is null) return;
        e.Handled = true;
        Peek(change);
    }

    /// <summary>Shows the change's old text, with "Revert this change". From the keyboard it opens beside
    /// the change's line (not at the pointer) and Revert this change takes the focus (Escape closes it).</summary>
    internal void Peek(LineChange change, bool fromKeyboard = false)
    {
        var flyout = new Flyout { Placement = PlacementMode.RightEdgeAlignedTop, ShowMode = FlyoutShowMode.Standard };
        var title = new TextBlock
        {
            Text = Tr.Get(change.Kind switch
            {
                LineChangeKind.Added => "Git_Gutter_Added",
                LineChangeKind.Deleted => "Git_Gutter_Deleted",
                _ => "Git_Gutter_Modified",
            }),
            FontWeight = FontWeight.SemiBold,
            Margin = new Thickness(0, 0, 0, 4),
        };
        var panel = new StackPanel { Spacing = 4, MaxWidth = 720 };
        AutomationProperties.SetAutomationId(panel, "Editor.GitPeek");
        AutomationProperties.SetName(panel, title.Text);
        panel.Children.Add(title);
        if (change.OldLines.Count > 0)
        {
            var old = new SelectableTextBlock
            {
                Text = string.Join("\n", change.OldLines.Take(200)) + (change.OldLines.Count > 200 ? "\n…" : ""),
                FontFamily = new FontFamily("Cascadia Mono,Consolas,Menlo,monospace"),
                FontSize = 12,
            };
            AutomationProperties.SetAutomationId(old, "Editor.GitPeek.OldText");
            AutomationProperties.SetName(old, Tr.Get("Git_Gutter_OldText"));
            panel.Children.Add(new Border
            {
                Background = new ImmutableSolidColorBrush(Color.FromArgb(0x2E, 0xE5, 0x39, 0x35)),
                Padding = new Thickness(6, 4),
                Child = new ScrollViewer { MaxHeight = 300, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Content = old },
            });
        }
        var revert = new Button { Content = Tr.Get("Git_Gutter_Revert"), Padding = new Thickness(8, 2) };
        ToolTip.SetTip(revert, Tr.Get("Git_Gutter_RevertTip"));
        AutomationProperties.SetAutomationId(revert, "Editor.GitPeek.Revert");
        AutomationProperties.SetName(revert, Tr.Get("Git_Gutter_Revert"));
        AutomationProperties.SetHelpText(revert, Tr.Get("Git_Gutter_RevertTip"));
        revert.Click += (_, _) =>
        {
            flyout.Hide();
            _apply(LineChanges.RevertEdit(_text(), change));
        };
        var close = new Button { Content = Tr.Get("Common_Close"), Padding = new Thickness(8, 2) };
        AutomationProperties.SetAutomationId(close, "Editor.GitPeek.Close");
        AutomationProperties.SetName(close, Tr.Get("Common_Close"));
        close.Click += (_, _) => flyout.Hide();
        panel.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { revert, close } });
        flyout.Content = panel;
        if (!fromKeyboard)
        {
            flyout.ShowAt(this, showAtPointer: true);
            return;
        }
        // Beside the change's line, and Revert this change focused, so Enter reverts and Escape closes.
        if (TextView is { VisualLinesValid: true, Document: { } doc } tv
            && tv.GetVisualLine(LineChanges.MarkerLine(change, doc.LineCount) + 1) is { } vl)
            flyout.VerticalOffset = Math.Max(0, vl.VisualTop - tv.VerticalOffset);
        flyout.Opened += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(() => revert.Focus(NavigationMethod.Tab));
        flyout.ShowAt(this);
    }
}

/// <summary>Blame beside the text: the commit, author and date of each group of lines.</summary>
internal sealed class BlameMargin : AbstractMargin
{
    private const double MarginWidth = 230;
    private static readonly IBrush Separator = new ImmutableSolidColorBrush(Color.FromArgb(0x40, 0x80, 0x80, 0x80));
    private static readonly IBrush Muted = new ImmutableSolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80));
    private readonly Action<BlameCommit> _open;
    private IReadOnlyList<BlameCommit?>? _lines;

    /// <param name="open">Shows a commit (in History).</param>
    public BlameMargin(Action<BlameCommit> open)
    {
        _open = open;
        IsVisible = false;
        AutomationProperties.SetAutomationId(this, "Editor.Blame");
        AutomationProperties.SetName(this, Tr.Get("Git_Blame_Name"));
    }

    public IReadOnlyList<BlameCommit?>? Lines
    {
        get => _lines;
        set
        {
            _lines = value;
            IsVisible = value is not null;
            InvalidateVisual();
        }
    }

    protected override Size MeasureOverride(Size availableSize) => new(_lines is null ? 0 : MarginWidth, 0);

    protected override void OnTextViewChanged(TextView? oldTextView, TextView? newTextView)
    {
        if (oldTextView is not null) oldTextView.VisualLinesChanged -= OnVisualLinesChanged;
        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView is not null) newTextView.VisualLinesChanged += OnVisualLinesChanged;
        InvalidateVisual();
    }

    private void OnVisualLinesChanged(object? sender, EventArgs e) => InvalidateVisual();

    private BlameCommit? At(int line) => _lines is { } l && line >= 0 && line < l.Count ? l[line] : null;

    private static bool Same(BlameCommit? a, BlameCommit? b) => a is null ? b is null : b is not null && a.Oid == b.Oid;

    internal static string Label(BlameCommit? c) => c is null || c.IsUncommitted
        ? Tr.Get("Git_Blame_NotCommitted")
        : c.ShortOid + "  " + c.When.LocalDateTime.ToString("d", CultureInfo.CurrentCulture) + "  " + c.Author;

    /// <summary>A commit in words, for a screen reader: its message, author and date.</summary>
    internal static string Describe(BlameCommit c) => c.IsUncommitted
        ? Tr.Get("Git_Blame_NotCommittedTip")
        : string.Format(CultureInfo.CurrentCulture, Tr.Get("Git_Blame_DescribeFmt"), c.ShortOid, c.Summary, c.Author,
            c.When.LocalDateTime.ToString("g", CultureInfo.CurrentCulture));

    public override void Render(DrawingContext context)
    {
        var tv = TextView;
        if (tv is null || !tv.VisualLinesValid || _lines is null) return;
        context.FillRectangle(Brushes.Transparent, new Rect(Bounds.Size));
        var typeface = new Typeface(tv.GetValue(TextBlock.FontFamilyProperty));
        var size = Math.Max(8, tv.GetValue(TextBlock.FontSizeProperty) * 0.85);
        var foreground = tv.GetValue(TextBlock.ForegroundProperty) ?? Brushes.Gray;
        bool first = true;
        foreach (var vl in tv.VisualLines)
        {
            var line = vl.FirstDocumentLine.LineNumber - 1;
            var top = vl.VisualTop - tv.VerticalOffset;
            var commit = At(line);
            var starts = line == 0 || !Same(At(line - 1), commit);
            if (starts && line > 0) context.FillRectangle(Separator, new Rect(0, top, Bounds.Width, 1));
            if (!starts && !first) continue;
            first = false;
            var text = new FormattedText(Label(commit), CultureInfo.CurrentCulture, FlowDirection.LeftToRight, typeface, size,
                commit is null || commit.IsUncommitted ? Muted : foreground)
            {
                MaxTextWidth = Math.Max(1, Bounds.Width - 10),
                MaxLineCount = 1,
                Trimming = TextTrimming.CharacterEllipsis,
            };
            context.DrawText(text, new Point(4, top + Math.Max(0, (vl.TextLines[0].Height - text.Height) / 2)));
        }
    }

    private BlameCommit? CommitAt(PointerEventArgs e)
    {
        if (TextView is not { VisualLinesValid: true } tv) return null;
        var vl = tv.GetVisualLineFromVisualTop(e.GetPosition(this).Y + tv.VerticalOffset);
        return vl is null ? null : At(vl.FirstDocumentLine.LineNumber - 1);
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var c = CommitAt(e);
        Cursor = c is { IsUncommitted: false } ? new Cursor(StandardCursorType.Hand) : Cursor.Default;
        var tip = c is null || c.IsUncommitted ? Tr.Get("Git_Blame_NotCommittedTip")
            : c.Summary + "\n" + c.Oid + "\n" + c.Author + (c.AuthorEmail.Length > 0 ? " <" + c.AuthorEmail + ">" : "")
              + "  ·  " + c.When.LocalDateTime.ToString("g", CultureInfo.CurrentCulture) + "\n" + Tr.Get("Git_Blame_ClickTip");
        if (!Equals(ToolTip.GetTip(this), tip)) ToolTip.SetTip(this, tip);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        if (CommitAt(e) is { IsUncommitted: false } c)
        {
            e.Handled = true;
            _open(c);
        }
    }
}
