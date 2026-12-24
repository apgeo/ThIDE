// One row of the History graph: the commit's sign in its lane, and the lines that cross the row. Rows
// stand on each other without a gap, so the lines join up. A row is as wide as its own lanes need: a
// straight history keeps one narrow column.
//
// Colour is only a help. A lane is told by its place and by the shape of its commits (circle, square,
// diamond, triangle, in turn); a merge is hollow, the current position has a ring, and a line that
// passes over commits a filter hides is dashed. In high contrast everything is in the text colour.

using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using Avalonia.Media.Immutable;
using Avalonia.Styling;
using Therion.Vcs;
using ThIDE.Services;

namespace ThIDE.Views;

internal enum GraphShape { Circle, Square, Diamond, Triangle }

public sealed class HistoryGraphCell : Control
{
    public static readonly StyledProperty<GraphRow?> RowProperty = AvaloniaProperty.Register<HistoryGraphCell, GraphRow?>(nameof(Row));
    public static readonly StyledProperty<bool> IsMergeProperty = AvaloniaProperty.Register<HistoryGraphCell, bool>(nameof(IsMerge));
    public static readonly StyledProperty<bool> IsHeadProperty = AvaloniaProperty.Register<HistoryGraphCell, bool>(nameof(IsHead));

    /// <summary>Lanes drawn at most; what lies further right is told by an arrow at the edge.</summary>
    internal const int MaxLanes = 12;
    private const double LaneWidth = 14;
    private const double Radius = 4;

    /// <summary>The lanes' colours, in turn (readable on the light and on the dark background).</summary>
    internal static readonly IReadOnlyList<Color> Light = Parse("#0B62C4", "#A65300", "#00735A", "#8A45AD", "#B3261E", "#006877");
    internal static readonly IReadOnlyList<Color> Dark = Parse("#4C9AFF", "#F0A030", "#2BC48A", "#C792EA", "#FF7A6B", "#4FD0E0");

    static HistoryGraphCell()
    {
        AffectsMeasure<HistoryGraphCell>(RowProperty);
        AffectsRender<HistoryGraphCell>(RowProperty, IsMergeProperty, IsHeadProperty, TextElement.ForegroundProperty);
    }

    public HistoryGraphCell() => ActualThemeVariantChanged += (_, _) => InvalidateVisual();

    public GraphRow? Row { get => GetValue(RowProperty); set => SetValue(RowProperty, value); }
    public bool IsMerge { get => GetValue(IsMergeProperty); set => SetValue(IsMergeProperty, value); }
    public bool IsHead { get => GetValue(IsHeadProperty); set => SetValue(IsHeadProperty, value); }

    internal static GraphShape ShapeOf(int lane) => (GraphShape)(lane % 4);

    protected override Size MeasureOverride(Size availableSize) =>
        new(Row is null ? 0 : Math.Min(Row.LaneCount, MaxLanes) * LaneWidth + (Row.LaneCount > MaxLanes ? LaneWidth : 0) + 4, 0);

    public override void Render(DrawingContext context)
    {
        if (Row is not { } row) return;
        var height = Bounds.Height;
        var text = GetValue(TextElement.ForegroundProperty) ?? Brushes.Gray;
        var contrast = PassageColors.HighContrast();
        var colours = ActualThemeVariant == ThemeVariant.Dark ? Dark : Light;
        IBrush Brush(int lane) => contrast ? text : new ImmutableSolidColorBrush(colours[lane % colours.Count]);
        var thickness = contrast ? 2.5 : 1.75;
        Pen Pen(int lane, bool dashed) => new(Brush(lane), thickness, dashed ? new DashStyle([2, 2], 0) : null);

        var at = new Point(X(row.Lane), height / 2);
        var beyond = row.Lane >= MaxLanes;
        // Lines passing by first, so that the commit's own lines and its sign lie on top.
        foreach (var line in row.Lines.OrderBy(l => l.Part == GraphLinePart.Through ? 0 : 1))
        {
            if (line.Lane >= MaxLanes)
            {
                beyond = true;
                if (line.Part == GraphLinePart.Through) continue;
            }
            var x = X(line.Lane);
            var pen = Pen(line.Lane, line.SkipsCommits);
            if (line.Part == GraphLinePart.Through) context.DrawLine(pen, new Point(x, 0), new Point(x, height));
            else Bend(context, pen, new Point(x, line.Part == GraphLinePart.Into ? 0 : height), at);
        }
        if (row.HiddenBelow) context.DrawLine(Pen(row.Lane, true), at, new Point(at.X, Math.Min(height, at.Y + 14)));

        if (row.Lane >= MaxLanes || beyond)
        {
            // More lanes than are drawn: an arrow to where they are.
            var edge = MaxLanes * LaneWidth + LaneWidth / 2;
            var pen = new Pen(text, thickness);
            context.DrawLine(pen, new Point(edge - 2, at.Y - 4), new Point(edge + 2, at.Y));
            context.DrawLine(pen, new Point(edge + 2, at.Y), new Point(edge - 2, at.Y + 4));
            if (row.Lane >= MaxLanes) return;
        }
        // The sign covers the line under it: a hollow one is filled with the page's colour.
        var page = this.TryFindResource("SystemControlBackgroundAltHighBrush", ActualThemeVariant, out var found) && found is IBrush b ? b : Brushes.Transparent;
        Sign(context, ShapeOf(row.Lane), at, IsMerge ? page : Brush(row.Lane), Pen(row.Lane, false));
        if (IsHead) context.DrawEllipse(null, new Pen(text, 1.5), at, Radius + 3, Radius + 3);
    }

    private static double X(int lane) => Math.Min(lane, MaxLanes) * LaneWidth + LaneWidth / 2 + 2;

    /// <summary>A line from the row's edge that leaves its lane upright and meets the commit.</summary>
    private static void Bend(DrawingContext context, IPen pen, Point edge, Point at)
    {
        if (Math.Abs(edge.X - at.X) < 0.1) { context.DrawLine(pen, edge, at); return; }
        var path = new StreamGeometry();
        using (var g = path.Open())
        {
            g.BeginFigure(edge, false);
            g.CubicBezierTo(new Point(edge.X, at.Y), new Point(edge.X, at.Y), at);
            g.EndFigure(false);
        }
        context.DrawGeometry(null, pen, path);
    }

    private static void Sign(DrawingContext context, GraphShape shape, Point c, IBrush fill, IPen pen)
    {
        switch (shape)
        {
            case GraphShape.Circle: context.DrawEllipse(fill, pen, c, Radius, Radius); return;
            case GraphShape.Square: context.DrawRectangle(fill, pen, new Rect(c.X - 3.5, c.Y - 3.5, 7, 7)); return;
        }
        Point[] corners = shape == GraphShape.Diamond
            ? [new(c.X, c.Y - 5), new(c.X + 5, c.Y), new(c.X, c.Y + 5), new(c.X - 5, c.Y)]
            : [new(c.X, c.Y - 5), new(c.X + 5, c.Y + 4), new(c.X - 5, c.Y + 4)];
        context.DrawGeometry(fill, pen, new PolylineGeometry(corners, isFilled: true));
    }

    private static Color[] Parse(params string[] colours) => colours.Select(Color.Parse).ToArray();
}
