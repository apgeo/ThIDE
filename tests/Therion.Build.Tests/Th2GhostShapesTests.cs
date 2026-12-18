// Ghost outlines of removed sketch elements: straight and Bézier lines, closed lines, areas from their
// border lines, a diamond for a point, and the protocol's limits; on small invented sketches.

using Therion.Build.Git;

namespace Therion.Build.Tests;

public sealed class Th2GhostShapesTests
{
    private static string Lines(params string[] rows) => string.Join('\n', rows) + "\n";

    private static Th2SketchChanges Ghosts(string old, string now) =>
        Assert.IsType<Th2SketchChanges>(Th2ElementDiff.ComputeWithGhosts(old, now));

    private static (double, double)[] Xy(Th2GhostShape s) => s.Points.Select(p => (p.X, p.Y)).ToArray();

    /// <summary>A scrap with station 1, then <paramref name="middle"/>, then station 2.</summary>
    private static string Sketch(params string[] middle) =>
        Lines(["encoding utf-8", "scrap s1", "  point 0 0 station -name 1", .. middle, "  point 90 90 station -name 2", "endscrap"]);

    private static readonly string Kept = Sketch();

    [Fact]
    public void A_removed_straight_line_is_an_open_polyline_through_its_points_anchored_where_its_marker_was()
    {
        var old = Sketch("  line wall -id w1", "    0 0", "    10 0", "    10 5", "  endline");
        var diff = Ghosts(old, Kept);

        var ghost = Assert.Single(diff.Ghosts);
        Assert.Equal(("line", "wall", "w1"), (ghost.Kind, ghost.Type, ghost.Id));
        Assert.Equal([(0, 0), (10, 0), (10, 5)], Xy(ghost.Shape));
        Assert.False(ghost.Shape.Closed);
        // Alone, it is the change the marker is: anchored at station 2 (line 4), its five lines and text.
        Assert.Equal(new GitLineChange(4, 4, GitLineChangeKind.Removed, 5, "  line wall -id w1\n    0 0\n    10 0\n    10 5\n  endline"), ghost.Change);
        Assert.Equal([ghost.Change], diff.Changes);
        Assert.Empty(diff.ChangesBesideGhosts);
    }

    [Fact]
    public void Compute_without_ghosts_gives_the_same_changes()
    {
        var old = Sketch("  line wall", "    0 0", "    10 0", "  endline", "  point 5 5 label -text x");
        Assert.Equal(Ghosts(old, Kept).Changes, Th2ElementDiff.Compute(old, Kept));
    }

    [Fact]
    public void A_Bezier_segment_is_flattened_to_a_few_points_ending_on_its_end_point()
    {
        // From (0, 0) to (30, 0) with control points (0, 30) and (30, 30): a hump, symmetric around x = 15.
        var old = Sketch("  line wall", "    0 0", "    0 30 30 30 30 0", "    40 0", "  endline");
        var shape = Assert.Single(Ghosts(old, Kept).Ghosts).Shape;

        Assert.Equal(1 + Th2GhostShapes.BezierSteps + 1, shape.Points.Count);
        Assert.Equal(new Th2GhostPoint(0, 0), shape.Points[0]);
        Assert.Equal(new Th2GhostPoint(30, 0), shape.Points[Th2GhostShapes.BezierSteps]);
        Assert.Equal(new Th2GhostPoint(40, 0), shape.Points[^1]);
        // Half way (t = 0.5) the curve is at (15, 22.5): 3/4 of the control points' height.
        var middle = shape.Points[Th2GhostShapes.BezierSteps / 2];
        Assert.Equal(15, middle.X, 9);
        Assert.Equal(22.5, middle.Y, 9);
        Assert.All(shape.Points.Skip(1).Take(Th2GhostShapes.BezierSteps - 1), p => Assert.True(p.Y > 0));
    }

    [Fact]
    public void A_line_with_close_on_is_closed()
    {
        var old = Sketch("  line wall -close on", "    0 0", "    10 0", "    10 10", "  endline");
        var shape = Assert.Single(Ghosts(old, Kept).Ghosts).Shape;
        Assert.True(shape.Closed);
        Assert.Equal(3, shape.Points.Count);
    }

    [Fact]
    public void A_removed_area_is_a_closed_polygon_through_its_border_lines_turned_to_meet()
    {
        // Two walls kept, the area between them removed; the second wall runs the same way as the first,
        // so it is walked backwards to close the outline.
        string[] walls =
        [
            "  line wall -id a", "    0 0", "    20 0", "  endline",
            "  line wall -id b", "    0 10", "    20 10", "  endline",
        ];
        var now = Sketch(walls);
        var old = Sketch([.. walls, "  area water", "    a", "    b", "  endarea"]);

        var ghost = Assert.Single(Ghosts(old, now).Ghosts);
        Assert.Equal("area", ghost.Kind);
        Assert.True(ghost.Shape.Closed);
        Assert.Equal([(0, 0), (20, 0), (20, 10), (0, 10)], Xy(ghost.Shape));
    }

    [Fact]
    public void An_area_whose_border_line_is_not_in_its_scrap_has_no_ghost_and_keeps_its_marker()
    {
        var old = Sketch("  area water", "    nowhere", "  endarea");
        var diff = Ghosts(old, Kept);
        Assert.Empty(diff.Ghosts);
        Assert.Equal(diff.Changes, diff.ChangesBesideGhosts);
        Assert.Equal(GitLineChangeKind.Removed, Assert.Single(diff.Changes).Kind);
    }

    [Fact]
    public void A_removed_point_is_a_small_closed_diamond_around_it()
    {
        var old = Sketch("  point 50 60 label -text x");
        var shape = Assert.Single(Ghosts(old, Kept).Ghosts).Shape;
        const double r = Th2GhostShapes.PointRadius;
        Assert.True(shape.Closed);
        Assert.Equal([(50, 60 + r), (50 + r, 60), (50, 60 - r), (50 - r, 60)], Xy(shape));
    }

    [Fact]
    public void A_removed_scrap_has_no_ghost_but_its_elements_do()
    {
        var old = Kept + Lines("scrap s2", "  point 5 5 label -text x", "endscrap");
        var diff = Ghosts(old, Kept);
        var ghost = Assert.Single(diff.Ghosts);
        Assert.Equal("point", ghost.Kind);
        // The scrap header and its point were two markers; the header stays one.
        Assert.Equal(2, diff.Changes.Count);
        var rest = Assert.Single(diff.ChangesBesideGhosts);
        Assert.Equal((1, "scrap s2"), (rest.RemovedLines, rest.OldText));
    }

    [Fact]
    public void Two_elements_removed_at_one_place_are_two_ghosts_with_their_own_tooltip_text()
    {
        var old = Sketch("  point 1 1 label -text a", "  point 2 2 label -text b");
        var diff = Ghosts(old, Kept);
        Assert.Equal(2, Assert.Single(diff.Changes).RemovedLines);
        Assert.Equal(["  point 1 1 label -text a", "  point 2 2 label -text b"], diff.Ghosts.Select(g => g.Change.OldText));
        Assert.All(diff.Ghosts, g => Assert.Equal((4, 1), (g.Change.FirstLine, g.Change.RemovedLines)));
    }

    [Fact]
    public void A_line_of_one_point_or_with_a_huge_coordinate_has_no_ghost()
    {
        Assert.Empty(Ghosts(Sketch("  line wall", "    5 5", "  endline"), Kept).Ghosts);
        Assert.Empty(Ghosts(Sketch("  line wall", "    0 0", "    2000000000 0", "  endline"), Kept).Ghosts);
    }

    [Fact]
    public void A_shape_of_more_points_than_the_protocol_takes_is_thinned_evenly_keeping_both_ends()
    {
        var points = Enumerable.Range(0, Th2GhostShapes.MaxPointsPerShape * 3 + 7).Select(i => new Th2GhostPoint(i, 0)).ToList();
        var shape = Assert.IsType<Th2GhostShape>(Th2GhostShapes.Finish(points, closed: false));
        Assert.Equal(Th2GhostShapes.MaxPointsPerShape, shape.Points.Count);
        Assert.Equal(points[0], shape.Points[0]);
        Assert.Equal(points[^1], shape.Points[^1]);
        Assert.True(shape.Points.Zip(shape.Points.Skip(1)).All(p => p.First.X < p.Second.X));
    }

    [Fact]
    public void Ghosts_stop_before_the_layer_limit_and_the_rest_keep_their_markers()
    {
        // Each removed line has 9,000 points: eleven fit in 100,000, the twelfth would not.
        var row = string.Join('\n', Enumerable.Range(0, 9_000).Select(i => $"    {i} 0"));
        var lines = Enumerable.Range(0, 12).Select(k => $"  line wall -id l{k}\n{row}\n  endline").ToArray();
        var diff = Ghosts(Sketch(lines), Kept);

        Assert.Equal(11, diff.Ghosts.Count);
        Assert.True(diff.Ghosts.Sum(g => g.Shape.Points.Count) <= Th2GhostShapes.MaxPointsPerLayer);
        Assert.Equal(["l0", "l10"], new[] { diff.Ghosts[0].Id, diff.Ghosts[^1].Id });
        var rest = Assert.Single(diff.ChangesBesideGhosts);
        Assert.StartsWith("  line wall -id l11", rest.OldText);
    }
}
