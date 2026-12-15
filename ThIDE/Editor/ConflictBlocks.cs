// Merge conflict blocks in the editor: the marker lines and the two (or three) versions between them
// are tinted, and above each block's lines, on its <<<<<<< line, sit Keep Mine, Take Theirs, Keep
// Both, Combine Additions (survey files) and Compare. The first three replace the block in the document
// (one undo step); Combine Additions asks the shell, which reads the three versions from git and
// answers with the block's replacement when both sides only added lines; Compare asks the shell for the
// three-pane view of the whole file. Where the markers are, and what each choice
// leaves, is Therion.Core's ConflictMarkerScanner; this file only finds the marker lines in the
// editor's document and draws.

using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Therion.Core;
using ThIDE.Resources;

namespace ThIDE.Editor;

/// <summary>The conflict blocks of one document, found again whenever the document changed.</summary>
internal sealed class ConflictBlockTracker
{
    private TextDocument? _document;
    private ITextSourceVersion? _version;
    private ConflictScan _scan = ConflictScan.None;
    private int _markerSize = ConflictMarkerScanner.MarkerSize;

    /// <summary>How many characters the file's conflict markers have (its <c>conflict-marker-size</c>
    /// attribute; git's default otherwise). Changing it finds the blocks again.</summary>
    public int MarkerSize
    {
        get => _markerSize;
        set
        {
            var size = value > 0 ? value : ConflictMarkerScanner.MarkerSize;
            if (size == _markerSize) return;
            _markerSize = size;
            _version = null;
        }
    }

    /// <summary>The blocks of <paramref name="document"/> as it is now.</summary>
    public ConflictScan Scan(TextDocument? document)
    {
        if (document is null) return ConflictScan.None;
        if (ReferenceEquals(document, _document) && _version is not null && document.Version is { } v
            && v.BelongsToSameDocumentAs(_version) && v.CompareAge(_version) == 0)
            return _scan;
        _document = document;
        _version = document.Version;
        _scan = ConflictMarkerScanner.Pair(MarkerLines(document, _markerSize));
        return _scan;
    }

    /// <summary>The marker lines, found line by line without copying the whole text.</summary>
    private static IEnumerable<ConflictMarkerLine> MarkerLines(TextDocument document, int markerSize)
    {
        foreach (var line in document.Lines)
        {
            if (line.Length < markerSize) continue;
            if (document.GetCharAt(line.Offset) is not ('<' or '|' or '=' or '>')) continue;
            var text = document.GetText(line.Offset, line.Length);
            if (ConflictMarkerScanner.Classify(text, markerSize) is not { } kind) continue;
            yield return new ConflictMarkerLine(kind, line.LineNumber - 1, line.Offset, line.EndOffset,
                line.EndOffset + line.DelimiterLength, text[markerSize..].Trim());
        }
    }
}

/// <summary>Tints each conflict block: marker lines, my lines, the common ancestor's and theirs.</summary>
internal sealed class ConflictBlockRenderer(ConflictBlockTracker tracker) : IBackgroundRenderer
{
    private static readonly IBrush Marker = new ImmutableSolidColorBrush(Color.FromArgb(0x55, 0x80, 0x80, 0x80));
    private static readonly IBrush Mine = new ImmutableSolidColorBrush(Color.FromArgb(0x30, 0x1A, 0x7F, 0x37));
    private static readonly IBrush Ancestor = new ImmutableSolidColorBrush(Color.FromArgb(0x22, 0xE6, 0x51, 0x00));
    private static readonly IBrush Theirs = new ImmutableSolidColorBrush(Color.FromArgb(0x30, 0x1F, 0x6F, 0xEB));
    private static readonly IBrush Stray = new ImmutableSolidColorBrush(Color.FromArgb(0x55, 0xCF, 0x22, 0x2E));

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        var scan = tracker.Scan(textView.Document);
        if (!scan.HasMarkers || textView.VisualLines.Count == 0) return;
        foreach (var b in scan.Blocks)
        {
            Fill(textView, drawingContext, b.Start.Offset, b.Start.NextLineOffset, Marker);
            Fill(textView, drawingContext, b.Mine.Start, b.Mine.End, Mine);
            if (b.Base is { } m) Fill(textView, drawingContext, m.Offset, m.NextLineOffset, Marker);
            if (b.Ancestor is { } a) Fill(textView, drawingContext, a.Start, a.End, Ancestor);
            Fill(textView, drawingContext, b.Separator.Offset, b.Separator.NextLineOffset, Marker);
            Fill(textView, drawingContext, b.Theirs.Start, b.Theirs.End, Theirs);
            Fill(textView, drawingContext, b.End.Offset, b.End.NextLineOffset, Marker);
        }
        foreach (var s in scan.Stray) Fill(textView, drawingContext, s.Offset, s.NextLineOffset, Stray);
    }

    /// <summary>Whole lines from <paramref name="start"/> up to (not into) <paramref name="end"/>.</summary>
    private static void Fill(TextView view, DrawingContext dc, int start, int end, IBrush brush)
    {
        if (end <= start || view.Document is not { } doc) return;
        var first = doc.GetLineByOffset(Math.Min(start, doc.TextLength)).LineNumber;
        var last = doc.GetLineByOffset(Math.Min(Math.Max(start, end - 1), doc.TextLength)).LineNumber;
        foreach (var visual in view.VisualLines)
        {
            var n = visual.FirstDocumentLine.LineNumber;
            if (n < first || n > last) continue;
            var y = visual.VisualTop - view.ScrollOffset.Y;
            dc.FillRectangle(brush, new Rect(0, y, Math.Max(view.Bounds.Width, 1), visual.Height));
        }
    }
}

/// <summary>
/// An overlay on the editor with the actions of each visible conflict block, placed on its
/// <c>&lt;&lt;&lt;&lt;&lt;&lt;&lt;</c> line after the marker's own text. It has no background, so
/// clicks anywhere but on its buttons reach the text.
/// </summary>
internal sealed class ConflictActionsLayer : Canvas
{
    private readonly TextView _view;
    private readonly ConflictBlockTracker _tracker;
    private readonly Action<ConflictBlock, ConflictChoice> _resolve;
    private readonly Action _compare;
    private readonly Action<ConflictBlock>? _combine;
    private readonly Func<bool> _canCombine;

    public ConflictActionsLayer(TextView view, ConflictBlockTracker tracker, Action<ConflictBlock, ConflictChoice> resolve, Action compare,
        Action<ConflictBlock>? combine = null, Func<bool>? canCombine = null)
    {
        _view = view;
        _tracker = tracker;
        _resolve = resolve;
        _compare = compare;
        _combine = combine;
        _canCombine = canCombine ?? (() => combine is not null);
        ClipToBounds = true;
        view.VisualLinesChanged += (_, _) => Rebuild();
    }

    protected override void OnSizeChanged(SizeChangedEventArgs e)
    {
        base.OnSizeChanged(e);
        Rebuild();
    }

    private void Rebuild()
    {
        Children.Clear();
        var scan = _tracker.Scan(_view.Document);
        if (scan.Blocks.Count == 0 || _view.Document is not { } doc) return;
        foreach (var block in scan.Blocks)
        {
            var line = doc.GetLineByNumber(block.Start.Line + 1);
            if (_view.GetVisualLine(line.LineNumber) is not { } visual) continue;
            var inView = visual.GetVisualPosition(visual.VisualLength, VisualYPosition.LineTop) - _view.ScrollOffset;
            if (inView.Y < 0 || inView.Y > _view.Bounds.Height) continue;
            var pos = _view.TranslatePoint(new Point(inView.X + 24, inView.Y), this) ?? new Point(inView.X + 24, inView.Y);
            var bar = Bar(block, visual.Height);
            SetLeft(bar, pos.X);
            SetTop(bar, pos.Y);
            Children.Add(bar);
        }
    }

    private Control Bar(ConflictBlock block, double height)
    {
        var panel = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 2, Height = height };
        panel.Children.Add(Action(Tr.Get("Git_Conflict_KeepMine"), Tr.Get("Git_Conflict_KeepMineBlockTip"), "Editor.Conflict.KeepMine", () => _resolve(block, ConflictChoice.Mine)));
        panel.Children.Add(Action(Tr.Get("Git_Conflict_TakeTheirs"), Tr.Get("Git_Conflict_TakeTheirsBlockTip"), "Editor.Conflict.TakeTheirs", () => _resolve(block, ConflictChoice.Theirs)));
        panel.Children.Add(Action(Tr.Get("Git_Conflict_KeepBoth"), Tr.Get("Git_Conflict_KeepBothTip"), "Editor.Conflict.KeepBoth", () => _resolve(block, ConflictChoice.Both)));
        if (_combine is { } combine && _canCombine())
            panel.Children.Add(Action(Tr.Get("Git_Conflict_CombineBlock"), Tr.Get("Git_Conflict_CombineBlockTip"), "Editor.Conflict.Combine", () => combine(block)));
        panel.Children.Add(Action(Tr.Get("Git_Conflict_Compare"), Tr.Get("Git_Conflict_CompareTip"), "Editor.Conflict.Compare", _compare));
        return panel;
    }

    private static Button Action(string text, string tip, string automationId, Action onClick)
    {
        var button = new Button
        {
            Content = text,
            FontSize = 11,
            Padding = new Thickness(6, 0),
            MinHeight = 0,
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Center,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Foreground = new ImmutableSolidColorBrush(Color.FromRgb(0x1F, 0x6F, 0xEB)),
            Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand),
        };
        ToolTip.SetTip(button, tip);
        AutomationProperties.SetAutomationId(button, automationId);
        button.Click += (_, _) => onClick();
        return button;
    }
}

/// <summary>Combine both additions asked for one conflict block: the file, the editor's text and the block.</summary>
public sealed record ConflictCombineRequest(string FilePath, string Text, ConflictBlock Block);
