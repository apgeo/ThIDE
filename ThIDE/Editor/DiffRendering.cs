// Drawing a diff in AvaloniaEdit editors: the tint of removed, added and edited lines with the changed
// words marked inside them (colours in DiffPalette; added words underlined, removed words struck through),
// the gutter's +, − and ~, and the blank space that keeps two sides level. The space is a zero-length
// inline object at the end of a line (or the start of the first line), so it takes height without
// putting anything into the text: the right side stays the real, editable text. What to draw comes from
// Therion.Vcs's DiffModel; this file only draws it.

using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Therion.Vcs;

namespace ThIDE.Editor;

/// <summary>One side of a side-by-side diff: what it draws and where it leaves space.</summary>
internal sealed class DiffSide
{
    public DiffSide(bool isLeft) => IsLeft = isLeft;

    public bool IsLeft { get; }
    public DiffModel? Model { get; set; }
    /// <summary>The change shown as current (−1: none): its lines get a mark in the margin.</summary>
    public int CurrentBlock { get; set; } = -1;
    /// <summary>The colours of the theme the window shows.</summary>
    public DiffPalette Palette { get; set; } = DiffPalette.Light;

    public IReadOnlyDictionary<int, DiffLineDetail> Lines =>
        Model is null ? EmptyLines : IsLeft ? Model.LeftLines : Model.RightLines;

    public IReadOnlyList<DiffSpacer> Spacers => Model is null ? [] : IsLeft ? Model.LeftSpacers : Model.RightSpacers;

    private static readonly Dictionary<int, DiffLineDetail> EmptyLines = new();

    /// <summary>The space under (or, for the first line, above) each line, in lines; by 0-based line.</summary>
    public Dictionary<int, DiffSpacer> SpacerByLine()
    {
        var map = new Dictionary<int, DiffSpacer>();
        foreach (var s in Spacers)
        {
            var key = s.Above ? -1 - s.Line : s.Line;
            map[key] = s;
        }
        return map;
    }
}

/// <summary>
/// Puts the blank space of a side into the editor as zero-length inline objects. An object below a
/// line hangs from the bottom of the text (its baseline offset is minus the font's descent); one above
/// the first line stands on the top of the text (its baseline offset is its height plus the ascent).
/// Either way the line grows by exactly the space's height.
/// </summary>
internal sealed class DiffSpacerGenerator : VisualLineElementGenerator
{
    private readonly DiffSide _side;
    private Dictionary<int, DiffSpacer> _byLine = new();

    public DiffSpacerGenerator(DiffSide side) => _side = side;

    /// <summary>The height of one line, and the text's ascent (top to baseline) and descent.</summary>
    public double LineHeight { get; set; } = 16;
    public double Ascent { get; set; } = 12.8;
    public double Descent { get; set; } = 3.2;

    /// <summary>Call after the side's model changed (then redraw the view).</summary>
    public void Refresh() => _byLine = _side.SpacerByLine();

    public override int GetFirstInterestedOffset(int startOffset)
    {
        if (_byLine.Count == 0 || CurrentContext?.Document is not { } doc) return -1;
        var line = doc.GetLineByOffset(startOffset);
        var n = line.LineNumber - 1;
        if (n == 0 && startOffset == line.Offset && _byLine.ContainsKey(-1)) return line.Offset;
        if (_byLine.ContainsKey(n) && startOffset <= line.EndOffset) return line.EndOffset;
        return -1;
    }

    public override VisualLineElement? ConstructElement(int offset)
    {
        if (CurrentContext?.Document is not { } doc) return null;
        var line = doc.GetLineByOffset(offset);
        var n = line.LineNumber - 1;
        double above = 0, below = 0;
        if (n == 0 && offset == line.Offset && _byLine.TryGetValue(-1, out var a))
        {
            above = a.Lines * LineHeight;
            // An empty first line has one offset for both: one object carries both spaces.
            if (line.Length == 0 && _byLine.TryGetValue(0, out var b0)) below = b0.Lines * LineHeight;
        }
        else if (offset == line.EndOffset && _byLine.TryGetValue(n, out var b)) below = b.Lines * LineHeight;
        else return null;
        var block = new Border { Width = 1, Height = above + below, Background = Brushes.Transparent, IsHitTestVisible = false };
        TextBlock.SetBaselineOffset(block, above > 0 ? above + Ascent : -Descent);
        return new InlineObjectElement(0, block);
    }
}

/// <summary>The tints of one side: changed lines, changed words, and the blank space.</summary>
internal sealed class DiffSideRenderer : IBackgroundRenderer
{
    private readonly DiffSide _side;

    public DiffSideRenderer(DiffSide side) => _side = side;

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext dc)
    {
        if (_side.Model is null || textView.Document is not { } doc || !textView.VisualLinesValid) return;
        var palette = _side.Palette;
        var lines = _side.Lines;
        var spacers = _side.SpacerByLine();
        var h = textView.DefaultLineHeight;
        var width = Math.Max(textView.Bounds.Width, 1);
        foreach (var visual in textView.VisualLines)
        {
            var n = visual.FirstDocumentLine.LineNumber - 1;
            var top = visual.VisualTop - textView.ScrollOffset.Y;
            var textTop = top;
            if (n == 0 && spacers.TryGetValue(-1, out var above))
            {
                Hatch(dc, new Rect(0, top, width, above.Lines * h));
                textTop = top + above.Lines * h;
            }
            if (spacers.TryGetValue(n, out var below))
                Hatch(dc, new Rect(0, textTop + h, width, below.Lines * h));
            if (!lines.TryGetValue(n, out var detail) || palette.LineBrush(detail.Kind) is not { } lineBrush) continue;
            dc.FillRectangle(lineBrush, new Rect(0, textTop, width, h));
            if (detail.Kind != DiffLineKind.Changed || detail.Words.Count == 0) continue;
            var line = visual.FirstDocumentLine;
            foreach (var w in detail.Words)
            {
                var start = Math.Min(line.Offset + w.Start, line.EndOffset);
                var end = Math.Min(line.Offset + w.End, line.EndOffset);
                if (end <= start) continue;
                var x0 = X(textView, visual, start - line.Offset);
                var x1 = X(textView, visual, end - line.Offset);
                DiffWordMarks.Draw(dc, palette, _side.IsLeft, new Rect(x0, textTop, Math.Max(1, x1 - x0), h));
            }
        }
    }

    private static double X(TextView view, VisualLine visual, int column)
    {
        var vc = visual.GetVisualColumn(column);
        var p = visual.GetVisualPosition(vc, VisualYPosition.TextTop);
        return p.X - view.ScrollOffset.X;
    }

    private static void Hatch(DrawingContext dc, Rect r)
    {
        if (r.Height <= 0) return;
        dc.FillRectangle(DiffPalette.Space, r);
        using (dc.PushClip(r))
            for (double x = r.Left - r.Height; x < r.Right; x += 8)
                dc.DrawLine(DiffPalette.SpaceHatch, new Point(x, r.Bottom), new Point(x + r.Height, r.Top));
    }
}

/// <summary>A changed word: its tint, and a sign that does not need colour (underline when added, a line through when removed).</summary>
internal static class DiffWordMarks
{
    public static void Draw(DrawingContext dc, DiffPalette palette, bool removed, Rect r)
    {
        dc.FillRectangle(palette.WordBrush(removed), r);
        if (removed)
        {
            var y = Math.Round(r.Top + r.Height * 0.55) + 0.5;
            dc.DrawLine(palette.RemovedMark, new Point(r.Left, y), new Point(r.Right, y));
        }
        else
        {
            var y = r.Bottom - 1;
            dc.DrawLine(palette.AddedMark, new Point(r.Left, y), new Point(r.Right, y));
        }
    }
}

/// <summary>
/// A narrow margin beside the line numbers: + on an added line, − on a removed one, ~ on an edited one,
/// in the line's colour; the change shown as current has a solid mark behind its signs.
/// </summary>
internal sealed class DiffChangeMargin : AvaloniaEdit.Editing.AbstractMargin
{
    private readonly DiffSide _side;

    public DiffChangeMargin(DiffSide side) => _side = side;

    public FontFamily FontFamily { get; set; } = FontFamily.Default;

    private double GlyphSize => Math.Max(9, (TextView?.DefaultLineHeight ?? 16) * 0.8);

    protected override Size MeasureOverride(Size availableSize) => new(Math.Ceiling(GlyphSize * 0.9) + 4, 0);

    protected override void OnTextViewChanged(TextView? oldTextView, TextView? newTextView)
    {
        if (oldTextView is not null) oldTextView.VisualLinesChanged -= OnLinesChanged;
        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView is not null) newTextView.VisualLinesChanged += OnLinesChanged;
        InvalidateMeasure();
    }

    private void OnLinesChanged(object? sender, EventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        var tv = TextView;
        if (tv is null || !tv.VisualLinesValid || _side.Model is not { } model) return;
        var palette = _side.Palette;
        var lines = _side.Lines;
        var spacers = _side.SpacerByLine();
        var current = new HashSet<int>();
        if (_side.CurrentBlock >= 0 && _side.CurrentBlock < model.Blocks.Count)
        {
            var b = model.Blocks[_side.CurrentBlock];
            var (start, count) = _side.IsLeft ? (b.LeftStart, b.LeftCount) : (b.RightStart, b.RightCount);
            for (int i = 0; i < count; i++) current.Add(start + i);
        }
        var h = tv.DefaultLineHeight;
        var width = Bounds.Width;
        var face = new Typeface(FontFamily, FontStyle.Normal, FontWeight.Bold);
        foreach (var visual in tv.VisualLines)
        {
            var n = visual.FirstDocumentLine.LineNumber - 1;
            if (!lines.TryGetValue(n, out var detail)) continue;
            var top = visual.VisualTop - tv.ScrollOffset.Y;
            if (n == 0 && spacers.TryGetValue(-1, out var above)) top += above.Lines * h;
            var isCurrent = current.Contains(n);
            if (isCurrent) context.FillRectangle(palette.Current, new Rect(0, top, width, h));
            var brush = isCurrent ? palette.Glyph : palette.GlyphBrush(detail.Kind);
            var glyph = DiffMarks.Glyph(detail.Kind);
            if (brush is null || glyph.Length == 0) continue;
            var ft = new FormattedText(glyph, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, GlyphSize, brush);
            context.DrawText(ft, new Point(Math.Max(0, (width - ft.Width) / 2), top + (h - ft.Height) / 2));
        }
    }
}

/// <summary>The inline view: each row tinted by kind (the two halves of an edited line as edited), changed words marked.</summary>
internal sealed class DiffInlineRenderer : IBackgroundRenderer
{
    public IReadOnlyList<UnifiedRow> Rows { get; set; } = [];
    public DiffPalette Palette { get; set; } = DiffPalette.Light;

    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext dc)
    {
        if (!textView.VisualLinesValid) return;
        var width = Math.Max(textView.Bounds.Width, 1);
        foreach (var visual in textView.VisualLines)
        {
            var n = visual.FirstDocumentLine.LineNumber - 1;
            if (n >= Rows.Count) continue;
            var row = Rows[n];
            if (row.Kind == DiffLineKind.Same) continue;
            var removed = row.Kind == DiffLineKind.Removed;
            var top = visual.VisualTop - textView.ScrollOffset.Y;
            var h = visual.Height;
            var lineBrush = row.Edited ? Palette.ChangedLine : removed ? Palette.RemovedLine : Palette.AddedLine;
            dc.FillRectangle(lineBrush, new Rect(0, top, width, h));
            var line = visual.FirstDocumentLine;
            foreach (var w in row.Words)
            {
                var start = Math.Min(w.Start, line.Length);
                var end = Math.Min(w.End, line.Length);
                if (end <= start) continue;
                var x0 = visual.GetVisualPosition(visual.GetVisualColumn(start), VisualYPosition.TextTop).X - textView.ScrollOffset.X;
                var x1 = visual.GetVisualPosition(visual.GetVisualColumn(end), VisualYPosition.TextTop).X - textView.ScrollOffset.X;
                DiffWordMarks.Draw(dc, Palette, removed, new Rect(x0, top, Math.Max(1, x1 - x0), h));
            }
        }
    }
}

/// <summary>The inline view's margin: the old and the new line number, and − or + in the line's colour.</summary>
internal sealed class DiffInlineNumberMargin : AvaloniaEdit.Editing.AbstractMargin
{
    private static readonly IBrush Dim = new ImmutableSolidColorBrush(Color.FromRgb(0x80, 0x80, 0x80));

    public IReadOnlyList<UnifiedRow> Rows { get; set; } = [];
    public DiffPalette Palette { get; set; } = DiffPalette.Light;
    public double FontSize { get; set; } = 12;
    public FontFamily FontFamily { get; set; } = FontFamily.Default;

    protected override Size MeasureOverride(Size availableSize)
    {
        var digits = Math.Max(3, (Rows.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture).Length);
        return new Size((2 * digits + 4) * FontSize * 0.62, 0);
    }

    protected override void OnTextViewChanged(TextView? oldTextView, TextView? newTextView)
    {
        if (oldTextView is not null) oldTextView.VisualLinesChanged -= OnLinesChanged;
        base.OnTextViewChanged(oldTextView, newTextView);
        if (newTextView is not null) newTextView.VisualLinesChanged += OnLinesChanged;
    }

    private void OnLinesChanged(object? sender, EventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        var tv = TextView;
        if (tv is null || !tv.VisualLinesValid) return;
        var digits = Math.Max(3, (Rows.Count + 1).ToString(System.Globalization.CultureInfo.InvariantCulture).Length);
        var col = FontSize * 0.62;
        var face = new Typeface(FontFamily);
        foreach (var visual in tv.VisualLines)
        {
            var n = visual.FirstDocumentLine.LineNumber - 1;
            if (n >= Rows.Count) continue;
            var row = Rows[n];
            var top = visual.VisualTop - tv.ScrollOffset.Y;
            string Num(int i) => i < 0 ? "" : (i + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var text = Num(row.LeftLine).PadLeft(digits) + " " + Num(row.RightLine).PadLeft(digits) + " ";
            var ft = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, FontSize, Dim);
            context.DrawText(ft, new Point(col * 0.5, top));
            if (DiffMarks.Glyph(row.Kind) is { Length: > 0 } sign && Palette.GlyphBrush(row.Kind) is { } brush)
            {
                var bold = new Typeface(FontFamily, FontStyle.Normal, FontWeight.Bold);
                context.DrawText(new FormattedText(sign, System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, bold, FontSize, brush),
                    new Point(col * 0.5 + ft.WidthIncludingTrailingWhitespace, top));
            }
        }
    }
}
