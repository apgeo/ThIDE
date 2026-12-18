// Outlines of sketch elements that are no longer in the file — the "ghosts" of removed points, lines
// and areas, which a Mapiah that supports it draws as grey dashed outlines. Pure geometry over the
// parsed elements of the old version, in the .th2 file's own coordinates; the limits are the ones the
// bridge protocol reads, so a shape built here is never dropped by the peer.

using System;
using System.Collections.Generic;
using Therion.Syntax;

namespace Therion.Build.Git;

/// <summary>One point of a ghost outline, in the .th2 file's coordinates.</summary>
public readonly record struct Th2GhostPoint(double X, double Y);

/// <summary>An outline: a polyline through <see cref="Points"/>, back to the first one when <see cref="Closed"/>.</summary>
public sealed record Th2GhostShape(IReadOnlyList<Th2GhostPoint> Points, bool Closed);

/// <summary>
/// A removed element of a sketch with its outline as it was in the older version. <see cref="Change"/>
/// is the Removed change it would be on its own: the line it is anchored at (as in the element diff)
/// and its old text, for the tooltip.
/// </summary>
public sealed record Th2Ghost(string Kind, string Type, string? Id, GitLineChange Change, Th2GhostShape Shape);

/// <summary>
/// The element changes of a sketch. <see cref="Changes"/> is the diff as it is shown without ghosts.
/// <see cref="Ghosts"/> are the removed elements that have an outline, and <see cref="ChangesBesideGhosts"/>
/// is <see cref="Changes"/> without them: a removed element with a ghost is not also a marker at its
/// anchor, and one without (a scrap, an area whose border lines are unknown) still is.
/// </summary>
public sealed record Th2SketchChanges(IReadOnlyList<GitLineChange> Changes, IReadOnlyList<GitLineChange> ChangesBesideGhosts, IReadOnlyList<Th2Ghost> Ghosts)
{
    /// <summary>A diff without ghosts (the line diff, or an untracked file).</summary>
    public static Th2SketchChanges Lines(IReadOnlyList<GitLineChange> changes) => new(changes, changes, []);
}

public static class Th2GhostShapes
{
    /// <summary>The most points one shape may have (the protocol's limit).</summary>
    public const int MaxPointsPerShape = 10_000;

    /// <summary>The most shape points one layer may hold (the protocol's limit).</summary>
    public const int MaxPointsPerLayer = 100_000;

    /// <summary>The largest absolute coordinate the protocol accepts.</summary>
    public const double MaxCoordinate = 1e9;

    /// <summary>
    /// Half the width of the diamond drawn for a removed point, in the file's own units (the units of
    /// the .th2 coordinates, points at 1:1 in sketches drawn in Mapiah or xtherion): small enough to sit
    /// on the point's place, large enough to be seen at a normal zoom.
    /// </summary>
    public const double PointRadius = 4.0;

    /// <summary>How many straight pieces one Bézier segment becomes.</summary>
    public const int BezierSteps = 8;

    /// <summary>A small closed diamond around a removed point.</summary>
    public static Th2GhostShape? Point(PointObject point) =>
        Finish([
            new(point.X, point.Y + PointRadius), new(point.X + PointRadius, point.Y),
            new(point.X, point.Y - PointRadius), new(point.X - PointRadius, point.Y),
        ], closed: true);

    /// <summary>A removed line: its points, Bézier segments flattened; closed when it has <c>-close on</c>.</summary>
    public static Th2GhostShape? Line(LineObject line) =>
        Finish(Flatten(line), closed: string.Equals(line.Close, "on", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// A removed area: a closed polygon through its border lines in order, each one turned round when its
    /// end lies nearer to where the polygon is; null when a border line cannot be found.
    /// </summary>
    public static Th2GhostShape? Area(AreaObject area, Func<string, LineObject?> borderById)
    {
        if (area.BorderLineIds.IsDefaultOrEmpty) return null;
        var polygon = new List<Th2GhostPoint>();
        foreach (var id in area.BorderLineIds)
        {
            if (borderById(id) is not { } border) return null;
            var points = Flatten(border);
            if (points.Count == 0) continue;
            if (polygon.Count > 0 && Distance2(polygon[^1], points[^1]) < Distance2(polygon[^1], points[0])) points.Reverse();
            if (polygon.Count > 0 && polygon[^1] == points[0]) points.RemoveAt(0);
            polygon.AddRange(points);
        }
        if (polygon.Count > 1 && polygon[0] == polygon[^1]) polygon.RemoveAt(polygon.Count - 1);
        return Finish(polygon, closed: true);
    }

    /// <summary>A line's points: a straight vertex as it is, a Bézier one (<c>c1 c2 p</c>) as <see cref="BezierSteps"/> points ending at p.</summary>
    private static List<Th2GhostPoint> Flatten(LineObject line)
    {
        var points = new List<Th2GhostPoint>(line.Vertices.Length);
        Th2GhostPoint? previous = null;
        foreach (var v in line.Vertices)
        {
            var end = new Th2GhostPoint(v.X, v.Y);
            if (previous is { } p0 && v.Control1 is { } c1 && v.Control2 is { } c2)
            {
                for (int k = 1; k <= BezierSteps; k++)
                {
                    double t = (double)k / BezierSteps, u = 1 - t;
                    double a = u * u * u, b = 3 * u * u * t, c = 3 * u * t * t, d = t * t * t;
                    points.Add(k == BezierSteps ? end : new Th2GhostPoint(
                        a * p0.X + b * c1.X + c * c2.X + d * end.X,
                        a * p0.Y + b * c1.Y + c * c2.Y + d * end.Y));
                }
            }
            else points.Add(end);
            previous = end;
        }
        return points;
    }

    private static double Distance2(Th2GhostPoint a, Th2GhostPoint b) => (a.X - b.X) * (a.X - b.X) + (a.Y - b.Y) * (a.Y - b.Y);

    /// <summary>
    /// The shape, or null when the protocol would drop it (fewer than 2 points, a coordinate that is not
    /// finite or too large). More than <see cref="MaxPointsPerShape"/> points are thinned evenly, the
    /// first and last kept.
    /// </summary>
    internal static Th2GhostShape? Finish(List<Th2GhostPoint> points, bool closed)
    {
        if (points.Count < 2) return null;
        foreach (var p in points)
            if (!double.IsFinite(p.X) || !double.IsFinite(p.Y) || Math.Abs(p.X) > MaxCoordinate || Math.Abs(p.Y) > MaxCoordinate) return null;
        if (points.Count <= MaxPointsPerShape) return new Th2GhostShape(points, closed);
        var thinned = new List<Th2GhostPoint>(MaxPointsPerShape);
        long last = points.Count - 1;
        for (int i = 0; i < MaxPointsPerShape; i++) thinned.Add(points[(int)(i * last / (MaxPointsPerShape - 1))]);
        return new Th2GhostShape(thinned, closed);
    }
}
