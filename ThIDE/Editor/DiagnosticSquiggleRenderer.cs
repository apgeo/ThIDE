// Implementation Plan �7.3 / D5 � diagnostic squiggle adornments in the editor.
// IBackgroundRenderer that paints rustc-style wavy underlines for each diagnostic
// whose SourceSpan falls inside the bound document.

using Therion.Workspace.Editing;
using System;
using System.Collections.Generic;
using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using Therion.Core;

namespace ThIDE.Editor;

internal sealed class DiagnosticSquiggleRenderer : IBackgroundRenderer
{
    private readonly TextView _view;
    private IReadOnlyList<Diagnostic> _diagnostics = Array.Empty<Diagnostic>();
    private string? _filePath;

    public DiagnosticSquiggleRenderer(TextView view) => _view = view;

    public KnownLayer Layer => KnownLayer.Selection;

    /// <summary>Diagnostics currently bound (for the overview ruler).</summary>
    public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

    /// <summary>The diagnostic whose span contains <paramref name="offset"/>, if any (for hover tooltips).</summary>
    public Diagnostic? GetDiagnosticAt(int offset)
    {
        var doc = _view.Document;
        if (doc is null) return null;
        foreach (var d in _diagnostics)
        {
            if (d.Span.IsEmpty || !MatchesCurrentFile(d.Span)) continue;
            if (!TryGetRange(doc, d, out var start, out var end)) continue;
            if (offset >= start && offset <= end) return d;
        }
        return null;
    }

    public void SetFilePath(string? path)
    {
        _filePath = path;
        _view.InvalidateLayer(Layer);
    }

    public void SetDiagnostics(IReadOnlyList<Diagnostic> diagnostics)
    {
        _diagnostics = diagnostics ?? Array.Empty<Diagnostic>();
        _view.InvalidateLayer(Layer);
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (_diagnostics.Count == 0 || textView.Document is null) return;

        foreach (var d in _diagnostics)
        {
            if (d.Span.IsEmpty || !MatchesCurrentFile(d.Span)) continue;
            if (!TryGetRange(textView.Document, d, out var startOffset, out var endOffset)) continue;

            var segment = new TextSegmentLike(startOffset, endOffset - startOffset);
            foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, segment))
            {
                DrawWavyLine(drawingContext, rect, ColorFor(d.Severity));
            }
        }
    }

    private static bool TryGetRange(TextDocument document, Diagnostic d, out int start, out int end)
    {
        start = end = 0;
        var line = d.Span.Start.Line;
        var col = Math.Max(1, d.Span.Start.Column);
        if (line < 1 || line > document.LineCount) return false;
        try
        {
            start = document.GetOffset(line, col);
            end = Math.Min(start + Math.Max(1, d.Span.Length), document.TextLength);
        }
        catch { return false; }
        return end > start;
    }

    private bool MatchesCurrentFile(SourceSpan span)
    {
        if (string.IsNullOrEmpty(_filePath)) return true; // single-file mode
        return FilePaths.Comparer.Equals(span.FilePath, _filePath);
    }

    private static IBrush ColorFor(DiagnosticSeverity sev) => sev switch
    {
        DiagnosticSeverity.Error   => Brushes.Red,
        DiagnosticSeverity.Warning => Brushes.DarkOrange,
        DiagnosticSeverity.Info    => Brushes.SteelBlue,
        _                          => Brushes.Gray,
    };

    private static void DrawWavyLine(DrawingContext dc, Rect rect, IBrush brush)
    {
        const double amplitude = 1.2;
        const double waveLen = 4.0;
        double y = rect.Bottom - 0.5;
        var pen = new Pen(brush, 1.0);

        double x = rect.Left;
        var prev = new Point(x, y);
        bool up = true;
        while (x < rect.Right)
        {
            x = Math.Min(rect.Right, x + waveLen / 2);
            var next = new Point(x, up ? y - amplitude : y + amplitude);
            dc.DrawLine(pen, prev, next);
            prev = next;
            up = !up;
        }
    }

    // Minimal ISegment implementation so we don't allocate AvaloniaEdit's TextSegment per draw.
    private sealed class TextSegmentLike : AvaloniaEdit.Document.ISegment
    {
        public TextSegmentLike(int offset, int length) { Offset = offset; Length = length; }
        public int Offset { get; }
        public int Length { get; }
        public int EndOffset => Offset + Length;
    }
}
